using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal static class DnsPacket
{
    internal static readonly Dictionary<string,int> Types=new Dictionary<string,int>{{"A",1},{"AAAA",28},{"CNAME",5},{"MX",15},{"TXT",16},{"PTR",12},{"NS",2},{"SOA",6},{"SRV",33},{"CAA",257}};
    internal static string Domain(string input)
    {
        string normalized=input.Trim().TrimEnd('.');
        if(normalized.Length<1 || normalized.Length>253)throw new ArgumentException("请填写一个完整域名。");
        var labels=normalized.Split('.').Select(x=>x.All(c=>c<=127)?x:new IdnMapping().GetAscii(x)).ToArray();
        if(labels.Length<2 || labels.Any(l=>!Regex.IsMatch(l,@"\A[A-Za-z0-9_](?:[A-Za-z0-9_\-]{0,61}[A-Za-z0-9_])?\z")) ||
            String.Join(".",labels).Length>253)throw new ArgumentException("域名格式不正确，请不要填写网址或端口。");
        return String.Join(".",labels).ToLowerInvariant();
    }
    internal static byte[] Query(string host,string type)
    {
        byte[] data=DnsCheck.Question(Domain(host));int code=Types[type];data[data.Length-4]=(byte)(code>>8);data[data.Length-3]=(byte)code;return data;
    }
    private static void Need(bool valid)
    {
        if(!valid)throw new InvalidDataException("响应无效");
    }
    private static int Word(byte[] data,int p)
    {
        Need(p>=0 && p+2<=data.Length);return data[p]*256+data[p+1];
    }
    private static string Name(byte[] data,ref int position)
    {
        int p=position,end=-1,size=0;
        var parts=new List<string>();
        for(int hop=0;hop<128;hop++){
            Need(p>=12 && p<data.Length);
            int length=data[p++];
            if(length==0){position=end<0?p:end;return String.Join(".",parts).ToLowerInvariant();}
            if((length&192)==192){
                Need(p<data.Length);int target=((length&63)<<8)|data[p++];
                Need(target>=12 && target<p-2);if(end<0)end=p;p=target;continue;
            }
            size+=length+1;
            Need(length<=63 && size<=254 && p+length<=data.Length);
            for(int i=p;i<p+length;i++)Need(data[i]>32 && data[i]<127 && data[i]!=46);
            parts.Add(Encoding.ASCII.GetString(data,p,length));p+=length;
        }
        throw new InvalidDataException("名称过长");
    }
    private static uint Dword(byte[] data,int p){return ((uint)Word(data,p)<<16)+(uint)Word(data,p+2);}
    private sealed class Resource
    {
        internal string Owner,Value;
        internal int Type;
        internal uint Ttl;
    }
    private static string SafeText(string value){ return Regex.Replace(value,@"[\p{Cc}\p{Cf}]"," "); }
    private static string ReadValue(byte[] data,int kind,int p,int end)
    {
        int size=end-p;
        if(kind==1 || kind==28) {
            Need(size==(kind==1?4:16));var bytes=new byte[size];
            Buffer.BlockCopy(data,p,bytes,0,size);return new IPAddress(bytes).ToString();
        }
        if(kind==16) {
            Need(size>0);
            var text=new StringBuilder();
            while(p<end) {
                int n=data[p++];Need(p+n<=end);
                text.Append(Encoding.UTF8.GetString(data,p,n));p+=n;
            }
            return SafeText(text.ToString());
        }
        if(kind==257) {
            Need(size>=3);
            int flags=data[p++],n=data[p++];Need(n>0 && p+n<=end);
            var tag=Encoding.ASCII.GetString(data,p,n);p+=n;
            Need(Regex.IsMatch(tag,@"\A[0-9a-zA-Z]+\z"));
            return flags+" "+tag+" "+SafeText(Encoding.UTF8.GetString(data,p,end-p));
        }
        string prefix="";
        if(kind==15 || kind==33){
            int parts=kind==15?1:3;
            Need(size>2*parts);
            for(int k=0;k<parts;k++){prefix+=Word(data,p)+" ";p+=2;}
        }
        string value=Name(data,ref p);if(value=="")value=".";
        if(kind==6){
            value+=" "+Name(data,ref p);Need(end-p==20);
            for(int k=0;k<5;k++){value+=" "+Dword(data,p);p+=4;}
        }
        Need(p==end);return prefix+value;
    }
    internal static string Parse(byte[] question,byte[] data,out bool truncated)
    {
        var answer=Decode(question,data);truncated=answer.Truncated;return answer.Text;
    }
    internal static DnsAnswer Decode(byte[] question,byte[] data)
    {
        Need(data.Length>=12 && data.Length<=65535 && Word(data,0)==Word(question,0) && (data[2]&0xf8)==0x80 && Word(data,4)==1);
        int p=12,q=12;var host=Name(question,ref q);int type=Word(question,q);
        Need(Name(data,ref p)==host && Word(data,p)==type && Word(data,p+2)==1);p+=4;
        var reply=new DnsAnswer{Truncated=(data[2]&2)!=0,Code=data[3]&15};
        if(reply.Truncated)return reply;
        int count=Word(data,6);Need(count<=512);
        var records=new List<Resource>();
        for(int i=0;i<count;i++){
            string owner=Name(data,ref p);
            int kind=Word(data,p),cls=Word(data,p+2),size=Word(data,p+8);
            uint ttl=Dword(data,p+4);p+=10;
            int end=p+size;Need(end<=data.Length);
            if(cls==1 && (kind==type || kind==5))
                records.Add(new Resource{Owner=owner,Type=kind,Ttl=ttl,Value=ReadValue(data,kind,p,end)});
            p=end;
        }
        var visited=new HashSet<string>();
        for(;;){
            Need(visited.Add(host) && visited.Count<=32);
            var selected=records.Where(x=>x.Owner==host && x.Type==type).ToArray();
            var aliases=records.Where(x=>x.Owner==host && x.Type==5).ToArray();
            if(aliases.Length>0){
                Need(aliases.All(x=>x.Value==aliases[0].Value) && (type==5 || selected.Length==0));
                reply.Aliases.Add(aliases[0].Value);
                reply.Ttl=Math.Min(reply.Ttl,aliases.Min(x=>x.Ttl));
                if(type!=5){host=aliases[0].Value;continue;}
            }
            foreach(var r in selected){
                reply.Answers.Add(type==5?"CNAME "+r.Value:r.Value);
                reply.Ttl=Math.Min(reply.Ttl,r.Ttl);
            }
            break;
        }
        return reply;
    }
    internal static IPAddress[] ResolverAddresses(IEnumerable<IPAddress> endpoints)
    {
        // Respect Windows' first choice, then try the other family before further addresses.
        var addresses=endpoints.Distinct().ToList();
        if(addresses.Count>2){
            int at=addresses.FindIndex(ip=>ip.AddressFamily!=addresses[0].AddressFamily);
            if(at>1){var second=addresses[at];addresses.RemoveAt(at);addresses.Insert(1,second);}
        }
        return addresses.ToArray();
    }
#if !NETWORK_DEMO
    private static async Task<byte[]> Exact(Stream stream,int length,CancellationToken ct)
    {
        var buffer=new byte[length];int pos=0;
        while(pos<length){
            ct.ThrowIfCancellationRequested();
            int n=await stream.ReadAsync(buffer,pos,length-pos,ct);
            if(n==0)throw new EndOfStreamException();pos+=n;
        }
        return buffer;
    }
    private static async Task<byte[]> Framed(Stream stream,byte[] query,CancellationToken ct)
    {
        var send=new byte[query.Length+2];send[0]=(byte)(query.Length>>8);send[1]=(byte)query.Length;
        Buffer.BlockCopy(query,0,send,2,query.Length);
        await stream.WriteAsync(send,0,send.Length,ct);
        var size=await Exact(stream,2,ct);return await Exact(stream,Word(size,0),ct);
    }
    private static int Remaining(Stopwatch timer,int budget)
    {
        int left=budget-(int)timer.ElapsedMilliseconds;
        if(left<=0)throw new TimeoutException();
        return left;
    }
    private static async Task<TcpClient> ConnectResolver(IPAddress[] addresses,int port,Stopwatch timer,int budget,CancellationToken ct)
    {
        for(int i=0;i<addresses.Length;i++){
            ct.ThrowIfCancellationRequested();
            bool last=i==addresses.Length-1;
            int remaining=Remaining(timer,budget);
            TcpClient client=null;
            bool connected=false;
            try{
                var ip=addresses[i];
                client=new TcpClient(ip.AddressFamily);
                await NetworkDeadline.Wait(client.ConnectAsync(ip,port),last?remaining:Math.Min(1000,remaining),ct);
                connected=true;
                return client;
            }catch(SocketException){if(last)throw;}
            catch(TimeoutException){if(last)throw;}
            finally{if(!connected && client!=null)client.Close();}
        }
        throw new SocketException((int)SocketError.HostNotFound);
    }
    private static async Task<byte[]> StreamQuery(TcpClient client,string tlsName,byte[] query,CancellationToken ct)
    {
        using(var s=client.GetStream()){
            if(tlsName==null)return await Framed(s,query,ct);
            using(var tls=new System.Net.Security.SslStream(s,false)){
                await tls.AuthenticateAsClientAsync(tlsName,null,System.Security.Authentication.SslProtocols.None,true);
                return await Framed(tls,query,ct);
            }
        }
    }
    private static async Task<byte[]> PostMessage(HttpWebRequest http,byte[] query,CancellationToken ct)
    {
        http.Method="POST";http.Accept=http.ContentType="application/dns-message";
        http.AllowAutoRedirect=false;http.Proxy=null;http.UseDefaultCredentials=false;
        http.ContentLength=query.Length;
        using(var s=await http.GetRequestStreamAsync())await s.WriteAsync(query,0,query.Length,ct);
        using(var response=(HttpWebResponse)await http.GetResponseAsync()){
            Need(response.StatusCode==HttpStatusCode.OK && response.ContentLength<=65535 &&
                (response.ContentType??"").Split(';')[0].Trim().Equals("application/dns-message",StringComparison.OrdinalIgnoreCase));
            using(var s=response.GetResponseStream())
            using(var ms=new MemoryStream()){
                var chunk=new byte[4096];int n;
                while((n=await s.ReadAsync(chunk,0,chunk.Length,ct))>0){
                    Need(ms.Length+n<=65535);ms.Write(chunk,0,n);
                }
                return ms.ToArray();
            }
        }
    }
    internal static async Task<DnsAnswer> SendQuery(IPEndPoint server,string transport,string secureHost,byte[] query,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(transport=="UDP"){
            using(var udp=new UdpClient(server.AddressFamily)){
                udp.Connect(server);
                await NetworkDeadline.Wait(udp.SendAsync(query,query.Length),600,ct);
                var receive=udp.ReceiveAsync();await NetworkDeadline.Wait(receive,1550,ct);
                var response=await receive;
                var reply=Decode(query,response.Buffer);
                if(!reply.Truncated)return reply;
            }
        }
        byte[] data;
        if(transport=="DoH"){
            var request=WebRequest.CreateHttp(secureHost);
            try{
                var task=PostMessage(request,query,ct);
                await NetworkDeadline.Wait(task,4400,ct);data=await task;
            }finally{request.Abort();}
        }else{
            int budget=transport=="DoT"?4400:2350;
            var timer=Stopwatch.StartNew();
            IPAddress[] addresses;
            if(server!=null)addresses=new[]{server.Address};
            else{
                if(transport!="DoT" || String.IsNullOrEmpty(secureHost))throw new ArgumentException("缺少加密服务器名。");
                var lookup=Dns.GetHostAddressesAsync(secureHost);
                await NetworkDeadline.Wait(lookup,budget,ct);
                addresses=ResolverAddresses(await lookup);
            }
            using(var tcp=await ConnectResolver(addresses,server==null?853:server.Port,timer,budget,ct)){
                // Fallback is limited to establishing TCP. A certificate failure never triggers a plaintext retry.
                ct.ThrowIfCancellationRequested();
                int remaining=Remaining(timer,budget);
                var task=StreamQuery(tcp,transport=="DoT"?secureHost:null,query,ct);
                await NetworkDeadline.Wait(task,remaining,ct);data=await task;
            }
        }
        var result=Decode(query,data);Need(!result.Truncated);return result;
    }
    internal static async Task<string> Exchange(IPEndPoint server,byte[] query,CancellationToken ct)
    {
        return (await SendQuery(server,"UDP",null,query,ct)).Text;
    }
#endif
}

internal sealed class DnsAnswer
{
    internal bool Truncated;
    internal int Code;
    internal uint Ttl=UInt32.MaxValue;
    internal readonly SortedSet<string> Answers=new SortedSet<string>(StringComparer.Ordinal);
    internal readonly List<string> Aliases=new List<string>();
    internal bool Useful {get{return !Truncated && Code==0 && Answers.Count>0;}}
    internal string State {get{
        if(Truncated)return "响应截断";
        switch(Code){
            case 0:return Useful?"NOERROR":"未返回所选记录";
            case 2:return "SERVFAIL";
            case 3:return "NXDOMAIN";
            case 5:return "REFUSED";
            default:return "RCODE "+Code;
        }
    }}
    internal string Text {get{
        var lines=Aliases.Select(x=>"CNAME "+x);
        return String.Join(" · ",lines.Concat(Useful?(IEnumerable<string>)Answers:new[]{State}).Distinct());
    }}
    internal string Detail {get{return State+"  ·  RCODE "+Code+(Ttl==UInt32.MaxValue?"":"  ·  TTL "+Ttl+" s")+"    "+Text;}}
}

internal sealed class DnsResult
{
    internal IPAddress Server;
    internal readonly List<int> Times=new List<int>();
    internal readonly List<DnsAnswer> Replies=new List<DnsAnswer>();
    internal string Protocol="UDP",SecureHost="";
    internal string Endpoint {get{return Server==null?SecureHost:Server.ToString();}}
    internal string Error="";
    internal LatencyStats Stats {get{return LatencyStats.From(Times);}}
    internal int Variants {get{return Replies.Select(x=>x.State+" "+x.Text).Distinct().Count();}}
    internal int Useful {get{return Replies.Count(x=>x.Useful);}}
    internal static IPAddress[] Servers(string list)
    {
        var ips=new List<IPAddress>();
        foreach(string v in list.Split(new[]{',','，',';',' ','\n','\r'},StringSplitOptions.RemoveEmptyEntries)){
            IPAddress ip;
            if(!IPAddress.TryParse(v,out ip) || ip.IsIPv6Multicast || ip.IsIPv6LinkLocal && ip.ScopeId==0 || ip.Equals(IPAddress.IPv6Any) ||
                ip.Equals(IPAddress.Any) || ip.AddressFamily==AddressFamily.InterNetwork && (v!=ip.ToString() || ip.GetAddressBytes()[0]>=224))
                throw new ArgumentException("服务器请填有效的单播 IP 地址，IPv6 链路本地需指定接口号。");
            if(!ips.Contains(ip))ips.Add(ip);
        }
        if(ips.Count==0 || ips.Count>12)throw new ArgumentException("请指定 1 至 12 台 DNS 服务器。");
        return ips.ToArray();
    }
    internal static async Task<DnsResult> Test(IPAddress ip,string host,string type,int count,SemaphoreSlim queue,bool demo,CancellationToken ct,string protocol="UDP",string secureHost="")
    {
        var r=new DnsResult{Server=ip,Protocol=protocol,SecureHost=secureHost};
#if !NETWORK_DEMO
        var endpoint=ip==null?null:new IPEndPoint(ip,53);
#endif
        for(int i=0;i<count;i++){
            await queue.WaitAsync(ct);
            try {
                if(demo){
                    await Task.Delay(15,ct);
                    var example=new DnsAnswer{Ttl=120};example.Answers.Add(type=="AAAA"?"2001:db8::8":type=="A"?"192.0.2.8":type+" example.org");
                    r.Times.Add(12+i);r.Replies.Add(example);
                    continue;
                }
#if !NETWORK_DEMO
                var question=DnsPacket.Query(host,type);
                var timer=Stopwatch.StartNew();
                var text=await DnsPacket.SendQuery(endpoint,protocol,secureHost,question,ct);
                r.Times.Add((int)timer.ElapsedMilliseconds);r.Replies.Add(text);
#endif
            }catch(OperationCanceledException){throw;}
            catch(Exception e){
                r.Times.Add(-1);
                r.Error=e is InvalidDataException?e.Message:e is TimeoutException?"超时":"无法连接或响应不完整";
            }finally{queue.Release();}
        }
        return r;
    }
    internal static IEnumerable<DnsResult> Ranked(IEnumerable<DnsResult> results)
    {
        return results.OrderByDescending(x=>x.Useful).ThenBy(x=>x.Stats.Lost).ThenBy(x=>x.Stats.P95).ThenBy(x=>x.Stats.Mean);
    }
    internal static string Rank(IEnumerable<DnsResult> results)
    {
        var items=Ranked(results).ToArray();
        var text=new List<string>();int n=0;
        foreach(var item in items){
            var lines=String.Join("\r\n  ",item.Replies.Select(x=>x.Detail).Distinct());
            if(lines.Length>8192)lines=lines.Substring(0,8192)+"…（显示已截断）";
            text.Add(++n+".    "+item.Endpoint+"    ·    "+item.Protocol+
                "    有效答案 "+item.Useful+"/"+item.Times.Count+"    "+item.Variants+" 种结果\r\n"+item.Stats.Summary()+
                (item.Error==""?"":"    "+item.Error)+(lines==""?"":"\r\n  "+lines));
        }
        if(items.Length>1)text.Insert(0,items.Any(x=>x.Replies.Count==0)?"存在未响应的服务器，无法完整比较。":
            items.SelectMany(x=>x.Replies).Select(x=>x.State+" "+x.Text).Distinct().Count()==1?"各服务器答案一致。":"答案存在差异，CDN、缓存或网络策略均可能造成差异。");
        return String.Join("\r\n\r\n",text);
    }
}

internal sealed partial class CenterForm
{
    private CenterItem[] cacheRows=new CenterItem[0];
    private void DnsTools()
    {
        Pair(Field("Host","查询域名","www.microsoft.com"),Field("Record","记录类型","A","A=A|AAAA=AAAA|CNAME=CNAME|MX=MX|TXT=TXT|PTR=PTR|NS=NS|SOA=SOA|SRV=SRV|CAA=CAA"));
        fields.Children.Add(Field("Servers","DNS 服务器 · 可混合 IPv4 和 IPv6","",null,"最多 12 台，用逗号分隔。明文 UDP 53，截断后重试 TCP 53。VPN 或系统策略可能过滤或转发查询。"));
        fields.Children.Add(Line(Tool("ReadResolvers","填入本卡 DNS",LocalResolvers),
            Tool("PublicResolvers","填入公共 DNS 示例",()=>Set("Servers","223.5.5.5, 119.29.29.29, 1.1.1.1, 2606:4700:4700::1111"))));
        fields.Children.Add(Field("Transport","查询协议","UDP","UDP=UDP · 截断后改用 TCP|TCP=TCP|DoH=DoH · HTTPS|DoT=DoT · TLS|all=对比 UDP / TCP / DoH / DoT"));
        fields.Children.Add(Field("DoH","DoH 服务地址","",null,"HTTPS 完整路径。使用系统解析服务域名，直连并核验证书。"));
        fields.Children.Add(Field("DoT","DoT 服务器名","",null,"用于系统解析和证书核对，不含协议和端口。使用 TCP 853。"));
        C<ComboBox>("Transport").SelectionChanged+=delegate{DnsFields();};DnsFields();
        Pair(Field("Rounds","测试轮数","3","1=单次查询|3=3 轮|5=5 轮|10=10 轮|30=30 轮|60=60 轮"),Field("Family","服务器地址","all","all=双栈|4=只测 IPv4|6=只测 IPv6"));
        var panel=new StackPanel();
        panel.Children.Add(Caption("使用上方列表与协议选择，每个协议最多 4 台。没有填写的协议保持不变。方案保存在「IP 与方案」的 DNS 分类。"));
        panel.Children.Add(Line(Tool("StoreResolvers","单独保存 DNS 方案",()=>UseResolvers(true)),Tool("ApplyResolvers","预览应用到本卡",()=>UseResolvers(false))));
        var editor=Fold("仅配置 DNS · 保留地址与网关",panel);inputs["_DnsEditor"]=editor;
        DnsGrid();
        MoreTools.Children.Add(editor);
        var saved=new StackPanel();
        saved.Children.Add(Field("_DnsFavorites","服务器收藏（仅当前账户）","",""));
        saved.Children.Add(Line(Tool("FavoriteDns","收藏当前服务器",SaveDnsFavorite),Tool("LoadDnsFavorite","填入收藏",LoadDnsFavorite),Tool("RemoveDnsFavorite","移除收藏",RemoveDnsFavorite)));
        var folder=Fold("DNS 服务器收藏夹",saved);inputs["_Favorites"]=folder;MoreTools.Children.Add(folder);
        RefreshFavorites();
        ButtonText("Read","查询与测速");
    }
    private void DnsFields()
    {
        var t=Get("Transport");
        Toggle("DoH",t=="DoH" || t=="all");Toggle("DoT",t=="DoT" || t=="all");
        Toggle("Servers",t!="DoH" && t!="DoT");Toggle("Family",t!="DoH" && t!="DoT");
        foreach(string key in new[]{"_ReadResolvers","_PublicResolvers","_DnsEditor"})
            if(inputs.ContainsKey(key))inputs[key].Visibility=t=="DoH" || t=="DoT"?Visibility.Collapsed:Visibility.Visible;
    }
    private readonly List<string[]> resolverSets=new List<string[]>();
    private void RefreshFavorites()
    {
        var values=StudioSettings.GetList("Dns",demo);
        resolverSets.Clear();
        var box=C<ComboBox>("_DnsFavorites");box.Items.Clear();
        for(int i=0;i+3<values.Length && resolverSets.Count<8;i+=4){
            var set=values.Skip(i).Take(4).ToArray();
            if(!new[]{"UDP","TCP","all","DoH","DoT"}.Contains(set[0]))continue;
            var title=(set[0]=="all"?"多协议":set[0])+"  ·  "+String.Join("  /  ",set.Skip(1).Where(x=>x!=""));
            box.Items.Add(new Option(resolverSets.Count.ToString(),title));resolverSets.Add(set);
        }
        box.SelectedIndex=resolverSets.Count==0?-1:0;
        inputs["_RemoveDnsFavorite"].IsEnabled=inputs["_LoadDnsFavorite"].IsEnabled=resolverSets.Count>0;
    }
    private void SaveDnsFavorite()
    {
        var jobs=DnsJobs(Make("Read"));RefreshFavorites();
        var chosen=new[]{Get("Transport"),String.Join(", ",jobs.Where(x=>x.Address!=null).Select(x=>x.Address.ToString()).Distinct()),
            jobs.Where(x=>x.Protocol=="DoH").Select(x=>x.Host).FirstOrDefault()??"",
            jobs.Where(x=>x.Protocol=="DoT").Select(x=>x.Host).FirstOrDefault()??""};
        var sets=new[]{chosen}.Concat(resolverSets.Where(x=>!x.SequenceEqual(chosen))).ToList();
        if(sets.Count>8){
            Note("收藏夹已满，最多保留 8 组。请先移除一组收藏。",true);return;
        }
        StudioSettings.SetList("Dns",sets.SelectMany(x=>x).ToArray(),demo);RefreshFavorites();
        Note("已收藏本次启用的服务器，未保存查询域名。");
    }
    private void RemoveDnsFavorite()
    {
        var choices=C<ComboBox>("_DnsFavorites");int selected=choices.SelectedIndex;
        if(selected<0 || selected>=resolverSets.Count)return;
        if(OfflineFont.Show(DialogOwner,"仅移除本地收藏，系统 DNS 不变。\r\n"+choices.SelectedItem,
            "移除 DNS 收藏",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        var current=StudioSettings.GetList("Dns",demo);
        if(!current.SequenceEqual(resolverSets.SelectMany(x=>x))){RefreshFavorites();Note("收藏夹已变化，请重新选择。",true);return;}
        StudioSettings.SetList("Dns",resolverSets.Where((x,i)=>i!=selected).SelectMany(x=>x).ToArray(),demo);
        RefreshFavorites();Note("已移除所选收藏。");
    }
    private void LoadDnsFavorite()
    {
        int i=C<ComboBox>("_DnsFavorites").SelectedIndex;
        if(i<0 || i>=resolverSets.Count)throw new InvalidOperationException("请先选择收藏。");
        var values=resolverSets[i];
        Set("Transport",values[0]);Set("Servers",values[1]);Set("DoH",values[2]);Set("DoT",values[3]);Set("Family","all");DnsFields();
        Note("已填入收藏。点击查询与测速后才会发送请求。");
    }
    private void LocalResolvers()
    {
        if(Selected==null){Note("请先选择网卡。",true);return;}
        Current=Send(new CenterRequest("Read","LocalResolvers",Selected));
    }
    private static string ReadResolvers(Guid id)
    {
#if NETWORK_DEMO
        return "192.0.2.53, 2001:db8::53";
#else
        var card=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.Id.Trim('{','}').Equals(id.ToString(),StringComparison.OrdinalIgnoreCase));
        if(card==null)throw new InvalidOperationException("找不到当前网卡。");
        return String.Join(", ",card.GetIPProperties().DnsAddresses);
#endif
    }
    private static IPAddress[] ChosenServers(CenterRequest req)
    {
        string family=req.Fields["Family"];
        var ips=DnsResult.Servers(req.Fields["Servers"]).Where(ip=>family=="all" || (ip.AddressFamily==AddressFamily.InterNetwork?"4":"6")==family).ToArray();
        if(ips.Length==0)throw new ArgumentException("没有匹配所选协议的服务器。");
        return ips;
    }
    private void UseResolvers(bool save)
    {
        var request=new CenterRequest(save?"Save":"Preview",save?"Profiles":"Address",Selected){Group="DNS",Rank="100"};
        foreach(var group in ChosenServers(Make("Read")).GroupBy(x=>x.AddressFamily)){
            if(group.Count()>4 || group.Any(ip=>ip.ToString().Contains("%")))throw new ArgumentException("应用时每个协议最多 4 台，不能含接口作用域。");
            request.Fields[group.Key==AddressFamily.InterNetwork?"Dns4":"Dns6"]=String.Join(",",group);
        }
        if(!save){
            if(Selected==null)throw new ArgumentException("请先选择要应用的网卡。");
            Current=Send(request);return;
        }
        review=request;plan=null;
        ShowSheet("另存 DNS 方案","只保存解析服务器列表，地址与网关保持现状。",ProfileFiles.Describe(request.Fields),"方案将由当前用户加密保存。","保存","",true);
    }
    private sealed class ResolverJob
    {
        internal IPAddress Address;
        internal string Protocol,Host="";
    }
    private static List<ResolverJob> DnsJobs(CenterRequest req)
    {
        var jobs=new List<ResolverJob>();
        string protocol=req.Fields["Transport"];
        if(protocol=="UDP" || protocol=="TCP" || protocol=="all"){
            foreach(string proto in protocol=="all"?new[]{"UDP","TCP"}:new[]{protocol})
                jobs.AddRange(ChosenServers(req).Select(ip=>new ResolverJob{Address=ip,Protocol=proto}));
        }
        if(protocol=="DoH" || protocol=="all"){
            Uri endpoint;string value=req.Fields["DoH"];
            if(!Uri.TryCreate(value,UriKind.Absolute,out endpoint) || endpoint.Scheme!="https" || endpoint.UserInfo!="" ||
                endpoint.Query!="" || endpoint.Fragment!="" || value.Length>1024 || endpoint.AbsolutePath=="/")
                throw new ArgumentException("请填写不含账号、参数和片段的 HTTPS 解析地址。");
            jobs.Add(new ResolverJob{Protocol="DoH",Host=endpoint.AbsoluteUri});
        }
        if(protocol=="DoT" || protocol=="all"){
            string name=DnsPacket.Domain(req.Fields["DoT"]);
            if(Uri.CheckHostName(name)!=UriHostNameType.Dns)throw new ArgumentException("DoT 请填写用于证书验证的服务器域名。");
            jobs.Add(new ResolverJob{Protocol="DoT",Host=name});
        }
        if(jobs.Count==0)throw new ArgumentException("请选择查询协议。");
        return jobs;
    }
    private static string DnsName(string text,string type)
    {
        IPAddress ip;
        if(type=="PTR" && IPAddress.TryParse(text,out ip)){
            if(ip.AddressFamily==AddressFamily.InterNetwork && ip.ToString()==text)
                return String.Join(".",ip.GetAddressBytes().Reverse())+".in-addr.arpa";
            if(ip.AddressFamily==AddressFamily.InterNetworkV6)
                return String.Join(".",String.Concat(ip.GetAddressBytes().Select(b=>b.ToString("x2"))).Reverse())+".ip6.arpa";
            throw new ArgumentException("请输入完整的反向查询地址。");
        }
        return DnsPacket.Domain(text);
    }
    private async Task MeasureDns(CenterRequest req)
    {
        var jobs=DnsJobs(req);string host=DnsName(req.Fields["Host"],req.Fields["Record"]);int count=Int32.Parse(req.Fields["Rounds"]);
        var table=C<DataGrid>("_DnsGrid");FillTable(table,null);table.Tag=new[]{host,req.Fields["Record"]};
        var results=new List<DnsResult>(); Detail("");
        using(var source=new CancellationTokenSource()){
            var queue=new SemaphoreSlim(Math.Min(4,jobs.Count),8);
            int workers=Math.Min(4,jobs.Count);
            probeStop=source;var ct=source.Token;
            var work=jobs.Select(job=>Task.Run(()=>DnsResult.Test(job.Address,host,req.Fields["Record"],count,queue,demo,ct,job.Protocol,job.Host),ct)).ToList();
            try{
                while(work.Count>0){
                    Note("测速中    "+results.Count+" / "+jobs.Count+" 组，每组 "+count+" 轮");
                    var next=await Task.WhenAny(work);
                    if(ct.IsCancellationRequested){await Task.WhenAll(work);ct.ThrowIfCancellationRequested();}
                    work.Remove(next);var completed=await next;results.Add(completed);
                    if(work.Count>workers && workers<8 && (completed.Stats.Lost>0 || completed.Stats.P95>250)){
                        queue.Release();workers++;
                    }
                    FillTable(table,DnsRows(results));
                Detail(DnsResult.Rank(results));
                if(results.Count==1)table.BringIntoView();
                }
                if(results.All(x=>x.Useful==0))
                    Note("未获得所选类型的有效记录。请检查状态、记录类型、服务器、证书与网络。",true);
                else Note("已按有效答案数、丢包、P95 和平均耗时排序。未修改系统 DNS。");
            }finally{
                source.Cancel();
                if(work.Count==0)queue.Dispose();
                else DisposeDnsQueue(queue,work);
                probeStop=null;
            }
        }
    }
    private static void DisposeDnsQueue(SemaphoreSlim queue,List<Task<DnsResult>> work)
    {
        // A cancelled transport still owns its slot until its own finally releases it.
        Task.WhenAll(work).ContinueWith(done=>{
            if(done.IsFaulted)Debug.WriteLine(done.Exception.GetBaseException().GetType().Name);
            queue.Dispose();
        },TaskScheduler.Default);
    }
    private async Task ReadCachePages(CenterRequest req)
    {
        var items=new List<CenterItem>();
        req.Fields["Paging"]="yes";
        for(int batch=0;batch<14;batch++){
            var reply=await Task.Run(()=>channel.Send(req,null));CheckReadCancellation(req);reply.Check(req);
            items.AddRange(reply.Items);
            if(items.Count>12000)throw new InvalidDataException("缓存分页越界。");
            cacheRows=items.ToArray();FilterCache();Note(reply.Info);
            if(String.IsNullOrEmpty(reply.Token))return;
            if(reply.Items.Length==0 || reply.Fields["Next"]!=items.Count.ToString())throw new InvalidDataException("缓存页不连续，请重新读取。");
            req.Fields["Offset"]=reply.Fields["Next"];req.Token=reply.Token;
            await Window.Dispatcher.InvokeAsync(delegate{},System.Windows.Threading.DispatcherPriority.Background);
            CheckReadCancellation(req);
        }
        throw new InvalidDataException("缓存结果超过分页限制。");
    }
    private void CacheTools()
    {
        fields.Children.Add(Field("_CacheFind","筛选域名、记录类型或内容"));
        C<TextBox>("_CacheFind").TextChanged+=delegate { if(!loading)DelayFilter("dns-cache",FilterCache,cacheRows.Length); };
        ButtonText("Read","读取缓存");ButtonText("Preview","预览清空缓存");
    }
    private void FilterCache()
    {
        if(Kind!="DnsCache")return;
        string term=Get("_CacheFind");
        var list=cacheRows.Where(x=>x.Title.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
        rows.ItemsSource=list;rows.MaxHeight=310;Visible("ListBoxPanel",true);Text("ListLabel","当前显示 "+list.Length+" / "+cacheRows.Length+" 条缓存");
        Detail(list.Length==0?"没有匹配的记录。":"");
    }
}

internal sealed partial class CenterForm
{
    private bool dotKnown;
    private TextBlock dotStatus;
    private void DohTools()
    {
        C<ComboBox>("Intent").SelectionChanged+=delegate {
            if(Get("Intent")=="add"){Set("Resolver","");Set("Template","");}
            ToggleDoh();UpdateActions();
        };
        ToggleDoh();
        dotKnown=false;
        var panel=new StackPanel();
        dotStatus=Caption("仅兼容系统可用。读取到明确状态后才能调整全局 DoT 开关。");
        panel.Children.Add(dotStatus);
        panel.Children.Add(Field("_Dot","全局 DNS over TLS","","yes=启用|no=关闭"));
        panel.Children.Add(Line(Tool("DotCheck","检查 DoT",()=>RunRead(new CenterRequest("Read","Dot"))),
            Tool("DotSet","预览 DoT 策略",delegate {
                if(!dotKnown)return;
                var action=new CenterRequest("Preview","Dot");
                action.Fields["Dot"]=Get("_Dot");RunRead(action);
            })));
        inputs["_Dot"].IsEnabled=inputs["_DotSet"].IsEnabled=false;
        var dotEditor=Fold("DNS over TLS（DoT）",panel);inputs["_DotEditor"]=dotEditor;
        MoreTools.Children.Add(dotEditor);
    }
    private void ToggleDoh()
    {
        string mode=Get("Intent");
        inputs["Resolver"].IsEnabled=mode=="add";inputs["Template"].IsEnabled=mode=="add" || mode=="edit";
        Toggle("Upgrade",mode!="delete");Toggle("Fallback",mode!="delete");
    }
}
