using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;

internal sealed partial class NetworkForm
{
    private StudioSettings studio;
    private CenterForm workspace;
    private ICenterTransport workChannel;
    private bool centerOpen;
    private CenterForm activeCenter;
    private void OpenCenter(){LaunchCenter("Address",AllCards?null:Selected,null);}
    private void SetupWorkspace()
    {
        studio=new StudioSettings(Window,demo);
        studio.PerformanceChanged+=ConfigurePerformance;
        studio.OpenData=OpenDataSettings;
        studio.OpenInfo=ShowProductInfo;
        if(demo)Window.Loaded+=delegate{StartRules();};
        C<Button>("RuleSummary").Click+=delegate{if(studio.OpenRules!=null)studio.OpenRules();};
        C<TextBlock>("DeviceName").SetBinding(FrameworkElement.ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=C<TextBlock>("DeviceName")});
        C<TextBlock>("DeviceModel").SetBinding(FrameworkElement.ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=C<TextBlock>("DeviceModel")});
        // An empty search box can measure to zero. Give the first editor
        // a viewport while WPF connects input services for the new window.
        Window.Loaded+=delegate{
            if(demo || initialWarm || page!=Page.Dashboard || studio.Performance==PerformanceMode.Eco)return;
            var viewport=new Size(180,35);
            filter.Measure(viewport);
            filter.Arrange(new Rect(viewport));
        };
        Window.ContentRendered+=delegate{
            if(!Closed && !demo && !initialWarm){
                initialWarm=true;
                ConfigurePerformance(studio.Performance);
                PrepareWorkbench();
            }
        };
        studio.Changed+=delegate{
            ink=Resource("Ink");muted=Resource("Muted");teal=Resource("Teal");
            risk=Resource("Risk");tint=Resource("Tint");line=Resource("Line");
            if(!centerOpen && Window.IsLoaded)Resize(C<Grid>("Root").RenderSize);
        };
        C<Button>("Appearance").Click+=delegate{studio.Show(C<Button>("Appearance"),s=>Status(s,true));};
        var destinations=new Dictionary<string,string>{{"Jump","Search"},{"EditIP","Address"},{"GoRoute","Route"},
            {"GoProxy","Proxy"},{"GoSnapshot","Snapshots"},{"GoDiagnose","Diagnose"},{"GoDns","Dns"},{"GoPaths","Paths"},{"GoMonitor","Monitor"}};
        foreach(var link in destinations) {
            string name=link.Value;
            C<Button>(link.Key).Click+=delegate{LaunchCenter(name,AllCards?null:Selected,null);};
        }
        C<Button>("ShowIdentity").Click+=delegate{
            var card=Selected;
            if(card==null || AllCards)return;
            var menu=new ContextMenu();
            menu.Items.Add(new MenuItem{Header=card.Name+"   ·   接口 "+card.Index,IsEnabled=false});
            menu.Items.Add(new MenuItem{Header=card.Description,IsEnabled=false});
            var copy=new MenuItem{Header="复制 GUID    "+card.Id.ToString("D")};
            copy.Click+=delegate{try{Clipboard.SetText(card.Id.ToString("D"));Status("网卡 GUID 已复制。");}
                catch(System.Runtime.InteropServices.ExternalException){Status("剪贴板正忙，未复制。",true);}};
            if(card.IPv6Binding=="Disabled" && card.Supports(Operation.LockIPv6)){
                var watch=new MenuItem{Header="锁定已关闭的 IPv6…"};
                watch.Click+=delegate{if(!busy && Selected==card && !AllCards)BeginReview(Operation.LockIPv6);};
                menu.Items.Add(watch);
            }
            menu.Items.Add(copy);menu.PlacementTarget=C<Button>("ShowIdentity");menu.IsOpen=true;
        };
        C<Border>("Blank").SizeChanged+=delegate{UpdateHomeActions();};
        // Also renew an expired balanced session on explicit intent.
        C<Button>("Center").MouseEnter+=delegate{WarmWorkspace();};
        C<Button>("EditIP").GotKeyboardFocus+=delegate{WarmWorkspace();};
        Window.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){
            if(centerOpen && !SessionEnding && activeCenter!=null && !activeCenter.CanLeave())e.Cancel=true;
        };
        Window.Closed+=delegate{
            if(workspace!=null)workspace.ShutdownWorkspace();
            if(workChannel!=null)workChannel.Dispose();
            if(centerOpen){centerOpen=false;OperationGate.Leave();}
        };
    }
    private void UpdateHomeActions()
    {
        var panel=C<Border>("Blank");
        bool roomy=page==Page.Devices && panel.ActualWidth>=430 && panel.ActualHeight>=81;
        bool show=roomy && !busy && Selected!=null && !AllCards;
        Show("HomeActions",roomy);
        Show("LiveOverview",show);
        Show("BlankMessage",!show);
        if(show)UpdateOverview();
        C<System.Windows.Controls.Primitives.UniformGrid>("HomeActions").IsEnabled=!busy && !AllCards && Selected!=null;
    }
    private string homeExit="核对中",homeRoutes="按目标检查系统选路，不发送数据。";
    private string automationText="自动化 · 未启用";
    private void UpdateOverview()
    {
        var card=Selected;
        string summary="方案 · 未匹配";
        if(demo){
            if(currentPath!=null){homeExit=currentPath.Name;homeRoutes=currentPath.Detail;}
            if(card!=null && card.Online)summary="方案 · 1 份候选";
        }
#if !NETWORK_DEMO
        else if(card!=null){
            var eligible=shortcuts.Where(x=>CenterForm.BindingMatches(x,card)).ToArray();
            LocalSignals.Wifi wifi;
            int hits=connectedWifi.TryGetValue(card.Id,out wifi)?eligible.Count(x=>wifi.Matches(x)):0;
            summary=hits>0?"网络匹配 · "+hits+" 份":eligible.Length>0?"方案 · "+eligible.Length+" 份可选":"方案 · 无匹配";
        }
#endif
        Label("ExitSummary","系统出口 · "+homeExit);
        C<TextBlock>("ExitSummary").ToolTip=homeRoutes;
        Label("MatchSummary",summary);
        C<TextBlock>("MatchSummary").ToolTip=summary+"。按设备和网络条件筛选，实际值请在配置中心核对。";
        C<Button>("RuleSummary").Content=automationText;
        C<Button>("RuleSummary").IsEnabled=studio!=null && studio.OpenRules!=null;
        DrawOverview();
    }
    private bool initialWarm;
    // Prepare only the first list viewport, then let WPF lay out the rest
    // once. Both passes yield to keyboard, mouse and rendering work.
    private void PrepareWorkbench()
    {
        if(studio.Performance==PerformanceMode.Eco || page!=Page.Dashboard)return;
        bool listReady=false;
        var idle=new DispatcherTimer(DispatcherPriority.ApplicationIdle,Window.Dispatcher){
            Interval=TimeSpan.FromMilliseconds(140)
        };
        idle.Tick+=delegate{
            idle.Stop();
            if(!CanStart || studio.Performance==PerformanceMode.Eco || page!=Page.Dashboard ||
                !Window.IsVisible || Window.WindowState==WindowState.Minimized)return;
            var pane=C<Grid>("Body");
            if(pane.Visibility!=Visibility.Collapsed || C<Grid>("AdapterPane").Visibility!=Visibility.Visible)return;
            if(!listReady){
                var frame=C<ScrollViewer>("OverviewPane").RenderSize;
                var size=new Size(frame.Width/3,frame.Height/2);
                adapters.Measure(size);
                adapters.Arrange(new Rect(size));
                listReady=true;
                idle.Start();
                return;
            }
            pane.Visibility=Visibility.Hidden;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(delegate{
                if(pane.Visibility==Visibility.Hidden)pane.Visibility=Visibility.Collapsed;
            }));
        };
        idle.Start();
    }
    private void ConfigurePerformance(PerformanceMode mode)
    {
        scanTimer.Interval=TimeSpan.FromMilliseconds(mode==PerformanceMode.Eco?1250:mode==PerformanceMode.Fast?250:500);
        var policy=workChannel as IIdlePolicy;
        if(policy!=null)policy.Configure(mode);
        if(initialWarm && !Closed && !demo && mode!=PerformanceMode.Eco)WorkspaceChannel().Prepare();
    }
    private ICenterTransport WorkspaceChannel()
    {
#if NETWORK_DEMO
        return workChannel??(workChannel=new SampleCenter());
#else
        if(workChannel==null){
            var transport=new CenterTransport();
            transport.Configure(studio.Performance);
            workChannel=transport;
        }
        return workChannel;
#endif
    }
    private void WarmWorkspace()
    {
        if(!Closed && !centerOpen && !demo && !busy && pending==null && studio.Performance!=PerformanceMode.Eco)WorkspaceChannel().Prepare();
    }
    private void LaunchCenter(string kind,Adapter adapter,CenterItem profile,bool reviewing=false,bool preserve=false)
    {
        if(Closed || adminPending || busy || centerOpen || appDialogOpen || pending!=null || showingReport || !OperationGate.TryEnter())return;
        centerOpen=true;keepSelection=preserve;
        if(compact!=null && compact.Window.IsVisible)compact.Window.Hide();
        if(workspace==null && !reviewing){
            // Render the acknowledgment before parsing XAML. Reserve the operation gate
            // immediately so double clicks and keyboard shortcuts cannot start another page.
            var root=C<Grid>("Root");
            var status=C<TextBlock>("OperationStatus");
            var previous=status.Text;
            bool wasError=status.Foreground==risk;
            const string opening="正在打开配置中心…";
            root.IsHitTestVisible=false;
            Status(opening);
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate{
                root.IsHitTestVisible=true;
                if(Closed || !centerOpen)return;
                if(status.Text==opening)Status(previous,wasError);
                ShowCenter(kind,adapter,profile);
            }));
            return;
        }
        ShowCenter(kind,adapter,profile);
    }
    private void ShowCenter(string kind,Adapter adapter,CenterItem profile)
    {
        try{
            var channel=WorkspaceChannel();
            if(!demo && new[]{"Address","Route","Stack","Driver","Snapshots","History","Doh","OldDevice","Tracking","RecoveryGuide","Bundle"}.Contains(kind))channel.Prepare();
            if(workspace==null){
                // OpenWorkspace supplies the live inventory exactly once, before page loading.
                workspace=new CenterForm(Window,channel,new Adapter[0],null,demo);
                workspace.Elevate=OpenAdmin;
#if !NETWORK_DEMO
                workspace.MonitorAlert=message=>Alert(message,ShowMain);
#endif
                workspace.AttachTo(C<ContentControl>("Workspace"),LeaveWorkspace);
            }
            activeCenter=workspace;
            Show("Root",false);Show("Workspace",true);
            workspace.OpenWorkspace(inventory,adapter,kind,profile);
        }catch(Exception e){
            Show("Workspace",false);Show("Root",true);
            activeCenter=null;centerOpen=false;OperationGate.Leave();
            Status("配置中心无法继续。"+e.GetBaseException().Message,true);
        }
    }
    private void LeaveWorkspace()
    {
        if(!centerOpen || activeCenter==null || !activeCenter.CanLeave())return;
        var view=activeCenter;
        bool refresh=view.LocalListsChanged,changed=view.Changed,proxy=view.InspectProxy;
        var selected=view.PauseWorkspace();
        activeCenter=null;centerOpen=false;
        Show("Workspace",false);Show("Root",true);
        OperationGate.Leave();
        if(Closed)return;
        if(!keepSelection && !AllCards && selected!=null && adapters.Items.OfType<Adapter>().Any(x=>x.SameTarget(selected)))
            adapters.SelectedItem=adapters.Items.OfType<Adapter>().First(x=>x.SameTarget(selected));
        keepSelection=false;
#if NETWORK_DEMO
        if(refresh)LoadDemoPlans();
#endif
        if(refresh)ScheduleDesktopRefresh(true);
        DrawOverview();
        ResumeDesktopRefresh();
        if(proxy){
            C<RadioButton>("Tools").IsChecked=true;tools.SelectedIndex=0;
            if(changed){StopMaintenance();InvalidateInventory();QueueNetworkChange();}
            StartRead(Operation.Proxy,false);
        }else if(changed){
            StopMaintenance();InvalidateInventory();StartRead(Operation.Inventory,false);
        }else PollAdapters();
        C<Button>("Center").Focus();
    }
}

internal sealed partial class CenterForm
{
    private StudioSettings studio;
    private FrameworkElement embedded;
    private Action leave;
    private bool attached,navShown,flat,showPlans;
    private readonly HashSet<string> opened=new HashSet<string>();
    private Window DialogOwner {get{return embedded==null?Window:Window.Owner;}}
    private double ViewWidth {get{return DialogOwner.ActualWidth>0?DialogOwner.ActualWidth:DialogOwner.Width;}}
    private double ViewHeight {get{return DialogOwner.ActualHeight>0?DialogOwner.ActualHeight:DialogOwner.Height;}}
    private bool Slim {get{return ViewWidth<765;}}
    private bool Small {get{return Slim || ViewHeight<595 || studio.Compact;}}
    private bool StackFields {get{return Slim?ViewWidth<550:ViewWidth<780;}}
    internal void AttachTo(ContentControl host,Action back)
    {
        embedded=(FrameworkElement)Window.Content;
        Window.Content=null;
        embedded.Resources.MergedDictionaries.Add(Window.Resources);
        host.Content=embedded;leave=back;
        embedded.SizeChanged+=delegate{if(attached)Resize();};
    }
    internal void OpenWorkspace(IEnumerable<Adapter> devices,Adapter card,string kind,CenterItem profile)
    {
        attached=true;Changed=LocalListsChanged=InspectProxy=false;
        loading=true;
        try{
            target.ItemsSource=null;adapters.Clear();
            adapters.AddRange(devices.Select(a=>new Adapter{Id=a.Id,Name=a.Name,Index=a.Index,Description=a.Description,State=a.State,Speed=a.Online?a.Speed:"",Kind=a.Kind,HasIPv4=a.HasIPv4}));
            target.ItemsSource=adapters;
            target.SelectedItem=card==null?null:adapters.FirstOrDefault(a=>a.Id==card.Id);
        }finally{loading=false;}
        StartAt(kind,profile==null?"":profile.Token,profile==null?"":profile.Extra("Revision"));
        Resize();SwitchPage();Resize();
        if(showCommands && !busy)FindCommand();else C<Button>("Back").Focus();
    }
    internal bool CanLeave()
    {
        if(!busy)return true;
        if(awaiting)Decide(false);
        else if(!writing)CancelRead();
        else Note("正在核对配置，请稍后再关闭。");
        return false;
    }
    internal Adapter PauseWorkspace()
    {
        journey=null;StopBundleHint();SaveEditing();StopMonitoring();StopExtraJobs();ResetFilters();
        if(C<Grid>("Commands").Visibility==Visibility.Visible)HideCommands();
        if(confirmOpen)Decline();
        navShown=false;attached=false;quickToken="";showFollow=false;
        return Selected;
    }
    internal void ShutdownWorkspace()
    {
        closing=true;ticker.Stop();ResetFilters();StopMonitoring();StopExtraJobs();CancelProbes();
        if(awaiting)channel.Decide(false);
        drafts.Clear();
    }
    private void BackHome(){if(leave!=null)leave();else Window.Close();}
    private void InitWorkspace(Window owner)
    {
        studio=owner.Resources["Studio"] as StudioSettings??new StudioSettings(owner,demo);
        studio.Changed+=delegate{if(!closing && (attached || Window.IsLoaded)){Resize();DrawNavigation();}};
        On("Theme",()=>studio.Show(C<Button>("Theme"),s=>Note(s,true)));
        On("OpenNav",delegate{navShown=!navShown;Resize();if(navShown)C<Button>("NavMode").Focus();});
        On("NavMode",delegate{flat=!flat;DrawNavigation();});
        On("ShowPlans",delegate{showPlans=!showPlans;LayoutEditor();});
        On("PinPage",delegate{
            try{studio.TogglePin(Kind);DrawNavigation();}
            catch(Exception e){Note("置顶未保存。"+e.GetBaseException().Message,true);}
        });
        foreach(string id in new[]{"Show4","Show6","ShowBoth"})C<RadioButton>(id).Checked+=delegate {LayoutFamily();};
    }
    internal void WorkspaceKey(KeyEventArgs e)
    {
        if(HandleCommandKey(e)){e.Handled=true;return;}
        if(e.Key==Key.Escape){
            if(confirmOpen)Decline();
            else if(navShown){navShown=false;Resize();}
            else if(!busy)BackHome();
            else if(!writing)CancelRead();
            e.Handled=true;
        }else if(!busy && !confirmOpen){
            if(e.Key==Key.F5 && C<Button>("Read").IsEnabled){ReadPage();e.Handled=true;}
            if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control && C<Button>("Preview").IsVisible && C<Button>("Preview").IsEnabled){Preview();e.Handled=true;}
        }else if(confirmOpen && e.Key==Key.Enter && !C<Button>("Accept").IsKeyboardFocused && !C<Button>("Decline").IsKeyboardFocused)e.Handled=true;
    }
    private static readonly string[][] Categories={
        new[]{"网络配置","Address","Route","Device","Stack"},
        new[]{"DNS 管理","Domain","Doh","Dns","DnsCache"},
        new[]{"连接管理","Proxy","Endpoints","Port","Sharing","Firewall"},
        new[]{"网络诊断","Diagnose","Monitor","Quality","Paths"},
        new[]{"设备管理","Driver","AdapterOptions","Wifi","OldDevice"},
        new[]{"方案与恢复","Bundle","Snapshots","History"}
    };
    private bool selectingGroup;
    private void DrawNavigation()
    {
        bool pinned=studio.Pins.Contains(Kind);
        ButtonText("PinPage",pinned?"★":"☆");
        string note=pinned?"取消置顶":"置顶当前功能";
        AutomationProperties.SetName(C<Button>("PinPage"),note);C<Button>("PinPage").ToolTip=note;
        Visible("Sections",flat);Visible("NavScroll",!flat);
        ButtonText("NavMode",flat?"按类别浏览":"全部功能  ·  "+pages.Length);
        if(flat){sections.ScrollIntoView(sections.SelectedItem);return;}
        // Keep the same controls and keyboard focus when matching another card.
        // Only the contents of the pinned and recent groups can change.
        var nav=C<StackPanel>("NavGroups");
        ShowGroup(nav,0,"已置顶",studio.Pins,true);
        ShowGroup(nav,1,"最近使用",studio.Recent.Where(k=>k!=Kind && !studio.Pins.Contains(k)).Take(3),false);
        for(int i=0;i<Categories.Length;i++){
            var group=Categories[i];
            ShowGroup(nav,i+2,group[0],group.Skip(1),!pinned && group.Skip(1).Contains(Kind));
        }
    }
    private static readonly Dictionary<string,string> navIcons=new Dictionary<string,string>{
        {"网络配置","M1,4 H5 M9,4 H15 M1,12 H8 M12,12 H15 M5,2 H9 V6 H5 Z M8,10 H12 V14 H8 Z"},
        {"DNS 管理","M15,8 A7,7 0 1 1 1,8 A7,7 0 1 1 15,8 M1,8 H15 M8,1 C4,4 4,12 8,15 M8,1 C12,4 12,12 8,15"},
        {"连接管理","M7,10 L5,12 A3,3 0 0 1 1,8 L4,5 A3,3 0 0 1 8,5 M9,6 L11,4 A3,3 0 0 1 15,8 L12,11 A3,3 0 0 1 8,11 M5,11 L11,5"},
        {"网络诊断","M1,9 H4 L7,2 10,14 12,7 14,9 H15"},
        {"设备管理","M1,2 H15 V12 H1 Z M8,12 V15 M5,15 H11"},
        {"方案与恢复","M1,8 A7,7 0 1 0 3,3 M1,1 V5 H5 M8,4 V8 L11,10"},
        {"最近使用","M15,8 A7,7 0 1 1 1,8 A7,7 0 1 1 15,8 M8,4 V8 L11,10"},
        {"已置顶","M8,1 L10,6 15,6 11,9.5 12.5,15 8,12 3.5,15 5,9.5 1,6 6,6 Z"}
    };
    private static StackPanel GroupTitle(string title)
    {
        var header=new StackPanel{Orientation=Orientation.Horizontal};
        var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(navIcons[title]),StrokeThickness=1.4,
            StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            Width=17,Height=17,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)};
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Muted");
        header.Children.Add(icon);
        header.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center});
        return header;
    }
    private void ShowGroup(StackPanel nav,int position,string title,IEnumerable<string> keys,bool expand)
    {
        Expander head;
        if(nav.Children.Count==position){
            head=new Expander{Header=GroupTitle(title),Tag=title,Style=(Style)Window.FindResource("NavigationGroup"),
                FontWeight=FontWeights.SemiBold,FontSize=13,Content=new StackPanel{Margin=new Thickness(0,4,0,1)},
                Margin=new Thickness(0,2,0,3),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            AutomationProperties.SetName(head,title);
            head.SetResourceReference(Control.ForegroundProperty,"Muted");
            head.Expanded+=delegate{if(!selectingGroup)opened.Add(title);};
            head.Collapsed+=delegate{if(!selectingGroup)opened.Remove(title);};
            nav.Children.Add(head);
        }else head=(Expander)nav.Children[position];
        var list=(StackPanel)head.Content;
        int count=0;
        foreach(string id in keys){
            int i=Array.IndexOf(kinds,id);
            if(i<0)continue;
            Button item;
            if(list.Children.Count==count){
                item=new Button{Style=(Style)Window.FindResource("Soft"),FontSize=13,
                    HorizontalContentAlignment=HorizontalAlignment.Left,HorizontalAlignment=HorizontalAlignment.Stretch,
                    Margin=new Thickness(0,1,0,1),Padding=new Thickness(34,3,6,3)};
                item.Click+=ClickNavigation;
                list.Children.Add(item);
            }else item=(Button)list.Children[count];
            count++;
            bool active=id==Kind;
            double height=studio.Compact?27:33;
            if(item.MinHeight!=height)item.MinHeight=height;
            if((string)item.Tag==id && item.FontWeight==(active?FontWeights.SemiBold:FontWeights.Normal))continue;
            item.Tag=id;item.Content=pages[i];item.ToolTip=headings[i];
            item.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
            item.SetResourceReference(Control.ForegroundProperty,active?"Teal":"Ink");
            if(active)item.SetResourceReference(Control.BackgroundProperty,"Tint");
            else item.ClearValue(Control.BackgroundProperty);
            AutomationProperties.SetName(item,pages[i]+(active?"，当前页":""));
        }
        if(list.Children.Count>count)list.Children.RemoveRange(count,list.Children.Count-count);
        head.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
        selectingGroup=true;
        try{head.IsExpanded=count>0 && (expand || opened.Contains(title));}
        finally{selectingGroup=false;}
    }
    private void ClickNavigation(object sender,RoutedEventArgs args)
    {
        if(writing || confirmOpen || closing)return;
        int i=Array.IndexOf(kinds,(string)((Button)sender).Tag);
        if(i<0)return;
        navShown=false;
        if(i!=sections.SelectedIndex)sections.SelectedIndex=i;
        else Resize();
    }
    private void LayoutFamily()
    {
        if(Kind!="Address" || fields.Children.Count<6)return;
        bool both=C<RadioButton>("ShowBoth").IsChecked==true;
        bool six=C<RadioButton>("Show6").IsChecked==true;
        for(int i=0;i<6;i++)
            fields.Children[i].Visibility=(both || (i%3!=0 && (i>=3)==six))?Visibility.Visible:Visibility.Collapsed;
        foreach(string n in new[]{"4","6"}){
            bool editing=Get("Mode"+n)!="keep" || Get("Dns"+n)!="";
            C<RadioButton>("Show"+n).Content="IPv"+n+(!both && editing && (n=="6")!=six?" •":"");
        }
    }
    private void LayoutEditor()
    {
        bool small=Small,addr=Kind=="Address";
        bool plans=addr && (!small || showPlans);
        Visible("ProfileBox",plans);Visible("ShowPlans",addr && small);
        ButtonText("ShowPlans",showPlans?"收起":"方案");
        Visible("PageTools",!addr || plans);
        Visible("Explanation",!addr || plans);
        Visible("FamilyTabs",addr);
        Visible("PinPage",ViewWidth>=610);
        ButtonText("Capture",small?"备份":"备份现状");
        C<Button>("Capture").Padding=new Thickness(small?6:10,3,small?6:10,3);
        if(addr)LayoutFamily();
    }
    private void PageReady()
    {
        navShown=false;
        studio.Visit(Kind);
        DrawNavigation();
        Resize();
        if(Kind=="Dns")DnsFields();
        studio.Fade(C<StackPanel>("FormBody"));
    }
    private void Resize()
    {
        bool narrow=Slim,small=Small;
        var panel=C<Grid>("Panels");
        var onlyNav=narrow && navShown;
        double rail=narrow?(onlyNav?Math.Max(220,ViewWidth-32):0):studio.Compact?161:185;
        panel.ColumnDefinitions[0].Width=new GridLength(rail);
        panel.ColumnDefinitions[1].Width=new GridLength(narrow?0:12);
        panel.Margin=new Thickness(small?8:16,small?7:14,small?8:16,small?6:12);
        Visible("Navigator",!narrow || onlyNav);
        panel.Children[1].Visibility=onlyNav?Visibility.Collapsed:Visibility.Visible;
        Visible("OpenNav",narrow);
        ButtonText("OpenNav",onlyNav?"收起":"功能");
        var form=C<StackPanel>("FormBody");
        form.Margin=new Thickness(small?12:20,small?8:16,small?12:20,9);
        C<Border>("Sheet").MaxHeight=Math.Max(205,C<Grid>("CenterRoot").ActualHeight-40);
        C<TextBlock>("Heading").FontSize=small?17:21;
        Visible("CenterName",!narrow);Visible("Theme",ViewWidth>630);
        ButtonText("Find",narrow?"搜索":"搜索  Ctrl+K");
        ButtonText("Back",narrow?"返回":"返回主窗口");
        ButtonText("Related",narrow?"查已禁用":"查找已禁用网卡");
        bool thin=StackFields;
        foreach(var pair in pairs)ArrangePair(pair,thin);
        foreach(var btn in C<WrapPanel>("Actions").Children.OfType<Button>()){
            btn.Padding=new Thickness(small?10:15,3,small?10:15,3);
            btn.MinHeight=small?31:35;btn.Height=small?32:38;
        }
        LayoutEditor();
    }
}
