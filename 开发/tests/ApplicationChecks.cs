using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Web.Script.Serialization;

internal static partial class NetworkChecks
{
    private sealed class SlowBundleTransport:ICenterTransport
    {
        internal int Count,MatchCount,Changes,Cancellations;
        internal volatile bool HoldRead;
        internal volatile string Inject="";
        internal readonly ManualResetEventSlim Entered=new ManualResetEventSlim();
        internal readonly ManualResetEventSlim Resume=new ManualResetEventSlim();
        internal Stopwatch Returned=new Stopwatch();
        readonly SampleCenter inner=new SampleCenter();
        public void Prepare(){}
        public bool Cancel(){
            if(!HoldRead || !Entered.IsSet)return false;
            Interlocked.Increment(ref Cancellations);return true;
        }
        public bool Decide(bool keep){return false;}
        public void Dispose(){inner.Dispose();}
        public CenterReply Send(CenterRequest request,Action<CenterWait> handler)
        {
            if(request.Writes){Interlocked.Increment(ref Changes);throw new Exception("an unexpected write was attempted");}
            if(request.Mode=="Read" && request.Kind!="BundleMatch" && !request.OnVisit){
                if(Inject=="error")throw new IOException("模拟读取失败，请重试");
                if(Inject=="empty")return new CenterReply{Info="没有可用数据"};
            }
            if(request.Mode=="Read" && request.Kind!="BundleMatch" && HoldRead){
                Entered.Set();
                if(!Resume.Wait(3500))throw new TimeoutException("unreleased test read");
                return new CenterReply{Info="LATE Address",Detail="LATE Address",Fields=new Dictionary<string,string>{{"Mode4","auto"},{"Mode6","keep"},{"Dns4","192.0.2.123"},{"Dns6","keep"}}};
            }
            if(request.Kind=="BundleMatch"){
                Interlocked.Increment(ref MatchCount);
                Thread.Sleep(2000); // simulate an uncooperative read that outlives its page
                return new CenterReply{Info="LATE "+request.Token,Detail="LATE "+request.Token};
            }
            if(request.Kind!="Bundle")return inner.Send(request,handler);
            var list=new CenterReply{Info="模拟组合列表",Items=Enumerable.Range(1,Count).Select(i=>
                new CenterItem{Title="网络方案 "+i,Token=i.ToString(),Meta=new Dictionary<string,string>{{"Revision","mock"},{"Steps","[]"}}}).ToArray()};
            Returned.Restart();
            return list;
        }
    }
    private static void AppShot(FrameworkElement root,string name,double zoom)
    {
        if(output==null)return;
        root.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*zoom),(int)Math.Ceiling(root.ActualHeight*zoom),96*zoom,96*zoom,PixelFormats.Pbgra32);
        bmp.Render(root);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(Path.Combine(output,"app-"+name+".png")))png.Save(f);
    }
    private static void CheckLocalPage(CenterForm c)
    {
        string kind=c.Kind;
        var notice=c.C<TextBlock>("Notice");
        var read=c.C<Button>("Read");
        Action fire=()=>{Check(read.IsEnabled && read.IsVisible,kind+" local read enabled");read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
        Action cancel=()=>{
            fire();
            // Some local reads can complete synchronously on a fast machine.
            // If so, there is no pending operation that a user can cancel.
            if(c.Busy){
                var button=c.C<Button>("CancelRead");
                Check(button.IsVisible && button.IsEnabled,kind+" cancel visible");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Await(c.Current);
                Check(notice.Text.Contains("已取消"),kind+" local cancel feedback · "+notice.Text);
            }else Check(!String.IsNullOrWhiteSpace(notice.Text),kind+" synchronous read");
            Check(!c.Busy && !c.Changed && !c.C<Button>("Preview").IsVisible,kind+" local read stays read-only");
        };
        switch(kind){
            case "Monitor":
                var threshold=c.C<TextBox>("_Alarm");
                threshold.Text="0";fire();Flush();
                Check(notice.Text.Contains("阈值") && threshold.IsEnabled,"invalid threshold never starts timer");
                threshold.Text="200";fire();var sampling=c.Current;fire();Await(sampling);
                Check(notice.Text.Contains("已暂停") && threshold.IsEnabled && !c.Changed,"late sample does not restart paused monitor");
                break;
            case "Paths":
                var targets=c.C<TextBox>("Targets");
                targets.Text="";fire();Await(c.Current);
                Check(notice.Text.Contains("IP") && c.C<DataGrid>("_PathTable").Items.Count==0,"empty address list");
                targets.Text="bad-address";fire();Await(c.Current);
                Check(notice.Text.Contains("IP") && read.IsEnabled,"invalid target list");
                targets.Text="192.0.2.80,2001:db8::8";cancel();
                break;
            case "Quality":
                fire();Await(c.Current);
                Check(notice.Text.Contains("没有发送探测") && c.C<DataGrid>("_ProbeTable").Items.Count>0,"quality local only");
                cancel();
                break;
            case "Dns":
                var servers=c.C<TextBox>("Servers");
                servers.Text="";fire();Await(c.Current);
                Check(notice.Text.Contains("服务器"),"no DNS servers selected · "+notice.Text);
                servers.Text="0.0.0.0";fire();Await(c.Current);
                Check(notice.Text.Contains("单播") && read.IsEnabled,"invalid resolver · "+notice.Text);
                servers.Text="192.0.2.53";cancel();
                break;
            case "Endpoints":
                fire();Await(c.Current);
                var table=c.C<DataGrid>("_Sockets");table.SelectedIndex=0;Flush();
                c.C<TextBox>("_SocketSearch").Text="no-such-process-example";Flush();
                Check(table.Items.Count==0 && notice.Text.Contains("0 /") && !c.C<Button>("_EndpointPath").IsEnabled,"empty filtered socket result has no remaining actions");
                c.C<TextBox>("_SocketSearch").Text="";Flush();cancel();
                break;
            default:throw new InvalidOperationException("Unexpected local reader "+kind);
        }
    }
    private static void CheckReadStates(List<Adapter> cards)
    {
        using(var channel=new SlowBundleTransport()){
            var c=new CenterForm(ui.Window,channel,cards,ui.Selected,true);
            Place(c.Window);Flush();Await(c.Current);
            var menu=c.C<ListBox>("Sections");
            int tested=0;
            for(int i=0;i<menu.Items.Count;i++){
                menu.SelectedIndex=i;Flush();if(c.Busy)Await(c.Current);
                // The five native providers have their own local sampling, cancellation
                // and input tests, so they never use this transport.
                if(new[]{"Monitor","Paths","Quality","Dns","Endpoints"}.Contains(c.Kind)){CheckLocalPage(c);continue;}
                string kind=c.Kind;
                var read=c.C<Button>("Read");
                var notice=c.C<TextBlock>("Notice");
                Action fire=()=>{Check(read.IsVisible && read.IsEnabled,kind+" read actionable");read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
                if(kind=="Address")c.C<TextBox>("Dns4").Text="192.0.2.77";
                channel.Inject="error";fire();Await(c.Current);
                Check(!c.Busy && read.IsEnabled && notice.IsVisible && (notice.Text.Contains("模拟读取失败") ||
                    kind=="Diagnose" && c.C<TextBox>("Detail").Text.Contains("模拟读取失败")),kind+" read failure and retry · "+notice.Text);
                if(kind=="Wifi")AppShot(c.C<Grid>("CenterRoot"),"read-error",1);
                channel.Inject="empty";fire();Await(c.Current);
                Check(!c.Busy && notice.IsVisible && (notice.Text.Contains("没有可用数据") ||
                    kind=="Address" && notice.Text.Contains("不完整")),kind+" empty response · "+notice.Text);
                if(kind=="Address"){
                    Check(c.C<TextBox>("Dns4").Text=="192.0.2.77","incomplete address response must not clear the current draft");
                    channel.Inject="";channel.HoldRead=true;channel.Entered.Reset();channel.Resume.Reset();
                    try{
                        fire();
                        Check(channel.Entered.Wait(1200) && c.Busy,"address provider started");
                        c.InvalidateViews();
                    }finally{channel.Resume.Set();}
                    Await(c.Current);channel.HoldRead=false;
                    Check(c.C<TextBox>("Dns4").Text=="192.0.2.77" && notice.Text.Contains("变化"),"topology change discards late address data");
                    c.C<Button>("Preview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Await(c.Current);
                    Check(c.C<Grid>("Decision").IsVisible && c.C<Button>("Accept").IsEnabled,"draft can be previewed after a fresh read");
                    c.InvalidateViews();Flush();
                    Check(!c.C<Grid>("Decision").IsVisible && notice.Text.Contains("变化") && !c.Changed,"old preview cannot submit after topology changes");
                }
                if(new[]{"Driver","OldDevice","History","Snapshots","Proxy","Bundle","AdapterOptions","Wifi"}.Contains(kind))
                    Check(!c.C<Button>("Preview").IsEnabled,kind+" empty response cannot select a missing item");
                channel.Inject="";channel.HoldRead=true;channel.Entered.Reset();channel.Resume.Reset();
                try{
                    fire();
                    Check(channel.Entered.Wait(1600) && c.Busy && !read.IsEnabled && c.C<Button>("CancelRead").IsVisible,kind+" pending read");
                    var cancel=c.C<Button>("CancelRead");
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }finally{channel.Resume.Set();}
                Await(c.Current);channel.HoldRead=false;
                Check(!c.Busy && read.IsEnabled && !c.Changed && notice.Text.Contains("已取消") &&
                    !c.C<TextBox>("Detail").Text.Contains("LATE") && !c.C<Grid>("Decision").IsVisible,kind+" cancel without stale update · "+notice.Text);
                tested++;
            }
            Check(tested==19 && channel.Cancellations==tested && channel.Changes==0,"each worker page cancels exactly once");
            Console.WriteLine("Read matrix: {0} worker pages x error, empty and duplicate cancellation, plus 5 native pages.",tested);
            c.Window.Close();Flush();
        }
    }
    private static void ApplicationChecks()
    {
        Start(new SampleBackend());Size(1040,745);
        var data=(AppDialog)typeof(NetworkForm).GetMethod("DataDialog",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(ui,null);
        Place(data.View);Flush();AppShot((FrameworkElement)data.View.Content,"data",1.25);data.View.Close();
        var settings=(StudioSettings)ui.Window.Resources["Studio"];
        Check(settings.Performance==PerformanceMode.Balanced,"new installations use balanced");
        settings.ApplyPalette(true);Flush();
        Func<string,Color> color=k=>((SolidColorBrush)ui.Window.Resources[k]).Color;
        Check(color("Surface")==SystemColors.WindowColor && color("Ink")==SystemColors.WindowTextColor,"system high contrast surface and text");
        Check(color("Teal")==SystemColors.WindowTextColor && color("Faint")==SystemColors.WindowTextColor,"system high contrast controls");
        Check(color("OnAction")==SystemColors.HighlightTextColor && color("ActionBlue")==SystemColors.HighlightColor && color("DangerFill")==SystemColors.HighlightColor,"system button colors remain paired");
        Check(ui.Window.Title.Contains(ReleaseIdentity.Label),"window names the actual release");
        Shot("app-contrast-palette");
        settings.Apply();Flush();
        foreach(PerformanceMode m in new[]{PerformanceMode.Fast,PerformanceMode.Eco,PerformanceMode.Balanced}){
            settings.SelectPerformance(m);
            Check(settings.Performance==m && StudioSettings.GetList("Performance",true).Single()==m.ToString(),"mode in current process");
        }
        Check(Get<Grid>("LiveOverview").IsVisible && Label("ExitSummary").Contains("以太网"),"home distinguishes selected card and system path");
        Shot("app-home");
        RuleLogic(ui.Selected);RuleWindow();
        var cards=Get<ListBox>("AdapterList").Items.OfType<Adapter>().ToList();
        using(var channel=new SlowBundleTransport()){
            var c=new CenterForm(ui.Window,channel,cards,ui.Selected,true);
            Place(c.Window);Flush();Await(c.Current);
            var menu=c.C<ListBox>("Sections");
            Action<int> open=i=>{menu.SelectedIndex=i;Flush();if(c.Busy)Await(c.Current);};
            var ready=new List<double>();
            var pages=new List<double>();
            var cancel=new List<double>();
            var handler=new List<double>();
            var layout=new List<double>();
            var idle=new List<double>();
            foreach(int count in new[]{0,1,100}){
                channel.Count=count;
                open(20);
                var select=c.C<ComboBox>("_BundlePicker");
                Check(select.Items.Count==count && !c.Busy && select.IsEnabled && select.IsVisible,"immediate selection with "+count+" items");
                Check(!c.C<Button>("Preview").IsEnabled,"no draft cannot be applied");
                if(count==100){
                    Await(Task.Delay(340));
                    Check(channel.MatchCount>0 && select.IsEnabled && !c.Busy,"2s match does not block selection");
                    select.SelectedIndex=99;Flush();
                    Check(((CenterItem)select.SelectedItem).Title.EndsWith("99"),"selection during delayed match");
                }
                open(0);
            }
            var nav=c.C<StackPanel>("NavGroups");
            Func<string,StackPanel> group=name=>(StackPanel)nav.Children.OfType<Expander>().Single(x=>(string)x.Tag==name).Content;
            Func<string,Button> first=name=>(Button)group(name).Children[0];
            var address=first("网络配置");
            var recent=first("最近使用");
            Check((string)recent.Tag=="Bundle" && (string)address.Tag=="Address","recent and static buttons agree with page");
            Action<Button> jump=b=>{
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Flush();if(c.Busy)Await(c.Current);
            };
            jump(recent);
            Check(menu.SelectedIndex==20 && Object.ReferenceEquals(recent,first("最近使用")) && (string)recent.Tag=="Address","recent button rebound after jump");
            Check(Object.ReferenceEquals(address,first("网络配置")) && address.FontWeight==FontWeights.Normal,"category button kept and selection cleared");
            jump(recent);
            Check(menu.SelectedIndex==0 && address.FontWeight==FontWeights.SemiBold,"same recent button now opens newly bound page");
            jump(c.C<Button>("PinPage"));
            Check((string)first("已置顶").Tag=="Address","pin the current kind");
            open(20);
            jump(first("已置顶"));
            Check(menu.SelectedIndex==0 && Object.ReferenceEquals(address,first("网络配置")),"reused pinned command selects pinned page");
            jump(c.C<Button>("PinPage"));
            Check(!settings.Pins.Contains("Address") && group("已置顶").Children.Count==0,"last pin disappears");
            jump(c.C<Button>("NavMode"));
            Check(menu.Visibility==Visibility.Visible,"flat navigation");
            jump(c.C<Button>("NavMode"));
            Check(Object.ReferenceEquals(address,first("网络配置")) && menu.Visibility!=Visibility.Visible,"group navigation restored");
            var target=c.C<ComboBox>("Target");int current=target.SelectedIndex;
            c.C<TextBox>("Dns4").Text="192.0.2.77";
            for(int i=0;i<30;i++){
                var pageTime=Stopwatch.StartNew();
                menu.SelectedIndex=20;Flush();
                pages.Add(pageTime.Elapsed.TotalMilliseconds);
                Check(c.C<TextBlock>("Heading").Text.Contains("组合"),"page visible before selection");
                if(c.Busy)Await(c.Current);
                var picker=c.C<ComboBox>("_BundlePicker");
                Check(!c.Busy && picker.IsEnabled && picker.Items.Count==100,"100 groups enabled without match");
                ready.Add(channel.Returned.Elapsed.TotalMilliseconds);
                picker.SelectedIndex=i;Flush();open(0);
                target.SelectedIndex=(current+1)%target.Items.Count;Flush();if(c.Busy)Await(c.Current);
                Check(c.C<TextBox>("Dns4").Text!="192.0.2.77","isolated draft after quick switch");
                target.SelectedIndex=current;Flush();if(c.Busy)Await(c.Current);
                Check(c.C<TextBox>("Dns4").Text=="192.0.2.77","draft retained on rapid return");
                Check(!c.C<TextBlock>("Notice").Text.Contains("LATE"),"late selection ignored");
            }
            Await(Task.Delay(2060));
            Check(!c.C<TextBox>("Detail").Text.Contains("LATE") && !c.C<TextBlock>("Notice").Text.Contains("LATE") && channel.Changes==0,"old result and writes suppressed");
            channel.HoldRead=true;
            for(int i=0;i<30;i++){
                channel.Entered.Reset();channel.Resume.Reset();
                c.C<Button>("Read").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(channel.Entered.Wait(1000) && c.Busy && c.C<Button>("CancelRead").IsVisible,"cancel available");
                var stop=Stopwatch.StartNew();
                if(i%2==0){
                    var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(c.Window),Environment.TickCount,Key.Escape);
                    key.RoutedEvent=Keyboard.PreviewKeyDownEvent;c.Window.RaiseEvent(key);
                    Check(key.Handled,"Esc handled in workspace");
                }else c.C<Button>("CancelRead").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                handler.Add(stop.Elapsed.TotalMilliseconds);
                c.Window.UpdateLayout();
                layout.Add(stop.Elapsed.TotalMilliseconds);
                // First completed render/layout vs total time until all dispatcher queues go idle.
                c.Window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(delegate{}));
                var notice=c.C<TextBlock>("Notice");
                Check(notice.IsVisible && notice.IsMeasureValid && notice.IsArrangeValid && notice.Text.Contains("取消"),"visible cancel indication");
                cancel.Add(stop.Elapsed.TotalMilliseconds);
                Flush();idle.Add(stop.Elapsed.TotalMilliseconds);
                Check(c.C<TextBlock>("Notice").Text.Contains("取消") && !c.C<Button>("CancelRead").IsEnabled,"immediate cancel feedback");
                channel.Resume.Set();Await(c.Current);
                Check(!c.Busy && c.C<TextBox>("Dns4").Text=="192.0.2.77" && c.C<TextBlock>("Notice").Text.Contains("已取消"),"late response cannot replace draft");
            }
            channel.HoldRead=false;
            Check(channel.Cancellations==30 && channel.Changes==0,"one cancel per read and no writes");
            foreach(var measurement in new Dictionary<string,List<double>>{{"list-ready",ready},{"page",pages},{"cancel",cancel},{"cancel-handler",handler},{"cancel-layout",layout},{"cancel-idle",idle}}){
                var ordered=measurement.Value.OrderBy(v=>v).ToArray();
                Console.WriteLine("{0} n=30 median={1:f1} P95={2:f1} max={3:f1} ms",measurement.Key,(ordered[14]+ordered[15])/2,ordered[28],ordered[29]);
                if(output!=null)File.WriteAllLines(Path.Combine(output,measurement.Key+"-ms.txt"),measurement.Value.Select(x=>x.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)));
            }
            c.C<ComboBox>("Profiles").SelectedIndex=0;Flush();
            c.C<Button>("Preview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Await(c.Current);
            Check(c.C<Grid>("ChangeRows").Children.Count>=6 && c.C<Border>("ChangeFrame").IsVisible && !c.C<Border>("TechnicalBody").IsVisible,"preview diff");
            c.C<Expander>("Technical").IsExpanded=true;Flush();
            Check(c.C<Border>("TechnicalBody").IsVisible,"original values accessible");
            c.C<Expander>("Technical").IsExpanded=false;Flush();
            foreach(double zoom in new[]{1,1.25,1.5,2}){
                c.Window.Width=zoom==2?680:960;c.Window.Height=zoom==2?520:700;Flush();
                Check(c.C<Button>("Accept").IsVisible && c.C<Button>("Decline").IsVisible,"preview actions at scaled layout");
                AppShot(c.C<Grid>("CenterRoot"),"review-"+(int)(100*zoom),zoom);
            }
            c.C<Button>("Decline").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
            c.Window.Close();Flush();
        }
        CheckReadStates(cards);
        ui.Window.Close();Flush();
    }
}
