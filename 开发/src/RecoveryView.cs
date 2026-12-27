using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class CenterForm
{
    private int historyPage,historyPages=1;
    private string historyGroup="";
    private int previousHistoryPage;
    private bool recoveryGuide;
    private CenterItem[] snapshotIndex=new CenterItem[0];
    private TextBlock historyLabel;
    private CenterReply snapshot;
    private string compareToken="";
    private readonly string[] parts={"Mode4","Dns4","Mode6","Dns6"};
    private void HistoryTools()
    {
        historyGroup="";
        var guide=Caption("1 选择待复查记录并确认原进程已退出。    2 核对改动并勾选范围。    3 预览当前差异，确认后恢复。");
        guide.Visibility=recoveryGuide?Visibility.Visible:Visibility.Collapsed;
        PageTools.Children.Add(Line(Tool("Guide",recoveryGuide?"查看全部记录":"未完成操作恢复向导",delegate {
            recoveryGuide=!recoveryGuide;historyPage=0;historyGroup="";
            ButtonText("_Guide",recoveryGuide?"查看全部记录":"未完成操作恢复向导");
            guide.Visibility=recoveryGuide?Visibility.Visible:Visibility.Collapsed;
            RunRead(Make("Read"));
        }),Tool("ShowGroup","查看完整组合",OpenHistoryGroup)));
        PageTools.Children.Add(guide);
        undoBox=new StackPanel(); MoreTools.Children.Add(undoBox);
        historyLabel=Caption("按日期从新到旧，每页 20 条");
        PageTools.Children.Add(Line(Tool("Prev","上一页",()=>BrowseHistory(-1)),Tool("Next","下一页",()=>BrowseHistory(1)),historyLabel));
        HistoryReviewTools();
    }
    private static void MarkHistoryGroups(CenterReply reply)
    {
        string previous="";
        foreach(var row in reply.Items){
            string group=row.Get("Group");
            row.HistoryHeading=group!="" && group!=previous ? group.Substring(0,Math.Min(11,group.Length))+
                "    ·    "+row.Get("GroupCount")+" 步    "+row.Get("Time"):null;
            previous=group;
        }
    }
    private void OpenHistoryGroup()
    {
        var item=rows.SelectedItem as CenterItem;
        var request=Make("Read");
        if(historyGroup!=""){
            request.Fields.Remove("GroupToken");
            request.Fields["Page"]=previousHistoryPage.ToString();
            if(recoveryGuide)request.Fields["Pending"]="yes";
        }else if(item!=null && item.Get("Group")!=""){
            previousHistoryPage=historyPage;
            request.Fields.Remove("Pending");
            request.Fields["GroupToken"]=item.Token;
        }else return;
        RunRead(request);
    }
    private void SetHistoryPage(CenterReply result)
    {
        int n;historyPage=result.Fields.ContainsKey("Page") && Int32.TryParse(result.Fields["Page"],out n)?n:0;
        historyPages=result.Fields.ContainsKey("Pages") && Int32.TryParse(result.Fields["Pages"],out n)?n:1;
        historyGroup=ReadValue(result,"GroupToken");
        historyLabel.Text=historyGroup!=""?result.Info:"第 "+(historyPage+1)+" / "+historyPages+" 页    ·    每页 20 条";
        ButtonText("_ShowGroup",historyGroup!=""?"返回记录列表":"查看完整组合");
    }
    private void BrowseHistory(int delta)
    {
        int next=historyPage+delta;
        if(next<0 || next>=historyPages)return;
        var req=Make("Read");
        req.Fields["Page"]=next.ToString();RunRead(req);
    }
    private void FilterSnapshots()
    {
        if(loading || busy || Kind!="Snapshots")return;
        var term=Get("_SnapshotSearch");var kind=Get("_SnapshotKind");
        var list=snapshotIndex.Where(i=>(i.Title+" "+i.Token+" "+i.Detail).IndexOf(term,StringComparison.CurrentCultureIgnoreCase)>=0 &&
            (kind=="all" || kind==i.Get("Type") || kind=="pin" && i.Get("Pinned")=="True")).ToArray();
        var previous=SelectedSnapshot;
        loading=true;
        try{
            rows.ItemsSource=list;
            if(previous!=null && list.Contains(previous))rows.SelectedItem=previous;
            else {snapshot=null;compareToken="";Detail(list.Length==0?"没有匹配的快照。":"请选择要查看的快照。");}
            Visible("ListBoxPanel",list.Length>0);Text("ListLabel","筛选结果    "+list.Length+" / "+snapshotIndex.Length);
        }finally{loading=false;}
        UpdateActions();
    }
    private void SnapshotTools()
    {
        PageTools.Children.Add(ToolPair(Field("_SnapshotSearch","搜索名称、日期或编号"),
            Field("_SnapshotKind","分类","all","all=全部快照|pin=已固定|Initial=初始配置|Good=已确认可用|Manual=手动快照")));
        C<TextBox>("_SnapshotSearch").TextChanged+=delegate {if(!loading)DelayFilter("snapshots",FilterSnapshots,snapshotIndex.Length);};
        C<ComboBox>("_SnapshotKind").SelectionChanged+=delegate {if(!loading)FilterSnapshots();};
        var cleanup=new StackPanel();
        cleanup.Children.Add(Caption("仅对本卡未固定的「已确认可用」快照生效。按最早时间先清理，初始、手动和固定快照保留。0 表示不限。"));
        cleanup.Children.Add(ToolPair(Field("_Days","最多保留天数","90"),Field("_Limit","本卡总容量目标（MiB）","32")));
        cleanup.Children.Add(Tool("Retention","预览可清理的快照",delegate {
            if(Selected==null)return;
            var req=new CenterRequest("Preview","Retention",Selected);
            req.Fields["Days"]=Get("_Days");req.Fields["Limit"]=Get("_Limit");RunRead(req);
        }));
        MoreTools.Children.Add(Fold("保留期限与容量管理",cleanup));
        PageTools.Children.Add(Line(Tool("Manual","新建快照",ManualSnapshot),Tool("Pin","固定快照",PinSnapshot),Tool("Last","恢复最近可用",LastGood)));
        ArchiveTools();
        fields.Children.Add(Field("_Range","恢复范围","address","address=选中的地址与 DNS|routes=选中的手动路由（合并）|both=地址、DNS 与选中路由一起恢复"));
        C<ComboBox>("_Range").SelectionChanged+=delegate {if(!loading)UpdateActions();};
        var select=new WrapPanel();
        foreach(string key in parts){
            var cb=new CheckBox {Content="IPv"+key.Last()+(key.StartsWith("Dns")?" DNS":" 地址及网关"),Margin=new Thickness(0,3,15,7)};
            cb.Click+=delegate {UpdateActions();};
            inputs["_"+key]=cb; select.Children.Add(cb);
        }
        fields.Children.Add(select);slots["_Parts"]=select;
        var group=new StackPanel();
        var list=new ListBox{MaxHeight=142,MinHeight=48,SelectionMode=SelectionMode.Multiple};
        AutomationName(list,"要恢复的手动路由");
        list.SelectionChanged+=delegate {if(!loading)UpdateActions();};
        inputs["_RestoreList"]=list;group.Children.Add(list);
        group.Children.Add(Caption("点击选择一条或多条，最多 40 条。保留其他手动路由。组合恢复时，对应默认路由由地址和网关设置处理。"));
        fields.Children.Add(group);slots["_RestoreSection"]=group;
        var diff=new DockPanel{Margin=new Thickness(0,4,0,0)};
        var compare=Tool("Compare","对比快照",CompareSnapshot);DockPanel.SetDock(compare,Dock.Right);
        diff.Children.Add(compare);
        var choices=new ComboBox{Margin=new Thickness(0,0,8,6)};AutomationName(choices,"选择对照快照");
        inputs["_CompareWith"]=choices;
        choices.SelectionChanged+=delegate { if(!loading) UpdateActions(); };
        diff.Children.Add(choices);fields.Children.Add(diff);
    }
    private CenterItem SelectedSnapshot {get{return rows.SelectedItem as CenterItem;}}
    private bool HasSnapshot {get{return snapshot!=null && SelectedSnapshot!=null && snapshot.Token==SelectedSnapshot.Token;}}
    private bool CanRestore {
        get {
            if(!HasSnapshot) return false;
            if(Get("_Range")!="address") {
                int count=C<ListBox>("_RestoreList").SelectedItems.Count;
                if(count<1 || count>40)return false;
                if(Get("_Range")=="routes")return true;
            }
            return parts.Any(k=>snapshot.Fields.ContainsKey(k) && C<CheckBox>("_"+k).IsChecked==true);
        }
    }
    private void UpdateSnapshotTools(bool ready)
    {
        bool has=HasSnapshot;
        inputs["_Manual"].IsEnabled=ready;
        inputs["_Pin"].IsEnabled=ready && has && SelectedSnapshot.Get("Type")!="Initial";
        ButtonText("_Pin",has && SelectedSnapshot.Get("Pinned")=="True"?"取消固定":"固定快照");
        inputs["_Last"].IsEnabled=ready && snapshotIndex.Any(x=>x.Get("Type")=="Good");
        bool routes=Get("_Range")!="address";
        Toggle("_RestoreSection",routes && has);Toggle("_Parts",Get("_Range")!="routes" && has);Toggle("_Range",has);
        var other=C<ComboBox>("_CompareWith").SelectedItem as CenterItem;
        inputs["_Compare"].IsEnabled=ready && has && other!=null && other.Token!=snapshot.Token;
        inputs["_CompareWith"].IsEnabled=has && rows.Items.Count>1;
    }
    private void ManualSnapshot()
    {
        if(Selected==null)return;
        review=new CenterRequest("Save","Snapshots",Selected);plan=null;
        review.Fields["Note"]=Get("_SnapNote");
        ShowSheet("保存网卡快照","读取系统现状，未应用的草稿不在其中。",Selected.Summary+"\r\n\r\n可恢复的 IPv4 / IPv6、网关、DNS 和手动路由将加密保存。","不修改网络配置。","保存快照","",true);
        var box=C<TextBox>("ExtraInput");box.Text="手动快照 "+DateTime.Now.ToString("yyyyMMdd-HHmmss");box.SelectAll();
    }
    private void PinSnapshot()
    {
        if(HasSnapshot)RunRead(new CenterRequest("Pin","Snapshots",Selected){Token=snapshot.Token});
    }
    private void ShowSnapshots(CenterReply reply)
    {
        snapshot=null;compareToken="";ClearComparison();
        loading=true;
        try{
            var ordered=reply.Items.OrderByDescending(x=>x.Get("Pinned")=="True").ThenByDescending(x=>x.Get("Stamp")).ToArray();
            snapshotIndex=ordered;Set("_SnapshotSearch","");Set("_SnapshotKind","all");
            rows.ItemsSource=ordered; rows.SelectedIndex=-1;rows.MaxHeight=140;
            C<ComboBox>("_CompareWith").ItemsSource=ordered.ToArray();
            Visible("ListBoxPanel",ordered.Length>0);Text("ListLabel","选择快照    ·    ★ 已固定");
            Detail(ordered.Length==0?"此网卡还没有快照。点击「新建快照」保存当前配置。":"");
        }finally{loading=false;}
        C<ScrollViewer>("FormScroll").ScrollToHome();
    }
    private CenterRequest SnapshotRead(CenterItem entry)
    {
        return new CenterRequest("Read","SnapshotDetail",Selected){Token=entry.Token};
    }
    private async Task LoadFirstSnapshot(CenterReply reply,string token)
    {
        if(reply.Items.Length==0)return;
        var first=reply.Items.FirstOrDefault(x=>x.Token==token)??reply.Items[0];
        rows.SelectedItem=first;rows.ScrollIntoView(first);
        var req=SnapshotRead(first);
        var data=await Task.Run(()=>channel.Send(req,null));
        CheckReadCancellation(req);data.Check(req);ShowSnapshot(data);
    }
    private void ReadSnapshot(CenterItem selected)
    {
        snapshot=null;compareToken="";Detail("");RunRead(SnapshotRead(selected));
    }
    private void ShowSnapshot(CenterReply reply)
    {
        ClearComparison();
        if(SelectedSnapshot==null || reply.Token!=SelectedSnapshot.Token)throw new InvalidOperationException("快照选择已变化，请刷新。");
        snapshot=reply;compareToken="";
        loading=true;
        try {
            var list=C<ListBox>("_RestoreList");
            list.ItemsSource=snapshot.Items;list.UnselectAll();
            var against=C<ComboBox>("_CompareWith");
            against.SelectedItem=rows.Items.Cast<CenterItem>().FirstOrDefault(x=>x.Token!=snapshot.Token);
            foreach(var k in parts){
                var cb=C<CheckBox>("_"+k);bool available=snapshot.Fields.ContainsKey(k) && snapshot.Fields[k]!="keep";
                cb.IsEnabled=available;cb.IsChecked=available;
            }
            Set("_Range","address");
            int protectedRows=snapshot.Items.Count(i=>i.Extra("Protected")=="yes");
            Detail((protectedRows>0?"保护提示    "+protectedRows+" 条隧道临时路由默认不选，可能由 VPN 管理。\r\n":"")+snapshot.Detail);
        } finally {loading=false;}
    }
    private void CompareSnapshot()
    {
        var item=C<ComboBox>("_CompareWith").SelectedItem as CenterItem;
        if(item==null || !HasSnapshot || item.Token==snapshot.Token)return;
        compareToken=item.Token;RunRead(SnapshotRead(item));
    }
    private static string PartText(CenterReply snap,string key)
    {
        string value;return !snap.Fields.TryGetValue(key,out value)?"未收录":value==""?"无":value=="auto"?(key=="Mode6"?"无手动地址":"自动"):value=="static"?"手动":value;
    }
    internal static string Compare(CenterReply current,CenterReply other)
    {
        var lines=new List<string>();
        for(int i=0;i<ProfileFiles.Keys.Length;i++){
            string key=ProfileFiles.Keys[i],before=PartText(other,key),after=PartText(current,key);
            if(before!=after)lines.Add(ProfileFiles.Labels[i]+"    "+before+"  →  "+after);
        }
        var left=other.Items.Select(RouteText.Line).ToArray();var right=current.Items.Select(RouteText.Line).ToArray();
        lines.AddRange(left.Except(right).Select(x=>"仅对照    "+x));
        lines.AddRange(right.Except(left).Select(x=>"仅所选    "+x));
        string header="对照    "+other.Detail.Split('\r','\n').FirstOrDefault()+"\r\n所选    "+current.Detail.Split('\r','\n').FirstOrDefault();
        return header+"\r\n\r\n"+(lines.Count==0?"可恢复的字段一致。":"差异    对照  →  所选\r\n"+String.Join("\r\n",lines));
    }
    internal static CenterItem LatestGood(IEnumerable<CenterItem> all)
    {
        return all.Where(x=>x.Get("Type")=="Good").OrderByDescending(x=>x.Get("Stamp"),StringComparer.Ordinal)
            .ThenByDescending(x=>x.Token,StringComparer.Ordinal).FirstOrDefault();
    }
    private void LastGood()
    {
        var last=LatestGood(snapshotIndex);
        if(last==null)return;
        Current=ShowGood(last);
    }
    private async Task ShowGood(CenterItem good)
    {
        ResetFilters();
        loading=true;
        try {
            Set("_SnapshotSearch","");Set("_SnapshotKind","all");rows.ItemsSource=snapshotIndex;
            Visible("ListBoxPanel",true);Text("ListLabel","本卡最新可用快照 · 已清除筛选");
            rows.SelectedItem=good;rows.ScrollIntoView(good);
        } finally{loading=false;}
        snapshot=null;compareToken="";Detail("");
        var read=SnapshotRead(good);
        read.Fields["ChangedOnly"]="yes";
        await Send(read);
        if(closing || busy || Kind!="Snapshots" || SelectedSnapshot!=good || !CanRestore)return;
        var req=AddressRestore();
        var combine=snapshot.Items.Where(x=>x.Extra("Unchanged")!="yes" && x.Extra("Protected")!="yes" && !CoveredByAddress(req,x)).ToArray();
        if(combine.Length>40) {Note("超过 40 条手动路由有变化，请按范围分批预览。",true);return;}
        if(combine.Length>0){
            Set("_Range","both");
            var list=C<ListBox>("_RestoreList");
            foreach(var row in combine) list.SelectedItems.Add(row);
            IncludeRoutes(req,combine);
        }
        await Send(req);
    }
    private static bool CoveredByAddress(CenterRequest req,CenterItem row)
    {
        return row.Get("Dest")=="0.0.0.0/0" && req.Fields.ContainsKey("Mode4") ||
            row.Get("Dest")=="::/0" && req.Fields.ContainsKey("Mode6");
    }
    private static void IncludeRoutes(CenterRequest req,IEnumerable<CenterItem> entries)
    {
        int n=0;
        foreach(var x in entries) {
            if(CoveredByAddress(req,x))continue;
            req.Fields["R"+n.ToString("00")]=RouteText.Line(x);n++;
        }
        if(n>0)req.Kind="Recovery";
    }
    private CenterRequest AddressRestore()
    {
        var req=new CenterRequest("Preview","Address",Selected);
        foreach(var key in parts) {
            if(!snapshot.Fields.ContainsKey(key) || C<CheckBox>("_"+key).IsChecked!=true)continue;
            req.Fields[key]=snapshot.Fields[key];
            if(key.StartsWith("Mode") && snapshot.Fields[key]=="static"){
                foreach(string k in new[]{"Ip"+key.Last(),"Gw"+key.Last()})req.Fields[k]=snapshot.Fields[k];
            }
        }
        return req;
    }
    private void PreviewRestore()
    {
        if(!CanRestore)return;
        if(Get("_Range")=="routes") PreviewLines(C<ListBox>("_RestoreList").SelectedItems.OfType<CenterItem>().Select(RouteText.Line).ToArray());
        else {
            var req=AddressRestore();
            if(Get("_Range")=="both") IncludeRoutes(req,C<ListBox>("_RestoreList").SelectedItems.OfType<CenterItem>());
            RunRead(req);
        }
    }
}

internal sealed partial class CenterForm
{
    private CenterReply lastReview;
    private sealed class ChangeLine
    {
        public string Label {get;set;}
        public string Previous {get;set;}
        public string Target {get;set;}
        public string Now {get;set;}
        public string Status {get;set;}
        public bool Warning {get{return Status=="其他变化" || Status=="未能读取" || Status=="无写后值";}}
    }
    private void AddComparison(bool history)
    {
        var table=history?
            ResultTable("Comparison","记录原值、操作目标与当前值",264,"配置项|Label|124","原值|Previous|142","记录目标|Target|142","当前值|Now|146","状态|Status|118"):
            ResultTable("Comparison","快照差异",264,"配置项|Label|162","对照快照|Previous|175","所选快照 / 现值|Now|189","变化|Status|88");
        var style=new Style(typeof(DataGridRow));
        var warning=new DataTrigger{Binding=new System.Windows.Data.Binding("Warning"),Value=true};
        warning.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("Risk")));
        warning.Setters.Add(new Setter(Control.FontWeightProperty,FontWeights.SemiBold));
        style.Triggers.Add(warning);table.RowStyle=style;
        MoreTools.Children.Add(table);
    }
    private void ClearComparison()
    {
        lastReview=null;
        if(inputs.ContainsKey("_Comparison"))FillTable(C<DataGrid>("_Comparison"),null);
    }
    private void RenderComparison(ChangeLine[] lines)
    {
        var table=C<DataGrid>("_Comparison");
        FillTable(table,lines);
        if(lines.Length>0)table.BringIntoView();else C<ScrollViewer>("FormScroll").ScrollToEnd();
    }
    private static ChangeLine[] CompareFields(CenterReply current,CenterReply other)
    {
        var result=new List<ChangeLine>();
        for(int i=0;i<ProfileFiles.Keys.Length;i++) {
            string key=ProfileFiles.Keys[i],before=PartText(other,key),after=PartText(current,key);
            if(before!=after)result.Add(new ChangeLine{Label=ProfileFiles.Labels[i],Previous=before,Now=after,Status="修改"});
        }
        var left=other.Items.Select(RouteText.Line).ToArray();var right=current.Items.Select(RouteText.Line).ToArray();
        result.AddRange(left.Except(right).Select(s=>new ChangeLine{Label="手动路由",Previous=s,Now="—",Status="仅对照"}));
        result.AddRange(right.Except(left).Select(s=>new ChangeLine{Label="手动路由",Previous="—",Now=s,Status="仅所选"}));
        return result.ToArray();
    }
    private void HistoryReviewTools()
    {
        lastReview=null;
        MoreTools.Children.Add(Line(Tool("ThreeWay","核对三方差异",()=>HistoryAction("ReviewChange")),
            Tool("GroupUndo","预览整组撤销",()=>HistoryAction("GroupUndo")),Tool("Reconcile","补记复核结果",RecordObservation)));
        AddComparison(true);
    }
    private void UpdateHistoryTools(bool ready)
    {
        var item=rows.SelectedItem as CenterItem;
        bool available=ready && item!=null && item.Get("Damaged")!="yes" && (loadedHistory==item.Token || !String.IsNullOrEmpty(item.Detail));
        inputs["_ThreeWay"].IsEnabled=available;
        bool group=item!=null && item.Get("Group")!="" && item.Get("GroupCount")!="" && item.Get("GroupCount")!="0";
        inputs["_ShowGroup"].Visibility=group || historyGroup!=""?Visibility.Visible:Visibility.Collapsed;
        inputs["_ShowGroup"].IsEnabled=ready && (group || historyGroup!="");
        inputs["_GroupUndo"].Visibility=group?Visibility.Visible:Visibility.Collapsed;
        inputs["_GroupUndo"].IsEnabled=available && group && item.Get("Outcome")=="已核实";
        bool can=available && lastReview!=null && lastReview.Token==item.Token && lastReview.Fields.ContainsKey("Decision") && lastReview.Fields["Decision"]!="";
        inputs["_Reconcile"].Visibility=can?Visibility.Visible:Visibility.Collapsed;
    }
    private void HistoryAction(string kind)
    {
        var item=rows.SelectedItem as CenterItem;
        if(item==null)return;
        ClearComparison();
        RunRead(new CenterRequest(kind=="GroupUndo"?"Preview":"Read",kind){Token=item.Token});
    }
    private void ShowChangeReview(CenterRequest req,CenterReply reply)
    {
        if(req.Kind=="ReviewChange"){
            if(rows.SelectedItem==null || req.Token!=reply.Token || reply.Token!=((CenterItem)rows.SelectedItem).Token)
                throw new InvalidOperationException("记录已变化，请重新选择。");
            lastReview=reply;
        }
        Detail(reply.Detail);
        RenderComparison(reply.Items.Select(item=>new ChangeLine{Label=item.Title,Previous=item.Get("Original"),
            Target=item.Get("Target"),Now=item.Get("Current"),Status=item.Get("State")}).ToArray());
    }
    private void RecordObservation()
    {
        if(lastReview==null || rows.SelectedItem==null || lastReview.Token!=((CenterItem)rows.SelectedItem).Token || lastReview.Fields["Decision"]=="")return;
        review=new CenterRequest("Save","Reconcile"){Token=lastReview.Token,Revision=lastReview.Stamp};plan=null;
        ShowSheet("为未完成的记录补记现状","仅记录本次核对的结果，无法据此认定当时的修改来源。",
            lastReview.Fields["Decision"]+"\r\n"+lastReview.Token+"\r\n"+lastReview.Detail,
            "保存前将重新读取。旧回执、原始备份和当前网络配置均保持不变。","复核并补记","",false);
    }
    private void ArchiveTools()
    {
        var box=new StackPanel();
        box.Children.Add(Field("_SnapNote","本次快照备注（选填）"));
        C<TextBox>("_SnapNote").MaxLength=160;
        box.Children.Add(Caption("全部网卡包括列表中已识别且具有接口编号的物理与虚拟网卡。不可读项将单独列出。"));
        box.Children.Add(Line(Tool("AllSnapshots","保存全部网卡快照",()=>SnapshotSet(true)),
            Tool("Survey","对比各卡最近快照",()=>SnapshotSet(false))));
        var archive=Fold("快照备注与多网卡对比",box);inputs["_Archive"]=archive;
        PageTools.Children.Add(archive);AddComparison(false);
    }
    private void SnapshotSet(bool save)
    {
        var list=adapters.Where(a=>!String.IsNullOrEmpty(a.Index) && a.State!="Disabled")
            .Select(a=>new CenterRequest("Read","Snapshots",a)).ToArray();
        if(list.Length==0)throw new InvalidOperationException("没有可读取的在场网卡。");
        var req=new CenterRequest(save?"Save":"Read",save?"AllSnapshots":"SnapshotSurvey"){Steps=list};
        ClearComparison();
        if(!save){RunRead(req);return;}
        req.Fields["Note"]=Get("_SnapNote");review=req;plan=null;
        ShowSheet("保存全部网卡快照","按网卡分别核对、加密保存，单项失败不影响其他网卡。",
            String.Join("\r\n",list.Select(x=>x.Name+" · "+x.Model))+"\r\n"+req.Fields["Note"],
            "保存可恢复的地址、网关、DNS 和手动路由。未保存的编辑内容不会写入。","保存快照","",true);
        C<TextBox>("ExtraInput").Text="全部网卡 "+DateTime.Now.ToString("yyyyMMdd-HHmmss");
        C<TextBox>("ExtraInput").SelectAll();
    }
}
