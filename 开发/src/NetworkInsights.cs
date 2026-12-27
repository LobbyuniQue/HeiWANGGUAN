using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class CenterForm
{
    private CancellationTokenSource probeStop;
    private string diagnosticReport="";
    private TextBlock diagnosticProgress;
    private WrapPanel links;
    internal bool InspectProxy { get;private set; }
    private void DiagnosticTools()
    {
        fields.Children.Add(Field("_Bench","DNS 对比","system","system=系统及本卡最多 4 个 DNS|plus=另测公共 DNS（阿里、腾讯、Cloudflare）"));
        fields.Children.Add(Caption("联网时对网关发送 4 次 Ping。系统解析和单台 DNS 查询使用微软连通性域名，单台测试经 UDP 53 直连。网页测试直连微软站点，不跟随跳转，不发送凭据。"));
        C<ComboBox>("External").SelectionChanged+=delegate {if(!loading) Toggle("_Bench",Get("External")=="yes");};
        Toggle("_Bench",false);
        diagnosticProgress=Caption("点击「运行诊断」检查当前网卡。");
        diagnosticProgress.FontWeight=FontWeights.SemiBold;
        fields.Children.Add(diagnosticProgress);
        ProbeTable();
        links=new WrapPanel();MoreTools.Children.Add(links);
        MoreTools.Children.Add(Tool("Report","导出脱敏报告",SaveReport,"仅包含检查类型、状态和测试耗时。不含地址、设备名、Wi-Fi 名称和代理配置内容。"));
    }
    private void SaveReport()
    {
        if(diagnosticReport=="")return;
        if(SaveText("导出脱敏诊断摘要","网络诊断-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt","纯文本|*.txt",diagnosticReport)!=null)
            Note("已导出脱敏摘要。未保存网卡标识、网络地址、名称或代理值。");
    }
    private void OfferRepair(string key,string label)
    {
        links.Children.Add(Tool("Fix"+key,label,delegate{
            if(key=="Proxy"){InspectProxy=true;BackHome();return;}
            sections.SelectedIndex=Array.IndexOf(kinds,key);
            if(key=="Stack") Set("Property","Dns4");
        },"只打开对应页面，所有更改仍需预览和确认。"));
    }
    private bool CancelProbes()
    {
        if(probeStop==null)return false;
        probeStop.Cancel();channel.Cancel();return true;
    }
    private static string ReadValue(CenterReply r,string key)
    {
        string v;return r.Fields.TryGetValue(key,out v)?v??"":"";
    }
    private async Task Diagnose(CenterRequest request)
    {
        diagnosticReport="";links.Children.Clear();Detail("");
        ResetProbes();
        var timer=Stopwatch.StartNew();
        var selected=Selected;
        bool external=request.Fields["External"]=="yes", more=Get("_Bench")=="plus";
        var source=new CancellationTokenSource(); probeStop=source;
        var ct=source.Token;
        var display=new List<string>();var shared=new List<string>();
        Action<string> progress=message=>{
            diagnosticProgress.Text=message;Detail(String.Join("\r\n\r\n",display));
            Note(message);
        };
        try {
            progress("正在读取链路、地址和路由…");
            var provider=Task.Run(()=>{ct.ThrowIfCancellationRequested();return channel.Send(request,null);},ct);
            var counts=DiagnosticCounters(selected.Id);
            ProbeLine radio;
            try{radio=await Task.Run(()=>LocalSignals.Inspect(selected.Id,demo));}
            catch(Exception){radio=new ProbeLine("无线或 WinHTTP 信息不可用。","无线及系统代理未核实");}
            if(!ct.IsCancellationRequested) {
                display.Add(radio.Text);shared.Add(radio.Report);
                ProbeItem("无线与系统代理","信息",radio.Text);
                progress("已读取无线与 WinHTTP 状态，正在核对网络配置…");
            }
            var stats=await counts;
            ct.ThrowIfCancellationRequested();display.Add(stats);shared.Add(stats);progress("已核对收发错误和丢弃计数…");
            ProbeItem("网卡统计","信息",stats);
            CenterReply local;
            try{local=await provider;ct.ThrowIfCancellationRequested();local.Check(request);}
            catch(OperationCanceledException){throw;}
            catch(Exception ex){
                ct.ThrowIfCancellationRequested();
                local=new CenterReply{Detail="本机网络检查未完成，其他步骤继续。"+ex.GetBaseException().Message,Info="有未核实步骤。"};
                local.Fields["Audit"]="本机配置未核实";local.Fields["Issues"]="1";
            }
            display.Add(local.Detail);
            if(local.Items.Length==0)ProbeItem("本机检查","未核实",local.Detail);
            foreach(var row in local.Items)ProbeItem(row.Title,row.Get("State"),row.Get("Message"));
            shared.Add(ReadValue(local,"Audit"));
            var repairs=new HashSet<string>(ReadValue(local,"Repair").Split(','));
            int issues;Int32.TryParse(ReadValue(local,"Issues"),out issues);
            string result=local.Info;
            if(external) {
                var tasks=ProbeSet.Run(ReadValue(local,"Gateways"),ReadValue(local,"Dns"),selected.Index,more,demo,ct);
                int count=tasks.Count, finished=0;
                progress("本机检查已完成，正在并行测试网关、DNS 和网页…");
                var cancelled=Task.Delay(Timeout.Infinite,ct);
                while(tasks.Count>0){
                    var done=await Task.WhenAny(tasks.Cast<Task>().Concat(new Task[]{cancelled}));
                    ct.ThrowIfCancellationRequested();
                    var item=(Task<ProbeLine>)done;tasks.Remove(item);
                    ProbeLine line;
                    try{line=await item;}
                    catch(OperationCanceledException){throw;}
                    catch(Exception){line=new ProbeLine("一项联网检测不可用，其他检测继续。","联网子项未核实",true);}
                    finished++;
                    display.Add(line.Text);shared.Add(line.Report);
                    ProbeItem(ProbeLayer(line.Report),line.Issue?"需检查":line.Report.Contains("未测试")?"未测试":"已返回",line.Text);
                    if(line.Issue) {issues++;if(!String.IsNullOrEmpty(line.Repair))repairs.Add(line.Repair);}
                    progress("联网测试    "+finished+" / "+count+"    ·    "+line.Report);
                }
                result=issues>0?"共 "+issues+" 项需检查，请结合下方结果判断。":"已完成所选测试，未发现明确故障。";
            }
            var priority=RepairPriority(repairs);
            if(priority!=""){display.Insert(0,"建议依次检查    "+priority);shared.Insert(0,"建议依次检查    "+priority);}
            int oldCount;string scope=request.Id+":"+external+":"+more;
            if(issueHistory.TryGetValue(scope,out oldCount)){
                string comparison="与本卡上次同范围检查对比    待核实项 "+oldCount+" → "+issues;
                display.Insert(0,comparison);shared.Insert(0,comparison);
            }
            issueHistory[scope]=issues;
            if(repairs.Contains("Device"))OfferRepair("Device","查看网卡与续租");
            if(repairs.Contains("Address"))OfferRepair("Address","核对地址");
            if(repairs.Contains("Stack"))OfferRepair("Stack","检查 DNS");
            if(repairs.Contains("Route"))OfferRepair("Route","检查出口");
            if(repairs.Contains("Proxy"))OfferRepair("Proxy","打开代理检查");
            if(links.Children.Count==0) { OfferRepair("Address","查看 IP 方案");OfferRepair("Route","查看选路"); }
            diagnosticReport="网管 · "+ReleaseIdentity.Label+"    脱敏诊断摘要\r\n"+(demo?"演示数据\r\n":"")+(external?"含联网测试":"仅本机")+
                "\r\n\r\n"+String.Join("\r\n",shared)+"\r\n\r\n仅包含检查状态与耗时。未检测项不能据此判定正常。";
            progress((demo?"演示 · ":"")+result+"    "+timer.ElapsedMilliseconds+" ms");
            C<DataGrid>("_ProbeTable").BringIntoView();
        } catch(OperationCanceledException) {
            diagnosticProgress.Text="已取消，以下仅为完成的部分。";throw;
        } catch {
            diagnosticProgress.Text="检查未完成，已保留本轮可用结果。";throw;
        } finally {
            source.Cancel();source.Dispose();probeStop=null;
        }
    }
}

internal sealed class ProbeLine
{
    internal readonly string Text,Report,Repair;
    internal readonly bool Issue;
    internal ProbeLine(string text,string report,bool issue=false,string repair=""){Text=text;Report=report;Issue=issue;Repair=repair;}
}

internal static class ProbeSet
{
    internal static List<Task<ProbeLine>> Run(string gateways,string dns,string index,bool compare,bool demo,CancellationToken ct)
    {
        var tasks=new List<Task<ProbeLine>>();
        if(demo) {
            tasks.Add(Example("网关    4 次，平均 3 ms，丢包 0%",35,ct));
            tasks.Add(Example("系统 DNS    12 ms",15,ct));
            tasks.Add(Example("DNS 1    17 ms",20,ct));
            if(compare)tasks.Add(Example("公共 DNS    22 ms",22,ct));
            tasks.Add(Example("HTTP    内容匹配",44,ct));
            tasks.Add(Example("HTTPS    TLS 可达",50,ct)); return tasks;
        }
#if !NETWORK_DEMO
        int scope; Int32.TryParse(index,out scope);
        int n=0;
        foreach(var ip in Addresses(gateways,scope).Take(3)) {
            int number=++n; var target=ip;
            tasks.Add(Task.Run(()=>Gateway(target,number,ct),ct));
        }
        if(n==0) tasks.Add(Task.FromResult(new ProbeLine("网关    没有可测试的下一跳。","网关    未测试")));
        tasks.Add(Task.Run(()=>SystemLookup(ct),ct));
        int i=0;
        string list=dns+(compare?",223.5.5.5,119.29.29.29,1.1.1.1":"");
        foreach(var ip in Addresses(list,scope).Distinct().Take(compare?7:4)) {
            int number=++i;var target=ip;
            tasks.Add(Task.Run(()=>Resolver(target,number,ct),ct));
        }
        tasks.Add(Task.Run(()=>Web(false,ct),ct));tasks.Add(Task.Run(()=>Web(true,ct),ct));
#endif
        return tasks;
    }
    private static async Task<ProbeLine> Example(string line,int delay,CancellationToken ct)
    {
        await Task.Delay(delay,ct);return new ProbeLine(line,line);
    }
    internal static IEnumerable<IPAddress> Addresses(string list,int scope)
    {
        foreach(string str in list.Split(',')){
            IPAddress ip;
            if(!IPAddress.TryParse(str,out ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
                ip.IsIPv6Multicast || ip.AddressFamily==AddressFamily.InterNetwork && ip.GetAddressBytes()[0]>=224)continue;
            if(ip.IsIPv6LinkLocal && ip.ScopeId==0)ip.ScopeId=scope;
            yield return ip;
        }
    }
    internal static ProbeLine HttpResult(bool tls,int code,string content,long ms)
    {
        string label=tls?"HTTPS":"HTTP";
        bool ok=tls?code>=200 && code<400:code==200 && (content??"").Trim()=="Microsoft Connect Test";
        string status=ok?(tls?"证书验证通过，站点可达":"微软连通性内容匹配"):
            !tls && (code==200 || code>=300 && code<400 || code==511)?"内容异常或发生跳转，可能需要网页认证":"站点限制或请求失败";
        string text=label+"    "+status+"    ·    "+code+"    ·    "+ms+" ms";
        return new ProbeLine(text,text,!ok,ok?"":"Proxy");
    }
#if !NETWORK_DEMO
    private const string Host="www.msftconnecttest.com";
    private static async Task<ProbeLine> Gateway(IPAddress target,int number,CancellationToken ct)
    {
        int received=0;long total=0;long high=0;
        for(int i=0;i<4;i++){
            ct.ThrowIfCancellationRequested();
            try {
                using(var p=new Ping()){
                    var reply=await p.SendPingAsync(target,700);
                    if(reply.Status==IPStatus.Success){received++;total+=reply.RoundtripTime;high=Math.Max(high,reply.RoundtripTime);}
                }
            } catch(PingException) { } catch(SocketException) { }
            if(i<3)await Task.Delay(90,ct);
        }
        string detail=received==0?"无回应，可能禁用 ICMP，不能据此判定断网。":"平均 "+(total/(double)received).ToString("0.#")+" ms，最高 "+high+" ms";
        detail+="    ·    4 次丢包 "+((4-received)*25)+"%";
        return new ProbeLine("网关 "+target+"    "+detail,"网关 "+number+"    "+detail,received<4,"Route");
    }
    private static async Task<ProbeLine> SystemLookup(CancellationToken ct)
    {
        var timer=Stopwatch.StartNew();
        bool ok=false;
        try {
            var lookup=Dns.GetHostAddressesAsync(Host);
            if(await Task.WhenAny(lookup,Task.Delay(3000,ct))==lookup)ok=(await lookup).Length>0;
            else Observe(lookup);
        } catch(SocketException) { }
        ct.ThrowIfCancellationRequested();
        string text="系统 DNS（含缓存）    "+(ok?"返回地址":"超时或无地址")+"    ·    "+timer.ElapsedMilliseconds+" ms";
        return new ProbeLine(text,text,!ok,"Stack");
    }
    private static void Observe(Task pending)
    {
        pending.ContinueWith(t=>{var ignored=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
    }
    private static async Task<ProbeLine> Resolver(IPAddress ip,int number,CancellationToken ct)
    {
        var timer=Stopwatch.StartNew();
        var query=DnsCheck.Question(Host);
        string result="超时"; bool ok=false;
        try {
            using(var client=new UdpClient(ip.AddressFamily)){
                client.Connect(ip,53);
                await client.SendAsync(query,query.Length);
                var read=client.ReceiveAsync();
                if(await Task.WhenAny(read,Task.Delay(2300,ct))==read) {
                    result=DnsCheck.Check(query,(await read).Buffer);ok=result=="返回 A 记录";
                }else Observe(read);
            }
        } catch(SocketException) { result="不可达或未响应"; }
        ct.ThrowIfCancellationRequested();
        var suffix="    "+result+"    ·    "+timer.ElapsedMilliseconds+" ms";
        return new ProbeLine("DNS "+ip+suffix,"DNS "+number+suffix,!ok,"Stack");
    }
    private static async Task<ProbeLine> Web(bool tls,CancellationToken ct)
    {
        var watch=Stopwatch.StartNew();
        string label=tls?"HTTPS":"HTTP";
        var req=(HttpWebRequest)WebRequest.Create(tls?"https://www.microsoft.com/":"http://www.msftconnecttest.com/connecttest.txt");
        req.Proxy=null;req.AllowAutoRedirect=false;req.Credentials=null;req.UseDefaultCredentials=false;
        req.Method=tls?"HEAD":"GET";req.KeepAlive=false;req.ReadWriteTimeout=3000;req.Timeout=4500;
        req.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct)){
            limit.CancelAfter(4500);
            using(limit.Token.Register(req.Abort)){
                try {
                    using(var response=(HttpWebResponse)await req.GetResponseAsync()){
                        byte[] bytes=new byte[128];int total=0;
                        if(!tls)using(var stream=response.GetResponseStream()) {
                            while(total<bytes.Length) {
                                int got=await stream.ReadAsync(bytes,total,bytes.Length-total,limit.Token);
                                if(got==0)break;total+=got;
                            }
                        }
                        return HttpResult(tls,(int)response.StatusCode,Encoding.ASCII.GetString(bytes,0,total),watch.ElapsedMilliseconds);
                    }
                } catch(WebException ex) {
                    ct.ThrowIfCancellationRequested();
                    if(ex.Response!=null)using(var response=(HttpWebResponse)ex.Response)return HttpResult(tls,(int)response.StatusCode,"",watch.ElapsedMilliseconds);
                } catch(IOException) { } catch(OperationCanceledException) { }
            }
        }
        ct.ThrowIfCancellationRequested();
        string info=label+"    无法完成测试，请检查站点限制、出口或系统时间。";
        return new ProbeLine(info,info,true,"Proxy");
    }
#endif
}

// A fixed A-record diagnostic. No cache changes, arbitrary queries or response
// data are used for routing or connections. The connected socket pins the peer.
internal static class DnsCheck
{
    internal static byte[] Question(string host)
    {
        var id=new byte[2];using(var rng=System.Security.Cryptography.RandomNumberGenerator.Create())rng.GetBytes(id);
        var data=new List<byte>{id[0],id[1],1,0,0,1,0,0,0,0,0,0};
        foreach(string label in host.Split('.')){
            data.Add((byte)label.Length);data.AddRange(Encoding.ASCII.GetBytes(label));
        }
        data.AddRange(new byte[]{0,0,1,0,1});return data.ToArray();
    }
    private static int Word(byte[] data,int at){return data[at]*256+data[at+1];}
    internal static string Check(byte[] question,byte[] answer)
    {
        const string invalid="未核实的响应";
        if(answer==null || question.Length<17 || answer.Length<question.Length || Word(answer,0)!=Word(question,0) ||
           (answer[2]&0xf8)!=0x80 || Word(answer,4)!=1)return invalid;
        for(int k=12;k<question.Length;k++)if(answer[k]!=question[k])return invalid;
        if((answer[2]&2)!=0)return "UDP 响应截断，未测试 TCP";
        if((answer[3]&15)!=0)return "DNS 返回错误 "+(answer[3]&15);
        int end=question.Length;
        for(int i=0;i<Word(answer,6);i++){
            while(true) {
                if(end>=answer.Length)return invalid;
                int len=answer[end++];
                if(len==0)break;
                if((len&0xc0)==0xc0) {
                    if(end>=answer.Length || ((len&63)*256+answer[end])>=end-1)return invalid;
                    end++;break;
                }
                if(len>63)return invalid;
                end+=len;
            }
            if(end+10>answer.Length)return invalid;
            int size=Word(answer,end+8);
            if(end+10+size>answer.Length)return invalid;
            if(Word(answer,end)==1 && Word(answer,end+2)==1 && size==4)return "返回 A 记录";
            end+=10+size;
        }
        return "无 A 记录";
    }
}
