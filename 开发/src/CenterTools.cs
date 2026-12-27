using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using Microsoft.Win32;

internal sealed partial class CenterForm
{
    private StackPanel PageTools {get{return C<StackPanel>("PageTools");}}
    private StackPanel MoreTools {get{return C<StackPanel>("MoreTools");}}
    private CenterItem[] allProfiles=new CenterItem[0];
    private CenterItem loadedProfile;
    private TextBlock recognized;
    private bool showFollow;
    private string quickToken="";
    private string quickRevision="";
    internal bool LocalListsChanged {get;private set;}
    internal void StartAt(string kind,string token="",string revision="")
    {
        showCommands=kind=="Search";if(showCommands)kind="Device";
        showFollow=kind=="Tracking";
        recoveryGuide=kind=="RecoveryGuide";if(recoveryGuide)kind="History";
        int n=Array.IndexOf(kinds,showFollow?"Route":kind);
        if(n<0) return;
        quickToken=token??"";quickRevision=revision??"";
        loading=true;
        try { sections.SelectedIndex=n; }
        finally { loading=false; }
    }
    private TextBlock Caption(string value)
    {
        return new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=(Brush)Window.FindResource("Muted"),Margin=new Thickness(0,3,0,7)};
    }
    private Button Tool(string id,string title,Action run,string hint=null)
    {
        var b=new Button { Content=title,Margin=new Thickness(0,0,6,6),Style=(Style)Window.FindResource("Soft"),ToolTip=hint };
        AutomationProperties.SetName(b,title);
        b.Click+=delegate {
            if(busy || confirmOpen || closing) return;
            try { run(); } catch(Exception e){Note(e.GetBaseException().Message,true);}
        };
        inputs["_"+id]=b;
        return b;
    }
    private static WrapPanel Line(params UIElement[] elements)
    {
        var p=new WrapPanel();
        foreach(var x in elements) p.Children.Add(x);
        return p;
    }
    private static Expander Fold(string heading,UIElement content)
    {
        return new Expander{Header=heading,Content=content,Margin=new Thickness(0,1,0,9),Padding=new Thickness(1,7,1,1),
            HorizontalContentAlignment=HorizontalAlignment.Stretch};
    }
    private Grid ToolPair(FrameworkElement a,FrameworkElement b)
    {
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        grid.Children.Add(a); grid.Children.Add(b);
        pairs.Add(grid); ArrangePair(grid,StackFields);
        return grid;
    }
    // Cache only display models for a short return visit. Never return a cached
    // preview, restore record, diagnostic, captured profile or write response.
    private sealed class RecentView
    {
        internal CenterReply Data;
        internal string Key;
        internal readonly System.Diagnostics.Stopwatch Age=System.Diagnostics.Stopwatch.StartNew();
    }
    private readonly Dictionary<string,RecentView> recentViews=new Dictionary<string,RecentView>();
    private int viewGeneration;
    private volatile bool cancelledRead;
    private string loadedHistory="";
    private static string ViewKey(CenterRequest request)
    {
        return String.Join("\n",request.Id,request.Index,request.Name,request.Model);
    }
    internal void InvalidateViews()
    {
        viewGeneration++;recentViews.Clear();StopBundleHint();
        // Never dismiss a write, pending keep/rollback prompt or a local save.
        // Changes to the device list invalidate previews prepared against that list.
        if(!busy && !closing && !awaiting && confirmOpen && review!=null &&
            review.Mode=="Preview" && review.Kind!="Retention"){
            EndSheet();review=null;plan=null;
            Note("设备或网络状态已变化，请重新预览。草稿仍保留。",true);
        }
    }
    private void DropPage(CenterRequest request)
    {
        string view=ViewKey(request);
        recentViews.Remove(request.Kind+"\n"+view);
        if(request.Kind=="Address" || request.Kind=="Stack")recentViews.Remove("Profiles\n"+view);
        if(request.Kind=="Address")recentViews.Remove("Route\n"+view);
    }
    private void CheckReadCancellation(CenterRequest request)
    {
        if(request.Writes)return;
        if(cancelledRead)throw new OperationCanceledException();
        if(!String.IsNullOrEmpty(request.DisplayGeneration) && request.DisplayGeneration!=viewGeneration.ToString())
            throw new InvalidOperationException("设备或网络状态已变化，已丢弃这次结果。请重新读取。");
    }
    private void RememberPage(CenterRequest req,CenterReply reply)
    {
        if(req.Mode=="Read" && !req.Fields.ContainsKey("SkipRecognition") && (req.Kind=="Route" || req.Kind=="Stack" || req.Kind=="Driver" || req.Kind=="Profiles"))
            {
            foreach(var stale in recentViews.Where(x=>x.Value.Age.ElapsedMilliseconds>=4000).Select(x=>x.Key).ToArray())recentViews.Remove(stale);
            recentViews[req.Kind+"\n"+ViewKey(req)]=new RecentView{Key=ViewKey(req),Data=reply};
        }
    }
    private void LoadOnVisit(CenterRequest req)
    {
        RecentView save;
        if(quickToken=="" && !showFollow && recentViews.TryGetValue(req.Kind+"\n"+ViewKey(req),out save) &&
            save.Key==ViewKey(req) && save.Age.ElapsedMilliseconds<4000){
            req.OnVisit=true;Display(req,save.Data);RestoreAfterListing(req); UpdateActions();
            Note("已显示 4 秒内的查询结果，按 F5 立即核对。预览会重新读取。");
        }else { req.OnVisit=true;RunRead(req); }
    }
    private void ClearTools()
    {
        ResetFilters();PageTools.Children.Clear(); MoreTools.Children.Clear();
        historyPage=0; historyPages=1; loadedHistory=""; snapshot=null; compareToken="";
        loadedProfile=null; recognized=null; routeItems=new CenterItem[0]; trackingRows=new CenterItem[0];
        diagnosticReport=""; measured=null;
    }
    private void SetupTools()
    {
        switch(Kind) {
            case "Endpoints": EndpointTools();break;
            case "Driver":
                PageTools.Children.Add(Line(Tool("Offload","RSS / RSC / LSO 运行状态",()=>RunRead(new CenterRequest("Read","Offload",Selected))),
                    Tool("DriverProps","全部驱动属性",()=>RunRead(new CenterRequest("Read","Driver",Selected)))));
                break;
            case "Address": ProfileTools(); break;
            case "Route": RouteTools(); break;
            case "History": HistoryTools(); break;
            case "Snapshots": SnapshotTools(); break;
            case "Diagnose": DiagnosticTools(); break;
            case "Monitor": MonitorTools(); break;
            case "Paths": PathTools(); break;
            case "Quality": QualityTools(); break;
            case "Dns": DnsTools(); break;
            case "Doh": DohTools(); break;
            case "Proxy": ProxyTools(); break;
            case "Bundle": BundleTools();break;
            case "DnsCache": cacheRows=new CenterItem[0];CacheTools(); break;
        }
    }
    private void UpdateTools(bool ready)
    {
        if(Kind=="Driver" && inputs.ContainsKey("_Offload"))inputs["_Offload"].IsEnabled=inputs["_DriverProps"].IsEnabled=ready;
        if(Kind=="Bundle")UpdateBundle(ready);
        else if(Kind=="Address" && inputs.ContainsKey("_Update")) {
            inputs["_Update"].IsEnabled=loadedProfile!=null && allProfiles.Contains(loadedProfile);
            inputs["_Export"].IsEnabled=loadedProfile!=null;
            inputs["_Copy"].IsEnabled=loadedProfile!=null;
        } else if(Kind=="History" && inputs.ContainsKey("_Prev")) {
            UpdateHistoryTools(ready);
            inputs["_Prev"].IsEnabled=ready && historyPage>0;
            inputs["_Next"].IsEnabled=ready && historyPage<historyPages-1;
        } else if(Kind=="Snapshots" && inputs.ContainsKey("_Pin")) UpdateSnapshotTools(ready);
        else if(Kind=="Route" && inputs.ContainsKey("_Batch")) UpdateRouteTools(ready);
        else if((Kind=="Diagnose" || Kind=="Quality") && inputs.ContainsKey("_Report")) inputs["_Report"].IsEnabled=!busy && diagnosticReport!="";
    }
    private bool DisplayTools(CenterRequest req,CenterReply reply)
    {
        switch(req.Kind) {
            case "Proxy": LoadProxy(reply);break;
            case "ProxyHistory":C<ComboBox>("_ProxyHistory").ItemsSource=reply.Items;
                C<ComboBox>("_ProxyHistory").SelectedIndex=reply.Items.Length>0?0:-1;break;
            case "SnapshotSurvey":case "ReviewChange":ShowChangeReview(req,reply);break;
            case "Bundle": DisplayBundles(reply);break;
            case "BundleMatch": Detail(reply.Detail);C<ScrollViewer>("FormScroll").ScrollToEnd();break;
            case "Dot":
                dotKnown=reply.Fields.ContainsKey("Dot") && reply.Fields["Dot"]!="unknown";
                Set("_Dot",dotKnown?reply.Fields["Dot"]:"");inputs["_Dot"].IsEnabled=inputs["_DotSet"].IsEnabled=dotKnown;
                dotStatus.Text=reply.Info;break;

            case "HistoryDetail":
                if(req.Token!=reply.Token || String.IsNullOrWhiteSpace(reply.Detail))throw new InvalidDataException("备份编号不匹配或详情为空。");
                loadedHistory=reply.Token; ShowUndoChoices(reply.Items);Detail(reply.Detail);break;
            case "Route": ShowRoutes(reply);break;
            case "Tracking": ShowTracking(reply);break;
            case "Snapshots": ShowSnapshots(reply);break;
            case "SnapshotDetail": ShowSnapshot(reply);break;
            default:return false;
        }
        Note((demo?"演示 · ":"")+reply.Info); return true;
    }
    private async Task RefreshTools(CenterRequest req,string token,string revision="")
    {
        var reply=await Task.Run(()=>channel.Send(req,null));
        CheckReadCancellation(req);reply.Check(req);
        if(req.Kind=="Profiles" && loadedProfile!=null && loadedProfile.Token==token) {
            // A locally accepted update may advance the revision. A plain refresh never does.
            var changed=reply.Items.FirstOrDefault(p=>p.Token==token);
            if(changed!=null) loadedProfile=changed;
            else if(loadedProfile.Extra("Binding")=="") loadedProfile=null;
        }
        Display(req,reply);
        if(req.Kind=="Bundle" && !String.IsNullOrEmpty(revision)) {
            var saved=reply.Items.FirstOrDefault(item=>item.Token==token && item.Extra("Revision")==revision);
            if(saved!=null) {
                C<ComboBox>("_BundlePicker").SelectedItem=saved;
                loadedGroup=saved;
                ShowDraft(draftList.SelectedIndex);
            }
        }
        if(req.Kind=="Snapshots") await LoadFirstSnapshot(reply,token);
    }
    private void InvalidateToolsAfterApply()
    {
        if(Kind=="Address" && recognized!=null) recognized.Text="配置可能已变化，请重新读取现状。";
        if(Kind=="Route") {
            FillTable(C<DataGrid>("_RoutesGrid"),null);routeItems=new CenterItem[0]; trackingRows=new CenterItem[0];
            rows.ItemsSource=null;Visible("ListBoxPanel",false);
            C<ComboBox>("_Track").ItemsSource=null; RouteEditable(true);
        }
        if(Kind=="Stack" || Kind=="History") {rows.ItemsSource=null;Visible("ListBoxPanel",false);}
        if(Kind=="History" || Kind=="Snapshots") ClearComparison();
        if(Kind=="Proxy"){rows.ItemsSource=null;proxyNotes="";ShowProxyRow(null);Visible("ListBoxPanel",false);}
        if(Kind=="Doh"){rows.ItemsSource=null;Visible("ListBoxPanel",false);dotKnown=false;inputs["_Dot"].IsEnabled=inputs["_DotSet"].IsEnabled=false;dotStatus.Text="请重新核实 DoT 状态。";}
        if(Kind=="Snapshots") snapshot=null;
        LocalListsChanged=true;
    }

    private bool showCommands;
    private static readonly Dictionary<string,string> searchTerms=new Dictionary<string,string>{
        {"Address","IP 地址 固定 静态 DHCP 自动 DNS 网关 多地址 方案 备份 导入 导出 分类 Wi-Fi SSID 绑定 配置文件"},
        {"Route","网段 掩码 跃点 路由表 下一跳 默认 出口 源地址 查询 竞争 跟随 DHCP CIDR CSV 批量"},
        {"Device","启用 禁用 设备 重命名 名称 重启 DHCP 续租 网络类型 专用 公用"},
        {"Stack","转发 强主机 弱主机 接口协议 跃点 DNS MTU metric forwarding"},
        {"Driver","接收端缩放 队列 分段合并 大包发送 卸载 RSS RSC LSO 电源 管理 速率 双工 网卡高级属性 驱动 VLAN 优先级 虚拟局域网"},
        {"Domain","NRPT 域名 内网 规则 指定 DNS"},{"Port","TCP 监听 映射 端口代理 portproxy 转发"},
        {"Sharing","ICS NAT Internet 网络共享 热点"},{"Firewall","防火墙 端口 TCP UDP 规则 入站"},
        {"OldDevice","拔除 旧设备 残留 卸载 删除 清理"},{"Diagnose","连接 检测 DNS 测速 代理 VPN TUN Ping 信号 脱敏 报告 故障 延迟 丢包 认证"},
        {"History","回滚 撤销 恢复 备份 历史 日志 失败 详情 待核实"},{"Snapshots","撤销 备份 恢复 快照 初始 最近可用 对比 还原"},
        {"Monitor","流量 监控 实时 上行 下行 速率 上传 下载 延迟 断网 重连 时间线 丢包 网关"},
        {"Doh","DNS HTTPS 加密 安全 DoH DoT TLS 模板 明文回退"},
        {"Paths","出口 VPN TUN 路径 预演 网络 分流 跃点 默认网关 目标"},
        {"Quality","P95 抖动 速度 丢包 接收 发送 错误 异常 MTU 延迟 排查 TLS DNS TCP 诊断 修复"},
        {"Dns","DNS 测速 延迟 自定义 域名 MX A AAAA TXT CNAME DoH DoT PTR NS SOA SRV CAA 解析 方案 排名"},
        {"DnsCache","本地 DNS 查询 缓存 清理 域名"},
        {"Proxy","代理 残留 终端 环境变量 HTTP_PROXY HTTPS_PROXY NO_PROXY ALL_PROXY PAC WinHTTP Git npm pip"},
        {"Endpoints","本机 端口 进程 连接 TCP UDP IPv4 IPv6 监听 PID 地址"},
        {"Wifi","Wi-Fi 无线 WLAN 优先级 自动连接 已保存网络 连接顺序"},
        {"AdapterOptions","网卡参数 租约 DHCP DNS 后缀 电源 唤醒 IPv6 自动配置 邻居发现"},
        {"Bundle","多网卡 计划 搭配 模式 切换 多接口 代理 回滚 批量 保存 MTU IPv6 绑定"}
    };
    private void SetupCommands()
    {
        On("Find",FindCommand);On("CloseSearch",HideCommands);
        C<TextBox>("CommandFilter").TextChanged+=delegate {FilterCommands();};
        C<ListBox>("CommandList").MouseDoubleClick+=delegate {ChooseCommand();};
    }
    private void FindCommand()
    {
        showCommands=false;
        if(closing || busy || confirmOpen)return;
        C<Grid>("Editor").IsEnabled=false;Visible("Commands",true);
        var f=C<TextBox>("CommandFilter");f.Clear();FilterCommands();f.Focus();
    }
    private void HideCommands()
    {
        Visible("Commands",false);C<Grid>("Editor").IsEnabled=true;C<Button>("Find").Focus();
    }
    private void FilterCommands()
    {
        var words=C<TextBox>("CommandFilter").Text.Trim().Split(new char[]{' '},StringSplitOptions.RemoveEmptyEntries);
        var options=Enumerable.Range(0,kinds.Length).Where(i=>words.All(term=>
            (pages[i]+" "+headings[i]+" "+searchTerms[kinds[i]]).IndexOf(term,StringComparison.CurrentCultureIgnoreCase)>=0));
        var list=C<ListBox>("CommandList");
        list.ItemsSource=options.Select(i=>new Option(kinds[i],headings[i])).ToArray();
        list.SelectedIndex=list.Items.Count>0?0:-1;
        if(list.SelectedIndex>=0)list.ScrollIntoView(list.SelectedItem);
        Text("CommandStatus",list.Items.Count==0?"没有匹配项，可搜索 DNS、网关或快照。":"↑ ↓ 选择    Enter 打开    Esc 返回    ·    仅导航");
    }
    private void ChooseCommand()
    {
        var choice=C<ListBox>("CommandList").SelectedItem as Option;
        if(choice==null) return;
        HideCommands();sections.SelectedIndex=Array.IndexOf(kinds,choice.Key);sections.ScrollIntoView(sections.SelectedItem);
    }
    private bool HandleCommandKey(KeyEventArgs e)
    {
        if(C<Grid>("Commands").Visibility==Visibility.Visible){
            var list=C<ListBox>("CommandList");
            if(e.Key==Key.Escape){HideCommands();return true;}
            if(e.Key==Key.Enter && !C<Button>("CloseSearch").IsKeyboardFocused){ChooseCommand();return true;}
            if((e.Key==Key.Down || e.Key==Key.Up) && list.Items.Count>0){
                list.SelectedIndex=Math.Max(0,Math.Min(list.Items.Count-1,list.SelectedIndex+(e.Key==Key.Down?1:-1)));
                list.ScrollIntoView(list.SelectedItem);return true;
            }
            return e.Key==Key.F5;
        }
        if(busy || confirmOpen || Keyboard.Modifiers!=ModifierKeys.Control)return false;
        if(e.Key==Key.K){FindCommand();return true;}
        if(e.Key==Key.F && (Kind=="Address" || Kind=="Route")){
            if(Kind=="Address"){showPlans=true;LayoutEditor();C<Expander>("_Manage").IsExpanded=true;}
            var box=C<TextBox>(Kind=="Address"?"_Search":"_Filter");box.BringIntoView();box.Focus();box.SelectAll();return true;
        }
        if(Kind!="Address")return false;
        if(e.Key==Key.S){Save();return true;}
        if(e.Key>=Key.D1 && e.Key<=Key.D9){
            int n=(int)e.Key-(int)Key.D1;
            if(n<profiles.Items.Count) { profiles.SelectedIndex=n; C<ScrollViewer>("FormScroll").ScrollToHome(); }
            else Note("当前列表没有对应序号的方案。");
            return true;
        }
        return false;
    }
    private void ProfileTools()
    {
        var body=new StackPanel();
        recognized=Caption("读取现状后，按方案中指定的字段识别匹配项。");
        PageTools.Children.Add(recognized);
        body.Children.Add(ToolPair(Field("_Search","搜索名称、设备或 Wi-Fi"),Field("_Sort","排列方式","rank","rank=按排序号|name=按名称|time=最近保存")));
        body.Children.Add(ToolPair(Field("_Group","方案分类（选填）"),Field("_GroupView","按分类筛选","all","all=所有分类")));
        C<TextBox>("_Group").MaxLength=32;
        C<ComboBox>("_GroupView").SelectionChanged+=delegate {if(!loading)FilterProfiles();};
        body.Children.Add(ToolPair(Field("_Bind","适用网卡","any","any=任意网卡|one=仅顶部所选网卡"),Field("_Rank","排序号（小的排在前面）","100")));
        body.Children.Add(Field("_Wifi","关联 Wi-Fi 名称（选填）","",null,"连接时由托盘提醒，不会自动应用。精确匹配，留空则不关联。"));
        AddShortcutFields(body);
        body.Children.Add(Line(Tool("Update","更新或改名",()=>SaveProfile(true)),Tool("Copy","复制为新方案",()=>SaveProfile(false,true)),
            Tool("Import","导入 JSON",ImportProfile),Tool("Export","导出所选",ExportProfile,"只导出已保存的名称与 IP、DNS，明文文件请妥善保管。")));
        var exp=Fold("管理方案 · 搜索、排序、绑定与迁移",body);
        inputs["_Manage"]=exp; PageTools.Children.Add(exp);
        C<TextBox>("_Search").TextChanged+=delegate { if(!loading) DelayFilter("profile",FilterProfiles,allProfiles.Length); };
        C<ComboBox>("_Sort").SelectionChanged+=delegate { if(!loading) DelayFilter("profile",FilterProfiles,allProfiles.Length); };
    }
    private CenterRequest ProfileRequest()
    {
        var req=new CenterRequest("Read","Profiles",Selected);
        if(quickToken!="")req.Fields["SkipRecognition"]="yes";
        return req;
    }
    private void LoadProfile(CenterItem item)
    {
        loadedProfile=item;
        Populate(item.Values,true);
        Set("_Rank",item.Extra("Rank")==""?"100":item.Extra("Rank"));
        Set("_Group",item.Extra("Group"));
        SetShortcutFields(item);
        Set("_Wifi",item.Extra("Wifi")); Set("_Bind",item.Extra("Binding")==""?"any":"one");
        bool match=BindingMatches(item,Selected);
        if(!match) { recognized.Text="已绑定其他网卡。请选择原网卡，或先另存新方案。"; }
        else recognized.Text="已载入「"+item.Title+"」 · "+(item.Extra("Binding")==""?"通用方案":"仅限当前网卡")+
            (item.Extra("Wifi")==""?"":" · Wi-Fi  "+item.Extra("Wifi"));
        UpdateActions();
    }
    internal static bool BindingMatches(CenterItem p,Adapter card)
    {
        return p.Extra("Binding")=="" || (card!=null && String.Equals(p.Extra("Binding"),card.Id.ToString("D"),StringComparison.OrdinalIgnoreCase));
    }
    internal static bool MatchesProfile(CenterItem p,Adapter card,Dictionary<string,string> fields)
    {
        if(!BindingMatches(p,card))return false;
        int n=0;
        foreach(var v in p.Values) {
            if(v.Value=="keep" || v.Value=="") {
                if(v.Value!="" || (!v.Key.StartsWith("Gw") && !v.Key.StartsWith("Ip"))) continue;
            }
            string actual;
            if(!fields.TryGetValue(v.Key,out actual) || !String.Equals(v.Value,actual,StringComparison.OrdinalIgnoreCase)) return false;
            n++;
        }
        return n>0;
    }
    private void IdentifyProfile(Dictionary<string,string> fields)
    {
        if(fields.Count==0 || Selected==null || allProfiles.Length==0) return;
        string[] matches=allProfiles.Where(x=>MatchesProfile(x,Selected,fields)).Select(x=>x.Title).ToArray();
        recognized.Text=matches.Length==0?"当前配置未匹配已存方案。":"当前匹配    "+String.Join("、",matches.Take(3))+(matches.Length>3?" 等 "+matches.Length+" 份":"");
    }
    internal static int Priority(CenterItem item)
    {
        int rank;return Int32.TryParse(item.Extra("Rank"),out rank)?rank:100;
    }
    private void FilterProfiles()
    {
        var previous=profiles.SelectedItem;
        var key=Get("_Search");var group=Get("_GroupView");
        IEnumerable<CenterItem> list=allProfiles.Where(x=>(group=="all" || group==":"+x.Extra("Group")) && (x.Title+" "+x.Extra("Device")+" "+x.Extra("Wifi")+" "+x.Extra("Group")).IndexOf(key,StringComparison.CurrentCultureIgnoreCase)>=0);
        if(Get("_Sort")=="name")list=list.OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase);
        else if(Get("_Sort")=="rank")list=list.OrderBy(Priority);
        list=list.OrderByDescending(x=>x.Extra("Favorite")=="yes");
        bool previousLoading=loading;loading=true;
        try {profiles.ItemsSource=list.ToArray(); profiles.SelectedItem=previous;}
        finally{loading=previousLoading;}
        C<Button>("RemoveProfile").IsEnabled=profiles.SelectedItem!=null;
    }
    private void DisplayProfiles(CenterReply reply)
    {
        allProfiles=reply.Items;
        var previous=loadedProfile;
        var current=previous==null?null:allProfiles.FirstOrDefault(p=>p.Token==previous.Token && p.Extra("Revision")==previous.Extra("Revision"));
        // Keep the origin of the form even if a filter, reload or concurrent edit
        // removes the selection. Stale/bound drafts cannot be applied as free text.
        if(current!=null) loadedProfile=current;
        loading=true;
        try {
            profiles.SelectedIndex=-1;Set("_Search","");
            var groups=C<ComboBox>("_GroupView");groups.Items.Clear();groups.Items.Add(new Option("all","所有分类"));
            foreach(string g in allProfiles.Select(x=>x.Extra("Group")).Distinct().OrderBy(x=>x))groups.Items.Add(new Option(":"+g,g==""?"未分类":g));
            groups.SelectedIndex=0;FilterProfiles();
            if(current!=null)profiles.SelectedItem=current;
        }
        finally { loading=false; }
        recognized.Text=allProfiles.Length==0?"还没有方案。可备份现状，也可填写下方地址后保存。":"共 "+allProfiles.Length+" 份方案，读取现状可识别当前配置。";
        if(previous==null) IdentifyProfile(reply.Fields);
        else recognized.Text=current==null?"原方案已修改或移除。请重新选择，或将草稿另存为新方案。":
            !BindingMatches(current,Selected)?"已绑定其他网卡。请选择原网卡，或先另存新方案。":"已载入「"+current.Title+"」 · 已保留表单内容";
        UpdateActions();
        Note((demo?"演示 · ":"")+reply.Info);
    }
    private void SetProfileReference(CenterRequest req)
    {
        if(req.Mode!="Preview" || loadedProfile==null) return;
        req.Token=loadedProfile.Token; req.Revision=loadedProfile.Extra("Revision");
    }
    private async Task OpenQuickProfile()
    {
        var p=allProfiles.FirstOrDefault(x=>x.Token==quickToken);
        quickToken="";
        if(p==null || !BindingMatches(p,Selected) || (quickRevision!="" && quickRevision!=p.Extra("Revision"))) {
            Note("快捷方案或适用网卡已经改变，请重新选择。",true);return;
        }
        profiles.SelectedItem=p; LoadProfile(p);
        if(Selected==null){ Note("请先选择网卡，再载入方案。");return; }
        var request=Make("Preview"); ConfigureGuard(request);
        var reply=await Task.Run(()=>channel.Send(request,null));
        CheckReadCancellation(request);reply.Check(request); review=request;plan=reply;
        ShowSheet("快捷切换 · "+p.Title,reply.Info+GuardedMessage(reply),reply.Detail,"调用方式    "+reply.Command,demo?"模拟应用":"确认应用","",false);
        Note("已核对快捷方案，请确认网卡和差异。");
    }
    private void SaveProfile(bool update,bool copy=false)
    {
        if(update && loadedProfile==null) return;
        if(Get("_Bind")=="one" && Selected==null){Note("请先选择要绑定的网卡。",true);return;}
        if(update && !BindingMatches(loadedProfile,Selected) && Get("_Bind")=="one"){Note("该方案已绑定其他网卡，请选择原网卡或另存。",true);return;}
        review=Make("Save");review.Kind="Profiles";plan=null;
        if(update){review.Token=loadedProfile.Token;review.Revision=loadedProfile.Extra("Revision");}
        review.Binding=Get("_Bind")=="one"?review.Id:"";
        review.Group=Get("_Group");review.Wifi=C<TextBox>("_Wifi").Text;review.Rank=Get("_Rank");
        string summary="分类    "+(review.Group==""?"未分类":review.Group)+"\r\n适用范围    "+(review.Binding==""?"任意网卡":review.Name)+"\r\n关联 Wi-Fi    "+(review.Wifi==""?"未设置":review.Wifi)+
            "\r\n排序号    "+review.Rank+"\r\n\r\n"+ProfileFiles.Describe(review.Fields);
        summary+=CopyShortcutFields(review,copy);
        ShowSheet(update?"更新方案 · "+loadedProfile.Title:"保存 IP 与 DNS 方案",update?"覆盖已存的方案内容，可同时修改名称。":"保存表单内容，不修改网卡。",
            summary,"方案由当前 Windows 用户加密，保存在程序目录的 logs 中。",update?"更新方案":"保存","",true);
        if(update || copy) {
            var box=C<TextBox>("ExtraInput"); box.Text=loadedProfile.Title+(copy?" 副本":"");box.SelectAll();
        }
    }
    private void ExportProfile()
    {
        if(loadedProfile==null) return;
        string path=SaveText("导出 IP 与 DNS 明文方案（不含网卡标识和 Wi-Fi）","网络方案.json","JSON 方案|*.json",ProfileFiles.Export(loadedProfile));
        if(path!=null) Note("已导出为明文文件，请妥善保管。");
    }
    private void ImportProfile()
    {
        var text=OpenText("导入 IP 与 DNS 方案","JSON 方案|*.json");
        if(text==null) return;
        var p=ProfileFiles.Parse(text);
        ImportDraft(p);
        recognized.Text="已导入「"+p.Title+"」到草稿。请核对地址和适用网卡。";
        UpdateActions();
        SaveProfile(false); C<TextBox>("ExtraInput").Text=p.Title; C<TextBox>("ExtraInput").SelectAll();
    }
    private void ImportDraft(CenterItem p)
    {
        profiles.SelectedIndex=-1;loadedProfile=null;
        Populate(p.Values,true);Set("_Group",p.Extra("Group"));Set("_Bind","any");Set("_Wifi","");Set("_Rank","100");
        SetShortcutFields(new CenterItem());
    }
    private static string NativeFilter(string filter)
    {
        // Translate display labels only. Keep every file pattern unchanged.
        var parts=filter.Split('|');
        for(int i=0;i+1<parts.Length;i+=2)parts[i]=parts[i+1];
        return OfflineFont.Native(filter,String.Join("|",parts));
    }
    private string OpenText(string title,string filter,int limit=65536)
    {
#if NETWORK_DEMO
        Note("演示模式不读取本机文件。");return null;
#else
        var d=new OpenFileDialog{Title=OfflineFont.Native(title,"Open network data"),Filter=NativeFilter(filter),
            CheckFileExists=true,Multiselect=false};
        if(d.ShowDialog(DialogOwner)!=true)return null;
        using(var stream=new FileStream(d.FileName,FileMode.Open,FileAccess.Read,FileShare.Read)){
            if(stream.Length>limit) throw new InvalidDataException("只接受不超过 "+(limit/1024)+" KiB 的文本。");
            using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true)) return reader.ReadToEnd();
        }
#endif
    }
    private string SaveText(string title,string name,string filter,string text)
    {
#if NETWORK_DEMO
        Note("演示模式不向本机写入文件。");return null;
#else
        var d=new SaveFileDialog{Title=OfflineFont.Native(title,"Export network data - store it privately"),Filter=NativeFilter(filter),
            FileName=OfflineFont.Native(name,"HeiWANGGUAN-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+Path.GetExtension(name)),
            AddExtension=true,DefaultExt=Path.GetExtension(name),OverwritePrompt=true};
        if(d.ShowDialog(DialogOwner)!=true)return null;
        if(!String.Equals(Path.GetExtension(name),Path.GetExtension(d.FileName),StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请使用指定的文件扩展名。");
        File.WriteAllText(d.FileName,text,new UTF8Encoding(true)); return d.FileName;
#endif
    }
}

internal static class ProfileFiles
{
    internal static readonly string[] Keys={"Mode4","Ip4","Gw4","Dns4","Mode6","Ip6","Gw6","Dns6"};
    internal static readonly string[] Labels={"IPv4 分配","IPv4 地址","IPv4 网关","IPv4 DNS","IPv6 分配","IPv6 地址","IPv6 网关","IPv6 DNS"};
    internal static string Describe(Dictionary<string,string> f)
    {
        var list=new List<string>();
        for(int i=0;i<Keys.Length;i++) {
            string value; string mode;
            if(!f.TryGetValue(Keys[i],out value) || value=="keep" || value=="")continue;
            if((i%4==1 || i%4==2) && (!f.TryGetValue("Mode"+Keys[i].Last(),out mode) || mode!="static"))continue;
            list.Add(Labels[i]+"    "+(value=="auto"?(i==4?"清除手动配置":"自动"):value=="static"?"手动":value));
        }
        return String.Join("\r\n",list);
    }
    internal static string Export(CenterItem p)
    {
        var data=new Dictionary<string,string>{{"Format","WindowsNetworkTool.Profile.1"},{"Name",p.Title}};
        if(p.Extra("Group")!="")data.Add("Group",p.Extra("Group"));
        foreach(var k in Keys) if(p.Values.ContainsKey(k))data[k]=p.Get(k);
        return new JavaScriptSerializer().Serialize(data);
    }
    internal static CenterItem Parse(string text)
    {
        var data=new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=3}.DeserializeObject(text) as Dictionary<string,object>;
        if(data==null || !data.ContainsKey("Format") || (data["Format"] as string)!="WindowsNetworkTool.Profile.1" || !data.ContainsKey("Name")) throw new InvalidDataException("方案格式或版本不匹配。");
        var item=new CenterItem();
        foreach(var v in data) {
            var s=v.Value as string;
            if(s==null || s.Length>2000 || s.Any(Char.IsControl))throw new InvalidDataException("方案含无效值。");
            if(v.Key=="Format") continue;
            if(v.Key=="Name") {item.Title=s.Trim();continue;}
            if(v.Key=="Group" && s.Length<=32){item.Meta=new Dictionary<string,string>{{"Group",s.Trim()}};continue;}
            if(!Keys.Contains(v.Key))throw new InvalidDataException("含不支持的方案字段。");
            if(v.Key.StartsWith("Mode") && !new[]{"auto","keep","static"}.Contains(s))throw new InvalidDataException("无效的地址分配方式。");
            item.Values.Add(v.Key,s);
        }
        if(item.Title.Length<1 || item.Title.Length>48 || Describe(item.Values)=="")throw new InvalidDataException("方案需要有效名称和至少一项配置。");
        return item;
    }
}
