using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

internal sealed partial class CenterForm
{
    private DispatcherTimer monitorTimer;
    private int seriesId;
    private bool sampling;
    private LinkSample measured;
    private Canvas plot;
    private TextBlock graphScale,rateDown,rateUp,deviceState,paths,latency,events;
    // One time axis for throughput and connection samples, retained only for the last viewed device.
    private sealed class TrafficPoint
    {
        internal DateTime Time; internal double Rx,Tx; internal long? Connections;
    }
    private readonly Queue<TrafficPoint> traffic=new Queue<TrafficPoint>();
    private Guid historyDevice;
    private readonly Queue<int> replies=new Queue<int>();
    private readonly List<string> timeline=new List<string>();
    private Polyline downLine,upLine,connectionLine;
    private TextBlock connectionScale;
    private void ResetMonitorHistory()
    {
        traffic.Clear();timeline.Clear();replies.Clear();measured=null;
        samples.Clear();activeTrace="";lastAlert=DateTime.MinValue;
    }
    private void MonitorTools()
    {
        var id=Selected==null?Guid.Empty:Selected.Id;
        if(id!=historyDevice || traffic.Count>0 && DateTime.UtcNow-traffic.Last().Time>TimeSpan.FromHours(1)){
            ResetMonitorHistory();historyDevice=id;
        }
        replies.Clear();measured=null;
        fields.Children.Add(Field("_Ping","网关延迟","off","off=只看流量与连接变化|on=向本卡网关发送 Ping（每秒最多一次）"));
        C<ComboBox>("_Ping").SelectionChanged+=delegate {
            replies.Clear(); if(latency!=null)latency.Text=Get("_Ping")=="on"?"启动后显示网关延迟和丢包率。":"网关探测已关闭。";
        };
        deviceState=Caption("尚未采样");deviceState.FontWeight=FontWeights.SemiBold;fields.Children.Add(deviceState);
        rateDown=Caption("↓ 接收    —");rateUp=Caption("↑ 发送    —");rateDown.SetResourceReference(TextBlock.ForegroundProperty,"Teal");rateUp.SetResourceReference(TextBlock.ForegroundProperty,"Warning");
        rateDown.FontSize=rateUp.FontSize=18;rateDown.FontWeight=rateUp.FontWeight=FontWeights.SemiBold;
        fields.Children.Add(ToolPair(rateDown,rateUp));
        graphScale=Caption("最近 1 分钟    ·    自动缩放");
        fields.Children.Add(graphScale);
        plot=new Canvas{Height=124,ClipToBounds=true};plot.SetResourceReference(Canvas.BackgroundProperty,"Subtle");
        downLine=new Polyline{StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round};
        upLine=new Polyline{StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round};
        downLine.SetResourceReference(Shape.StrokeProperty,"Teal");
        upLine.SetResourceReference(Shape.StrokeProperty,"Warning");
        for(int i=0;i<=4;i++) {
            double y=1+30*i;
            var guide=new Line{X1=0,X2=4096,Y1=y,Y2=y,StrokeThickness=1};
            guide.SetResourceReference(Shape.StrokeProperty,"Line");plot.Children.Add(guide);
        }
        plot.Children.Add(downLine);plot.Children.Add(upLine);
        plot.SizeChanged+=delegate { if(Kind=="Monitor") DrawRates(); };
        fields.Children.Add(plot);
        connectionScale=Caption("本机 TCP 连接    —");fields.Children.Add(connectionScale);
        var counts=new Canvas{Height=48,ClipToBounds=true};counts.SetResourceReference(Canvas.BackgroundProperty,"Subtle");
        connectionLine=new Polyline{StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round};
        connectionLine.SetResourceReference(Shape.StrokeProperty,"Teal");counts.Children.Add(connectionLine);fields.Children.Add(counts);
        latency=Caption("网关探测已关闭。");fields.Children.Add(latency);
        paths=Caption("默认路由    —");fields.Children.Add(paths);
        TimelineTools();
        Group("连接时间线");events=Caption(timeline.Count==0?"启动后保留本卡最近 30 条连接变化。":String.Join("\r\n",timeline));fields.Children.Add(events);
        if(traffic.Count>0){deviceState.Text="已暂停 · 保留上次采样，点击启动后继续";RenderHistory();}
        monitorTimer=new DispatcherTimer{ Interval=TimeSpan.FromSeconds(1) };
        monitorTimer.Tick+=OnMonitorTick;
    }
    private void ToggleMonitoring()
    {
        if(monitorTimer==null || Selected==null)return;
        if(monitorTimer.IsEnabled){
            inputs["_Watch"].IsEnabled=inputs["_Alarm"].IsEnabled=inputs["_WatchDns"].IsEnabled=true;
            monitorTimer.Stop();seriesId++;sampling=false;measured=null;
            ButtonText("Read","继续监测");AddEvent("已暂停采样");Note("监测已暂停。");return;
        }
        if(!StartTimeline())return;
        ButtonText("Read","暂停监测");seriesId++;monitorTimer.Start();
        AddEvent("启动连接监测");Note("正在监测所选网卡，离开页面自动停止。");
        Current=Measure();
    }
    private void StopMonitoring()
    {
        if(monitorTimer==null)return;
        monitorTimer.Stop();monitorTimer.Tick-=OnMonitorTick;monitorTimer=null;seriesId++;sampling=false;measured=null;
    }
    private void OnMonitorTick(object sender,EventArgs e)
    {
        if(!sampling && monitorTimer!=null && monitorTimer.IsEnabled && !closing && Kind=="Monitor")Current=Measure();
    }
    private void AddEvent(string message)
    {
        timeline.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"    "+message);
        if(timeline.Count>30)timeline.RemoveAt(30);
        events.Text=String.Join("\r\n",timeline);
        if(timeline.Count>1)Note(message);
    }
    private void DrawRates()
    {
        if(plot==null || plot.ActualWidth<2)return;
        int span=SpanSeconds();
        var cutoff=DateTime.UtcNow.AddSeconds(-span);
        var series=traffic.Where(x=>x.Time>=cutoff).ToArray();
        double ceiling=Math.Max(1024,series.Select(p=>Math.Max(p.Rx,p.Tx)).DefaultIfEmpty().Max()*1.12);
        graphScale.Text="最近 "+(span/60)+" 分钟    ·    上限 "+LinkSample.Rate(ceiling);
        var peak=series.Where(x=>x.Connections.HasValue).Select(x=>x.Connections.Value).DefaultIfEmpty().Max();
        var latest=series.LastOrDefault();
        connectionScale.Text="本机 TCP 连接    "+(latest!=null && latest.Connections.HasValue?latest.Connections.Value.ToString():"—")+
            "    ·    峰值 "+peak+"    ·    已建立及等待关闭";
        var down=new PointCollection(series.Length);var up=new PointCollection(series.Length);var connections=new PointCollection(series.Length);
        foreach(var point in series){
            double x=1+(plot.ActualWidth-2)*(point.Time-cutoff).TotalSeconds/span;
            down.Add(new Point(x,121-120*point.Rx/ceiling));
            up.Add(new Point(x,121-120*point.Tx/ceiling));
            if(point.Connections.HasValue)connections.Add(new Point(x,45-42.0*point.Connections.Value/Math.Max(1,peak)));
        }
        downLine.Points=down;upLine.Points=up;connectionLine.Points=connections;
    }
    private async Task Measure()
    {
        int run=seriesId;sampling=true;Guid card=Selected.Id;bool ping=Get("_Ping")=="on";
        try {
            var current=await Task.Run(()=>LinkSample.Capture(card,demo));
            if(run!=seriesId || closing)return;
            foreach(string change in current.Changes(measured))AddEvent(change);
            if(measured==null || !Equals(current.Gateway,measured.Gateway) || current.State!=measured.State)replies.Clear();
            double seconds=measured==null?0:(current.Ticks-measured.Ticks)/(double)Stopwatch.Frequency;
            deviceState.Text=current.State+"    ·    "+current.Speed+"    ·    "+DateTime.Now.ToString("HH:mm:ss");
            var point=new TrafficPoint{Time=DateTime.UtcNow,Connections=current.Connections};
            if(current.Online && measured!=null && measured.Online && seconds>0 && seconds<8 && current.Rx>=measured.Rx && current.Tx>=measured.Tx){
                double down=(current.Rx-measured.Rx)/seconds,up=(current.Tx-measured.Tx)/seconds;
                rateDown.Text="↓ 接收    "+LinkSample.Rate(down);rateUp.Text="↑ 发送    "+LinkSample.Rate(up);
                point.Rx=down;point.Tx=up;
            }else{
                rateDown.Text="↓ 接收    —";rateUp.Text="↑ 发送    —";
            }
            traffic.Enqueue(point);
            while(traffic.Count>3600 || (point.Time-traffic.Peek().Time).TotalHours>1)traffic.Dequeue();
            measured=current;DrawRates();paths.Text="默认路由（按总跃点排序）    "+current.Routes;
            if(!ping)latency.Text="网关探测已关闭。";
            await MeasureExtra(run,current,ping,point.Rx+point.Tx);
        }catch(Exception e){
            if(run==seriesId && !closing){
                measured=null;deviceState.Text="本次读取失败，将在下次采样重试。";
                Note(e.GetBaseException().Message,true);
            }
        }finally{if(run==seriesId)sampling=false;}
    }
}

internal sealed class LinkSample
{
    internal string State,Speed,Routes;
    internal long Rx,Tx,Ticks;
    internal long? Connections;
    internal IPAddress[] Resolvers=new IPAddress[0];
    internal bool Online;
    internal IPAddress Gateway;
    internal Dictionary<Guid,string> Devices=new Dictionary<Guid,string>();
    internal static string Rate(double bytes)
    {
        int i=0;while(bytes>=1024 && i<4){i++;bytes/=1024;}
        return bytes.ToString("0.##")+" "+new[]{"B/s","KiB/s","MiB/s","GiB/s","TiB/s"}[i];
    }
    internal IEnumerable<string> Changes(LinkSample before)
    {
        if(before==null)yield break;
        if(before.State!=State)yield return Online?"所选网卡重新连接":"所选网卡  "+State;
        if(!Equals(Gateway,before.Gateway))yield return "本卡网关已改变";
        if(before.Routes!=Routes)yield return "默认路由或 /1 分流发生变化    "+Routes;
        foreach(var id in Devices.Keys.Except(before.Devices.Keys))yield return "发现网卡    "+Devices[id];
        foreach(var id in before.Devices.Keys.Except(Devices.Keys))yield return "移除网卡    "+before.Devices[id];
    }
    internal static LinkSample Capture(Guid id,bool demo)
    {
        var s=new LinkSample{Ticks=Stopwatch.GetTimestamp(),State="设备不在场",Speed="速率未知",Routes="未知"};
        if(demo){
            double t=s.Ticks/(double)Stopwatch.Frequency;
            s.Rx=(long)((t+Math.Sin(t)*.7)*900000);s.Tx=(long)((t+Math.Cos(t)*.6)*250000);
            s.Connections=(long)(37+8*Math.Sin(t));s.Resolvers=new[]{IPAddress.Parse("192.0.2.53"),IPAddress.Parse("2001:db8::53")};
            s.State="模拟连接";s.Speed="1 Gbps";s.Online=true;s.Gateway=IPAddress.Parse("192.0.2.1");s.Routes="IPv4 #14 → 192.0.2.1（15）";return s;
        }
#if !NETWORK_DEMO
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            Guid guid;
            if(nic.NetworkInterfaceType==NetworkInterfaceType.Loopback || !Guid.TryParse(nic.Id,out guid))continue;
            s.Devices[guid]=nic.Name;
            if(guid!=id)continue;
            s.Online=nic.OperationalStatus==OperationalStatus.Up;
            s.State=s.Online?"已连接":nic.OperationalStatus==OperationalStatus.Down?"已断开":"未就绪 · "+nic.OperationalStatus;
            if(!s.Online)continue;
            if(nic.Speed>0)s.Speed=nic.Speed>=1000000000?(nic.Speed/1e9).ToString("0.##")+" Gbps":(nic.Speed/1e6).ToString("0.##")+" Mbps";
            var counters=nic.GetIPStatistics();s.Rx=counters.BytesReceived;s.Tx=counters.BytesSent;
            var props=nic.GetIPProperties();
            s.Resolvers=props.DnsAddresses.ToArray();
            int index=nic.Supports(NetworkInterfaceComponent.IPv4)?props.GetIPv4Properties().Index:props.GetIPv6Properties().Index;
            s.Gateway=ChangeEvidence.PreferredGateway(index,props.GatewayAddresses.Select(x=>x.Address));
        }
        s.Routes=NativeInventory.DefaultPaths();
        try {
            var global=IPGlobalProperties.GetIPGlobalProperties();
            s.Connections=(Socket.OSSupportsIPv4?global.GetTcpIPv4Statistics().CurrentConnections:0)+
                (Socket.OSSupportsIPv6?global.GetTcpIPv6Statistics().CurrentConnections:0);
        }catch(NetworkInformationException){s.Connections=null;}
        catch(PlatformNotSupportedException){s.Connections=null;}
#endif
        return s;
    }
    internal static async Task<int> Latency(IPAddress gateway,bool demo)
    {
        if(demo){await Task.Delay(10);return 3;}
#if !NETWORK_DEMO
        try{
            using(var p=new Ping()){
                var result=await p.SendPingAsync(gateway,720);
                if(result.Status==IPStatus.Success)return (int)result.RoundtripTime;
            }
        }catch(PingException){return -1;}catch(SocketException){return -1;}
#endif
        return -1;
    }
}
