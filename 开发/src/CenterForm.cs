using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

internal sealed partial class CenterForm
{
    private sealed class Option
    {
        internal readonly string Key;
        private readonly string title;
        internal Option(string key,string label) { Key=key;title=label; }
        public override string ToString() { return title; }
    }
    private static readonly string[] kinds={"Address","Route","Device","Stack","Driver","Domain","Port","Sharing","Firewall","OldDevice","Diagnose","History","Snapshots","Monitor","Doh","Paths","Quality","Dns","DnsCache","Proxy","Bundle","Endpoints","AdapterOptions","Wifi"};
    private static readonly string[] pages={"IP 与方案","路由表","网卡控制","接口协议","驱动属性","条件 DNS","端口转发","网络共享","入站规则","旧网卡清理","分层诊断","备份与还原","配置快照","实时监测","加密 DNS","出口分析","网络质量","DNS 工具箱","DNS 缓存","代理管理","组合方案","端口与进程","网卡参数","Wi-Fi 偏好"};
    private static readonly string[] headings={"IP 地址与方案","IPv4 / IPv6 路由表","网卡控制","协议与主机模型","网卡高级属性","条件 DNS","TCP 端口转发","Internet 连接共享","局域网入站规则","清理旧网卡实例","分层网络诊断","备份与还原","本卡配置快照","实时连接监测","加密 DNS（DoH / DoT）","VPN 与实际出口分析","网络质量与故障定位","DNS 查询与测速","DNS 缓存与搜索","系统与应用代理","多网卡组合方案","本机端口与进程","网卡参数与电源管理","Wi-Fi 优先级与自动连接"};
    private static readonly string[] notes={
        "先读取当前配置，或从已存方案选择。可单独设置地址或 DNS，保留的协议不会写入。",
        "读取本卡的当前和永久路由。选中条目可调整跃点和保存方式。系统、租约和通告路由仅供查看。",
        "仅操作顶部选定的网卡。可在此查找被禁用的设备。重启和续租会短暂影响连接。",
        "读取并修改单项参数。强主机限制跨接口收发，弱主机允许相应方向的跨接口流量。",
        "选择驱动公布的属性和取值。支持枚举项与可核实的 VLAN ID，保存后可在网卡控制中手动重启设备。",
        "为一个域名或域后缀指定 DNS 服务器。仅编辑本工具创建的本地 NRPT 规则。",
        "默认只在本机环回地址监听。支持 IPv4 和 IPv6 互转，不自动更改防火墙或系统服务。",
        "顶部网卡提供网络，下面选择接收网卡。启用时 Windows 会管理接收端地址与 DHCP。",
        "仅管理本工具的规则。只允许所选网卡在专用网络中接收来自本地子网的指定端口流量。",
        "仅列出已断开且不在场的 USB / PCI 网络设备。移除实例无法撤销，驱动包保留。",
        "检查所选网卡的地址、网关、DNS、代理与 VPN。联网测试使用系统选路，可能经过其他网卡。",
        "选择一条配置中心记录，核对当时的改动并预览还原。还原时重新备份当前值。旧版 IPv4 跃点请在主窗口还原。",
        "保留初始配置、手动快照和确认可用的配置。可单独恢复地址、DNS 或手动路由，写入前会再次核对。",
        "默认暂停。仅在本页启用后采样，切换网卡、离开页面或关闭窗口即停止。",
        "配置 DoH 模板及可识别的系统 DoT 策略。仅当网卡使用对应服务器时生效，企业策略或应用自带 DNS 可能另有设置。",
        "使用本机选路表，不发送探测请求。顶部所选网卡是预期出口，预演仅供比较。",
        "默认只读本卡计数。联网测量按系统选路，目标可能从其他网卡发出。",
        "显式发起查询后才联机。向指定服务器直连查询，不经过系统 DNS 缓存。内网域名请只选择可信的内网服务器。",
        "只读取 Windows 本机解析缓存。清空会影响本机全部应用，缓存将按需重新生成。",
        "选择一个范围，读取并核对设置。应用配置只读。含账号、口令或不支持格式的条目会被隐藏并锁定。",
        "从 IP 与方案、路由表、接口协议、条件 DNS 或代理管理添加设置。按下方顺序执行，各步骤分别备份，共用一次保留确认。",
        "仅查看本机 TCP 和 UDP 端点，不访问远端。选择一行可查看进程路径，离开本页后自动暂停。",
        "读取 DHCP 租约、DNS 后缀、地址注册、路由发现和电源状态。系统或驱动不提供原值时只读。",
        "选择无线网卡和已保存网络。序号越小越优先。Windows 自动连接与本工具自动套用方案分别管理。"
    };
    private readonly Dictionary<string,Control> inputs=new Dictionary<string,Control>();
    private readonly Dictionary<string,FrameworkElement> slots=new Dictionary<string,FrameworkElement>();
    private readonly List<Grid> pairs=new List<Grid>();
    private readonly ICenterTransport channel;
    private readonly bool demo;
    private readonly List<Adapter> adapters;
    private readonly ListBox sections,rows;
    private readonly ComboBox target,profiles;
    private readonly StackPanel fields;
    private readonly DispatcherTimer ticker=new DispatcherTimer();
    private readonly Stopwatch clock=new Stopwatch();
    private bool loading,busy,closing,writing,awaiting,confirmOpen;
    private string phrase="";
    private int seconds;
    private CenterRequest review;
    private CenterReply plan;
    internal Window Window {get;private set;}
    internal bool Changed {get;private set;}
    internal Task Current {get;private set;}
    internal bool Busy { get { return busy; } }
    private int activeTab;
    internal string Kind {get {return kinds[activeTab];}}
    private bool Global { get {return Kind=="Endpoints" || Kind=="Bundle" || Kind=="Proxy" || Kind=="Doh" || Kind=="Dns" || Kind=="DnsCache" || Kind=="History" || Kind=="Domain" || Kind=="Port" || Kind=="OldDevice";} }
    private Adapter Selected { get {return target.SelectedItem as Adapter;} }
    internal T C<T>(string name) where T:class
    {
        Control control;
        if(inputs.TryGetValue(name,out control) && control is T) return (T)(object)control;
        var node=Window.FindName(name) as T;
        if(node==null) throw new InvalidOperationException("找不到配置控件 "+name);
        return node;
    }
    private void Visible(string name,bool state) { C<UIElement>(name).Visibility=state?Visibility.Visible:Visibility.Collapsed; }
    private void Text(string name,string value) { var b=C<TextBlock>(name); b.Text=value??"";b.ToolTip=b.Text; }
    private void ButtonText(string name,string value) { C<Button>(name).Content=value; }
    private void On(string name,Action action) { C<Button>(name).Click+=delegate {action();}; }
    private void Note(string message,bool problem=false)
    {
        Text("Notice",message);
        C<TextBlock>("Notice").Foreground=(Brush)Window.FindResource(problem?"Risk":"Ink");
    }
    private void Detail(string text)
    {
        C<TextBox>("Detail").Text=text??""; Visible("DetailPanel",!String.IsNullOrEmpty(text));
    }
    internal CenterForm(Window owner,ICenterTransport transport,IEnumerable<Adapter> inventory,Adapter selected,bool sample)
    {
        using (var stream=typeof(CenterForm).Assembly.GetManifestResourceStream("CenterWindow.xaml")) Window=(Window)XamlReader.Load(stream);
        OfflineFont.Apply(Window,"Configuration");
        Window.Title+=" · "+ReleaseIdentity.Label;
        Window.Owner=owner;
        Window.Resources.MergedDictionaries.Add(owner.Resources);
        demo=sample;channel=transport;
        // A new portable copy may have no saved plans. The first page is then ready synchronously.
        Current=Task.FromResult(false);
        if(demo) Window.Title+=OfflineFont.Native(" · 仅演示，不修改本机"," - Demo");
        Rect area=SystemParameters.WorkArea;
        Window.Width=Math.Max(Window.MinWidth,Math.Min(Window.Width,area.Width-16));
        Window.Height=Math.Max(Window.MinHeight,Math.Min(Window.Height,area.Height-14));
        fields=C<StackPanel>("Fields"); sections=C<ListBox>("Sections"); rows=C<ListBox>("Rows");
        target=C<ComboBox>("Target"); profiles=C<ComboBox>("Profiles");
        adapters=inventory.Select(c=>new Adapter{Id=c.Id,Name=c.Name,Index=c.Index,Description=c.Description,State=c.State,Speed=c.Online?c.Speed:"",Kind=c.Kind,HasIPv4=c.HasIPv4}).ToList();
        if(selected!=null) selected=adapters.FirstOrDefault(c=>c.Id==selected.Id);
        target.ItemsSource=adapters;
        // No implicit all-device operation. A specific choice is always visible.
        target.SelectedItem=selected;
        sections.ItemsSource=pages; sections.SelectedIndex=0;
        sections.SelectionChanged+=delegate { ChangePage(false); };
        target.SelectionChanged+=delegate { ChangePage(true); };
        rows.SelectionChanged+=delegate {
            if(loading || busy) return;
            var item=rows.SelectedItem as CenterItem;
            if(Kind=="Route" && inputs.ContainsKey("_RoutesGrid"))SyncRouteSelection(item);
            if(item!=null) SelectRow(item);
            UpdateActions();
        };
        profiles.SelectionChanged+=delegate {
            if(loading || busy) return;
            var item=profiles.SelectedItem as CenterItem;
            C<Button>("RemoveProfile").IsEnabled=item!=null;
            if(item!=null) {
                LoadProfile(item);
                Note("已载入「"+item.Title+"」，尚未写入。"+item.Detail);
            }
        };
        InitWorkspace(owner);
        On("Back",BackHome);
        On("Read",ReadPage);
        On("LoadProfiles",()=>RunRead(ProfileRequest()));
        On("Related",()=>RunRead(new CenterRequest("Read","Disabled")));
        On("CancelRead",CancelRead);
        On("Preview",Preview);
        On("Save",Save);
        On("Capture",delegate {
            if(Selected==null || Kind!="Address") return;
            var request=new CenterRequest("Read","Address",Selected);
            request.Fields["Capture"]="yes";
            RunRead(request);
        });
        On("RemoveProfile",DeleteProfile);
        On("Accept",Approve);
        C<Expander>("Technical").Expanded+=delegate{Visible("TechnicalBody",true);};
        C<Expander>("Technical").Collapsed+=delegate{Visible("TechnicalBody",false);};
        C<WrapPanel>("Actions").SizeChanged+=delegate{RefreshDraftState();};
        On("Decline",Decline);
        C<TextBox>("ExtraInput").TextChanged+=delegate { ValidateExtra(); };
        ticker.Interval=TimeSpan.FromMilliseconds(150);
        ticker.Tick+=delegate { Tick(); };
        Window.SizeChanged+=delegate { Resize(); };
        Window.Loaded+=delegate { Resize(); SwitchPage();sections.ScrollIntoView(sections.SelectedItem);if(showCommands && !busy)FindCommand(); };
        Window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
            if(busy) {
                e.Cancel=true;
                if(awaiting) Decide(false);
                else if(!writing) CancelRead();
                else Note("正在核对变更，请稍后再关闭。");
            }
        };
        Window.Closed+=delegate {ShutdownWorkspace();};
        SetupCommands();
        Window.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){ WorkspaceKey(e); };
    }
    private static void ArrangePair(Grid pair,bool narrow)
    {
        pair.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1,GridUnitType.Star);
        Grid.SetColumn(pair.Children[1],narrow?0:1); Grid.SetRow(pair.Children[1],narrow?1:0);
        ((FrameworkElement)pair.Children[0]).Margin=new Thickness(0,0,narrow?0:6,10);
        ((FrameworkElement)pair.Children[1]).Margin=new Thickness(narrow?0:6,0,0,10);
    }
    private void Pair(FrameworkElement first,FrameworkElement second)
    {
        var grid=ToolPair(first,second);
        fields.Children.Add(grid);
    }
    private FrameworkElement Field(string key,string title,string value="",string options=null,string hint="")
    {
        var container=new StackPanel { Margin=new Thickness(0,0,0,10) };
        container.Children.Add(new TextBlock { Text=title,FontSize=13,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5) });
        Control input;
        if(options==null) {
            var box=new TextBox {Text=value,MaxLength=2000};
            box.GotKeyboardFocus+=delegate {box.SelectAll();};
            input=box;
        } else {
            var list=new ComboBox();
            if(options!="") foreach(string part in options.Split('|')) {
                string[] names=part.Split('=');
                list.Items.Add(new Option(names[0],names[1]));
            }
            list.SelectedItem=list.Items.Cast<Option>().FirstOrDefault(x=>x.Key==value);
            input=list;
        }
        AutomationProperties.SetName(input,title);
        if(hint!="") {
            container.Children.Add(input);
            container.Children.Add(new TextBlock{Text=hint,Foreground=(Brush)Window.FindResource("Muted"),FontSize=12,
                Margin=new Thickness(0,4,0,0),TextWrapping=TextWrapping.Wrap});
        } else container.Children.Add(input);
        inputs[key]=input;slots[key]=container;
        return container;
    }
    private void Group(string title)
    {
        fields.Children.Add(new Border { Margin=new Thickness(0,4,0,10),Padding=new Thickness(10,6,10,6),CornerRadius=new CornerRadius(6),
            Background=(Brush)Window.FindResource("Tint"),Child=new TextBlock{Text=title,Foreground=(Brush)Window.FindResource("Teal"),FontWeight=FontWeights.SemiBold} });
    }
    private string Get(string key)
    {
        Control field;
        if (!inputs.TryGetValue(key,out field)) return "";
        if(field is TextBox) return ((TextBox)field).Text.Trim();
        var choice=((ComboBox)field).SelectedItem as Option;
        return choice==null?"":choice.Key;
    }
    private void Set(string key,string value)
    {
        Control field;
        if (!inputs.TryGetValue(key,out field)) return;
        if (field is TextBox) ((TextBox)field).Text=value;
        else {
            var list=(ComboBox)field;
            list.SelectedItem=list.Items.Cast<Option>().FirstOrDefault(x=>x.Key==value);
        }
    }
    private void Toggle(string key,bool show)
    {
        if(slots.ContainsKey(key)) slots[key].Visibility=show?Visibility.Visible:Visibility.Collapsed;
    }
    private void Watch(string field) { C<ComboBox>(field).SelectionChanged+=delegate {if(!loading) UpdateFields();}; }
    private void UpdateFields()
    {
        if (Kind=="Address") {
            foreach (string f in new[]{"4","6"}) {
                bool manual=Get("Mode"+f)=="static";
                Toggle("Ip"+f,manual); Toggle("Gw"+f,manual);
            }
        }
        if(Kind=="Address")LayoutFamily();
        if(Kind=="Wifi"){
            bool order=Get("_Preference")=="Order";
            Toggle("_WifiOrder",order);Toggle("_WifiConnection",!order);
        }
        if(Kind=="Route") Toggle("Cost",Get("Lifetime")!="absent");
        if(Kind=="Device") {
            string name=Get("Control");
            foreach(string key in new[]{"Power","Category","Rename"}) Toggle(key,key==name);
        }
        if(Kind=="Stack") {
            var key=Get("Property");
            Toggle("_Automatic",key.StartsWith("Metric"));
            Toggle("Value",!key.StartsWith("Forward") && !key.StartsWith("Host") && !(key.StartsWith("Metric") && Get("_Automatic")=="auto"));
            Toggle("Forward",key.StartsWith("Forward"));
            Toggle("Host",key.StartsWith("Host"));
        }
        if(Kind=="Domain") Toggle("Servers",Get("Rule")=="set");
        if(Kind=="Port") {Toggle("Other",Get("Rule")=="set"); Toggle("Remote",Get("Rule")=="set");}
    }

    private void SwitchPage()
    {
        if(busy || closing || confirmOpen) return;
        StopBundleHint();
        loading=true;
        try {
            int tab=sections.SelectedIndex;
            if(tab<0) return;
            activeTab=tab;showPlans=false;
            sections.ScrollIntoView(sections.SelectedItem);
            StopMonitoring();StopExtraJobs();ClearTools();
            string kind=Kind;
            if(kind!="Paths" || Selected==null || journey!=null && journey.Card!=Selected.Id)journey=null;
            Text("Heading",headings[tab]);Text("Explanation",notes[tab]);
            Visible("Target",!Global || kind=="Dns" || kind=="Bundle");Visible("Global",Global && kind!="Dns" && kind!="Bundle");
            Text("Global",kind=="History"?"按备份中的原网卡还原":kind=="OldDevice"?"本机 · 未连接的设备实例":"本机范围 · 所有网络");
            fields.Children.Clear(); inputs.Clear(); slots.Clear(); pairs.Clear();
            rows.ItemsSource=null;
            ((UIElement)rows.Parent).Visibility=Visibility.Visible;
            C<Expander>("DetailFold").IsExpanded=!new[]{"Paths","Quality","Diagnose","Dns","History","Endpoints"}.Contains(kind);
            Visible("ListBoxPanel",false); Detail("");
            Visible("ProfileBox",kind=="Address");Visible("Save",kind=="Address");Visible("Capture",kind=="Address");
            Visible("Related",kind=="Device"); Visible("Preview",kind!="Diagnose" && kind!="Monitor" && kind!="Paths" && kind!="Quality" && kind!="Dns" && kind!="Endpoints");
            Visible("Read",true);
            profiles.SelectedItem=null;
            C<Button>("RemoveProfile").IsEnabled=false;
            ButtonText("Read",kind=="Monitor"?"启动监测":kind=="Snapshots"?"刷新快照":kind=="Diagnose"?"运行诊断":kind=="History" || kind=="OldDevice"?"刷新记录":"读取现状");
            ButtonText("Preview",kind=="Snapshots"?"预览恢复":kind=="History"?"预览还原":kind=="OldDevice"?"预览清理":"预览更改");
            const string rule="set=添加或更新|absent=删除指定条目";
            switch(kind) {
                case "Address":
                    foreach(string f in new[]{"4","6"}) {
                        Group("IPv"+f);
                        Pair(Field("Mode"+f,"地址分配","keep",f=="4"?"keep=保持现状|auto=自动获取（DHCP）|static=手动指定":"keep=保持现状|auto=清除手动地址和网关|static=手动指定"),
                            Field("Dns"+f,"DNS 服务器","",null,"留空保持原值，填 auto 自动获取"));
                        Pair(Field("Ip"+f,"地址与前缀","",null,f=="4"?"如 192.168.1.8/24，也可用 /255.255.255.0":"如 2001:db8::8/64，多个地址逗号分隔"),
                            Field("Gw"+f,"默认网关与跃点（选填）","",null,f=="4"?"如 192.168.1.1@5，多个网关逗号分隔":"如 fe80::1@5，允许链路本地网关"));
                        Watch("Mode"+f);
                    C<TextBox>("Dns"+f).TextChanged+=delegate {if(!loading)LayoutFamily();};
                    }
                    break;
                case "Route":
                    Pair(Field("Dest","目标网段","",null,"如 192.0.2.0/24 或 2001:db8::/64"),Field("Hop","下一跳","",null,"本地直连填写 0.0.0.0 或 ::"));
                    Pair(Field("Lifetime","保存方式","active","active=仅当前，重启后失效|persistent=永久，重启后保留|absent=删除这条手动路由"),Field("Cost","路由跃点（0–65535）","10"));
                    Watch("Lifetime");
                    var lookup=new DockPanel { LastChildFill=true,Margin=new Thickness(0,4,0,0) };
                    var button=new Button {Content="查询出口",ToolTip="查询 Windows 选择的网卡、源地址、下一跳与匹配网段，不发送探测请求。",VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(9,0,0,10)};
                    DockPanel.SetDock(button,Dock.Right);
                    lookup.Children.Add(button);
                    lookup.Children.Add(Field("Lookup","查询目标 IP（只读，不发送探测请求）"));
                    fields.Children.Add(lookup);
                    inputs.Add("LookupButton",button);
                    Action find=delegate {
                        if(busy || confirmOpen || Kind!="Route" || Selected==null) return;
                        var request=new CenterRequest("Read","RouteLookup",Selected);
                        request.Fields["Address"]=Get("Lookup");
                        RunRead(request);
                    };
                    button.Click+=delegate {find();};
                    C<TextBox>("Lookup").KeyDown+=delegate(object sender,KeyEventArgs e) {
                        if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.None) { find(); e.Handled=true; }
                    };
                    break;
                case "Device":
                    fields.Children.Add(Field("Control","操作","Power","Power=启用或禁用|Restart=重启网卡|Renew=续租 IPv4 地址|Rename=修改连接名称|Category=更改网络类型"));
                    fields.Children.Add(Field("Power","设备状态",Selected!=null && Selected.State=="Disabled"?"off":"on","on=启用|off=禁用"));
                    fields.Children.Add(Field("Category","网络类型","Public","Public=公用网络|Private=专用网络"));
                    fields.Children.Add(Field("Rename","新连接名称",Selected==null?"":Selected.Name));
                    Watch("Control");break;
                case "Stack":
                    fields.Children.Add(Field("Property","协议参数","Metric4","Dns4=IPv4 · DNS 服务器|Dns6=IPv6 · DNS 服务器|Mtu4=IPv4 · MTU|Mtu6=IPv6 · MTU|Metric4=IPv4 · 跃点|Metric6=IPv6 · 跃点|Forward4=IPv4 · 接口转发|Forward6=IPv6 · 接口转发|Host4=IPv4 · 主机模型|Host6=IPv6 · 主机模型"));
                fields.Children.Add(Field("_Automatic","跃点模式","manual","manual=手动指定|auto=自动计算"));
                Watch("_Automatic");
                    fields.Children.Add(Field("Value","要设置的值","",null,"跃点 1–9999。DNS 地址用逗号分隔，自动模式填 auto。MTU 单位为字节。"));
                    fields.Children.Add(Field("Forward","接口转发","Disabled","Enabled=开启|Disabled=关闭"));
                    fields.Children.Add(Field("Host","主机模型","strong","strong=强主机 · 发送与接收|weak=弱主机 · 发送与接收|send=只允许弱发送|receive=只允许弱接收"));
                    C<ComboBox>("Property").SelectionChanged+=delegate { if(!loading){Set("Value",""); Set("_Automatic","manual"); UpdateFields();} };
                    break;
            case "AdapterOptions":
                fields.Children.Add(Field("_OptionValue","选项","",""));
                fields.Children.Add(Field("_Suffix","连接专用 DNS 后缀","",null,"仅填域名，留空将恢复自动获取。"));
                Toggle("_OptionValue",false);Toggle("_Suffix",false);
                break;
                case "Wifi":
                    fields.Children.Add(Field("_Preference","要调整的项目","Order","Order=连接优先级|Connection=自动连接偏好"));
                    fields.Children.Add(Field("_WifiOrder","目标位置","",null,"填 1 可移到首位，不能移过组织管理的网络。"));
                    fields.Children.Add(Field("_WifiConnection","Windows 连接方式","manual","auto=范围内自动连接|manual=手动连接"));
                    Watch("_Preference");
                    if(!ValidationPolicy.WirelessWrites)fields.Children.Add(Caption("无线偏好可预览。连接顺序与自动连接写入仍待真实设备验收。"));
                    ButtonText("Read","读取已存网络");
                    break;
                case "Driver":
                    fields.Children.Add(Field("Value","驱动支持的值","",""));
                    fields.Children.Add(Field("_VlanId","VLAN ID","",null,"请按照下方驱动范围填写十进制 ID。更改后可能断网。"));
                    C<TextBox>("_VlanId").MaxLength=4;
                    Toggle("_VlanId",false);
                    break;
                case "Doh":
                    fields.Children.Add(Field("Intent","模板操作","policy","policy=调整所选模板的策略|add=新增 HTTPS 模板|edit=修改所选模板|delete=删除所选模板"));
                    fields.Children.Add(Field("Resolver","DNS 服务器 IP"));
                    fields.Children.Add(Field("Template","HTTPS 解析模板"));
                    fields.Children.Add(Field("Upgrade","自动升级 DNS 查询","off","on=启用 HTTPS 加密|off=不自动升级"));
                    fields.Children.Add(Field("Fallback","加密解析失败时","off","off=禁止明文回退|on=允许明文 DNS 回退", "仅在自动升级时有效。选择禁止回退可能导致解析中断。"));
                    break;
                case "Domain":
                    Pair(Field("Domain","完整域名或域后缀","",null,"如 host.lab.example 或 .lab.example"),Field("Rule","操作","set",rule));
                    fields.Children.Add(Field("Servers","指定 DNS 服务器","",null,"填写 1 至 4 个 IPv4 或 IPv6 地址，用逗号分隔。"));
                    Watch("Rule"); break;
                case "Port":
                    fields.Children.Add(Field("Rule","规则操作","set",rule));
                    Pair(Field("Listen","本机监听地址","127.0.0.1"),Field("Port","本机监听端口"));
                    Pair(Field("Remote","目标 IP 地址"),Field("Other","目标端口"));
                    Watch("Rule");break;
                case "Sharing":
                    fields.Children.Add(Field("Partner","接收共享的网卡","",""));
                    var choices=C<ComboBox>("Partner");
                    foreach(var nic in adapters.Where(x=>x!=Selected && x.HasIPv4 && x.State!="Disabled"))
                        choices.Items.Add(new Option(nic.Id.ToString("D"),nic.Summary));
                    fields.Children.Add(Field("Sharing","网络共享","on","on=启用此配对|off=关闭此配对"));
                    break;
                case "Firewall":
                    Pair(Field("Transport","传输协议","TCP","TCP=TCP|UDP=UDP"),Field("Port","本地端口"));
                    fields.Children.Add(Field("Rule","操作","set","set=允许本地子网入站|absent=删除这条允许规则"));
                    break;
                case "Diagnose":
                    fields.Children.Add(Field("External","检查范围","no","no=仅本机 · 不发送检测请求|yes=联网 · 网关、DNS、微软 HTTP 和 HTTPS"));
                    break;
            }
            SetupTools();
            BundleOffer();SetupGuard();
            UpdateFields();
            UpdateActions();
            C<ScrollViewer>("FormScroll").ScrollToHome();
            PrepareEditing();PageReady();UpdateActions();
            Note(demo?"仅演示 · 所有设置和结果都使用示例数据。":!Global && Selected==null?"请从顶部选择一张网卡。":"预览阶段不会更改系统。");
        } finally {loading=false;}
        if(Kind=="Address") {
            if(demo || Directory.Exists(Path.Combine(AppStorage.Data,"network-profiles"))) LoadOnVisit(ProfileRequest());
            else {
                profiles.ItemsSource=allProfiles=new CenterItem[0];
                channel.Prepare();
            }
        }
        else if(Kind=="Bundle" || Kind=="Doh" || Kind=="History" || Kind=="OldDevice" || (Selected!=null && (Kind=="Driver" || Kind=="Route" || Kind=="Stack" || Kind=="Snapshots"))) LoadOnVisit(Make("Read"));
    }
    private void UpdateActions()
    {
        bool ready=!busy && !confirmOpen && (Global || Selected!=null);
        var item=rows.SelectedItem as CenterItem;
        bool canPreview=ready && Kind!="Diagnose" && Kind!="Monitor" && Kind!="Paths" && Kind!="Quality" && Kind!="Dns" && Kind!="Endpoints";
        if(Kind=="Address" && loadedProfile!=null) canPreview&=BindingMatches(loadedProfile,Selected) && allProfiles.Contains(loadedProfile);
        if(Kind=="Bundle")canPreview&=draftSteps.Count>0;
        if(Kind=="Proxy") canPreview&=item!=null && item.Values.Count>0;
        if(Kind=="Route" || Kind=="Stack") canPreview&=item==null || item.Values.Count>0;
        if(Kind=="Route" && inputs.ContainsKey("_RoutesGrid") && C<DataGrid>("_RoutesGrid").SelectedItems.Count>1)canPreview=false;
        if(Kind=="Snapshots") canPreview&=CanRestore;
        if(Kind=="AdapterOptions" || Kind=="Driver" || Kind=="Wifi") canPreview&=item!=null && item.Values.Count>0;
        if(Kind=="OldDevice" || Kind=="Doh" && Get("Intent")!="add") canPreview=canPreview && item!=null;
        if(Kind=="History") canPreview=canPreview && HasUndoSelection && item!=null && item.Get("CanUndo")=="True" && (loadedHistory==item.Token || !String.IsNullOrEmpty(item.Detail));
        C<Button>("Preview").IsEnabled=canPreview;
        C<Button>("Read").IsEnabled=ready;
        C<Button>("Capture").IsEnabled=ready && Kind=="Address";
        C<Button>("Save").IsEnabled=!busy && !confirmOpen;
        if(Kind=="Route") C<Button>("LookupButton").IsEnabled=ready;
        C<Button>("Find").IsEnabled=!busy;
        C<Button>("Back").IsEnabled=!busy;
        C<Button>("Related").IsEnabled=!busy;
        C<Button>("LoadProfiles").IsEnabled=!busy;
        C<Button>("RemoveProfile").IsEnabled=!busy && profiles.SelectedItem!=null;
        UpdateTools(ready);
        RefreshDraftState();
    }
    private void Populate(Dictionary<string,string> map,bool reset=false)
    {
        loading=true;
        try {
            if(reset) foreach(string f in new[]{"4","6"}) {
                Set("Mode"+f,"keep"); Set("Ip"+f,""); Set("Gw"+f,""); Set("Dns"+f,"");
            }
            foreach(var v in map) {
                if (Kind=="Device" && v.Key=="Value" && map.ContainsKey("Control")) Set(map["Control"],v.Value);
                else if(Kind=="Stack" && v.Key=="Value" && map.ContainsKey("Property")) {
                    string k=map["Property"];
                    Set("_Automatic",k.StartsWith("Metric") && String.Equals(v.Value,"auto",StringComparison.OrdinalIgnoreCase)?"auto":"manual");
                    Set(k.StartsWith("Forward")?"Forward":k.StartsWith("Host")?"Host":"Value",v.Value);
                } else Set(v.Key,v.Value=="keep" && v.Key.StartsWith("Dns")?"":v.Value);
            }
            UpdateFields();
        } finally { loading=false; }
        if(Kind=="Address")LayoutFamily();
    }
    private void SelectRow(CenterItem row)
    {
        if(Kind=="Wifi"){
            Set("_WifiOrder",row.Get("Order"));Set("_WifiConnection",row.Get("Connection"));
            Detail(row.Detail);Note(row.Values.Count==0?"此配置只读。":"已选中 "+row.Get("Profile")+"。每次只变更一项偏好。");
            UpdateFields();return;
        }
        if(Kind=="AdapterOptions"){
            bool valid=row.Values.Count>0,suffix=row.Get("Property")=="Suffix";
            Toggle("_OptionValue",valid && !suffix);Toggle("_Suffix",valid && suffix);
            var list=C<ComboBox>("_OptionValue");list.Items.Clear();
            foreach(string opt in row.Options??new string[0])list.Items.Add(new Option(opt,opt=="Enabled"?"启用":opt=="Disabled"?"禁用":"由 DHCP 控制"));
            if(valid)Set(suffix?"_Suffix":"_OptionValue",row.Get("Value"));
            Detail(row.Detail);return;
        }
        if(Kind=="Proxy"){ShowProxyRow(row);return;}
        if(Kind=="DnsCache"){Detail(row.Title);return;}
        if(Kind=="Driver") {
            var list=C<ComboBox>("Value"); list.Items.Clear();
            bool number=row.Extra("Editor")=="Vlan";
            Toggle("Value",!number && row.Values.Count>0);
            Toggle("_VlanId",number);Set("_VlanId",number?row.Get("Value"):"");
            if(number || row.Values.Count==0){Detail(row.Detail);Note(number?row.Extra("Range"):row.Extra("Offload")!=""?row.Detail:"无法核对原值，此项只读。");return;}
            foreach(string v in row.Options) list.Items.Add(new Option(v,v));
            if(row.Extra("Offload")!=""){Detail(row.Detail);Note(row.Detail);}
            else Note("已载入驱动公布的可选值。保存后不会自动重启网卡。");
        }
        if(Kind=="History") {
            ClearComparison();loadedHistory="";ShowUndoChoices(row.Parts);Detail(row.Detail);
            if(String.IsNullOrEmpty(row.Detail)) RunRead(new CenterRequest("Read","HistoryDetail"){Token=row.Token});
            return;
        }
        if(Kind=="Snapshots") { ReadSnapshot(row); return; }
        if(Kind=="Route" || Kind=="Stack") {
            bool valid=row.Values.Count>0;
            if(Kind=="Stack") {
                if(!valid) { Set("Value",""); Set("Property",""); }
                foreach(string key in new[]{"Property","Value","Host","Forward","_Automatic"}) inputs[key].IsEnabled=valid;
            } else RouteEditable(valid);
            if(!valid) { Detail(row.Detail); Note(Kind=="Route"?"此条目仅可查看。选择手动路由或点击新建。":"该协议项不可用，请选择其他参数。",true); return; }
            Note(Kind=="Route"?"已载入手动路由。目标与下一跳用于定位条目。":"已载入所选协议参数。");
        }
        if(Kind=="Doh" && Get("Intent")=="add")Set("Intent","policy");
        Populate(row.Values);
        Detail(row.Detail);
    }
    private CenterRequest Make(string mode)
    {
        var request=new CenterRequest(mode,Kind,Selected);
        var entry=rows.SelectedItem as CenterItem;
        foreach(var field in inputs.Keys) {
            if(field=="Lookup" || field.StartsWith("_") || inputs[field] is Button) continue;
            request.Fields[field]=Get(field);
        }
        switch(Kind) {
            case "Address": SetProfileReference(request);break;
            case "Proxy": ProxyRequest(request,entry);break;
            case "Bundle":
                if(mode=="Read")break;
                request.Steps=draftSteps.ToArray();
                request.Group=Get("_PlanGroup");request.Favorite=Get("_PlanFavorite");request.Hotkey=Get("_PlanKey");
                if(loadedGroup!=null){request.Token=loadedGroup.Token;request.Revision=loadedGroup.Extra("Revision");}
                break;
            case "Device":
                string action=Get("Control");
                request.Fields.Clear();
                request.Fields["Control"]=action;request.Fields["Value"]=Get(action);break;
            case "Stack":
                string key=Get("Property");
                request.Fields.Clear();
                request.Fields["Property"]=key;
                request.Fields["Value"]=key.StartsWith("Metric") && Get("_Automatic")=="auto"?"auto":Get(key.StartsWith("Host")?"Host":key.StartsWith("Forward")?"Forward":"Value");break;
            case "Doh":
                if(mode!="Preview")break;
                if(Get("Intent")=="policy" && entry!=null){
                    request.Fields["Resolver"]=entry.Get("Resolver");request.Fields["Template"]=entry.Get("Template");
                }else {
                    request.Kind="DohTemplate";
                    request.Fields["Rule"]=Get("Intent")=="delete"?"absent":"set";
                    if(Get("Intent")!="add" && entry!=null){request.Fields["Resolver"]=entry.Get("Resolver");request.Fields["Original"]=entry.Get("Template");}
                }
                break;
            case "Wifi":
                request.Fields.Clear();
                if(entry!=null && mode=="Preview"){
                    string option=Get("_Preference");
                    request.Fields["Property"]=option;request.Fields["Profile"]=entry.Get("Profile");
                    request.Fields["Signature"]=entry.Get(option+"Key");
                    request.Fields["Value"]=Get(option=="Order"?"_WifiOrder":"_WifiConnection");
                }
                break;
            case "AdapterOptions":
                if(entry!=null){
                    var prop=entry.Get("Property");
                    request.Fields["Property"]=prop;
                    request.Fields["Value"]=Get(prop=="Suffix"?"_Suffix":"_OptionValue");
                }
                break;
            case "Driver":
                if(entry!=null){
                    request.Fields["Property"]=entry.Get("Property");
                    if(entry.Extra("Editor")=="Vlan")request.Fields["Value"]=Get("_VlanId");
                    if(entry.Extra("DriverRevision")!="")request.Fields["DriverRevision"]=entry.Extra("DriverRevision");
                }
                break;
            case "OldDevice": if(entry!=null) request.Fields["Reference"]=entry.Get("Reference");break;
            case "History":
                if(entry!=null)request.Token=entry.Token;
                if(mode=="Preview")FillUndo(request);
                request.Fields["Page"]=historyPage.ToString();
                if(historyGroup!="")request.Fields["GroupToken"]=historyGroup;
                else if(recoveryGuide)request.Fields["Pending"]="yes";
                break;
        }
        return request;
    }
    private void ReadPage()
    {
        if (busy || confirmOpen || !C<Button>("Read").IsEnabled) return;
        if(Kind=="Monitor") { ToggleMonitoring();return; }
        RunRead(Make("Read"));
    }
    private void RunRead(CenterRequest request)
    {
        if(!busy && !confirmOpen) Current=Send(request);
    }
    private void Preview()
    {
        if(busy || confirmOpen || !C<Button>("Preview").IsEnabled) return;
        if(Kind=="Snapshots") { PreviewRestore(); return; }
        Current=Send(Make("Preview"));
    }
    private void SetWorking(bool value,bool write)
    {
        busy=value;writing=write && value;
        target.IsEnabled=sections.IsEnabled=C<StackPanel>("NavGroups").IsEnabled=!value || !write;
        C<Button>("PinPage").IsEnabled=!value;
        C<WrapPanel>("FamilyTabs").IsEnabled=!value;
        fields.IsEnabled=rows.IsEnabled=profiles.IsEnabled=!value;
        PageTools.IsEnabled=MoreTools.IsEnabled=!value;
        Visible("Working",value); C<ProgressBar>("Working").IsIndeterminate=value;
        Visible("CancelRead",value && !write);C<Button>("CancelRead").IsEnabled=true;
        UpdateActions();
    }
    private void CancelRead()
    {
        if(!busy || writing || cancelledRead)return;
        cancelledRead=true;
        C<ProgressBar>("Working").IsIndeterminate=false;
        Note("正在取消只读查询…");
        C<Button>("CancelRead").IsEnabled=false;
        if(!CancelProbes()) channel.Cancel();
    }
    private void Display(CenterRequest request,CenterReply result)
    {
        if(DisplayTools(request,result)) return;
        if(request.Kind=="RouteLookup" || request.Kind=="Gateways") {
            Detail(result.Detail);
            C<ScrollViewer>("FormScroll").ScrollToEnd();
        } else if(request.Kind=="Disabled") {
            loading=true;
            try {
                foreach(var item in result.Items) {
                    var id=Guid.Parse(item.Get("Id"));
                    if(!adapters.Any(a=>a.Id==id))
                        adapters.Add(new Adapter {Id=id,Name=item.Get("Name"),Description=item.Get("Model"),State="Disabled",Index=""});
                }
                target.Items.Refresh();
            } finally {loading=false;}
            if(result.Items.Length>0 && !request.OnVisit) target.IsDropDownOpen=true;
        } else if(request.Kind=="Profiles") {
            DisplayProfiles(result);
            return;
        } else {
            if (request.Kind=="Address") { profiles.SelectedIndex=-1; loadedProfile=null; Set("_Bind","any"); Set("_Group",""); Set("_Wifi",""); Set("_Rank","100"); SetShortcutFields(null);Populate(result.Fields,true); IdentifyProfile(result.Fields); }
            else if (result.Fields.Count>0 && request.Kind!="Offload") Populate(result.Fields);
            if(Kind=="History")MarkHistoryGroups(result);
            loading=true;
            try { rows.ItemsSource=result.Items; rows.SelectedIndex=-1; }
            finally {loading=false;}
            Visible("ListBoxPanel",result.Items.Length>0);
            Text("ListLabel",request.Kind=="Offload"?"卸载与队列 · 选择项目查看状态":Kind=="History"?"选择要还原的记录":Kind=="OldDevice"?"已拔除的设备":Kind=="Driver"?"选择属性":"现有条目 · 选择后载入");
            if(Kind=="History" || Kind=="OldDevice") rows.MaxHeight=Math.Max(150,ViewHeight*.33);
            else rows.MaxHeight=156;
            Detail(result.Detail);
            if(Kind=="History") {
                ClearComparison();
                if(rows.Items.Count>0) { rows.SelectedIndex=0; Detail(((CenterItem)rows.SelectedItem).Detail); }
                SetHistoryPage(result);
                ShowUndoChoices(rows.SelectedItem==null?null:((CenterItem)rows.SelectedItem).Parts);
            }
            if(Kind=="Wifi"){
                Set("_WifiOrder","");Set("_WifiConnection","");UpdateFields();
                Text("ListLabel","已保存的网络 · 按连接优先级排列");
            }
            if(Kind=="Driver") {
                Toggle("_VlanId",false);Toggle("Value",request.Kind!="Offload");C<ComboBox>("Value").Items.Clear();
            }
            if(Kind=="AdapterOptions"){
                Toggle("_Suffix",false);Toggle("_OptionValue",false);
                C<ComboBox>("_OptionValue").Items.Clear();
                C<TextBox>("_Suffix").Clear();
            }
            if(Kind=="Stack") foreach(string key in new[]{"Property","Value","Host","Forward","_Automatic"}) inputs[key].IsEnabled=true;
            C<ScrollViewer>("FormScroll").ScrollToHome();
        }
        Note((demo?"演示 · ":"")+result.Info);
    }

    private async Task Send(CenterRequest request)
    {
        if(busy || closing) return;
        StopBundleHint();
        bool apply=request.Mode=="Apply";
        if(request.Writes) InvalidateViews();
        else if(request.Mode=="Read" || request.Mode=="Preview") DropPage(request);
        int version=viewGeneration;
        request.DisplayGeneration=version.ToString();
        cancelledRead=false;
        SetWorking(true,request.Writes);
        Note(request.Mode=="Preview"?"正在重新读取原值和核对作用范围…":apply?"正在验证备份、应用配置并读回结果…":request.Writes?"正在保存本地方案变动…":"正在读取，请稍候…");
        try {
            if(request.Mode=="Preview" && request.Kind!="Retention") ConfigureGuard(request);
            if(apply) {
                priorEvidence=null;evidenceText="";
                if(plan!=null && plan.Reversible)priorEvidence=await Task.Run(()=>ChangeEvidence.Read(request,demo,true));
            }
            if(request.Kind=="BundleCapture"){await CollectPlans(request);return;}
            if(request.Kind=="ProxyProbe"){await RunProxyProbe(request);return;}
            if(request.Kind=="Endpoints" && request.Mode=="Read"){await ReadEndpoints(request);return;}
            if(request.Kind=="RouteCsv" && request.Mode=="Read"){await LoadRouteDrafts(request);return;}
            if(request.Kind=="WifiMatch"){await LoadWireless(request);return;}
            if(request.Kind=="LocalResolvers") {
                string list=await Task.Run(()=>ReadResolvers(Guid.Parse(request.Id)));
                CheckReadCancellation(request);
                if(Kind=="Monitor")AddWatchedResolvers(list);
                else{Set("Servers",list);Note(list==""?"网卡没有 DNS 服务器。":"已填入本卡 DNS，尚未联网。");}
                return;
            }
            if(request.Kind=="DnsCache" && request.Mode=="Read"){await ReadCachePages(request);return;}
            if(request.Kind=="Dns" && request.Mode=="Read"){await MeasureDns(request);return;}
            if(request.Kind=="Quality" && request.Mode=="Read"){await CheckQuality(request);return;}
            if(request.Kind=="Paths" && request.Mode=="Read"){await ComparePaths(request);return;}
            if(request.Kind=="Diagnose" && request.Mode=="Read") { await Diagnose(request);return; }
            var result=await Task.Run(()=>{ if(cancelledRead && !request.Writes)throw new OperationCanceledException();
                return channel.Send(request,wait=>{
                if(!Window.Dispatcher.HasShutdownStarted) Window.Dispatcher.BeginInvoke(new Action(()=>StartCountdown(wait)));
            });});
            CheckReadCancellation(request);
            result.Check(request);
            if(!demo && request.Kind=="Offload" && request.Mode=="Read" && version==viewGeneration){
                await Task.Run(()=>RememberOffload(request,result));
                CheckReadCancellation(request);
                if(version!=viewGeneration)throw new InvalidOperationException("设备已变化，请刷新运行状态。");
            }
            if(closing) return;
            if(request.Kind=="SnapshotDetail" && compareToken!="" && compareToken==result.Token && HasSnapshot){
                var selected=snapshot;
                var delta=await Task.Run(()=>new {Text=Compare(selected,result),Rows=CompareFields(selected,result)});
                CheckReadCancellation(request);
                if(snapshot!=selected || compareToken!=result.Token)throw new InvalidOperationException("快照已变化，请重新选择。");
                compareToken="";Detail(delta.Text);RenderComparison(delta.Rows);Note("已列出两份快照的全部差异。");return;
            }
            if(request.Mode=="Read" && request.Kind=="Address" && request.Fields.ContainsKey("Capture")) {
                if(result.Fields.Count==0 || String.IsNullOrWhiteSpace(result.Detail)) throw new InvalidDataException("未读取到可以备份的配置。");
                review=new CenterRequest("Save","Profiles",Selected) { Fields=result.Fields }; plan=null;
                ShowSheet("备份当前 IP 与 DNS",result.Info,result.Detail,
                    "只保存上面读到的配置。未载入的项目保持现状，表单中的草稿不会被覆盖。","保存备份","",true);
                C<TextBox>("ExtraInput").Text="网卡备份 "+DateTime.Now.ToString("yyyyMMdd-HHmmss");
                C<TextBox>("ExtraInput").SelectAll();
                Note("请核对读取结果，可修改备份名称。");
            } else if(request.Mode=="Preview") {
                review=request; plan=result;
                string warning=result.Info+GuardedMessage(result);
                ShowSheet((demo?"模拟预览 · ":"核对更改 · ")+result.Title,warning,result.Detail,"调用方式    "+result.Command,
                    demo?"模拟应用":"确认应用",request.Kind=="DnsCache"?"清空缓存":request.Kind=="Retention"?"清理快照":request.Kind=="OldDevice"?"移除实例":request.RestoreMode=="original"?"恢复原值":"",false);
                Note("请核对范围、原值和更改后的配置。");
            } else if(apply && request.Kind=="DnsCache") {
                EndSheet();cacheRows=new CenterItem[0];FilterCache();Detail(result.Detail);Note(result.Info);
            } else if(apply && request.Kind=="Retention") {
                EndSheet();snapshot=null;
                await RefreshTools(new CenterRequest("Read","Snapshots",Selected),"");
                Note(result.Info);
            } else if(apply) {
                EndSheet();
                Changed=true;
                if(result.Status!="已回滚")ClearEditing();
                C<Expander>("DetailFold").IsExpanded=result.MissingReceipt;
                Note((demo?"仅演示 · ":"")+result.Info,result.MissingReceipt);
                Detail((evidenceText==""?"":"更改生效时的对比（回滚前）\r\n"+evidenceText+"\r\n\r\n")+(result.MissingReceipt?result.Info:result.Status=="已回滚"?"已恢复更改前的值。本次尝试内容如下。":"操作完成，返回主窗口后自动刷新网卡。")+"\r\n"+result.Detail);
                if(request.Kind=="Device" && result.Status=="已核实") {
                    var original=adapters.FirstOrDefault(a=>a.Id.ToString("D")==request.Id);
                    if(original!=null) {
                        string control=request.Fields["Control"];
                        if(control=="Rename") original.Name=request.Fields["Value"];
                        if(control=="Power") {
                            original.State=request.Fields["Value"]=="off"?"Disabled":"Unknown";
                        original.Speed="";
                            original.Index="";
                        }
                        loading=true;
                        try {target.Items.Refresh();} finally {loading=false;}
                    }
                }
                C<ScrollViewer>("FormScroll").ScrollToEnd();
                InvalidateToolsAfterApply();
            } else if(request.Kind=="Bundle" && Kind=="Proxy"){
                LocalListsChanged=true;
                Note("已保存独立代理方案，在「组合方案」中可再次预览。");
            } else if(request.Kind=="AllSnapshots" || request.Kind=="Reconcile") {
                LocalListsChanged=true;
                try {
                    var next=request.Kind=="AllSnapshots"?new CenterRequest("Read","Snapshots",Selected):Make("Read");
                    await RefreshTools(next,"");
                }catch(Exception refresh){Note(result.Info+" 刷新失败 · "+refresh.GetBaseException().Message,true);return;}
                if(request.Kind=="AllSnapshots"){Detail(result.Detail);C<ScrollViewer>("FormScroll").ScrollToEnd();}
                Note(result.Info);
            } else if(request.Writes) {
                if(request.Kind=="Profiles" || request.Kind=="Tracking" || request.Kind=="Bundle") LocalListsChanged=true;
                if(Kind=="Dns" && request.Kind=="Profiles"){Note(result.Info+" 可在「IP 与方案」的 DNS 分类中查看。");return;}
                var next=request.Kind=="Profiles"?ProfileRequest():new CenterRequest("Read",request.Kind,Selected);
                await RefreshTools(next,request.Mode=="Delete"?request.Token:result.Token,result.Stamp);
                Note((demo?"仅演示 · ":"")+result.Info);
            } else {
                if(version==viewGeneration) RememberPage(request,result);
                Display(request,result);RestoreAfterListing(request);
                if(request.Kind=="Snapshots") await LoadFirstSnapshot(result,"");
                if(request.Kind=="Route" && showFollow) {showFollow=false;await RefreshTools(new CenterRequest("Read","Tracking",Selected),"");}
                if(request.Kind=="Profiles" && quickToken!="") await OpenQuickProfile();
                if(request.Kind=="Bundle" && quickToken!="") await OpenQuickBundle(result);
                else if(request.Kind=="Bundle" && result.Items.Length>0){
                    Note("组合列表已就绪。选择后载入草稿，预览时将重新核对。");
                    QueueBundleHint();
                }
            }
        } catch(OperationCanceledException) { Note("已取消只读查询。"); }
        catch(Exception error) {
            if(apply) { Changed|=request.Kind!="Retention"; EndSheet(); InvalidateToolsAfterApply(); }
            if(request.Kind=="HistoryDetail") loadedHistory="";
            var reason=error.GetBaseException().Message;
            Note(reason,true);
            if(reason.Length>55 || apply || request.Kind=="RouteLookup") {
                Detail(reason);C<Expander>("DetailFold").IsExpanded=true;
                C<ScrollViewer>("FormScroll").ScrollToEnd();
            }
        } finally {
            if(apply) { review=null;plan=null; }
            if(!closing) {
                SetWorking(false,false);
                if(navigating && !confirmOpen){navigating=false; SwitchPage();}
                else if(showCommands && !confirmOpen) FindCommand();
            }
        }
    }
    private string GuardedMessage(CenterReply result)
    {
        if(!result.Reversible) return "";
        return "\n写入后请在 "+review.Seconds+" 秒内确认保留。到期、退出或选择回滚都会尝试还原并复查。"+(review.CheckTarget==""?"":"\n将对 "+review.CheckTarget+" 做更改前后的连通性验证。");
    }
    private void Save()
    {
        if(busy || confirmOpen) return;
        SaveProfile(false);
    }
    private void DeleteProfile()
    {
        var selected=profiles.SelectedItem as CenterItem;
        if(selected==null || busy || confirmOpen) return;
        review=new CenterRequest("Delete","Profiles"){Token=selected.Token,Label=selected.Title,Revision=selected.Extra("Revision")};plan=null;
        ShowSheet("删除本地方案","仅删除此方案，不改变网卡现有配置。","方案    "+selected.Title+"\r\n"+selected.Detail,"删除后不能从配置中心恢复。","确认删除","",false);
    }
    private void RefreshDraftState()
    {
        if(loading || activeTab<0)return;
        var text=C<TextBlock>("DraftState");
        var editor=C<StackPanel>("FormBody");
        bool show=editor.ActualWidth>=580 && (Kind=="Address" || Kind=="Route" || Kind=="Bundle" || Kind=="Stack");
        text.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        text.Text=busy?(writing?"正在处理":"正在重新核对"):Kind=="Bundle"?"组合草稿 · "+draftSteps.Count+" 步":
            Kind=="Address" && loadedProfile!=null?"草稿 · "+loadedProfile.Title:"编辑中 · 尚未应用";
        text.ToolTip=text.Text;
    }
    private void RenderPreviewRows()
    {
        var grid=C<Grid>("ChangeRows");
        grid.Children.Clear();grid.ColumnDefinitions.Clear();grid.RowDefinitions.Clear();
        bool table=review!=null && review.Mode=="Preview" && !awaiting && plan!=null && plan.Items.Length>0 &&
            plan.Items.All(x=>x.Values!=null && x.Values.ContainsKey("Original") && x.Values.ContainsKey("Target") && x.Values.ContainsKey("Key"));
        C<Expander>("Technical").IsExpanded=false;
        Visible("TechnicalBody",!table);Visible("Technical",table);Visible("ChangeFrame",table);
        if(!table)return;
        foreach(double width in new[]{1.0,1.25,1.5})grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
        int n=0;
        Action<string,string,string> add=(title,prior,next)=>{
            grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            int column=0;
            foreach(string value in new[]{title,prior,next}){
                var text=new TextBlock{Text=String.IsNullOrEmpty(value)?"无":value,TextWrapping=TextWrapping.Wrap,
                    Foreground=(Brush)Window.FindResource(n==0?"Muted":column==2?"Teal":"Ink"),
                    FontSize=n==0?13:14,FontWeight=n==0 || column==0?FontWeights.SemiBold:FontWeights.Normal,
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,9,10,9)};
                var cell=new Border{Child=text,Background=(Brush)Window.FindResource(n==0?"Subtle":"Surface"),
                    BorderBrush=(Brush)Window.FindResource("Line"),BorderThickness=new Thickness(0,n==0?0:1,0,0)};
                Grid.SetRow(cell,n);Grid.SetColumn(cell,column++);grid.Children.Add(cell);
            }
            n++;
        };
        add("设置项","当前值","应用后");
        foreach(var item in plan.Items)add(item.Title,item.Get("Original"),item.Get("Target"));
    }
    private void ShowSheet(string title,string warning,string body,string details,string yes,string required,bool label)
    {
        confirmOpen=true;
        phrase=required;
        C<Grid>("Editor").IsEnabled=false;
        if(!awaiting && review!=null && plan!=null && review.Mode=="Preview" && review.Kind=="Address" && Selected!=null){
            title=(demo?"模拟预览 · ":"")+Selected.Name+"  ·  "+(loadedProfile==null?"IP 与 DNS":loadedProfile.Title+"（草稿）");
        }
        if(!awaiting && review!=null && plan!=null && review.Mode=="Preview" && Selected!=null &&
            new[]{"Stack","AdapterOptions","Binding","Driver","Route","Wifi"}.Contains(review.Kind))
            title=Selected.Name+"  ·  "+title;
        Text("DecisionTitle",title);Text("DecisionWarning",warning);
        C<TextBlock>("DecisionTitle").ToolTip=title;
        RenderPreviewRows();
        C<TextBox>("DecisionText").Text=body;
        Text("Command",details);
        ButtonText("Decline",awaiting?"立即回滚":"返回编辑");
        bool elevate=!HardwarePreview && !awaiting && review!=null && review.Mode=="Preview" && review.Kind!="Retention" && NeedsAdmin;
        if(elevate)Text("Command",details+"    将在管理员窗口重新读取与预览，授权本身不会写入。");
        ButtonText("Accept",HardwarePreview?"仅预览":elevate?"管理员复核…":yes);
        if(HardwarePreview)Text("Command","仅开放差异预览。通过对应设备的恢复验收后再开放写入。");
        Visible("Clock",awaiting);
        Visible("Extra",required!="" || label);
        Text("ExtraLabel",label?(review!=null && (review.Kind=="Snapshots" || review.Kind=="AllSnapshots")?"快照名称":review!=null && review.Kind=="Bundle"?"组合名称":"方案名称"):"请输入「"+required+"」确认操作");
        C<TextBox>("ExtraInput").Clear();
        Visible("Decision",true);
        C<Button>("Decline").IsEnabled=true;
        ValidateExtra();
        if(label || required!="") C<TextBox>("ExtraInput").Focus();
        else C<Button>("Decline").Focus();
        C<ScrollViewer>("ConfirmScroll").ScrollToHome();
        Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
            if(confirmOpen && !closing) C<ScrollViewer>("ConfirmScroll").ScrollToHome();
        }));
    }
    private bool HardwarePreview {get{return review!=null && review.Mode=="Preview" &&
        ((review.Kind=="Wifi" && !ValidationPolicy.WirelessWrites) || (plan!=null && plan.Fields.ContainsKey("HardwareReview")));}}
    private void ValidateExtra()
    {
        string value=C<TextBox>("ExtraInput").Text.Trim();
        if(HardwarePreview){C<Button>("Accept").IsEnabled=false;return;}
        C<Button>("Accept").IsEnabled=awaiting || (phrase!=""?phrase==value:review==null || review.Mode!="Save" || review.Kind=="Tracking" || review.Kind=="Reconcile" || value.Length>0);
    }
    private void EndSheet()
    {
        clock.Reset();ticker.Stop(); awaiting=false;confirmOpen=false;
        Visible("Decision",false); C<Grid>("Editor").IsEnabled=true;
        UpdateActions();
    }
    private void Decline()
    {
        if(!confirmOpen) return;
        if(awaiting) { Decide(false); return; }
        if(busy) return;
        EndSheet();review=null;plan=null; Note("已返回编辑，未执行操作。");
    }
    private void Approve()
    {
        if(!confirmOpen || !C<Button>("Accept").IsEnabled) return;
        if(awaiting) { Decide(true); return; }
        if(busy || review==null) return;
        if(review.Mode=="Save" && review.Kind!="Tracking" && review.Kind!="Reconcile") review.Label=C<TextBox>("ExtraInput").Text.Trim();
        else if(review.Mode=="Preview") {
            if(plan==null || String.IsNullOrWhiteSpace(plan.Stamp)) return;
            if(HandoffPreview())return;
            review.Mode="Apply";review.Stamp=plan.Stamp;review.RecordGood=true;
        }
        EndSheet();
        Current=Send(review);
    }
    private void StartCountdown(CenterWait wait)
    {
        if(closing || !writing || plan==null || review==null || review.Mode!="Apply") { channel.Decide(false);return; }
        awaiting=true;seconds=wait.Seconds;
        ShowSheet("保留这些设置？",wait.Hint,plan.Detail,"倒计时结束将自动回滚。请先验证你需要的连接。","保留更改","",false);
        C<ProgressBar>("Clock").Maximum=seconds;
        clock.Restart();ticker.Start(); Tick();
        ShowVerification(review,plan);
    }
    private void Tick()
    {
        if(!awaiting) return;
        double left=Math.Max(0,seconds-clock.Elapsed.TotalSeconds);
        C<ProgressBar>("Clock").Value=left;
        Text("DecisionTitle",(demo?"演示 · ":"")+"保留这些设置？  "+Math.Ceiling(left)+" 秒后回滚");
        if(left<=0) Decide(false);
    }
    private void Decide(bool keep)
    {
        if(!awaiting) return;
        bool sent=channel.Decide(keep);
        EndSheet();
        Note(!sent?"确认窗口已过期，正在核实最终结果…":keep?"已请求保留，正在复核配置…":"正在还原原值并核对…");
    }
}
