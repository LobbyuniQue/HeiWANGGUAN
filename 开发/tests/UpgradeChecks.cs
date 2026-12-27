using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class NetworkChecks
{
    private static void Invalid(Action action,string label)
    {
        bool rejected=false;
        try{action();}catch(InvalidDataException){rejected=true;}catch(ArgumentException){rejected=true;}
        Check(rejected,label);
    }
    private static void CheckUpgradeLogic()
    {
        var stats=LatencyStats.From(new[]{2,6,-1,-1,10,4,-1});
        Check(stats.Mean==5.5 && stats.P95==10 && stats.Minimum==2 && stats.Maximum==10 && stats.Jitter==5 && stats.Lost==3 && stats.Longest==2,"quality stats");
        Check(LatencyStats.From(new[]{-1,-1}).Summary().Contains("没有响应"),"no false zero ms");
        Check(QualityMeasure.Mtu(n=>Task.FromResult(n<=1392?IPStatus.Success:IPStatus.PacketTooBig),CancellationToken.None).Result.Contains("1420"),"DF MTU includes headers");
        Check(QualityMeasure.Mtu(n=>Task.FromResult(IPStatus.TimedOut),CancellationToken.None).Result.Contains("未确定"),"timeouts do not set MTU");
        var text=String.Join("\n",Enumerable.Range(0,74).Select(i=>"192.0.2."+i+"/32,192.0.2.254,active,5"));
        Invalid(()=>RouteText.Parse(text),"typed batch keeps rollback cap");
        var all=RouteText.Parse(text,20000);var pages=RouteText.Pages(all);
        Check(pages.Length==2 && RouteText.Parse(pages[0]).Length==40 && RouteText.Parse(pages[1]).Length==34 &&
            all.SequenceEqual(pages.SelectMany(page=>RouteText.Parse(page))),"74-route CSV roundtrip");
        Invalid(()=>RouteText.Parse(text+"\n192.0.2.4/32,192.0.2.254,persistent,10",20000),"cross page duplicate");
        Invalid(()=>RouteText.Parse("2001:db8::/64,fe80::1,active,1\n2001:0db8::/64,fe80::1,active,1"),"IPv6 aliases");
        foreach(string invalid in new[]{"192.0.2.0/24,192.0.2.010,active,1","192.0.2.0/24,127.0.0.1,active,1",
            "192.0.2.1/24,192.0.2.9,active,1","ff00::/8,fe80::1,active,1","2001:db8::1/64,fe80::1,active,1",
            "224.0.0.0/8,0.0.0.0,active,1","0.0.0.0/0,240.0.0.1,active,1","0.0.0.0/0,1,active,1"})
            Invalid(()=>RouteText.Parse(invalid),"ambiguous or reserved route");
        Check(RouteText.Parse("0.0.0.0/0,192.0.2.1,active,0\n::/0,fe80::1,active,0\n198.51.100.0/255.255.255.0,0.0.0.0,persistent,1")[2].StartsWith("198.51.100.0/24|"),"valid defaults and mask");
        var large=String.Join("\n",Enumerable.Range(0,20000).Select(i=>"10.0."+(i/256)+"."+(i%256)+"/32,192.0.2.254,active,9"));
        var maximum=RouteText.Pages(RouteText.Parse(large,20000));
        Check(maximum.Length==500 && String.Join("\n",maximum).Replace("\r","")==large,"20k rows in 500 pages");
        Invalid(()=>RouteText.Parse(large+"\n192.0.2.1/32,0.0.0.0,active,9",20000),"20,001 rows");
        var rows=ExitRow.Read(true,7);
        var preview=ExitRow.Simulate(rows,7,3,1,IPAddress.Parse("192.0.2.10")).ToArray();
        Check(ExitRow.Best(preview,IPAddress.Parse("223.5.5.5")).Single().Index==99,"/1 before default");
        var match=ExitRow.Best(preview,IPAddress.Parse("1.1.1.1")).Single();
        Check(match.Hop.ToString()=="192.0.2.10" && match.Cost==4 && rows[0].Cost==25,"simulation isolation");
        var types=new Dictionary<string,byte[]>{
            {"A",new byte[]{192,0,2,1}},{"AAAA",IPAddress.Parse("2001:db8::7").GetAddressBytes()},
            {"CNAME",new byte[]{3,119,119,119,192,12}},{"MX",new byte[]{0,5,2,109,120,192,12}},
            {"TXT",new byte[]{2,111,107,1,33}}};
        foreach(var f in types){
            var question=DnsPacket.Query("Example.org",f.Key);
            var reply=question.Concat(new byte[]{192,12,0,(byte)DnsPacket.Types[f.Key],0,1,0,0,0,60,0,(byte)f.Value.Length}).Concat(f.Value).ToArray();
            reply[2]=129;reply[3]=128;reply[7]=1;
            bool shortReply;
            string answer=DnsPacket.Parse(question,reply,out shortReply);
            Check(!shortReply && new[]{"192.0.2.1","2001:db8::7","CNAME www.example.org","5 mx.example.org","ok!"}.Contains(answer),"DNS "+f.Key);
            for(int i=0;i<reply.Length;i++){
                var part=reply.Take(i).ToArray();
                Invalid(()=>DnsPacket.Parse(question,part,out shortReply),"short DNS "+f.Key+" "+i);
            }
            reply[2]=131;
            Check(DnsPacket.Parse(question,reply,out shortReply)=="响应截断" && shortReply,"truncation signal");
            reply[2]=129;reply[0]^=1;
            Invalid(()=>DnsPacket.Parse(question,reply,out shortReply),"different DNS id");
            reply[0]^=1;reply[12]=192;reply[13]=12;
            Invalid(()=>DnsPacket.Parse(question,reply,out shortReply),"cyclic name");
        }
        Check(DnsPacket.Domain("中文.example").StartsWith("xn--"),"international name");
        Invalid(()=>DnsPacket.Domain("user:secret@example.test"),"invalid DNS host");
        Invalid(()=>DnsResult.Servers("0.0.0.0"),"unspecified server");
        var wifi=LocalSignals.Current(Guid.Empty,true);
        var sample=new CenterItem{Meta=new Dictionary<string,string>{{"Wifi",wifi.Name},{"MatchNetwork",wifi.Network},{"MatchGateway",wifi.Gateway}}};
        Check(wifi.Matches(sample) && wifi.Describe().Contains("5 GHz"),"wireless evidence and rule");
        sample.Meta["MatchNetwork"]=Guid.NewGuid().ToString();Check(!wifi.Matches(sample),"same SSID other network");
        sample.Meta["MatchNetwork"]="";sample.Meta["MatchGateway"]="192.0.2.2";Check(!wifi.Matches(sample),"gateway mismatch");
    }
    private static void CheckQuickPanel(List<Adapter> cards,CenterItem[] items)
    {
        bool opened=false;
        var panel=new QuickView(delegate(string kind,Adapter card,CenterItem chosen){opened=kind=="Address" && chosen!=null && card!=null;});
        panel.Refresh(cards,items);Place(panel.Window);Flush();panel.Window.UpdateLayout();
        var root=(DockPanel)panel.Window.Content;
        var choices=(StackPanel)((ScrollViewer)root.Children[root.Children.Count-1]).Content;
        Check(choices.Children.Count>0,"quick choices");
        ((Button)choices.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(opened,"quick preview action");
        if(output!=null){
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth)+32,(int)Math.Ceiling(root.ActualHeight)+24,96,96,PixelFormats.Pbgra32);
            bmp.Render(root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
            using(var file=File.Create(Path.Combine(output,"center-quick.png")))encoder.Save(file);
        }
        panel.Window.Close();
    }

    private static void CheckUpgradeUI(CenterForm c,Action<int> open,Action<string,bool> click)
    {
        open(11);
        var full=c.C<CheckBox>("_FullUndo");full.IsChecked=true;full.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Flush();
        click("Preview",true);
        Check(!c.C<Button>("Accept").IsEnabled && c.C<TextBlock>("ExtraLabel").Text.Contains("恢复原值"),"explicit wider history restore");
        click("Decline",false);click("_Guide",true);Check(c.C<Button>("_Guide").Content.ToString().Contains("全部"),"pending wizard");
        click("_Guide",true);
        open(12);
        c.C<TextBox>("_SnapshotSearch").Text="不存在"; Flush();
        Check(c.C<ListBox>("Rows").Items.Count==0 && !c.C<Button>("Preview").IsEnabled,"filtered snapshot cannot leak previous selection");
        c.C<TextBox>("_SnapshotSearch").Clear();Flush();
        Check(c.C<ListBox>("Rows").Items.Count>0,"snapshot search cleared");
        open(14);
        c.C<ComboBox>("Intent").SelectedIndex=1;Flush();
        Check(c.C<Button>("Preview").IsEnabled && c.C<TextBox>("Template").IsEnabled,"new DoH template fields");
        c.C<Expander>("_DotEditor").IsExpanded=true;Flush();
        Check(!c.C<Button>("_DotSet").IsEnabled,"Dot policy needs a read");click("_DotCheck",true);click("_DotSet",true);
        Check(c.C<Grid>("Decision").IsVisible,"DoT preview");click("Decline",false);
        open(17);click("_PublicResolvers",false);c.C<Expander>("_DnsEditor").IsExpanded=true;Flush();
        click("_ApplyResolvers",true);
        Check(c.C<TextBox>("DecisionText").Text.Contains("Dns4") && !c.C<TextBox>("DecisionText").Text.Contains("Mode4"),"DNS-only preview");
        click("Decline",false);click("_StoreResolvers",false);
        c.C<TextBox>("ExtraInput").Text="测试解析服务器";Flush();click("Accept",true);
        Check(!c.C<Grid>("Decision").IsVisible && c.C<TextBlock>("Notice").Text.Contains("DNS 分类"),"DNS preset saved");
        c.C<ComboBox>("Rounds").SelectedIndex=3;click("Read",false);
        var previous=c.Current;
        var nav=c.C<ListBox>("Sections");nav.SelectedIndex=15;nav.SelectedIndex=11;
        Await(previous);if(c.Busy)Await(c.Current);Flush();
        Check(!c.Busy && c.Kind=="History" && c.C<ListBox>("Rows").Items.Count==2,"most recent navigation wins");
        open(0);
        c.C<Expander>("_Manage").IsExpanded=true;Flush();click("_MatchNow",true);
        Check(c.C<TextBox>("_MatchNetwork").Text!="" && c.C<TextBox>("_MatchGateway").Text=="192.0.2.1","Wi-Fi properties");
        c.C<Expander>("_Guard").IsExpanded=true;c.C<ComboBox>("_Seconds").SelectedIndex=3;
        c.C<TextBox>("_CheckHost").Text="test.example.org";c.C<TextBox>("Dns4").Text="192.0.2.53";Flush();
        click("Preview",true);
        Check(c.C<TextBlock>("DecisionWarning").Text.Contains("120 秒") && c.C<TextBlock>("DecisionWarning").Text.Contains("test.example.org"),"clock and custom host in preview");
        click("Accept",false);var until=DateTime.UtcNow.AddSeconds(3);
        while((!c.C<ProgressBar>("Clock").IsVisible || !c.C<TextBox>("DecisionText").Text.Contains("现在")) && DateTime.UtcNow<until)Await(Task.Delay(12));
        Check(c.C<ProgressBar>("Clock").Maximum==120 && c.C<TextBox>("DecisionText").Text.Contains("之前"),"async guard comparison");
        Check(!nav.IsEnabled,"never cancel writes by navigating");click("Decline",true);
        open(1);c.C<Expander>("_BatchPanel").IsExpanded=true;Flush();
        var load=new CenterRequest("Read","RouteCsv");
        load.Fields["Source"]=String.Join("\n",Enumerable.Range(0,74).Select(i=>"192.0.2."+i+"/32,192.0.2.254,active,5"));
        typeof(CenterForm).GetMethod("RunRead",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Invoke(c,new object[]{load});
        Await(c.Current);
        Flush();Check(RouteText.Parse(c.C<TextBox>("_Lines").Text).Length==40,"first CSV batch");
        click("_NextRoute",false);Check(RouteText.Parse(c.C<TextBox>("_Lines").Text).Length==34,"second CSV batch");
        c.C<TextBox>("_Lines").Text+="\r\n192.0.2.3/32,192.0.2.254,active,3";
        click("_PrevRoute",false);click("_Batch",false);
        Check(!c.C<Grid>("Decision").IsVisible && c.C<TextBlock>("Notice").Text.Contains("重复"),"edited second batch duplicate blocks first preview");
        click("_BundleRoutes",false);
        Check(c.C<TextBlock>("Notice").Text.Contains("重复"),"edited second batch duplicate blocks bundle");
        c.Window.Width=560;c.Window.Height=420;
        for(int i=15;i<=20;i++){open(i);CenterShot(c,"small-"+c.Kind);}
        c.Window.Width=940;c.Window.Height=710;
    }
}
