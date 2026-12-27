using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Web.Script.Serialization;

internal static partial class NetworkChecks
{
    private static NetworkForm ui;
    private static string output;
    private static int checks;
    private static T Get<T>(string id) where T:class { return ui.C<T>(id); }
    private static string Label(string id) { return Get<TextBlock>(id).Text; }
    private static void Check(bool ok,string name)
    {
        if(!ok) throw new InvalidOperationException("Check failed: "+name);
        checks++;
    }
    private static void Flush()
    {
        ui.Window.UpdateLayout();
        ui.Window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate { }));
        ui.Window.UpdateLayout();
    }
    private static void Await(Task task)
    {
        var end=DateTime.UtcNow.AddSeconds(6);
        while(!task.IsCompleted && DateTime.UtcNow<end)
        {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(15)};
            timer.Tick+=delegate { timer.Stop(); frame.Continue=false; };
            timer.Start(); Dispatcher.PushFrame(frame);
        }
        if(!task.IsCompleted) throw new TimeoutException();
        task.GetAwaiter().GetResult();
        Flush();
    }
    private static void Click(string id,bool wait=true)
    {
        var b=Get<Button>(id);
        if(!b.IsVisible || !b.IsEnabled) throw new InvalidOperationException("Unavailable "+id);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(wait) Await(ui.Current); else Flush();
    }
    private static void Go(string id) { Get<RadioButton>(id).IsChecked=true; Flush(); }
    private static void Select(string id,int i)
    {
        var l=Get<ListBox>(id); l.SelectedIndex=i;
        if(i>=0) l.ScrollIntoView(l.SelectedItem);
        Flush();
    }
    private static void Place(Window w)
    {
        w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.ShowInTaskbar=false; w.ShowActivated=false;
        w.Left=-15000; w.Top=-15000; w.Show();
    }
    private static void Start(INetworkBackend backend)
    {
        ui=new NetworkForm(backend,true);
        Place(ui.Window);
        Flush(); Await(ui.Current);
        Check(Get<RadioButton>("Dashboard").IsChecked==true,"dashboard on launch");
        Go("Devices");
    }
    private static void Size(double w,double h)
    {
        ui.Window.Width=w; ui.Window.Height=h; Flush();
    }
    private static void InWindow(string id)
    {
        var c=Get<FrameworkElement>(id);
        var root=Get<Grid>("Root");
        var point=c.TranslatePoint(new Point(),root);
        Check(c.IsVisible && point.X>=-1 && point.Y>=-1 && point.X+c.ActualWidth<=root.ActualWidth+1 && point.Y+c.ActualHeight<=root.ActualHeight+1,"inside "+id);
    }
    private static void Shot(string name,double scale=1.0)
    {
        Flush();
        var root=Get<Grid>("Root");
        Console.WriteLine(name+" "+root.ActualWidth.ToString("F0")+" x "+root.ActualHeight.ToString("F0")+" over="+Get<ScrollViewer>("DetailScroll").ScrollableHeight);
        if(output==null) return;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*scale),(int)Math.Ceiling(root.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc=new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var file=File.Create(Path.Combine(output,"network-"+name+".png"))) enc.Save(file);
    }
    private static void Layout()
    {
        Start(new SampleBackend());
        Size(942,710);
        Shot("default",1.25);
        Check(ui.Selected!=null && ui.Selected.Recommended,"recommended");
        InWindow("Guide"); Click("Guide");
        Check(Get<TextBox>("ReportText").Text.Contains("网管 · HeiWANGGUAN "+ReleaseIdentity.Version) && Get<TextBox>("ReportText").Text.Contains("本地数据与迁移") && Get<TextBox>("ReportText").Text.Contains("协议设置"),"guide embedded in single exe");
        Shot("guide"); PressEscape(); Check(!Get<Grid>("Overlay").IsVisible,"escape leaves guide");
        Click("CheckAdapter");
        Shot("result",1.25);
        Click("Expand"); Shot("full");
        Click("CloseReport");
        Click("RepairAdapter"); Shot("confirm"); Click("Cancel");
        Size(942,611); Shot("medium");
        Size(870,450);
        Shot("small",1.5);
        InWindow("CheckAdapter"); InWindow("RepairAdapter"); InWindow("LocateAdapter"); InWindow("Expand");
        Size(689,460); Shot("narrow");
        Size(530,432); Shot("minimum");
        Check(Get<ScrollViewer>("DetailScroll").ScrollableHeight<=1,"compact actions");
        Size(520,382); Shot("smallest");
        foreach(string btn in AdapterActions.Buttons.Values) {
            if(new[]{"ForwardOff","EnableIPv6","AutoMetric"}.Contains(btn))
                Check(Get<Button>(btn).Visibility==Visibility.Collapsed,"redundant action collapsed "+btn);
            else InWindow(btn);
        }
        Scope(true);
        foreach(string btn in AdapterActions.Buttons.Values) InWindow(btn);
        Scope(false);
        Check(Get<ScrollViewer>("DetailScroll").ScrollableHeight<=1,"smallest actions");
        InWindow("CheckAdapter"); InWindow("RepairAdapter"); InWindow("Expand"); InWindow("LocateAdapter");
        Size(942,611);
        Go("Tools"); Click("RunTool"); Shot("proxy",1.25);
        Select("ToolList",1); Click("RunTool"); Shot("last");
        Select("ToolList",2); Click("RunTool"); Shot("last-deep");
        Select("ToolList",3); Click("RunTool"); Shot("last-adapters");
        Check(Get<TextBox>("OperationOutput").Text.Contains("设备 3 / 3"),"reinstall history entry");
        Select("ToolList",4); Click("RunTool");
        var history=Get<ComboBox>("HistoryChoice");
        Check(history.IsVisible && history.Items.Count==3 && history.SelectedIndex==0,"history choices");
        history.SelectedIndex=1; Flush();
        Check(Get<TextBox>("OperationOutput").Text=="" && Get<Button>("RunTool").Content.ToString().Contains("选中"),"new history item uncached");
        Click("RunTool");
        Check(Get<TextBox>("OperationOutput").Text.Contains("20261219-130405-aabbccdd"),"select history item by id");
        Shot("history");
        history.SelectedIndex=2; Flush();
        Check(Get<TextBox>("OperationOutput").Text=="","new history item never shows previous output");
        Click("RunTool");
        Check(Get<TextBox>("OperationOutput").Text.Contains("20261218-093012-1234abcd"),"second history id");
        Size(520,382); Shot("history-small"); InWindow("RunTool");
        Check(Get<ScrollViewer>("DetailScroll").ScrollableHeight<=1,"minimum window history actions"); Size(942,611);
        Go("Reset"); Select("ModeList",2); Shot("system",1.25);
        Click("Review"); Shot("token",1.25); Click("Cancel");
        Size(710,450); Select("ModeList",3);
        Click("Review"); Shot("small-confirm"); Click("Cancel");
        ui.Window.Close();
    }

    private static readonly Guid First = new Guid("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Second = new Guid("22222222-2222-4222-8222-222222222222");
    private static object Row(Guid id,bool recommended,string name="以太网",string ip="192.0.2.10",string model="模拟有线接口",string v6="Enabled")
    {
        return new {Guid=id.ToString(),Name=name,Description=model,Status="Up",LinkSpeed="1 Gbps",
            IPv4=ip,Gateway="192.0.2.1",Metric=15,Recommended=recommended,HasIPv4=true,IPv6Binding=v6,Kind="物理",Index=7,Forwarding="Enabled"};
    }
    private static string Rows(params object[] items){return new JavaScriptSerializer().Serialize(items);}
    private sealed class MockBackend : INetworkBackend,IReadControl
    {
        internal string Data=Rows(Row(First,true),Row(Second,false,"WLAN"));
        internal List<Operation> Calls=new List<Operation>();
        internal Guid? LastId;
        internal string LastConfirmation;
        internal Operation? Fail;
        internal bool Hold, BreakRefresh, IncompleteLog, AllowCancel;
        internal int CancelAttempts;
        private volatile bool cancelled;
        public bool TryCancelRead() {
            CancelAttempts++;
            if (!AllowCancel || !Hold) return false;
            cancelled=true; Release.Set(); return true;
        }
        internal Action<string> Late;
        internal readonly System.Threading.ManualResetEventSlim Release=new System.Threading.ManualResetEventSlim(false);
        internal Guid[] LastBatch;
        internal Action<Operation,Guid?> OnJob;
        internal Func<Operation,Guid?,Result> Reply;
        public Result RunBatch(Operation job,Guid[] ids,int? metric=null)
        {
            LastBatch=ids;
            return Run(job,null,"",metric);
        }
        public Result Run(Operation job,Guid? id,string confirmation,int? metric=null,Action<string> progress=null)
        {
            if(progress!=null && Hold)
            {
                Late=progress;
                progress("[进度] 正在创建并校验本次备份");
                progress("[备份] 已通过完整性校验");
                progress("[进度 8/11] 正在重置 IPv4");
                progress("[权限] 已核对 NSI 26 临时权限");
                progress("[IPv4] 正在重置 路由，完成!");
                progress("[权限] 已核对原权限，无临时授权残留。");
                progress("[进度 9/11] IPv4 阶段结束，正在保存系统跟踪文件，可能需要数十秒");
                progress("[进度 12/0] 无效进度"); // malformed counters cannot break or replace the phase
            }
            if(Hold && !Release.Wait(12000)) throw new TimeoutException();
            if(cancelled) { cancelled=false; throw new OperationCanceledException(); }
            Calls.Add(job);
            if(job==Fail) return new Result { Code=19,Err=job==Operation.Trace?"[失败] IPv4 重置\r\n拒绝访问。":"本次未完成" };
            if(job==Operation.Inventory) return new Result { Out=Data };
            LastId=id; LastConfirmation=confirmation;
            if (OnJob!=null) OnJob(job,id);
            if (Reply!=null) {
                Result value=Reply(job,id);
                if (value!=null) return value;
            }
            if (job==Operation.Repair && BreakRefresh) Fail=Operation.Inventory;
            if (job==Operation.Proxy) return new Result { Out=@"{""WindowsDefaultUserProxy"":{""ManualProxyEnabled"":false,""PacEnabled"":true,""AutoDetectEnabled"":false},""WinHttpDefaultDirect"":false,""ProxyEnvironmentVariableCounts"":{""User"":1,""Machine"":2,""Process"":3}}"+"\r\n完成" };
            if(job==Operation.Trace && IncompleteLog) return new Result { Code=1,Out="[进度] 正在准备\r\n[核对] IPv4 已识别 7 个子项，明确失败 0 个。\r\n[未核实] 重置 TCP/IP 协议栈 IPv4 输出或日志未通过完整性核对（netsh 原始退出码 0）。请核对 tcpip-reset.log 和 reset.log，勿连续重置。" };
            if(job==Operation.Trace) return new Result { Out="[进度] 正在准备\r\n[核对] IPv4 7/7 个子项已按完整输出核实。netsh 原始退出码 1。\r\n执行结束，所有已执行的步骤均成功。" };
            return new Result { Out=job.ToString()+" "+id };
        }
    }
    private static void Models()
    {
        var a=Adapter.ParseInventory(Rows(Row(First,true),Row(Second,false)));
        Check(a.Count==2 && a[0].Id==First && a[0].Online,"inventory");
        Check(Adapter.ParseInventory("\ufeff{\"Adapters\":"+Rows(Row(First,false))+"}")[0].Metric=="15","wrapper and BOM");
        Check(Adapter.ParseInventory(new JavaScriptSerializer().Serialize(Row(First,false))).Count==1,"single dictionary");
        foreach(string bad in new[]{"","null","{}","[{}]","[{\"Guid\":\"bad\"}]",Rows(Row(First,true),Row(First,true)),Rows(Row(Guid.Empty,true))})
        {
            try { Adapter.ParseInventory(bad); throw new Exception("invalid row accepted"); }
            catch(InvalidDataException){checks++;}
        }
        Check(ResetOptions.FormatCheck("unstructured")=="unstructured","no dropped report");
        Check(!ResetOptions.Accepts(Operation.Check,""),"no read as reset");
        Check(!ResetOptions.Accepts(Operation.Reinstall,"reinstall"),"exact confirmation");
        Check(!ResetOptions.Accepts(Operation.Trace,"RESET"),"token matches selected action");
    }

    private static void SelectionAndChanges()
    {
        var b=new MockBackend(); Start(b);
        Check(b.Calls.SequenceEqual(new[]{Operation.Inventory}),"startup inventory only");
        Check(ui.Selected.Id==First,"initial selection");
        Click("CheckAdapter");
        Check(b.LastId==First && Get<TextBox>("OperationOutput").Text.Contains(First.ToString()),"check forwarded id");
        Select("AdapterList",1);
        Check(!Get<Button>("Expand").IsEnabled && Get<TextBox>("OperationOutput").Text=="","no stale report");
        Select("AdapterList",0);
        Check(Get<Button>("Expand").IsEnabled,"per-card report");
        Get<TextBox>("Filter").Text="WLAN"; Flush();
        Check(ui.Selected==null && !Get<Button>("RepairAdapter").IsEnabled,"filter clears target");
        Click("ClearFilter");
        Check(ui.Selected.Id==First,"filter clear restores same device");
        Select("AdapterList",1);
        b.Data=Rows(Row(Second,false,"WLAN"),Row(First,true));
        Click("RefreshAdapters");
        Check(ui.Selected.Id==Second && !Get<Button>("Expand").IsEnabled,"retain by GUID after reorder, invalidate reports");
        b.Data=Rows(Row(First,true));
        Click("RefreshAdapters");
        Check(ui.Selected==null && !Get<Button>("CheckAdapter").IsEnabled,"missing old device is not substituted");
        b.Data=Rows(Row(First,true),Row(Second,true));
        Click("LocateAdapter");
        Check(ui.Selected==null,"ambiguous recommendations");
        b.Data="[]"; Click("RefreshAdapters"); Shot("empty");
        Check(Get<TextBlock>("EmptyList").IsVisible && ui.Selected==null,"empty inventory");
        string longName=String.Concat(Enumerable.Repeat("有线扩展坞接口",13));
        b.Data=Rows(Row(First,true,longName,"192.0.2.24, 192.0.2.25",longName),Row(Second,false,"网卡 2"));
        Click("LocateAdapter"); Size(720,470); Shot("long");
        Check(ui.Selected.Id==First && Get<TextBlock>("DeviceName").ToolTip.ToString()==longName,"long tooltip");
        Click("RepairAdapter"); Shot("long-confirm");
        Check(Get<TextBlock>("ReviewTarget").Text.Contains(First.ToString()),"confirmation shows GUID");
        Click("Cancel");
        Check(!b.Calls.Contains(Operation.Repair),"cancel repair");
        Click("RepairAdapter");
        b.Data=Rows(Row(Second,true,longName));
        Click("Approve");
        Check(ui.Selected==null && !b.Calls.Contains(Operation.Repair),"device substituted under same name");
        b.Data=Rows(Row(First,true));
        Click("LocateAdapter"); Click("RepairAdapter");
        b.Data=Rows(Row(First,true,"以太网","192.0.2.35"));
        Click("Approve");
        Check(ui.Selected.IPv4=="192.0.2.35" && !b.Calls.Contains(Operation.Repair),"new address requires consent");
        Click("RepairAdapter"); Click("Approve");
        Check(b.Calls.Count(x=>x==Operation.Repair)==1 && b.LastId==First,"repair only selected id");
        Check(b.Calls.Skip(b.Calls.Count-3).SequenceEqual(new[]{Operation.Inventory,Operation.Repair,Operation.Inventory}),"revalidate and refresh");
        b.BreakRefresh=true;
        Click("RepairAdapter"); Click("Approve");
        Check(ui.Selected==null && !Get<Button>("RepairAdapter").IsEnabled && Label("OperationStatus").Contains("刷新失败"),"failure after write");
        b.Fail=null; b.BreakRefresh=false; b.Data=Rows(Row(First,true),Row(First,true));
        Click("LocateAdapter");
        Check(!Get<Button>("CheckAdapter").IsEnabled && Get<TextBox>("OperationOutput").Text.Contains("重复"),"invalid duplicate GUID");
        b.Data=Rows(Row(Second,true)); Click("LocateAdapter");
        b.Fail=Operation.Check; Click("CheckAdapter"); Shot("failure");
        Check(Get<TextBox>("OperationOutput").Text.Contains("19") && !OperationGate.IsBusy,"error and release");
        ui.Window.Close();
    }

    private static void PressEscape()
    {
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(ui.Window),Environment.TickCount,Key.Escape);
        key.RoutedEvent=Keyboard.PreviewKeyDownEvent;
        ui.Window.RaiseEvent(key); Flush();
    }
    private static void CancelReads()
    {
        var b=new MockBackend(); Start(b);
        b.Hold=true;
        Click("RefreshAdapters",false);
        Check(Get<TextBox>("Filter").IsEnabled && Get<ListBox>("AdapterList").IsEnabled && !Get<Button>("RefreshAdapters").IsEnabled &&
            !Get<Button>("RepairAdapter").IsEnabled,"refresh permits browsing but never mutations or re-entry");
        Get<TextBox>("Filter").Text="WLAN";
        Select("AdapterList",0);
        Check(ui.Selected!=null && ui.Selected.Id==Second && Label("OperationStatus").Contains("正在读取"),"filter and selection during refresh");
        b.Hold=false; b.Release.Set(); Await(ui.Current);
        Check(ui.Selected.Id==Second && Get<TextBox>("Filter").Text=="WLAN" && Get<Button>("Configure").IsEnabled,"retain new selection on refresh");
        Get<TextBox>("Filter").Clear(); Click("LocateAdapter");
        b.Release.Reset(); b.AllowCancel=true; b.Hold=true;
        Click("CheckAdapter",false); PressEscape(); Await(ui.Current);
        Check(b.CancelAttempts==1 && !ui.Busy && !OperationGate.IsBusy && Label("OperationStatus").Contains("已取消"),"cancel read via Esc");
        b.Hold=false;
        Click("CheckAdapter");
        Check(b.Calls.Last()==Operation.Check && Get<Button>("Expand").IsEnabled,"query usable after cancel");
        Click("ForwardOff");
        b.Release.Reset(); b.Hold=true;
        Click("Approve",false); PressEscape();
        Check(ui.Busy && b.CancelAttempts==1,"do not cancel an in-progress modification via Esc");
        b.Release.Set(); Await(ui.Current);
        Check(b.Calls.Contains(Operation.ForwardOff) && !ui.Busy,"approved operation still completes");
        b.Release.Reset();
        Go("Tools"); Select("ToolList",4); Click("RunTool",false); PressEscape(); Await(ui.Current);
        Check(b.CancelAttempts==2 && !ui.Busy && Label("OperationStatus").Contains("已取消"),"cancel history via Esc");
        ui.Window.Close();
    }
    private static void Operations()
    {
        var b=new MockBackend(); Start(b);
        Check(OperationGate.TryEnter(),"gate acquired");
        Click("CheckAdapter");
        Check(b.Calls.Count==1,"concurrent operation rejected");
        OperationGate.Leave();
        b.Hold=true;
        Click("CheckAdapter",false);
        Check(ui.Busy && !Get<Border>("Left").IsEnabled && !Get<Button>("RepairAdapter").IsEnabled,"block while executing");
        ui.Window.Close(); Flush();
        Check(ui.Window.IsVisible,"do not close during action");
        b.Release.Set(); Await(ui.Current); b.Hold=false;
        Check(!ui.Busy && !OperationGate.IsBusy && Get<Border>("Left").IsEnabled,"re-enable after completion");
        Go("Tools"); Click("RunTool");
        Check(b.Calls.Last()==Operation.Proxy && !b.LastId.HasValue && Get<TextBox>("OperationOutput").Text.Contains("PAC 脚本    启用"),"proxy summary");
        Select("ToolList",1);
        Check(!Get<Button>("Expand").IsEnabled,"separate report");
        Click("RunTool"); Check(b.Calls.Last()==Operation.Last,"last output");
        Select("ToolList",2); Check(!Get<Button>("Expand").IsEnabled,"deep history isolated");
        Click("RunTool"); Check(b.Calls.Last()==Operation.LastDeep && Label("ResultTitle")=="深度重置记录","read-only deep output");
        Select("ToolList",3); Click("RunTool");
        Check(b.Calls.Last()==Operation.LastAdapters && Label("ResultTitle")=="网卡重装记录","adapter history dispatch");
        b.Reply=(op,id)=>op==Operation.History?new Result { Out="20261219-174412-ceac3456    深度重置\r\n../bad    其他\r\n20261219-174412-ceac3456    重复" }:null;
        Select("ToolList",4); Click("RunTool");
        Check(b.Calls.Last()==Operation.History && b.LastConfirmation=="" && Get<ComboBox>("HistoryChoice").Items.Count==2,"history drops invalid and duplicate ids");
        Get<ComboBox>("HistoryChoice").SelectedIndex=1; Flush(); Click("RunTool");
        Check(b.LastConfirmation=="20261219-174412-ceac3456","history passes only selected ID");
        b.Reply=null;
        Go("Reset");
        string[] expected={"","RESET","TRACE","REINSTALL"};
        for(int i=0;i<4;i++)
        {
            Select("ModeList",i); int calls=b.Calls.Count;
            Click("Review");
            Check(Get<Grid>("Overlay").IsVisible && !Get<Grid>("Surface").IsEnabled,"modal holds controls");
            if(i>0)
            {
                var token=Get<TextBox>("Token");
                Check(token.IsVisible && !Get<Button>("Approve").IsEnabled,"empty confirmation disabled");
                foreach(var bad in new[]{expected[i].ToLowerInvariant(),expected[i]+" ",expected[(i+1)%4]})
                {
                    token.Text=bad;
                    Check(!Get<Button>("Approve").IsEnabled,"reject incorrect words");
                }
                token.Text=expected[i];
            }
            Check(Get<Button>("Approve").IsEnabled,"exact confirmation accepted");
            Click("Cancel");
            Check(b.Calls.Count==calls && Get<TextBox>("Token").Text=="","cancel without action");
            Click("Review");
            if(i>0) Get<TextBox>("Token").Text=expected[i];
            Click("Approve");
            Check(Get<TextBox>("OperationOutput").Text.Contains("修复前后对比"),"local comparison after simulated reset");
            Check(b.Calls.Count==calls+1 && b.LastConfirmation==expected[i] && b.Calls.Last()==ResetOptions.Jobs[i],"one action with correct word");
            Check(!OperationGate.IsBusy && !Get<Grid>("Overlay").IsVisible,"return to workspace");
        }
        Go("Tools"); Check(!Get<Button>("Expand").IsEnabled,"invalidate prior report after system change");
        Go("Devices"); Check(ui.Selected==null && !Get<Button>("RepairAdapter").IsEnabled,"clear stale inventory after system change");
        Click("RefreshAdapters"); Check(ui.Selected!=null,"read after changes");
        Go("Reset"); Select("ModeList",1);
        b.Fail=Operation.Reset;
        Click("Review"); Get<TextBox>("Token").Text="RESET"; Click("Approve");
        Check(Label("OperationStatus").Contains("部分变更") && !OperationGate.IsBusy,"incomplete modification warning");
        ui.Window.Close();
    }

    private static void LiveReset()
    {
        var b=new MockBackend(); Start(b);
        b.Hold=true; b.Fail=Operation.Trace;
        Go("Reset"); Select("ModeList",2);
        Click("Review"); Get<TextBox>("Token").Text="TRACE";
        Click("Approve",false);
        try
        {
            Await(Task.Delay(1350));
            Check(ui.Busy && OperationGate.IsBusy && !ui.Current.IsCompleted && !Get<Border>("Left").IsEnabled,"progress while action blocked");
            Check(Get<StackPanel>("LiveProgress").IsVisible && !Get<Border>("DetailPanel").IsVisible,"live replaces details");
            Check(Label("LivePhase").Contains("正在保存系统跟踪") && Label("LiveCount").Contains("9 / 11"),"phase and completed steps");
            var bar=Get<ProgressBar>("LiveBar");
            Check(!bar.IsIndeterminate && bar.Value==9 && bar.Maximum==11,"real progress fraction");
            Check(Get<TextBox>("OperationOutput").Text.Contains("已核对原权限，无临时授权残留。") && !Get<TextBox>("OperationOutput").Text.Contains("无效进度"),"streamed before return, invalid fraction ignored");
            Check(Label("LiveTime").StartsWith("已用 ") && Label("LiveTime")!="已用 00:00","elapsed while no output");
            Shot("progress",1.25);
            Size(520,382); Shot("small-progress",1.5);
            foreach(string id in new[]{"LivePhase","LiveCount","LiveBar","LiveTime","OperationOutput"}) InWindow(id);
            Check(Get<TextBox>("OperationOutput").ActualHeight>42,"usable log at minimum window");
        }
        finally { b.Release.Set(); }
        Await(ui.Current);
        Check(!ui.Busy && !Get<StackPanel>("LiveProgress").IsVisible && Get<Border>("DetailPanel").IsVisible && Get<Button>("Expand").IsEnabled,"report after error");
        string report=Get<TextBox>("OperationOutput").Text;
        Check(report.StartsWith("[失败]") && report.Contains("拒绝访问") && report.Contains("退出码 19"),"failure summary and original");
        b.Late("[进度 11/11] 过时回调"); Flush();
        Check(Get<TextBox>("OperationOutput").Text==report,"ignore stale updates");
        b.Hold=false; b.Fail=null;
        Click("Review"); Get<TextBox>("Token").Text="TRACE"; Click("Approve");
        Check(!ui.Busy && !Get<StackPanel>("LiveProgress").IsVisible && Get<TextBox>("OperationOutput").Text.StartsWith("[核对] IPv4") && Get<TextBox>("OperationOutput").Text.Contains("完整记录"),"summary before full log after retry");
        report=Get<TextBox>("OperationOutput").Text;
        Check(report.Contains("IPv4 7/7") && report.Contains("原始退出码 1") && !report.Contains("[失败]") &&
            report.IndexOf("原始退出码 1",StringComparison.Ordinal)<report.IndexOf("完整记录",StringComparison.Ordinal),"child code one can accompany verified success");
        Size(942,710); Shot("ipv4-verified",1.25);
        b.IncompleteLog=true;
        Click("Review"); Get<TextBox>("Token").Text="TRACE"; Click("Approve");
        report=Get<TextBox>("OperationOutput").Text;
        Check(report.StartsWith("[未核实]") && report.Contains("tcpip-reset.log") &&
            report.Contains("netsh 原始退出码 0") && report.Contains("重置工具退出码 1") && !report.Contains("[成功]"),"unverified result appears first even with a zero child code");
        Check(!ui.Busy && !Get<StackPanel>("LiveProgress").IsVisible && Get<Button>("Expand").IsEnabled,"incomplete log returns to report");
        Shot("ipv4-unverified",1.25);
        ui.Window.Close();
    }

    private static void Scope(bool all)
    {
        var box=Get<CheckBox>("ApplyAll");
        box.IsChecked=all;
        box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Flush();
    }
    private static void ProtocolChanges()
    {
        Start(new SampleBackend());
        Size(942,710);
        Scope(true);
        Check(!Get<Button>("Configure").IsEnabled,"no all-card DNS or MTU");
        Scope(false);
        Click("Configure");
        var selector=Get<ComboBox>("ProtocolChoice");
        var field=Get<TextBox>("ProtocolInput");
        var automatic=Get<CheckBox>("ProtocolSwitch");
        var approve=Get<Button>("Approve");
        Check(selector.Items.Count==6 && automatic.IsChecked==true && !field.IsVisible && !approve.IsEnabled,"current automatic DNS is a no-op");
        var original=(ProtocolOption)selector.SelectedItem;
        var resume=typeof(NetworkForm).GetMethod("RestoreReviewSelection",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        string other=(original.Stamp[0]=='F'?"0":"F")+original.Stamp.Substring(1);
        Check(!(bool)resume.Invoke(ui,new object[]{Operation.Configure,original.Key+"|"+other+"|192.0.2.253"}),"reject stale ordinary-user protocol draft");
        Check((bool)resume.Invoke(ui,new object[]{Operation.Configure,original.Key+"|"+original.Stamp+"|192.0.2.253"}) &&
            Label("ReviewTarget").Contains("192.0.2.253") && Label("ReviewTarget").Contains("192.0.2.53"),"fresh draft needs independent confirmation with before and after values");
        Click("Cancel"); Click("Configure");
        Check(automatic.IsChecked==true && !approve.IsEnabled,"returning from handoff did not write DNS");
        automatic.IsChecked=false; automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        foreach (string invalid in new[]{"","10.1","0177.0.0.1","2001:db8::1","0.0.0.0","239.0.0.1","1.0.0.1,1.0.0.1","192.0.2.1,","foo && bar","1.1.1.1,2.2.2.2,3.3.3.3,4.4.4.4,5.5.5.5"}) {
            field.Text=invalid; Check(!approve.IsEnabled,"invalid DNS "+invalid);
        }
        field.Text="192.0.2.11， 192.0.2.12"; Shot("dns",1.25);
        Click("Approve");
        Check(!field.IsVisible && Label("ReviewTarget").Contains("192.0.2.11，192.0.2.12") && Label("ReviewTarget").Contains("192.0.2.53"),"review contains original and requested DNS");
        Shot("dns-confirm",1.25); Click("Cancel"); Click("Configure");
        Check(automatic.IsChecked==true && !approve.IsEnabled,"review cancellation preserves automatic setting");
        automatic.IsChecked=false; automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        field.Text="192.0.2.11,192.0.2.12"; Click("Approve"); Click("Approve");
        Check(Get<TextBox>("OperationOutput").Text.Contains("192.0.2.11"),"simulated DNS changed");
        Click("Configure");
        Check(field.Text=="192.0.2.11,192.0.2.12" && !approve.IsEnabled,"readback manually configured DNS");
        automatic.IsChecked=true; automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Click("Approve"); Click("Approve"); Click("Configure");
        Check(automatic.IsChecked==true,"reset to automatic");
        selector.SelectedIndex=1; Flush();
        Check(field.Text=="1500" && !automatic.IsVisible,"IPv4 MTU current value");
        foreach (string invalid in new[]{"575","65536","0","+576","900.1","1e4"}) {field.Text=invalid;Check(!approve.IsEnabled,"invalid MTU "+invalid);}
        field.Text="576"; Check(approve.IsEnabled,"IPv4 lower bound");
        selector.SelectedIndex=2; Flush();
        Check(field.Text=="2001:db8::53" && !approve.IsEnabled,"v6 independent of v4");
        foreach (string invalid in new[]{"192.0.2.11","::","ff02::1","fe80::1%5","::ffff:192.0.2.11","::1,0:0:0:0:0:0:0:1"}) { field.Text=invalid;Check(!approve.IsEnabled,"invalid IPv6 DNS "+invalid); }
        field.Text="2001:0DB8:0:0::12,2001:db8::13"; Check(approve.IsEnabled,"normalize IPv6 DNS");
        selector.SelectedIndex=3;
        field.Text="1279"; Check(!approve.IsEnabled,"minimum IPv6 MTU");
        field.Text="1280"; Check(approve.IsEnabled,"IPv6 lower bound");
        field.Text="1420"; Shot("mtu"); Size(520,382); field.BringIntoView(); Shot("mtu-small");
        InWindow("Approve"); InWindow("Cancel");
        Click("Approve"); Shot("mtu-confirm-small");
        Check(Label("ReviewTarget").Contains("1420") && Label("ConfirmTitle").Contains("IPv6"),"MTU confirmation scope");
        Click("Approve"); Click("Configure"); selector.SelectedIndex=3;
        Check(field.Text=="1420" && !approve.IsEnabled,"MTU readback");
        selector.SelectedIndex=1; Check(field.Text=="1500","IPv4 preserved");
        Size(942,710);
        selector.SelectedIndex=4; Flush();
        Check(automatic.IsChecked==true && !field.IsVisible && !approve.IsEnabled,"IPv6 auto metric initially inherited");
        automatic.IsChecked=false; automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        field.Text="0"; Check(!approve.IsEnabled,"IPv6 invalid zero");
        field.Text="13"; Shot("metric-v6");
        Click("Approve"); Click("Approve"); Click("Configure"); selector.SelectedIndex=4; Flush();
        Check(ui.Selected.Metric=="25" && field.Text=="13" && !approve.IsEnabled,"IPv6 metric preserves IPv4");
        selector.SelectedIndex=5; Flush();
        Check(automatic.IsChecked==false && !field.IsVisible && !approve.IsEnabled,"IPv6 forwarding initially off");
        automatic.IsChecked=true; automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Click("Approve"); Shot("forward-v6");
        Check(Label("ReviewTarget").Contains("已开启"),"IPv6 forwarding confirmation");
        Click("Approve"); Click("Configure"); selector.SelectedIndex=5; Flush();
        Check(automatic.IsChecked==true && !approve.IsEnabled && ui.Selected.Forwarding=="Disabled","IPv6 forwarding independent");
        selector.SelectedIndex=4; Check(field.Text=="13","IPv6 metric unchanged");
        Click("Cancel"); Size(942,710); Click("LockIPv6"); Click("Approve"); Click("Configure"); selector.SelectedIndex=2;
        Check(!field.IsVisible && !approve.IsEnabled && Label("ProtocolCurrent").Contains("没有可用接口"),"unavailable family disabled");
        Click("Cancel"); ui.Window.Close();
        var b=new MockBackend();
        b.Reply=(op,id)=>op==Operation.Options?new Result{Out="[]"}:null;
        Start(b); Click("Configure");
        Check(!Get<Grid>("Overlay").IsVisible && !b.Calls.Contains(Operation.Configure),"malformed options cannot authorize writes");
        ui.Window.Close();
    }

    private static void AdapterButtons()
    {
        Start(new SampleBackend());
        Click("ForwardOn"); Click("Approve");
        Check(ui.Selected.Forwarding=="Enabled" && ui.Selected.Metric=="25" && ui.Selected.IPv6Binding=="Enabled","enable IPv4 only");
        Check(Get<TextBox>("OperationOutput").Text.Contains("修复前后对比"),"local comparison after manual change");
        var input=Get<TextBox>("ManualMetric");
        foreach(string invalid in new[]{"","-1","0","10000","2.5","5e1","+7","10,42"})
        {
            input.Text=invalid; Click("SetMetric");
            Check(!Get<Grid>("Overlay").IsVisible && ui.Selected.Metric=="25" && Label("OperationStatus").Contains("9999"),"invalid priority never reaches review");
        }
        input.Text="17"; Click("SetMetric"); Shot("metric-confirm");
        Check(Label("ConfirmBody").Contains("手动跃点 17") && !Get<CheckBox>("KeepWatching").IsVisible,"manual priority confirmed");
        Click("Cancel");
        Check(ui.Selected.Metric=="25" && input.Text=="17","cancel preserves actual state and typed value");
        Click("SetMetric"); Click("Approve");
        Check(ui.Selected.Metric=="17" && ui.Selected.AutomaticMetric=="Disabled" && ui.Selected.Forwarding=="Enabled" && ui.Selected.IPv6Binding=="Enabled","custom priority separate from forwarding");
        Click("AutoMetric"); Click("Approve");
        Check(ui.Selected.Metric=="25" && ui.Selected.AutomaticMetric=="Enabled" && ui.Selected.Forwarding=="Enabled","restore automatic only");
        input.Text="45"; Select("AdapterList",1);
        Check(input.Text=="35","new card never inherits typed metric");
        Select("AdapterList",0);
        Click("ForwardOff"); Click("Approve");
        Check(ui.Selected.Forwarding=="Disabled" && ui.Selected.Metric=="25","disable without metric change");
        Click("LockIPv6"); Check(Get<CheckBox>("KeepWatching").IsChecked!=true,"new policy requires opt-in");
        Click("Approve");
        Check(ui.Selected.IPv6Binding=="Disabled" && ui.Selected.Forwarding=="Disabled","binding only");
        Click("EnableIPv6"); Click("Approve");
        Check(ui.Selected.IPv6Binding=="Enabled","enable binding");
        Click("RepairAdapter"); Click("Approve");
        Check(ui.Selected.Metric=="5" && ui.Selected.AutomaticMetric=="Disabled" && ui.Selected.IPv6Binding=="Enabled","repair is independent");
        Click("BackupAdapter");
        Check(Get<TextBox>("OperationOutput").Text.Contains("备份") && ui.Selected.Metric=="5","independent backup");
        Scope(true); Check(!Get<Button>("RestoreMetric").IsEnabled,"cannot restore across adapters");
        Scope(false); Click("RestoreMetric");
        var options=Get<ComboBox>("BackupChoice");
        Check(options.IsVisible && options.Items.Count==2 && !Get<Button>("Approve").IsEnabled,"explicit backup choice required");
        options.SelectedIndex=0; Flush();
        Check(Label("BackupNote").Contains("手动 0") && Label("BackupNote").Contains("持久 自动") && Get<Button>("Approve").IsEnabled,"restorable zero displayed");
        Shot("restore",1.25);
        Click("Cancel"); Check(ui.Selected.Metric=="5","preview never writes");
        Click("RestoreMetric"); Check(!Get<Button>("Approve").IsEnabled,"no stale confirmation");
        options.SelectedIndex=0; Flush(); Click("Approve");
        Check(ui.Selected.Metric=="0" && ui.Selected.SavedAutomatic=="Enabled" && ui.Selected.IPv6Binding=="Enabled" && ui.Selected.Forwarding=="Disabled","restore independent stores only");
        Size(520,382); Click("RestoreMetric"); options.SelectedIndex=1; Flush(); Shot("restore-small");
        InWindow("Approve"); Click("Cancel");
        ui.Window.Close();

        var b=new MockBackend();
        Start(b);
        Click("RestoreMetric");
        Check(!Get<Grid>("Overlay").IsVisible && !b.Calls.Contains(Operation.RestoreMetric) && Label("OperationStatus").Contains("未找到"),"no backup no write");
        Click("ForwardOn");
        b.Data=Rows(Row(First,true,"以太网","192.0.2.10","模拟有线接口","Disabled"));
        Click("Approve");
        Check(!b.Calls.Contains(Operation.ForwardOn) && ui.Selected.IPv6Binding=="Disabled","changed binding needs new review");
        b.Fail=Operation.ForwardOff;
        Click("ForwardOff"); Click("Approve");
        Check(ui.Selected.Id==First && Get<Button>("BackupAdapter").IsEnabled && Get<TextBox>("OperationOutput").Text.Contains("19"),"failed operation retains refreshed targets and reason");
        b.Fail=null;
        b.Data=Rows(Row(First,true),Row(Second,false,"WLAN"),new { Guid=Guid.NewGuid().ToString(),Name="无绑定",HasIPv4=false,IPv6Binding="Unavailable" });
        Click("RefreshAdapters");
        Get<TextBox>("Filter").Text="WLAN";
        Scope(true);
        Check(Get<Button>("RepairAdapter").IsEnabled && Label("DeviceName").Contains("3"),"explicit all not limited by filter");
        Click("LockIPv6");
        Check(Label("ReviewTarget").Contains("2 / 3") && Label("ReviewTarget").Contains("无绑定") && Label("WatchLabel").Contains("以后接入"),"batch exclusions and future scope");
        Shot("batch-confirm");
        b.Data=Rows(Row(First,true),Row(Guid.NewGuid(),false,"WLAN"));
        Click("Approve");
        Check(!b.Calls.Contains(Operation.LockIPv6),"batch replacement before submit requires re-confirmation");
        Click("ClearFilter");
        b.Data=Rows(Row(First,true),Row(Second,false,"WLAN"));
        Click("RefreshAdapters");
        Get<TextBox>("ManualMetric").Text="8"; Click("SetMetric");
        Check(Label("ConfirmBody").Contains("所有适用网卡统一设为手动跃点 8"),"all scope metric warning");
        Click("Cancel");
        Click("BackupAdapter");
        Check(b.LastBatch.SequenceEqual(new[]{First,Second}) && b.Calls.Last()==Operation.Backup,"explicit GUID batch backup");
        Click("LockIPv6");
        Get<CheckBox>("KeepWatching").IsChecked=true;
        b.OnJob=delegate(Operation op,Guid? id) {
            if(op==Operation.LockIPv6) b.Data=Rows(Row(First,true,"以太网","192.0.2.10","模拟有线接口","Disabled"),
                Row(Second,false,"WLAN","192.0.2.10","模拟有线接口","Disabled"));
        };
        Click("Approve");
        Check(b.LastBatch.SequenceEqual(new[]{First,Second}) && Get<Button>("StopGuard").IsVisible,"session maintenance on approved batch");
        int n=b.Calls.Count(x=>x==Operation.LockIPv6);
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.Calls.Count(x=>x==Operation.LockIPv6)==n,"no write on steady state");
        var replacement=Guid.NewGuid();
        b.Data=Rows(Row(replacement,false,"WLAN"));
        b.OnJob=delegate(Operation op,Guid? id) {
            if(op==Operation.LockIPv6) b.Data=Rows(Row(replacement,false,"WLAN","192.0.2.10","模拟有线接口","Disabled"));
        };
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.Calls.Count(x=>x==Operation.LockIPv6)==n+1 && b.LastId==replacement,"all scope follows newly arrived card");
        Click("EnableIPv6"); Click("Approve");
        Check(!Get<Button>("StopGuard").IsVisible,"manual enable cancels conflicting rule");
        Scope(false);
        b.OnJob=null;
        b.Data=Rows(Row(First,true)); Click("LocateAdapter");
        Click("RepairAdapter"); Get<CheckBox>("KeepWatching").IsChecked=true; Click("Approve");
        n=b.Calls.Count(x=>x==Operation.Repair);
        b.Data=Rows(Row(Second,true)); ui.PollAdapters(true); Await(ui.Current);
        Check(ui.Selected==null && b.Calls.Count(x=>x==Operation.Repair)==n,"single-card guard never follows a new GUID");
        b.Data=Rows(Row(First,true)); b.Fail=Operation.Repair;
        ui.PollAdapters(true); Await(ui.Current);
        Check(!Get<Button>("StopGuard").IsVisible && b.Calls.Count(x=>x==Operation.Repair)==n+1,"guard stops on verification failure");
        b.Fail=null;
        Click("LocateAdapter");
        Click("LockIPv6"); Get<CheckBox>("KeepWatching").IsChecked=true; Click("Approve");
        Click("StopGuard");
        n=b.Calls.Count;
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.Calls.Count==n && !Get<Button>("StopGuard").IsVisible,"stop applies to every session rule");
        Click("RepairAdapter"); Get<CheckBox>("KeepWatching").IsChecked=true; Click("Approve");
        Get<TextBox>("ManualMetric").Text="95"; Click("SetMetric"); Click("Approve");
        Check(!Get<Button>("StopGuard").IsVisible,"custom priority ends competing five-metric guard");
        ui.Window.Close();
    }

    private static object Device(Guid id,bool fixed4,bool bound6)
    {
        return new {Guid=id.ToString(), Name=id==First?"以太网":"WLAN", Status="Up", Recommended=id==First,
            HasIPv4=true, IPv6Binding=bound6?"Enabled":"Disabled", Metric=fixed4?5:21, SavedMetric=fixed4?5:21,
            AutomaticMetric="Disabled",SavedAutomatic="Disabled",Forwarding=fixed4?"Disabled":"Enabled", SavedForwarding="Disabled" };
    }
    private static void Watch(string button)
    {
        Click(button); Get<CheckBox>("KeepWatching").IsChecked=true; Click("Approve");
    }
    private static void Isolation()
    {
        var b=new MockBackend();
        b.Data=Rows(new {Guid=First.ToString(),Name="局部缺失",HasIPv4=true,Recommended=true,MetricIssue="跃点原值未核实",Forwarding="Enabled",IPv6Binding="Enabled"},
            new {Guid=Second.ToString(),Name="只支持 IPv4",HasIPv4=true,Forwarding="Disabled",IPv6Issue="IPv6 绑定冲突",IPv6Binding="Unavailable"});
        Start(b);
        Check(!Get<Button>("SetMetric").IsEnabled && !Get<Button>("AutoMetric").IsEnabled && !Get<Button>("RestoreMetric").IsEnabled &&
            !Get<Button>("RepairAdapter").IsEnabled && Get<Button>("ForwardOff").IsEnabled && Get<Button>("LockIPv6").IsEnabled,"unknown metric isolated");
        Check(Label("DeviceModel").Contains("跃点原值未核实"),"partial state reason visible");
        Shot("partial");
        Select("AdapterList",1);
        Check(!Get<Button>("LockIPv6").IsEnabled && Get<Button>("AutoMetric").IsEnabled,"binding conflict isolated");
        Scope(true); Click("RepairAdapter");
        Check(Label("ReviewTarget").Contains("1 / 2") && Label("ReviewTarget").Contains("跃点原值未核实"),"batch shows excluded card and reason");
        Click("Cancel");
        b.Reply=(op,id)=>op==Operation.Check?new Result { Code=1,Out="测试行\r\n本次共 2 张网卡，检查成功 1，不适用 0，读取失败 1。" }:null;
        Click("CheckAdapter");
        Check(Get<TextBox>("OperationOutput").Text.StartsWith("退出码 1\r\n本次共") && Label("ResultTitle").Contains("未完成"),"partial check is not success");
        b.Reply=null; b.Data=Rows(Device(First,true,false),Device(Second,true,false)); Click("RefreshAdapters");
        Watch("RepairAdapter"); Watch("LockIPv6");
        Check(Get<Button>("StopGuard").ToolTip.ToString().Contains("自动修复") && Get<Button>("StopGuard").ToolTip.ToString().Contains("IPv6"),"two independent rules");
        Click("Expand");
        string report=Get<TextBox>("ReportText").Text;
        int n=b.Calls.Count(x=>x==Operation.LockIPv6);
        b.Data=Rows(Device(First,false,false),Device(Second,true,true));
        b.Fail=Operation.Repair;
        b.OnJob=delegate(Operation job,Guid? id) {
            if(job==Operation.LockIPv6 && id==Second) b.Data=Rows(Device(First,false,false),Device(Second,true,false));
        };
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.Calls.Count(x=>x==Operation.LockIPv6)==n+1 && Get<Button>("StopGuard").ToolTip.ToString().Contains("暂停自动修复"),"other rule continues during expanded report");
        Check(Get<Grid>("Overlay").IsVisible && Get<TextBox>("ReportText").Text==report,"expanded report remains a stable snapshot");
        Click("CloseReport");
        Check(Label("OperationStatus").Contains("其他维护继续"),"partial status");
        Shot("maintenance");
        b.Fail=null;
        b.Data=Rows(Device(First,false,false),Device(Second,false,false));
        b.OnJob=delegate(Operation job,Guid? id) {
            if(job==Operation.Repair && id==Second) b.Data=Rows(Device(First,false,false),Device(Second,true,false));
        };
        int repairs=b.Calls.Count(x=>x==Operation.Repair);
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.Calls.Count(x=>x==Operation.Repair)==repairs+1 && b.LastId==Second,"same rule still protects other adapter");
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.Calls.Count(x=>x==Operation.Repair)==repairs+1,"failed card not retried");
        b.Fail=Operation.Inventory;
        ui.PollAdapters(true); Await(ui.Current);
        Check(Get<Button>("StopGuard").IsVisible && Label("OperationStatus").Contains("稍后"),"temporary inventory failure retains rules");
        b.Fail=null; Click("StopGuard");
        b.OnJob=null;
        b.Reply=(op,id)=>op==Operation.LockIPv6 && !id.HasValue?new Result{Code=1,Out="接口读取失败\r\n[已核实网卡] "+First}:null;
        Watch("LockIPv6");
        Check(Get<Button>("StopGuard").IsVisible && Get<Button>("StopGuard").ToolTip.ToString().Contains("暂停锁定 IPv6 · WLAN"),"first partial activation preserves verified subset");
        b.Reply=null;
        b.Data=Rows(Device(First,false,true),Device(Second,true,true));
        b.OnJob=delegate(Operation job,Guid? id) {
            if(job==Operation.LockIPv6 && id==First) b.Data=Rows(Device(First,false,false),Device(Second,true,true));
        };
        ui.PollAdapters(true); Await(ui.Current);
        Check(b.LastId==First && Get<Button>("StopGuard").IsVisible,"failed card excluded after first batch");
        Click("StopGuard");
        b.Reply=(op,id)=>op==Operation.LockIPv6?new Result{Code=1,Out="[已核实网卡] "+Guid.NewGuid()}:null;
        Watch("LockIPv6");
        Check(!Get<Button>("StopGuard").IsVisible,"unrecognized partial result cannot activate a guard");
        ui.Window.Close();
    }

    private static void CenterShot(CenterForm center,string name)
    {
        Flush(); center.Window.UpdateLayout();
        if(output==null) return;
        var root=center.C<Grid>("CenterRoot");
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc=new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var file=File.Create(Path.Combine(output,"center-"+name+".png"))) enc.Save(file);
    }
    private static void CheckTools()
    {
        var b=new MockBackend();Start(b);
        var before=ui.Selected;var rest=Get<ListBox>("AdapterList").Items[1];
        b.Data=Rows(Row(First,true)).Replace("1 Gbps","100 Mbps").TrimEnd(']')+","+Rows(Row(Second,false,"WLAN")).TrimStart('[');
        var change=typeof(NetworkForm).GetMethod("QueueNetworkChange",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        change.Invoke(ui,null);ui.PollAdapters(true);Await(ui.Current);
        Check(before.SameTarget(ui.Selected) && !before.SameDisplay(ui.Selected) && ui.Selected.Speed=="100 Mbps","link speed alone refreshes");
        Check(Object.ReferenceEquals(rest,Get<ListBox>("AdapterList").Items[1]),"second card retained when first changed");
        var same=ui.Selected;
        change.Invoke(ui,null);ui.PollAdapters(true);Await(ui.Current);
        Check(Object.ReferenceEquals(same,ui.Selected),"unchanged card retained");
        ui.Window.Close();
        var p=new CenterItem{Title="宿舍",Token="local",Values=new Dictionary<string,string>{{"Mode4","auto"},{"Dns6","auto"}},
            Meta=new Dictionary<string,string>{{"Wifi","SECRET_SSID"},{"Binding",First.ToString("D")},{"Device","device_name"},{"Group","住宿"}}};
        string export=ProfileFiles.Export(p);
        Check(!export.Contains("SECRET_SSID") && !export.Contains("device_name") && !export.Contains("local") && !export.Contains(First.ToString()),"portable profile contains no metadata or token");
        var parsed=ProfileFiles.Parse(export);
        Check(parsed.Get("Mode4")=="auto" && parsed.Extra("Group")=="住宿" && parsed.Title=="宿舍","profile JSON roundtrip");
        Check(CenterForm.MatchesProfile(p,new Adapter{Id=First},p.Values) && !CenterForm.MatchesProfile(p,new Adapter{Id=Second},p.Values),"binding-aware recognition");
        bool blocked=false;
        try{ProfileFiles.Parse(export.Replace("\"Dns6\"","\"Command\""));}catch(InvalidDataException){blocked=true;}
        Check(blocked,"unknown profile key");
        string network;
        Check(RouteText.Describe("192.0.2.15/0",out network).Contains("255.255.255.255") && network=="0.0.0.0/0","default network mask");
        Check(RouteText.Describe("2001:db8::12/64",out network).Contains("2001:db8::ffff:ffff:ffff:ffff") && network=="2001:db8::/64","IPv6 range");
        Check(RouteText.Describe("192.0.2.64/255.255.0.255",out network).Contains("连续") && network=="","mask discontinuity");
        var lines=RouteText.Parse("Dest,Hop,Lifetime,Cost\r\n203.0.113.0/24,192.0.2.1,persistent,10\r\n");
        Check(lines[0]=="203.0.113.0/24|192.0.2.1|persistent|10","CSV roundtrip");
        var question=DnsCheck.Question("www.msftconnecttest.com");
        var answer=question.Concat(new byte[]{192,12,0,1,0,1,0,0,0,30,0,4,192,0,2,53}).ToArray();
        answer[2]=129;answer[3]=128;answer[7]=1;
        Check(DnsCheck.Check(question,answer)=="返回 A 记录","DNS positive");
        for(int i=0;i<answer.Length;i++) Check(DnsCheck.Check(question,answer.Take(i).ToArray())!="返回 A 记录","DNS short reply "+i);
        answer[0]^=1;Check(DnsCheck.Check(question,answer)!="返回 A 记录","DNS mismatched reply");
        Check(ProbeSet.HttpResult(false,302,"",25).Issue && ProbeSet.HttpResult(false,200,"login",2).Issue &&
            !ProbeSet.HttpResult(false,200,"Microsoft Connect Test",5).Issue && !ProbeSet.HttpResult(true,200,"",8).Issue,"portal and HTTPS rules");
        var a=new LinkSample{Online=true,Routes="test",State="已连接"};
        a.Devices.Add(First,"模拟一");var z=new LinkSample{State="已断开",Routes="none"};z.Devices.Add(Second,"模拟二");
        Check(z.Changes(a).Count()==4 && a.Changes(z).Any(v=>v.Contains("重新连接")),"new device, removal, disconnect, reconnection and route alert");
        Check(LinkSample.Rate(1048576).EndsWith("MiB/s"),"traffic units");
    }
    private static void ConfigCenter()
    {
        Start(new SampleBackend());
        InWindow("Center");
        var cards=Get<ListBox>("AdapterList").Items.OfType<Adapter>().ToList();
        using(var session=new SampleCenter()) {
            var c=new CenterForm(ui.Window,session,cards,ui.Selected,true);
            Place(c.Window);Flush();Await(c.Current);
            var menu=c.C<ListBox>("Sections");
            Action<string,bool> click=(name,wait)=>{
                var button=c.C<Button>(name);
                Check(button.IsEnabled && button.IsVisible,"center button "+name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(wait) Await(c.Current); else Flush();
            };
            Action<int> open=idx=>{
                menu.SelectedIndex=idx; Flush();
                if(c.Busy) Await(c.Current);
                Check(!c.Busy && c.C<TextBlock>("Heading").Text.Length>0,"center page "+idx);
            };
            CheckUpgradeLogic();
            Check(menu.Items.Count==24,"twenty-four functional pages");
            click("Find",false);c.C<TextBox>("CommandFilter").Text="DHCP";Flush();
            Check(c.C<ListBox>("CommandList").Items.Count>=2 && !c.C<Grid>("Editor").IsEnabled,"search features by keyword");
            CenterShot(c,"commands");click("CloseSearch",false);
            var profiles=c.C<ComboBox>("Profiles");
            Check(profiles.Items.Count==2 && !c.C<TextBox>("Ip4").IsVisible,"profiles and automatic fields");
            CenterShot(c,"address-empty");
            profiles.IsDropDownOpen=true; Flush();
            var popup=profiles.Template.FindName("PART_Popup",profiles) as System.Windows.Controls.Primitives.Popup;
            Check(popup!=null && popup.IsOpen && popup.Child.IsVisible,"scheme picker actually opens");
            profiles.SelectedIndex=0; profiles.IsDropDownOpen=false; Flush();
            Check(c.C<TextBox>("Ip4").IsVisible && c.C<TextBox>("Ip4").Text.Contains("/24"),"load dual addresses");
            CenterShot(c,"address");
            c.C<TextBox>("Ip4").Text="bad";click("Preview",true);
            Check(!c.C<Grid>("Decision").IsVisible && c.C<TextBlock>("Notice").Text.Contains("前缀"),"reject invalid address");
            click("Read",true); click("Preview",true);
            Check(c.C<Grid>("Decision").IsVisible && !c.C<Grid>("Editor").IsEnabled,"preview locks fields");
            CenterShot(c,"preview");click("Decline",false);
            Check(!c.Changed,"cancel has no changes");
            c.C<TextBox>("Ip4").Text="192.0.2.90/24";
            click("Capture",true);
            Check(c.C<Button>("Accept").IsEnabled && c.C<TextBox>("DecisionText").Text.Contains("192.0.2.8/24") &&
                !c.C<TextBox>("DecisionText").Text.Contains("192.0.2.90/24"),"capture reads current state, not draft");
            CenterShot(c,"capture");
            click("Accept",true);
            Check(profiles.Items.Count==3 && c.C<TextBox>("Ip4").Text=="192.0.2.90/24" && !c.Changed,"preserve unsaved draft after capture");
            profiles.SelectedIndex=2;Flush();
            Check(c.C<TextBox>("Ip4").Text.Contains("192.0.2.8/24"),"load captured profile");
            click("RemoveProfile",false);click("Accept",true);
            click("Save",false);
            Check(!c.C<Button>("Accept").IsEnabled,"unnamed disabled");
            c.C<TextBox>("ExtraInput").Text="宿舍"; click("Accept",true);
            Check(profiles.Items.Count==3,"saved simulated profile");
            profiles.SelectedIndex=2; click("RemoveProfile",false);click("Accept",true);
            Check(profiles.Items.Count==2,"deleted simulated profile");
            foreach(bool keep in new[]{false,true}) {
                click("Preview",true);click("Accept",false);
                var until=DateTime.UtcNow.AddSeconds(3);
                while(!c.C<ProgressBar>("Clock").IsVisible && DateTime.UtcNow<until) {Flush();System.Threading.Thread.Sleep(10);}
                Check(c.Busy && c.C<ProgressBar>("Clock").IsVisible,"countdown shown");
                if(!keep) CenterShot(c,"revert");
                click(keep?"Accept":"Decline",true);
                Check(c.Changed && c.C<TextBlock>("Notice").Text.Contains(keep?"已核实":"已回滚"),"decision delivered");
            }
            profiles.SelectedIndex=0;Flush();
            c.C<Expander>("_Manage").IsExpanded=true;c.C<ScrollViewer>("FormScroll").ScrollToHome();Flush();CenterShot(c,"profile-tools");
            c.C<TextBox>("_Search").Text="实验室";Flush();Check(profiles.Items.Count==1,"profile search");
            c.C<TextBox>("_Search").Clear();profiles.SelectedIndex=0;Flush();
            c.C<TextBox>("_Group").Text="实验";c.C<TextBox>("_Rank").Text="1"; c.C<TextBox>("_Wifi").Text="Sample Wi-Fi"; c.C<ComboBox>("_Bind").SelectedIndex=1;
            click("_Update",false);c.C<TextBox>("ExtraInput").Text="改名后的方案";click("Accept",true);
            profiles.SelectedIndex=0;Flush();
            var top=(CenterItem)profiles.SelectedItem;
            Check(top.Title=="改名后的方案" && top.Extra("Group")=="实验" && top.Extra("Rank")=="1" && top.Extra("Wifi")=="Sample Wi-Fi" && top.Extra("Binding")!="","profile edit, binding and rank");
            click("_Copy",false);click("Accept",true);
            Check(profiles.Items.Count==3,"duplicate profile");
        profiles.SelectedIndex=-1;Flush();
        string originalBinding=top.Meta["Binding"];
        top.Meta["Binding"]=Guid.NewGuid().ToString("D");
        profiles.SelectedItem=top;Flush();
        Check(!c.C<Button>("Preview").IsEnabled,"different adapter binding disables preview");
        c.C<TextBox>("_Search").Text="no matching profile";Flush();
        Check(profiles.Items.Count==0 && !c.C<Button>("Preview").IsEnabled,"search never loosens adapter binding");
        click("LoadProfiles",true);
        Check(!c.C<Button>("Preview").IsEnabled,"reload never loosens adapter binding");
        top.Meta["Binding"]=originalBinding;
        profiles.SelectedIndex=-1;profiles.SelectedItem=top;Flush();
        Check(c.C<Button>("Preview").IsEnabled,"explicit reselection restores correct adapter preview");
            click("_ToBundle",false);
            CheckQuickPanel(cards,profiles.Items.Cast<CenterItem>().ToArray());
            for(int i=1;i<menu.Items.Count;i++) {
                open(i);
                if(c.Kind=="Wifi"){
                    var wlan=c.C<ComboBox>("Target");
                    wlan.SelectedItem=wlan.Items.OfType<Adapter>().Single(a=>a.Name=="WLAN");
                    Flush();if(c.Busy)Await(c.Current);
                }
                if(c.Kind=="Dns")click("_PublicResolvers",false);
                if(!new[]{"Driver","Route","Stack","History","OldDevice","Snapshots","Doh"}.Contains(c.Kind)) click("Read",true);
                var list=c.C<ListBox>("Rows");
                if(list.Items.Count>0) {list.SelectedIndex=0;Flush();if(c.Busy)Await(c.Current);}
                if(c.Kind=="Endpoints"){
                    Check(c.C<DataGrid>("_Sockets").Items.Count==3 && !c.C<Button>("Preview").IsVisible,"local endpoint snapshot is read only");
                    CenterShot(c,"endpoints");
                    c.C<TextBox>("_SocketSearch").Text="Browser";Flush();
                    var table=c.C<DataGrid>("_Sockets");table.SelectedIndex=0;Flush();
                    click("_EndpointPath",true);
                    Check(c.Kind=="Paths" && c.C<TextBox>("Targets").Text=="::1","endpoint to local route");
                    click("_ReturnOrigin",false);
                    Check(c.Kind=="Endpoints" && c.C<TextBox>("_SocketSearch").Text=="Browser" && c.C<DataGrid>("_Sockets").SelectedIndex>=0,"connection filter and selection restored");
                    continue;
                }
                if(c.Kind=="Paths") {
                    Check(c.C<TextBox>("Detail").Text.Contains("预演") && c.C<TextBox>("Detail").Text.Contains("/1 分流"),"split routes and preview");
                    Check(!c.C<Button>("Preview").IsVisible,"path preview cannot write");CenterShot(c,c.Kind);continue;
                }
                if(c.Kind=="Quality"){
                    Check(c.C<TextBox>("Detail").Text.Contains("接收错误"),"adapter counters");
                    c.C<ComboBox>("Scope").SelectedIndex=2;Flush();click("Read",true);
                    var stats=c.C<TextBox>("Detail").Text;
                    Check(stats.Contains("P95") && stats.Contains("IPv6") && stats.Contains("MTU") && stats.Contains("TLS") && stats.Contains("抖动"),"dual stack quality steps");
                    Check(!c.C<Button>("Preview").IsVisible,"quality is read only");CenterShot(c,c.Kind);continue;
                }
                if(c.Kind=="Dns"){
                    Check(c.C<TextBox>("Detail").Text.Contains("有效答案") && !c.C<Button>("Preview").IsVisible,"DNS ranking is read only");
                    CenterShot(c,c.Kind);
                    var table=c.C<DataGrid>("_DnsGrid");table.SelectedIndex=0;Flush();
                    c.C<TextBox>("Host").Text="draft.example";Flush();
                    click("_AnswersPath",true);
                    Check(c.Kind=="Paths" && c.C<TextBox>("Targets").Text=="192.0.2.8" && c.C<TextBox>("Detail").Text.Contains("源地址") &&
                        c.C<TextBox>("Detail").Text.Contains("示例域规则"),"analysis uses actual captured answers and effective policy");
                    CenterShot(c,"answer-path");
                    click("_ReturnOrigin",false);
                    Check(c.Kind=="Dns" && c.C<TextBox>("Host").Text=="draft.example" && c.C<DataGrid>("_DnsGrid").SelectedIndex==0,"DNS draft, answer and selection restored");
                    continue;
                }
                if(c.Kind=="DnsCache")Check(list.Items.Count==1,"cache list");
                if(c.Kind=="Proxy"){
                    Check(c.C<TextBox>("Server").Text=="127.0.0.1:7890","proxy row selected");
                    list.SelectedIndex=1;Flush();
                    Check(!c.C<TextBox>("Server").IsVisible && c.C<TextBox>("EnvValue").IsVisible,"per layer fields");
                    list.SelectedIndex=0;Flush();click("_ToBundle",false);
                }
                if(c.Kind=="Bundle"){
                    Check(c.C<ListBox>("_DraftSteps").Items.Count==2,"group collects selected settings");
                    click("_GroupSave",false);c.C<TextBox>("ExtraInput").Text="组合 1";Flush();click("Accept",true);
                    Check(c.C<Button>("_GroupUpdate").IsEnabled,"a saved bundle is selected for further editing");
                    click("_GroupUpdate",false);c.C<TextBox>("ExtraInput").Text="组合更新";Flush();click("Accept",true);
                    Check(c.C<Button>("_GroupUpdate").IsEnabled && c.C<ComboBox>("_BundlePicker").Items.Count==1 &&
                        c.C<ComboBox>("_BundlePicker").SelectedItem.ToString()=="组合更新","the updated bundle keeps its identity");
                    click("_GroupFresh",false);click("_LoadBundle",false);
                    Check(c.C<ListBox>("_DraftSteps").Items.Count==2,"saved steps reloaded");
                }
                if(c.Kind=="Driver"){
                    Check(c.C<ComboBox>("Value").Items.Count==2,"driver choices");
                    list.SelectedIndex=1;Flush();
                    Check(c.C<TextBox>("_VlanId").IsVisible && c.C<TextBox>("_VlanId").Text=="20" && !c.C<ComboBox>("Value").IsVisible,"numeric VLAN choice");
                    CenterShot(c,"vlan");
                    c.C<TextBox>("_VlanId").Text="202";Flush();click("Preview",true);
                    Check(c.C<TextBox>("DecisionText").Text.Contains("202"),"numeric driver choice enters preview");click("Decline",false);
                    list.SelectedIndex=2;Flush();
                    Check(!c.C<TextBox>("_VlanId").IsVisible && !c.C<Button>("Preview").IsEnabled,"unknown VLAN is read-only");
                    list.SelectedIndex=0;Flush();
                    Check(c.C<Button>("Preview").IsEnabled && !c.C<TextBlock>("Notice").Text.Contains("只读"),"return from read-only to choice");
                    click("_Offload",true);Check(list.Items.Count==6,"offload provider detail");
                    list.SelectedIndex=2;Flush();Check(!c.C<Button>("Preview").IsEnabled,"unverified RSC not editable");
                    CenterShot(c,"offload");
                    click("_DriverProps",true);list.SelectedIndex=0;Flush();
                }
                if(c.Kind=="Wifi"){
                    Check(list.Items.Count==3 && c.C<TextBox>("_WifiOrder").Text=="1","ordered profiles");
                    list.SelectedIndex=2;Flush();Check(!c.C<Button>("Preview").IsEnabled,"policy profile immutable");
                    list.SelectedIndex=0;Flush();c.C<ComboBox>("_Preference").SelectedIndex=1;Flush();
                    Check(c.C<ComboBox>("_WifiConnection").IsVisible,"Windows automatic connection preference");
                    c.C<ComboBox>("_WifiConnection").SelectedIndex=1;Flush();
                    CenterShot(c,"wireless");
                }
                if(c.Kind=="Device") {
                    click("Related",true);Check(c.C<ComboBox>("Target").Items.Count==cards.Count+1,"find disabled");
                    c.C<ComboBox>("Target").IsDropDownOpen=false;
                    c.C<ComboBox>("Control").SelectedIndex=3;Flush();
                    Check(c.C<TextBox>("Rename").IsVisible,"rename field");
                }
                if(c.Kind=="Route") {
                    Check(c.C<TextBox>("Cost").Text=="10","route fills cost");
                    c.C<TextBox>("Lookup").Text="203.0.113.7";
                    click("LookupButton",true);
                    Check(c.C<TextBox>("Detail").Text.Contains("203.0.113.7") && c.C<TextBox>("Cost").Text=="10" && list.SelectedIndex==0,
                        "route lookup preserves the editor and selection");
                    CenterShot(c,"route-lookup");
                    list.SelectedIndex=3;Flush();
                    Check(!c.C<Button>("Preview").IsEnabled && c.C<TextBox>("Dest").Text=="","read-only route clears prior editor");
                    click("_NewRoute",false);c.C<TextBox>("Dest").Text="192.0.2.7/255.255.255.0";click("_Normalize",false);
                    Check(c.C<TextBox>("Dest").Text=="192.0.2.0/24","CIDR correction");
                    c.C<TextBox>("_Filter").Text="198.51.";Flush();Check(list.Items.Count==1,"route filter");
                    c.C<TextBox>("_Filter").Clear();c.C<ComboBox>("_Order").SelectedIndex=1;Flush();
                    Check(((CenterItem)list.Items[0]).Score=="14","metric sort numeric");
                    list.SelectedIndex=0;Flush();
                    c.C<Expander>("_FollowPanel").IsExpanded=true;Flush();
                    click("_BindRoute",false);Check(c.C<Button>("Accept").IsEnabled,"save follow without label");click("Decline",false);
                    click("_ReadPlan",true);click("_Sync",true);click("Decline",false);
                    c.C<Expander>("_BatchPanel").IsExpanded=true;Flush();
                    c.C<TextBox>("_Lines").Text="192.0.2.0/24,192.168.1.1,active,10\n2001:db8::/32,fe80::1,absent,";
                    click("_Batch",true);Check(c.C<TextBox>("DecisionText").Text.Contains("R01"),"two-line route preview");
                    CenterShot(c,"route-batch");click("Decline",false);
                    c.C<Expander>("_BatchPanel").IsExpanded=false;c.C<Expander>("_FollowPanel").IsExpanded=false;
                    click("_Choices",true);Check(c.C<TextBox>("Detail").Text.Contains("总跃点"),"default route comparison");
                    c.C<ScrollViewer>("FormScroll").ScrollToHome(); Flush();
                }
                if(c.Kind=="History"){
                    Check(c.C<TextBox>("Detail").Text.Contains("原值"),"first history detail always shown");
                    list.SelectedIndex=1;Await(c.Current);
                    Check(c.C<TextBox>("Detail").Text.Contains("失败原因") && c.C<Button>("Preview").IsEnabled,"load second record on selection");
                    list.SelectedIndex=0;Flush();
                }
                if(c.Kind=="Stack"){
                    list.SelectedIndex=2;Flush();
                    Check(c.C<TextBox>("Value").Text=="" && !c.C<Button>("Preview").IsEnabled && c.C<ComboBox>("Property").SelectedIndex==-1,"unavailable protocol clears stale property");
                    list.SelectedIndex=0;Flush();Check(c.C<TextBox>("Value").Text=="5" && c.C<Button>("Preview").IsEnabled,"protocol re-enabled from valid row");
                }
                if(c.Kind=="Sharing") c.C<ComboBox>("Partner").SelectedIndex=0;
                CenterShot(c,c.Kind);
                if(c.Kind=="Monitor"){
                    Check(!c.C<Button>("Preview").IsVisible && c.C<Button>("Read").Content.ToString()=="暂停监测","monitor opt-in");
                    c.C<ComboBox>("_Ping").SelectedIndex=1;Await(Task.Delay(2200));
                    CenterShot(c,"monitor-running");click("Read",false);
                    Check(c.C<Button>("Read").Content.ToString()=="继续监测","monitor pause");
                    continue;
                }
                if(c.Kind=="Snapshots") {
                    click("_Compare",true); Check(c.C<TextBox>("Detail").Text.Contains("差异"),"snapshot field diff");
                    click("_Last",true);Check(c.C<Grid>("Decision").IsVisible && c.C<TextBox>("DecisionText").Text.Contains("R00"),"one-click recent good preview with routes");click("Decline",false);
                    c.C<ComboBox>("_Range").SelectedIndex=0;Flush();
                    c.C<CheckBox>("_Mode4").IsChecked=false;click("Preview",true);
                    Check(!c.C<TextBox>("DecisionText").Text.Contains("Ip4") && c.C<TextBox>("DecisionText").Text.Contains("Dns4"),"DNS-only restore");
                    click("Decline",false);
                    c.C<ComboBox>("_Range").SelectedIndex=1;Flush();c.C<ListBox>("_RestoreList").SelectedIndex=0;Flush();
                    click("Preview",true);Check(c.C<TextBox>("DecisionText").Text.Contains("R00"),"select one saved route");click("Decline",false);
                    click("_Manual",false);click("Accept",true);Check(list.Items.Count==3,"manual snapshot saved");
                    click("_Pin",true);Check(((CenterItem)list.SelectedItem).Get("Pinned")=="True","pin snapshot");
                }
                if(c.Kind=="Diagnose"){
                    c.C<ComboBox>("External").SelectedIndex=1;Flush();click("Read",true);
                    Check(c.C<TextBox>("Detail").Text.Contains("HTTPS") && c.C<Button>("_Report").IsEnabled,"parallel diagnostic results");
                    CenterShot(c,"diagnose-full");
                    click("Read",false);if(c.Busy){click("CancelRead",true);Check(c.C<TextBlock>("Notice").Text.Contains("取消"),"cancel probes");}
                }
                if(c.Kind!="Diagnose") {
                    click("Preview",true);
                    Check(c.C<Grid>("Decision").IsVisible,"preview "+c.Kind);
                    if(c.Kind=="OldDevice") Check(!c.C<Button>("Accept").IsEnabled && c.C<TextBox>("ExtraInput").IsVisible,"typed removal");
                    click("Decline",false);
                } else Check(!c.C<Button>("Preview").IsVisible,"diagnostics are read only");
            }
            CheckUpgradeUI(c,open,click);
            open(1);int loads=session.RouteReads;
            open(2);open(1);
            Check(session.RouteReads==loads && c.C<TextBlock>("Notice").Text.Contains("F5"),"short read-only return visit cache");
            click("Read",true);Check(session.RouteReads==loads+1,"explicit refresh bypasses cache");
            open(2);c.InvalidateViews();open(1);
            Check(session.RouteReads==loads+2,"topology change discards view");
            c.Window.Width=c.Window.MinWidth;c.Window.Height=c.Window.MinHeight;
            open(0);click("Read",true);CenterShot(c,"small");
            click("Preview",true);CenterShot(c,"small-preview");
            click("Decline",false);
            open(1);CenterShot(c,"small-route");
            open(10);CenterShot(c,"small-diag");
            open(12);CenterShot(c,"small-snapshot");
            open(13);CenterShot(c,"small-monitor");
            open(14);CenterShot(c,"small-doh");
            c.Window.Close();
        }
        ui.Window.Close();
    }
    private static void PortableDemo(string path)
    {
        var assembly=System.Reflection.Assembly.LoadFrom(Path.GetFullPath(path));
        Check(assembly.GetType("NetworkBackend",false)==null,"no real backend in demo");
        Type type=assembly.GetType("NetworkForm",true);
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        object sample=Activator.CreateInstance(assembly.GetType("SampleBackend",true));
        object form=Activator.CreateInstance(type,flags,null,new object[]{sample,true},null);
        var window=(Window)type.GetProperty("Window",flags).GetValue(form,null);
        Place(window);
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate { }));
        var task=type.GetProperty("Current",flags);
        Await((Task)task.GetValue(form,null));
        Check(((RadioButton)window.FindName("Dashboard")).IsChecked==true,"demo starts at dashboard");
        ((RadioButton)window.FindName("Devices")).IsChecked=true;
        window.UpdateLayout();
        Check(((TextBlock)window.FindName("DeviceName")).Text=="以太网","demo initial result");
        ((Button)window.FindName("CheckAdapter")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Await((Task)task.GetValue(form,null));
        Check(((TextBox)window.FindName("OperationOutput")).Text.Contains("没有修改本机网络"),"demo executable reads example");
        window.Close();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",SetLastError=true)]
    private static extern bool SetWindowPos(IntPtr window,IntPtr insertAfter,int x,int y,int width,int height,uint options);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    private static void DisplayChecks()
    {
        // Only the transparent test window is moved. No monitor settings, external
        // windows, tray icons, system focus or desktop input are manipulated.
        ui=new NetworkForm(new SampleBackend(),true);
        var view=ui.Window;
        view.Opacity=0;view.IsHitTestVisible=false;
        view.WindowStyle=WindowStyle.None;view.ResizeMode=ResizeMode.NoResize;
        view.Width=680;view.Height=520;
        Place(view);Flush();Await(ui.Current);
        var handle=new System.Windows.Interop.WindowInteropHelper(view).Handle;
        var list=System.Windows.Forms.Screen.AllScreens;
        Check(list.Length>0 && handle!=IntPtr.Zero,"display available");
        int n=0;
        foreach(var display in list.Concat(list.Take(1))){
            var area=display.WorkingArea;
            Check(SetWindowPos(handle,IntPtr.Zero,area.Left+6,area.Top+6,0,0,0x0015),"move our test form without activation");
            Flush();Await(Task.Delay(120));Flush();
            Check(System.Windows.Forms.Screen.FromHandle(handle).DeviceName==display.DeviceName,"assigned screen");
            var scale=PresentationSource.FromVisual(view).CompositionTarget.TransformToDevice.M11;
            double dpi=GetDpiForWindow(handle);
            Check(dpi>0 && Math.Abs(dpi/96.0-scale)<0.01,"WPF matches monitor DPI");
            Go("Dashboard");InWindow("ShowPanel");InWindow("CheckExit");Go("Devices");
            InWindow("Center");InWindow("Guide");
            foreach(string key in new[]{"Center","Guide","CheckAdapter","Appearance"}){
                var action=Get<Button>(key);
                var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(action);
                Check(peer!=null && !String.IsNullOrWhiteSpace(peer.GetName()) &&
                    peer.GetAutomationControlType()==System.Windows.Automation.Peers.AutomationControlType.Button,
                    "screen reader button name "+key);
            }
            var box=Get<ListBox>("AdapterList");
            int current=box.SelectedIndex;
            if(box.Items.Count>1){
                box.SelectedIndex=(current+1)%box.Items.Count;Flush();
                Check(ui.Selected==box.SelectedItem,"selection on secondary display");
                box.SelectedIndex=current;Flush();
            }
            Console.WriteLine("Visit {0} of {1} screens, working area {2}x{3}, DPI {4}, WPF x{5} at {6}x{7}",
                ++n,list.Length,area.Width,area.Height,dpi,scale,Math.Round(view.ActualWidth),Math.Round(view.ActualHeight));
        }
        view.Close();
    }
    [STAThread] public static int Main(string[] args)
    {
        try
        {
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            output=args.Length>0?args[0]:null;
            if(output!=null) Directory.CreateDirectory(output);
            if(args.Length==2 && args[1]=="--displays"){
                DisplayChecks();app.Shutdown();
                Console.WriteLine("Passed "+checks+" display checks, no desktop setting or network changes.");
                return 0;
            }
            if(args.Length==2 && args[1]=="--read-states"){
                Start(new SampleBackend());
                CheckReadStates(Get<ListBox>("AdapterList").Items.OfType<Adapter>().ToList());
                ui.Window.Close();app.Shutdown();
                Console.WriteLine("Passed "+checks+" read-state checks. Only mock backends.");
                return 0;
            }
            OverviewChecks();
            Models();
            CheckTools();
            ConfigCenter();
            IntegratedWorkspace();
            ApplicationChecks();
            LongInventory();
            Layout();
            SelectionAndChanges();
            AdapterButtons();
            ProtocolChanges();
            Isolation();
            CancelReads();
            Operations();
            LiveReset();
            if(args.Length>1) PortableDemo(args[1]);
            app.Shutdown();
            Console.WriteLine("Passed "+checks+" checks. Only mock backends.");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.ToString());return 1;}
    }
}
