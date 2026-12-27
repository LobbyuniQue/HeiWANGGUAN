using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

internal sealed class LocalEndpoint
{
    public string Protocol {get;set;}
    public string Family {get;set;}
    public string Local {get;set;}
    public int Port {get;set;}
    public string Remote {get;set;}
    public string State {get;set;}
    public int Pid {get;set;}
    public string Program {get;set;}
    internal string Image;
    internal string Id {get{return String.Join("|",Protocol,Local,Port,Remote,Pid);}}
    internal bool Matches(string server,int port)
    {
        if(Protocol!="TCP" || State!="Listen" || port!=Port)return false;
        IPAddress ip;
        if(server.Equals("localhost",StringComparison.OrdinalIgnoreCase))
            return Matches("127.0.0.1",port) || Matches("::1",port);
        if(!IPAddress.TryParse(server.Trim('[',']'),out ip) || !IPAddress.IsLoopback(ip))return false;
        return Local==ip.ToString() || Local==(ip.AddressFamily==AddressFamily.InterNetwork?"0.0.0.0":"::");
    }
    private static string Ip(byte[] data,int at,bool six)
    {
        var bytes=new byte[six?16:4];
        Buffer.BlockCopy(data,at,bytes,0,bytes.Length);
        return six?new IPAddress(bytes,(uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,at+16))).ToString():new IPAddress(bytes).ToString();
    }
    private static int PortAt(byte[] data,int at){return data[at]*256+data[at+1];}
    // IP Helper owner-PID layouts. Only network addresses, ports and IPv6 scopes are big endian.
    internal static IEnumerable<LocalEndpoint> Decode(byte[] data,bool tcp,bool six)
    {
        int stride=six?(tcp?56:28):(tcp?24:12);
        if(data==null || data.Length<4)throw new InvalidDataException("端点表头不完整。");
        int count=BitConverter.ToInt32(data,0);
        if(count<0 || count>(data.Length-4)/stride)throw new InvalidDataException("端点表长度无效。");
        for(int i=0,p=4;i<count;i++,p+=stride){
            var state=tcp?(TcpState)BitConverter.ToInt32(data,p+(six?48:0)):TcpState.Unknown;
            int local=p+(tcp && !six?4:0),remote=p+(six?24:12);
            string peer=tcp && state!=TcpState.Listen?String.Format(six?"[{0}]:{1}":"{0}:{1}",Ip(data,remote,six),PortAt(data,remote+(six?20:4))):"—";
            yield return new LocalEndpoint{Protocol=tcp?"TCP":"UDP",Family=six?"IPv6":"IPv4",Local=Ip(data,local,six),
                Port=PortAt(data,local+(six?20:4)),Remote=peer,State=tcp?state.ToString():"UDP",
                Pid=BitConverter.ToInt32(data,p+stride-4),Program="—",Image=""};
        }
    }
#if !NETWORK_DEMO
    [DllImport("iphlpapi.dll")]private static extern int GetExtendedTcpTable([Out] byte[] data,ref int size,bool order,int af,int category,int reserved);
    [DllImport("iphlpapi.dll")]private static extern int GetExtendedUdpTable([Out] byte[] data,ref int size,bool order,int af,int category,int reserved);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool QueryFullProcessImageName(IntPtr handle,int flags,StringBuilder path,ref int size);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr OpenProcess(int access,bool inherit,int pid);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
    private static string ImagePath(int pid)
    {
        if(pid<=4)return "";
        IntPtr handle=OpenProcess(0x1000,false,pid);if(handle==IntPtr.Zero)return "";
        try{
            int n=32768;var path=new StringBuilder(n);
            return QueryFullProcessImageName(handle,0,path,ref n)?path.ToString():"";
        }finally{CloseHandle(handle);}
    }
    private static byte[] ReadTable(bool tcp,bool six)
    {
        byte[] data=null;int size=0;
        for(int i=0;i<5;i++){
            int result=tcp?GetExtendedTcpTable(data,ref size,false,six?23:2,5,0):GetExtendedUdpTable(data,ref size,false,six?23:2,1,0);
            if(result==0)return data??new byte[4];
            if(result==232 || result==50)return new byte[4];
            if(result!=122 || size<4 || size>64*1024*1024)throw new Win32Exception(result);
            size+=4096;data=new byte[size];
        }
        throw new IOException("端点列表持续变化，请刷新。");
    }
#endif
    internal static LocalEndpoint[] Read(bool demo,CancellationToken token,bool listenersOnly=false)
    {
        if(demo)return new[]{
            new LocalEndpoint{Protocol="TCP",Family="IPv4",Local="127.0.0.1",Port=7890,State="Listen",Pid=2080,Program="DemoProxy",Remote="—",Image="示例程序"},
            new LocalEndpoint{Protocol="TCP",Family="IPv6",Local="::1",Port=8090,State="Established",Pid=3320,Program="Browser",Remote="[::1]:58018",Image="示例浏览器"},
            new LocalEndpoint{Protocol="UDP",Family="IPv4",Local="0.0.0.0",Port=5353,State="UDP",Pid=302,Program="DemoService",Remote="—",Image="示例服务"}};
#if NETWORK_DEMO
        throw new InvalidOperationException();
#else
        var seen=new Dictionary<int,string>();var list=new List<LocalEndpoint>();
        foreach(bool tcp in new[]{true,false})foreach(bool six in new[]{false,true}){
            if(listenersOnly && !tcp)continue;
            token.ThrowIfCancellationRequested();
            foreach(var item in Decode(ReadTable(tcp,six),tcp,six)){
                token.ThrowIfCancellationRequested();
                if(listenersOnly && item.State!="Listen")continue;
                string path;
                if(!seen.TryGetValue(item.Pid,out path))seen[item.Pid]=path=ImagePath(item.Pid);
                item.Image=path;
                item.Program=path!=""?Path.GetFileName(path):item.Pid==4?"System":item.Pid==0?"—":"受限或已退出";
                list.Add(item);
            }
        }
        return list.OrderBy(x=>x.Port).ThenBy(x=>x.Pid).ToArray();
#endif
    }
}

internal sealed partial class CenterForm
{
    private readonly DispatcherTimer portsTimer=new DispatcherTimer(DispatcherPriority.Background);
    private LocalEndpoint[] sockets=new LocalEndpoint[0];
    private string proxyFilter="";
    private void EndpointTools()
    {
        ButtonText("Read","刷新端点");
        Pair(Field("_SocketSearch","搜索端口、地址、进程或 PID",proxyFilter),
             Field("_SocketMode","类型","all","all=全部|Listen=TCP 监听|TCP=所有 TCP|Established=已建立|UDP=UDP 端点"));
        proxyFilter="";
        Pair(Field("_SocketFamily","地址族","all","all=双栈|IPv4=IPv4|IPv6=IPv6"),
             Field("_SocketInterval","自动刷新","0","0=已暂停|2=每 2 秒|5=每 5 秒|15=每 15 秒"));
        var grid=ResultTable("Sockets","本机连接与所属进程",350,"端口|Port|68","进程|Program|130","PID|Pid|65","协议|Protocol|60","地址族|Family|68","本地地址|Local|136","状态|State|115","对端|Remote|185");
        fields.Children.Add(grid);
        var path=Tool("EndpointPath","分析此连接的出口",()=>FollowEndpoint(grid));
        path.IsEnabled=false;
        fields.Children.Add(Line(path));
        grid.SelectionChanged+=delegate{
            var x=grid.SelectedItem as LocalEndpoint;
            path.IsEnabled=x!=null && x.Protocol=="TCP" && x.Remote!=null && x.Remote.Contains(":");
            Detail(x==null?"":x.Protocol+"    "+x.Local+"    端口 "+x.Port+"    PID "+x.Pid+"\r\n"+(String.IsNullOrEmpty(x.Image)?"程序路径不可用。":x.Image));
        };
        C<TextBox>("_SocketSearch").TextChanged+=delegate{DelayFilter("sockets",FilterSockets,sockets.Length);};
        foreach(string name in new[]{"_SocketMode","_SocketFamily"})C<ComboBox>(name).SelectionChanged+=delegate{FilterSockets();};
        C<ComboBox>("_SocketInterval").SelectionChanged+=delegate{
            portsTimer.Stop();int sec;
            if(Int32.TryParse(Get("_SocketInterval"),out sec) && sec>0){
                portsTimer.Interval=TimeSpan.FromSeconds(sec);portsTimer.Start();
                if(!busy && !confirmOpen)ReadPage();
            }
        };
        portsTimer.Tick-=RefreshSockets;portsTimer.Tick+=RefreshSockets;
    }
    private void RefreshSockets(object sender,EventArgs args)
    {
        if(Kind=="Endpoints" && !busy && !closing && !confirmOpen && !writing && DialogOwner.WindowState!=WindowState.Minimized)ReadPage();
    }
    private void FilterSockets()
    {
        if(Kind!="Endpoints" || closing)return;
        string mode=Get("_SocketMode"),family=Get("_SocketFamily"),term=Get("_SocketSearch");
        var list=sockets.Where(x=>(mode=="all" || x.State==mode || x.Protocol==mode) && (family=="all" || x.Family==family) &&
            (term=="" || x.Port.ToString()==term || x.Pid.ToString()==term || (x.Local+" "+x.Remote+" "+x.Program+" "+x.State).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)).ToArray();
        var table=C<DataGrid>("_Sockets");var prior=table.SelectedItem as LocalEndpoint;
        FillTable(table,list);
        if(prior!=null)table.SelectedItem=list.FirstOrDefault(x=>prior.Id==x.Id);
        Note("本机端点    "+list.Length+" / "+sockets.Length+"    ·    "+DateTime.Now.ToString("HH:mm:ss")+"    ·    "+(portsTimer.IsEnabled?"自动刷新中":"已暂停"));
    }
    private async Task ReadEndpoints(CenterRequest request)
    {
        using(var source=new CancellationTokenSource()){
            probeStop=source;
            try{
                var result=await Task.Run(()=>LocalEndpoint.Read(demo,source.Token));
                CheckReadCancellation(request);sockets=result;FilterSockets();
            }finally{probeStop=null;}
        }
    }
    private void StopExtraJobs()
    {
        portsTimer.Stop();portsTimer.Tick-=RefreshSockets;sockets=new LocalEndpoint[0];
        StopTimeline();
    }
}
