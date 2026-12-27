using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Only the release uses Windows IP Helper. Ambiguous, changing or incomplete
// reads fall back to the existing independently verified PowerShell path.
internal static partial class NativeInventory
{
    // The product is x64. These are the fields used from the Windows SDK's
    // MIB_IPINTERFACE_ROW and MIB_IPFORWARD_ROW2. Never marshal C BOOLEAN as BOOL.
    [StructLayout(LayoutKind.Explicit,Size=168)]
    private struct InterfaceRow
    {
        [FieldOffset(0)] internal ushort Family;
        [FieldOffset(8)] internal ulong Luid;
        [FieldOffset(16)] internal uint Index;
        [FieldOffset(41)] internal byte Forward;
        [FieldOffset(44)] internal byte Auto;
        [FieldOffset(148)] internal uint Metric;
        [FieldOffset(152)] internal uint Mtu;
    }
    [StructLayout(LayoutKind.Explicit,Size=104)]
    private struct RouteRow
    {
        [FieldOffset(8)] internal uint Index;
        [FieldOffset(12)] internal ushort Family;
        [FieldOffset(40)] internal byte Length;
        [FieldOffset(44)] internal ushort NextFamily;
        [FieldOffset(48)] internal uint Hop;
        [FieldOffset(84)] internal uint RouteMetric;
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetIpInterfaceEntry(ref InterfaceRow row);
    [DllImport("iphlpapi.dll")] private static extern uint ConvertInterfaceLuidToGuid(ref ulong luid,out Guid guid);
    [DllImport("iphlpapi.dll")] private static extern uint GetIpForwardTable2(ushort family,out IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(IntPtr table);

    private static Dictionary<uint,string> Gateways()
    {
        IntPtr ptr;
        if (GetIpForwardTable2(2,out ptr)!=0 || ptr==IntPtr.Zero) throw new InvalidDataException("无法读取 IPv4 路由。");
        try {
            int count=Marshal.ReadInt32(ptr), size=Marshal.SizeOf(typeof(RouteRow));
            Require(count>=0 && count<=1000000);
            var entries=new List<KeyValuePair<uint,string>>();
            for (int i=0;i<count;i++) {
                IntPtr p=IntPtr.Add(ptr,checked(8+i*size));
                var r=(RouteRow)Marshal.PtrToStructure(p,typeof(RouteRow));
                Require(r.Family==2 && r.Length<=32);
                if (r.Length==0) {
                    Require(r.NextFamily==2);
                    entries.Add(new KeyValuePair<uint,string>(r.Index,new IPAddress((long)r.Hop).ToString()));
                }
            }
            return entries.GroupBy(x=>x.Key).ToDictionary(g=>g.Key,g=>Join(g.Select(x=>x.Value)));
        } finally { FreeMibTable(ptr); }
    }
    // Display only. Exact destination lookup stays with Find-NetRoute.
    internal static string DefaultPaths()
    {
        IntPtr ptr;
        if(GetIpForwardTable2(0,out ptr)!=0 || ptr==IntPtr.Zero)return "默认路由未知";
        try {
            int count=Marshal.ReadInt32(ptr), size=Marshal.SizeOf(typeof(RouteRow));
            Require(count>=0 && count<=1000000);
            var list=new List<KeyValuePair<long,string>>();
            for(int i=0;i<count;i++) {
                var p=IntPtr.Add(ptr,checked(8+i*size));
                if(Marshal.ReadByte(p,40)>1)continue;
                var row=(RouteRow)Marshal.PtrToStructure(p,typeof(RouteRow));
                if(row.Family!=2 && row.Family!=23)continue;
                var iface=new InterfaceRow{Family=row.Family,Index=row.Index};
                bool known=GetIpInterfaceEntry(ref iface)==0;
                long cost=known?(long)iface.Metric+row.RouteMetric:Int64.MaxValue;
                var bytes=new byte[row.Family==2?4:16];
                Marshal.Copy(IntPtr.Add(p,row.Family==2?48:52),bytes,0,bytes.Length);
                string split=row.Length==1?" "+(Marshal.ReadByte(p,row.Family==2?16:20)>=128?(row.Family==2?"128.0.0.0":"8000::"):(row.Family==2?"0.0.0.0":"::"))+"/1 分流":"";
                string path=(row.Family==2?"IPv4":"IPv6")+split+" #"+row.Index+" → "+new IPAddress(bytes)+(known?"（"+cost+"）":"");
                list.Add(new KeyValuePair<long,string>(cost,path));
            }
            return list.Count==0?"无默认路由":String.Join("  ·  ", list.OrderBy(x=>x.Key).ThenBy(x=>x.Value,StringComparer.Ordinal).Select(x=>x.Value));
        }finally{FreeMibTable(ptr);}
    }
    private static string Join(IEnumerable<string> values)
    {
        return String.Join(", ",values.Distinct().OrderBy(x=>x,StringComparer.CurrentCultureIgnoreCase));
    }
    private static Dictionary<Guid,string> Addresses()
    {
        var result=new Dictionary<Guid,string>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            Guid id;
            if(!Guid.TryParse(nic.Id,out id)) continue;
            result.Add(id,Join(nic.GetIPProperties().UnicastAddresses
                .Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork && a.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred)
                .Select(a=>a.Address.ToString())));
        }
        return result;
    }
    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("系统返回的设备或配置需重新核对。");
    }
    private sealed class Device
    {
        public string Name,Description,Status,LinkSpeed;
        public Guid Guid;
        public uint Index;
        public bool Physical,Hidden;
    }
    private sealed class Binding
    {
        public string Name,Component,Instance;
        public bool Enabled;
    }
    private sealed class Saved
    {
        public string Alias,Auto,Forward;
        public uint Index;
        public uint? Metric;
    }
    private sealed class Card
    {
        // Preserve the public /inventory JSON schema.
        public string Guid,Name,Description,Status,LinkSpeed,IPv4,Gateway,AutomaticMetric,Forwarding,
            SavedForwarding,SavedAutomatic,IPv6Binding,Kind;
        public string IPv4Issue="",IPv6Issue="",MetricIssue="",ForwardIssue="";
        public uint Index;
        public uint? Metric,SavedMetric;
        public bool HasIPv4,Physical,Recommended;
        internal bool HasSaved,IpDisabled;
    }
    private static List<T> Query<T>(string sql,Func<ManagementObject,T> project,params string[] options)
    {
        var rows=new List<T>();
        using (var search=new ManagementObjectSearcher(@"root\StandardCimv2",sql)) {
            search.Options.ReturnImmediately=true;
            search.Options.Rewindable=false;
            search.Options.Timeout=TimeSpan.FromSeconds(6);
            foreach(string option in options) search.Options.Context.Add(option,option=="PolicyStore"?(object)"PersistentStore":true);
            using(var collection=search.Get())
                foreach(ManagementObject row in collection) using(row) rows.Add(project(row));
        }
        return rows;
    }
    private static string Speed(object value)
    {
        // Match the system NetAdapter formatter: its decimal argument converts null to 0.
        if(value==null) return "0 bps";
        decimal bits=Convert.ToDecimal(value);
        int power=0;
        while(bits>=1000 && power<4) { power++; bits/=1000; }
        return Math.Round(bits,1).ToString(CultureInfo.InvariantCulture)+" "+new[]{"","K","M","G","T"}[power]+"bps";
    }
    private static string State(ManagementObject row)
    {
        switch(Convert.ToInt32(row["InterfaceOperationalStatus"])) {
            case 1:return "Up";
            case 3:return "Testing";
            case 4:return "Unknown";
            case 5:return "Dormant";
            case 6:return "Not Present";
            case 7:return "Lower Layer Down";
            case 2:
                if (Convert.ToInt32(row["InterfaceAdminStatus"])==2) return "Disabled";
                var reasons=new List<string>();
                if (Convert.ToBoolean(row["OperationalStatusDownDefaultPortNotAuthenticated"])) reasons.Add("Not Authenticated");
                if (Convert.ToBoolean(row["OperationalStatusDownMediaDisconnected"])) reasons.Add("Disconnected");
                if (Convert.ToBoolean(row["OperationalStatusDownLowPowerState"])) reasons.Add("Low Power State");
                return String.Join(", ",reasons);
            default:return "";
        }
    }
    private static List<Device> Devices()
    {
        return Query("SELECT * FROM MSFT_NetAdapter", row=>{
            Guid id;
            bool hidden=Convert.ToBoolean(row["Hidden"]);
            return new Device { Guid=Guid.TryParse(Convert.ToString(row["InterfaceGuid"]),out id)?id:Guid.Empty,
                Name=Convert.ToString(row["Name"]),Description=Convert.ToString(row["InterfaceDescription"]),
                Index=Convert.ToUInt32(row["InterfaceIndex"]),Status=State(row),Hidden=hidden,
                Physical=Convert.ToBoolean(row["HardwareInterface"]) && !Convert.ToBoolean(row["Virtual"]) && !hidden,
                LinkSpeed=Speed(row["TransmitLinkSpeed"]) };
        },"IncludeHidden").Where(d=>d.Status!="Not Present" && d.Guid!=Guid.Empty).ToList();
    }
    private static List<Binding> Bindings()
    {
        return Query("SELECT * FROM MSFT_NetAdapterBindingSettingData WHERE ComponentID='ms_tcpip' OR ComponentID='ms_tcpip6'",
            row=>new Binding { Component=Convert.ToString(row["ComponentID"]),Name=Convert.ToString(row["Name"]),
                Instance=Convert.ToString(row["InstanceID"]),Enabled=(bool)row["Enabled"] },"IncludeHidden","AllBindings");
    }
    private static string Flag(object value)
    {
        if(value==null) return "";
        switch(Convert.ToUInt32(value)) {
            case 0:return "Disabled";
            case 1:return "Enabled";
            default:throw new InvalidDataException("配置的启用状态未知。");
        }
    }
    private static List<Saved> Persistent()
    {
        return Query("SELECT * FROM MSFT_NetIPInterface WHERE AddressFamily=2",row=>{
            Require(row["Store"]!=null && Convert.ToInt32(row["Store"])==0);
            return new Saved { Index=Convert.ToUInt32(row["InterfaceIndex"]),Alias=Convert.ToString(row["InterfaceAlias"]),
                Metric=row["InterfaceMetric"]==null?(uint?)null:Convert.ToUInt32(row["InterfaceMetric"]),
                Auto=Flag(row["AutomaticMetric"]),Forward=Flag(row["Forwarding"]) };
        },"PolicyStore");
    }
    private static Binding Find(List<Binding> bindings,Device nic,string component)
    {
        string instance=nic.Guid.ToString("B")+"::"+component;
        var item=bindings.SingleOrDefault(x=>String.Equals(x.Component,component,StringComparison.OrdinalIgnoreCase) &&
            (x.Instance==""?x.Name==nic.Name:String.Equals(x.Instance,instance,StringComparison.OrdinalIgnoreCase)));
        if(item!=null) Require(item.Name==nic.Name);
        return item;
    }
    private static bool ConsistentBinding(Device nic,ushort family,bool? enabled)
    {
        var row=new InterfaceRow { Family=family,Index=nic.Index };
        uint code=GetIpInterfaceEntry(ref row);
        if (code!=0) return (code==1168 || code==2) && enabled!=true;
        Guid id;
        return enabled==true && row.Index==nic.Index && row.Family==family &&
            ConvertInterfaceLuidToGuid(ref row.Luid,out id)==0 && id==nic.Guid;
    }
    private static bool CompleteBindings(List<Device> cards,Dictionary<Guid,NativeBindings.Row> rows)
    {
        if(rows==null)return false;
        foreach(var nic in cards) {
            NativeBindings.Row row;
            if(!rows.TryGetValue(nic.Guid,out row) || !ConsistentBinding(nic,2,row.IPv4) || !ConsistentBinding(nic,23,row.IPv6))return false;
        }
        return true;
    }
    private static Dictionary<Guid,NativeBindings.Row> ProviderBindings(List<Device> cards)
    {
        var bindings=Bindings();
        return cards.ToDictionary(d=>d.Guid,d=>{
            var v4=Find(bindings,d,"ms_tcpip");
            var v6=Find(bindings,d,"ms_tcpip6");
            return new NativeBindings.Row {IPv4=v4==null?(bool?)null:v4.Enabled, IPv6=v6==null?(bool?)null:v6.Enabled};
        });
    }
    private static Card MakeCard(Device nic,NativeBindings.Row binding,List<Saved> saved,Dictionary<Guid,string> addresses,
        Dictionary<uint,string> gateways)
    {
        var v4=binding.IPv4; var v6=binding.IPv6;
        var item=new Card { Guid=nic.Guid.ToString("D"),Index=nic.Index,Name=nic.Name,Description=nic.Description,Status=nic.Status,
            Physical=nic.Physical,LinkSpeed=nic.LinkSpeed,IPv6Binding=v6==null?"Unavailable":Flag(v6.Value?1:0),
            IpDisabled=v4==false,AutomaticMetric="",Forwarding="",
            IPv4=addresses.ContainsKey(nic.Guid)?addresses[nic.Guid]:"",Gateway=gateways.ContainsKey(nic.Index)?gateways[nic.Index]:"" };
        var active=new InterfaceRow{Family=2,Index=nic.Index};
        uint error=GetIpInterfaceEntry(ref active);
        if (error==0) {
            Guid id;
            Require(active.Index==nic.Index && active.Family==2 && ConvertInterfaceLuidToGuid(ref active.Luid,out id)==0 && id==nic.Guid);
            Require(active.Mtu!=0);
            item.Metric=active.Metric; item.Forwarding=Flag(active.Forward); item.AutomaticMetric=Flag(active.Auto);
            item.HasIPv4=!item.IpDisabled;
            var store=saved.SingleOrDefault(x=>(x.Index==0 || x.Index==nic.Index) &&
                (String.Equals(x.Alias,nic.Name,StringComparison.OrdinalIgnoreCase) || x.Alias=="" && x.Index==nic.Index));
            if(store!=null) {
                Require(store.Auto!="Disabled" || store.Metric.HasValue);
                item.HasSaved=true; item.SavedMetric=store.Metric; item.SavedAutomatic=store.Auto; item.SavedForwarding=store.Forward;
            }
        } else Require((error==1168 || error==2) && v4!=true);
        item.Kind=!item.HasIPv4 && v6==null?"无可用 IP 接口":nic.Hidden?"隐藏":nic.Physical?"物理":"虚拟";
        return item;
    }

    // One independent netsh snapshot for the whole batch. A missing/inconsistent
    // line defers to the original per-interface verbose checks.
    private static HashSet<string> ReadSavedNames()
    {
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netsh.exe"),
            "interface ipv4 show interfaces level=normal store=persistent") {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true
        };
        using(var proc=Process.Start(start)) using(var memory=new MemoryStream()) {
            var output=proc.StandardOutput.BaseStream.CopyToAsync(memory);
            var errors=proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(5000)) {
                if(!proc.HasExited) proc.Kill();
                throw new TimeoutException("核对持久配置超时。");
            }
            Require(proc.ExitCode==0 && Task.WaitAll(new Task[]{output,errors},3000) && String.IsNullOrWhiteSpace(errors.Result));
            string text;
            byte[] bytes=memory.ToArray();
            try { text=new UTF8Encoding(false,true).GetString(bytes); }
            catch(DecoderFallbackException) { text=Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage).GetString(bytes); }
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string row in text.TrimStart('\uFEFF').Split('\n')) {
                if(String.IsNullOrWhiteSpace(row)) continue;
                var m=Regex.Match(row,@"^\s*\d+\s+\S+\s+\S+\s+\S+\s+(.+?)\s*$");
                Require(m.Success && names.Add(m.Groups[1].Value));
            }
            return names;
        }
    }
    private static string Mode(string flag,string fallback)
    {
        return flag=="Enabled"?"开启":flag=="Disabled"?"关闭":fallback;
    }
    private static string StoreLine(string forward,string auto,uint? metric,string fallback)
    {
        return "IPv4 转发 "+Mode(forward,fallback)+"，跃点 "+(auto=="Enabled"?"自动":auto=="Disabled"?"手动":fallback)+
            " / "+(metric.HasValue?metric.ToString():fallback);
    }
    private static string Report(List<Card> rows,Guid[] ids)
    {
        var result=new StringBuilder();
        int skipped=0;
        foreach(Guid id in ids) {
            var c=rows.Single(x=>x.Guid==id.ToString("D"));
            result.AppendLine("〔"+c.Name+"〕接口 "+c.Index+" · "+c.Status);
            if(c.HasIPv4) {
                result.AppendLine("当前    "+StoreLine(c.Forwarding,c.AutomaticMetric,c.Metric,"未返回"));
                result.AppendLine("持久    "+(c.HasSaved?StoreLine(c.SavedForwarding,c.SavedAutomatic,c.SavedMetric,"默认"):"无独立条目，使用系统默认配置。"));
            } else result.AppendLine(c.IpDisabled?"此网卡未启用 IPv4 绑定。":"此网卡没有可用 IPv4 接口。");
            result.AppendLine("IPv6 绑定    "+(c.IPv6Binding=="Enabled"?"已开启":c.IPv6Binding=="Disabled"?"已关闭":"不可用"));
            if(!c.HasIPv4 && c.IPv6Binding=="Unavailable") { skipped++; result.AppendLine("[不适用] 没有可检查的 IP 接口。"); }
        }
        return result.AppendFormat("本次共 {0} 张网卡，检查成功 {1}，不适用 {2}，读取失败 0。",ids.Length,ids.Length-skipped,skipped).ToString();
    }
    internal static Result Read(Guid[] ids,CancellationToken cancel)
    {
        Require(IntPtr.Size==8);
        var bindings=Task.Run(()=>NativeBindings.TryRead());
        var devices=Task.Run(()=>Devices());
        var persistent=Task.Run(()=>Persistent());
        // The protocol check needs neither recommended interfaces nor IP addresses.
        // Its independent persistent-store cross-check overlaps the device queries.
        var names=ids!=null?Task.Run(()=>ReadSavedNames()):Task.FromResult<HashSet<string>>(null);
        var addresses=ids==null?Task.Run(()=>Addresses()):Task.FromResult(new Dictionary<Guid,string>());
        var gateways=ids==null?Task.Run(()=>Gateways()):Task.FromResult(new Dictionary<uint,string>());
        if(!Task.WaitAll(new Task[]{bindings,devices,persistent,addresses,gateways,names},9000,cancel))
            throw new TimeoutException("系统读取超时。");
        var cards=devices.Result;
        Require(cards.Count>0 && cards.Select(c=>c.Guid).Distinct().Count()==cards.Count && cards.All(x=>x.Index>0));
        var states=bindings.Result;
        if(!CompleteBindings(cards,states)) {
            cancel.ThrowIfCancellationRequested();
            var fallback=Task.Run(()=>ProviderBindings(cards));
            if(!fallback.Wait(9000,cancel))throw new TimeoutException("系统协议绑定读取超时。");
            states=fallback.Result;
        }
        var rows=new List<Card>();
        foreach(Device d in cards) {
            cancel.ThrowIfCancellationRequested();
            rows.Add(MakeCard(d,states[d.Guid],persistent.Result,addresses.Result,gateways.Result));
        }
        if(ids!=null) {
            foreach(var card in rows.Where(c=>c.HasIPv4)) Require(names.Result.Contains(card.Name)==card.HasSaved);
            var after=Devices().ToDictionary(d=>d.Guid);
            foreach(var d in cards.Where(x=>ids.Contains(x.Guid))) {
                Device now;
                Require(after.TryGetValue(d.Guid,out now) && d.Name==now.Name && d.Index==now.Index && d.Description==now.Description);
            }
            return new Result {Out=Report(rows,ids)};
        }
        var eligible=rows.Where(x=>x.Physical && x.HasIPv4 && x.Status=="Up").ToArray();
        var preferred=eligible.Where(x=>Regex.IsMatch(x.Description,@"^Realtek USB GbE Family Controller(?:\s+#\d+)?$",RegexOptions.IgnoreCase)).ToArray();
        if(preferred.Length==0) preferred=eligible.Where(x=>x.IPv4!="" && !x.IPv4.StartsWith("169.254.",StringComparison.Ordinal) &&
            x.Gateway!="" && !Regex.IsMatch(x.Description,"Remote NDIS|RNDIS|Internet Sharing|Tether|Apple Mobile|iPhone|WWAN|Mobile Broadband|MBIM",RegexOptions.IgnoreCase)).ToArray();
        if(preferred.Length==1) preferred[0].Recommended=true;
        var sorted=rows.OrderByDescending(x=>x.Recommended).ThenBy(x=>!x.HasIPv4 && x.IPv6Binding=="Unavailable")
            .ThenByDescending(x=>x.Physical).ThenByDescending(x=>x.Status=="Up").ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        return new Result { Out=new JavaScriptSerializer().Serialize(sorted) };
    }
}


// Deliver hints only. Do not read, write or unregister from an IP Helper callback.
// A static callback stays rooted even if Windows rejects a cancellation at shutdown.
internal sealed class InterfaceEvents : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void Changed(IntPtr context,IntPtr row,uint notification);
    [DllImport("iphlpapi.dll")] private static extern uint NotifyIpInterfaceChange(ushort family,Changed callback,IntPtr context,byte initial,out IntPtr handle);
    [DllImport("iphlpapi.dll")] private static extern uint NotifyRouteChange2(ushort family,Changed callback,IntPtr context,byte initial,out IntPtr handle);
    [DllImport("iphlpapi.dll")] private static extern uint CancelMibChangeNotify2(IntPtr handle);
    private static readonly Changed callback=OnChanged;
    private static readonly Dictionary<IntPtr,InterfaceEvents> watchers=new Dictionary<IntPtr,InterfaceEvents>();
    private static long next;
    private readonly IntPtr key=new IntPtr(Interlocked.Increment(ref next));
    private IntPtr ip,route;
    private Action notify;
    private int queued;
    internal InterfaceEvents(Action changed)
    {
        notify=changed;
        lock(watchers) watchers.Add(key,this);
        if(NotifyIpInterfaceChange(0,callback,key,0,out ip)!=0) ip=IntPtr.Zero;
        if(NotifyRouteChange2(0,callback,key,0,out route)!=0) route=IntPtr.Zero;
        // The .NET address change subscription and WM_DEVICECHANGE remain active.
    }
    private static void OnChanged(IntPtr context,IntPtr row,uint notification)
    {
        InterfaceEvents w;
        lock(watchers) if(!watchers.TryGetValue(context,out w)) return;
        if(Interlocked.Exchange(ref w.queued,1)!=0) return;
        ThreadPool.QueueUserWorkItem(delegate {
            Interlocked.Exchange(ref w.queued,0);
            Action update;
            lock(watchers) update=w.notify;
            if(update!=null) {
                try { update(); }
                catch(InvalidOperationException) { /* Dispatcher exited between enqueue and delivery. */ }
            }
        });
    }
    public void Dispose()
    {
        lock(watchers) { if(!watchers.Remove(key)) return; notify=null; }
        if(ip!=IntPtr.Zero && CancelMibChangeNotify2(ip)!=0) Debug.WriteLine("Could not close interface subscription.");
        if(route!=IntPtr.Zero && CancelMibChangeNotify2(route)!=0) Debug.WriteLine("Could not close route subscription.");
    }
}

// Query only the Net setup class. This path never changes a devnode.
public static class NetworkPnp
{
    public sealed class Item
    {
        public string InstanceId {get;set;}
        public string FriendlyName {get;set;}
        public bool Present {get;set;}
        public uint ConfigManagerErrorCode {get;set;}
    }
    private const string NetworkClass="{4d36e972-e325-11ce-bfc1-08002be10318}";
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length,string filter,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string filter,[Out] char[] ids,uint length,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status,out uint problem,uint node,uint flags);
    private static HashSet<string> List(uint flags)
    {
        for(int i=0;i<3;i++) {
            uint size;
            if(CM_Get_Device_ID_List_SizeW(out size,NetworkClass,flags)!=0 || size<2 || size>4194304) break;
            var data=new char[size];
            uint error=CM_Get_Device_ID_ListW(NetworkClass,data,size,flags);
            if(error==0x1a) continue; // size changed between calls
            if(error!=0) break;
            return new HashSet<string>(new string(data).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries),StringComparer.OrdinalIgnoreCase);
        }
        throw new IOException("设备列表不可用。");
    }
    // Verify removal against the complete class list, including entries
    // that could not be described during a topology change.
    public static bool Contains(string id) { return List(0x200).Contains(id); }
    public static Item[] Read()
    {
        var all=List(0x200);
        var live=List(0x300);
        if(live.Count==0 || !live.IsSubsetOf(all)) throw new IOException("网络硬件正在切换。");
        var output=new List<Item>();
        foreach(var id in all) {
            uint node,flags,problem;
            uint status=CM_Locate_DevNodeW(out node,id,0);
            bool present=live.Contains(id);
            string name="";
            if(present) {
                if(status!=0 || CM_Get_DevNode_Status(out flags,out problem,node,0)!=0) continue;
            } else {
                if(status!=0x0d || CM_Locate_DevNodeW(out node,id,1)!=0) continue;
                using(var reg=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\"+id,false)) {
                    if(reg==null || !String.Equals(Convert.ToString(reg.GetValue("ClassGUID")),NetworkClass,StringComparison.OrdinalIgnoreCase)) continue;
                    name=Convert.ToString(reg.GetValue("FriendlyName",reg.GetValue("DeviceDesc",""))).Split(';').Last();
                }
                problem=45;
            }
            output.Add(new Item {InstanceId=id,FriendlyName=name,Present=present,ConfigManagerErrorCode=problem});
        }
        return output.ToArray();
    }
}
