using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Controls;

internal sealed class ExitRow
{
    internal int Index,Length;
    internal IPAddress Network,Hop,Source=null;
    internal long Metric,InterfaceMetric;
    internal long Cost {get{return Metric+InterfaceMetric;}}
    internal bool Contains(IPAddress ip)
    {
        if(ip.AddressFamily!=Network.AddressFamily)return false;
        var a=ip.GetAddressBytes();var b=Network.GetAddressBytes();
        for(int i=0;i*8<Length;i++) {
            int mask=255<<(8-Math.Min(8,Length-i*8));
            if((a[i]&mask)!=(b[i]&mask))return false;
        }
        return true;
    }
    internal string Describe()
    {
        return "#"+Index+"    "+Network+"/"+Length+(Length==1?"（/1 分流）":"")+" → "+Hop+
            "    跃点 "+Metric+" + "+InterfaceMetric+" = "+Cost;
    }
    internal static ExitRow[] Best(IEnumerable<ExitRow> paths,IPAddress target)
    {
        var eligible=paths.Where(x=>x.Contains(target)).OrderByDescending(x=>x.Length).ThenBy(x=>x.Cost).ToArray();
        return eligible.TakeWhile(x=>x.Length==eligible[0].Length && x.Cost==eligible[0].Cost).ToArray();
    }
    internal static bool ValidGateway(string text,int iface,out IPAddress gateway)
    {
        if(String.IsNullOrWhiteSpace(text) || text!=text.Trim() || text.Contains("[") ||
            !IPAddress.TryParse(text,out gateway) || IPAddress.IsLoopback(gateway)) { gateway=null;return false; }
        if(gateway.AddressFamily==AddressFamily.InterNetwork) {
            byte first=gateway.GetAddressBytes()[0];
            return text==gateway.ToString() && first>0 && first<224;
        }
        if(gateway.IsIPv4MappedToIPv6 || gateway.IsIPv6Multicast || gateway.Equals(IPAddress.IPv6Any))return false;
        if(text.Contains("%") && (!gateway.IsIPv6LinkLocal || gateway.ScopeId!=iface))return false;
        return true;
    }
    internal static IEnumerable<ExitRow> Simulate(IEnumerable<ExitRow> paths,int index,int cost,int gatewayCost,IPAddress gateway)
    {
        var all=paths.ToArray();
        foreach(var x in all){
            if(x.Index!=index){yield return x;continue;}
            if(x.Length==0 && gateway!=null && x.Network.AddressFamily==gateway.AddressFamily)continue;
            var y=(ExitRow)x.MemberwiseClone();
            if(cost>=0)y.InterfaceMetric=cost;
            if(gatewayCost>=0 && x.Length==0)y.Metric=gatewayCost;
            yield return y;
        }
        if(gateway!=null){
            var card=all.Where(x=>x.Index==index && x.Network.AddressFamily==gateway.AddressFamily).OrderBy(x=>x.Length).ThenBy(x=>x.Cost).FirstOrDefault();
            if(card==null)throw new ArgumentException("本卡没有该协议的活动路由，无法估算网关。");
            yield return new ExitRow{Index=index,Network=gateway.AddressFamily==AddressFamily.InterNetwork?IPAddress.Any:IPAddress.IPv6Any,
                Length=0,Hop=gateway,Metric=gatewayCost>=0?gatewayCost:card.Length==0?card.Metric:1,InterfaceMetric=cost>=0?cost:card.InterfaceMetric};
        }
    }
    internal static ExitRow[] Read(bool demo,int index)
    {
        if(demo)return new[]{
            new ExitRow{Index=index,Network=IPAddress.Any,Hop=IPAddress.Parse("192.0.2.1"),Length=0,Metric=5,InterfaceMetric=20},
            new ExitRow{Index=index,Network=IPAddress.IPv6Any,Hop=IPAddress.Parse("fe80::1"),Length=0,Metric=3,InterfaceMetric=20},
            new ExitRow{Index=99,Network=IPAddress.Parse("128.0.0.0"),Hop=IPAddress.Any,Length=1,Metric=5,InterfaceMetric=40}};
#if NETWORK_DEMO
        throw new InvalidOperationException();
#else
        return NativeInventory.ExitPaths();
#endif
    }
    internal static ExitRow Actual(IPAddress ip,ExitRow[] rows,bool demo)
    {
        if(demo)return Best(rows,ip).FirstOrDefault();
#if NETWORK_DEMO
        return null;
#else
        return NativeInventory.SystemPath(ip);
#endif
    }
    // Routing-table queries only. These two public addresses are never contacted by this view.
    internal static string Defaults="1.1.1.1, 223.5.5.5, 2606:4700:4700::1111";
    internal static IPAddress[] Targets(string input)
    {
        var list=new List<IPAddress>();
        foreach(var part in input.Split(new[]{' ',',','，',';','\r','\n','\t'},StringSplitOptions.RemoveEmptyEntries)){
            IPAddress ip;
            if(part.Contains("%") || !IPAddress.TryParse(part,out ip) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast ||
                (ip.AddressFamily==AddressFamily.InterNetwork && ip.ToString()!=part))
                throw new ArgumentException("请填写完整的目标 IP，链路本地地址请在「路由表」按本卡查询。");
            if(!list.Contains(ip))list.Add(ip);
        }
        if(list.Count<1 || list.Count>32)throw new ArgumentException("请填写 1 至 32 个 IP 地址。");
        return list.ToArray();
    }
    internal sealed class Decision
    {
        public string Destination {get;set;}
        public string Source {get;set;}
        public string Prefix {get;set;}
        public string Policy {get;set;}
        public string Expected {get;set;}
        public string ActualName {get;set;}
        public string Projected {get;set;}
        public string State {get;set;}
        public string Gateway {get;set;}
        public string Change {get;set;}
        internal string Identity;
    }
    internal sealed class Comparison
    {
        internal string Report;
        internal Decision[] Rows;
    }
    internal static string Report(CenterRequest req,Dictionary<int,string> names,bool demo)
    {
        return Inspect(req,names,new Dictionary<int,string>(),demo,new string[0]).Report;
    }
    private static string Identity(ExitRow row,Dictionary<int,string> ids)
    {
        if(row==null)return "none";
        string id;
        return (ids.TryGetValue(row.Index,out id)?id:"#"+row.Index)+"|"+row.Network+"/"+row.Length+"|"+row.Hop+"|"+row.Cost;
    }
    internal static string[] Baseline()
    {
        return StudioSettings.GetList("ExitBaseline",false).Where(s=>s.IndexOf('|')>0).Take(32).ToArray();
    }
    internal static bool Diverged(string[] baseline,Dictionary<int,string> ids)
    {
        if(baseline.Length==0)return false;
        var routes=Read(false,0);
        foreach(string value in baseline){
            IPAddress ip;string addr=value.Split('|')[0];
            if(IPAddress.TryParse(addr,out ip) && value!=addr+"|"+Identity(Actual(ip,routes,false),ids))return true;
        }
        return false;
    }
    internal static Comparison Inspect(CenterRequest req,Dictionary<int,string> names,Dictionary<int,string> ids,bool demo,string[] baseline)
    {
        int iface,metric,route;
        if(!Int32.TryParse(req.Index,out iface) || iface<1)throw new ArgumentException("请先选择有效的在线网卡。");
        var args=req.Fields;
        var targets=Targets(args["Targets"]);
        if(!Int32.TryParse(args["Metric"]==""?"-1":args["Metric"],out metric) || metric>65535 || metric< -1 ||
            !Int32.TryParse(args["RouteCost"]==""?"-1":args["RouteCost"],out route) || route>65535 || route< -1)
            throw new ArgumentException("跃点请留空或填写 0 至 65535。");
        IPAddress gateway=null;
        if(args["Gateway"]!="" && !ValidGateway(args["Gateway"],iface,out gateway))
            throw new ArgumentException("请填写有效的网关地址或留空。");
        var rows=Read(demo,iface);
        var after=Simulate(rows,iface,metric,route,gateway).ToArray();
        var result=new List<string>();
        var decisions=new List<Decision>();
        Func<int,string> describe=n=>names.ContainsKey(n)?names[n]:"#"+n;
        var networks=new HashSet<int>();
        foreach(var target in targets){
            var actual=Actual(target,rows,demo);
            string source=actual==null?"—":demo?(target.AddressFamily==AddressFamily.InterNetwork?"192.0.2.24":"2001:db8::24"):actual.Source==null?"未返回":actual.Source.ToString();
            string prefix=actual==null?"—":actual.Network+"/"+actual.Length;
            result.Add(target+"    ·    "+(actual==null?"系统未找到出口":actual.Index==iface?"符合预期":"与预期网卡不同"));
            if(actual!=null)result.Add("源地址    "+source);
            if(actual!=null)result.Add("实际    "+(names.ContainsKey(actual.Index)?names[actual.Index]+"  ":"")+actual.Describe());
            var choices=Best(after,target);
            string identity=target+"|"+Identity(actual,ids);
            string former=baseline.FirstOrDefault(x=>x.StartsWith(target+"|",StringComparison.Ordinal));
            if(actual!=null)networks.Add(actual.Index);
            decisions.Add(new Decision{Destination=target.ToString(),Expected=describe(iface),Source=source,Prefix=prefix,Policy="按 IP 选路",
                ActualName=actual==null?"无匹配":describe(actual.Index),Gateway=actual==null?"—":actual.Hop.ToString(),
                Projected=choices.Length==0?"无匹配":String.Join("、",choices.Take(5).Select(x=>describe(x.Index)+" · "+x.Cost)),
                State=actual==null?"无出口":actual.Index==iface?"符合预期":"与预期不同",
                Change=former==null?"无基准":former==identity?"一致":"已偏离",Identity=identity});
            if(choices.Length==0)result.Add("预演    没有匹配该目标的活动路由");
            foreach(var row in choices.Take(5))result.Add("预演    "+(choices.Length>1?"等价候选  ":"")+(names.ContainsKey(row.Index)?names[row.Index]+"  ":"")+row.Describe());
            result.Add("");
        }
        var byFamily=decisions.GroupBy(x=>x.Destination.Contains(":")).ToArray();
        if(byFamily.Length==2)result.Insert(0,"IPv4 / IPv6 · "+(networks.Count>1?"本次目标使用了不同出口，可能存在分流。":"未观察到多个出口，请同时核对无匹配的目标。"));
        foreach(var same in rows.GroupBy(x=>x.Network+"/"+x.Length+"|"+x.Index+"|"+x.Hop).Where(x=>x.Count()>1).Take(8))
            result.Add("重复路径 · "+same.First().Describe());
        foreach(var row in rows.Where(r=>r.Length<=1).OrderByDescending(x=>x.Length).ThenBy(x=>x.Cost)){
            if(row.Length==1 && rows.Any(r=>r.Length==0 && r.Network.AddressFamily==row.Network.AddressFamily))
                result.Add(row.Network+"/1 在命中时优先于默认路由 · "+describe(row.Index));
            if(!row.Hop.Equals(IPAddress.Any) && !row.Hop.Equals(IPAddress.IPv6Any) && !row.Hop.IsIPv6LinkLocal &&
                !rows.Any(r=>r.Index==row.Index && r.Length>0 && (r.Hop.Equals(IPAddress.Any) || r.Hop.Equals(IPAddress.IPv6Any)) && r.Contains(row.Hop)))
                result.Add("需核实下一跳 · "+row.Hop+" 在 "+describe(row.Index)+" 上未匹配到直连前缀。");
        }
        result.Add("默认路由和 /1 分流路径（路由跃点 + 接口跃点）");
        result.AddRange(rows.Where(r=>r.Length<=1).OrderByDescending(r=>r.Length).ThenBy(r=>r.Cost).Select(r=>r.Describe()));
        result.Add("预演按最长前缀和总跃点估算，未测试网关可达性。地址选择、策略和应用代理可能改变实际路径。");
        return new Comparison{Report=String.Join("\r\n",result),Rows=decisions.ToArray()};
    }
}
internal sealed partial class CenterForm
{
    // A short-lived return path lives only in this window. It carries observations, never a preview token.
    private sealed class PathOrigin
    {
        internal Guid Card;
        internal string Kind,Host,Description,Targets,Search,Family,Filter;
        internal DnsTableRow[] Dns;
        internal DnsTableRow Pick;
        internal string[] Question;
        internal LocalEndpoint[] Endpoints;
        internal string Connection;
        internal double Scroll;
        internal bool Expanded;
    }
    private PathOrigin journey;
    private void FollowAnswers(DataGrid table)
    {
        var row=table.SelectedItem as DnsTableRow;
        var question=table.Tag as string[];
        if(row==null || question==null || question.Length!=2 || question[1]!="A" && question[1]!="AAAA")
            throw new InvalidOperationException("请先选择一条 A 或 AAAA 查询结果。");
        var answers=row.Data.Replies.Where(r=>r.Useful).SelectMany(r=>r.Answers).Distinct().ToArray();
        var targets=ExitRow.Targets(String.Join(", ",answers));
        var origin=new PathOrigin{Kind="Dns",Host=question[0],Question=question,Pick=row,Dns=table.Items.Cast<DnsTableRow>().ToArray(),
            Targets=String.Join(", ",targets.Select(x=>x.ToString())),Description=question[1]+"  ·  "+question[0]+"  ·  "+row.Protocol+"  "+row.Name};
        FollowPath(origin);
    }
    private void FollowEndpoint(DataGrid table)
    {
        var socket=table.SelectedItem as LocalEndpoint;
        int pos=socket==null || socket.Remote==null?-1:socket.Remote.LastIndexOf(':');
        IPAddress ip;
        if(pos<=0 || socket.Protocol!="TCP" || !IPAddress.TryParse(socket.Remote.Substring(0,pos).Trim('[',']'),out ip) ||
            ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))throw new InvalidOperationException("请选择有明确对端的 TCP 连接。");
        var origin=new PathOrigin{Kind="Endpoints",Targets=ExitRow.Targets(ip.ToString())[0].ToString(),
            Description=socket.Program+"  ·  "+socket.Protocol+"  ·  "+socket.Remote+"（仅查本机选路）",
            Endpoints=sockets,Search=Get("_SocketSearch"),Family=Get("_SocketFamily"),Filter=Get("_SocketMode"),Connection=socket.Id};
        FollowPath(origin);
    }
    private void FollowPath(PathOrigin origin)
    {
        if(Selected==null || String.IsNullOrEmpty(Selected.Index))throw new InvalidOperationException("请先选择要比较的网卡。");
        if(busy || confirmOpen)return;
        origin.Card=Selected.Id;
        origin.Scroll=C<ScrollViewer>("FormScroll").VerticalOffset;
        origin.Expanded=C<Expander>("DetailFold").IsExpanded;
        journey=origin;
        sections.SelectedIndex=Array.IndexOf(kinds,"Paths");
        if(Kind!="Paths" || Selected==null || Selected.Id!=origin.Card)return;
        Set("Targets",origin.Targets);
        if(!String.IsNullOrEmpty(origin.Host))Set("_PathHost",origin.Host);
        RunRead(Make("Read"));
    }
    private void ReturnOrigin()
    {
        if(journey==null || Selected==null || Selected.Id!=journey.Card || busy || confirmOpen)return;
        var previous=journey;
        journey=null;
        sections.SelectedIndex=Array.IndexOf(kinds,previous.Kind);
        if(Kind!=previous.Kind || Selected==null || Selected.Id!=previous.Card)return;
        DataGrid table;
        if(Kind=="Dns"){
            table=C<DataGrid>("_DnsGrid");table.Tag=previous.Question;
            FillTable(table,previous.Dns);
            table.SelectedItem=previous.Pick;
        }else{
            table=C<DataGrid>("_Sockets");
            Set("_SocketMode",previous.Filter);Set("_SocketFamily",previous.Family);Set("_SocketSearch",previous.Search);
            sockets=previous.Endpoints;FilterSockets();table.SelectedItem=sockets.FirstOrDefault(x=>x.Id==previous.Connection);
        }
        C<Expander>("DetailFold").IsExpanded=previous.Expanded;
        if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
        Note("已返回上次结果，未重新发起查询。按 F5 刷新。");
        Window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(delegate{
            if(!closing && !busy && Selected!=null && Selected.Id==previous.Card && previous.Kind==Kind)
                C<ScrollViewer>("FormScroll").ScrollToVerticalOffset(previous.Scroll);
        }));
    }
    private ExitRow.Decision[] currentPaths;
    private void PathTools()
    {
        if(journey!=null && Selected!=null && Selected.Id==journey.Card){
            PageTools.Children.Add(Line(Tool("ReturnOrigin",journey.Kind=="Dns"?"返回 DNS 结果":"返回本机连接",ReturnOrigin)));
            PageTools.Children.Add(Caption(journey.Description));
        }
        fields.Children.Add(Field("Targets","目标 IP · 用空格或逗号分隔",ExitRow.Defaults));
        Pair(Field("Metric","假设本卡接口跃点"),Field("RouteCost","假设本卡默认路由跃点"));
        fields.Children.Add(Field("Gateway","替换本卡同协议的默认网关（预演）","",null,
            "留空保持当前值。新建默认路由未指定跃点时按 1 估算。"));
        currentPaths=null;
        var more=new StackPanel();
        more.Children.Add(Field("_PathHost","单个业务域名（仅点击解析时发送 DNS 请求）"));
        more.Children.Add(Line(Tool("ResolveHost","解析并逐 IP 对比",delegate {
            var req=Make("Read");req.Fields["Resolve"]=Get("_PathHost");RunRead(req);
        })));
        fields.Children.Add(Fold("按业务域名分析出口",more));
        MoreTools.Children.Add(Line(Tool("SaveBaseline","保存当前出口基准",delegate{
            if(currentPaths==null || currentPaths.Length==0)throw new InvalidOperationException("请先对比出口。");
            StudioSettings.SetList("ExitBaseline",currentPaths.Select(x=>x.Identity).ToArray(),demo);
            foreach(var decision in currentPaths)decision.Change="一致";
            C<DataGrid>("_PathTable").Items.Refresh();
            Note("已为本轮 "+currentPaths.Length+" 个目标加密保存本机选路，网络变化后复查，不重复解析域名。");
        }),Tool("DropBaseline","清除基准",delegate{
            StudioSettings.SetList("ExitBaseline",new string[0],demo);
            if(currentPaths!=null){foreach(var decision in currentPaths)decision.Change="无基准";C<DataGrid>("_PathTable").Items.Refresh();}
            Note("已清除本机的出口基准。");
        })));
        MoreTools.Children.Add(ResultTable("PathTable","实际、预期及模拟出口",238,"目标|Destination|143","实际出口|ActualName|127",
            "源地址|Source|148","预期出口|Expected|123","判断|State|102","预演出口 · 总跃点|Projected|151","匹配网段|Prefix|143","条件 DNS|Policy|155","基准|Change|76","下一跳|Gateway|117"));
        ButtonText("Read","对比出口");
    }
    private async Task ComparePaths(CenterRequest request)
    {
        currentPaths=null;FillTable(C<DataGrid>("_PathTable"),null);Detail("");
        var labels=new Dictionary<int,string>();var ids=new Dictionary<int,string>();
        if(demo)labels[99]="示例 VPN（隧道）";
        foreach(var card in adapters){
            int ix;if(!Int32.TryParse(card.Index,out ix))continue;
            ids[ix]=card.Id.ToString("N");
            labels[ix]=card.Name+(System.Text.RegularExpressions.Regex.IsMatch(card.Name+" "+card.Description,
                @"(?i)wireguard|wintun|tailscale|openvpn|clash|tap-windows|\btun\b|\bvpn\b")?"（隧道候选）":String.IsNullOrEmpty(card.Kind)?"":"（"+card.Kind+"）");
        }
        string host;
        bool resolve=request.Fields.TryGetValue("Resolve",out host);
        bool transferred=journey!=null && journey.Kind=="Dns" && journey.Card==(Selected==null?Guid.Empty:Selected.Id) && journey.Targets==request.Fields["Targets"];
        if(!resolve && transferred)host=journey.Host;
        if(resolve){
            if(host==null || !host.Contains(".") || host.Length>253 || Uri.CheckHostName(host)!=UriHostNameType.Dns || host.Contains("_"))
                throw new ArgumentException("请仅填写完整业务域名，不要包含路径或端口。");
            Note("正在通过系统 DNS 解析域名…");
            using(var source=new System.Threading.CancellationTokenSource()){
                probeStop=source;
                try{
                    var lookup=demo?Task.FromResult(new[]{IPAddress.Parse("192.0.2.21"),IPAddress.Parse("2001:db8::42")}):Dns.GetHostAddressesAsync(host);
                    if(await Task.WhenAny(lookup,Task.Delay(4500,source.Token))!=lookup){
                        ChangeEvidence.Observe(lookup);source.Token.ThrowIfCancellationRequested();throw new TimeoutException("域名解析超时。");
                    }
                    var found=(await lookup).Distinct().Where(x=>!x.IsIPv6LinkLocal && !x.IsIPv6Multicast).ToArray();
                    if(found.Length>32)throw new InvalidOperationException("解析结果超过 32 项，请分批核实。");
                    if(found.Length==0)throw new InvalidOperationException("没有可用的 A 或 AAAA 地址。");
                    request.Fields["Targets"]=String.Join(", ",found.Select(x=>x.ToString()));
                    CheckReadCancellation(request);Set("Targets",request.Fields["Targets"]);
                }finally{source.Cancel();probeStop=null;}
            }
        }
        var comparison=await Task.Run(()=>ExitRow.Inspect(request,labels,ids,demo,StudioSettings.GetList("ExitBaseline",demo)));
        CheckReadCancellation(request);
        if((resolve || transferred) && !String.IsNullOrEmpty(host)){
            string policy;
            try{
                var query=new CenterRequest("Read","EffectiveDns");query.Fields["Domain"]=host;
                var reply=await Task.Run(()=>channel.Send(query,null));
                CheckReadCancellation(request);reply.Check(query);
                policy=reply.Info;
            }catch(OperationCanceledException){throw;}
            catch(Exception){CheckReadCancellation(request);policy="未能核实当前 NRPT";}
            string actual=String.Join(", ",comparison.Rows.Select(x=>x.Destination));
            string origin=resolve?"系统解析":journey.Description;
            comparison.Report=host+"  ·  "+origin+"\r\n"+actual+"\r\n有效条件 DNS 策略    "+policy+
                (resolve?"":"\r\n直接查询指定的 DNS 不代表 Windows 使用了该服务器。")+"\r\n\r\n"+comparison.Report;
            foreach(var item in comparison.Rows)item.Policy=policy;
        }
        CheckReadCancellation(request);
        currentPaths=comparison.Rows;var table=C<DataGrid>("_PathTable");
        FillTable(table,currentPaths);Detail(comparison.Report);table.BringIntoView();
        int changed=currentPaths.Count(x=>x.Change=="已偏离");
        Note((resolve?"已按解析结果逐个对比。":"已对比本机选路，未向目标发送探测。")+(changed>0?" "+changed+" 项偏离基准。":""),changed>0);
    }
}

#if !NETWORK_DEMO
internal static partial class NativeInventory
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetBestRoute2(IntPtr luid,uint index,IntPtr source,byte[] address,uint options,
        [Out] byte[] route,[Out] byte[] local);
    private static IPAddress RouteAddress(byte[] data,int at,int size)
    {
        var raw=new byte[size]; Buffer.BlockCopy(data,at,raw,0,size);
        return new IPAddress(raw);
    }
    private static ExitRow DecodePath(byte[] bytes,Dictionary<long,long> metrics)
    {
        ushort f=BitConverter.ToUInt16(bytes,12);
        int index=BitConverter.ToInt32(bytes,8);
        long key=((long)index<<16)+f,metric;
        int length=f==2?4:16;
        if((f!=2 && f!=23) || bytes[40]>length*8 || BitConverter.ToUInt16(bytes,44)!=f || index<=0)return null;
        if(!metrics.TryGetValue(key,out metric)){
            var i=new InterfaceRow {Family=f,Index=(uint)index};
            if(GetIpInterfaceEntry(ref i)!=0)return null;
            metrics[key]=metric=i.Metric;
        }
        return new ExitRow{Index=index,Length=bytes[40],Metric=BitConverter.ToUInt32(bytes,84),InterfaceMetric=metric,
            Network=RouteAddress(bytes,f==2?16:20,length),Hop=RouteAddress(bytes,f==2?48:52,length)};
    }
    internal static ExitRow[] ExitPaths()
    {
        IntPtr table;
        if(GetIpForwardTable2(0,out table)!=0 || table==IntPtr.Zero)throw new InvalidOperationException("无法取得活动路由表。");
        try{
            var list=new List<ExitRow>();int count=Marshal.ReadInt32(table);
            Require(count>=0 && count<=1000000);
            var metrics=new Dictionary<long,long>();
            var bytes=new byte[104];
            for(int i=0;i<count;i++) {
                Marshal.Copy(IntPtr.Add(table,8+i*104),bytes,0,104);
                if(BitConverter.ToUInt32(bytes,76)==0)continue;
                var row=DecodePath(bytes,metrics);
                if(row!=null)list.Add(row);
            }
            return list.ToArray();
        }finally{FreeMibTable(table);}
    }
    internal static ExitRow SystemPath(IPAddress target)
    {
        var sock=new byte[28];var raw=target.GetAddressBytes();
        sock[0]=(byte)target.AddressFamily;
        Buffer.BlockCopy(raw,0,sock,raw.Length==4?4:8,raw.Length);
        if(raw.Length==16)Buffer.BlockCopy(BitConverter.GetBytes((uint)target.ScopeId),0,sock,24,4);
        var best=new byte[104];var local=new byte[28];
        if(GetBestRoute2(IntPtr.Zero,0,IntPtr.Zero,sock,0,best,local)!=0)return null;
        var row=DecodePath(best,new Dictionary<long,long>());
        if(row!=null && BitConverter.ToUInt16(local,0)==(ushort)target.AddressFamily){
            var source=RouteAddress(local,raw.Length==4?4:8,raw.Length);
            if(raw.Length==16 && source.IsIPv6LinkLocal)source.ScopeId=BitConverter.ToUInt32(local,24);
            row.Source=source;
        }
        return row;
    }
}
#endif

internal sealed class ChangeEvidence
{
    internal string Overview="",Validation="";
    private static string Summary(NetworkInterface nic)
    {
        try {
            var p=nic.GetIPProperties();
            return nic.Name+"    "+nic.OperationalStatus+"    网关 "+String.Join("、",p.GatewayAddresses.Select(g=>g.Address.ToString()).DefaultIfEmpty("无"))+
                "    DNS "+String.Join("、",p.DnsAddresses.Select(a=>a.ToString()).DefaultIfEmpty("无"));
        }catch(NetworkInformationException){return nic.Name+"    无法读取网络配置";}
    }
    internal static async Task<ChangeEvidence> Read(CenterRequest request,bool demo,bool before,bool localOnly=false)
    {
        var s=new ChangeEvidence();
        if(demo){s.Overview="演示网卡    "+(before?"DNS 192.0.2.53":"DNS 192.0.2.54")+"    网关 192.0.2.1    出口 #14";if(!localOnly)s.Validation="示例网关响应 2 ms";return s;}
#if !NETWORK_DEMO
        IPAddress gateway=null;
        try{
            var cards=NetworkInterface.GetAllNetworkInterfaces().Where(x=>x.NetworkInterfaceType!=NetworkInterfaceType.Loopback).ToArray();
            var entries=new List<string>();var names=new Dictionary<int,string>();
            foreach(var card in cards) {
                if(card.OperationalStatus==OperationalStatus.Up || String.Equals(card.Id.Trim('{','}'),request.Id,StringComparison.OrdinalIgnoreCase))
                    entries.Add(Summary(card));
                try{
                    var p=card.GetIPProperties();int index=card.Supports(NetworkInterfaceComponent.IPv4)?p.GetIPv4Properties().Index:p.GetIPv6Properties().Index;
                    names[index]=card.Name;
                    if(String.Equals(card.Id.Trim('{','}'),request.Id,StringComparison.OrdinalIgnoreCase))
                        gateway=PreferredGateway(index,p.GatewayAddresses.Select(g=>g.Address));
                }catch(NetworkInformationException){ }
            }
            foreach(var ip in ExitRow.Targets(ExitRow.Defaults)){
                var path=NativeInventory.SystemPath(ip);
                entries.Add("选路 "+ip+" → "+(path==null?"无可用出口":(names.ContainsKey(path.Index)?names[path.Index]+"  ":"")+path.Describe()));
            }
            s.Overview=String.Join("\r\n",entries);
        }catch(Exception){s.Overview="无法完整读取 DNS、网关和出口。";}
        if(localOnly)return s;
        try{
            var host=request.CheckTarget;
            if(String.IsNullOrEmpty(host) && (before || gateway==null))return s;
            IPAddress dest=gateway;
            IPAddress[] addresses=null;
            if(!String.IsNullOrEmpty(host) && !IPAddress.TryParse(host,out dest)){
                var dns=Dns.GetHostAddressesAsync(host);
                if(await Task.WhenAny(dns,Task.Delay(1200))!=dns){Observe(dns);s.Validation="业务地址解析超时";return s;}
                addresses=(await dns).Distinct().ToArray();
                if(addresses.Length>32){s.Validation="业务地址超过 32 项，请分批核对出口。";return s;}
                dest=addresses.FirstOrDefault();
            }
            string label=host==""?"网关":"业务地址";
            if(dest==null){s.Validation=label+"未解析";return s;}
            if(host!=""){
                foreach(var target in addresses??new[]{dest}){
                    var route=NativeInventory.SystemPath(target);
                    s.Overview+="\r\n业务出口 "+target+" → "+(route==null?"未找到":route.Describe()+" · 源 "+route.Source);
                }
                label="首个业务地址 "+dest+" 的 ICMP 参考";
            }
            int ms=await LinkSample.Latency(dest,false);
            s.Validation=label+(ms<0?"未响应 ICMP，可能禁用了 Ping。":"响应 "+ms+" ms");
        }catch(Exception){s.Validation="未能验证连通性，请核实业务连接。";}
#else
        await Task.Delay(1);
#endif
        return s;
    }
    internal static Task<ChangeEvidence> LocalSnapshot(bool demo,bool before)
    {
        return Task.Run(()=>Read(new CenterRequest("Read","Diagnose"),demo,before,true));
    }
    internal static async Task<string> LocalChanges(ChangeEvidence before,bool demo)
    {
        if(before==null)return "";
        var after=await LocalSnapshot(demo,false);
        return "\r\n\r\n修复前后对比 · 当前系统选路，未发送探测\r\n"+Compare(before,after);
    }
    internal static void Observe(Task t)
    {
        t.ContinueWith(f=>System.Diagnostics.Debug.WriteLine(f.Exception.GetBaseException().GetType().Name),TaskContinuationOptions.OnlyOnFaulted);
    }
    internal static IPAddress PreferredGateway(int index,IEnumerable<IPAddress> addresses)
    {
        var gateways=addresses.Where(x=>!x.Equals(IPAddress.Any) && !x.Equals(IPAddress.IPv6Any) && !IPAddress.IsLoopback(x) && !x.IsIPv6Multicast)
            .OrderBy(x=>x.AddressFamily==AddressFamily.InterNetwork?0:1).ToArray();
        if(gateways.Length<2)return gateways.FirstOrDefault();
#if !NETWORK_DEMO
        try{
            var choices=NativeInventory.ExitPaths().Where(x=>x.Length==0 && x.Index==index).OrderBy(x=>x.Cost);
            foreach(var row in choices){
                var best=gateways.FirstOrDefault(g=>g.GetAddressBytes().SequenceEqual(row.Hop.GetAddressBytes()));
                if(best!=null)return best;
            }
        }catch(InvalidOperationException){ }
#endif
        return gateways[0];
    }
    internal static string Compare(ChangeEvidence prior,ChangeEvidence next)
    {
        if(prior==null || next==null)return "前后对比不可用";
        var before=prior.Overview.Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries);
        var after=next.Overview.Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries);
        var changes=before.Except(after).Select(x=>"之前    "+x).Concat(after.Except(before).Select(x=>"现在    "+x)).ToList();
        if(changes.Count==0)changes.Add(prior.Overview.Contains("无法")?"前后信息不完整":"DNS、网关和抽样出口未见变化");
        if(prior.Validation!="")changes.Insert(0,"之前    "+prior.Validation);
        if(next.Validation!="")changes.Insert(0,"现在    "+next.Validation);
        return String.Join("\r\n",changes);
    }
}
internal sealed partial class CenterForm
{
    private ChangeEvidence priorEvidence;
    private string evidenceText="";
    private async void ShowVerification(CenterRequest sending,CenterReply preview)
    {
        try {
            var current=await Task.Run(()=>ChangeEvidence.Read(sending,demo,false));
            if(!awaiting || review!=sending || closing)return;
            evidenceText=ChangeEvidence.Compare(priorEvidence,current);
            C<TextBox>("DecisionText").Text=evidenceText+"\r\n\r\n"+preview.Detail;
        } catch(Exception) {
            if(awaiting && review==sending && !closing)Text("DecisionWarning","无法读取验证结果，请自行核实连接，倒计时继续。");
        }
    }
}

#if !NETWORK_DEMO
// These active rows are used only to paint the read-only route list. An edit,
// export of a snapshot, preview and every write still consult the full provider.
public static class NetworkRouteDisplay
{
    public sealed class Row
    {
        public int Family;
        public string DestinationPrefix,NextHop,Protocol,Publish;
        public long InterfaceMetric,RouteMetric;
        public TimeSpan ValidLifetime,PreferredLifetime;
    }
    public static Row[] Read(Guid id,int index){return NativeInventory.DisplayRoutes(id,index);}
}
internal static partial class NativeInventory
{
    internal static NetworkRouteDisplay.Row[] DisplayRoutes(Guid id,int index)
    {
        IntPtr table;
        if(id==Guid.Empty || index<1 || GetIpForwardTable2(0,out table)!=0 || table==IntPtr.Zero)
            throw new InvalidOperationException("无法核实路由归属。");
        try{
            var list=new List<NetworkRouteDisplay.Row>();
            int count=Marshal.ReadInt32(table);
            Require(count>=0 && count<=1000000);
            var metrics=new Dictionary<long,long>();var bytes=new byte[104];
            ulong bound=0;
            for(int i=0;i<count;i++){
                var ptr=IntPtr.Add(table,8+i*104);
                if(Marshal.ReadInt32(ptr,8)!=index)continue;
                Marshal.Copy(ptr,bytes,0,104);
                ulong luid=BitConverter.ToUInt64(bytes,0);
                if(bound==0){
                    Guid actual;
                    Require(luid!=0 && ConvertInterfaceLuidToGuid(ref luid,out actual)==0 && id==actual);
                    bound=luid;
                }
                Require(luid==bound);
                var row=DecodePath(bytes,metrics);Require(row!=null);
                string protocol;
                switch(BitConverter.ToUInt32(bytes,88)){
                    case 2:protocol="Local";break;
                    case 3:protocol="NetMgmt";break;
                    case 4:protocol="Icmp";break;
                    case 19:protocol="Dhcp";break;
                    default:throw new InvalidDataException("未知路由来源");
                }
                list.Add(new NetworkRouteDisplay.Row{
                    Family=row.Network.AddressFamily==AddressFamily.InterNetwork?4:6,
                    DestinationPrefix=row.Network+"/"+row.Length,NextHop=row.Hop.ToString(),Protocol=protocol,Publish=bytes[94]==0?"No":"Yes",
                    RouteMetric=row.Metric,InterfaceMetric=row.InterfaceMetric,ValidLifetime=TimeSpan.FromSeconds(BitConverter.ToUInt32(bytes,76)),
                    PreferredLifetime=TimeSpan.FromSeconds(BitConverter.ToUInt32(bytes,80))});
            }
            Require(list.Count>0);
            return list.ToArray();
        }finally{FreeMibTable(table);}
    }
}
#endif
