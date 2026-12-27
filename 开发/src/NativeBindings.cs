using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

// Read an independent INetCfg session. The unused methods preserve the SDK
// vtable order. No write lock, apply, bind or unbind operation is used here.
internal static class NativeBindings
{
    private static readonly Guid netCfg=new Guid("5B035261-40F9-11D1-AAEC-00805FC1270E");
    [ComImport,Guid("C0E8AE93-306E-11D1-AACF-00805FC1270E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConfig
    {
        [PreserveSig] int Initialize(IntPtr reserved);
        [PreserveSig] int Uninitialize();
        void UnusedApply();
        void UnusedCancel();
        [PreserveSig] int EnumComponents(ref Guid category,out IComponents items);
        [PreserveSig] int FindComponent([MarshalAs(UnmanagedType.LPWStr)] string id,out IComponent component);
    }
    [ComImport,Guid("C0E8AE92-306E-11D1-AACF-00805FC1270E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComponents
    {
        [PreserveSig] int Next(uint count,out IComponent component,out uint fetched);
    }
    [ComImport,Guid("C0E8AE99-306E-11D1-AACF-00805FC1270E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComponent
    {
        void UnusedDisplayName();
        void UnusedSetName();
        void UnusedHelpText();
        void UnusedId();
        void UnusedCharacteristics();
        [PreserveSig] int GetInstanceGuid(out Guid id);
    }
    [ComImport,Guid("C0E8AE9E-306E-11D1-AACF-00805FC1270E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBindings
    {
        void UnusedBind();
        void UnusedUnbind();
        void UnusedSupports();
        [PreserveSig] int IsBoundTo(IComponent adapter);
        [PreserveSig] int IsBindableTo(IComponent adapter);
    }
    private static void RequireSuccess(int status)
    {
        if(status!=0)throw new InvalidDataException("Network binding read failed: "+status.ToString("X8"));
    }
    private static bool? ReadState(IComponent protocol,IComponent adapter)
    {
        var bindings=(IBindings)protocol;
        int available=bindings.IsBindableTo(adapter);
        if(available==1)return null;
        RequireSuccess(available);
        int active=bindings.IsBoundTo(adapter);
        if(active==1)return false;
        RequireSuccess(active);
        return true;
    }
    private static void Free(object obj)
    {
        if(obj!=null)Marshal.ReleaseComObject(obj);
    }
    internal struct Row
    {
        internal bool? IPv4,IPv6;
    }
    internal static Dictionary<Guid,Row> TryRead()
    {
        try {return Read();}
        catch (Exception ex) {
            if(ex is OutOfMemoryException || ex is AccessViolationException)throw;
            System.Diagnostics.Debug.WriteLine("INetCfg read unavailable: "+ex.GetType().Name);
            return null;
        }
    }
    private static Dictionary<Guid,Row> Read()
    {
        var network=new Guid("4D36E972-E325-11CE-BFC1-08002BE10318");
        var output=new Dictionary<Guid,Row>();
        var cfg=(IConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(netCfg,true));
        try {
            RequireSuccess(cfg.Initialize(IntPtr.Zero));
            IComponent v4=null,v6=null;
            IComponents components=null;
            try {
                RequireSuccess(cfg.FindComponent("ms_tcpip",out v4));
                RequireSuccess(cfg.FindComponent("ms_tcpip6",out v6));
                RequireSuccess(cfg.EnumComponents(ref network,out components));
                while(true) {
                    IComponent adapter=null;
                    try {
                        uint fetched;
                        int next=components.Next(1,out adapter,out fetched);
                        if(next==1 && fetched==0)break;
                        RequireSuccess(next);
                        if(fetched!=1 || adapter==null)throw new InvalidDataException();
                        Guid id; RequireSuccess(adapter.GetInstanceGuid(out id));
                        if(id==Guid.Empty)throw new InvalidDataException();
                        output.Add(id,new Row {IPv4=ReadState(v4,adapter),IPv6=ReadState(v6,adapter)});
                    } finally {Free(adapter);}
                }
            } finally {
                Free(components); Free(v6); Free(v4);
                RequireSuccess(cfg.Uninitialize());
            }
        } finally {Free(cfg);}
        return output;
    }
}

// NLM returns the network GUID separately from the adapter GUID. PowerShell
// cannot marshal the GUID retval on all versions of IDispatch.
public static class NetworkIdentity
{
    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IConnection
    {
        [return:MarshalAs(UnmanagedType.Interface)] INetwork GetNetwork();
        void SkipInternet();
        void SkipConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }
    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [return:MarshalAs(UnmanagedType.BStr)] string GetName();
        void SkipSetName(); void SkipDescription(); void SkipSetDescription();
        Guid GetNetworkId();
    }
    public static Guid Get(Guid adapter,string name)
    {
        var type=Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true);
        object manager=Activator.CreateInstance(type), connections=null;
        Guid result=Guid.Empty;
        try {
            connections=type.InvokeMember("GetNetworkConnections",System.Reflection.BindingFlags.InvokeMethod,null,manager,null);
            foreach(object raw in (System.Collections.IEnumerable)connections) {
                try {
                    var c=(IConnection)raw;
                    if(c.GetAdapterId()!=adapter)continue;
                    var network=c.GetNetwork();
                    try {
                        // NLM distinguishes no observed traffic (flags 1/2) from disconnection (0).
                        if(c.GetConnectivity()==0 || (name!=null && !String.Equals(network.GetName(),name,StringComparison.Ordinal)))return Guid.Empty;
                        Guid id=network.GetNetworkId();
                        if(id==Guid.Empty || result!=Guid.Empty)return Guid.Empty;
                        result=id;
                    }finally{Marshal.ReleaseComObject(network);}
                }finally{Marshal.ReleaseComObject(raw);}
            }
        }finally{
            if(connections!=null)Marshal.ReleaseComObject(connections);
            Marshal.ReleaseComObject(manager);
        }
        return result;
    }
}

// Fixed LAN connection only. WinINet owns the per-connection flags and its
// binary settings format. Keep PAC, auto-detect and manual flags independent.
public static class SystemProxy
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Options
    {
        internal int Size;
        internal IntPtr Name;
        internal int Count,Error;
        internal IntPtr Array;
    }
    [StructLayout(LayoutKind.Explicit,Size=16)]
    private struct Entry
    {
        [FieldOffset(0)]internal int Key;
        [FieldOffset(8)]internal IntPtr Value;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StaticProxy
    {
        internal int Mode;
        internal IntPtr Server,Bypass;
    }
    [DllImport("wininet.dll",SetLastError=true,EntryPoint="InternetQueryOptionW")]
    private static extern bool Query(IntPtr h,int key,ref Options options,ref int length);
    [DllImport("wininet.dll",SetLastError=true,EntryPoint="InternetSetOptionW")]
    private static extern bool Set(IntPtr h,int key,ref Options options,int length);
    [DllImport("wininet.dll",SetLastError=true,EntryPoint="InternetSetOptionW")]
    private static extern bool Notify(IntPtr h,int key,IntPtr value,int length);
    [DllImport("winhttp.dll",SetLastError=true)]private static extern bool WinHttpGetDefaultProxyConfiguration(out StaticProxy proxy);
    [DllImport("winhttp.dll",SetLastError=true)]private static extern bool WinHttpSetDefaultProxyConfiguration(ref StaticProxy proxy);
    [DllImport("kernel32.dll")]private static extern IntPtr GlobalFree(IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd,uint msg,IntPtr wParam,string text,uint flags,uint timeout,out IntPtr result);
    private static IntPtr Alloc(string value){return String.IsNullOrEmpty(value)?IntPtr.Zero:Marshal.StringToHGlobalUni(value);}
    private static string Text(IntPtr ptr){return ptr==IntPtr.Zero?"":Marshal.PtrToStringUni(ptr);}
    private static void Release(IntPtr ptr,bool allocated)
    {
        if(ptr==IntPtr.Zero)return;
        if(allocated)Marshal.FreeHGlobal(ptr);else GlobalFree(ptr);
    }
    private static void Fail(){throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}
    public static string[] ReadLan(){return Lan(null);}
    public static void WriteLan(int flags,string server,string bypass,string pac)
    {
        if(flags<1 || flags>15)throw new ArgumentException("代理标志不受支持。");
        Lan(new[]{flags.ToString(),server,bypass,pac});
        if(!Notify(IntPtr.Zero,39,IntPtr.Zero,0) || !Notify(IntPtr.Zero,37,IntPtr.Zero,0))Fail();
    }
    private static string[] Lan(string[] input)
    {
        bool set=input!=null;
        int stride=Marshal.SizeOf(typeof(Entry));
        var opts=new Options{Size=Marshal.SizeOf(typeof(Options)),Count=4,Array=Marshal.AllocHGlobal(stride*4)};
        var keys=new[]{set?1:10,2,3,4}; // FLAGS(_UI), PROXY_SERVER, PROXY_BYPASS, AUTOCONFIG_URL
        IntPtr[] pointers=new IntPtr[4];
        try{
            for(int i=0;i<4;i++){
                if(set)pointers[i]=i==0?new IntPtr(Int32.Parse(input[i])):Alloc(input[i]);
                Marshal.StructureToPtr(new Entry{Key=keys[i],Value=pointers[i]},IntPtr.Add(opts.Array,i*stride),false);
            }
            int bytes=opts.Size;
            if(set){if(!Set(IntPtr.Zero,75,ref opts,bytes))Fail();return null;}
            bool ok=Query(IntPtr.Zero,75,ref opts,ref bytes);
            int error=Marshal.GetLastWin32Error();
            for(int i=0;i<4;i++)pointers[i]=Marshal.ReadIntPtr(opts.Array,i*stride+8);
            if(!ok)throw new System.ComponentModel.Win32Exception(error);
            return new[]{pointers[0].ToInt32().ToString(),Text(pointers[1]),Text(pointers[2]),Text(pointers[3])};
        }finally{
            for(int i=1;i<4;i++)Release(pointers[i],set);
            Marshal.FreeHGlobal(opts.Array);
        }
    }
    public static string[] ReadHttp()
    {
        StaticProxy proxy;
        if(!WinHttpGetDefaultProxyConfiguration(out proxy))Fail();
        try{return new[]{proxy.Mode.ToString(),Text(proxy.Server),Text(proxy.Bypass)};}
        finally{Release(proxy.Server,false);Release(proxy.Bypass,false);}
    }
    public static void WriteHttp(bool enabled,string server,string bypass)
    {
        var proxy=new StaticProxy{Mode=enabled?3:1,Server=enabled?Alloc(server):IntPtr.Zero,Bypass=enabled?Alloc(bypass):IntPtr.Zero};
        try{if(!WinHttpSetDefaultProxyConfiguration(ref proxy))Fail();}
        finally{Release(proxy.Server,true);Release(proxy.Bypass,true);}
    }
    public static void EnvironmentChanged()
    {
        IntPtr value;
        SendMessageTimeout(new IntPtr(0xffff),26,IntPtr.Zero,"Environment",2,300,out value);
    }
}
