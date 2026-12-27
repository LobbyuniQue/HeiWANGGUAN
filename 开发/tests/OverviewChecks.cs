using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;

internal static partial class NetworkChecks
{
    private const BindingFlags PrivateInstance=BindingFlags.NonPublic|BindingFlags.Instance;
    private static void Tap(Button b)
    {
        Check(b.IsEnabled && b.IsVisible,"active control "+b.Name+" "+b.Content);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
    }
    private static void PanelShot(QuickView panel,string name)
    {
        if(output==null)return;
        var root=(FrameworkElement)panel.Window.Content;panel.Window.UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth+root.Margin.Left+root.Margin.Right),
            (int)Math.Ceiling(root.ActualHeight+root.Margin.Top+root.Margin.Bottom),96,96,PixelFormats.Pbgra32);
        var view=new DrawingVisual();
        using(var g=view.RenderOpen()){
            g.DrawRectangle(panel.Window.Background,null,new Rect(0,0,image.PixelWidth,image.PixelHeight));
            g.DrawRectangle(new VisualBrush(root),null,new Rect(root.Margin.Left,root.Margin.Top,root.ActualWidth,root.ActualHeight));
        }
        image.Render(view);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
        using(var file=File.Create(Path.Combine(output,"panel-"+name+".png")))encoder.Save(file);
    }
    private static void OverviewChecks()
    {
        var path=SystemPathView.Read(new Adapter[0],true);
        var offline=ConnectionCheck.Run(path,true,CancellationToken.None).GetAwaiter().GetResult();
        Check(!path.Linked && offline.Issue && offline.Details.Contains("没有执行外部探测"),"no path no probe");
        var ok=new ProbeLine("ok","");var bad=new ProbeLine("failed","",true);
        var report=ConnectionCheck.Summarize(path,0,new[]{bad,ok,ok,ok});
        Check(report.Gateway=="未验证" && !report.Issue,"a gateway is optional on a direct path");
        report=ConnectionCheck.Summarize(path,2,new[]{ok,bad,ok,ok,ok});
        Check(report.Gateway=="需核对" && report.Issue && report.Web=="测试站点可达","gateway restriction independent from web");
        report=ConnectionCheck.Summarize(path,1,new[]{ok,ok,bad,ok});
        Check(report.Web=="部分可达" && report.Dns=="返回地址" && report.Issue,"portal is not a DNS failure");
        report=ConnectionCheck.Summarize(path,1,new[]{ok,ok,bad,bad});
        Check(report.Web=="未通过" && report.Issue && report.Dns=="返回地址","failed probes differ from untested path");
        bool invalid=false;
        try{ConnectionCheck.Summarize(path,1,new[]{ok,ok});}catch(InvalidOperationException){invalid=true;}
        Check(invalid,"partial set cannot pass");
        Func<string,string,CenterItem> plan=(n,key)=>new CenterItem{Title=n,Meta=new Dictionary<string,string>{{"Binding",First.ToString()},{"Hotkey",key}}};
        string conflict;
        var keys=QuickView.BindKeys(new[]{plan("A","3"),plan("B","3"),plan("C","3"),plan("D","5"),plan("E","17")},out conflict);
        Check(keys.Count==1 && keys.Values.Single().Title=="D" && conflict=="3","conflicting hotkeys disabled together");

        ui=new NetworkForm(new SampleBackend(),true);
        Place(ui.Window);Flush();Await(ui.Current);
        var prefs=(StudioSettings)ui.Window.Resources["Studio"];
        var theme=typeof(StudioSettings).GetField("theme",PrivateInstance);
        theme.SetValue(prefs,"Light");prefs.Apply();
        Size(1080,760);
        Check(Get<RadioButton>("Dashboard").IsChecked==true && Get<ScrollViewer>("OverviewPane").IsVisible &&
            Label("StageDns")=="未验证" && Label("HealthTitle").Contains("以太网"),"local path only at start");
        var analysis=Get<Button>("PathDetails");
        Check(Label("PathCaption")=="出口分析" && analysis.ToolTip.ToString().Contains("以太网") &&
            System.Windows.Automation.AutomationProperties.GetName(analysis).Contains("以太网"),"path action identifies current exit");
        Shot("home");
        var info=ProductInfo.Create(ui.Window);
        Place(info);Flush();
        var pages=((DockPanel)info.Content).Children.OfType<TabControl>().Single();
        var texts=pages.Items.Cast<TabItem>().Select(p=>((TextBox)p.Content).Text).ToArray();
        Check(texts.Length==3 && texts[0].Contains(ProductInfo.Source) && texts[1].Contains("GNU GENERAL PUBLIC LICENSE") &&
            texts[1].Contains("END OF TERMS AND CONDITIONS") && texts[2].Contains("SIL OPEN FONT LICENSE"),"embedded licenses and tagged source");
        info.Close();
        foreach(var size in new[]{new Size(680,520),new Size(520,382),new Size(1080,382),new Size(900,580),new Size(1080,760)}){
            Size(size.Width,size.Height);
            foreach(string button in new[]{"Dashboard","Devices","Guide","ShowPanel","Center","CheckExit","CheckDetails"})InWindow(button);
            var pane=Get<ScrollViewer>("OverviewPane");
            var hero=Get<Border>("OverviewHero");
            var bottom=hero.TranslatePoint(new Point(0,hero.ActualHeight),pane);
            Check(bottom.Y<=pane.ViewportHeight+1 && bottom.Y>hero.ActualHeight,"full overview actions in viewport "+size+" bottom="+bottom.Y+" available="+pane.ViewportHeight);
            if(size.Width<=680)Shot("overview-"+size.Width);
        }
        var probe=Get<Button>("CheckExit");
        probe.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var first=ui.Current;
        probe.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(first==ui.Current && ui.Busy && OperationGate.IsBusy && !probe.IsEnabled,"one check despite repeat click");
        Click("CancelExit");
        Check(!ui.Busy && !OperationGate.IsBusy && Label("StageDns")=="未验证","cancel check releases session");
        var change=typeof(NetworkForm).GetMethod("QueueNetworkChange",PrivateInstance);
        probe.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        change.Invoke(ui,null);Await(ui.Current);
        Check(Label("StageDns")=="未验证" && !probe.IsEnabled,"obsolete results dropped");
        ui.PollAdapters(true);Await(ui.Current);
        Check(probe.IsEnabled && Label("HealthTitle").Contains("以太网"),"topology refresh on dashboard, identical adapters");
        Click("CheckExit");
        Check(Label("StageDns")=="未通过" && Label("StageWeb")=="未通过" && Label("StageGateway")=="有回应" && Label("HealthTitle").Contains("DNS"),"DNS error localized");
        Shot("home-issue");
        Click("CheckDetails");Check(Get<TextBox>("ReportText").Text.Contains("示例域名"),"details relate to same result");
        PressEscape();Go("Devices");Select("AdapterList",2);
        var selected=ui.Selected;
        Check(selected.Name!="以太网" && Label("WorkHealthLabel").Contains("以太网") && Label("WorkHealthLabel").Contains("DNS"),"selected card independent from exit");
        Shot("workbench");
        var quick=(QuickView)typeof(NetworkForm).GetMethod("EnsureQuickPanel",PrivateInstance).Invoke(ui,null);
        quick.Window.WindowStartupLocation=WindowStartupLocation.Manual;
        quick.Window.Left=-15000;quick.Window.Top=-15000;quick.Window.ShowActivated=false;
        Click("ShowPanel",false);
        Check(quick.Summary.Text==Label("HealthTitle") && quick.Summary.Text.Contains("DNS"),"tray reads same report");
        PanelShot(quick,"light");
        quick.Check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ui.Busy && quick.Check.IsEnabled && (string)quick.Check.Content=="取消检查","tray cancellation available");
        Tap(quick.Check);Await(ui.Current);
        Check(!ui.Busy && Label("StageWeb")=="未验证","cancel in tray");
        Tap(quick.Check);Await(ui.Current);
        var stamp=quick.Timestamp.Text;
        Check(stamp.Contains(":") && Label("CheckedAt").StartsWith(stamp) && Label("WorkHealthLabel").Contains("DNS"),"tray check updates both views");
        var book=(RuleBook)typeof(NetworkForm).GetField("ruleBook",PrivateInstance).GetValue(ui);
        book.Rules.Add(new NetworkRule{Label="仅提示"});book.Paused=false;
        typeof(NetworkForm).GetMethod("UpdateRuleStatus",PrivateInstance).Invoke(ui,null);
        Tap(quick.Pause);Check(book.Paused && !quick.Pause.IsEnabled && Label("BoardRuleState").Contains("暂停"),"tray pause affects all entries");
        theme.SetValue(prefs,"Dark");prefs.Apply();Flush();
        PanelShot(quick,"dark");
        Tap((Button)quick.Choices.Children[0]);
        var center=ActiveWorkspace();
        Check(center!=null,"tray opens workspace");Await(center.Current);
        Check(center.C<Grid>("Decision").IsVisible && !center.Changed,"tray preview has no writes");
        CenterShot(center,"tray-preview");
        Tap(center.C<Button>("Decline"));Tap(center.C<Button>("Back"));
        Check(ui.Selected==selected && !ui.Busy && Label("CheckedAt").StartsWith(stamp),"preserve selection and report after preview");
        Go("Dashboard");Shot("home-dark");
        Click("PlanPreview",false);center=ActiveWorkspace();Await(center.Current);
        Check(center.C<Grid>("Decision").IsVisible && !center.Changed,"dashboard also opens preview");
        Tap(center.C<Button>("Decline"));Tap(center.C<Button>("Back"));
        Check(ui.Selected==selected && Get<RadioButton>("Dashboard").IsChecked==true,"dashboard return");
        Click("PathDetails",false);center=ActiveWorkspace();Await(center.Current);
        var exitCard=center.C<ComboBox>("Target").SelectedItem as Adapter;
        Check(center.Kind=="Paths" && exitCard!=null && exitCard.Name=="以太网" && !center.Changed,"path analysis begins on actual exit without writing");
        Tap(center.C<Button>("Back"));
        Check(ui.Selected==selected && Label("CheckedAt").StartsWith(stamp),"analysis preserves the desk target and check time");
        var pick=quick.Devices.SelectedItem as Adapter;
        Check(pick!=null && pick.Id!=selected.Id,"initial panel choice");
        for(int i=0;i<2;i++){
            quick.Refresh(new[]{selected},new CenterItem[0]);
            Check(quick.Devices.SelectedItem==null,"removed adapter never replaced implicitly");
        }
        quick.Devices.SelectedIndex=0;
        quick.Refresh(new[]{selected,pick},new CenterItem[0]);
        Check(quick.Devices.SelectedItem==selected,"deliberate reselection preserved");
        quick.Refresh(new[]{selected,selected},new CenterItem[0]);
        Check(quick.Devices.SelectedItem==null,"ambiguous inventory clears target");
        ui.Window.Close();Flush();
        var mock=new MockBackend{Data="[]"};Start(mock);Go("Dashboard");
        Check(!Get<Button>("CheckExit").IsEnabled && Label("HealthTitle").Contains("没有"),"no available card");
        Shot("home-empty");
        mock.Data=Rows(Row(First,true));change.Invoke(ui,null);ui.PollAdapters(true);Await(ui.Current);
        Check(Get<Button>("CheckExit").IsEnabled && Label("StageLink")=="已选路","reconnect on dashboard");
        ui.Window.Close();Flush();
    }
}
