using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

// No Windows provider, file, network or production write worker is linked into the demo.
internal sealed class SampleCenter : ICenterTransport
{
    private readonly List<CenterItem> groups=new List<CenterItem>();
    private readonly List<CenterItem> profiles=new List<CenterItem>();
    private readonly List<CenterItem> saved=new List<CenterItem>();
    private readonly ManualResetEventSlim gate=new ManualResetEventSlim();
    internal int RouteReads;
    internal CenterItem[] Profiles {get{return profiles.ToArray();}}
    private bool keep;
    private static Dictionary<string,string> Fields(params string[] parts)
    {
        var f=new Dictionary<string,string>();
        for(int i=0;i<parts.Length;i+=2) f.Add(parts[i],parts[i+1]);
        return f;
    }
    private static CenterItem Item(string title,params string[] parts)
    {
        return new CenterItem {Title=title,Values=Fields(parts)};
    }
    private static Dictionary<string,string> Address()
    {
        return Fields("Mode4","static","Ip4","192.0.2.8/24,192.0.2.12/24","Gw4","192.0.2.1@10","Dns4","192.0.2.53",
            "Mode6","keep","Dns6","keep");
    }
    private CenterItem Snapshot(string title,string type,string id) {
        return new CenterItem{Title=title,Token=id,Values=Fields("Type",type,"Pinned",type=="Initial"?"True":"False","Stamp","2026-12-25 20:30:00")};
    }
    internal SampleCenter()
    {
        saved.Add(Snapshot("已确认可用   ·   2026-12-25 20:30:00","Good","good"));
        saved.Add(Snapshot("★ 初始配置   ·   2026-12-24 18:12:21","Initial","init"));
        profiles.Add(new CenterItem {Title="实验室有线",Token="demo-lab",Values=Address(),Meta=Fields("Binding","11111111-1111-4111-8111-111111111111","Favorite","yes")});
        profiles.Add(new CenterItem {Title="校园网 · 自动",Token="demo-wifi",Values=Fields("Mode4","auto","Dns4","auto")});
    }
    public void Prepare() {}
    public CenterReply Send(CenterRequest r,Action<CenterWait> pending)
    {
        r.Validate();
        var reply=new CenterReply {Info="模拟结果 · 没有读取或修改系统网络。"};
        if(r.Kind=="EffectiveDns"){reply.Info="示例域规则 → 192.0.2.53";return reply;}
        if(r.Kind=="Wifi" && r.Mode=="Read"){
            reply.Items=new[]{Item("1    实验室网络    ·    自动连接","Profile","实验室网络","Connection","auto","Order","1"),
                Item("2    访客网络    ·    手动连接","Profile","访客网络","Connection","manual","Order","2"),Item("3    组织网络    ·    策略只读")};
            reply.Info="3 份已保存的无线配置。当前未连接。";return reply;
        }
        if(r.Kind=="Offload"){
            reply.Info="示例设备 · 驱动版本 10.3 · 不自动重启网卡";
            reply.Items=new[]{"RSS · 已配置开启 · 4 队列","RSC · IPv4 · 已生效","RSC · IPv6 · 未生效","LSO v2 · IPv4 · 已配置开启","LSO v2 · IPv6 · 已配置关闭","LSO v1 · IPv4 · 不可用"}
                .Select((v,i)=>new CenterItem{Title=v,Detail=i==2?"驱动报告 NDISCompatibility。当前只读。":"仅作演示，不修改驱动。",Meta=Fields("Offload","demo")}).ToArray();
            reply.Items[0].Values=Fields("Property","*RSS","Value","启用");reply.Items[0].Options=new[]{"启用","禁用"};
            return reply;
        }
        if(r.Kind=="BundleMatch"){reply.Info="模拟比对 · "+groups.Count+" 个组合";reply.Detail=String.Join("\r\n",groups.Select(x=>x.Title+" · 模拟匹配"));return reply;}
        if(r.Kind=="Bundle" && r.Mode=="Read"){reply.Items=groups.ToArray();return reply;}
        if(r.Kind=="Bundle" && r.Mode=="Delete"){groups.RemoveAll(x=>x.Token==r.Token);return reply;}
        if(r.Kind=="Bundle" && r.Mode=="Save"){
            groups.RemoveAll(x=>x.Token==r.Token);
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            reply.Token=String.IsNullOrEmpty(r.Token)?Guid.NewGuid().ToString():r.Token;
            reply.Stamp=Guid.NewGuid().ToString();
            groups.Add(new CenterItem{Token=reply.Token,Title=r.Label,Meta=Fields("Group",r.Group,"Favorite",r.Favorite,"Hotkey",r.Hotkey,"Kind","Bundle","Steps",json.Serialize(r.Steps),"Revision",reply.Stamp)});return reply;
        }
        if(r.Mode=="Pin") {
            var snap=saved.First(x=>x.Token==r.Token);
            snap.Values["Pinned"]=snap.Get("Pinned")=="True"?"False":"True";reply.Token=snap.Token;return reply;
        }
        if(r.Mode=="Save" && r.Kind=="Snapshots") {
            reply.Token=Guid.NewGuid().ToString();saved.Insert(0,Snapshot(r.Label,"Manual",reply.Token));return reply;
        }
        if(r.Mode=="Save" && r.Kind=="Tracking")return reply;
        if(r.Mode=="Save") {
            reply.Token=String.IsNullOrEmpty(r.Token)?Guid.NewGuid().ToString():r.Token;
            var p=new CenterItem {Title=r.Label,Values=r.Fields,Token=reply.Token,Meta=Fields("MatchGateway",r.MatchGateway,"MatchNetwork",r.MatchNetwork,"Icon",r.Icon,"Tint",r.Tint,"Favorite",r.Favorite,"Hotkey",r.Hotkey,"Group",r.Group,"Wifi",r.Wifi,"Rank",r.Rank,"Binding",r.Binding,"Revision",Guid.NewGuid().ToString())};
            int i=profiles.FindIndex(x=>x.Token==r.Token);if(i>=0)profiles[i]=p;else profiles.Add(p);
            reply.Info="已在本窗口保存模拟方案。";return reply;
        }
        if(r.Mode=="Delete") { profiles.RemoveAll(p=>p.Token==r.Token); reply.Info="已移除模拟方案。";return reply; }
        if(r.Mode=="Read") {
            switch(r.Kind) {
                case "Profiles":reply.Items=profiles.ToArray();reply.Fields=Address();break;
                case "Snapshots":reply.Items=saved.ToArray();break;
                case "SnapshotDetail":
                    reply.Fields=Address();reply.Fields.Remove("Mode6");reply.Fields.Remove("Dns6");
                    if(r.Token=="init")reply.Fields["Dns4"]="auto";
                    reply.Token=r.Token;
                    reply.Detail=saved.First(x=>x.Token==r.Token).Title+"\r\n"+ProfileFiles.Describe(reply.Fields);
                    reply.Items=new[]{Item("198.51.100.0/24 → 192.0.2.1    ·    9","Dest","198.51.100.0/24","Hop","192.0.2.1","Lifetime","persistent","Cost","9")};break;
                case "Gateways":reply.Detail="IPv4    2 条默认路由 · 存在多个候选\r\n以太网 → 192.0.2.1    总跃点 15\r\nWi-Fi → 198.51.100.1    总跃点 35";break;
                case "Tracking":reply.Items=new[]{new CenterItem{Title="待同步    ·    198.51.100.0/24",Token="plan",Detail="当前 DHCP 网关    192.0.2.1",Meta=Fields("Revision","a","Status","待同步")}};break;
                case "Address":
                    reply.Fields=Address();
                    if(r.Fields.ContainsKey("Capture")) reply.Detail=r.Name+"\r\nIPv4 地址    "+reply.Fields["Ip4"]+"\r\n网关    "+reply.Fields["Gw4"]+"\r\nDNS    "+reply.Fields["Dns4"]+"\r\nIPv6    保持现状";
                    break;
                case "Device":reply.Fields=Fields("Control","Power","Value","on");break;
                case "RouteLookup":reply.Detail="查询目标    "+r.Fields["Address"]+"\r\n系统出口    以太网 · 接口 14\r\n源地址        192.0.2.8\r\n匹配网段    0.0.0.0/0\r\n下一跳        192.0.2.1\r\n总跃点        15（路由 10 + 接口 5）";break;
                case "Route":
                    RouteReads++;
                    reply.Items=new[]{Item("0.0.0.0/0  →  192.0.2.1     ·    10    ·    永久","Dest","0.0.0.0/0","Hop","192.0.2.1","Lifetime","persistent","Cost","10"),
                        Item("2001:db8::/48  →  fe80::1     ·    15    ·    当前","Dest","2001:db8::/48","Hop","fe80::1","Lifetime","active","Cost","15"),
                    Item("198.51.100.0/24  →  192.0.2.1     ·    9    ·    永久","Dest","198.51.100.0/24","Hop","192.0.2.1","Lifetime","persistent","Cost","9"),
                    new CenterItem{Title="192.0.2.255/32 → 0.0.0.0  ·  Local · 只读",Detail="系统路由，仅供查看"}};
            for(int i=0;i<reply.Items.Length;i++){
                var row=reply.Items[i];row.Score=new[]{"15","20","14","260"}[i];
                row.Meta=Fields("Dest",i==3?"192.0.2.255/32":row.Get("Dest"),"Hop",i==3?"0.0.0.0":row.Get("Hop"),
                    "Cost",i==3?"256":row.Get("Cost"),"Scope",i==3?"只读":i==1?"当前":"永久","Source",i==3?"Local":"NetMgmt");
            }break;
                case "AdapterOptions":
                    reply.Items=new[]{Item("连接专用 DNS 后缀    ·    lab.example","Property","Suffix","Value","lab.example"),
                        new CenterItem{Title="魔术包唤醒    ·    已启用",Values=Fields("Property","WakeOnMagicPacket","Value","Enabled"),Options=new[]{"Enabled","Disabled"}}};
                    reply.Detail="DHCP 租约    12:00 → 18:00    ·    IPv6 路由发现已启用";break;
                case "Driver":reply.Items=new[]{
                new CenterItem {Title="节能以太网    ·    开启",Values=Fields("Property","Energy","Value","开启"),Options=new[]{"开启","关闭"}},
                new CenterItem {Title="VLAN ID    ·    20",Values=Fields("Property","VlanId","Value","20"),Meta=Fields("Editor","Vlan","Range","VLAN ID 范围 0–4094，步长 1。")},
                new CenterItem {Title="VLAN ID    ·    只读",Detail="无法确认当前 ID。"}
            };break;
                case "Stack":reply.Items=new[]{Item("IPv4 · 跃点    5","Property","Metric4","Value","5"),Item("IPv6 · 主机模型    强主机","Property","Host6","Value","strong"),new CenterItem{Title="IPv6 DNS  ·  不可用",Detail="此协议没有可用接口。"}};break;
                case "Proxy":reply.Items=new[]{Item("Windows 用户代理 / PAC","Layer","Lan","AutoDetect","on","Manual","off","Server","127.0.0.1:7890","Bypass","<local>","UsePac","off","Pac","","Direct","on"),
                    Item("用户 · HTTP_PROXY","Layer","User","EnvType","Absent","EnvName","HTTP_PROXY","EnvValue","")};reply.Detail="Git、npm、pip · 未检出独立代理。";break;
                case "Dot":reply.Fields=Fields("Dot","no");break;
                case "DnsCache":reply.Items=new[]{Item("example.org    A    192.0.2.1    TTL 120 秒")};break;
                case "Doh":reply.Items=new[]{Item("192.0.2.53   ·   仅加密","Resolver","192.0.2.53","Template","https://resolver.example/dns-query","Upgrade","on","Fallback","off")};break;
                case "Domain":reply.Items=new[]{Item(".lab.example   →   192.0.2.53","Domain",".lab.example","Servers","192.0.2.53","Rule","set")};break;
                case "Port":reply.Items=new[]{Item("127.0.0.1 / 8000  →  192.0.2.8 / 80","Listen","127.0.0.1","Port","8000","Remote","192.0.2.8","Other","80","Rule","set")};break;
                case "Firewall":reply.Items=new[]{Item("本地子网 · TCP 8000","Port","8000","Transport","TCP","Rule","set")};break;
                case "OldDevice":reply.Items=new[]{new CenterItem {Title="USB 千兆网卡 · 已拔除",Detail="旧设备实例 · 仅演示",Values=Fields("Reference","demo")}};break;
            case "ReviewChange":
                reply.Token=r.Token;reply.Stamp=new string('B',64);reply.Fields=Fields("Decision",r.Token=="second"?"补记·现值符合目标":"");
                reply.Items=new[]{Item("IPv4 DNS","Original","自动","Target","192.0.2.53","Current","192.0.2.99","State","其他变化"),
                    Item("IPv4 地址","Original","自动","Target","192.0.2.8/24","Current","192.0.2.8/24","State","符合记录目标")};break;
            case "SnapshotSurvey":
                reply.Items=new[]{Item("以太网 · IPv4 DNS","Original","自动","Current","192.0.2.99","State","其他变化")};
                reply.Detail="以太网 · 1 项不同\r\nWLAN · 无差异";break;
                case "HistoryDetail":reply.Token=r.Token;reply.Detail="第二行 · 失败原因示例";break;
                case "History":reply.Items=new[]{new CenterItem {Title="第 1 步  ·  IP 地址与 DNS  ·  以太网  ·  已核实",Detail="原值    自动获取\r\n新值    192.0.2.8/24",Token="sample",Parts=new[]{Item("IPv4 地址与网关","Part","Mode4"),Item("IPv4 DNS","Part","Dns4")},Values=Fields("CanUndo","True","Group","组合 a3b7d810","Step","1","Time","2026-12-25  18:24","GroupCount","2","Outcome","已核实")},
                     new CenterItem {Title="2026-12-25  17:10  ·  接口协议  ·  需手动复查",Token="second",Values=Fields("CanUndo","True")}};
                if(r.Fields.ContainsKey("GroupToken")){
                    reply.Items[1]=new CenterItem{Title="第 2 步  ·  接口协议  ·  WLAN  ·  已核实",Token="member",
                        Values=Fields("Group","组合 a3b7d810","GroupCount","2","Step","2","CanUndo","True","Outcome","已核实")};
                    reply.Fields["GroupToken"]="sample";reply.Info="组合 a3b7d810 · 已核对 2 / 2 步";
                }
                break;
            case "Diagnose":
                reply.Fields=Fields("Issues","0","Audit","链路    正常\r\nDNS    已配置","Repair","");
                reply.Items=new[]{Item("网卡","State","正常","Message","已连接"),Item("网关","State","正常","Message","已发现默认路由"),
                    Item("DNS","State","正常","Message","已配置两个服务器"),Item("代理","State","正常","Message","无本机监听异常"),
                    Item("VPN","State","提示","Message","存在虚拟接口")};
                reply.Detail=String.Join("\r\n\r\n",reply.Items.Select(x=>x.Title+"    "+x.Get("Message")));break;
                case "Disabled":reply.Items=new[]{Item("已禁用网卡","Id","bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb","Name","以太网 4","Model","模拟禁用设备")};break;
            }
            return reply;
        }
        if (r.Mode=="Preview") {
            if(r.Kind=="Address" && r.Fields.ContainsKey("Mode4") && r.Fields["Mode4"]=="static" && !r.Fields["Ip4"].Contains("/"))
                throw new ArgumentException("请填写地址和前缀长度。");
            if(r.Kind=="Address"){
                var names=new Dictionary<string,string>{{"Mode4","IPv4 分配"},{"Ip4","IPv4 地址"},{"Gw4","IPv4 网关"},{"Dns4","IPv4 DNS"},{"Mode6","IPv6 分配"},{"Ip6","IPv6 地址"},{"Gw6","IPv6 网关"},{"Dns6","IPv6 DNS"}};
                reply.Items=names.Where(k=>r.Fields.ContainsKey(k.Key) && !new[]{"","keep","auto"}.Contains(r.Fields[k.Key]))
                    .Select(k=>Item(k.Value,"Key",k.Key,"Original","自动获取","Target",r.Fields[k.Key]=="static"?"手动指定":r.Fields[k.Key])).ToArray();
            }
            reply.Title="配置中心"; reply.Stamp=new string('A',64);
            reply.Info="本次仅模拟预览，不会写入本机。";
            reply.Command="使用示例数据";
            reply.Detail="范围    "+(r.Name==""?"本机":r.Name)+"\r\n\r\n当前配置\r\n    自动获取\r\n\r\n本次目标\r\n"+
                String.Join("\r\n",r.Fields.Where(x=>x.Value!="" && x.Value!="keep").Select(x=>"    "+x.Key+"    "+x.Value));
            if(r.Kind=="Bundle")reply.Detail+="\r\n组合方案 · "+r.Steps.Length+" 个步骤";
            reply.Reversible=!new[]{"OldDevice","Retention","DnsCache"}.Contains(r.Kind) && !(r.Kind=="Device" && new[]{"Restart","Renew"}.Contains(r.Fields["Control"]));
            return reply;
        }
        keep=true;
        if(!new[]{"OldDevice","Retention","DnsCache"}.Contains(r.Kind) && !(r.Kind=="Device" && new[]{"Restart","Renew"}.Contains(r.Fields["Control"]))) {
            gate.Reset();keep=false;pending(new CenterWait{Hint="网关有响应 · 本次仅模拟倒计时。",Seconds=r.Seconds});
            if(!gate.Wait(r.Seconds*1000)) keep=false;
        }
        reply.Status=keep?"已核实":"已回滚";reply.Updated=true;reply.Info=reply.Status+" · 未修改网络。";return reply;
    }
    public bool Decide(bool accept) { keep=accept;gate.Set();return true; }
    public bool Cancel() {return false;}
    public void Dispose() {gate.Dispose();}
}
