using System.Net;
using System.Text;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

internal static partial class NetworkChecks
{
    private static CenterForm ActiveWorkspace()
    {
        return (CenterForm)typeof(NetworkForm).GetField("activeCenter",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(ui);
    }
    private static void LongInventory()
    {
        var ids=Enumerable.Range(0,360).Select(i=>Guid.NewGuid()).ToArray();
        var source=new MockBackend{Data=Rows(ids.Select((id,i)=>Row(id,i==0,"测试网卡 "+i.ToString("D3"))).ToArray())};
        Start(source);
        Size(680,520);
        var list=Get<ListBox>("AdapterList");
        Func<int> materialized=()=>Enumerable.Range(0,list.Items.Count).Count(i=>list.ItemContainerGenerator.ContainerFromIndex(i)!=null);
        int atTop=materialized();
        Check(list.Items.Count==ids.Length && atTop>0 && atTop<32,"long inventory uses bounded containers");
        Select("AdapterList",359);
        int atEnd=materialized();
        Check(atEnd>0 && atEnd<32 && ui.Selected.Id==ids.Last() && Get<TextBlock>("DeviceName").Text.EndsWith("359"),"last card after recycling");
        Get<TextBox>("Filter").Text="网卡 359";Flush();
        Check(list.Items.Count==1 && ui.Selected.Id==ids.Last(),"filter retains correct last card");
        Click("ClearFilter");
        Check(list.Items.Count==ids.Length && ui.Selected.Id==ids.Last() && materialized()<32,"restore selection with virtualization");
        Select("AdapterList",0);
        Check(ui.Selected.Id==ids[0] && Get<TextBlock>("DeviceName").Text.EndsWith("000"),"first card after recycling");
        Console.WriteLine("Virtualized 360 adapters, realized {0} at start, {1} at end.",atTop,atEnd);
        ui.Window.Close();Flush();
    }
    private static void IntegratedWorkspace()
    {
        Start(new SampleBackend());
        Size(680,520);
        var enter=Get<Button>("Center");
        enter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!Get<Grid>("Root").IsHitTestVisible && OperationGate.IsBusy && ActiveWorkspace()==null &&
            Label("OperationStatus").Contains("正在打开"),"first hit has feedback and reserves one slot before setup");
        enter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var openingKey=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(ui.Window),Environment.TickCount,Key.Enter)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
        ui.Window.RaiseEvent(openingKey);
        Check(openingKey.Handled && ActiveWorkspace()==null,"repeat click and Enter cannot pass through pending navigation");
        Flush();
        var c=ActiveWorkspace();
        Check(c!=null && Get<ContentControl>("Workspace").IsVisible && !Get<Grid>("Root").IsVisible,"embedded workspace "+Label("OperationStatus"));
        Await(c.Current);
        Check(c.C<Grid>("CenterRoot").IsVisible && Window.GetWindow(c.C<Grid>("CenterRoot"))==ui.Window && !c.Window.IsVisible,"one real surface");
        Action<string> click=key=>{
            var b=c.C<Button>(key);
            Check(b.IsEnabled && b.IsVisible,"embedded action "+key);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
            if(c.Busy)Await(c.Current);
        };
        var menu=c.C<ListBox>("Sections");
        Action<int> open=i=>{menu.SelectedIndex=i;Flush();if(c.Busy)Await(c.Current);};
        Check(c.C<Button>("OpenNav").IsVisible && !c.C<Border>("Navigator").IsVisible,"narrow drawer");
        click("OpenNav");
        Check(c.C<Border>("Navigator").IsVisible && !c.C<StackPanel>("FormBody").IsVisible,"drawer does not layer over fields");
        click("OpenNav");
        click("ShowPlans");c.C<ComboBox>("Profiles").SelectedIndex=0;click("ShowPlans");
        Check(c.C<TextBox>("Ip4").IsVisible && !c.C<TextBox>("Ip6").IsVisible,"family tabs");
        var scroll=c.C<ScrollViewer>("FormScroll");
        scroll.ScrollToHome();Flush();
        int visible=0;
        foreach(string key in new[]{"Mode4","Dns4","Ip4","Gw4"}) {
            var field=c.C<FrameworkElement>(key);
            var p=field.TranslatePoint(new Point(),scroll);
            if(field.IsVisible && p.Y>=0 && p.Y+field.ActualHeight<=scroll.ViewportHeight+1)visible++;
        }
        Console.WriteLine("Embedded 680 x 520 width={0} form={1} scroll={2} visible={3}",scroll.ViewportWidth,scroll.ExtentHeight,scroll.ScrollableHeight,visible);
        CenterShot(c,"workspace-680");
        Check(visible==4,"all IPv4 inputs fit at 680 x 520");
        c.C<TextBox>("Dns4").Text="192.0.2.19";
        c.C<TextBox>("Ip4").Text="192.0.2.81/24";
        open(1);
        c.C<TextBox>("_Lines").Text="192.0.2.0/24,192.0.2.1,16";
        c.C<TextBox>("Dest").Text="198.51.100.0/24";
        open(0);
        Check(c.C<TextBox>("Dns4").Text=="192.0.2.19" && c.C<TextBox>("Ip4").Text=="192.0.2.81/24","address draft on return");
        var target=c.C<ComboBox>("Target");
        int before=target.SelectedIndex;
        target.SelectedIndex=(before+1)%target.Items.Count;Flush();if(c.Busy)Await(c.Current);
        Check(c.C<TextBox>("Dns4").Text!="192.0.2.19","isolated by device");
        target.SelectedIndex=before;Flush();if(c.Busy)Await(c.Current);
        Check(c.C<TextBox>("Dns4").Text=="192.0.2.19","original device draft");
        open(1);
        Check(c.C<TextBox>("_Lines").Text.EndsWith(",16") && c.C<TextBox>("Dest").Text=="198.51.100.0/24","route and batch drafts");
        click("Back");
        Await(ui.Current);
        Check(ActiveWorkspace()==null && Get<Grid>("Root").IsVisible && !OperationGate.IsBusy,"return and unlock");
        Size(1120,790);
        Click("Center");Await(c.Current);
        Check(ActiveWorkspace()==c && c.Kind=="Address" && c.C<TextBox>("Dns4").Text=="192.0.2.19","reuse workspace without stale request");
        click("PinPage");CenterShot(c,"workspace-wide");click("PinPage");
        CheckStudioLogic(c);
        open(19);click("Read");c.C<ListBox>("Rows").SelectedIndex=0;
        c.C<Expander>("_ProxyInspector").IsExpanded=true;Flush();click("_ProxyOwners");
        Check(c.C<TextBox>("Detail").Text.Contains("DemoProxy"),"proxy PID and loopback family");
        click("_ProxySave");Check(c.C<Grid>("Decision").IsVisible,"proxy plan has own review");click("Decline");
        open(15);click("Read");Check(c.C<DataGrid>("_PathTable").Items.Count==3,"path comparison");
        click("_SaveBaseline");click("Read");Check(StudioSettings.GetList("ExitBaseline",true).Length==3,"per-target baseline");click("_DropBaseline");
        open(10);click("Read");Check(c.C<DataGrid>("_ProbeTable").Items.Count>=5,"structured diagnosis");CenterShot(c,"diagnostics");
        open(17);c.C<TextBox>("Servers").Text="192.0.2.53";c.C<TextBox>("DoH").Text="https://dns.example/dns-query";
        c.C<TextBox>("DoT").Text="dns.example";c.C<ComboBox>("Transport").SelectedIndex=4;Flush();click("Read");
        Check(c.C<DataGrid>("_DnsGrid").Items.Count==4,"DNS mixed protocols");
        CenterShot(c,"dns-comparison");
        c.C<Expander>("_Favorites").IsExpanded=true;Flush();click("_FavoriteDns");
        c.C<ComboBox>("Transport").SelectedIndex=0;Flush();click("_FavoriteDns");click("_FavoriteDns");
        var favorite=c.C<ComboBox>("_DnsFavorites");
        Check(favorite.Items.Count==2 && StudioSettings.GetList("Dns",true)[2]=="","favorite sets deduplicate and omit inactive hosts");
        favorite.SelectedIndex=1;click("_LoadDnsFavorite");
        Check(c.C<ComboBox>("Transport").SelectedIndex==4 && c.C<TextBox>("DoT").Text=="dns.example","restore secure favorites without querying");
        open(0);
        open(11);click("_ShowGroup");
        Check(c.C<ListBox>("Rows").Items.Cast<CenterItem>().All(x=>x.Get("Group")=="组合 a3b7d810") &&
            c.C<ListBox>("Rows").Items.Count==2,"all group members");
        click("_ShowGroup");click("_ThreeWay");
        Check(c.C<DataGrid>("_Comparison").Items.Count==2,"three-way comparison visible");
        CenterShot(c,"review");click("_GroupUndo");
        Check(c.C<Grid>("Decision").IsVisible,"group undo needs preview");click("Decline");
        c.C<ListBox>("Rows").SelectedIndex=1;Flush();Await(c.Current);click("_ThreeWay");click("_Reconcile");
        Check(c.C<Button>("Accept").IsEnabled && c.C<Grid>("Decision").IsVisible,"receipt repair opt-in");click("Decline");
        open(13);c.C<Expander>("_TrendOptions").IsExpanded=true;Flush();
        c.C<TextBox>("_Watch").Text="198.51.100.3";click("_WatchDns");
        Check(c.C<TextBox>("_Watch").Text.Contains("192.0.2.53") && c.C<TextBox>("_Watch").Text.Contains("198.51.100.3"),"add DNS to business targets");
        c.C<ComboBox>("_Ping").SelectedIndex=1;click("Read");Await(c.Current);
        Check(c.C<DataGrid>("_Trend").Items.Count==4 && !c.C<Button>("_WatchDns").IsEnabled,"gateway DNS and user targets are separate");
        click("Read");open(0);open(13);
        Check(c.C<DataGrid>("_Trend").Items.Count==4 && c.C<Button>("Read").Content.ToString()!="暂停监测","paused samples survive navigation");
        open(12);c.C<Expander>("_Archive").IsExpanded=true;Flush();click("_Survey");
        Check(c.C<DataGrid>("_Comparison").Items.Count==1,"multi adapter snapshot survey");
        click("_AllSnapshots");Check(c.C<TextBox>("DecisionText").Text.Contains("WLAN"),"snapshot scope");click("Decline");
        open(0);
        var settings=(StudioSettings)ui.Window.Resources["Studio"];
        var theme=typeof(StudioSettings).GetField("theme",BindingFlags.Instance|BindingFlags.NonPublic);
        theme.SetValue(settings,"Dark");settings.Apply();
        Check(settings.Dark && ((SolidColorBrush)c.C<Grid>("CenterRoot").Background).Color.R<80,"live dark resources");
        CenterShot(c,"workspace-dark");
        open(21);click("Read");CenterShot(c,"endpoints-dark");click("Back");Await(ui.Current);
        Shot("dark");
        var unselected=(ListBoxItem)Get<ListBox>("AdapterList").ItemContainerGenerator.ContainerFromIndex(1);
        Check(unselected!=null && !unselected.IsSelected && ((SolidColorBrush)unselected.Foreground).Color.R>=200,"dark unselected adapter text");
        Click("Configure");
        var choice=Get<ComboBox>("ProtocolChoice");
        Check(((SolidColorBrush)choice.Foreground).Color.R>=200 && ((SolidColorBrush)choice.Background).Color.R<80,"dark protocol picker");
        var adapterList=Get<ListBox>("AdapterList");
        var panel=VisualTreeHelper.GetChild(adapterList,0) as Border;
        var fill=panel==null?null:panel.Background as SolidColorBrush;
        Check(!adapterList.IsEnabled && fill!=null && (fill.Color.A==0 || fill.Color.R<80),"disabled list under dark overlay");
        Shot("protocol-dark");Click("Cancel");
        theme.SetValue(settings,"Light");settings.Apply();
        Click("GoRoute");Await(c.Current);
        Check(c.Kind=="Route" && c.C<TextBox>("Dest").Text=="198.51.100.0/24","reopen via shortcut");
        var grid=c.C<DataGrid>("_RoutesGrid");
        Check(grid.IsVisible && grid.Items.Count==4 && grid.CanUserSortColumns && grid.CanUserResizeColumns,"resizable sortable route table");
        grid.SelectedIndex=0;grid.SelectedItems.Add(grid.Items[2]);c.C<Expander>("_BatchPanel").IsExpanded=true;Flush();
        click("_ClearBatch");c.C<TextBox>("_MoveTo").Text="192.0.2.2";click("_BatchEdit");
        Check(RouteText.Parse(c.C<TextBox>("_Lines").Text).Length==4,"bulk next-hop pairs");
        Check(!c.C<Button>("Preview").IsEnabled,"one-row preview blocked on multiple route selection");
        click("_Batch");click("Decline");
        open(22);click("Read");
        var options=c.C<ListBox>("Rows");
        options.SelectedIndex=0;Flush();
        Check(c.C<TextBox>("_Suffix").Text=="lab.example" && c.C<Button>("Preview").IsEnabled,"suffix loaded");
        c.C<TextBox>("_Suffix").Text="new.example";click("Read");
        Check(!c.C<TextBox>("_Suffix").IsVisible && c.C<TextBox>("_Suffix").Text=="" && !c.C<Button>("Preview").IsEnabled,"fresh capability read drops unselected stale edit");
        options.SelectedIndex=1;Flush();
        Check(c.C<ComboBox>("_OptionValue").IsVisible && c.C<ComboBox>("_OptionValue").Items.Count==2,"only supported power options");
        click("Read");
        Check(c.C<ComboBox>("_OptionValue").Items.Count==0 && !c.C<ComboBox>("_OptionValue").IsVisible,"power options cleared after refresh");
        open(2);
        var dormant=new AdminDraft{Page="Device",Device="bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",Preview=new CenterRequest("Preview","Device")};
        dormant.Preview.Id=dormant.Device;dormant.Preview.Name="以太网 4";dormant.Preview.Model="已换设备";
        dormant.Preview.Fields["Control"]="Power";dormant.Preview.Fields["Value"]="on";
        var lookup=c.LocateDisabled(dormant);Await(lookup);
        Check(!lookup.Result,"reacquire requires the original device model");
        dormant.Preview.Model="模拟禁用设备";
        lookup=c.LocateDisabled(dormant);Await(lookup);
        Check(lookup.Result && !target.IsDropDownOpen && ((Adapter)target.SelectedItem).Id.ToString("D")==dormant.Device,"reacquire verified disabled card from provider before new preview");
        dormant.Preview.Fields["Value"]="off";
        Check(!dormant.EnablingDevice(),"disabled-card fallback is limited to enable requests");
        click("Back");Await(ui.Current);
        ui.Window.Close();Flush();
        Check(!OperationGate.IsBusy,"no gate after closing workspace");
    }
}

internal static partial class NetworkChecks
{
    private static byte[] Resource(byte[] owner,int type,byte[] value)
    {
        return owner.Concat(new byte[]{(byte)(type>>8),(byte)type,0,1,0,0,0,60,0,(byte)value.Length}).Concat(value).ToArray();
    }
    private static DnsAnswer Reply(string queryType,params byte[][] data)
    {
        var question=DnsPacket.Query("sample.example",queryType);
        var packet=question.Concat(data.SelectMany(x=>x)).ToArray();
        packet[2]=129;packet[3]=128;packet[7]=(byte)data.Length;return DnsPacket.Decode(question,packet);
    }
    private static void CheckStudioLogic(CenterForm center)
    {
        var four=IPAddress.Parse("192.0.2.55");var six=IPAddress.Parse("2001:db8::a");
        var otherSix=IPAddress.Parse("2001:db8::b");
        Check(DnsPacket.ResolverAddresses(new[]{six,otherSix,four,six}).SequenceEqual(new[]{six,four,otherSix}),"DoT tries alternate family second and deduplicates");
        Check(DnsPacket.ResolverAddresses(new[]{six,otherSix}).SequenceEqual(new[]{six,otherSix}),"DoT retains IPv6-only candidates");
        var name=new byte[]{192,12};var alias=new byte[]{3,119,119,119,192,12};
        var link=Resource(name,5,alias);
        foreach(string type in new[]{"A","AAAA"}){
            var noAddress=Reply(type,link);
            Check(!noAddress.Useful && noAddress.Aliases.Count==1 && noAddress.Code==0,"alias alone is not "+type);
            var ip=IPAddress.Parse(type=="A"?"192.0.2.9":"2001:db8::3");
            var reply=Reply(type,Resource(alias,DnsPacket.Types[type],ip.GetAddressBytes()),link);
            Check(reply.Useful && reply.Answers.Single()==ip.ToString() && reply.Ttl==60,"out-of-order alias "+type);
        }
        var txt=Reply("TXT",Resource(name,16,new byte[]{8}.Concat(Encoding.ASCII.GetBytes("NXDOMAIN")).ToArray()));
        Check(txt.Code==0 && txt.Useful && txt.Answers.Single()=="NXDOMAIN","legitimate TXT value");
        foreach(string type in new[]{"PTR","NS","SOA","SRV","CAA"}){
            byte[] data=type=="CAA"?new byte[]{0,5,105,115,115,117,101,120}:
                type=="SRV"?new byte[]{0,2,0,1,0,80}.Concat(alias).ToArray():
                type=="SOA"?alias.Concat(name).Concat(new byte[20]).ToArray():alias;
            Check(Reply(type,Resource(name,DnsPacket.Types[type],data)).Useful,"DNS "+type);
        }
        Check(!Reply("A").Useful,"no data is not an answer");
        foreach(var invalid in new[]{"1","192.0.2","224.0.0.1","255.255.255.255","::ffff:192.0.2.1","::1","fe80::1%8"}){
            IPAddress address;Check(!ExitRow.ValidGateway(invalid,7,out address),"strict gateway "+invalid);
        }
        var raw=Enumerable.Range(0,82).Select(i=>"192.0.2."+i+"/32|192.0.2.254|active|5").ToArray();
        var pages=RouteText.Pages(raw);var index=new RoutePageIndex(raw);
        pages[1]=pages[1].Replace("192.0.2.41/32","192.0.2.7/32");index.Mark(1);
        Invalid(()=>index.Validate(pages,0),"cross page incremental error");
        pages[1]=pages[1].Replace("192.0.2.7/32","192.0.2.41/32");index.Mark(1);
        Check(index.Validate(pages,1).Length==40,"index valid after correction");
        Invalid(()=>RouteText.Parse("192.0.2.0/24,192.0.2.1,active,0001"),"no ambiguous metric");
        var now=DateTime.UtcNow;
        var window=QualityWindow.Summarize("192.0.2.8",new[]{10,-1,-1,-1,45}.Select((n,i)=>new QualityPoint{Delay=n,Time=now.AddSeconds(i-4),Loaded=i==4}).ToArray(),now);
        Check(window.Loss==60 && window.P50==10 && window.P99==45 && window.Outages==1 && window.Seconds==3 && window.UnderLoad=="45","loss window percentiles");
        Check(!CenterForm.TrendReport(new[]{window},true).Contains(window.Target) && !CenterForm.TrendReport(new[]{window},false).Contains(window.Target),"reports omit hosts");
        var left=new CenterItem{Values=new Dictionary<string,string>{{"Type","Good"},{"Stamp","2026-10-20"},{"Pinned","True"}}};
        var right=new CenterItem{Values=new Dictionary<string,string>{{"Type","Good"},{"Stamp","2026-12-25"},{"Pinned","False"}}};
        Check(CenterForm.LatestGood(new[]{left,right})==right,"recency ignores pinning");
        var card=(Adapter)center.C<ComboBox>("Target").SelectedItem;
        var step=new CenterRequest("Preview","Address",card);step.Fields["Dns4"]="192.0.2.53";
        var package=PortablePlan.Export(new[]{step});
        Check(!package.Contains(card.Id.ToString("D")) && !package.Contains(card.Name) && PortablePlan.Import(package,new[]{card})[0].Mode=="Preview","portable records rebind only");
        Invalid(()=>PortablePlan.Import(package,new Adapter[0]),"missing mapping");
        Invalid(()=>PortablePlan.Import(package.Replace("Dns4","Unknown"),new[]{card}),"unknown field");
        var draft=new AdminDraft{Preview=step,Page="Address",Device=card.Id.ToString("D")};
        var entropy=Guid.NewGuid();
        using(var map=draft.Share(entropy,1)){
            var copy=AdminDraft.Read(entropy,1);
            Check(copy.Preview.Fields["Dns4"]=="192.0.2.53" && copy.Preview.Mode=="Preview","encrypted volatile handoff");
        }
        step.Mode="Apply";Invalid(()=>draft.Validate(),"no elevated apply");
        step.Mode="Preview";step.Kind="Command";Invalid(()=>draft.Validate(),"no custom command");
        Invalid(()=>new AdminDraft{Action="cmd"}.Validate(),"no custom action");
        var id=card.Id.ToString("D");
        var refDraft=new AdminDraft{Action="Configure",Device=id,Targets=new[]{id},Reference="Dns4|"+new string('A',64)+"|192.0.2.17"};
        refDraft.Validate();
        refDraft.Reference="Dns4|"+new string('A',64)+"|192.0.2.17|other";
        Invalid(()=>refDraft.Validate(),"strict reference format");
        refDraft.Reference="";refDraft.Action="ForwardOff";refDraft.Device=Guid.NewGuid().ToString("D");
        Invalid(()=>refDraft.Validate(),"reject mixed review targets");
        step.Kind="Bundle";step.Steps=new[]{new CenterRequest("Apply","Address",card)};
        Invalid(()=>draft.Validate(),"reject nested elevated write");
        step.Steps[0].Mode="Preview"; step.Steps[0].Fields["Dns4"]="192.0.2.53";
        draft.Page="Bundle";
        using(var map=draft.Share(entropy,2)){
            var copy=AdminDraft.Read(entropy,2);
            Check(copy.Preview.Steps.Single().Kind=="Address" && copy.Preview.Steps[0].Fields["Dns4"]=="192.0.2.53","bundle survives preview-only handoff");
        }
        var tcp6=new byte[60];tcp6[0]=1;
        IPAddress.Parse("fe80::1").GetAddressBytes().CopyTo(tcp6,4);
        tcp6[23]=7;tcp6[24]=0x1f;tcp6[25]=0x90;
        IPAddress.Parse("2001:db8::2").GetAddressBytes().CopyTo(tcp6,28);
        tcp6[48]=1;tcp6[49]=187;tcp6[52]=5;tcp6[56]=0x21;tcp6[57]=1;
        var peer=LocalEndpoint.Decode(tcp6,true,true).Single();
        Check(peer.State=="Established" && peer.Local=="fe80::1%7" && peer.Port==8080 &&
            peer.Remote=="[2001:db8::2]:443" && peer.Pid==289,"IP Helper TCP6 address, scope, ports, PID");
        Invalid(()=>LocalEndpoint.Decode(tcp6.Take(59).ToArray(),true,true).ToArray(),"truncated endpoint table");
        Invalid(()=>ProxySignals.Loopback("192.0.2.3:80"),"only loopback proxy");
        Invalid(()=>ProxySignals.ValidPac("https://example.org/proxy.pac?secret=value"),"no query-bearing PAC");
        Check(ProxySignals.Loopback("[::1]:7890").Port==7890,"IPv6 local proxy");
        center.C<TextBox>("_MatchGateway").Text="192.0.2.1";center.C<ComboBox>("_Favorite").SelectedIndex=1;
        center.C<ComboBox>("_Hotkey").SelectedIndex=2;
        var saved=center.C<TextBox>("Dns4").Text;
        typeof(CenterForm).GetMethod("ImportDraft",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(center,new object[]{
            new CenterItem{Title="无快捷键",Values=new Dictionary<string,string>{{"Dns4",saved}}}});
        Check(center.C<TextBox>("_MatchGateway").Text=="" && center.C<ComboBox>("_Hotkey").SelectedIndex==0 &&
            center.C<ComboBox>("_Favorite").SelectedIndex==0,"import resets previous metadata");
    }
}
