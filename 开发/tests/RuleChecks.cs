using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Web.Script.Serialization;
using System.Threading.Tasks;

internal static partial class NetworkChecks
{
    private static NetworkRule RuleMock(Adapter card)
    {
        return new NetworkRule{Device=card.Id.ToString("D"),Model=card.Description,Name=card.Name,Profile="20260101-120000-abcd0000",
            Revision=new string('A',64),Network=Guid.NewGuid().ToString("D"),Host="service.lab.example",
            Origin="[{\"Dns4\":\"auto\"}]",Scope="Address",Values=new Dictionary<string,string>{{"Dns4","192.0.2.53"}},Label="实验室有线",Ranges="192.0.2.0/24,2001:db8::/64"};
    }
    private sealed class RuleChannel:ICenterTransport
    {
        internal bool? Last;
        internal int Writes;
        internal bool Same,Lost,BadProof,Broken,NoToken;
        internal Action BeforePrompt;
        internal string Stamp=new string('C',64);
        public void Dispose(){}
        public void Prepare(){}
        public bool Decide(bool keep){Last=keep;return true;}
        public bool Cancel(){return false;}
        public CenterReply Send(CenterRequest q,Action<CenterWait> pending)
        {
            q.Validate();
            if(q.Kind=="RulePlan")return new CenterReply{Fields=new Dictionary<string,string>{{"RuleBase",q.RuleBase},{"RuleScope","Address"},{"RuleProxy",""},{"RuleRoute",""},{"RuleHop",""}},Info="已核对",Detail="差异",Reversible=true,Stamp=Stamp,Status=Same?"已符合":"有差异"};
            if(q.Kind=="RuleReceipt" || q.Kind=="RuleRollback")return new CenterReply{Info="完成",Token=BadProof?"":q.RuleProof,Status="已核实",Stamp=q.Stamp};
            if(q.Kind!="RuleApply" || q.Stamp!=Stamp || q.Mode!="Apply" || String.IsNullOrEmpty(q.RuleRun) || q.RuleKey.Length!=64)
                throw new InvalidDataException("Invalid dispatch");
            Last=null;Writes++;if(BeforePrompt!=null)BeforePrompt();pending(new CenterWait{Seconds=q.Seconds});
            if(Broken)throw new IOException("rollback unverified");
            return new CenterReply{Info="完成",Token=NoToken?"":"20260101-130000-"+Writes.ToString("x8"),Updated=true,
                Status=Last==true?(Lost?"配置已生效，结果记录保存失败":"已核实"):"已回滚"};
        }
    }
    private static void RejectRule(Action action,string scenario)
    {
        bool refused=false;
        try{action();}catch(Exception e){if(e is InvalidDataException || e is InvalidOperationException)refused=true;else throw;}
        Check(refused,scenario);
    }
    private static void RuleLogic(Adapter card)
    {
        int before=checks;
        var r=RuleMock(card);r.Validate();
        var b=new RuleBook{Owner="test-account"};b.Rules.Add(r);
        var link=new RuleLink{Network=r.Network};
        var identity=RuleMock(card);
        var dual=new RuleLink{Network=identity.Network};
        dual.BindGateways(new[]{IPAddress.Parse("fe80::1%12"),IPAddress.Parse("192.0.2.1"),IPAddress.Parse("192.0.2.1")});
        identity.Gateway="192.0.2.1";identity.Gateway6="fe80::1";identity.Validate();identity.Grant=identity.Key;
        dual.Match(identity,card);
        Check(dual.Gateway==identity.Gateway && dual.Gateway6==identity.Gateway6,"stable dual stack gateway identity");
        dual.BindGateways(new[]{IPAddress.Parse("192.0.2.1"),IPAddress.Parse("fe80::2%12")});
        RejectRule(()=>dual.Match(identity,card),"IPv6 gateway changed under same IPv4 network");
        identity.Gateway6=dual.Gateway6;
        Check(!identity.Granted,"changed second gateway requires new grant");
        RejectRule(()=>dual.BindGateways(new[]{IPAddress.Parse("192.0.2.1"),IPAddress.Parse("192.0.2.2")}),"multiple candidate gateways");
        var ch=new RuleChannel();
        var json=new JavaScriptSerializer();
        int manual=0,verified=0,saved=0;bool approve=false,online=true,admin=true,stop=false,failSave=false;
        Action persist=()=>{saved++;if(failSave)throw new IOException("full");};
        var runner=new RuleRunner(b,persist,()=>{if(!admin)throw new UnauthorizedAccessException();},(rule,device)=>link.Match(rule,device),
            (rule,device)=>{verified++;if(!online)throw new InvalidOperationException("service unavailable");},()=>stop,(rule,plan,t)=>{manual++;return approve;});
        Action run=()=>runner.Run(r,card,ch);
        RejectRule(()=>RuleBook.Parse(json.Serialize(b),"wrong-user"),"wrong account");
        string key=r.Key;
        r.Host="outside.lab.example";Check(r.Key!=key,"service change invalidates fingerprint");r.Host="service.lab.example";
        r.Network="";RejectRule(r.Validate,"SSID or name alone is insufficient");r.Network=link.Network;
        r.Values.Add("Ip4","192.0.2.81/24");RejectRule(r.Validate,"reject wider changes");r.Values.Remove("Ip4");
        r.Ranges="0.0.0.0/0";RejectRule(r.Validate,"no entire internet as service range");r.Ranges="192.0.2.0/24,2001:db8::/64";
        int tcp=0;
        var good=new[]{IPAddress.Parse("192.0.2.11"),IPAddress.Parse("2001:db8::2")};
        Func<IPAddress,ExitRow> expected=ip=>new ExitRow{Index=9,Source=IPAddress.Parse(ip.Equals(good[0])?"192.0.2.88":"2001:db8::8")};
        Func<IPAddress,IPAddress,int,bool> connect=(source,ip,port)=>{tcp++;return port==443;};
        RejectRule(()=>RuleHealth.Check(r,new[]{good[0],IPAddress.Parse("8.8.8.8")},9,expected,connect),"mixed private/public answers");
        RejectRule(()=>RuleHealth.Check(r,good,4,expected,connect),"wrong VPN interface");
        Check(tcp==0,"check all answers before connecting");
        RejectRule(()=>RuleHealth.Check(r,good,9,expected,(a,i,p)=>false),"closed service");
        RuleHealth.Check(r,good,9,expected,connect);
        Check(tcp==2,"service available without ICMP");
        int path=0;
        RejectRule(()=>RuleHealth.Check(r,new[]{good[0]},9,ip=>++path>1?null:expected(ip),connect),"VPN lost during validation");
        run();Check(saved>0 && ch.Writes==0 && !r.Paused,"notify only by default");
        r.Grant=r.Key;run();
        Check(ch.Writes==1 && r.Paused && r.Proof=="" && ch.Last==false && manual==1,"first rejected or timed out");
        approve=true;r.Paused=false;run();
        Check(ch.Writes==2 && !r.Paused && r.Proof!="" && ch.Last==true && manual==2 && verified==3,"first manual acceptance revalidates");
        var restored=RuleBook.Parse(json.Serialize(b),b.Owner).Rules.Single();
        Check(restored.Granted && restored.Proof==r.Proof,"authorization round trip");
        run();Check(ch.Writes==3 && manual==2 && verified==4 && !r.Busy,"second automatic retention after verification");
        Check(r.Proof==restored.Proof && r.Latest!=r.Proof,"first manual confirmation remains independently available");
        ch.Same=true;run();Check(ch.Writes==3,"skip matching target");ch.Same=false;
        r.Port=444;run();Check(ch.Writes==3 && r.Paused && r.Proof=="" && !r.Granted,"changed rule loses proof");
        r.Paused=false;r.Grant=r.Key;run();Check(ch.Writes==4 && manual==3,"manual confirmation after change");
        online=false;run();Check(ch.Writes==5 && r.Paused && !r.Busy && ch.Last==false,"bad validation rolls back and pauses");
        r.Paused=false;ch.Broken=true;run();
        Check(r.Busy && r.Paused && ch.Writes==6,"unverified restore blocks retry");
        r.Paused=false;
        var blocked=RuleBook.Parse(json.Serialize(b),b.Owner).Rules.Single();
        Check(blocked.Paused && blocked.Busy,"reopen interrupted transaction");
        Check(blocked.LastResult==r.LastResult && blocked.LastResult.StartsWith("结果待复核",StringComparison.Ordinal),"preserve reason on reopening a failed transaction");
        r.LastResult="上次已保留";
        var interrupted=RuleBook.Parse(json.Serialize(b),b.Owner).Rules.Single();
        Check(interrupted.Paused && interrupted.Busy && interrupted.LastResult.Contains("未完成"),"old success is not proof of retention after interruption");
        run();Check(ch.Writes==6,"blocked while pending");r.Pending=r.Stamp="";ch.Broken=false;online=true;
        admin=false;run();Check(ch.Writes==6 && r.Paused,"no elevation or silent authorization");
        r.Paused=false;admin=true;b.Paused=true;run();Check(ch.Writes==6,"global pause");b.Paused=false;
        var second=RuleMock(card);second.Network=r.Network;second.Grant=second.Key;b.Rules.Add(second);
        run();Check(ch.Writes==6 && r.Paused,"conflicting explicit targets cannot pick a favorite");b.Rules.Remove(second);
        r.Paused=false;link.Network=Guid.NewGuid().ToString();run();Check(ch.Writes==6 && r.Paused,"same SSID different network refused");
        Check(r.LastResult.Contains("Windows 网络标识"),"identify the network identity change separately");
        link.Network=r.Network;r.Paused=false;stop=true;run();Check(ch.Writes==6,"closed application");
        stop=false;ch.Lost=true;run();Check(r.Busy && r.Paused && ch.Writes==7,"missing receipt blocks retention");
        ch.Lost=false;r.Pending=r.Proof=r.Latest=r.Stamp="";r.Paused=false;ch.BadProof=true;run();
        Check(r.Busy && r.Paused && r.Proof=="","wrong token cannot confirm first use");
        ch.BadProof=false;r.Pending=r.Stamp="";r.Paused=false;failSave=true;
        bool refused=false;try{run();}catch(IOException){refused=true;}
        Check(refused && ch.Writes==8 && b.Paused,"no dispatch on pre-write storage failure");
        failSave=false;b.Paused=false;r.Paused=false;
        second.Network=r.Network.ToUpperInvariant();second.Trigger="Fault";second.Grant=second.Key;b.Rules.Add(second);
        Check(b.PauseConflicts() && r.Paused && second.Paused && !b.HasConflict(r),"pause both conflicting grants even outside their trigger window");
        r.Paused=false;Check(b.HasConflict(second) && !b.PauseConflicts(),"resume only one rule at a time");b.Rules.Remove(second);
        ch.BeforePrompt=()=>stop=true;
        run();Check(ch.Writes==9 && ch.Last==false && r.Paused && !r.Busy && r.Proof=="","pause during first write restores");
        ch.BeforePrompt=null;stop=false;approve=false;r.Paused=false;ch.NoToken=true;
        run();Check(ch.Writes==10 && r.Paused && r.Busy && r.Proof=="","rollback without token blocks all retries");
        ch.NoToken=false;r.Pending=r.Stamp="";r.Paused=false;ch.BadProof=true;
        run();Check(ch.Writes==11 && r.Paused && r.Busy && !r.LastResult.Contains("已回滚"),"rollback cannot be inferred from status alone");
        ch.BadProof=false;r.Pending=r.Stamp="";r.Paused=false;r.Withdraw();r.Trigger="Fault";ch.Same=true;
        run();Check(ch.Writes==11 && r.LastResult.Contains("业务服务连续检查失败"),"service fault still matters when DNS matches");
        var pausedAfterValidation=RuleMock(card);pausedAfterValidation.Grant=pausedAfterValidation.Key;
        var isolatedBook=new RuleBook{Owner="test-account"};isolatedBook.Rules.Add(pausedAfterValidation);
        bool askedAfterPause=false;
        var revoked=new RuleRunner(isolatedBook,()=>{},()=>{},(subject,device)=>{},
            (subject,device)=>{subject.Paused=true;},()=>false,(subject,plan,seconds)=>{askedAfterPause=true;return true;});
        var invalidated=new RuleChannel();revoked.Run(pausedAfterValidation,card,invalidated);
        Check(!askedAfterPause && invalidated.Last==false && pausedAfterValidation.Paused && !pausedAfterValidation.Busy,
            "authorization paused during business validation cannot open the confirmation prompt");
        var events=new RuleEvents();
        var n=DateTime.Today.AddHours(8).AddMinutes(30);
        var test=RuleMock(card);
        Check(events.Observe(test,n,true,null) && !events.Observe(test,n.AddSeconds(1),true,null) &&
            !events.Observe(test,n.AddMinutes(6),true,null),"no re-entry from own signal or resume");
        events.Observe(test,n.AddMinutes(7),false,null);
        Check(events.Observe(test,n.AddMinutes(8),true,null),"real reconnect");
        test=RuleMock(card);test.Trigger="Daily";test.At="08:30";
        Check(events.Observe(test,n,true,null) && !events.Observe(test,n,true,null) &&
            !events.Observe(test,n.AddHours(1),true,null) && events.Observe(test,n.AddDays(1),true,null),"daily runs once");
        test=RuleMock(card);test.Trigger="Fault";
        Check(!events.Observe(test,n,true,()=>false) && events.Observe(test,n.AddMinutes(1),true,()=>false) &&
            !events.Observe(test,n.AddMinutes(7),true,()=>false),"consecutive failures trigger only once");
        test=RuleMock(card);test.Trigger="Fault";
        Check(!events.Observe(test,n,true,()=>false) && !events.Observe(test,n.AddHours(6),true,()=>false) &&
             events.Observe(test,n.AddHours(6).AddMinutes(1),true,()=>false),"stale failure before sleep does not count after resume");
        test=RuleMock(card);test.Trigger="Fault";
        Check(!events.Observe(test,n,true,()=>false) && !events.Observe(test,n.AddMinutes(-30),true,()=>false) &&
             !events.Observe(test,n.AddMinutes(-30).AddSeconds(2),true,()=>false),"ignore stale samples on clock rollback and duplicate ticks");
        test=RuleMock(card);test.Trigger="Fault";events.Observe(test,n,true,()=>false);
        test.Port=80;
        Check(!events.Observe(test,n.AddMinutes(1),true,()=>false),"a different service starts a fresh failure sequence");
        test=RuleMock(card);test.Trigger="Daily";test.At="08:30";
        Check(events.Observe(test,n,true,null) && !events.Observe(test,n.AddDays(-1),true,null) &&
             !events.Observe(test,n.AddHours(24).AddMinutes(1),true,null),"no duplicate on rollback or catch-up after missed time");
        test=RuleMock(card);test.Proxy="10.4.5.6:18128";test.Via="proxy.lab.example";
        RuleHealth.CheckProxySettings(test,new[]{"3",test.Proxy,"Service.Lab.Example;intranet.lab.example",""});
        RejectRule(()=>RuleHealth.CheckProxySettings(test,new[]{"11",test.Proxy,test.Host,""}),"proxy autodetect on before service check");
        RejectRule(()=>RuleHealth.CheckProxySettings(test,new[]{"3",test.Proxy,test.Host,"http://pac.invalid/"}),"PAC before service check");
        RejectRule(()=>RuleHealth.CheckProxySettings(test,new[]{"3","10.5.6.7:18128",test.Host,""}),"changed proxy before service check");
        RejectRule(()=>RuleHealth.CheckProxySettings(test,new[]{"3",test.Proxy,test.Host+";"+test.Via,""}),"via domain mistakenly bypassed");
        RejectRule(()=>RuleHealth.CheckProxySettings(test,new[]{"3",test.Proxy,"*.lab.example",""}),"wildcard bypass");
        test=RuleMock(card);test.Trigger="Fault";events.Observe(test,n,true,()=>false);
        events.ResetFailures();
        Check(!events.Observe(test,n.AddMinutes(1),true,()=>false),"pause or edit discards stale samples");
        Console.WriteLine("Rule engine: "+(checks-before)+" assertions, mock transport and service only.");
    }

    private static IEnumerable<T> RuleChildren<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T)yield return (T)root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in RuleChildren<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void RuleWindow()
    {
        var d=(AppDialog)typeof(NetworkForm).GetMethod("RuleDialog",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(ui,null);
        Place(d.View);Flush();
        var cards=RuleChildren<ComboBox>(d.Body).ToArray();
        Check(cards.Length==4 && cards[1].Items.Count>0,"rules choose current inventory");
        cards[1].SelectedIndex=0;cards[2].SelectedIndex=0;cards[3].SelectedIndex=1;Flush();
        var trigger=cards[3];
        Check(trigger.SelectedIndex==1 && cards[2].SelectedItem!=null,"bound DNS profile and explicit schedule");
        var preview=d.Actions.Children[0] as Button;
        var save=d.Actions.Children[1] as Button;
        AppShot((FrameworkElement)d.View.Content,"rules",1.25);
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
        for(int i=0;i<120 && d.Busy;i++)Await(Task.Delay(25));
        Check(!d.Busy && d.Status.Text.Contains("试算完成"),"dry run before save · "+d.Status.Text);
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
        var rule=cards[0].SelectedItem as NetworkRule;
        Check(rule!=null && !rule.Granted && rule.Trigger=="Daily","UI saves notify-only rules");
        var pause=RuleChildren<Button>(d.Body).Single(x=>x.Content as string=="暂停此条");
        pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
        Check(rule.Paused,"pause one");
        var all=RuleChildren<Button>(d.Body).Single(x=>x.Content as string=="全部暂停");
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
        Check(Get<Button>("RuleSummary").Content.ToString().Contains("全部暂停"),"summary reflects pause");
        d.View.Width=520;d.View.Height=470;Flush();d.View.UpdateLayout();
        Check(d.Actions.ActualWidth<((FrameworkElement)d.View.Content).ActualWidth-32,"narrow actions");
        AppShot((FrameworkElement)d.View.Content,"rules-small",1.0);
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Flush();
        d.View.Close();
        var access=BindingFlags.Instance|BindingFlags.NonPublic;
        var book=(RuleBook)typeof(NetworkForm).GetField("ruleBook",access).GetValue(ui);
        var scan=typeof(NetworkForm).GetField("ruleScanning",access);
        scan.SetValue(ui,true);
        typeof(NetworkForm).GetMethod("RequestRulePause",access).Invoke(ui,null);
        Check(!book.Paused && Get<Button>("RuleSummary").Content.ToString().Contains("正在暂停"),"tray signals without racing the save");
        scan.SetValue(ui,false);
        typeof(NetworkForm).GetMethod("FinishRulePause",access).Invoke(ui,null);
        Check(book.Paused && Get<Button>("RuleSummary").Content.ToString().Contains("全部暂停"),"tray pause persists after read");
    }
}
