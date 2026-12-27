using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

internal sealed partial class CenterForm
{
    // All result tables share the same accessible, virtualized, copyable presentation.
    private DataGrid ResultTable(string key,string name,double height,params string[] headers)
    {
        var table=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
            CanUserDeleteRows=false,CanUserReorderColumns=true,CanUserResizeRows=false,
            CanUserResizeColumns=true,CanUserSortColumns=true,EnableRowVirtualization=true,EnableColumnVirtualization=true,
            SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Single,
            HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
            BorderThickness=new Thickness(1),FontSize=13,RowHeight=32,ColumnHeaderHeight=33,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=height,Margin=new Thickness(0,3,0,8),Visibility=Visibility.Collapsed,
            ClipboardCopyMode=DataGridClipboardCopyMode.IncludeHeader};
        table.SetResourceReference(Control.BackgroundProperty,"Surface");
        table.SetResourceReference(Control.ForegroundProperty,"Ink");
        table.SetResourceReference(Control.BorderBrushProperty,"Line");
        table.SetResourceReference(DataGrid.RowBackgroundProperty,"Surface");
        table.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty,"Subtle");
        table.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty,"Line");
        VirtualizingPanel.SetVirtualizationMode(table,VirtualizationMode.Recycling);
        AutomationName(table,name);
        foreach(string h in headers){
            var a=h.Split('|');
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(7,1,7,1)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(a[1])));
            var width=a.Length<3?110:Int32.Parse(a[2]);
            table.Columns.Add(new DataGridTextColumn{Header=a[0],Binding=new Binding(a[1]){Mode=BindingMode.OneWay},
                SortMemberPath=a[1],ElementStyle=style,MinWidth=48,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        }
        inputs["_"+key]=table;
        return table;
    }
    private static void FillTable(DataGrid table,IList rows)
    {
        table.ItemsSource=rows;
        table.Visibility=rows!=null && rows.Count>0?Visibility.Visible:Visibility.Collapsed;
    }
    private sealed class DnsTableRow
    {
        public string Name {get;set;}
        public string Protocol {get;set;}
        public string Valid {get;set;}
        public string State {get;set;}
        public double? Mean {get;set;}
        public int? P95 {get;set;}
        public int Lost {get;set;}
        public int Variants {get;set;}
        public string Detail {get;set;}
        internal DnsResult Data;
    }
    private static DnsTableRow[] DnsRows(IEnumerable<DnsResult> results)
    {
        return DnsResult.Ranked(results).Select(x=>{
            var s=x.Stats;var last=x.Replies.LastOrDefault();bool valid=s.Count>s.Lost;
            return new DnsTableRow{ Name=x.Endpoint, Protocol=x.Protocol, Valid=x.Useful+"/"+s.Count,
                State=last==null?x.Error:last.State,Mean=valid?(double?)Math.Round(s.Mean,1):null,
                P95=valid?(int?)s.P95:null, Lost=s.Lost,Variants=x.Variants,Data=x,
                Detail=DnsResult.Rank(new[]{x}) };
        }).ToArray();
    }
    private void DnsGrid()
    {
        var table=ResultTable("DnsGrid","DNS 协议对比及延迟（毫秒）",260,"服务器|Name|153","协议|Protocol|68","有效|Valid|60",
            "均值 ms|Mean|80","P95 ms|P95|75","丢包|Lost|60","状态|State|104","结果种类|Variants|84");
        MoreTools.Children.Add(table);
        var use=Tool("PickDns","选择此地址并预览 DNS",delegate{
            var row=table.SelectedItem as DnsTableRow;
            if(row==null || row.Data.Server==null || row.Data.Useful==0)return;
            if(Selected==null)throw new ArgumentException("请先选择一张网卡。");
            if(row.Name.Contains("%"))throw new ArgumentException("不能写入带接口作用域的 DNS。");
            var req=new CenterRequest("Preview","Address",Selected);
            req.Fields[row.Name.Contains(":")?"Dns6":"Dns4"]=row.Name;
            Current=Send(req);
        },"只会配置所选服务器 IP。加密传输策略请在加密 DNS 页另行核对。");
        var path=Tool("AnswersPath","逐个分析解析出口",()=>FollowAnswers(table),"使用这一行已返回的 A 或 AAAA 地址，只查询本机选路和策略。");
        path.Visibility=use.Visibility=Visibility.Collapsed;
        table.SelectionChanged+=delegate{
            var row=table.SelectedItem as DnsTableRow;
            var question=table.Tag as string[];
            path.Visibility=row!=null && row.Data.Useful>0 && question!=null && (question[1]=="A" || question[1]=="AAAA")?Visibility.Visible:Visibility.Collapsed;
            use.Visibility=row!=null && row.Data.Server!=null && row.Data.Useful>0?Visibility.Visible:Visibility.Collapsed;
            if(row!=null)Detail(row.Detail);
        };
        MoreTools.Children.Add(Line(use,path));
    }
}

internal sealed partial class CenterForm
{
    private sealed class ProbeRow
    {
        public string Layer {get;set;}
        public string State {get;set;}
        public string Description {get;set;}
    }
    private readonly System.Collections.ObjectModel.ObservableCollection<ProbeRow> checks=new System.Collections.ObjectModel.ObservableCollection<ProbeRow>();
    private void ProbeTable()
    {
        var table=ResultTable("ProbeTable","分层检查结果",272,"检查项|Layer|137","状态|State|87","本次观测|Description|0");
        table.Columns[2].MinWidth=260;
        table.ItemsSource=checks;
        MoreTools.Children.Add(table);
    }
    private static string ProbeLayer(string line)
    {
        if(line.StartsWith("提示"))return "提示";
        string family=line.Contains("IPv6")?"IPv6 ":line.Contains("IPv4")?"IPv4 ":"";
        if(line.Contains("MTU"))return family+"MTU";
        if(line.Contains("网关"))return "网关";
        if(line.Contains("DNS") || line.Contains("解析"))return "DNS";
        if(line.Contains("HTTPS"))return "HTTPS";
        if(line.Contains("HTTP"))return "HTTP";
        if(line.Contains("TLS") || line.Contains("TCP"))return family+"TCP / TLS";
        if(line.Contains("Ping") || line.Contains("P95"))return family+"延迟";
        return "本机";
    }
    private void ResetProbes()
    {
        checks.Clear();C<DataGrid>("_ProbeTable").Visibility=Visibility.Collapsed;
    }
    private void ProbeItem(string layer,string state,string detail)
    {
        checks.Add(new ProbeRow{Layer=layer,State=state,Description=(detail??"").Replace("\r","").Replace("\n","  ·  ")});
        C<DataGrid>("_ProbeTable").Visibility=Visibility.Visible;
    }
}
