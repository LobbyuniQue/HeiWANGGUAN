using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal sealed class CenterRequest
{
    public string Mode,Kind,Id="",Name="",Index="",Model="",Token="",Label="",Stamp="";
    public string Binding="", Wifi="", Rank="", Revision="", Group="";
    public string Icon="",Tint="",Favorite="",Hotkey="",MatchGateway="",MatchNetwork="";
    public bool RecordGood=false,InspectAddress=true;
    public int Seconds=30;
    public string RestoreMode="",Selection="",CheckTarget="",DisplayGeneration="";
    public string RuleKey="",RuleRun="",RuleProof="",RuleLatest="";
    public string RuleSource="",RuleBase="",RuleVia="";
    public bool OnVisit=false;
    public CenterRequest[] Steps=new CenterRequest[0];
    public Dictionary<string,string> Fields=new Dictionary<string,string>(StringComparer.Ordinal);
    internal bool Writes { get { return Mode=="Apply" || Mode=="Save" || Mode=="Delete" || Mode=="Pin"; } }
    public CenterRequest(){}
    internal CenterRequest(string mode,string kind,Adapter card=null)
    {
        Mode=mode; Kind=kind;
        if(card!=null) { Id=card.Id.ToString("D"); Name=card.Name; Index=card.Index; Model=card.Description; }
    }
    internal void Validate()
    {
        if(Seconds!=15 && Seconds!=30 && Seconds!=60 && Seconds!=120)throw new ArgumentException("回滚时间无效。");
        if(!Writes && Mode!="Read" && Mode!="Preview") throw new ArgumentException("只允许预设的请求类型。");
        if(Mode=="Apply" && !System.Text.RegularExpressions.Regex.IsMatch(Stamp??"",@"\A[0-9A-F]{64}\z"))
            throw new InvalidOperationException("请先核对当前配置和待修改值。");
        if(Mode=="Delete" && (String.IsNullOrWhiteSpace(Token) || String.IsNullOrWhiteSpace(Label)))
            throw new InvalidOperationException("请选中需要删除的本地方案。");
        if(Mode=="Save" && !new[]{"Snapshots","Initial","InitialSet","Profiles","Tracking","Bundle","Reconcile","AllSnapshots","Reindex"}.Contains(Kind) ||
           Mode=="Delete" && Kind!="Profiles" && Kind!="Tracking" && Kind!="Bundle" || Mode=="Pin" && Kind!="Snapshots")
            throw new ArgumentException("方案操作无效。");
    }
}
internal sealed class CenterItem
{
    public string Title {get;set;}
    [ScriptIgnore] public string HistoryHeading {get;set;}
    public CenterItem[] Parts {get;set;}
    public string GroupLabel {get{return (Extra("Group")==""?"":Extra("Group")+"  /  ")+ProfileLabel;}}
    public string ProfileLabel {get{
        return (Extra("Favorite")=="yes"?"★  ":"")+(Extra("Icon")==""?"":Extra("Icon")+"  ")+Title+
            (Extra("Hotkey")==""?"":"    Ctrl+Alt+Shift+"+Extra("Hotkey"));}}
    public string ProfileColor {get{switch(Extra("Tint")){
        case "Plum":return "#8045A2";case "Amber":return "#9A550E";case "Rose":return "#AC3458";
        case "Blue":return "#2558A6";default:return "#235665";}}}
    public string Score {get;set;}
    public Dictionary<string,string> Meta {get;set;}
    internal string Extra(string key) { return Meta!=null && Meta.ContainsKey(key)?Meta[key]:""; }
    public Dictionary<string,string> Values {get;set;}
    public string Detail {get;set;}
    public string Token {get;set;}
    public string[] Options {get;set;}
    public CenterItem() { Values=new Dictionary<string,string>(); Options=new string[0]; Detail=Token=Title=""; }
    public override string ToString() { return Title; }
    internal string Get(string key) { return Values!=null && Values.ContainsKey(key)?Values[key]:""; }
}
internal sealed class CenterReply
{
    public string Reader {get;set;}
    public string Title {get;set;}
    public string Error {get;set;}
    public string Info {get;set;}
    public string Detail {get;set;}
    public string Command {get;set;}
    public string Token {get;set;}
    public string Stamp {get;set;}
    public string Status {get;set;}
    public bool Updated {get;set;}
    internal bool MissingReceipt {get{return Status=="配置已生效，结果记录保存失败";}}
    public bool Reversible {get;set;}
    public Dictionary<string,string> Fields {get;set;}
    public CenterItem[] Items {get;set;}
    public CenterReply() {
        Title=Info=Detail=Error=Command=Token=Stamp=Status="";
        Fields=new Dictionary<string,string>(); Items=new CenterItem[0];
    }
    internal void Check(CenterRequest request)
    {
        if (!String.IsNullOrEmpty(Error)) throw new InvalidOperationException(Error);
        if (String.IsNullOrWhiteSpace(Info) || Fields==null || Items==null ||
            request.Mode=="Preview" && (String.IsNullOrWhiteSpace(Detail) || String.IsNullOrWhiteSpace(Command) ||
                !System.Text.RegularExpressions.Regex.IsMatch(Stamp??"",@"\A[A-F0-9]{64}\z")) ||
            request.Mode=="Apply" && (!Updated || (Status!="已核实" && Status!="已回滚" && !MissingReceipt)))
            throw new InvalidDataException("返回结果不完整，请重新核对当前状态和备份。");
        if(request.Mode=="Read" && request.Kind=="Address"){
            // Keep the draft intact on a partial reply. Unsupported families are
            // explicit "keep" values in both the native and PowerShell readers.
            foreach(string family in new[]{"4","6"}){
                string mode,dns,ip;
                if(!Fields.TryGetValue("Mode"+family,out mode) || (mode!="auto" && mode!="static" && mode!="keep") ||
                    !Fields.TryGetValue("Dns"+family,out dns) || String.IsNullOrWhiteSpace(dns) ||
                    mode=="static" && (!Fields.TryGetValue("Ip"+family,out ip) || String.IsNullOrWhiteSpace(ip)))
                    throw new InvalidDataException("地址或 DNS 返回不完整，草稿未替换。请重新读取。");
            }
        }
    }
}
internal sealed class CenterWait
{
    public string Hint {get;set;}
    public int Seconds {get;set;}
}
// New hardware operations must be exercised on an isolated device before release.
public static class ValidationPolicy
{
#if WNT_APPLICATION
    public static void VerifyDirectory(string path)
    {
        AppStorage.AssertPrivate(path);
    }
#endif
    public static bool IsolatedBuild {
        get {
#if WNT_ISOLATED_WRITES || NETWORK_DEMO
            return true;
#else
            return false;
#endif
        }
    }
    public static bool WirelessWrites {get{return IsolatedBuild;}}
    public static bool RuleExecution {
        get {
#if WNT_APPLICATION
            return IsolatedBuild || ReleaseIdentity.RuleExecution;
#else
            return IsolatedBuild;
#endif
        }
    }

    // Match a complete tested combination, not a localized display name.
    private static readonly string[] Intel={
        "AdaptiveIFS", "*FlowControl", "MasterSlave", "*InterruptModeration", "ITR",
        "*IPChecksumOffloadIPv4", "*JumboPacket", "LogLinkStateEvent", "*PriorityVLANTag", "*SpeedDuplex",
        "*TCPChecksumOffloadIPv4", "*TCPChecksumOffloadIPv6", "*UDPChecksumOffloadIPv4", "*UDPChecksumOffloadIPv6", "WaitAutoNegComplete"
    };
    private static readonly string[] Vmx={
        "CoalSchemeMode", "*InterruptModeration", "*IPChecksumOffloadIPv4", "OffloadIpOptions", "OffloadVlanEncap",
        "OffloadTcpOptions", "*PriorityVLANTag", "*SpeedDuplex", "*TCPChecksumOffloadIPv4", "*TCPChecksumOffloadIPv6",
        "*UDPChecksumOffloadIPv4", "*UDPChecksumOffloadIPv6", "*WakeOnMagicPacket", "*WakeOnPattern", "EnableWakeOnLan"
    };
    public static bool SupportsDriver(string pnp,string provider,string file,string version,string option)
    {
        if(IsolatedBuild)return true;
        if(!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess)return false;
        return ApprovedDriver(Environment.OSVersion.Version.Build,pnp,provider,file,version,option);
    }
    internal static bool ApprovedDriver(int build,string pnp,string provider,string file,string version,string option)
    {
        if((build!=19044 && build!=26300) || String.IsNullOrEmpty(pnp))return false;
        string[] parts=pnp.Split('\\');
        if(parts.Length!=3 || parts[0]!="PCI" || String.IsNullOrWhiteSpace(parts[2]))return false;
        bool common=option=="*RSS" || option=="*LsoV2IPv4" || option=="*LsoV2IPv6";
        if(parts[1]=="VEN_8086&DEV_10D3&SUBSYS_07D015AD&REV_00" && provider=="Microsoft"){
            if(!common && !Intel.Contains(option))return false;
            return (build==19044 && file=="e1i65x64.sys" && version=="12.17.10.8") ||
                   (build==26300 && file=="e1i68x64.sys" && version=="12.19.1.32");
        }
        return parts[1]=="VEN_15AD&DEV_07B0&SUBSYS_07B015AD&REV_01" &&
            provider=="Broadcom Inc." && file=="vmxnet3.sys" && version=="1.9.21.0" &&
            (common || option=="*RscIPv4" || option=="*RscIPv6" || option=="*LsoV1IPv4" || Vmx.Contains(option) || (build==26300 && option=="*NdisPoll"));
    }
}

internal enum PerformanceMode { Balanced, Fast, Eco }

internal interface IIdlePolicy
{
    void Configure(PerformanceMode mode);
}

internal interface ICenterTransport : IDisposable
{
    void Prepare();
    CenterReply Send(CenterRequest request,Action<CenterWait> pending);
    bool Decide(bool keep);
    bool Cancel();
}
