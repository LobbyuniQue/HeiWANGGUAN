using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Keep the precise, user-approved intent separate from transient event/receipt state.
// Never pick a profile by its label, icon, ranking or the observed SSID.
internal sealed class NetworkRule
{
    public string Id=Guid.NewGuid().ToString("N"), Device="", Name="", Model="", Network="", Gateway="", Gateway6="", Wifi="";
    public string Profile="", Label="", Revision="", Trigger="Network", At="", Host="", Ranges="";
    public int Port=443;
    public string Source="Profile",Origin="",Scope="",Via="",Proxy="",Route="",Hop="";
    public Dictionary<string,string> Values=new Dictionary<string,string>();
    public string Grant="", Proof="", Latest="", Pending="", Stamp="", LastEvent="", LastResult="", Observed="";
    public bool Paused;
    public long LastUtc;
    [ScriptIgnore] internal string Key {
        get {
            var fields=new[]{ "HeiWANGGUAN.NetworkRule.1",RuleBook.User,Source,Origin,Scope,Via,Proxy,Route,Hop,Id,Device,Name,Model,Network,Gateway,Gateway6,Wifi,Profile,Label,Revision,
                Trigger,At,Host,Ranges,Port.ToString(CultureInfo.InvariantCulture) }
                .Concat(Values.OrderBy(p=>p.Key,StringComparer.Ordinal).SelectMany(p=>new[]{p.Key,p.Value})).ToArray();
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(
                Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(fields)))).Replace("-","");
        }
    }
    internal bool Granted {get{return !String.IsNullOrEmpty(Origin) && !String.IsNullOrEmpty(Grant) && Grant==Key;}}
    internal const string ReviewNeeded="结果待复核，禁止重试。";
    internal bool Busy {get{return !String.IsNullOrEmpty(Pending);}}
    internal void Withdraw()
    {
        if(Busy)throw new InvalidOperationException("请先复核未完成的事务。");
        Grant=Proof=Latest=Stamp="";
    }
    public override string ToString()
    {
        return (Busy?"待复核":Paused?"已暂停":Granted?(Proof==""?"等首次确认":"已授权"):"仅提示")+"    ·    "+Name+"    ·    "+Label;
    }
    private static bool HostName(string value)
    {
        return !String.IsNullOrEmpty(value) && value.Length<=253 && value.Contains(".") &&
            Uri.CheckHostName(value)==UriHostNameType.Dns &&
            Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9.-]*[a-zA-Z0-9]\z") &&
            value.Split('.').All(x=>x.Length>0 && x.Length<=63 && !x.StartsWith("-") && !x.EndsWith("-"));
    }
    internal void BindApproval(CenterReply plan)
    {
        string origin,scope,via,route,hop;
        if(!plan.Fields.TryGetValue("RuleBase",out origin) || String.IsNullOrEmpty(origin) ||
           !plan.Fields.TryGetValue("RuleScope",out scope) || String.IsNullOrEmpty(scope) ||
           !plan.Fields.TryGetValue("RuleProxy",out via) || !plan.Fields.TryGetValue("RuleRoute",out route) ||
           !plan.Fields.TryGetValue("RuleHop",out hop))
            throw new InvalidDataException("缺少逐项原值和验证条件，请重新试算。");
        if(Origin=="" && Grant=="" && !Busy){
            Origin=origin;Scope=scope;Proxy=via;Route=route;Hop=hop;
        }
        Validate();
        if(Origin!=origin || Scope!=scope || Proxy!=via || Route!=route || Hop!=hop)
            throw new InvalidOperationException("原值、步骤或业务验证条件已变，请重新试算并授权。");
    }
    internal void Validate()
    {
        Guid guid;DateTime time;
        if(!Guid.TryParseExact(Id,"N",out guid) || guid==Guid.Empty ||
            !Guid.TryParseExact(Device,"D",out guid) || guid==Guid.Empty || String.IsNullOrWhiteSpace(Model) ||
            String.IsNullOrWhiteSpace(Name) || !Guid.TryParseExact(Network,"D",out guid) || guid==Guid.Empty)
            throw new InvalidDataException("需要明确网卡和连接中的 Windows 网络标识，仅凭名称不能识别。");
        if(!Regex.IsMatch(Profile??"",@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z") ||
           !Regex.IsMatch(Revision??"",@"\A[A-F0-9]{64}\z") || String.IsNullOrWhiteSpace(Label) ||
           Values==null || (Source!="Profile" && Source!="Bundle") || (Source=="Bundle"? Values.Count!=0:
                Values.Count==0 || Values.Any(p=>(p.Key!="Dns4" && p.Key!="Dns6") || String.IsNullOrWhiteSpace(p.Value))))
            throw new InvalidDataException("请绑定仅调整 DNS 的单卡方案，或已保存的可撤销组合。");
        if(Trigger!="Network" && Trigger!="Daily" && Trigger!="Fault" ||
           Trigger=="Daily" && !DateTime.TryParseExact(At,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out time))
            throw new InvalidDataException("每日时间请按 24 小时制填写，例如 08:30。");
        IPAddress ip;
        if((Gateway!="" && (!IPAddress.TryParse(Gateway,out ip) || ip.AddressFamily!=AddressFamily.InterNetwork || Gateway!=ip.ToString())) ||
           (Gateway6!="" && (!IPAddress.TryParse(Gateway6,out ip) || ip.AddressFamily!=AddressFamily.InterNetworkV6 || ip.ScopeId!=0 || Gateway6!=ip.ToString())))
            throw new InvalidDataException("网关地址无效。");
        if(!HostName(Host) || Port<1 || Port>65535 || Via==null ||
           (Via!="" && (!HostName(Via) || String.Equals(Host,Via,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("请填写完整业务域名和 1 到 65535 的 TCP 端口。代理检查需要另一个域名。");
        RuleHealth.Prefixes(Ranges);
        if(Origin==null || Origin.Length>24000 || Scope==null || Proxy==null || Route==null || Hop==null ||
           Origin=="" && Grant!="" ||
           Origin!="" && (!new[]{"Address","Route","Proxy","Address+Route","Address+Proxy","Route+Proxy","Address+Route+Proxy"}.Contains(Scope) ||
             Source=="Profile" && Scope!="Address" || Scope.Contains("Proxy")!=(Proxy!="") ||
             Scope.Contains("Proxy")!=(Via!="") || Scope.Contains("Route")!=(Route!="") || (Route!="")!=(Hop!="")))
            throw new InvalidDataException("授权缺少原值、步骤或业务验证信息，请重新试算。");
        if(Route!=""){
            var route=RuleHealth.Prefixes(Route).Single();
            if(!IPAddress.TryParse(Hop,out ip) || ip.AddressFamily!=route.Network.AddressFamily)
                throw new InvalidDataException("路由下一跳与目标协议不一致。");
        }
    }
    internal CenterRequest Request(string kind,Adapter target)
    {
        return new CenterRequest("Read",kind,target){Token=Profile,Revision=Revision,RuleKey=Key,Seconds=60,
            RuleSource=Source,RuleBase=Origin,RuleVia=Via,RuleRun=Pending,RuleProof=Proof,RuleLatest=Latest,Stamp=Stamp,CheckTarget=Host,Fields=new Dictionary<string,string>(Values)};
    }
}

internal sealed class RuleBook
{
    public int Version=1;
    public string Owner="";
    public bool Paused;
    public List<NetworkRule> Rules=new List<NetworkRule>();
    internal static string User {get{using(var id=WindowsIdentity.GetCurrent())return id.User.Value;}}
#if WNT_ISOLATED_WRITES
    private const string FileName="rules-lab";
#else
    private const string FileName="rules";
#endif
    internal static RuleBook Load(bool recover=true)
    {
        if(File.Exists(Path.Combine(AppStorage.Data,FileName+".bin"))){
            AppStorage.AssertPrivate(AppStorage.Home);AppStorage.AssertPrivate(AppStorage.Data);
        }
        string value=AppStorage.Load(AppStorage.Data,FileName);
        return Parse(value,User,recover);
    }
    internal static RuleBook Parse(string value,string owner,bool recover=true)
    {
        if(value==null)return new RuleBook{Owner=owner};
        var book=new JavaScriptSerializer().Deserialize<RuleBook>(value);
        if(book==null || book.Version!=1 || book.Owner!=owner || book.Rules==null || book.Rules.Count>32 ||
            book.Rules.Any(x=>x==null) || book.Rules.Select(x=>x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=book.Rules.Count)
            throw new InvalidDataException("规则文件的版本、账户或内容不一致，已停止处理。");
        foreach(var item in book.Rules){
            if(item.Origin=="" && (!String.IsNullOrEmpty(item.Grant) || !String.IsNullOrEmpty(item.Proof))){
                item.Grant=item.Proof=item.Latest="";item.Paused=true;
                item.LastResult="旧授权未包含原值。请重新试算和逐条授权。";
            }
            item.Validate();
            if(item.LastUtc<0 || item.LastUtc>DateTime.MaxValue.Ticks || item.Grant==null || item.Proof==null || item.Latest==null || (item.Proof=="")!=(item.Latest=="") || item.Pending==null || item.Stamp==null ||
               item.Busy && (!Regex.IsMatch(item.Pending,@"\A[a-f0-9]{32}\z") || !Regex.IsMatch(item.Stamp,@"\A[A-F0-9]{64}\z")))
                throw new InvalidDataException("规则的恢复信息不完整。");
            if(recover && item.Busy){
                item.Paused=true;
                if(item.LastResult==null || !item.LastResult.StartsWith(NetworkRule.ReviewNeeded,StringComparison.Ordinal))
                    item.LastResult="上次操作未完成，请核对备份与还原。";
            }
            if(!item.Granted && (item.Grant!="" || item.Proof!="")){
                item.Grant=item.Proof=item.Latest="";item.Paused=true;item.LastResult="规则已变化，请重新试算和授权。";
            }
        }
        return book;
    }
    internal void Save()
    {
        if(Owner!=User)throw new UnauthorizedAccessException("Windows 用户已变化，已停止。");
        string text=new JavaScriptSerializer().Serialize(this);
        Parse(text,Owner);
        AppStorage.Save(AppStorage.Data,FileName,text);
        if(AppStorage.Load(AppStorage.Data,FileName)!=text)throw new IOException("规则保存后读回不一致，已暂停。");
    }
    internal bool HasConflict(NetworkRule rule)
    {
        return Rules.Any(x=>!String.Equals(x.Id,rule.Id,StringComparison.OrdinalIgnoreCase) && !x.Paused && x.Granted &&
            ((String.Equals(x.Device,rule.Device,StringComparison.OrdinalIgnoreCase) && String.Equals(x.Network,rule.Network,StringComparison.OrdinalIgnoreCase)) ||
             (rule.Proxy!="" && x.Proxy!="") || (rule.Route!="" && x.Route!="" && RoutesOverlap(x,rule))));
    }
    private static bool RoutesOverlap(NetworkRule a,NetworkRule b)
    {
        var x=RuleHealth.Prefixes(a.Route).Single();var y=RuleHealth.Prefixes(b.Route).Single();
        return x.Contains(y.Network) || y.Contains(x.Network);
    }
    internal bool PauseConflicts()
    {
        // Snapshot the whole set before pausing anything: otherwise the last rule
        // silently wins. Include daily/fault triggers even when they are not due.
        var conflicts=Rules.Where(x=>!x.Paused && x.Granted && HasConflict(x)).ToArray();
        foreach(var r in conflicts){
            r.Paused=true;r.LastResult="网卡、路由或代理的执行范围冲突，相关规则均已暂停。请明确恢复一条。";
        }
        return conflicts.Length!=0;
    }
}

// One named service. Validate every DNS answer and the actual selected local
// source before any TCP connection. No ICMP dependency and no public fallback.
internal static class RuleHealth
{
    internal static ExitRow[] Prefixes(string value)
    {
        var entries=(value??"").Split(new[]{' ', ',', '，', ';'},StringSplitOptions.RemoveEmptyEntries);
        if(entries.Length==0 || entries.Length>8)throw new InvalidDataException("请填写 1 至 8 个预期业务网段。");
        return entries.Select(x=>{
            string[] pair=x.Split('/');int length;IPAddress ip;
            if(pair.Length!=2 || pair[0].Contains("%") || !IPAddress.TryParse(pair[0],out ip) ||
                ip.AddressFamily==AddressFamily.InterNetwork && ip.ToString()!=pair[0] ||
                !Int32.TryParse(pair[1],NumberStyles.None,CultureInfo.InvariantCulture,out length) ||
                length<1 || length>ip.GetAddressBytes().Length*8 || !Routable(ip))
                throw new InvalidDataException("业务网段请用 CIDR 格式，不能是默认路由或特殊地址。");
            byte[] bits=ip.GetAddressBytes();
            for(int i=length;i<bits.Length*8;i++)if((bits[i/8] & (128>>(i%8)))!=0)
                throw new InvalidDataException("网段必须填写网络地址。单台主机请用 /32 或 /128。");
            return new ExitRow{Network=ip,Length=length};
        }).ToArray();
    }
    private static bool Routable(IPAddress ip)
    {
        if(ip==null || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))return false;
        byte[] a=ip.GetAddressBytes();
        if(a.Length==4)return a[0]>0 && a[0]<224 && !(a[0]==169 && a[1]==254);
        return !ip.IsIPv4MappedToIPv6 && !ip.IsIPv6Multicast && !ip.IsIPv6LinkLocal && ip.ScopeId==0;
    }
    internal static void Check(NetworkRule rule,IPAddress[] answers,int index,Func<IPAddress,ExitRow> path,
        Func<IPAddress,IPAddress,int,bool> connect)
    {
        ExitRow[] ranges=Prefixes(rule.Ranges);
        if(answers==null || answers.Length==0 || answers.Length>8 ||
           answers.Any(ip=>!Routable(ip) || !ranges.Any(x=>x.Contains(ip))))
            throw new InvalidOperationException("解析结果为空、过多或超出预期业务网段。");
        var paths=answers.Select(ip=>path(ip)).ToArray();
        if(paths.Any(x=>x==null || x.Index!=index || !Routable(x.Source)))
            throw new InvalidOperationException("业务出口或源地址与预期网卡不符。");
        CheckRoute(rule,answers,paths);
        for(int i=0;i<answers.Length;i++){
            if(!connect(paths[i].Source,answers[i],rule.Port))throw new InvalidOperationException("指定的业务服务未通过 TCP 验证。");
            var now=path(answers[i]);
            if(now==null || now.Index!=index || !paths[i].Source.Equals(now.Source) || !Object.Equals(paths[i].Hop,now.Hop) ||
                   now.Length!=paths[i].Length || !Object.Equals(now.Network,paths[i].Network))
                throw new InvalidOperationException("验证过程中出口发生改变。");
        }
    }
    private static void CheckRoute(NetworkRule rule,IPAddress[] ips,ExitRow[] paths)
    {
        if(rule.Route=="")return;
        var target=Prefixes(rule.Route).Single();
        var hop=IPAddress.Parse(rule.Hop);
        for(int i=0;i<ips.Length;i++){
            var p=paths[i];
            if(!target.Contains(ips[i]) || p.Length!=target.Length || !target.Network.Equals(p.Network) || !hop.Equals(p.Hop))
                throw new InvalidOperationException("业务流量未按指定目标网段和下一跳转发。");
        }
    }
    internal static void CheckProxySettings(NetworkRule rule,string[] lan)
    {
        // Check WinINet flags before asking the runtime for its system proxy.
        // Do not evaluate a PAC file or perform discovery on a stale rule.
        if(lan==null || lan.Length!=4 || lan[0]!="3" || lan[1]!=rule.Proxy || !String.IsNullOrEmpty(lan[3]) ||
           !Regex.IsMatch(lan[2]??"",@"\A[0-9A-Za-z.-]+(;[0-9A-Za-z.-]+)*\z"))
            throw new InvalidOperationException("当前用户的固定代理已变化，请重新核对。");
        var bypass=lan[2].Split(';');
        if(!bypass.Contains(rule.Host,StringComparer.OrdinalIgnoreCase) || bypass.Contains(rule.Via,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("业务域名与直连例外不一致。");
    }
#if !NETWORK_DEMO
    private static Uri ProbeAddress(string host,int port)
    {
        return new UriBuilder(port==443?"https":"http",host,port,"/").Uri;
    }
    private static void CheckProxy(NetworkRule r,int index,Stopwatch budget)
    {
        if(r.Proxy=="")return;
        CheckProxySettings(r,SystemProxy.ReadLan());
        var proxy=WebRequest.GetSystemWebProxy();
        var end=new Uri("http://"+r.Proxy+"/");
        var direct=ProbeAddress(r.Host,r.Port);var via=ProbeAddress(r.Via,r.Port);
        IPAddress ip;
        if(!IPAddress.TryParse(end.Host,out ip) || !Routable(ip))
            throw new InvalidOperationException("无法核对内网代理的地址。");
        var path=NativeInventory.SystemPath(ip);
        if(path==null || path.Index!=index || !Routable(path.Source))
            throw new InvalidOperationException("代理出口或源地址不符合授权网卡。");
        foreach(var uri in new[]{direct,via}){
            bool through=uri==via;
            if(proxy.IsBypassed(uri)==through || !Object.Equals(proxy.GetProxy(uri),through?end:uri))
                throw new InvalidOperationException("当前用户的代理或直连例外未生效。");
            // Freeze the just-verified path. Never attach credentials or follow a redirect.
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.Method="HEAD";request.AllowAutoRedirect=false;request.KeepAlive=false;
            request.UseDefaultCredentials=false;request.Credentials=null;request.PreAuthenticate=false;
            request.Proxy=through?new WebProxy(end,false):null;
            request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.BypassCache);
            int left=17000-(int)budget.ElapsedMilliseconds;
            if(left<200)throw new TimeoutException("业务代理验证超时。");
            request.Timeout=request.ReadWriteTimeout=Math.Min(left,3000);
            try{
                using(var response=(HttpWebResponse)request.GetResponse()){
                    if((int)response.StatusCode<200 || (int)response.StatusCode>=400)
                        throw new InvalidOperationException("代理或直连检查未返回成功状态。");
                }
            }catch(WebException e){
                if(e.Response!=null)e.Response.Close();
                throw new InvalidOperationException(through?"代理路径请求失败。":"绕过代理的直连请求失败。");
            }
        }
        CheckProxySettings(r,SystemProxy.ReadLan());
        var now=NativeInventory.SystemPath(ip);
        if(now==null || now.Index!=index || !path.Source.Equals(now.Source) || !Object.Equals(path.Hop,now.Hop))
            throw new InvalidOperationException("验证时代理出口发生变化。");
    }
    internal static void Verify(NetworkRule rule,int index)
    {
        var budget=Stopwatch.StartNew();
        try{
            var resolving=Dns.GetHostAddressesAsync(rule.Host+".");
            if(!resolving.Wait(4500))throw new TimeoutException("业务域名解析超时。");
            Check(rule,resolving.Result.Distinct().ToArray(),index,NativeInventory.SystemPath,(local,remote,port)=>{
                using(var client=new TcpClient(new IPEndPoint(local,0))){
                    int remaining=11000-(int)budget.ElapsedMilliseconds;
                    return remaining>0 && client.ConnectAsync(remote,port).Wait(Math.Min(2500,remaining)) && client.Connected;
                }
            });
            CheckProxy(rule,index,budget);
        }catch(AggregateException){throw new InvalidOperationException("业务域名解析或 TCP 连接未通过。");}
    }
#endif
}

internal sealed class RuleLink
{
    internal string Network="",Gateway="",Gateway6="",Wifi="";
    internal void BindGateways(IEnumerable<IPAddress> candidates)
    {
        string v4="",v6="";
        foreach(var ip in candidates){
            if(ip==null || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || IPAddress.IsLoopback(ip) || ip.IsIPv6Multicast)
                throw new InvalidOperationException("无法核实当前网关，请手动选择方案。");
            string address=ip.ToString().Split('%')[0];
            bool ipv4=ip.AddressFamily==AddressFamily.InterNetwork;
            string found=ipv4?v4:v6;
            if(found!="" && found!=address)throw new InvalidOperationException("同一协议有多个网关，请手动核对后应用。");
            if(ipv4)v4=address;else v6=address;
        }
        Gateway=v4;Gateway6=v6;
    }
    internal void Match(NetworkRule rule,Adapter card)
    {
        if(card==null || rule.Device!=card.Id.ToString("D") || rule.Model!=card.Description || rule.Name!=card.Name)
            throw new InvalidOperationException("网卡或设备身份已改变。");
        if(String.IsNullOrEmpty(Network) || Network!=rule.Network)
            throw new InvalidOperationException("Windows 网络标识已改变或无法核实，原授权不适用。请核实当前网络并手动处理。");
        if(Gateway!=rule.Gateway || Gateway6!=rule.Gateway6)
            throw new InvalidOperationException("当前网关与授权时不同，请核对 IPv4 和 IPv6 网关。");
        if(Wifi!=rule.Wifi)
            throw new InvalidOperationException("当前无线网络与授权时不同，请核对连接。");
    }
#if !NETWORK_DEMO
    internal static RuleLink Read(Adapter card)
    {
        if(card==null)throw new InvalidOperationException("请选择在线网卡。");
        var live=NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(x=>String.Equals(x.Id.Trim('{','}'),card.Id.ToString("D"),StringComparison.OrdinalIgnoreCase));
        if(live==null || live.OperationalStatus!=OperationalStatus.Up || live.Name!=card.Name || live.Description!=card.Description)
            throw new InvalidOperationException("目标网卡离线或设备身份已变化。");
        var props=live.GetIPProperties();
        int index=live.Supports(NetworkInterfaceComponent.IPv4)?props.GetIPv4Properties().Index:props.GetIPv6Properties().Index;
        if(index<1 || index.ToString(CultureInfo.InvariantCulture)!=card.Index)throw new InvalidOperationException("接口索引已改变。");
        var id=NetworkIdentity.Get(card.Id,null);
        if(id==Guid.Empty)throw new InvalidOperationException("Windows 未能确认唯一网络身份。");
        var link=new RuleLink{Network=id.ToString("D")};
        if(live.NetworkInterfaceType==NetworkInterfaceType.Wireless80211){
            var wifi=LocalSignals.Connection(card.Id);
            if(wifi==null || String.IsNullOrWhiteSpace(wifi.Name))throw new InvalidOperationException("不能确认当前 Wi-Fi，请检查定位与无线访问权限。");
            link.Wifi=wifi.Name;
        }
        link.BindGateways(props.GatewayAddresses.Select(g=>g.Address));
        return link;
    }
#endif
}

public static class RuleAccess
{
#if !NETWORK_DEMO
    // Treat uncertain remote control, inbound connections and non-console sessions as manual-only.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();
    internal static void RequireConsole()
    {
        if(!AdminDraft.Elevated)throw new UnauthorizedAccessException("当前会话无管理员权限。请手动以管理员身份启动并重新确认。");
        using(var process=Process.GetCurrentProcess()){
            if(System.Windows.Forms.SystemInformation.TerminalServerSession || (uint)process.SessionId!=WTSGetActiveConsoleSessionId())
                throw new InvalidOperationException("当前为远程或非控制台会话，仅允许手动操作。");
        }
        var tcp=IPGlobalProperties.GetIPGlobalProperties();
        var listeners=new HashSet<int>(tcp.GetActiveTcpListeners().Select(x=>x.Port));
        int[] management={22,3389,5900,5985,5986};
        if(tcp.GetActiveTcpConnections().Any(x=>x.State==TcpState.Established && !IPAddress.IsLoopback(x.RemoteEndPoint.Address) &&
            (listeners.Contains(x.LocalEndPoint.Port) || management.Contains(x.LocalEndPoint.Port) || management.Contains(x.RemoteEndPoint.Port))))
            throw new InvalidOperationException("检测到入站或远程管理连接。为保护当前会话，请手动操作。");
    }
    public static void Verify(string key,string id,string profile,string revision,string stamp,string run,string proof,string latest,string index,
        string source,string origin,string host,string via,string name,string model)
    {
        if(!ValidationPolicy.RuleExecution)throw new UnauthorizedAccessException("本构建仅开放规则试算。");
        var book=RuleBook.Load(false);
        var item=book.Rules.SingleOrDefault(x=>x.Key==key);
        if(book.Paused || item==null || item.Paused || !item.Granted || !item.Busy || item.Device!=id || item.Profile!=profile ||
           item.Revision!=revision || item.Stamp!=stamp || item.Pending!=run || item.Proof!=proof || item.Latest!=latest ||
           item.Source!=source || item.Origin!=origin || item.Host!=host || item.Via!=via || item.Name!=name || item.Model!=model ||
           book.HasConflict(item) || book.Rules.Any(x=>x!=item && x.Busy))
            throw new UnauthorizedAccessException("本次授权、目标或待执行记录不一致，已停止。");
        RequireConsole();
        var card=new Adapter{Id=Guid.Parse(id),Name=item.Name,Description=item.Model,Index=index};
        RuleLink.Read(card).Match(item,card);
    }
#endif
}

// Event state is persisted with each accepted event, before dispatch. A change
// observed while a transaction is running cannot enqueue a second write.
internal sealed class RuleEvents
{
    private readonly Dictionary<string,Tuple<string,long>> failures=new Dictionary<string,Tuple<string,long>>();
    internal void ResetFailures(){failures.Clear();}
    internal static bool Ready(NetworkRule r,DateTime now)
    {
        return !r.Paused && !r.Busy && (r.LastUtc==0 || now.ToUniversalTime().Ticks-r.LastUtc>=TimeSpan.FromMinutes(5).Ticks);
    }
    internal bool Observe(NetworkRule r,DateTime now,bool matched,Func<bool> healthy)
    {
        if(!matched){r.Observed="";failures.Remove(r.Id);return false;}
        if(!Ready(r,now))return false;
        string id;
        if(r.Trigger=="Daily"){
            if(now.ToString("HH:mm",CultureInfo.InvariantCulture)!=r.At)return false;
            id="D"+now.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
            if(r.LastEvent==id)return false;
        } else if(r.Trigger=="Fault"){
            if(healthy()){failures.Remove(r.Id);r.Observed="";return false;}
            if(r.Observed=="fault")return false;
            // Missed polls (suspend, pause, clock changes) break a consecutive pair.
            Tuple<string,long> sample;
            long tick=now.ToUniversalTime().Ticks;
            string key=r.Key;
            if(!failures.TryGetValue(r.Id,out sample) || key!=sample.Item1 ||
               tick<sample.Item2 || tick-sample.Item2>TimeSpan.FromMinutes(2).Ticks){
                failures[r.Id]=Tuple.Create(key,tick);return false;
            }
            if(tick-sample.Item2<TimeSpan.FromSeconds(45).Ticks)return false;
            failures.Remove(r.Id);
            r.Observed="fault";id="F"+now.ToUniversalTime().Ticks;
        }else{
            if(r.Observed==r.Network)return false;
            r.Observed=r.Network;id="N"+now.ToUniversalTime().Ticks;
        }
        r.LastEvent=id;r.LastUtc=now.ToUniversalTime().Ticks;return true;
    }
}

internal sealed class RuleRunner
{
    internal readonly RuleBook Book;
    private readonly Action persist,authority;
    private readonly Action<NetworkRule,Adapter> match,verify;
    private readonly Func<bool> stopping;
    private readonly Func<NetworkRule,CenterReply,int,bool> confirm;
    internal RuleRunner(RuleBook book,Action save,Action authorize,Action<NetworkRule,Adapter> check,
        Action<NetworkRule,Adapter> validate,Func<bool> stop,Func<NetworkRule,CenterReply,int,bool> keep)
    {
        Book=book;persist=save;authority=authorize;match=check;verify=validate;stopping=stop;confirm=keep;
    }
    private void Require(NetworkRule r,Adapter card,string key)
    {
        if(stopping() || Book.Paused || r.Paused || !r.Granted || r.Key!=key || !Book.Rules.Contains(r) ||
           Book.Rules.Any(x=>x!=r && x.Busy))throw new InvalidOperationException("授权已暂停或另有事务需要复核。");
        if(Book.HasConflict(r))throw new InvalidOperationException("网卡、内网路由或代理存在重叠授权。请明确保留一条。");
        authority();match(r,card);
    }
    internal CenterReply Inspect(NetworkRule r,Adapter card,ICenterTransport channel)
    {
        r.Validate();
        match(r,card);
        var q=r.Request("RulePlan",card);
        var p=channel.Send(q,null);
        p.Check(q);
        if(!p.Reversible || (p.Status!="已符合" && p.Status!="有差异") ||
           !Regex.IsMatch(p.Stamp??"",@"\A[A-F0-9]{64}\z") || String.IsNullOrWhiteSpace(p.Detail))
            throw new InvalidDataException("缺少可还原的完整差异。");
        r.BindApproval(p);
        return p;
    }
    internal void Run(NetworkRule r,Adapter card,ICenterTransport channel)
    {
        string key=r.Key;
        if(stopping() || Book.Paused || r.Paused || r.Busy || !Book.Rules.Contains(r))return;
        bool sent=false;
        try{
            if(!r.Granted && (r.Proof!="" || r.Grant!="")){
                r.Withdraw();throw new InvalidOperationException("规则内容已变化，请重新授权。");
            }
            if(r.Granted)Require(r,card,key);
            var plan=Inspect(r,card,channel);
            if(plan.Status=="已符合"){
                if(r.Granted){Require(r,card,key);verify(r,card);}
                r.LastResult=r.Trigger=="Fault"?"业务服务连续检查失败。配置已符合目标，请排查业务连接。":"已符合目标，未写入。";return;
            }
            if(!r.Granted){r.LastResult="匹配成功，仅提示。打开规则可试算差异。";return;}
            Require(r,card,key);
            r.Pending=Guid.NewGuid().ToString("N");r.Stamp=plan.Stamp;
            r.LastResult="执行中，正在等待回执。";persist();
            Require(r,card,key);
            var q=r.Request("RuleApply",card);q.Mode="Apply";
            bool first=r.Proof=="",approved=false,answered=false;
            string why="";
            sent=true;
            var result=channel.Send(q,prompt=>{
                var watch=Stopwatch.StartNew();
                bool keep=false;
                try{
                    if(answered || prompt.Seconds!=q.Seconds)throw new InvalidDataException("确认时限异常。");
                    answered=true;
                    Require(r,card,key);
                    verify(r,card);
                    Require(r,card,key);
                    int left=q.Seconds-2-(int)Math.Ceiling(watch.Elapsed.TotalSeconds);
                    if(left<=0)throw new TimeoutException("验证超时。");
                    if(first){
                        long limit=watch.ElapsedMilliseconds+left*1000L;
                        bool retain=confirm(r,plan,left);
                        if(watch.ElapsedMilliseconds>=limit)throw new TimeoutException("保留确认超时。");
                        if(!retain){why="尚未手动确认保留。";return;}
                    }
                    Require(r,card,key);
                    if(first)verify(r,card);
                    Require(r,card,key);
                    if(watch.Elapsed.TotalSeconds>=q.Seconds-1)throw new TimeoutException("保留确认超时。");
                    keep=true;
                }catch(Exception e){why=e.GetBaseException().Message;}
                finally{approved=channel.Decide(keep) && keep;}
            });
            result.Check(q);
            bool rollback=result.Status=="已回滚";
            if(!Regex.IsMatch(result.Token??"",@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z") ||
                result.MissingReceipt || !rollback && (!answered || !approved))
                throw new InvalidDataException("未取得完整回执，请检查备份与还原。");
            var proof=r.Request(rollback?"RuleRollback":"RuleReceipt",card);proof.RuleProof=result.Token;
            var receipt=channel.Send(proof,null);receipt.Check(proof);
            if(receipt.Status!="已核实" || receipt.Token!=result.Token || receipt.Stamp!=plan.Stamp)
                throw new InvalidDataException("原始回执或读回不一致，请手动复核。");
            if(rollback){
                r.Paused=true;r.Pending=r.Stamp="";
                r.LastResult=why+"已回滚，规则暂停。";return;
            }
            Require(r,card,key);
            if(first)r.Proof=result.Token;
            r.Latest=result.Token;r.Pending=r.Stamp="";
            r.LastResult=(first?"首次手动保留":"业务验证通过，已自动保留")+" · "+result.Token;
        }catch(Exception e){
            r.Paused=true;
            if(!sent)r.Pending=r.Stamp="";
            r.LastResult=(r.Busy?NetworkRule.ReviewNeeded:"规则已暂停。")+e.GetBaseException().Message;
        }finally{
            try{persist();}catch{
                r.Paused=true;Book.Paused=true;
                if(sent){r.Grant=r.Proof=r.Latest="";}
                throw new IOException("无法核实规则记录，已暂停全部规则。请检查存储与操作历史。");
            }
        }
    }
}
