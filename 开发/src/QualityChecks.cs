using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

internal static class NetworkDeadline
{
    internal static async Task Wait(Task work,int milliseconds,CancellationToken ct)
    {
        using(var stop=CancellationTokenSource.CreateLinkedTokenSource(ct)){
            if(await Task.WhenAny(work,Task.Delay(milliseconds,stop.Token))!=work){
                ChangeEvidence.Observe(work);ct.ThrowIfCancellationRequested();
                throw new TimeoutException();
            }
            stop.Cancel();ct.ThrowIfCancellationRequested();await work;
        }
    }
}
internal sealed class LatencyStats
{
    internal int Count,Lost,Longest,Minimum,Maximum,P95;
    internal double Mean,Jitter;
    internal static LatencyStats From(IEnumerable<int> values)
    {
        var s=new LatencyStats();var valid=new List<int>();
        int run=0,last=-1,edges=0;double delta=0;
        foreach(int v in values){
            s.Count++;
            if(v<0){s.Lost++;s.Longest=Math.Max(s.Longest,++run);last=-1;continue;}
            run=0;
            if(last>=0){delta+=Math.Abs(v-last);edges++;}
            last=v;valid.Add(v);
        }
        if(valid.Count>0){
            valid.Sort();s.Minimum=valid.First();s.Maximum=valid.Last();s.Mean=valid.Average();
            s.P95=valid[(int)Math.Ceiling(valid.Count*0.95)-1];
        }
        s.Jitter=edges>0?delta/edges:Double.NaN;return s;
    }
    internal string Summary()
    {
        return (Count==Lost?"没有响应":String.Format("最低 / 平均 / 最高 {0} / {1:0.#} / {2} ms    P95 {3} ms    抖动 {4}",Minimum,Mean,Maximum,P95,
            Double.IsNaN(Jitter)?"样本不足":Jitter.ToString("0.#")+" ms"))+
            String.Format("    丢包 {0}/{1}（{2:0.#}%）    最长连续丢包 {3}",Lost,Count,100.0*Lost/Math.Max(1,Count),Longest);
    }
}
internal sealed class QualitySample
{
    internal long[] Counts;
    internal string Status,Protocols;
    internal bool Online;
    internal static QualitySample Capture(Guid id,bool demo)
    {
        if(demo)return new QualitySample{Counts=new long[]{1,2,0,0},Online=true,Status="已连接",Protocols="IPv4    可用地址 1，网关 1，DNS 2\r\nIPv6    可用地址 1，网关 1，DNS 1"};
#if NETWORK_DEMO
        throw new InvalidOperationException();
#else
        var card=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x=>x.Id.Trim('{','}').Equals(id.ToString("D"),StringComparison.OrdinalIgnoreCase));
        if(card==null)throw new InvalidOperationException("设备不在场。");
        var state=new QualitySample{Status=card.OperationalStatus.ToString(),Online=card.OperationalStatus==OperationalStatus.Up};
        try{
            var c=card.GetIPStatistics();
            state.Counts=new[]{c.IncomingPacketsWithErrors,c.OutgoingPacketsWithErrors,c.IncomingPacketsDiscarded,c.OutgoingPacketsDiscarded};
        }catch(NetworkInformationException){ }
        try{
            var p=card.GetIPProperties();
            state.Protocols=String.Join("\r\n",new[]{AddressFamily.InterNetwork,AddressFamily.InterNetworkV6}.Select(f=>
                (f==AddressFamily.InterNetwork?"IPv4":"IPv6")+"    可用地址 "+
                p.UnicastAddresses.Count(x=>x.Address.AddressFamily==f && !x.Address.IsIPv6LinkLocal && !IPAddress.IsLoopback(x.Address) &&
                    !x.Address.ToString().StartsWith("169.254.") && x.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred)+
                "，网关 "+p.GatewayAddresses.Count(g=>g.Address.AddressFamily==f)+"，DNS "+p.DnsAddresses.Count(x=>x.AddressFamily==f)));
        }catch(NetworkInformationException){state.Protocols="双栈信息不可用";}
        return state;
#endif
    }
    internal string Describe(QualitySample previous)
    {
        var line=new List<string>{Status,Protocols};
        if(Counts==null)line.Add("网卡不支持读取收发错误计数。");
        else {
            string[] labels={"接收错误","发送错误","接收丢弃","发送丢弃"};
            var counts=new List<string>();
            for(int i=0;i<4;i++){
                string change="";
                if(previous!=null && previous.Counts!=null){
                    long delta=Counts[i]-previous.Counts[i];change=delta<0?"（计数已重置）":"（+"+delta+"）";
                }
                counts.Add(labels[i]+" "+Counts[i]+change);
            }
            line.Add(String.Join("    ",counts));
            if(previous!=null && previous.Counts!=null && Counts.Where((x,i)=>x>previous.Counts[i]).Any())
                line.Add("需检查    本轮错误或丢弃计数上升，请先检查链路、无线干扰和驱动。");
        }
        return String.Join("\r\n",line);
    }
}
internal static class QualityMeasure
{
    internal const string Host="www.microsoft.com";
    internal static async Task<string> Packets(IPAddress address,int count,CancellationToken ct)
    {
        var times=new List<int>();
        for(int i=0;i<count;i++){
            ct.ThrowIfCancellationRequested();int delay=await LinkSample.Latency(address,false);times.Add(delay);
            if(i<count-1)await Task.Delay(160,ct);
        }
        return LatencyStats.From(times).Summary();
    }
    internal static async Task<string> Mtu(Func<int,Task<IPStatus>> send,CancellationToken ct)
    {
        // Wait for explicit PacketTooBig. A timeout alone cannot establish a path MTU.
        int lo=575,hi=1501;
        for(int i=0;i<13 && hi-lo>1;i++){
            ct.ThrowIfCancellationRequested();
            int n=i==0?1500:(lo+hi)/2;
            var reply=await send(n-28);
            if(reply==IPStatus.Success)lo=n;
            else if(reply==IPStatus.PacketTooBig)hi=n;
            else return "未确定（"+reply+"），超时不代表 MTU 过大。";
        }
        return lo==1500?"至少 1500 字节":lo<576?"低于本次范围或不可达":"约 "+lo+" 字节（IPv4，含 28 字节 IP 和 ICMP 头）";
    }
#if !NETWORK_DEMO
    internal static async Task<string> Handshake(IPAddress ip,CancellationToken ct)
    {
        using(var tcp=new TcpClient(ip.AddressFamily)){
            var timer=Stopwatch.StartNew();
            await NetworkDeadline.Wait(tcp.ConnectAsync(ip,443),2600,ct);
            string result="TCP "+timer.ElapsedMilliseconds+" ms";
            using(var tls=new SslStream(tcp.GetStream(),false)){
                timer.Restart();
                try{
                    await NetworkDeadline.Wait(tls.AuthenticateAsClientAsync(Host),3200,ct);
                    return result+"    TLS "+timer.ElapsedMilliseconds+" ms（"+tls.SslProtocol+"）";
                }catch(OperationCanceledException){throw;}
                catch(Exception){return result+"    TLS 未完成，请核对证书、系统时间和中间代理。";}
            }
        }
    }
    internal static async Task<string> ProbeMtu(IPAddress ip,CancellationToken ct)
    {
        using(var ping=new Ping()){
            return await Mtu(async bytes=>{
                var answer=await ping.SendPingAsync(ip,950,new byte[bytes],new PingOptions(128,true));
                return answer.Status;
            },ct);
        }
    }
#endif
}

internal sealed partial class CenterForm
{
    private readonly Dictionary<Guid,QualitySample> qualityHistory=new Dictionary<Guid,QualitySample>();
    private readonly Dictionary<string,int> issueHistory=new Dictionary<string,int>();
    private TextBlock qualityProgress;
    private void QualityTools()
    {
        Pair(Field("Scope","检查方式","local","local=仅本机统计|web=双栈联网测量|mtu=双栈测量及 IPv4 路径 MTU"),
            Field("Rounds","每个协议的 Ping 次数","8","4=4 次|8=8 次|16=16 次|32=32 次"));
        fields.Children.Add(Caption("联网时解析 "+QualityMeasure.Host+"，按 IPv4、IPv6 分别进行 Ping、TCP 443 和 TLS 握手，校验证书，使用系统选路。MTU 试验仅测 IPv4 的 576–1500 字节。"));
        qualityProgress=Caption("累计计数以驱动提供的数据为准。再次测量时会标出与上次相比的增量。");
        fields.Children.Add(qualityProgress);
        ProbeTable();
        MoreTools.Children.Add(Line(Tool("Report","导出脱敏报告",SaveReport),
            Tool("Details","打开分层诊断",()=>sections.SelectedIndex=Array.IndexOf(kinds,"Diagnose"))));
        ButtonText("Read","测量质量");
    }
    private static async Task<string> SeparateProbe(string label,Func<Task<string>> start,CancellationToken ct)
    {
        try{ct.ThrowIfCancellationRequested();return label+"    "+await start();}
        catch(OperationCanceledException){throw;}
        catch(TimeoutException){return label+"    超时";}
        catch(Exception){return label+"    未完成，请检查网络或系统支持。";}
    }
    private async Task CheckQuality(CenterRequest req)
    {
        using(var source=new CancellationTokenSource()){
            probeStop=source;var ct=source.Token;
            var id=Guid.Parse(req.Id);
            diagnosticReport="";Detail("");ResetProbes();
            var parts=new List<string>();
            Action<string> step=s=>{
                ct.ThrowIfCancellationRequested();parts.Add(s);Detail(String.Join("\r\n\r\n",parts));
                ProbeItem(ProbeLayer(s),s.Contains("需检查") || s.Contains("失败") || s.Contains("超时") || s.Contains("不可用")?"需核实":"信息",s);
            };
            try{
                qualityProgress.Text="正在核对网卡状态…";
                QualitySample current=null,prior;qualityHistory.TryGetValue(id,out prior);
                try{
                    current=await Task.Run(()=>QualitySample.Capture(id,demo),ct);
                    step(current.Describe(prior));
                    if(!current.Online)parts.Insert(0,"优先检查    设备未连接，请先核实网线、无线关联或虚拟接口状态。");
                }catch(OperationCanceledException){throw;}
                catch(Exception){step("选定网卡的本机计数不可用，请刷新设备列表。");}
                if(req.Fields["Scope"]!="local"){
                    int n=Int32.Parse(req.Fields["Rounds"]);
                    var tasks=new List<Task<string>>();
                    if(demo){
                        tasks.Add(Task.FromResult("系统 DNS    12 ms"));
                        foreach(var label in new[]{"IPv4","IPv6"}){
                            tasks.Add(Task.FromResult(label+"    "+LatencyStats.From(Enumerable.Range(0,n).Select(i=>10+i%5)).Summary()));
                            tasks.Add(Task.FromResult(label+"    TCP 22 ms    TLS 33 ms"));
                        }
                        if(req.Fields["Scope"]=="mtu")tasks.Add(Task.FromResult("路径 MTU    至少 1500 字节"));
                    }
#if !NETWORK_DEMO
                    else{
                        qualityProgress.Text="正在解析测试站点…";
                        var timer=Stopwatch.StartNew();
                        IPAddress[] addresses=new IPAddress[0];
                        try{
                            var dns=Dns.GetHostAddressesAsync(QualityMeasure.Host);
                            await NetworkDeadline.Wait(dns,3000,ct);addresses=await dns;
                            step("系统 DNS    "+timer.ElapsedMilliseconds+" ms（可能命中缓存）");
                        }catch(OperationCanceledException){throw;}
                        catch(Exception){step("系统 DNS    未能解析测试域名，检查 DNS 或网络认证。");}
                        foreach(var family in new[]{AddressFamily.InterNetwork,AddressFamily.InterNetworkV6}){
                            var address=addresses.FirstOrDefault(x=>x.AddressFamily==family);
                            string f=family==AddressFamily.InterNetwork?"IPv4":"IPv6";
                            if(address==null){step(f+"    未取得此协议的目标地址，未发起测试。");continue;}
                            var route=ExitRow.Actual(address,null,false);
                            step(f+"    "+(route==null?"没有可验证的出口":route.Index.ToString()==req.Index?"通过所选网卡":"由另一张网卡出口发出，结果仅代表系统路径"));
                            if(route==null)continue;
                            tasks.Add(Task.Run(()=>SeparateProbe(f+" Ping",()=>QualityMeasure.Packets(address,n,ct),ct),ct));
                            tasks.Add(Task.Run(()=>SeparateProbe(f,()=>QualityMeasure.Handshake(address,ct),ct),ct));
                            if(req.Fields["Scope"]=="mtu" && family==AddressFamily.InterNetwork)
                                tasks.Add(Task.Run(()=>SeparateProbe("IPv4 路径 MTU",()=>QualityMeasure.ProbeMtu(address,ct),ct),ct));
                        }
                    }
#endif
                    int total=tasks.Count;
                    while(tasks.Count>0){
                        qualityProgress.Text="联网测试已完成 "+(total-tasks.Count)+" / "+total;
                        var done=await Task.WhenAny(tasks);tasks.Remove(done);step(await done);
                    }
                    step("提示    Ping 没有响应时请对照 TCP 和 TLS。只有 TCP 成功而 TLS 失败时，请优先检查时间和代理证书。");
                }
                ct.ThrowIfCancellationRequested();
                if(current!=null)qualityHistory[id]=current;
                string result=String.Join("\r\n\r\n",parts);
                Detail(result);C<DataGrid>("_ProbeTable").BringIntoView();
                diagnosticReport="网管 · "+ReleaseIdentity.Label+"    网络质量（脱敏）\r\n"+(demo?"演示数据\r\n":"")+result;
                qualityProgress.Text="测量已完成。P95 按最邻近的上界样本计算，抖动按连续响应时间之差的绝对值取平均。";
                Note(req.Fields["Scope"]=="local"?"本机统计已完成，没有发送探测。":"已完成可用项目，未完成的项目请单独核实。");
            }finally{source.Cancel();probeStop=null;}
        }
    }
    private async Task<string> DiagnosticCounters(Guid card)
    {
        try{
            var value=await Task.Run(()=>QualitySample.Capture(card,demo));
            QualitySample old;qualityHistory.TryGetValue(card,out old);
            qualityHistory[card]=value;return value.Describe(old);
        }catch(Exception){return "网卡统计暂不可用。";}
    }
    private static string RepairPriority(ICollection<string> keys)
    {
        var names=new[]{"Device","Address","Route","Stack","Proxy"};
        var hints=new[]{"确认网卡和物理连接","检查地址冲突或 DHCP","核对默认网关、VPN 和出口","核对 DNS 服务器","检查代理与本地监听"};
        return String.Join(" → ",Enumerable.Range(0,names.Length).Where(i=>keys.Contains(names[i])).Select(i=>hints[i]));
    }
}
