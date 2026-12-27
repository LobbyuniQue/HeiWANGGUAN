using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Web.Script.Serialization;

internal sealed partial class CenterForm
{
    private readonly List<CenterRequest> draftSteps=new List<CenterRequest>();
    private CenterItem loadedGroup;
    private TextBlock draftStatus;
    private ListBox draftList;
    private void BundleOffer()
    {
        if(!new[]{"Address","Route","Stack","Proxy","Driver","Domain"}.Contains(Kind))return;
        MoreTools.Children.Add(Line(Tool("ToBundle","加入组合方案",()=>AddDraft(Make("Preview"))),
            Tool("OpenBundle","查看组合（"+draftSteps.Count+"）",()=>sections.SelectedIndex=Array.IndexOf(kinds,"Bundle"))));
    }
    private void AddDraft(CenterRequest step)
    {
        if(draftSteps.Count>=24)throw new ArgumentException("组合已达到 24 步。");
        if(step.Kind!="Proxy" && step.Kind!="Domain" && (Selected==null || Selected.Index==""))throw new ArgumentException("请先选择有效的网卡。");
        if(step.Kind=="Proxy" && step.Fields.Count==0)throw new ArgumentException("请先从列表选择代理项。");
        if(step.Kind=="Domain"){
            if(String.IsNullOrWhiteSpace(Get("Domain")))throw new ArgumentException("请先填写完整的域名或后缀。");
            step.Id=step.Index=step.Name=step.Model="";
        }
        if(step.Kind=="Stack" && !System.Text.RegularExpressions.Regex.IsMatch(step.Fields["Property"],"^(Metric|Mtu|Dns|Forward|Host)[46]$"))
            throw new ArgumentException("组合支持接口跃点、MTU、DNS、转发和主机模型。");
        if(step.Kind=="Driver" && (!step.Fields.ContainsKey("Property") || !System.Text.RegularExpressions.Regex.IsMatch(step.Fields["Property"],"(?i)vlan")))
            throw new ArgumentException("组合只支持可核实的 VLAN 驱动属性。");
        if(step.Kind=="Address" && loadedProfile!=null && (!BindingMatches(loadedProfile,Selected) || !allProfiles.Contains(loadedProfile)))
            throw new ArgumentException("请核实方案和绑定网卡后再添加。");
        if(step.Kind=="Address" && new[]{"4","6"}.All(f=>Get("Mode"+f)=="keep" && Get("Dns"+f)==""))
            throw new ArgumentException("请先填写地址或 DNS。");
        if(step.Kind=="Route" && (Get("Dest")=="" || Get("Hop")==""))throw new ArgumentException("请先填写目标网段和下一跳。");
        if(step.Kind=="Proxy" && step.Fields.Values.Any(x=>x.Contains("@") || x.Contains("?")))throw new ArgumentException("含凭据或查询参数的代理不能加入组合。");
        step.Token="";step.Revision="";
        draftSteps.Add(step);
        if(Kind=="Bundle")ShowDraft(draftSteps.Count-1);
        else ButtonText("_OpenBundle","查看组合（"+draftSteps.Count+"）");
        Note("已加入第 "+draftSteps.Count+" 步，预览组合时会逐项检查。");
    }
    private static string DraftTitle(CenterRequest s)
    {
        var map=s.Fields;
        Func<string,string> val=k=>map.ContainsKey(k)?map[k]:"";
        string label=s.Kind=="Proxy"?"代理    "+val("Layer")+" "+val("EnvName"):s.Name;
        switch(s.Kind){
            case "Address":
                var fields=new List<string>();
                foreach(string f in new[]{"4","6"}){
                    if(val("Mode"+f)=="static")fields.Add("IPv"+f+" "+val("Ip"+f));
                    else if(val("Mode"+f)=="auto")fields.Add("IPv"+f+" 自动");
                    if(val("Gw"+f)!="")fields.Add("网关 "+val("Gw"+f));
                    if(val("Dns"+f)!="" && val("Dns"+f)!="keep")fields.Add("IPv"+f+" DNS "+(val("Dns"+f)=="auto"?"自动":val("Dns"+f)));
                }
                return label+"    "+String.Join("    ",fields);
            case "Domain":return "本机 · 条件 DNS    "+val("Domain")+"    "+(val("Rule")=="absent"?"删除本工具的规则":"→ "+val("Servers"));
            case "Driver":return label+"    VLAN    "+val("Value");
            case "Stack":return label+"    "+val("Property")+"    "+val("Value");
            case "Binding":return label+"    IPv6 绑定    "+(val("Binding6")=="on"?"启用":"禁用");
            case "Route":return label+"    "+val("Dest")+" → "+val("Hop")+"    "+val("Lifetime")+"    "+val("Cost");
            case "Routes":return label+"    批量手动路由    "+map.Count+" 条";
            case "Proxy":return label.Replace("Lan","用户代理").Replace("Http","WinHTTP").Replace("Machine","系统").Replace("User","用户")+"    "+
                (val("EnvType")!=""?(val("EnvType")=="Absent"?"移除变量":"设置变量"):val("Manual")=="on"?"手动代理":"关闭手动代理")+
                (val("UsePac")=="on"?" · PAC":"")+(val("AutoDetect")=="on"?" · 自动检测":"");
            default:throw new InvalidOperationException("未知组合步骤。");
        }
    }
    private int hintVersion;
    private TextBlock matchHint;
    private void StopBundleHint()
    {
        hintVersion++;
        if(matchHint!=null)matchHint.Text="";
    }
    // No mutable draft or live permission depends on the hint. Confirmation always re-reads.
    private async void QueueBundleHint()
    {
        StopBundleHint();
        if(Kind!="Bundle" || !inputs.ContainsKey("_BundlePicker"))return;
        var picker=C<ComboBox>("_BundlePicker");
        var item=picker.SelectedItem as CenterItem;
        if(item==null || String.IsNullOrEmpty(item.Token))return;
        int turn=hintVersion,generation=viewGeneration;
        var device=Selected;
        Func<bool> valid=()=>turn==hintVersion && generation==viewGeneration && !closing && !confirmOpen &&
            !busy && Kind=="Bundle" && device==Selected && picker.SelectedItem==item;
        try{
            await Task.Delay(190);
            if(!valid())return;
            matchHint.Text="核对所选组合中…";
            var req=new CenterRequest("Read","BundleMatch"){Token=item.Token,Revision=item.Extra("Revision"),OnVisit=true};
            var r=await Task.Run(()=>channel.Send(req,null));
            if(!valid())return;
            r.Check(req);
            if(!demo && (r.Token!=req.Token || r.Stamp!=req.Revision))throw new InvalidOperationException("方案变化，请刷新列表。");
            matchHint.Text=r.Info;
        }catch(OperationCanceledException){if(valid())matchHint.Text="可点击「识别当前组合」重新核对。";}
        catch(Exception e){if(valid())matchHint.Text="尚未核实 · "+e.GetBaseException().Message;}
    }
    private void BundleTools()
    {
        var picker=new ComboBox{DisplayMemberPath="GroupLabel",MinHeight=31,Margin=new Thickness(0,0,0,7)};
        inputs["_BundlePicker"]=picker;AutomationName(picker,"选择已保存的组合");
        picker.SetValue(VirtualizingStackPanel.IsVirtualizingProperty,true);
        picker.SetValue(VirtualizingStackPanel.VirtualizationModeProperty,VirtualizationMode.Recycling);
        picker.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        PageTools.Children.Add(picker);
        matchHint=Caption("");matchHint.MinHeight=20;PageTools.Children.Add(matchHint);
        PageTools.Children.Add(Line(Tool("LoadBundle","载入所选",LoadBundle),
            Tool("GroupSave","另存新组合",()=>StoreBundle(false)),Tool("GroupUpdate","更新组合",()=>StoreBundle(true)),
            Tool("GroupRemove","删除已存组合",RemoveBundle)));
        picker.SelectionChanged+=delegate { if(!loading){UpdateActions();if(!busy)QueueBundleHint();} };
        draftStatus=Caption("");fields.Children.Add(draftStatus);
        draftList=new ListBox{MaxHeight=170,MinHeight=52,Margin=new Thickness(0,0,0,6)};
        draftList.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
        draftList.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        var text=new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding());
        text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);text.SetValue(TextBlock.PaddingProperty,new Thickness(4,5,4,5));
        draftList.ItemTemplate=new DataTemplate{VisualTree=text};
        AutomationName(draftList,"执行步骤");inputs["_DraftSteps"]=draftList;fields.Children.Add(draftList);
        draftList.SelectionChanged+=delegate{ if(!loading)UpdateActions(); };
        fields.Children.Add(Line(Tool("GroupUp","上移",()=>MoveDraft(-1)),Tool("GroupDown","下移",()=>MoveDraft(1)),
            Tool("GroupDrop","移除此步",()=>MoveDraft(0)),Tool("GroupFresh","清空草稿",()=>{draftSteps.Clear();loadedGroup=null;Set("_PlanKey","");Set("_PlanGroup","");Set("_PlanFavorite","no");ShowDraft(-1);})));
        var binding=new StackPanel();
        binding.Children.Add(Field("_Binding6","所选网卡 · IPv6 协议绑定","on","on=启用 IPv6|off=禁用 IPv6"));
        binding.Children.Add(Tool("GroupBinding","添加绑定步骤",delegate{
            var s=new CenterRequest("Preview","Binding",Selected);s.Fields["Binding6"]=Get("_Binding6");AddDraft(s);
        }));
        MoreTools.Children.Add(Fold("添加 IPv6 绑定步骤",binding));
        ExtraPlanTools();
        ShowDraft(0);ButtonText("Read","读取组合");ButtonText("Preview","预览组合");
    }
    private void ShowDraft(int index)
    {
        draftList.ItemsSource=draftSteps.Select((s,i)=>(i+1)+".    "+DraftTitle(s)).ToArray();
        draftList.SelectedIndex=Math.Min(index,draftSteps.Count-1);
        if(draftList.SelectedIndex>=0)draftList.ScrollIntoView(draftList.SelectedItem);
        draftStatus.Text=(loadedGroup==null?"本次草稿":"已载入「"+loadedGroup.Title+"」")+"    ·    "+draftSteps.Count+" / 24 步";
        if(!loading)UpdateActions();
    }
    private void MoveDraft(int delta)
    {
        int from=draftList.SelectedIndex,to=from+delta;
        if(from<0 || to<0 || to>=draftSteps.Count)return;
        var step=draftSteps[from];draftSteps.RemoveAt(from);
        if(delta!=0)draftSteps.Insert(to,step);ShowDraft(to);
    }
    private void UpdateBundle(bool ready)
    {
        if(!inputs.ContainsKey("_GroupUp"))return;
        int index=draftList.SelectedIndex;
        inputs["_GroupUp"].IsEnabled=index>0;
        inputs["_GroupDown"].IsEnabled=index>=0 && index<draftSteps.Count-1;
        inputs["_GroupDrop"].IsEnabled=index>=0;
        inputs["_GroupSave"].IsEnabled=ready && draftSteps.Count>0;
        inputs["_GroupBinding"].IsEnabled=ready && Selected!=null;
        inputs["_GroupUpdate"].IsEnabled=ready && loadedGroup!=null && draftSteps.Count>0;
        inputs["_GroupRemove"].IsEnabled=inputs["_LoadBundle"].IsEnabled=ready && C<ComboBox>("_BundlePicker").SelectedItem!=null;
    }
    private void DisplayBundles(CenterReply reply)
    {
        var picker=C<ComboBox>("_BundlePicker");
        var sorted=reply.Items.OrderByDescending(x=>x.Extra("Favorite")=="yes").ThenBy(x=>x.Extra("Group")).ThenBy(x=>x.Title).ToArray();
        picker.ItemsSource=sorted;
        var same=loadedGroup==null?null:reply.Items.FirstOrDefault(x=>x.Token==loadedGroup.Token && x.Extra("Revision")==loadedGroup.Extra("Revision"));
        picker.SelectedItem=same??sorted.FirstOrDefault();
        if(loadedGroup!=null && same==null){loadedGroup=null;ShowDraft(0);}
    }
    private void LoadBundle()
    {
        var pick=C<ComboBox>("_BundlePicker").SelectedItem as CenterItem;if(pick==null)return;
        var list=new JavaScriptSerializer().Deserialize<CenterRequest[]>(pick.Extra("Steps"));
        if(list==null || list.Length==0 || list.Length>24)throw new InvalidOperationException("组合记录不完整。");
        foreach(var step in list){
            var a=adapters.FirstOrDefault(x=>x.Id.ToString("D")==step.Id && x.Name==step.Name && x.Description==step.Model);
            if(a!=null && a.Index!="")step.Index=a.Index;
        }
        loadedGroup=pick;
        Set("_PlanGroup",pick.Extra("Group"));Set("_PlanFavorite",pick.Extra("Favorite")=="yes"?"yes":"no");Set("_PlanKey",pick.Extra("Hotkey"));
        draftSteps.Clear();draftSteps.AddRange(list);ShowDraft(0);
        Detail(pick.Detail);Note("已载入草稿，未更改系统。");
    }
    private void StoreBundle(bool update)
    {
        if(draftSteps.Count==0 || update && loadedGroup==null)return;
        review=Make("Save");plan=null;
        if(!update){review.Token="";review.Revision="";}
        ShowSheet(update?"更新组合":"保存新组合","请核对执行顺序和作用范围。",String.Join("\r\n",draftSteps.Select(DraftTitle)),
            "按当前 Windows 用户加密保存。此操作只保存草稿，实际写入前将预览各项差异。","保存","",true);
        if(update)C<TextBox>("ExtraInput").Text=loadedGroup.Title;
    }
    private void RemoveBundle()
    {
        var pick=C<ComboBox>("_BundlePicker").SelectedItem as CenterItem;if(pick==null)return;
        review=new CenterRequest("Delete","Bundle"){Token=pick.Token,Revision=pick.Extra("Revision"),Label=pick.Title};plan=null;
        ShowSheet("删除组合方案","删除后无法从本窗口找回。",pick.Title+"\r\n"+pick.Detail,"不会更改系统或历史备份。","确认删除","",false);
    }
}