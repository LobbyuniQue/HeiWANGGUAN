using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Media;

internal sealed class QualityPoint
{
    internal DateTime Time;
    internal int Delay;
    internal bool Loaded;
}
internal sealed class QualityWindow
{
    public string Target {get;set;}
    public int Count {get;set;}
    public double Loss {get;set;}
    public int? P50 {get;set;}
    public int? P95 {get;set;}
    public int? P99 {get;set;}
    public int Outages {get;set;}
    public double Seconds {get;set;}
    public string Recovered {get;set;}
    public string Idle {get;set;}
    public string UnderLoad {get;set;}
    internal static QualityWindow Summarize(string label,QualityPoint[] values,DateTime now)
    {
        var result=new QualityWindow{Target=label,Count=values.Length,Recovered="—"};
        var valid=values.Where(x=>x.Delay>=0).Select(x=>x.Delay).OrderBy(v=>v).ToArray();
        Func<double,int?> percentile=p=>valid.Length==0?(int?)null:valid[(int)Math.Ceiling(valid.Length*p)-1];
        result.P50=percentile(.5);result.P95=percentile(.95);result.P99=percentile(.99);
        result.Loss=Math.Round(100.0*(values.Length-valid.Length)/Math.Max(1,values.Length),1);
        Func<bool,string> mean=load=>{
            var data=values.Where(x=>x.Delay>=0 && x.Loaded==load).Select(x=>x.Delay).ToArray();
            return data.Length==0?"—":data.Average().ToString("0.#");
        };
        result.Idle=mean(false);result.UnderLoad=mean(true);
        DateTime? start=null,last=null;int losses=0;double seconds=0;
        foreach(var point in values){
            if(last.HasValue && (point.Time-last.Value).TotalSeconds>4){
                if(losses>=3)seconds+=(last.Value-start.Value).TotalSeconds;
                start=null;losses=0;
            }
            last=point.Time;
            if(point.Delay<0){
                if(!start.HasValue)start=point.Time;
                if(++losses==3)result.Outages++;
            }else{
                if(losses>=3){seconds+=(point.Time-start.Value).TotalSeconds;result.Recovered=point.Time.ToLocalTime().ToString("HH:mm:ss");}
                losses=0;start=null;
            }
        }
        if(losses>=3){seconds+=(last.Value-start.Value).TotalSeconds;result.Recovered=(now-last.Value).TotalSeconds<4?"未恢复":"暂停时未恢复";}
        result.Seconds=Math.Round(seconds,1);
        return result;
    }
}

internal sealed partial class CenterForm
{
    internal Action<string> MonitorAlert {get;set;}
    private readonly Dictionary<string,Queue<QualityPoint>> samples=new Dictionary<string,Queue<QualityPoint>>();
    private IPAddress[] watched=new IPAddress[0];
    private int alertMs=200;
    private DateTime lastAlert=DateTime.MinValue;
    private Canvas delayChart;
    private Polyline delayPlot,lossPlot;
    private TextBlock graphLegend;
    private DataGrid historyTable;
    private string activeTrace="";
    private bool drawing;
    private void TimelineTools()
    {
        watched=new IPAddress[0];
        var panel=new StackPanel();
        panel.Children.Add(Field("_Watch","附加监测目标（按系统选路）","",null,
            "最多 4 个指定 IP，逗号分隔。启动后每秒发送一次 Ping。网关使用上方独立开关，若对端屏蔽 ICMP，丢包不等于断网。"));
        panel.Children.Add(Line(Tool("WatchDns","加入本卡 DNS",LocalResolvers,
            "仅填入当前网卡的 DNS 地址。启动后测试 ICMP 响应，解析正确性请在 DNS 工具箱中检查。")));
        panel.Children.Add(ToolPair(Field("_Window","时间范围","60","60=最近 1 分钟|300=最近 5 分钟|1800=最近 30 分钟|3600=最近 1 小时"),
            Field("_Alarm","异常阈值（毫秒）","200",null,"连续 3 次超时或高于阈值时提醒。")));
        var notify=new CheckBox{Content="启用托盘通知（至少间隔 60 秒）",Margin=new Thickness(0,2,0,6)};
        inputs["_Notify"]=notify;panel.Children.Add(notify);
        panel.Children.Add(Caption("停止后可更换目标。统计把每秒收发合计 ≥ 1 MiB 的时段归为负载，不会主动制造流量。"));
        panel.Children.Add(Line(Tool("MonitorCsv","导出脱敏 CSV",()=>SaveTrend(false)),Tool("MonitorHtml","导出脱敏 HTML",()=>SaveTrend(true))));
        var fold=Fold("多目标、历史范围与报告",panel);inputs["_TrendOptions"]=fold;
        fields.Children.Insert(1,fold);
        historyTable=ResultTable("Trend","响应统计与连续丢包",235,"目标|Target|155","采样|Count|60","丢包 %|Loss|72","P50|P50|53","P95|P95|53","P99|P99|53","中断|Outages|60","累计秒|Seconds|74","恢复|Recovered|95","空闲 ms|Idle|84","负载 ms|UnderLoad|89");
        historyTable.SelectionChanged+=delegate{
            var r=historyTable.SelectedItem as QualityWindow;
            if(!drawing && r!=null){activeTrace=r.Target;DrawLatency();}
        };
        fields.Children.Add(historyTable);
        graphLegend=Caption("");fields.Children.Add(graphLegend);
        delayChart=new Canvas{Height=105,ClipToBounds=true,Visibility=Visibility.Collapsed};
        delayChart.SetResourceReference(Canvas.BackgroundProperty,"Subtle");
        delayPlot=new Polyline{StrokeThickness=2};delayPlot.SetResourceReference(Shape.StrokeProperty,"Teal");
        lossPlot=new Polyline{StrokeThickness=1.5};lossPlot.SetResourceReference(Shape.StrokeProperty,"Risk");
        delayChart.Children.Add(delayPlot);delayChart.Children.Add(lossPlot);fields.Children.Add(delayChart);
        delayChart.SizeChanged+=delegate{if(Kind=="Monitor")DrawLatency();};
        C<ComboBox>("_Window").SelectionChanged+=delegate{if(!loading){DrawRates();RenderHistory();}};
    }
    private bool StartTimeline()
    {
        try{
            string input=Get("_Watch");
            var targets=input==""?new IPAddress[0]:DnsResult.Servers(input);
            if(targets.Length>4)throw new ArgumentException("最多额外监测 4 个 IP。");
            if(!Int32.TryParse(Get("_Alarm"),out alertMs) || alertMs<1 || alertMs>60000)throw new ArgumentException("提醒阈值应为 1 至 60000 毫秒。");
            watched=targets;inputs["_Watch"].IsEnabled=inputs["_Alarm"].IsEnabled=inputs["_WatchDns"].IsEnabled=false;
            return true;
        }catch(ArgumentException e){Note(e.Message,true);return false;}
    }
    private void StopTimeline()
    {
        watched=new IPAddress[0];
    }
    private int SpanSeconds()
    {
        int n;return Int32.TryParse(Get("_Window"),out n) && n>0?n:60;
    }
    private void RecordTarget(string label,int delay,bool load,DateTime time)
    {
        Queue<QualityPoint> series;
        if(!samples.TryGetValue(label,out series)){
            if(samples.Count>=16)samples.Remove(samples.OrderBy(x=>x.Value.Last().Time).First().Key);
            samples.Add(label,series=new Queue<QualityPoint>());
        }
        series.Enqueue(new QualityPoint{Delay=delay,Loaded=load,Time=time});
        while(series.Count>3600 || time-series.Peek().Time>TimeSpan.FromHours(1))series.Dequeue();
        if(series.Count>=3 && time-lastAlert>TimeSpan.FromSeconds(60) &&
            series.Reverse().Take(3).All(x=>(x.Delay<0 || x.Delay>=alertMs) && (time-x.Time).TotalSeconds<5)){
            lastAlert=time;AddEvent(label+" 连续三次未响应或延迟超出阈值。");
            if(C<CheckBox>("_Notify").IsChecked==true && MonitorAlert!=null)MonitorAlert("监测目标连续三次响应异常，请查看实时监测。");
        }
    }
    private async Task MeasureExtra(int run,LinkSample current,bool ping,double load)
    {
        if(!ping && watched.Length==0){if(samples.Count!=0)RenderHistory();return;}
        var targets=watched.ToList();
        if(ping && current.Gateway!=null && !targets.Contains(current.Gateway))targets.Insert(0,current.Gateway);
        if(ping && (current.Gateway==null || !current.Online))latency.Text="当前没有可检测的网关。";
        var time=DateTime.UtcNow;
        var results=await Task.WhenAll(targets.Select(ip=>current.Online?LinkSample.Latency(ip,demo):Task.FromResult(-1)));
        if(run!=seriesId || closing || Kind!="Monitor")return;
        for(int i=0;i<targets.Count;i++){
            var ip=targets[i];int delay=results[i];
            bool isGateway=ping && Equals(ip,current.Gateway);
            if(isGateway && Get("_Ping")!="on")continue;
            string layer=isGateway?"网关 ":current.Resolvers.Contains(ip)?"DNS 主机 ":"业务目标 ";
            RecordTarget(layer+ip,delay,load>=1048576,time);
            if(!isGateway)continue;
            replies.Enqueue(delay);if(replies.Count>60)replies.Dequeue();
            latency.Text="网关 "+ip+"    "+(delay<0?"未响应":delay+" ms")+"    ·    最近 "+replies.Count+" 次丢包 "+(100.0*replies.Count(x=>x<0)/replies.Count).ToString("0.#")+"%";
            if(delay>=0 && replies.Count>3 && replies.Reverse().Skip(1).Take(3).All(x=>x<0))AddEvent("网关重新响应。");
        }
        RenderHistory();
    }
    private void AddWatchedResolvers(string list)
    {
        if(list==""){Note("没有读取到本卡 DNS。");return;}
        var known=Get("_Watch")==""?new List<IPAddress>():DnsResult.Servers(Get("_Watch")).ToList();
        var all=known.Concat(DnsResult.Servers(list)).Distinct().ToList();
        Set("_Watch",String.Join(", ",all.Take(4)));
        Note(all.Count>4?"最多 4 个目标，已保留原输入并按顺序补足。":"已填入本卡 DNS，启动后才会发送 Ping。");
    }
    private QualityWindow[] CurrentHistory(DateTime now)
    {
        var cutoff=now.AddSeconds(-SpanSeconds());
        return samples.Select(x=>QualityWindow.Summarize(x.Key,x.Value.Where(p=>p.Time>=cutoff).ToArray(),now)).Where(v=>v.Count>0).ToArray();
    }
    private void RenderHistory()
    {
        var list=CurrentHistory(DateTime.UtcNow);
        if(!list.Any(x=>x.Target==activeTrace))activeTrace=list.Length==0?"":list[0].Target;
        drawing=true;
        try{FillTable(historyTable,list);historyTable.SelectedItem=list.FirstOrDefault(x=>x.Target==activeTrace);}
        finally{drawing=false;}
        DrawLatency();
    }
    private void DrawLatency()
    {
        Queue<QualityPoint> series;
        if(!samples.TryGetValue(activeTrace,out series)){graphLegend.Text="";delayChart.Visibility=Visibility.Collapsed;return;}
        delayChart.Visibility=Visibility.Visible;
        double width=delayChart.ActualWidth;if(width<5)return;
        int seconds=SpanSeconds();var now=DateTime.UtcNow;var cutoff=now.AddSeconds(-seconds);
        var points=series.Where(p=>p.Time>=cutoff).ToArray();
        int ceiling=Math.Max(5,points.Select(x=>x.Delay).DefaultIfEmpty().Max());
        graphLegend.Text=activeTrace+"    ·    蓝线为响应延迟（0–"+ceiling+" ms）    红线为最近 10 次丢包率（0–100%）";
        var delays=new PointCollection();var loss=new PointCollection();int n=0;
        for(int i=0;i<points.Length;i++){
            double x=2+(width-4)*(points[i].Time-cutoff).TotalSeconds/seconds;
            if(points[i].Delay<0)n++;else delays.Add(new Point(x,100-96.0*points[i].Delay/ceiling));
            if(i>=10 && points[i-10].Delay<0)n--;
            loss.Add(new Point(x,100-96.0*n/Math.Min(i+1,10)));
        }
        delayPlot.Points=delays;lossPlot.Points=loss;
    }
    internal static string TrendReport(QualityWindow[] data,bool html)
    {
        const string labels="目标序号,样本数,丢包率%,P50毫秒,P95毫秒,P99毫秒,连续丢包事件,累计秒,恢复时刻,空闲毫秒,负载毫秒";
        var rows=new List<string[]>{labels.Split(',')};int number=0;
        foreach(var x in data){
            rows.Add(new object[]{++number,x.Count,x.Loss,x.P50,x.P95,x.P99,x.Outages,x.Seconds,x.Recovered,x.Idle,x.UnderLoad}
                .Select(o=>Convert.ToString(o,System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        }
        if(!html)return String.Join("\r\n",rows.Select(r=>String.Join(",",r.Select(s=>"\""+s.Replace("\"","\"\"")+"\""))));
        return "<!doctype html><html lang=zh-CN><meta charset=utf-8><title>网络监测摘要</title><style>body{font:15px 'Microsoft YaHei',sans-serif;color:#172033;margin:4%}td,th{padding:10px;border-bottom:1px solid #dae1eb}th{background:#e8f0ff}table{border-collapse:collapse}</style><h1>网络监测摘要</h1><p>已隐藏地址和设备。连续三次丢包计为一次事件。未响应可能由 ICMP 策略引起。</p><table>"+
            String.Concat(rows.Select((r,i)=>"<tr>"+String.Concat(r.Select(v=>i==0?"<th>"+WebUtility.HtmlEncode(v)+"</th>":"<td>"+WebUtility.HtmlEncode(v)+"</td>"))+"</tr>"))+"</table></html>";
    }
    private void SaveTrend(bool html)
    {
        var data=CurrentHistory(DateTime.UtcNow);
        if(data.Length==0)throw new InvalidOperationException("还没有可导出的目标样本，请开启网关或填写目标后采样。");
        if(SaveText("导出脱敏监测摘要","网络质量-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+(html?".html":".csv"),
            html?"HTML 报告|*.html":"CSV 表格|*.csv",TrendReport(data,html))!=null)Note("已导出当前时间范围的脱敏统计。");
    }
}
