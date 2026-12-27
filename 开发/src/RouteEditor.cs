using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class CenterForm
{
    private CenterItem[] routeItems=new CenterItem[0],trackingRows=new CenterItem[0];
    private TextBlock cidr;
    private void RouteTools()
    {
        PageTools.Children.Add(ToolPair(Field("_Filter","筛选网段、下一跳或来源"),
            Field("_Order","显示与排序","all","all=全部路由|cost=总跃点从低到高|prefix=最长前缀优先|manual=仅可编辑|default=仅默认路由|v4=仅 IPv4|v6=仅 IPv6")));
        C<TextBox>("_Filter").TextChanged+=delegate {if(!loading)DelayFilter("routes",FilterRoutes,routeItems.Length);};
        C<ComboBox>("_Order").SelectionChanged+=delegate {if(!loading)DelayFilter("routes",FilterRoutes,routeItems.Length);};
        PageTools.Children.Add(Line(Tool("NewRoute","新建路由",()=>NewRoute(true)),
            Tool("Choices","比较各卡默认路由",()=>RunRead(new CenterRequest("Read","Gateways",Selected))),
            Tool("ExportRoutes","导出手动路由",ExportRoutes)));
        RouteTable();
        cidr=Caption("填写目标网段可查看掩码、起止地址和容量。");
        var hints=new DockPanel();
        var normalize=Tool("Normalize","填入网络地址",NormalizeRoute);
        DockPanel.SetDock(normalize,Dock.Right);hints.Children.Add(normalize);hints.Children.Add(cidr);
        fields.Children.Insert(1,hints);
        C<TextBox>("Dest").TextChanged+=delegate { UpdateCidr(); };
        UpdateCidr();
        var batch=new StackPanel();
        batch.Children.Add(Caption("文件自动分批，每批最多 40 条，需分别预览和确认。依次填写目标、下一跳、保存方式和跃点。active 仅当前，persistent 永久，absent 删除，删除时末列留空。\n示例    192.0.2.0/24,192.168.1.1,persistent,10"));
        var box=new TextBox { AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,Height=107,MaxLength=16384,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,0,0,6)};
        inputs["_Lines"]=box; AutomationName(box,"手动路由 CSV");
        box.TextChanged+=delegate { if(!changingBatch)pageIndex.Mark(routeBatch); };
        batch.Children.Add(box);
        routeDrafts=new[]{""};routeBatch=0;pageIndex=new RoutePageIndex();
        routeBatchLabel=Caption("");
        batch.Children.Add(Line(Tool("PrevRoute","上一批",()=>RouteBatch(-1)),Tool("NextRoute","下一批",()=>RouteBatch(1)),routeBatchLabel));
        RouteBatch(0);
        batch.Children.Add(Line(Tool("ImportRoutes","从 CSV 载入",LoadRouteFile),Tool("ImportChanges","仅载入差异",()=>LoadRouteFile(true)),Tool("Batch","预览批量变更",PreviewBatch),
            Tool("BundleRoutes","本批加入组合",delegate{
                var lines=CheckedBatch();
                var action=new CenterRequest("Preview","Routes",Selected);
                for(int i=0;i<lines.Length;i++)action.Fields["R"+i.ToString("00")]=lines[i];
                AddDraft(action);
            })));
        batch.Children.Add(ToolPair(Field("_MoveTo","新下一跳（留空不变）"),Field("_SetCost","新路由跃点（留空不变）")));
        batch.Children.Add(Line(Tool("BatchEdit","按表中所选生成草稿",StageRoutes),Tool("ClearBatch","清空本批",()=>C<TextBox>("_Lines").Clear())));
        batch.Children.Add(Caption("按住 Ctrl 或 Shift 多选手动路由。移动下一跳时先新增再移除，每批合计不超过 40 行。仅载入差异会保留清单之外的本机条目。"));
        var panel=Fold("批量导入与更改",batch);inputs["_BatchPanel"]=panel;MoreTools.Children.Add(panel);
        var tracking=new StackPanel();
        tracking.Children.Add(Caption("选择使用本卡 DHCP 网关的 IPv4 永久手动路由。网关改变时会提示，确认同步后才调整下一跳。"));
        tracking.Children.Add(Line(Tool("BindRoute","跟随所选路由",BindRoute),Tool("ReadPlan","查看跟随列表",ReadTracking)));
        var list=new ComboBox {Margin=new Thickness(0,0,0,8)};
        AutomationName(list,"选择网关跟随计划");tracking.Children.Add(list);inputs["_Track"]=list;
        tracking.Children.Add(Line(Tool("Sync","预览同步",()=>TrackingAction(false)),Tool("Unbind","停止跟随",()=>TrackingAction(true))));
        list.SelectionChanged+=delegate {
            if(Kind!="Route" || loading) return;
            var item=list.SelectedItem as CenterItem;
            if(item!=null)Detail(item.Detail);
            UpdateActions();
        };
        var follow=Fold("跟随 DHCP 网关",tracking);inputs["_FollowPanel"]=follow;MoreTools.Children.Add(follow);
    }
    private static void AutomationName(Control c,string text) {System.Windows.Automation.AutomationProperties.SetName(c,text);}
    private void UpdateRouteTools(bool ready)
    {
        foreach(var key in new[]{"_Batch","_ReadPlan","_Choices","_NewRoute"}) inputs[key].IsEnabled=ready;
        inputs["_ExportRoutes"].IsEnabled=ready && routeItems.Any(x=>x.Values.Count>0);
        var item=rows.SelectedItem as CenterItem;
        inputs["_BindRoute"].IsEnabled=ready && item!=null && item.Get("Lifetime")=="persistent" && !item.Get("Dest").Contains(":") && item.Get("Dest")!="0.0.0.0/0" && item.Get("Hop")!="0.0.0.0";
        var track=C<ComboBox>("_Track").SelectedItem as CenterItem;
        inputs["_Unbind"].IsEnabled=ready && track!=null;
        inputs["_Sync"].IsEnabled=ready && track!=null && track.Extra("Status")=="待同步";
    }
    private void RouteEditable(bool value)
    {
        foreach(var key in new[]{"Dest","Hop","Lifetime","Cost"}) inputs[key].IsEnabled=value;
        if(!value){Set("Dest","");Set("Hop","");Set("Cost","");Set("Lifetime","active");}
        else UpdateCidr();
    }
    private void NewRoute(bool focus)
    {
        rows.SelectedIndex=-1;RouteEditable(true);
        Set("Dest","");Set("Hop","");Set("Lifetime","active");Set("Cost","10");UpdateFields();Detail("");
        if(focus){C<TextBox>("Dest").Focus();Note("正在新建手动路由。预览时将核对是否已存在同一条目。");}
        UpdateActions();
    }
    private void ShowRoutes(CenterReply reply)
    {
        routeItems=reply.Items;
        NewRoute(false); FilterRoutes(); Detail(reply.Detail);
        C<ScrollViewer>("FormScroll").ScrollToHome();
    }
    private void FilterRoutes()
    {
        string term=Get("_Filter"); string order=Get("_Order");
        var selected=rows.SelectedItem as CenterItem;
        IEnumerable<CenterItem> list=routeItems;
        if(term!="") list=list.Where(x=>(x.Title+" "+x.Detail).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0);
        switch(order) {
            case "cost":list=list.OrderBy(x=>RouteText.Number(x.Score));break;
            case "prefix":list=list.OrderByDescending(x=>RouteText.Prefix(x.Title));break;
            case "manual":list=list.Where(x=>x.Values.Count>0);break;
            case "default":list=list.Where(x=>x.Title.StartsWith("0.0.0.0/0 ") || x.Title.StartsWith("::/0 "));break;
            case "v4":case "v6":list=list.Where(x=>x.Title.Split('/')[0].Contains(":")==(order=="v6"));break;
        }
        var view=list.ToArray();
        loading=true;
        try {rows.ItemsSource=view;rows.SelectedItem=selected!=null && view.Contains(selected)?selected:null;}
        finally{loading=false;}
        rows.MaxHeight=152;
        ((UIElement)rows.Parent).Visibility=Visibility.Collapsed;
        Visible("ListBoxPanel",routeItems.Length>0);
        routeSelection=true;
        try{
            var table=C<DataGrid>("_RoutesGrid");
            var source=view.Select(x=>new RouteLine(x)).ToArray();
            FillTable(table,source);
            table.SelectedItem=source.FirstOrDefault(r=>r.Item==rows.SelectedItem);
        }finally{routeSelection=false;}
        Text("ListLabel","本卡路由    "+view.Length+" / "+routeItems.Length+"    ·    选择一条以查看详情");
        if(selected!=null && rows.SelectedItem==null)NewRoute(false);
        UpdateActions();
    }
    private void UpdateCidr()
    {
        string network;
        cidr.Text=RouteText.Describe(Get("Dest"),out network);
        inputs["_Normalize"].IsEnabled=network!="" && network!=Get("Dest") && inputs["Dest"].IsEnabled;
    }
    private void NormalizeRoute(){string network;RouteText.Describe(Get("Dest"),out network);if(network!="")Set("Dest",network);}
    private string[] routeDrafts;
    private int routeBatch;
    private bool changingBatch;
    private RoutePageIndex pageIndex;
    private TextBlock routeBatchLabel;
    private void RouteBatch(int delta)
    {
        int next=routeBatch+delta;
        if(next<0 || next>=routeDrafts.Length)return;
        if(delta!=0)routeDrafts[routeBatch]=Get("_Lines");
        routeBatch=next;changingBatch=true;
        try { C<TextBox>("_Lines").Text=routeDrafts[next]; }
        finally { changingBatch=false; }
        inputs["_PrevRoute"].IsEnabled=next>0;
        inputs["_NextRoute"].IsEnabled=next<routeDrafts.Length-1;
        routeBatchLabel.Text="第 "+(next+1)+" / "+routeDrafts.Length+" 批";
    }
    private void LoadRouteFile(){LoadRouteFile(false);}
    private void LoadRouteFile(bool differences)
    {
        string text=OpenText("载入手动路由","路由列表|*.csv;*.txt",8*1024*1024);
        if(text==null)return;
        // The CSV is consumed locally, never passed to a script or writer.
        var req=new CenterRequest("Read","RouteCsv",Selected);
        req.Fields.Add("Source",text);
        if(differences)req.Fields["Diff"]="yes";
        RunRead(req);
    }
    private async Task LoadRouteDrafts(CenterRequest request)
    {
        Note("正在核对整份路由表并分批…");
        bool diff=request.Fields.ContainsKey("Diff");
        var existing=routeItems;
        if(diff) {
            var q=new CenterRequest("Read","Route",Selected);
            var fresh=await Task.Run(()=>channel.Send(q,null));
            CheckReadCancellation(request);fresh.Check(q);existing=fresh.Items;
        }
        var data=await Task.Run(delegate {
            var list=RouteText.Parse(request.Fields["Source"],20000);
            int total=list.Length;
            if(diff)list=RouteChanges.Difference(list,existing);
            return new {Pages=RouteText.Pages(list), Index=new RoutePageIndex(list), Count=list.Length,Total=total};
        });
        CheckReadCancellation(request);
        if(data.Count==0){Note("全部 "+data.Total+" 条均符合，未覆盖现有草稿。");return;}
        routeDrafts=data.Pages;pageIndex=data.Index;routeBatch=0;RouteBatch(0);
        Note((diff?"已跳过 "+(data.Total-data.Count)+" 条相同记录。":"")+"已载入 "+data.Count+" 条，共 "+routeDrafts.Length+" 批。将分别预览、应用和备份。");
    }
    private void ExportRoutes()
    {
        var rowsOut=routeItems.Where(x=>x.Values.Count>0).Select(RouteText.Line).ToArray();
        if(rowsOut.Length==0) return;
        if(SaveText("导出本卡可管理的手动路由","手动路由.csv","CSV 文本|*.csv","Dest,Hop,Lifetime,Cost\r\n"+String.Join("\r\n",rowsOut.Select(x=>x.Replace('|',','))))!=null)
            Note("已导出 "+rowsOut.Length+" 条手动路由。重新导入将自动分批。");
    }
    private string[] CheckedBatch()
    {
        routeDrafts[routeBatch]=Get("_Lines");
        return pageIndex.Validate(routeDrafts,routeBatch);
    }
    private void PreviewBatch(){PreviewLines(CheckedBatch());}
    private void PreviewLines(string[] lines)
    {
        if(lines.Length<1 || lines.Length>40) {Note("每次请选择 1 至 40 条路由。",true);return;}
        var request=new CenterRequest("Preview","Routes",Selected);
        for(int i=0;i<lines.Length;i++)request.Fields["R"+i.ToString("00")]=lines[i];
        RunRead(request);
    }
    private void ReadTracking(){RunRead(new CenterRequest("Read","Tracking",Selected));}
    private void BindRoute()
    {
        var item=rows.SelectedItem as CenterItem;
        if(item==null || item.Values.Count==0)return;
        review=new CenterRequest("Save","Tracking",Selected){Fields=new Dictionary<string,string>(item.Values)};plan=null;
        ShowSheet("跟随 DHCP 网关","保存当前选中行，不保存编辑框中未应用的改动。",item.Title+"\r\n"+item.Detail,
            "跟随记录保存在本机，下一跳变化时仍需确认。","保存跟随","",false);
    }
    private void ShowTracking(CenterReply reply)
    {
        trackingRows=reply.Items;
        var picker=C<ComboBox>("_Track"); picker.ItemsSource=trackingRows;
        var pending=trackingRows.FirstOrDefault(x=>x.Extra("Status")=="待同步");
        picker.SelectedItem=pending??trackingRows.FirstOrDefault();
        C<Expander>("_FollowPanel").IsExpanded=true;
        Detail(reply.Info);C<ScrollViewer>("FormScroll").ScrollToEnd();
    }
    private void TrackingAction(bool remove)
    {
        var x=C<ComboBox>("_Track").SelectedItem as CenterItem;
        if(x==null)return;
        var req=new CenterRequest(remove?"Delete":"Preview",remove?"Tracking":"Follow",Selected){Token=x.Token,Label=x.Title,Revision=x.Extra("Revision")};
        if(!remove){RunRead(req);return;}
        review=req;plan=null;
        ShowSheet("停止跟随","删除这份本地跟随记录。",x.Title,"现有路由将原样保留。","停止跟随","",false);
    }
}

// An edit may touch more than one page before Preview. Commit index deltas only
// after all dirty pages validate, so a failed edit cannot poison the next preview.
internal sealed class RoutePageIndex
{
    private readonly Dictionary<string,int> owner=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int,List<string>> keys=new Dictionary<int,List<string>>();
    private readonly HashSet<int> dirty=new HashSet<int>();
    private static string Key(string row) { return row.Substring(0,row.IndexOf('|',row.IndexOf('|')+1)); }
    internal RoutePageIndex(string[] lines=null)
    {
        if(lines==null)return;
        for(int i=0;i<lines.Length;i++)Add(Key(lines[i]),i/40);
    }
    private void Add(string key,int page)
    {
        List<string> list;
        if(!keys.TryGetValue(page,out list))keys.Add(page,list=new List<string>());
        list.Add(key);owner.Add(key,page);
    }
    internal void Mark(int page) { dirty.Add(page); }
    internal string[] Validate(string[] pages,int current)
    {
        dirty.Add(current);
        string[] result=null;
        var changed=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(int page in dirty.OrderBy(i=>i)) {
            string[] lines;
            try { lines=RouteText.Parse(pages[page]); }
            catch(InvalidDataException e){throw new InvalidDataException("第 "+(page+1)+" 批 · "+e.Message,e);}
            if(page==current)result=lines;
            foreach(string line in lines) {
                var key=Key(line);int previous;
                if((owner.TryGetValue(key,out previous) && !dirty.Contains(previous)) || changed.TryGetValue(key,out previous))
                    throw new InvalidDataException("第 "+(page+1)+" 批与第 "+(previous+1)+" 批重复指定同一路由。");
                changed.Add(key,page);
            }
        }
        foreach(int page in dirty) {
            List<string> prior;
            if(keys.TryGetValue(page,out prior)){foreach(string key in prior)owner.Remove(key);prior.Clear();}
        }
        foreach(var item in changed)Add(item.Key,item.Value);
        dirty.Clear();
        return result;
    }
}

internal static class RouteText
{
    internal static long Number(string text){long n;return Int64.TryParse(text,out n)?n:Int64.MaxValue;}
    internal static int Prefix(string text)
    {
        var fields=text.Split('/',' ');int n;return fields.Length>1 && Int32.TryParse(fields[1],out n)?n:-1;
    }
    internal static string Line(CenterItem x)
    {
        return String.Join("|",x.Get("Dest"),x.Get("Hop"),x.Get("Lifetime"),x.Get("Cost"));
    }
    internal static string[] Pages(string[] lines)
    {
        var pages=new string[(lines.Length+39)/40];
        for(int i=0;i<pages.Length;i++)pages[i]=String.Join("\r\n",lines,i*40,Math.Min(40,lines.Length-i*40)).Replace('|',',');
        return pages;
    }
    internal static string[] Parse(string text,int limit=40)
    {
        var lines=new List<string>();int n=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in text.Replace("\r","").Split('\n')) {
            n++;
            if(String.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#"))continue;
            if(lines.Count==0 && line.Trim()=="Dest,Hop,Lifetime,Cost")continue;
            if(line.Length>240)throw new InvalidDataException("第 "+n+" 行过长。");
            var values=line.Split(',');
            for(int i=0;i<values.Length;i++)values[i]=values[i].Trim();
            if(values.Length!=4 || (values[2]!="active" && values[2]!="absent" && values[2]!="persistent") || line.Contains("|") ||
               values[0]=="" || values[1]=="" || (values[2]=="absent"?values[3]!="":values[3]==""))
                throw new InvalidDataException("请核对第 "+n+" 行的格式、保存方式和跃点。");
            string normalized;IPAddress hop,dest;ushort cost;
            Describe(values[0],out normalized,out dest,true);
            if(normalized=="" || !IPAddress.TryParse(values[1],out hop) || values[1].Contains("%") || values[1].Contains("[") ||
               dest.AddressFamily!=hop.AddressFamily || !ValidEndpoint(dest) || !ValidEndpoint(hop) || IPAddress.IsLoopback(hop) ||
               (hop.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && values[1]!=hop.ToString()) ||
               values[2]!="absent" && (!UInt16.TryParse(values[3],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out cost) ||
                   values[3]!=cost.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                throw new InvalidDataException("第 "+n+" 行需要合法的网络地址、同族下一跳及 0–65535 的跃点。");
            values[0]=normalized;values[1]=hop.ToString();
            if(!seen.Add(normalized+"|"+values[1]))throw new InvalidDataException("第 "+n+" 行重复指定同一路由。");
            lines.Add(String.Join("|",values));
            if(lines.Count>limit) throw new InvalidDataException("本次最多支持 "+limit+" 条。大批量请从 CSV 载入。");
        }
        if(lines.Count==0)throw new InvalidDataException("请先填入需要预览的路由。");
        return lines.ToArray();
    }
    private static bool ValidEndpoint(IPAddress ip)
    {
        if(ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6)return !ip.IsIPv4MappedToIPv6 && !ip.IsIPv6Multicast;
        byte first=ip.GetAddressBytes()[0];
        return first<224 && (first!=0 || ip.Equals(IPAddress.Any));
    }
    internal static string Describe(string value,out string network)
    {
        IPAddress address;
        return Describe(value,out network,out address,false);
    }
    private static string Describe(string value,out string network,out IPAddress address,bool csv)
    {
        network="";address=null;
        if(value=="") return "填写目标网段可查看掩码、起止地址和容量。";
        const string error="请填写 IPv4 或 IPv6 网段及有效前缀长度。";
        var parts=value.Split('/');
        if(parts.Length!=2 || parts[0].Contains("[") || parts[0].Contains("%") || !IPAddress.TryParse(parts[0],out address))return error;
        byte[] bytes=address.GetAddressBytes(); int bits=bytes.Length*8, prefix;
        if(bits==32 && address.ToString()!=parts[0]) return error;
        if(bits==32 && parts[1].Contains(".")){
            IPAddress dotted;
            if(!IPAddress.TryParse(parts[1],out dotted) || dotted.ToString()!=parts[1] || dotted.GetAddressBytes().Length!=4)return error;
            string m=String.Concat(dotted.GetAddressBytes().Select(x=>Convert.ToString(x,2).PadLeft(8,'0')));
            if(m.Contains("01"))return "掩码中的 1 必须连续。";
            prefix=m.Count(x=>x=='1');
        }else if(!Int32.TryParse(parts[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out prefix) || prefix>bits)return error;
        if(csv) {
            for(int i=0;i<bytes.Length;i++)
                if((bytes[i]&(255>>Math.Max(0,Math.Min(8,prefix-8*i))))!=0)return error;
            network=address+"/"+prefix;
            return "";
        }
        var mask=new byte[bytes.Length];var lo=new byte[bytes.Length];var hi=new byte[bytes.Length];
        for(int i=0;i<bytes.Length;i++){
            mask[i]=(byte)(255<<(8-Math.Max(0,Math.Min(8,prefix-8*i))));
            lo[i]=(byte)(bytes[i]&mask[i]); hi[i]=(byte)(lo[i]|~mask[i]);
        }
        network=new IPAddress(lo)+"/"+prefix;
        int free=bits-prefix;
        string count=free<64?(1UL<<free).ToString("N0"):"2^"+free;
        return "掩码  "+new IPAddress(mask)+"    ·    共 "+count+" 个地址\r\n"+new IPAddress(lo)+"  至  "+new IPAddress(hi);
    }
}

internal sealed partial class CenterForm
{
    private bool routeSelection;
    private sealed class RouteLine
    {
        internal readonly CenterItem Item;
        internal RouteLine(CenterItem item){Item=item;}
        public string Prefix { get{return Item.Extra("Dest");} }
        public string Hop { get{return Item.Extra("Hop");} }
        public string Scope { get{return Item.Extra("Scope");} }
        public string Source { get{return Item.Extra("Source");} }
        private static long? Numeric(string text){long n;return Int64.TryParse(text,out n)?(long?)n:null;}
        public long? Cost { get{return Numeric(Item.Extra("Cost"));} }
        public long? Total { get{return Numeric(Item.Score);} }
    }
    private void RouteTable()
    {
        var table=ResultTable("RoutesGrid","路由明细，按 Ctrl 或 Shift 可多选",217,
            "目标网段|Prefix|153","下一跳|Hop|130","总跃点|Total|72","路由跃点|Cost|84","保存方式|Scope|100","来源|Source|90");
        table.SelectionMode=DataGridSelectionMode.Extended;
        table.SelectionChanged+=delegate{
            if(routeSelection || loading || busy || Kind!="Route")return;
            routeSelection=true;
            try{
                var line=table.SelectedItem as RouteLine;
                rows.SelectedItem=line==null?null:line.Item;
                if(table.SelectedItems.Count>1)Note("已选 "+table.SelectedItems.Count+" 条。请展开批量更改来生成草稿。");
                UpdateActions();
            }finally{routeSelection=false;}
        };
        PageTools.Children.Add(table);
    }
    private void SyncRouteSelection(CenterItem item)
    {
        if(routeSelection)return;
        var table=C<DataGrid>("_RoutesGrid");
        routeSelection=true;
        try{table.SelectedItem=table.Items.OfType<RouteLine>().FirstOrDefault(x=>x.Item==item);}
        finally{routeSelection=false;}
    }
    private void StageRoutes()
    {
        if(!String.IsNullOrWhiteSpace(Get("_Lines")))throw new InvalidOperationException("本批已有草稿。请先处理或清空本批。");
        var selected=C<DataGrid>("_RoutesGrid").SelectedItems.Cast<RouteLine>().Select(x=>x.Item).ToArray();
        var changes=RouteChanges.Edit(selected,routeItems,Get("_MoveTo"),Get("_SetCost"));
        C<TextBox>("_Lines").Text=String.Join("\r\n",changes).Replace('|',',');
        Note("已为 "+selected.Length+" 个所选条目生成 "+changes.Length+" 行草稿。请核对新旧下一跳后预览。");
    }
}
internal static class RouteChanges
{
    private static string Key(CenterItem row) {return row.Extra("Dest")+"|"+row.Extra("Hop");}
    internal static string[] Difference(string[] parsed,IEnumerable<CenterItem> existing)
    {
        var current=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in existing){
            all.Add(Key(row));
            if(row.Values.Count>0)current.Add(RouteText.Line(row));
        }
        return parsed.Where(line=>{
            if(current.Contains(line))return false;
            var f=line.Split('|');
            return f[2]!="absent" || all.Contains(f[0]+"|"+f[1]);
        }).ToArray();
    }
    internal static string[] Edit(CenterItem[] selected,IEnumerable<CenterItem> existing,string move,string cost)
    {
        if(selected.Length==0 || selected.Length>40 || selected.Any(x=>x.Values.Count==0))
            throw new ArgumentException("请在表中选择 1 至 40 条可编辑路由。");
        if(move=="" && cost=="")throw new ArgumentException("请填写新下一跳或跃点。");
        if((move+cost).IndexOfAny(new[]{',','|','\r','\n'})>=0)throw new ArgumentException("下一跳和跃点均只能填一个值。");
        var all=new HashSet<string>(existing.Select(Key),StringComparer.OrdinalIgnoreCase);
        var lines=new List<string>();
        foreach(var row in selected){
            string dest=row.Get("Dest"),hop=row.Get("Hop"),n=move==""?hop:move;
            string proposed=RouteText.Parse(String.Join(",",dest,n,row.Get("Lifetime"),cost==""?row.Get("Cost"):cost))[0];
            string next=proposed.Split('|')[1];
            if(proposed.Equals(RouteText.Line(row),StringComparison.OrdinalIgnoreCase))continue;
            if(next!=hop && !all.Add(dest+"|"+next))throw new ArgumentException("目标路径已存在或重复，请核对 "+dest+" 的下一跳。");
            lines.Add(proposed);
            if(next!=hop)lines.Add(dest+"|"+hop+"|absent|");
        }
        if(lines.Count==0)throw new ArgumentException("选择的手动路由都已符合目标。");
        if(lines.Count>40)throw new ArgumentException("本次移动超过 40 行，请减少选择。新旧路径必须在同一批预览。");
        return lines.ToArray();
    }
}
