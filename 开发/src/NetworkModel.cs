using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

public static class OperationGate
{
    private static int busy;
    public static bool IsBusy { get { return Interlocked.CompareExchange(ref busy, 0, 0) != 0; } }
    public static bool TryEnter() { return Interlocked.CompareExchange(ref busy, 1, 0) == 0; }
    public static void Leave() { Interlocked.Exchange(ref busy, 0); }
}

internal enum Operation { Inventory, Check, Backup, Repair, ForwardOn, ForwardOff, LockIPv6, EnableIPv6, SetMetric, AutoMetric, Proxy, Last, Recover, Reset, Trace, Reinstall, LastDeep, LastAdapters, History, RestoreMetric, ListMetrics, Options, Configure }

internal static class AdapterActions
{
    internal static readonly Dictionary<Operation,string> Buttons = new Dictionary<Operation,string> {
        {Operation.Configure,"Configure"}, {Operation.Check,"CheckAdapter"}, {Operation.Backup,"BackupAdapter"}, {Operation.Repair,"RepairAdapter"},
        {Operation.ForwardOn,"ForwardOn"}, {Operation.ForwardOff,"ForwardOff"},
        {Operation.LockIPv6,"LockIPv6"}, {Operation.EnableIPv6,"EnableIPv6"},
        {Operation.SetMetric,"SetMetric"}, {Operation.AutoMetric,"AutoMetric"}, {Operation.RestoreMetric,"RestoreMetric"}
    };
    internal static bool IsCard(Operation job) { return Buttons.ContainsKey(job); }
    internal static bool Changes(Operation job) { return IsCard(job) && job!=Operation.Check && job!=Operation.Backup; }
    internal static bool IsIPv6(Operation job) { return job==Operation.LockIPv6 || job==Operation.EnableIPv6; }
    internal static void ValidateMetric(Operation job,int? metric)
    {
        if (job==Operation.SetMetric ? (!metric.HasValue || metric.Value<1 || metric.Value>9999) : metric.HasValue)
            throw new ArgumentException("只在设置手动跃点时输入 1 至 9999 的整数。");
    }
    internal static string Title(Operation job)
    {
        switch (job)
        {
            case Operation.Configure: return "协议设置";
            case Operation.SetMetric: return "设置 IPv4 优先级";
            case Operation.AutoMetric: return "恢复自动跃点";
            case Operation.RestoreMetric: return "还原备份跃点";
            case Operation.Check: return "检查";
            case Operation.Backup: return "备份";
            case Operation.Repair: return "自动修复";
            case Operation.ForwardOn: return "开启 IPv4 转发";
            case Operation.ForwardOff: return "关闭 IPv4 转发";
            case Operation.LockIPv6: return "锁定 IPv6";
            case Operation.EnableIPv6: return "开启 IPv6";
            default: throw new ArgumentException("未知网卡操作。");
        }
    }
    internal static string Warning(Operation job)
    {
        switch (job)
        {
            case Operation.Configure: return "仅更改所选网卡和协议，错误设置可能影响联网。";
            case Operation.SetMetric: return "仅设置 IPv4 接口跃点，保留转发和 IPv6。路由前缀长度相同时，Windows 优先选择路由跃点与接口跃点之和更小的路径。更改优先级可能切换出网接口。";
            case Operation.RestoreMetric: return "按所选备份分别恢复活动和持久跃点，保留转发与 IPv6。可能切换出网接口，系统无法复现原值时会提示未完成。";
            case Operation.AutoMetric: return "由 Windows 根据链路速率自动计算 IPv4 接口跃点。保留转发和 IPv6，可能切换出网接口。";
            case Operation.Repair: return "关闭 IPv4 转发，关闭自动跃点，并把接口跃点数设为 5。可能改变选路并影响共享上网、虚拟机和网关。保留 IPv6 绑定。";
            case Operation.ForwardOn: return "仅开启接口的 IPv4 转发，保留跃点和 IPv6。可能允许网络间转送流量，请核对路由与防火墙。";
            case Operation.ForwardOff: return "仅关闭接口的 IPv4 转发，保留跃点和 IPv6。依赖此接口转发的网关或虚拟机可能断网。";
            case Operation.LockIPv6: return "关闭 TCP/IPv6 绑定，网卡可能重连。依赖 IPv6 的 Windows 功能、VPN 或远程连接可能中断。点击「开启 IPv6」可重新绑定。";
            case Operation.EnableIPv6: return "重新启用 TCP/IPv6 绑定，网卡可能重连。不会改动全局 IPv6 策略，也不保证网络提供 IPv6 地址。";
            default: throw new ArgumentException("未知网卡操作。");
        }
    }
}

internal sealed class ProtocolOption
{
    internal static readonly string[] Keys={"Dns4","Mtu4","Dns6","Mtu6","Metric6","Forward6"};
    public string Key { get; set; }
    public string Effective { get; set; }
    internal bool Metric { get { return Key=="Metric6"; } }
    internal bool Forward { get { return Key=="Forward6"; } }
    internal bool Mtu { get { return Key.StartsWith("Mtu",StringComparison.Ordinal); } }
    public string Stamp { get; set; }
    public string Current { get; set; }
    public string Stored { get; set; }
    public string Error { get; set; }
    public string Name { get; set; }
    public string Guid { get; set; }
    public int Index { get; set; }
    internal bool Dns { get { return Key.StartsWith("Dns",StringComparison.Ordinal); } }
    internal bool V4 { get { return Key.EndsWith("4",StringComparison.Ordinal); } }
    public string Title { get { return (V4?"IPv4":"IPv6")+(Dns?" · DNS 服务器":Metric?" · 优先级（跃点）":Forward?" · 接口转发":" · MTU"); } }
    internal string Description {
        get {
            if (!String.IsNullOrEmpty(Error)) return Error;
            if (Dns) return (Stored=="auto"?"自动获取":"手动指定")+"    "+(String.IsNullOrEmpty(Current)?"当前无地址":Current.Replace(",", "，"));
            if (Metric || Forward) return "当前 "+Display(Current)+(Metric && Current=="auto" && !String.IsNullOrEmpty(Effective)?" "+Effective:"")+"    ·    持久配置 "+Display(Stored);
            return "当前 "+Current+" 字节    ·    持久配置 "+(Stored=="default"?"系统默认":Stored);
        }
    }
    internal string Display(string value)
    {
        switch(value) {
            case "auto": return Dns?"自动获取 DNS":"自动跃点";
            case "default": return "系统默认";
            case "Enabled": return "已开启";
            case "Disabled": return "已关闭";
            default: return Metric?"手动 "+value:Dns?value.Replace(",","，"):value+" 字节";
        }
    }
    internal bool Matches(string value)
    {
        if (Metric && value=="auto") return Current=="auto" && (Stored=="default" || Stored=="auto");
        return Stored==value && (value=="auto" || Current==value);
    }
    internal string Value(string input,bool automatic)
    {
        if (!String.IsNullOrEmpty(Error)) throw new ArgumentException(Error);
        if (Forward) return automatic?"Enabled":"Disabled";
        if (Metric && automatic) return "auto";
        if (!Dns) {
            int n;
            if (Metric) {
                if (!int.TryParse(input.Trim(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out n) ||
                    n<1 || n>9999) throw new ArgumentException("请输入 1 至 9999 的整数。");
                return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            if (!int.TryParse(input.Trim(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out n) ||
                n<(V4?576:1280) || n>65535) throw new ArgumentException("请输入 "+(V4?"576":"1280")+" 至 65535 的整数。");
            return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (automatic) return "auto";
        var addresses=input.Trim().Replace('，',',').Split(',');
        if (addresses.Length>4) throw new ArgumentException("最多输入 4 个 DNS 地址，用逗号分隔。");
        var result=new List<string>();
        foreach (string raw in addresses) {
            string part=raw.Trim();
            System.Net.IPAddress ip;
            if (part.Contains("%") || part.Contains("[") || !System.Net.IPAddress.TryParse(part,out ip) ||
                (V4 ? (ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork || ip.ToString()!=part ||
                    ip.GetAddressBytes()[0]==0 || ip.GetAddressBytes()[0]>=224) :
                    (ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetworkV6 || ip.IsIPv6Multicast ||
                    ip.IsIPv4MappedToIPv6 || ip.Equals(System.Net.IPAddress.IPv6Any))))
                throw new ArgumentException("请输入有效的 "+(V4?"IPv4":"IPv6")+" DNS 地址，用逗号分隔。");
            if (result.Contains(ip.ToString())) throw new ArgumentException("DNS 地址重复，请检查顺序。");
            result.Add(ip.ToString());
        }
        return String.Join(",",result);
    }
    internal static void ValidateRequest(string request)
    {
        var parts=(request??"").Split('|');
        if (parts.Length!=3 || !Keys.Contains(parts[0]) ||
            !System.Text.RegularExpressions.Regex.IsMatch(parts[1],@"\A[A-F0-9]{64}\z") ||
            (parts[0]=="Forward6"?parts[2]!="Enabled" && parts[2]!="Disabled":
                new ProtocolOption{Key=parts[0]}.Value(parts[2],parts[2]=="auto")!=parts[2]))
            throw new ArgumentException("网卡设置不完整，请重新核对。");
    }
}

internal interface IInventoryFeed
{
    void Invalidate();
    IDisposable Subscribe(Action changed);
}

internal interface IReadControl
{
    bool TryCancelRead();
}

internal interface INetworkBackend
{
    Result Run(Operation job, Guid? id, string confirmation, int? metric=null, Action<string> progress=null);
    Result RunBatch(Operation job, Guid[] ids, int? metric=null);
}

internal sealed class Result
{
    internal int Code { get; set; }
    internal string Out="", Err="";
    internal string AllText { get { return (Out + (Out.Length > 0 && Err.Length > 0 ? Environment.NewLine : "") + Err).Trim(); } }
}

internal sealed class Adapter
{
    public Guid Id { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public string State { get; set; }
    public string Speed { get; set; }
    public string IPv4 { get; set; }
    public string Gateway { get; set; }
    public string Metric { get; set; }
    public string Index, Kind, Forwarding, AutomaticMetric, SavedForwarding, SavedAutomatic, SavedMetric, IPv6Binding;
    public bool HasIPv4;
    public string IPv4Issue="", IPv6Issue="", MetricIssue="", ForwardIssue="";
    public string Issues { get { return String.Join("、",new[]{IPv4Issue,IPv6Issue,MetricIssue,ForwardIssue}.Where(x=>!String.IsNullOrEmpty(x))); } }
    internal bool BlockedMetric { get { return MetricIssue!="" || AutomaticMetric=="Disabled" && Metric=="—" || SavedAutomatic=="Disabled" && SavedMetric=="—"; } }
    public bool HasIPv6 { get { return IPv6Binding=="Enabled" || IPv6Binding=="Disabled"; } }
    public string TypeLabel { get { return Kind=="—"?"":Kind; } }
    public bool Supports(Operation job)
    {
        if (job==Operation.Check) return true;
        if (job==Operation.Configure) return HasIPv4 || IPv6Binding=="Enabled";
        if (job==Operation.Backup) return HasIPv4 || HasIPv6;
        if (AdapterActions.IsIPv6(job)) return HasIPv6 && IPv6Issue=="";
        if (!HasIPv4 || IPv4Issue!="") return false;
        if (job==Operation.Repair) return !BlockedMetric && ForwardIssue=="";
        if (job==Operation.ForwardOn || job==Operation.ForwardOff) return ForwardIssue=="";
        return !BlockedMetric;
    }
    internal bool SameDisplay(Adapter other)
    {
        return SameTarget(other) && Speed==other.Speed && Recommended==other.Recommended;
    }
    internal bool NeedsMaintenance(Operation job)
    {
        if (!Supports(job)) return false;
        if (job==Operation.LockIPv6) return IPv6Binding=="Enabled";
        if (job!=Operation.Repair || !HasIPv4) return false;
        return Forwarding!="Disabled" || AutomaticMetric!="Disabled" || Metric!="5" ||
            SavedForwarding!="Disabled" || SavedAutomatic!="Disabled" || SavedMetric!="5";
    }
    public bool Recommended { get; set; }
    public bool Online { get { return String.Equals(State,"Up",StringComparison.OrdinalIgnoreCase) || State=="已连接"; } }
    public string StateName
    {
        get
        {
            if (Online) return "已连接";
            switch (State.ToLowerInvariant())
            {
                case "disconnected": case "down": return "未连接";
                case "disabled": return "已禁用";
                case "not present": return "不在场";
                case "dormant": return "待机";
                case "unknown": return "状态未知";
                default: return State;
            }
        }
    }
    public string SpeedLabel { get { return Speed=="—"?"":Speed; } }
    public string Summary { get { return Name+" · "+Description+" · "+StateName; } }
    public bool SameTarget(Adapter other)
    {
        return other != null && other.Id==Id && other.Name==Name && other.Description==Description &&
            other.State==State && other.IPv4==IPv4 && other.Gateway==Gateway && other.Metric==Metric &&
            other.Index==Index && other.Kind==Kind && other.HasIPv4==HasIPv4 && other.Forwarding==Forwarding &&
            other.AutomaticMetric==AutomaticMetric && other.IPv6Binding==IPv6Binding &&
            other.IPv4Issue==IPv4Issue && other.IPv6Issue==IPv6Issue && other.MetricIssue==MetricIssue && other.ForwardIssue==ForwardIssue &&
            other.SavedForwarding==SavedForwarding && other.SavedAutomatic==SavedAutomatic && other.SavedMetric==SavedMetric;
    }

    private static string AsText(object v)
    {
        if (v == null) return "—";
        string s = v as string;
        if (s != null) return s.Trim().Length == 0 ? "—" : s;
        IEnumerable xs = v as IEnumerable;
        if (xs == null || v is IDictionary) return Convert.ToString(v);
        List<string> values = new List<string>();
        foreach (object x in xs) values.Add(AsText(x));
        return values.Count == 0 ? "—" : string.Join(", ", values);
    }

    internal static List<Adapter> ParseInventory(string json)
    {
        if (String.IsNullOrWhiteSpace(json)) throw new InvalidDataException("没有收到网卡列表。");
        object rows = new JavaScriptSerializer().DeserializeObject(json.TrimStart('\uFEFF'));
        Dictionary<string, object> wrapper = rows as Dictionary<string, object>;
        if (wrapper != null)
        {
            wrapper = new Dictionary<string, object>(wrapper, StringComparer.OrdinalIgnoreCase);
            object array;
            if (wrapper.TryGetValue("Adapters", out array)) rows = array;
            else if (wrapper.ContainsKey("Guid")) rows = new object[] { wrapper };
            else throw new InvalidDataException("网卡清单缺少 Adapters 字段。");
        }
        IEnumerable sequence = rows as IEnumerable;
        if (sequence == null || rows is string) throw new InvalidDataException("网卡清单格式无效。");
        List<Adapter> result = new List<Adapter>();
        var seen = new HashSet<Guid>();
        foreach (object item in sequence)
        {
            Dictionary<string, object> fields = item as Dictionary<string, object>;
            if (fields == null) throw new InvalidDataException("网卡记录格式无效。");
            fields = new Dictionary<string, object>(fields, StringComparer.OrdinalIgnoreCase);
            Func<string,string> val = k => fields.ContainsKey(k) ? AsText(fields[k]) : "—";
            Func<string,string> issue = k => fields.ContainsKey(k) ? (fields[k] as string ?? "") : "";
            Guid guid;
            if (!Guid.TryParse(val("Guid"), out guid) || guid == Guid.Empty) throw new InvalidDataException("网卡缺少有效 GUID。");
            if (!seen.Add(guid)) throw new InvalidDataException("收到重复的网卡 GUID，请刷新后重试。");
            result.Add(new Adapter {
                IPv4Issue=issue("IPv4Issue"), IPv6Issue=issue("IPv6Issue"), MetricIssue=issue("MetricIssue"), ForwardIssue=issue("ForwardIssue"),
                Id = guid, Name = val("Name"), Description = val("Description"), State = val("Status"),
                Speed = val("LinkSpeed"), IPv4 = val("IPv4"), Gateway = val("Gateway"), Metric = val("Metric"),
                Index = val("Index"), Kind = val("Kind"), Forwarding = val("Forwarding"), AutomaticMetric = val("AutomaticMetric"),
                SavedForwarding = val("SavedForwarding"), SavedAutomatic = val("SavedAutomatic"), SavedMetric = val("SavedMetric"),
                IPv6Binding = val("IPv6Binding"), HasIPv4 = string.Equals(val("HasIPv4"),"true",StringComparison.OrdinalIgnoreCase),
                Recommended = string.Equals(val("Recommended"), "true", StringComparison.OrdinalIgnoreCase)
            });
        }
        return result;
    }
}
