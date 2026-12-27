using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyProduct("网管 · HeiWANGGUAN")]
[assembly: System.Reflection.AssemblyCompany("LobbyuniQue")]
[assembly: System.Reflection.AssemblyCopyright("Copyright © 2026 LobbyuniQue · GPL-3.0-only")]
#if NETWORK_DEMO
[assembly: System.Reflection.AssemblyTitle("网管 · 示例数据")]
#else
[assembly: System.Reflection.AssemblyTitle("网管")]
#endif

internal static class NetworkTool
{
#if !NETWORK_DEMO
    // Shared settings and rules are per Windows user, including multiple logon sessions.
    // A second normal window must not start its own event loop for the same rule file.
    internal static System.Threading.Mutex EnterDesktop()
    {
        try{
            System.Threading.Mutex setup;
            if(System.Threading.Mutex.TryOpenExisting(@"Global\HeiWANGGUAN-Install",out setup)){setup.Dispose();return null;}
        }catch(UnauthorizedAccessException){return null;}
        string sid;
        using(var id=System.Security.Principal.WindowsIdentity.GetCurrent())sid=id.User.Value;
        bool created;
        var handle=new System.Threading.Mutex(false,@"Global\WNT-Desktop-"+sid,out created);
        if(created)return handle;
        handle.Dispose();
        return null;
    }
#endif
    [STAThread]
    private static int Main(string[] args)
    {
#if !NETWORK_DEMO
        if(args.Length>0 && args[0]!="/review") return NetworkBackend.Query(args);
#endif
        System.Threading.Mutex instance=null;
        try
        {
#if !NETWORK_DEMO
            string problem=RuntimeSupport.Problem();
            if(problem!=""){MessageBox.Show(problem,"网管",MessageBoxButton.OK,MessageBoxImage.Warning);return 1;}
            if(args.Length==0){
                instance=EnterDesktop();
                if(instance==null){
                    MessageBox.Show("网管正在安装，或此账户已有窗口在运行。请等待安装结束，或从任务栏、托盘和其他登录会话查找原窗口。","网管",MessageBoxButton.OK,MessageBoxImage.Information);
                    return 0;
                }
            }
#endif
            var app = new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
#if NETWORK_DEMO
            var ui = new NetworkForm(new SampleBackend(),true);
#else
            if(args.Length==0 && !LegacyImport.StartUpgrade())return 2;
        System.Diagnostics.Process parent=null;
            AdminDraft draft=args.Length>0?AdminDraft.Receive(args,out parent):null;
            var ui = new NetworkForm(new NetworkBackend(),false);
#if WNT_ISOLATED_WRITES
            ui.Window.Title=OfflineFont.Native("仅限隔离设备验收 · ","LAB ONLY - ")+ui.Window.Title;
#endif
            if(draft==null)ui.EnableDesktop();else ui.BindReview(draft,parent);
#endif
            app.MainWindow=ui.Window;
        app.ShutdownMode=ShutdownMode.OnMainWindowClose;
        app.SessionEnding += delegate { ui.SessionEnding = true; };
            app.Run(ui.Window);
            return 0;
        }
        catch(Exception ex)
        {
            MessageBox.Show("网管无法继续运行。\r\n"+ex.Message,"网管",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }finally{if(instance!=null)instance.Dispose();}
    }
}

internal sealed partial class NetworkForm
{
    private enum Page { Dashboard, Devices, Tools, System }
    private static readonly Operation[] ReadTools={Operation.Proxy,Operation.Last,Operation.LastDeep,Operation.LastAdapters,Operation.History};
    private const string RecordId=@"[0-9]{8}-[0-9]{6}-[a-f0-9]{8}";
    private bool canCancel;
    private static string Choice(ComboBox list)
    {
        var item=list.SelectedItem as ComboBoxItem;
        return item==null?"":(item.Tag as string ?? "");
    }
    private string HistoryId { get { return Choice(C<ComboBox>("HistoryChoice")); } }
    private void FillHistory(string text)
    {
        var list=C<ComboBox>("HistoryChoice");
        list.SelectedIndex=0;
        while(list.Items.Count>1) list.Items.RemoveAt(list.Items.Count-1);
        var seen=new HashSet<string>();
        foreach(string row in text.Split('\n')) {
            Match m=Regex.Match(row.Trim(),@"^("+RecordId+@")\s+(.+)$");
            if(m.Success && seen.Add(m.Groups[1].Value)) {
                string id=m.Groups[1].Value;
                string stamp=id.Substring(0,4)+"-"+id.Substring(4,2)+"-"+id.Substring(6,2)+" "+id.Substring(9,2)+":"+id.Substring(11,2)+":"+id.Substring(13,2);
                list.Items.Add(new ComboBoxItem {Tag=id,Content=stamp+"    "+m.Groups[2].Value,ToolTip=row.Trim()});
            }
        }
    }
    private bool CancelQuery()
    {
        if(checking!=null){checking.Cancel();Status("正在取消检查…");return true;}
        var control=backend as IReadControl;
        if(!canCancel || control==null || !control.TryCancelRead()) return false;
        Status("正在取消只读查询…");
        return true;
    }
    private sealed class Review
    {
        internal Operation Job;
        internal Adapter[] Targets;
        internal bool All;
        internal int? Metric;
        internal string Required, Setting;
    }
    private sealed class Report
    {
        internal string Title, Body;
        internal bool Failed;
    }
    private readonly INetworkBackend backend;
    private readonly bool demo;
    private readonly Dictionary<string,object> controls = new Dictionary<string,object>();
    private readonly Dictionary<string,Report> reports = new Dictionary<string,Report>();
    private readonly ListBox adapters, tools, modes;
    private readonly TextBox filter, token;
    private Brush ink, muted, teal, risk, tint, line;
    private List<Adapter> inventory = new List<Adapter>();
    private bool loading, firstList = true, busy, browsingDuringRead, showingReport, showingGuide;
    private sealed class InventoryView
    {
        internal List<Adapter> Rows;
        internal SystemPathView Path;
        internal string Warning;
    }
    private Task<InventoryView> firstInventory;
    private Page page;
    private Guid? preferred;
    private Review pending;
    private bool Closed;
    public Window Window { get; private set; }
    internal bool SessionEnding { get; set; }
    internal Task Current { get; private set; }
    internal Adapter Selected { get { return adapters.SelectedItem as Adapter; } }
    internal bool Busy { get { return busy; } }

    internal NetworkForm(INetworkBackend service, bool isDemo)
    {
        if (service==null) throw new ArgumentNullException("service");
        backend=service; demo=isDemo;
        // Fetch in parallel with the first XAML load. The existing operation
        // gate, status and cancellation still apply when binding the list.
        if(!demo) firstInventory=BeginInventory();
        using (Stream resource=typeof(NetworkForm).Assembly.GetManifestResourceStream("NetworkWindow.xaml"))
            Window=(Window)XamlReader.Load(resource);
        OfflineFont.Apply(Window);
        Window.Title=OfflineFont.Native("网管 · HeiWANGGUAN","HeiWANGGUAN")+" "+ReleaseIdentity.Label;
        SetupWorkspace();
        InitAccess();
        ink=Resource("Ink"); muted=Resource("Muted"); teal=Resource("Teal");
        risk=Resource("Risk"); tint=Resource("Tint"); line=Resource("Line");
        adapters=C<ListBox>("AdapterList"); tools=C<ListBox>("ToolList"); modes=C<ListBox>("ModeList");
        filter=C<TextBox>("Filter"); token=C<TextBox>("Token");
        Show("Demo",demo);
        if (demo) Window.Title += OfflineFont.Native(" · 仅演示，不修改系统"," - Demo");
        Rect area=SystemParameters.WorkArea;
        Window.Width=Math.Max(Window.MinWidth,Math.Min(Window.Width,area.Width-16));
        Window.Height=Math.Max(Window.MinHeight,Math.Min(Window.Height,area.Height-14));
        BindEvents();
        BindAdapterEvents();
        SetupOverview();
        SetDeviceDetails();
        // Bind a ready list before the first layout instead of laying out an
        // empty view first. Slow or failed reads retain the regular loading UI.
        Window.SourceInitialized+=delegate { StartRead(Operation.Inventory,false); };
        Window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args) {
            if (busy && !SessionEnding)
            {
                args.Cancel = true;
                if (!CancelQuery()) Status("请等待当前操作完成后再关闭窗口。",true);
            }
        };
        liveTimer.Interval=TimeSpan.FromMilliseconds(250);
        liveTimer.Tick+=delegate { TickLive(); };
        Window.Closed+=delegate { Closed=true; liveTimer.Stop(); };
    }

    private Brush Resource(string key) { return (Brush)Window.FindResource(key); }
    internal T C<T>(string id) where T:class
    {
        object control;
        if(!controls.TryGetValue(id,out control)) controls[id]=control=Window.FindName(id);
        if(!(control is T)) throw new InvalidOperationException("找不到界面控件 "+id);
        return (T)control;
    }
    private void Show(string id, bool visible)
    {
        C<UIElement>(id).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Label(string id,string text)
    {
        var block=C<TextBlock>(id);
        block.Text=text; block.ToolTip=text;
    }
    private void Status(string message,bool error=false)
    {
        Label("OperationStatus",message);
        C<TextBlock>("OperationStatus").Foreground=error?risk:ink;
        C<System.Windows.Shapes.Ellipse>("Signal").Fill=error?risk:teal;
    }
    private void BindEvents()
    {
        foreach(Page target in Enum.GetValues(typeof(Page)))
        {
            string id=target==Page.System?"Reset":target.ToString();
            C<RadioButton>(id).Checked+=delegate { Navigate(target); };
        }
        C<Grid>("Root").SizeChanged+=delegate(object sender, SizeChangedEventArgs e) { Resize(e.NewSize); };
        filter.TextChanged+=delegate {
            Show("Placeholder",filter.Text.Length==0); Show("ClearFilter",filter.Text.Length>0);
            if (!loading) { FilterRows(); if (!busy) Status(AllCards?"仍为全部网卡范围，搜索只改变左侧列表。":Selected==null?"请选择要查看的网卡。":"已保留当前网卡选择。"); }
        };
        filter.GotKeyboardFocus+=delegate {C<Border>("FilterBox").BorderBrush=teal;};
        filter.LostKeyboardFocus+=delegate {C<Border>("FilterBox").BorderBrush=line;};
        C<Button>("ClearFilter").Click+=delegate { filter.Clear(); filter.Focus(); };
        adapters.SelectionChanged+=delegate {
            if (loading || (busy && !browsingDuringRead)) return;
            if(Selected!=null) { preferred=Selected.Id; C<CheckBox>("ApplyAll").IsChecked=false; }
            SetDeviceDetails(); ShowReport();
            if (!busy) Status(Selected==null?"请选择要检查的设备。":"已选中 "+Selected.Name+"，可先检查当前配置。");
        };
        tools.SelectionChanged+=delegate { if(!loading && !busy && page==Page.Tools) RefreshPage(); };
        modes.SelectionChanged+=delegate { if(!loading && !busy && page==Page.System) RefreshPage(); };
        C<Button>("RefreshAdapters").Click+=delegate { StartRead(Operation.Inventory,false); };
        C<Button>("LocateAdapter").Click+=delegate { StartRead(Operation.Inventory,true); };
        C<ComboBox>("HistoryChoice").SelectionChanged+=delegate { if (!busy && page==Page.Tools && tools.SelectedIndex==4) RefreshPage(); };
        C<ComboBox>("BackupChoice").SelectionChanged+=delegate {
            if (pending==null || pending.Job!=Operation.RestoreMetric) return;
            var option=C<ComboBox>("BackupChoice").SelectedItem as ComboBoxItem;
            Label("BackupNote",option==null?"请选择一份已核实的备份。":Convert.ToString(option.ToolTip));
            C<Button>("Approve").IsEnabled=TokenMatches();
        };
        C<Button>("RunTool").Click+=delegate { if(page==Page.Tools && tools.SelectedIndex>=0 && tools.SelectedIndex<ReadTools.Length) StartRead(ReadTools[tools.SelectedIndex],false); };
        C<Button>("Review").Click+=delegate {
            if(page==Page.System && modes.SelectedIndex>=0) BeginReview(ResetOptions.Jobs[modes.SelectedIndex]);
        };
        C<Button>("Cancel").Click+=delegate { Dismiss(true); };
        C<Button>("Approve").Click+=delegate { Approve(); };
        C<Button>("Expand").Click+=delegate { Expand(); };
        C<Button>("Center").Click+=delegate { OpenCenter(); };
        C<Button>("Guide").Click+=delegate { OpenGuide(); };
        C<Button>("CloseReport").Click+=delegate { Dismiss(false); };
        token.TextChanged+=delegate { C<Button>("Approve").IsEnabled=TokenMatches(); };
        Window.PreviewKeyDown+=delegate(object sender, KeyEventArgs e) {
            if (centerOpen) { if(activeCenter!=null)activeCenter.WorkspaceKey(e);else e.Handled=true;return; }
            if (pending!=null || showingReport)
            {
                if (e.Key==Key.Escape) { Dismiss(pending!=null); e.Handled=true; }
                // Never promote an Enter key in a confirmation text field to an affirmative action.
                else if(pending!=null && e.Key==Key.Enter && !C<Button>("Approve").IsKeyboardFocused)
                {
                    if (pending.Job!=Operation.Configure || pending.Setting!=null) Dismiss(true);
                    e.Handled=true;
                }
                return;
            }
            if (busy && browsingDuringRead && e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) {
                filter.Focus(); filter.SelectAll(); e.Handled=true; return;
            }
            if (busy) {
                if(e.Key==Key.Escape && canCancel) { CancelQuery(); e.Handled=true; }
                return;
            }
            if(e.Key==Key.System && Keyboard.Modifiers==ModifierKeys.Alt && (e.SystemKey==Key.D1 || e.SystemKey==Key.D2 || e.SystemKey==Key.D3)){
                if(e.SystemKey==Key.D3)ShowQuickPanel();else OpenBoard(e.SystemKey==Key.D1);
                e.Handled=true;return;
            }
            if (e.Key==Key.F1) { OpenGuide(); e.Handled=true; }
            else if (e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control) { LaunchCenter("Search",AllCards?null:Selected,null);e.Handled=true; }
            else if (e.Key==Key.F2) { OpenCenter(); e.Handled=true; }
            else if ((page==Page.Devices || page==Page.Dashboard) && e.Key==Key.F5) { StartRead(Operation.Inventory,false); e.Handled=true; }
            else if (page==Page.Devices && e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control)
            {
                filter.Focus(); filter.SelectAll(); e.Handled=true;
            }
            else if (e.Key==Key.Escape && filter.IsKeyboardFocused) { filter.Clear(); e.Handled=true; }
        };
    }

    private void UpdateResultMargin(bool small)
    {
        C<Border>("ResultPanel").Margin=new Thickness(0,liveTime.IsRunning?0:small?7:13,0,0);
    }
    private void Resize(Size size)
    {
        bool tight=size.Width<820 || studio.Compact;
        Show("SearchText",size.Width>=985);
        Show("Jump",size.Width>=700);
        bool small=size.Height<505;
        bool thin=size.Width<663;
        Show("WorkContext",page==Page.Devices && size.Height>=466);
        compactCards=size.Height<613 || studio.Compact;
        narrowCards=thin;
        Label("IpText",thin?"IPv4":"IPv4 地址");
        Label("SpeedText",thin?"速率":"链路速率");
        Label("GatewayText",thin?"网关":"默认网关");
        Label("MetricText",thin?"跃点":"IPv4 跃点");
        foreach(string id in new[]{"IpText","SpeedText","MetricText","GatewayText"})
            C<TextBlock>(id).Margin=new Thickness(0,0,thin?6:11,0);
        foreach(string id in new[]{"Ip","Speed","Gateway","Metric"})
            C<TextBlock>(id).FontSize=thin?13:14;
        int side=tight?10:20;
        C<Button>("Center").Padding=new Thickness(tight?6:12,5,tight?6:12,5);
        ResizeOverview(size,tight,small);Show("RefreshText",!tight);
        ShowMaintenance(); Show("BlankIcon",!tight && !small);
        var header=C<Grid>("Header");
        header.Height=small?50:63; header.Margin=new Thickness(side,0,side,0);
        C<Grid>("Footer").Height=small?31:38; C<Grid>("Footer").Margin=header.Margin;
        foreach (string id in new[]{"Devices","Tools","Reset"})
            C<RadioButton>(id).Padding=new Thickness(tight?8:14,6,tight?8:14,6);
        var body=C<Grid>("Body");
        int y=small?8:16;
        body.Margin=new Thickness(side,y,side,y);
        body.ColumnDefinitions[0].Width=tight?new GridLength(thin?158:204):new GridLength(.84,GridUnitType.Star);
        var right=C<Grid>("Right");
        right.Margin=new Thickness(tight?9:15,0,0,0);
        int x=tight?10:18, h=small?9:15;
        C<Border>("DetailPanel").Padding=new Thickness(x,h,x,h);
        C<Border>("Left").Padding=new Thickness(tight?6:10);
        C<Border>("ValuesPanel").Margin=new Thickness(0,small?7:14,0,0);
        C<Border>("ValuesPanel").Padding=new Thickness(tight?6:13,small?6:11,tight?6:13,small?6:11);
        C<StackPanel>("AdapterActions").Margin=new Thickness(0,small?4:12,0,0);
        C<Grid>("ForwardRow").Margin=new Thickness(0,0,0,small?4:6);
        C<Grid>("MetricRow").Margin=new Thickness(0,small?4:6,0,0);
        C<Border>("MetricInputBox").Width=thin?46:72;
        C<Grid>("ActionBar").Margin=new Thickness(0,small?4:12,0,0);
        foreach (ListBoxItem item in tools.Items) {
            var stack=item.Content as StackPanel;
            if (stack!=null && stack.Children.Count>1) stack.Children[1].Visibility=small || thin?Visibility.Collapsed:Visibility.Visible;
            item.Padding=small?new Thickness(9,4,9,4):new Thickness(12,10,12,10);
        }
        C<TextBlock>("ToolNote").Margin=small?new Thickness(0,4,0,6):new Thickness(0,9,0,15);
        C<ComboBox>("HistoryChoice").Margin=new Thickness(0,small?6:0,0,small?7:12);
        Show("ToolNote",!(small && tools.SelectedIndex==4));
        UpdateResultMargin(small);
        if(liveTime.IsRunning) C<TextBox>("OperationOutput").ScrollToEnd();
        C<TextBlock>("DeviceName").FontSize=small?17:20;
        C<TextBlock>("BlankLabel").FontSize=thin?12:13;
        C<ScrollViewer>("DetailScroll").MaxHeight=Math.Max(163,size.Height-header.Height-C<Grid>("Footer").Height-y*2-h*2-(small?83:118));
        C<Border>("ConfirmPanel").Padding=new Thickness(small?15:22);
        C<TextBox>("OperationOutput").Padding = new Thickness(10,small?3:8,10,small?3:8);
        C<Button>("Expand").MinHeight=small?27:34;
        C<Border>("ResultPanel").Padding=new Thickness(small?9:16,small?3:7,small?5:16,small?5:13);
        foreach (var pair in AdapterActions.Buttons)
        {
            var btn=C<Button>(pair.Value);
            if (pair.Key==Operation.Configure) {
                btn.Padding=new Thickness(thin?5:10,1,thin?5:10,1);
                btn.FontSize=thin?12:13;
                btn.Height=btn.MinHeight=small?23:29;
                continue;
            }
            btn.Padding=new Thickness(thin?5:tight?9:15,small?2:4,thin?5:tight?9:15,small?2:4);
            btn.FontSize=thin?12:14;
            btn.Height=btn.MinHeight=size.Height<380?26:small?29:35;
            if (pair.Key!=Operation.Check && pair.Key!=Operation.Backup && pair.Key!=Operation.Repair && pair.Key!=Operation.RestoreMetric)
                btn.Width=thin?72:tight?91:110;
        }
        foreach (string id in new[]{"ForwardState","IPv6State","MetricState"}) C<TextBlock>(id).FontSize=thin?12:14;
        if (page==Page.Devices) SetDeviceDetails();
    }

    private void Navigate(Page target)
    {
        if (busy || pending!=null || showingReport) return;
        page=target; RefreshPage();
    }
    private void RefreshPage()
    {
        bool home=page==Page.Dashboard;
        Show("OverviewPane",home);Show("Body",!home);
        if(home){
            DrawOverview();Label("Scope",demo?"仅演示 · 不修改本机":StudioSettings.ModeName(studio.Performance)+"模式");
            Status(connection!=null?"检查结果已保留。":"网管在，先查一下。");return;
        }
        bool devices=page==Page.Devices, read=page==Page.Tools;
        Show("WorkContext",devices && C<Grid>("Root").ActualHeight>=466);
        Show("AdapterPane",devices); Show("ToolsPane",read); Show("SystemPane",page==Page.System);
        Show("AdapterDetails",devices); Show("ToolDetails",read); Show("SystemDetails",page==Page.System);
        Label("Scope",demo?"仅演示 · 不修改本机":devices?"本机 · 网卡管理":read?"只读 · 本机状态":"整机范围 · 需确认");
        C<ScrollViewer>("DetailScroll").ScrollToHome();
        if (devices)
        {
            SetDeviceDetails();
            Status(AllCards?"当前为全部网卡范围。":Selected==null?"请选择网卡。":"当前已选择 "+Selected.Name+"。");
        }
        else if(read)
        {
            bool proxy=tools.SelectedIndex==0, deep=tools.SelectedIndex==2, reinstalls=tools.SelectedIndex==3, history=tools.SelectedIndex==4;
            Label("ToolTitle",proxy?"检查当前代理":deep?"上次深度重置":reinstalls?"上次网卡重装":history?"查看历史记录":"查看上次复原记录");
            Show("HistoryChoice",history);
            Show("ToolNote",!history || C<Grid>("Root").ActualHeight>=505);
            Label("ToolNote",proxy?"读取用户 LAN 代理、PAC、自动检测和 WinHTTP 状态，统计代理环境变量数量。不会显示具体代理地址，也不测试互联网连通性。":
                deep?"只读取最近一次深度重置，列出 IPv4 输出。能识别的旧版乱码会在这里还原，原文件保持不变。":
                reinstalls?"复查上次批量重装及当前设备恢复情况。之后执行的其他复原不会覆盖此入口。":
                history?"先刷新列表，再按日期和编号选择记录。未完成的记录也可以查看。":
                "查看最近一次整机复原的报告或最后执行的步骤。查询完成只代表读到了记录，具体操作是否成功请看报告内容。");
            C<Button>("RunTool").Content=proxy?"检查代理":deep?"读取深度重置记录":reinstalls?"复查网卡重装":history?(HistoryId==""?"刷新记录列表":"读取选中记录"):"读取最近记录";
            C<Button>("RunTool").IsEnabled=tools.SelectedIndex>=0;
            Status("此页只读取状态和记录，不修改网络配置。");
        }
        else
        {
            int i=modes.SelectedIndex;
            C<Button>("Review").IsEnabled=i>=0;
            Label("ResetTitle",i<0?"请选择复原方式":ResetOptions.Titles[i]);
            Label("RiskNote",i<0?"确认影响范围后再操作。":ResetOptions.Warnings[i]);
            Label("Impact",i<0?"整机操作":ResetOptions.Impact[i]);
            Status("这些操作会更改整台电脑的网络环境，确认前不会执行。");
        }
        ShowReport();
    }

    private void SetRows(List<Adapter> rows, bool locate,SystemPathView path=null)
    {
        foreach (var key in reports.Keys.Where(k=>k.StartsWith("card:")).ToArray()) reports.Remove(key);
        inventory = rows;
        InventoryArrived(path);
        ScheduleDesktopRefresh(false);
        if (locate || (firstList && !preferred.HasValue))
        {
            var candidates=rows.Where(x=>x.Recommended).ToList();
            preferred=candidates.Count==1 ? (Guid?)candidates[0].Id : null;
        }
        if (rows.Count>0) firstList=false;
        if (locate)
        {
            C<CheckBox>("ApplyAll").IsChecked=false;
            loading=true; filter.Clear(); loading=false;
        }
        FilterRows();
    }
    private void FilterRows()
    {
        loading=true;
        try
        {
            string term=filter.Text.Trim();
            var visible=inventory.Where(a=>a.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                a.Description.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                a.Id.ToString("D").IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            var current=adapters.ItemsSource as System.Collections.ObjectModel.ObservableCollection<Adapter>;
            if(current==null) adapters.ItemsSource=new System.Collections.ObjectModel.ObservableCollection<Adapter>(visible);
            else {
                for(int i=0;i<visible.Count;i++) {
                    if (i==current.Count) current.Add(visible[i]);
                    else if(current[i]!=visible[i]) {
                        int from=current.IndexOf(visible[i]);
                        if(from>i) current.Move(from,i);
                        else if(i+1<visible.Count && visible[i+1]==current[i]) current.Insert(i,visible[i]);
                        else current[i]=visible[i];
                    }
                }
                while(current.Count>visible.Count) current.RemoveAt(current.Count-1);
            }
            adapters.SelectedItem=visible.FirstOrDefault(a=>a.Id==preferred);
            if (Selected!=null) adapters.ScrollIntoView(Selected);
            Label("Count",term.Length==0?inventory.Count.ToString():visible.Count+"/"+inventory.Count);
            Show("EmptyList",visible.Count==0);
            Label("EmptyList",term.Length>0?"没有匹配的网卡":"未发现网卡，请检查设备后刷新。");
        }
        finally { loading=false; }
        SetDeviceDetails();
        ShowReport();
    }
    private string ReportKey()
    {
        if (page==Page.Dashboard)return "overview";
        if (page==Page.Devices && AllCards) return "card:all";
        if (page==Page.Devices) return "card:"+(Selected==null?"none":Selected.Id.ToString("D"));
        return page==Page.Tools?"read:"+tools.SelectedIndex+(tools.SelectedIndex==4?":"+HistoryId:""):"reset:"+modes.SelectedIndex;
    }
    private void Publish(string title,string content,bool failed)
    {
        reports[ReportKey()]=new Report {Title=title,Body=String.IsNullOrWhiteSpace(content)?"未返回详细信息。":content.Trim(),Failed=failed};
        ShowReport();
    }
    private void ShowReport()
    {
        Report report;
        bool available=reports.TryGetValue(ReportKey(),out report);
        Show("Blank",!available); Show("OperationOutput",available); UpdateHomeActions();
        C<Button>("Expand").IsEnabled=available && !busy;
        var box=C<TextBox>("OperationOutput");
        box.Text=available?report.Body:"";
        box.ScrollToHome();
        string title=page==Page.System?"运行结果":page==Page.Tools && tools.SelectedIndex==1?"最近记录":page==Page.Tools && tools.SelectedIndex==2?"深度重置记录":page==Page.Tools && tools.SelectedIndex==3?"网卡重装记录":page==Page.Tools && tools.SelectedIndex==4?"历史记录":"检查结果";
        Label("ResultTitle",available?report.Title:page==Page.Devices?"连接与诊断":title);
        C<TextBlock>("ResultTitle").Foreground=available && report.Failed?risk:ink;
        Label("BlankLabel",page==Page.Devices?(Selected==null && !AllCards?"选择网卡后即可检查":"检查可对比当前与持久配置"):
            page==Page.System?"确认执行后显示本次报告":"点击上方按钮查看结果");
    }
    private void Expand()
    {
        Report report;
        if (pending!=null || busy || !reports.TryGetValue(ReportKey(),out report)) return;
        ShowText(report.Title,report.Body,false);
    }
    private void OpenGuide()
    {
        if (pending!=null || busy || showingReport) return;
        using(var source=typeof(NetworkForm).Assembly.GetManifestResourceStream("Guide.md"))
        using(var reader=new StreamReader(source,System.Text.Encoding.UTF8)) {
            string guide=reader.ReadToEnd();
            guide=Regex.Replace(guide,@"(?m)^(?:#{1,4} |[|] *-[- |]+[|]\r?$|\x60{3}\w*\r?$)","");
            guide=Regex.Replace(guide,@"\[([^\]]+)\]\(https?://[^)]+\)","$1");
            guide=Regex.Replace(guide,@"(?m)^\| *(.*?) *\|\r?$","$1").Replace(" | ","    ").Replace("**","").Replace("\x60","");
            ShowText("使用说明",guide.Trim(),true);
        }
    }
    private void ShowText(string title,string body,bool guide)
    {
        showingReport=true; showingGuide=guide;
        Show("ReportPrivacy",!guide);
        Label("FullTitle",title);
        var text=C<TextBox>("ReportText");
        text.Text=body; text.ScrollToHome();
        Show("ConfirmPanel",false); Show("FullResult",true);
        C<Grid>("Surface").IsEnabled=false;
        Show("Overlay",true);
        C<Button>("CloseReport").Focus();
    }

    private void BeginReview(Operation job)
    {
        if (busy || pending!=null || showingReport) return;
        int i=ResetOptions.Index(job);
        bool card=AdapterActions.Changes(job);
        if (card ? page!=Page.Devices : (page!=Page.System || i<0 || i!=modes.SelectedIndex)) return;
        Adapter[] targets=card?Targets(job):null;
        if (card && targets.Length==0) return;
        int? metric=null;
        if (job==Operation.SetMetric)
        {
            int value;
            var box=C<TextBox>("ManualMetric");
            if (!Int32.TryParse(box.Text.Trim(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out value) || value<1 || value>9999)
            {
                Status("请输入 1 至 9999 的整数。数值越小，网卡优先级通常越高。",true);
                box.Focus(); box.SelectAll(); return;
            }
            metric=value;
        }
        if(job!=Operation.Configure && job!=Operation.RestoreMetric && RequestReview(job,targets,metric))return;
        Show("ProtocolBox",job==Operation.Configure);
        Show("RestoreBox",job==Operation.RestoreMetric);
        if (job==Operation.RestoreMetric) {
            C<ComboBox>("BackupChoice").SelectedIndex=-1;
            Label("BackupNote","请先选择一份已核实的备份。");
        }
        pending=new Review {Job=job,Targets=targets,All=card && AllCards,Metric=metric,Required=card?"":ResetOptions.Tokens[i]};
        string title=card?AdapterActions.Title(job):ResetOptions.Titles[i];
        string scope=card?DescribeTargets(targets,pending.All):"整台电脑   ·   "+ResetOptions.Impact[i];
        string body=card?"每张网卡写入前单独备份。"+AdapterActions.Warning(job):ResetOptions.Warnings[i];
        if (metric.HasValue)
        {
            title+=" · "+metric.Value;
            body="将"+(pending.All?"所有适用网卡统一":"此网卡")+"设为手动跃点 "+metric.Value+"。"+body;
        }
        if (job==Operation.SetMetric || job==Operation.AutoMetric || job==Operation.ForwardOff || job==Operation.ForwardOn)
            body+="\n此处没有倒计时。需要 30 秒自动回滚时，请返回主窗口按 F2，选「接口协议」。";
        if (guard.Count>0 && (!card || guard.ContainsKey(WatchType(job))))
            body+="\n确认后将停止"+(card?"同类":"全部")+"持续维护。";
        Label("ConfirmTitle",(demo?"模拟确认 · ":"确认操作 · ")+title);
        Label("ReviewTarget",scope);
        Show("ConfirmBody",true);
        Label("ConfirmBody",demo?"本次只演示流程。正式操作的影响如下。\n"+body:body);
        C<CheckBox>("KeepWatching").IsChecked=false;
        Show("KeepWatching",job==Operation.LockIPv6 || job==Operation.Repair);
        Label("WatchLabel","窗口运行期间持续"+title+(pending.All?"，包括以后接入的所有适用网卡。":"，仅限此 GUID 的网卡。"));
        Label("Prompt","请手动输入 "+pending.Required+" 确认，区分大小写");
        token.Clear();
        Show("TokenBox",pending.Required!="");
        Show("FullResult",false); Show("ConfirmPanel",true);
        C<Grid>("Surface").IsEnabled=false;
        C<Button>("Approve").Content=demo?"确认演示":job==Operation.RestoreMetric && !AdminDraft.Elevated?"管理员复核…":card?"确认"+title:"确认执行";
        C<Button>("Approve").IsEnabled=TokenMatches();
        Show("Overlay",true);
        C<ScrollViewer>("ReviewScroll").ScrollToHome();
        if (job==Operation.Configure) {
            Label("ConfirmTitle","协议设置"+(demo?" · 演示":""));
            Label("ReviewTarget",targets[0].Name+"    ·    接口 "+targets[0].Index+"\n"+targets[0].Description);
            Label("ConfirmBody","");
            Show("ConfirmBody",false);
            C<Button>("Approve").Content="核对修改";
            SelectProtocol();
            C<ComboBox>("ProtocolChoice").Focus();
        }
        else if (pending.Required=="") C<Button>("Cancel").Focus();
        else token.Focus();
    }
    private bool TokenMatches()
    {
        return pending!=null && String.Equals(token.Text,pending.Required,StringComparison.Ordinal) &&
            (pending.Job!=Operation.Configure || pending.Setting!=null || ProtocolRequest()!=null) &&
            (pending.Job!=Operation.RestoreMetric || Choice(C<ComboBox>("BackupChoice"))!="");
    }
    private void Dismiss(bool cancelled)
    {
        var review=pending;
        bool report=showingReport;
        pending=null; showingReport=false;
        token.Clear(); C<TextBox>("ReportText").Clear();
        Show("Overlay",false); C<Grid>("Surface").IsEnabled=true;
        if(cancelled) Status("已取消，没有执行更改。");
        if(report) C<Button>(showingGuide?"Guide":"Expand").Focus();
        else if(review!=null && cancelled) C<Button>(review.Targets!=null?AdapterActions.Buttons[review.Job]:"Review").Focus();
    }
    private void Approve()
    {
        if (!TokenMatches() || busy || Closed) return;
        var review=pending;
        if (review.Job==Operation.Configure && review.Setting==null) { ReviewProtocol(); return; }
        string entered=token.Text;
        string backup=review.Job==Operation.RestoreMetric?Choice(C<ComboBox>("BackupChoice")):"";
        // Browsing protocols and backup versions is read-only. Elevate only the reviewed selection.
        if((review.Job==Operation.Configure || review.Job==Operation.RestoreMetric) &&
            RequestReview(review.Job,review.Targets,null,review.Setting??backup))return;
        bool watch=(review.Job==Operation.Repair || review.Job==Operation.LockIPv6) && C<CheckBox>("KeepWatching").IsChecked==true;
        Dismiss(false);
        if (review.Targets!=null)
        {
            if (page!=Page.Devices || review.All!=AllCards || !SameTargets(review.Targets,Targets(review.Job)))
            { Status("所选网卡已改变，请重新确认。",true); return; }
            Current=ExecuteAdapters(review.Job,review.Targets,review.All,watch,review.Metric,review.Setting??backup);
            return;
        }
        if(page!=Page.System || ResetOptions.Index(review.Job)!=modes.SelectedIndex || !ResetOptions.Accepts(review.Job,entered))
        {
            Status("复原方式已改变，请重新确认。",true); return;
        }
        StopMaintenance();
        Current=Execute(review.Job,entered,false);
    }

    private void StartRead(Operation job,bool locate)
    {
        if (busy || pending!=null || showingReport || Closed) return;
        if (job==Operation.Check || job==Operation.Backup)
        {
            var targets=Targets(job);
            if (targets.Length>0 && page==Page.Devices) Current=ExecuteAdapters(job,targets,AllCards,false);
            return;
        }
        if (job==Operation.Inventory || ReadTools.Contains(job)) Current=Execute(job,job==Operation.History?HistoryId:"",locate);
    }
    private void SetBusy(bool value,bool allowBrowse=false)
    {
        busy=value;
        browsingDuringRead=value && allowBrowse;
        C<Button>("Guide").IsEnabled=!value;UpdateHomeActions();DrawOverview();
        C<Grid>("BoardLower").IsEnabled=!value;
        C<Button>("RefreshAdapters").IsEnabled=!value;
        C<Button>("LocateAdapter").IsEnabled=!value;
        if (!value) canCancel=false;
        C<Button>("StopGuard").IsEnabled=!value;
        C<StackPanel>("Nav").IsEnabled=!value;
        C<Border>("Left").IsEnabled=!value || browsingDuringRead;
        C<Border>("DetailPanel").IsEnabled=!value;
        C<ProgressBar>("Progress").IsIndeterminate=value; Show("Progress",value);
        if (page==Page.Devices) SetDeviceDetails();
        C<Button>("Expand").IsEnabled=!value && reports.ContainsKey(ReportKey());
    }
    private readonly System.Diagnostics.Stopwatch liveTime=new System.Diagnostics.Stopwatch();
    private readonly System.Windows.Threading.DispatcherTimer liveTimer=new System.Windows.Threading.DispatcherTimer();
    private int liveRun;
    private void TickLive()
    {
        TimeSpan t=liveTime.Elapsed;
        Label("LiveTime",String.Format("已用 {0:00}:{1:00}",(int)t.TotalMinutes,t.Seconds));
    }
    private Action<string> BeginLive(string title)
    {
        int run=++liveRun;
        var dispatcher=Window.Dispatcher;
        Show("DetailPanel",false);
        Show("Expand",false);
        Show("Blank",false);
        Show("OperationOutput",true);
        Show("LiveProgress",true);
        Show("Progress",false);
        C<ProgressBar>("Progress").IsIndeterminate=false;
        C<TextBox>("OperationOutput").Clear();
        Label("ResultTitle",title+" · 执行中");
        Label("LivePhase","正在启动重置脚本…");
        Label("LiveCount","正在准备");
        var bar=C<ProgressBar>("LiveBar");
        bar.Value=0;
        bar.IsIndeterminate=true;
        liveTime.Restart();
        Status("请保持窗口打开，结束后会显示本次报告。");
        UpdateResultMargin(false);
        TickLive();
        liveTimer.Start();
        return delegate(string message)
        {
            if (dispatcher.HasShutdownStarted) return;
            try
            {
                dispatcher.BeginInvoke(new Action(delegate {
                    if(!Closed && busy && liveRun==run) LiveLine(message);
                }));
            }
            catch(InvalidOperationException) { } // Session ending. Continue to drain the child process.
        };
    }
    private void LiveLine(string message)
    {
        var stage=System.Text.RegularExpressions.Regex.Match(message,@"^\[进度(?: ([0-9]+)/([0-9]+))?\]\s*(.+)$");
        if (message.StartsWith("[进度",StringComparison.Ordinal))
        {
            if(!stage.Success) return;
            if(stage.Groups[1].Success)
            {
                int done,total;
                if(!Int32.TryParse(stage.Groups[1].Value,out done) || !Int32.TryParse(stage.Groups[2].Value,out total) ||
                   total<=0 || total>1000 || done<0 || done>total) return;
                var bar=C<ProgressBar>("LiveBar");
                bar.Maximum=total;
                bar.Value=done;
                bar.IsIndeterminate=false;
                Label("LiveCount",String.Format("已结束 {0} / {1} 步",done,total));
            }
            string phase=stage.Groups[3].Value;
            Label("LivePhase",phase);
            Status(phase.Contains("正在保存系统跟踪")?"正在写入跟踪文件，请保持窗口打开。":"请保持窗口打开，结束后会显示本次报告。");
        }
        var box=C<TextBox>("OperationOutput");
        if(box.Text.Length>32000)
        {
            string tail=box.Text;
            int cut=tail.IndexOf('\n',tail.Length-16000);
            box.Text=tail.Substring(cut<0?tail.Length-16000:cut+1);
        }
        box.AppendText(message+Environment.NewLine);
        box.ScrollToEnd();
    }
    private void EndLive()
    {
        liveRun++;
        liveTimer.Stop();
        liveTime.Stop();
        if(Closed) return;
        C<ProgressBar>("LiveBar").IsIndeterminate=false;
        UpdateResultMargin(C<Grid>("Root").ActualHeight<505);
        Show("LiveProgress",false);
        Show("Expand",true);
        Show("DetailPanel",true);
    }
    private static string ResetSummary(string detail)
    {
        var summary=detail.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
            .Where(s=>s.StartsWith("执行结束，") || s.StartsWith("请保存工作并手动重启") ||
                      s.StartsWith("备份及日志：") || s.StartsWith("[核对] IPv4") ||
                      s.StartsWith("[权限] 已核对原权限") || s.StartsWith("[权限] 系统重置后") ||
                      s.StartsWith("[权限] NSI 26 已有") || s.StartsWith("[跟踪] SAVED"))
            .Distinct().ToArray();
        if(summary.Length==0) return detail;
        return String.Join(Environment.NewLine,summary)+Environment.NewLine+Environment.NewLine+"完整记录"+Environment.NewLine+detail;
    }
    private static string ResetFailure(string detail)
    {
        var issues=detail.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
            .Where(s=>s.StartsWith("[失败]") || s.StartsWith("[部分完成]") || s.StartsWith("[未核实]") || s.StartsWith("[中止]") ||
                      s.StartsWith("[跟踪] SAVE_FAILED") || s.StartsWith("[跟踪] START_FAILED") || s.StartsWith("[错误]") ||
                      s.Contains("拒绝访问") || s.Contains("访问被拒绝") || s.IndexOf("access is denied",StringComparison.OrdinalIgnoreCase)>=0)
            .Distinct().Take(5).ToArray();
        if(issues.Length==0) return detail;
        return String.Join(Environment.NewLine,issues)+Environment.NewLine+Environment.NewLine+"完整记录"+Environment.NewLine+detail;
    }
    private Task<Result> Call(Operation job,Guid? id,string confirmation,int? metric=null,Action<string> progress=null)
    {
        return Task.Run(()=>CheckResult(job,backend.Run(job,id,confirmation,metric,progress)));
    }
    private static Result CheckResult(Operation job,Result result)
    {
        if (result==null) throw new InvalidDataException("脚本没有返回结果。");
        if(result.Code!=0)
        {
            string label=ResetOptions.Index(job)>=0?"重置工具退出码 ":"退出码 ";
            throw new InvalidOperationException(label+result.Code+Environment.NewLine+result.AllText);
        }
        return result;
    }
    private Task<InventoryView> BeginInventory(bool withPath=true)
    {
        return Task.Run(delegate {
            var result=CheckResult(Operation.Inventory,backend.Run(Operation.Inventory,null,""));
            var view=new InventoryView{Rows=Adapter.ParseInventory(result.Out),Warning=result.Err};
            if(withPath){
                // Resolve local routes on the same worker as discovery. Never delay
                // the first route view for the desktop notification debounce.
                try{view.Path=SystemPathView.Read(view.Rows.ToArray(),demo);}
                catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
            }
            return view;
        });
    }
    private async Task<List<Adapter>> ReadInventory(bool keepReport=false)
    {
        // Consume prior change notifications; changes arriving during this read still queue another refresh.
        topologyDirty=false;
        InvalidateInventory(!keepReport);
        return (await BeginInventory(false)).Rows;
    }
    private async Task Execute(Operation job,string confirmation,bool locate)
    {
        if(!OperationGate.TryEnter()) { Status("已有网络操作在执行，请稍后重试。",true); return; }
        bool writeStarted=false;
        // A completed initial read binds synchronously. Avoid toggling the entire visual tree for it.
        bool showBusy=job!=Operation.Inventory || firstInventory==null || !firstInventory.IsCompleted;
        ChangeEvidence previous=null;
        string title="读取网卡";
        try
        {
            if(showBusy) {
                SetBusy(true,job==Operation.Inventory && !locate);
                canCancel=job==Operation.Inventory || ReadTools.Contains(job);
            }
            if(job==Operation.Inventory)
            {
                if(showBusy) {
                    Status("正在读取本机网卡…  Esc 取消读取");
                    if (inventory.Count==0) { Show("EmptyList",true); Label("EmptyList","正在读取网卡…"); }
                }
                bool previouslySelected=Selected!=null;
                if(firstInventory==null) {
                    topologyDirty=false;
                    if(!locate) InvalidateInventory();
                }
                var read=firstInventory??BeginInventory();
                firstInventory=null;
                var inventoryResult=await read;
                var data=inventoryResult.Rows;
                SetRows(data,locate,inventoryResult.Path);
                if(inventoryResult.Warning.Length>0) Publish("读取网卡提示",inventoryResult.Warning,false);
                if(data.Count==0) Status("未找到网卡。请检查设备，接好后刷新。");
                else if(AllCards) Status("已刷新全部 "+data.Count+" 张在场网卡。");
                else if(locate) Status(Selected!=null?"已定位到 "+Selected.Name+"。":"没有唯一推荐的网卡，请手动选择。");
                else if(previouslySelected && Selected==null) Status("原网卡已不在列表中，请重新选择。",true);
                else Status(Selected!=null?"已读取 "+data.Count+" 张网卡，当前选中 "+Selected.Name+"。":"已刷新网卡。请选择要检查的设备。");
                return;
            }

            int i=ResetOptions.Index(job);
            title=job==Operation.Proxy?"代理检查":job==Operation.Last?"最近记录":job==Operation.LastDeep?"深度重置记录":
                job==Operation.LastAdapters?"网卡重装记录":job==Operation.History?(confirmation==""?"历史记录":"记录 "+confirmation):ResetOptions.Titles[i];
            Status("正在"+title+"…"+(canCancel?"  Esc 取消读取":""));
            reports.Remove(ReportKey()); ShowReport();
            Label("BlankLabel","正在处理，请稍候…");
            if(i>=0)previous=await ChangeEvidence.LocalSnapshot(demo,true);
            writeStarted=i>=0;
            Action<string> progress=writeStarted?BeginLive(title):null;
            Result result=null;
            string error=null;
            try { result=await Call(job,null,confirmation,null,progress); }
            catch(Exception ex) { if(!writeStarted)throw; error=ex.Message; }
            if(writeStarted)InvalidateDevices();
            string changes=writeStarted?await ChangeEvidence.LocalChanges(previous,demo):"";
            if(error!=null){
                Publish(title+" · 未完成",ResetFailure(error)+changes,true);
                Status("操作未全部完成，设置可能已部分变更。请查看结果。",true);
                return;
            }
            string text=job==Operation.Proxy?ResetOptions.FormatCheck(result.AllText):result.AllText;
            if(job==Operation.History && confirmation=="") {
                foreach(var key in reports.Keys.Where(k=>k.StartsWith("read:4:")).ToArray()) reports.Remove(key);
                FillHistory(text);
            }
            Publish(title,writeStarted?ResetSummary(text)+changes:text,false);
            if(job==Operation.History && confirmation=="") Status("找到 "+(C<ComboBox>("HistoryChoice").Items.Count-1)+" 条记录，可从列表中选择后读取。");
            else if(job==Operation.Last || job==Operation.LastDeep || job==Operation.LastAdapters || job==Operation.History) Status("已完成只读查询。上次操作是否成功请看报告。");
            else if(i>=0) Status(demo?"模拟完成，未修改本机网络。":i>0?"操作已结束。请保存工作，按报告提示手动重启并复查网络。":"已完成，请重新打开浏览器和终端。");
            else Status(title+" 已完成。");
        }
        catch(OperationCanceledException) { if (job==Operation.Inventory) FilterRows(); Status("已取消只读查询。"); ShowReport(); }
        catch(Exception ex)
        {
            if(job==Operation.Inventory) SetRows(new List<Adapter>(),false);
            if(writeStarted && ResetOptions.Index(job)>=0) InvalidateDevices();
            Publish(title+" · 未完成",writeStarted?ResetFailure(ex.Message):ex.Message,true);
            Status(writeStarted?"操作未全部完成，设置可能已部分变更。请查看结果。":"读取未完成，请查看结果后重试。",true);
        }
        finally
        {
            try
            {
                if(writeStarted) EndLive();
                if(showBusy && !Closed) SetBusy(false);
            }
            finally { OperationGate.Leave(); }
        }
    }
    private void InvalidateDevices()
    {
        InvalidateInventory();
        // A system-wide change invalidates cached state and previous read-only reports, even on partial failure.
        FillHistory("");
        foreach (var key in reports.Keys.Where(k=>k.StartsWith("read:")).ToArray()) reports.Remove(key);
        foreach (var key in reports.Keys.Where(k=>k.StartsWith("card:")).ToArray()) reports.Remove(key);
        loading=true;
        try
        {
            C<CheckBox>("ApplyAll").IsChecked=false;
            inventory.Clear(); adapters.ItemsSource=null; preferred=null; firstList=true;ResetConnection();
            filter.Clear(); Label("Count","0");
            Show("EmptyList",true); Label("EmptyList","系统操作后请刷新网卡列表。");
        }
        finally { loading=false; }
    }
}
