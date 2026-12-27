using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

internal sealed partial class CenterForm
{
    private void AddShortcutFields(StackPanel body)
    {
        body.Children.Add(ToolPair(Field("_MatchGateway","同时匹配网关 IP（选填）"),Field("_MatchNetwork","同时匹配 Windows 网络标识（选填）")));
        body.Children.Add(Line(Tool("MatchNow","填入当前无线条件",delegate {
            if(Selected==null)throw new ArgumentException("请先选择无线网卡。");
            Current=Send(new CenterRequest("Read","WifiMatch",Selected));
        }),Tool("ClearConditions","取消无线关联",delegate{Set("_Wifi","");Set("_MatchNetwork","");Set("_MatchGateway","");})));
        body.Children.Add(ToolPair(Field("_Icon","方案图标","","=无图标|◆=◆ 菱形|●=● 圆形|▲=▲ 三角|■=■ 方形|⌂=⌂ 住所|✈=✈ 出行"),
            Field("_Tint","方案颜色","","=默认|Blue=蓝色|Plum=紫色|Amber=琥珀色|Rose=玫红色")));
        body.Children.Add(ToolPair(Field("_Favorite","收藏优先","no","no=普通|yes=★ 收藏"),
            Field("_Hotkey","全局快捷键","","=不绑定|"+String.Join("|",Enumerable.Range(1,9).Select(i=>i+"=Ctrl + Alt + Shift + "+i)),
                "需绑定一张网卡，仅在程序运行且配置中心关闭时打开预览。")));
    }
    private void SetShortcutFields(CenterItem item)
    {
        foreach(string key in new[]{"MatchGateway","MatchNetwork","Icon","Tint","Favorite","Hotkey"}){
            string v=item==null?"":item.Extra(key);
            Set("_"+key,v=="" && key=="Favorite"?"no":v);
        }
    }
    private string CopyShortcutFields(CenterRequest req,bool copy)
    {
        req.MatchNetwork=Get("_MatchNetwork");req.MatchGateway=Get("_MatchGateway");
        req.Icon=Get("_Icon");req.Tint=Get("_Tint");req.Favorite=Get("_Favorite");req.Hotkey=copy?"":Get("_Hotkey");
        return (req.MatchGateway==""?"":"\r\n匹配网关    "+req.MatchGateway)+(req.MatchNetwork==""?"":"\r\n网络标识    "+req.MatchNetwork)+
            (req.Hotkey==""?"":"\r\n快捷键    Ctrl + Alt + Shift + "+req.Hotkey+"（只打开预览）");
    }
    private async Task LoadWireless(CenterRequest req)
    {
        var wifi=await Task.Run(()=>LocalSignals.Current(Guid.Parse(req.Id),demo));
        CheckReadCancellation(req);
        if(wifi==null)throw new InvalidOperationException("未读取到此卡当前的 Wi-Fi，请检查连接和 Windows 位置权限。");
        Set("_Wifi",wifi.Name);Set("_MatchGateway",wifi.Gateway);Set("_MatchNetwork",wifi.Network);
        Note(wifi.Gateway=="" || wifi.Network==""?"部分标识不可用，留空的条件不会用于匹配。":"已填入无线名称、网关和网络标识，请核对。");
    }
}

internal static partial class LocalSignals
{
    internal sealed class Wifi
    {
        internal string Name="",Network="",Gateway="",Band="未知";
        internal int Quality,Channel;
        internal double Rx,Tx;
        internal string Signature {get{return String.Join("\n",Name,Network,Gateway);}}
        internal bool Matches(CenterItem item)
        {
            return Name!="" && Name==item.Extra("Wifi") &&
                (item.Extra("MatchGateway")=="" || String.Equals(item.Extra("MatchGateway"),Gateway,StringComparison.OrdinalIgnoreCase)) &&
                (item.Extra("MatchNetwork")=="" || String.Equals(item.Extra("MatchNetwork"),Network,StringComparison.OrdinalIgnoreCase));
        }
        internal string Describe()
        {
            return "信号 "+Quality+"%"+(Quality<35?"（偏弱）":"")+"    "+Band+"    信道 "+(Channel>0?Channel.ToString():"未知")+
                "    接收 / 发送 "+(Rx>0?Rx.ToString("0.#"):"未知")+" / "+(Tx>0?Tx.ToString("0.#"):"未知")+" Mbps";
        }
    }
    internal static Wifi Current(Guid id,bool demo)
    {
        if(demo)return new Wifi{Name="示例无线",Network="12345678-1234-1234-1234-123456789abc",Gateway="192.0.2.1",Quality=82,Channel=36,Rx=866,Tx=733,Band="5 GHz"};
#if !NETWORK_DEMO
        var item=Connection(id);
        if(item==null)return null;
        try{
            var nic=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x=>x.Id.Trim('{','}').Equals(id.ToString(),StringComparison.OrdinalIgnoreCase));
            if(nic!=null){
                var props=nic.GetIPProperties();
                int idx=nic.Supports(NetworkInterfaceComponent.IPv4)?props.GetIPv4Properties().Index:props.GetIPv6Properties().Index;
                var gw=ChangeEvidence.PreferredGateway(idx,props.GatewayAddresses.Select(g=>g.Address));
                if(gw!=null)item.Gateway=gw.ToString().Split('%')[0];
            }
        }catch(NetworkInformationException){ }
        try{var net=NetworkIdentity.Get(id,null);if(net!=Guid.Empty)item.Network=net.ToString("D");}
        catch(COMException){ }
        return item;
#else
        return null;
#endif
    }
#if !NETWORK_DEMO
    [DllImport("wlanapi.dll")]
    private static extern uint WlanGetNetworkBssList(IntPtr handle,ref Guid guid,IntPtr ssid,int type,bool secure,IntPtr reserved,out IntPtr list);
    // Inspect only the entry matching the current SSID and connected BSSID in
    // Windows' cache. A channel number alone is ambiguous on 2.4 and 6 GHz.
    private static void RadioDetails(IntPtr handle,Guid id,IntPtr buffer,uint length,Wifi wifi)
    {
        if(length>=588){
            wifi.Rx=(uint)Marshal.ReadInt32(buffer,580)/1000.0;wifi.Tx=(uint)Marshal.ReadInt32(buffer,584)/1000.0;
        }
        uint bytes;IntPtr p;
        if(WlanQueryInterface(handle,ref id,8,IntPtr.Zero,out bytes,out p,IntPtr.Zero)==0){
            try{if(bytes>=4 && p!=IntPtr.Zero)wifi.Channel=Marshal.ReadInt32(p);}
            finally{if(p!=IntPtr.Zero)WlanFreeMemory(p);}
        }
        if(length<592 || WlanGetNetworkBssList(handle,ref id,IntPtr.Add(buffer,520),Marshal.ReadInt32(buffer,556),Marshal.ReadInt32(buffer,588)!=0,IntPtr.Zero,out p)!=0 || p==IntPtr.Zero)return;
        try{
            int total=Marshal.ReadInt32(p),count=Marshal.ReadInt32(p,4);
            if(total<8 || count<1 || count>4096 || count>(total-8)/360)return;
            for(int i=0;i<count;i++){
                var entry=IntPtr.Add(p,8+i*360);
                bool same=true;
                for(int b=0;b<6;b++)if(Marshal.ReadByte(buffer,560+b)!=Marshal.ReadByte(entry,40+b)){same=false;break;}
                if(!same)continue;
                int mhz=Marshal.ReadInt32(entry,92)/1000;
                if(mhz>=2400 && mhz<2500)wifi.Band="2.4 GHz";
                else if(mhz>=4900 && mhz<5925)wifi.Band="5 GHz";
                else if(mhz>=5925 && mhz<=7125)wifi.Band="6 GHz";
                else if(mhz>0)wifi.Band=mhz+" MHz";
                if(wifi.Channel==0){
                    if(mhz==2484)wifi.Channel=14;
                    else if(mhz>=2412 && mhz<2484)wifi.Channel=(mhz-2407)/5;
                    else if(mhz>=5005 && mhz<5925)wifi.Channel=(mhz-5000)/5;
                    else if(mhz>=5955 && mhz<=7125)wifi.Channel=(mhz-5950)/5;
                }
                break;
            }
        }finally{WlanFreeMemory(p);}
    }
#endif
}

internal sealed class QuickView
{
    internal readonly Window Window;
    internal readonly ComboBox Devices;
    internal readonly Button Check,Pause,Details,Home,Workbench;
    internal readonly TextBlock Summary,Timestamp;
    internal readonly StackPanel Choices;
    private readonly TextBlock exit,rule,subtitle;
    private CenterItem[] profiles=new CenterItem[0];
    private readonly Action<string,Adapter,CenterItem> open;
    private bool replacing,offeredDefault;
    private readonly Window host;
    private readonly System.Windows.Controls.Primitives.UniformGrid tabs;
    private bool checking;
    internal QuickView(Action<string,Adapter,CenterItem> launch,Window theme=null,Action verify=null,Action pause=null,Action cancel=null)
    {
        open=launch;host=theme;
        Window=new Window{Title=OfflineFont.Native("网管 · 快捷面板","HeiWANGGUAN - Quick panel"),Topmost=true,ShowInTaskbar=false,
            Width=400,Height=534,MinWidth=334,MinHeight=440,FontFamily=OfflineFont.Family,FontSize=13,
            UseLayoutRounding=true,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        if(host!=null)Window.Resources.MergedDictionaries.Add(host.Resources);
        Window.Background=Brush("Surface");Window.Foreground=Brush("Ink");
        var root=new DockPanel{Margin=new Thickness(19,14,19,12)};
        var heading=new DockPanel();
        var pin=new CheckBox{Content="置顶",IsChecked=true,Foreground=Brush("Muted"),VerticalAlignment=VerticalAlignment.Center};
        pin.Click+=delegate{Window.Topmost=pin.IsChecked==true;};
        Add(heading,pin,Dock.Right);
        exit=Line("系统出口 · 核对中",13,"Teal");Add(heading,exit,Dock.Left);
        Add(root,heading,Dock.Top);
        Summary=Line("等待检查",19,"Ink");Summary.FontWeight=FontWeights.SemiBold;Summary.Margin=new Thickness(0,11,0,0);
        Add(root,Summary,Dock.Top);
        subtitle=Line("",12,"Muted");subtitle.Margin=new Thickness(0,4,0,0);Add(root,subtitle,Dock.Top);
        Timestamp=Line("手动检查会访问微软测试站点",12,"Muted");Timestamp.Margin=new Thickness(0,4,0,11);
        Add(root,Timestamp,Dock.Top);
        Check=Button("检查网络",delegate{if(checking){if(cancel!=null)cancel();}else if(verify!=null)verify();},true);Check.ToolTip=ConnectionCheck.Consent;
        Details=Button("查看详情",delegate{open("Details",null,null);});
        Add(root,Pair(Check,Details),Dock.Top);
        var state=new DockPanel{Margin=new Thickness(0,9,0,7)};
        Pause=Button("暂停规则",delegate{if(pause!=null)pause();});Add(state,Pause,Dock.Right);
        rule=Line("自动化 · 未启用",13,"Muted");Add(state,rule,Dock.Left);
        Add(root,state,Dock.Top);
        var bar=new DockPanel{Margin=new Thickness(0,2,0,7)};
        var choice=Line("方案目标",13,"Ink");choice.Margin=new Thickness(0,0,10,0);Add(bar,choice,Dock.Left);
        Devices=new ComboBox{MinHeight=31,DisplayMemberPath="Name",VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(Devices,"预览方案的目标网卡");
        bar.Children.Add(Devices);Add(root,bar,Dock.Top);
        tabs=new System.Windows.Controls.Primitives.UniformGrid{Columns=5,Margin=new Thickness(0,9,0,0)};
        foreach(var pair in new[]{"Address|方案","Bundle|组合","Paths|出口","Quality|质量","Proxy|代理"}){
            var entry=pair.Split('|');
            var button=Button(entry[1],delegate{open(entry[0],Devices.SelectedItem as Adapter,null);});
            button.Margin=new Thickness(1,0,1,0);button.Padding=new Thickness(3,2,3,2);
            tabs.Children.Add(button);
        }
        Home=Button("返回概览",delegate{open("Dashboard",null,null);});
        Workbench=Button("专业工作台",delegate{open("Devices",null,null);});
        var navigation=Pair(Home,Workbench);navigation.Margin=new Thickness(0,8,0,0);
        Add(root,navigation,Dock.Bottom);Add(root,tabs,Dock.Bottom);
        Choices=new StackPanel();
        root.Children.Add(new ScrollViewer{Content=Choices,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Devices.SelectionChanged+=delegate {if(!replacing)Fill();};
        Window.Content=root;
        Window.PreviewKeyDown+=delegate(object s,System.Windows.Input.KeyEventArgs e){if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;if(checking && cancel!=null)cancel();else Window.Close();}};
    }
    private Brush Brush(string id)
    {
        if(host!=null)return (Brush)host.FindResource(id);
        return id=="Surface"?SystemColors.WindowBrush:SystemColors.WindowTextBrush;
    }
    private static void Add(DockPanel parent,UIElement element,Dock dock){DockPanel.SetDock(element,dock);parent.Children.Add(element);}
    private TextBlock Line(string text,int size,string color)
    {
        return new TextBlock{Text=text,FontSize=size,Foreground=Brush(color),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    }
    private static Grid Pair(Button a,Button b)
    {
        var row=new Grid();row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition());
        a.Margin=new Thickness(0,0,4,0);b.Margin=new Thickness(4,0,0,0);
        Grid.SetColumn(b,1);row.Children.Add(a);row.Children.Add(b);return row;
    }
    private Button Button(string text,Action click,bool primary=false)
    {
        var b=new Button{Content=text,Padding=new Thickness(8,4,8,4),MinHeight=31,FontSize=13};
        if(host!=null && primary)b.Style=(Style)host.FindResource("Primary");
        b.Click+=delegate{click();};return b;
    }
    internal void Display(string title,string note,string path,string automation,bool pausable,ConnectionCheck report,bool enabled,bool active)
    {
        exit.Text="系统出口 · "+path;exit.ToolTip=exit.Text;
        Summary.Text=title;Summary.ToolTip=title;
        Summary.Foreground=Brush(report!=null && report.Issue?"Warning":"Ink");
        subtitle.Text=note;subtitle.ToolTip=note;rule.Text=automation;rule.ToolTip=automation;
        Timestamp.Text=report==null?"点击检查会访问网关、DNS 和微软站点。":"最近检查    "+report.At.ToString("HH:mm:ss");
        checking=active;
        Check.Content=active?"取消检查":report==null?"检查网络":"重新检查";
        Check.ToolTip=active?"取消本次检查 (Esc)":ConnectionCheck.Consent;
        Check.IsEnabled=active || (enabled && Devices.Items.Count!=0);
        tabs.IsEnabled=enabled;
        Details.IsEnabled=Home.IsEnabled=Workbench.IsEnabled=Choices.IsEnabled=Devices.IsEnabled=enabled;
        Pause.IsEnabled=pausable;
    }
    internal void Refresh(IEnumerable<Adapter> cards,CenterItem[] all)
    {
        var list=cards.ToArray();
        var prior=Devices.SelectedItem as Adapter;
        var matches=prior==null?new Adapter[0]:list.Where(x=>x.SameTarget(prior)).Take(2).ToArray();
        var last=matches.Length==1?matches[0]:null;
        profiles=all;
        replacing=true;
        try{
            Devices.ItemsSource=list;
            // A second inventory notification must not silently choose a different
            // target after the originally selected adapter went away.
            if(!offeredDefault && list.Length!=0){
                last=list.FirstOrDefault(x=>x.Recommended && x.Online)??list.FirstOrDefault(x=>x.Online)??list[0];
                offeredDefault=true;
            }
            Devices.SelectedItem=last;
        }finally{replacing=false;}
        Fill();
    }
    internal static Dictionary<int,CenterItem> BindKeys(IEnumerable<CenterItem> plans,out string conflicts)
    {
        var set=new Dictionary<int,CenterItem>();
        var repeated=new SortedSet<int>();
        foreach(var plan in plans){
            int key;
            if((plan.Extra("Binding")=="" && plan.Extra("Kind")!="Bundle") ||
                !Int32.TryParse(plan.Extra("Hotkey"),out key) || key<1 || key>9)continue;
            int id=0x5200+key;
            if(set.ContainsKey(id)){set.Remove(id);repeated.Add(key);}
            else if(!repeated.Contains(key))set.Add(id,plan);
        }
        conflicts=String.Join("、",repeated);
        return set;
    }
    private void Fill()
    {
        var card=Devices.SelectedItem as Adapter;Choices.Children.Clear();
        if(card==null && Devices.Items.Count!=0)Choices.Children.Add(Line("请重新选择目标网卡。",13,"Muted"));
        foreach(var p in profiles.Where(x=>x.Extra("Kind")=="Bundle" || card!=null && CenterForm.BindingMatches(x,card))
            .OrderByDescending(x=>x.Extra("Favorite")=="yes").ThenBy(CenterForm.Priority)){
            bool bundle=p.Extra("Kind")=="Bundle";
            var b=Button("",delegate{open(bundle?"Bundle":"Address",bundle?null:card,p);});
            var line=new DockPanel();
            Add(line,Line("预览  ›",13,"Teal"),Dock.Right);
            var name=Line((bundle?"组合 · ":"")+p.ProfileLabel,13,"Ink");
            name.Margin=new Thickness(0,0,8,0);line.Children.Add(name);
            b.Content=line;b.Margin=new Thickness(0,2,0,3);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.ToolTip="预览 "+p.Title+(bundle?"":" · "+card.Name);
            AutomationProperties.SetName(b,(string)b.ToolTip);Choices.Children.Add(b);
        }
        if(Choices.Children.Count==0)Choices.Children.Add(Line(card==null?"请先选择目标网卡。":"没有匹配方案，可在工作台添加。",13,"Muted"));
    }
}

#if !NETWORK_DEMO
internal sealed partial class NetworkForm
{
    [DllImport("user32.dll",SetLastError=true)]private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    private readonly Dictionary<int,CenterItem> mappings=new Dictionary<int,CenterItem>();
    private HwndSource hotkeySource;
    private void ReleaseQuickAccess()
    {
        if(hotkeySource==null)return;
        if(!hotkeySource.IsDisposed){
            foreach(int id in mappings.Keys)UnregisterHotKey(hotkeySource.Handle,id);
            hotkeySource.RemoveHook(DispatchQuickKey);
        }
        mappings.Clear();hotkeySource=null;
    }
    private IntPtr DispatchQuickKey(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled)
    {
        CenterItem entry;
        if(message!=0x312 || !mappings.TryGetValue(w.ToInt32(),out entry))return IntPtr.Zero;
        handled=true;
        Window.Dispatcher.BeginInvoke(new Action(delegate{
            if(Closed || centerOpen || busy || pending!=null || showingReport)return;
            if(entry.Extra("Kind")=="Bundle"){FromTray("Bundle",null,entry);return;}
            var cards=inventory.Where(x=>CenterForm.BindingMatches(entry,x)).Take(2).ToArray();
            if(cards.Length!=1){Alert("绑定网卡不在场或不唯一，无法预览此方案。",ShowMain);return;}
            FromTray("Address",cards[0],entry);
        }));
        return IntPtr.Zero;
    }
    private void UpdateTrayText()
    {
        if(tray!=null){
            var cards=inventory.Where(a=>a.State=="Up").ToArray();
            var text="网管 · "+cards.Length+" 张在线 · 出口 "+homeExit;
            if(connection!=null)text+=" · "+connection.Title;
            text=OfflineFont.Native(text,"HeiWANGGUAN - "+cards.Length+" online"+
                (connection==null?"":connection.Issue?" - check needs review":" - check passed"));
            if(text.Length>63)text=text.Substring(0,Char.IsHighSurrogate(text[61])?61:62)+"…";
            tray.Text=text;
        }
    }
    private string keyConflicts="";
    private void UpdateQuickAccess()
    {
        if(Closed)return;
        if(compact!=null)compact.Refresh(inventory,shortcuts.Concat(groups).ToArray());
        UpdateTrayText();
        if(hotkeySource==null){
            hotkeySource=HwndSource.FromHwnd(new WindowInteropHelper(Window).Handle);
            if(hotkeySource==null)return;
            hotkeySource.AddHook(DispatchQuickKey);
        }
        string conflicts;
        var wanted=QuickView.BindKeys(shortcuts.Concat(groups),out conflicts);
        if(conflicts!="" && conflicts!=keyConflicts)Status("多份方案使用了相同快捷键，已停用 Ctrl + Alt + Shift + "+conflicts+"。",true);
        keyConflicts=conflicts;
        foreach(int id in mappings.Keys.Except(wanted.Keys).ToArray()){
            UnregisterHotKey(hotkeySource.Handle,id);mappings.Remove(id);
        }
        foreach(var pair in wanted){
            if(!mappings.ContainsKey(pair.Key) && !RegisterHotKey(hotkeySource.Handle,pair.Key,0x4007,(uint)(0x30+pair.Key-0x5200))){
                Status("快捷键 Ctrl + Alt + Shift + "+(pair.Key-0x5200)+" 注册失败或已被其他程序占用。",true);continue;
            }
            mappings[pair.Key]=pair.Value;
        }
    }
}
#endif
