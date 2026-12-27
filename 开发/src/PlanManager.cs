using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Web.Script.Serialization;

internal sealed class PortableStep
{
    public int Card {get;set;}
    public string Kind {get;set;}
    public Dictionary<string,string> Values {get;set;}
}
internal sealed class PortablePlan
{
    public string Format {get;set;}
    public PortableStep[] Steps {get;set;}
    private const string FormatName="NetworkToolkit/3";
    private static readonly Dictionary<string,string[]> Allow=new Dictionary<string,string[]>{
        {"Address",ProfileFiles.Keys},{"Route",new[]{"Dest","Hop","Cost","Lifetime"}},
        {"Stack",new[]{"Property","Value"}},{"Driver",new[]{"Property","Value"}},{"Binding",new[]{"Binding6"}},
        {"Domain",new[]{"Domain","Servers","Rule"}},
        {"Proxy",new[]{"Layer","EnvName","EnvValue","EnvType","Direct","Manual","Server","Bypass","UsePac","Pac","AutoDetect"}}};
    private static void Validate(PortableStep item)
    {
        if(item==null || item.Kind==null || (!Allow.ContainsKey(item.Kind) && item.Kind!="Routes") ||
           item.Card<0 || item.Card>24 || (item.Kind=="Proxy" || item.Kind=="Domain")!=(item.Card==0) ||
           item.Values==null || item.Values.Count==0 || item.Values.Count>40)
            throw new InvalidDataException("组合包含未知步骤或无效网卡序号。");
        foreach(var pair in item.Values){
            if(pair.Value==null || pair.Value.Length>2000 || pair.Value.Any(Char.IsControl) ||
               (item.Kind=="Routes"?!Regex.IsMatch(pair.Key,@"\AR[0-3][0-9]\z"):!Allow[item.Kind].Contains(pair.Key)))
                throw new InvalidDataException("请核对组合字段和取值。");
            if(item.Kind=="Proxy" && Regex.IsMatch(pair.Value,@"(?i)[@?#]|(?:password|token|secret|api[_-]?key)\s*="))
                throw new InvalidDataException("不能迁移含敏感字段的代理。");
        }
    }
    internal static string Export(IEnumerable<CenterRequest> steps)
    {
        var ids=new List<string>();
        var package=new PortablePlan{Format=FormatName,Steps=steps.Select(r=>{
            if(r.Kind!="Proxy" && r.Kind!="Domain" && !ids.Contains(r.Id))ids.Add(r.Id);
            var item=new PortableStep{Kind=r.Kind,Card=r.Kind=="Proxy" || r.Kind=="Domain"?0:ids.IndexOf(r.Id)+1,Values=r.Fields};
            Validate(item);return item;
        }).ToArray()};
        if(package.Steps.Length==0 || package.Steps.Length>24)throw new InvalidDataException("组合应包含 1 至 24 个步骤。");
        if(package.Steps.Any(x=>x.Kind=="Domain"))package.Format=FormatName+"+NRPT";
        return new JavaScriptSerializer().Serialize(package);
    }
    internal static CenterRequest[] Import(string text,Adapter[] mapping)
    {
        if(text.Length>262144 || text.IndexOf("__type",StringComparison.OrdinalIgnoreCase)>=0)throw new InvalidDataException("组合格式不受支持。");
        var doc=new JavaScriptSerializer{RecursionLimit=12,MaxJsonLength=262144}.Deserialize<PortablePlan>(text);
        if(doc==null || (doc.Format!=FormatName && doc.Format!=FormatName+"+NRPT") || doc.Steps==null || doc.Steps.Length<1 || doc.Steps.Length>24)
            throw new InvalidDataException("请选择此应用导出的组合文件，最多 24 步。");
        foreach(var s in doc.Steps)Validate(s);
        var count=doc.Steps.Max(x=>x.Card);
        if(count>0 && (mapping.Length!=count || mapping.Select(x=>x.Id).Distinct().Count()!=count ||
            doc.Steps.Where(x=>x.Card>0).Select(x=>x.Card).Distinct().Count()!=count))
            throw new InvalidDataException("请按本机列表顺序勾选 "+count+" 张不同的映射网卡，再次导入。");
        return doc.Steps.Select(s=>new CenterRequest("Preview",s.Kind,s.Card==0?null:mapping[s.Card-1]){Fields=s.Values}).ToArray();
    }
}

internal sealed partial class CenterForm
{
    private List<CheckBox> selectedCards;
    private void ExtraPlanTools()
    {
        var box=new StackPanel();
        box.Children.Add(ToolPair(Field("_PlanGroup","分类",loadedGroup==null?"":loadedGroup.Extra("Group")),
            Field("_PlanFavorite","收藏",loadedGroup==null?"no":loadedGroup.Extra("Favorite")=="yes"?"yes":"no","no=普通|yes=★ 收藏")));
        C<TextBox>("_PlanGroup").MaxLength=32;
        box.Children.Add(Field("_PlanKey","全局快捷键 · 仅预览",loadedGroup==null?"":loadedGroup.Extra("Hotkey"),
            "=无|"+String.Join("|",Enumerable.Range(1,9).Select(x=>x+"=Ctrl + Alt + Shift + "+x))));
        box.Children.Add(Caption("读取或导入前勾选网卡。导出文件以网卡首次出现的顺序编号，导入按下方顺序重新绑定。文件为明文，含地址与可能的代理设置。"));
        var choices=new StackPanel();selectedCards=new List<CheckBox>();
        foreach(var c in adapters.Where(x=>x.Index!="" && x.State!="Disabled")){
            var flag=new CheckBox{Content=c.Summary,Tag=c,IsChecked=c==Selected,Margin=new Thickness(3,4,3,4)};
            selectedCards.Add(flag);choices.Children.Add(flag);
        }
        box.Children.Add(new ScrollViewer{Content=choices,MaxHeight=138,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        box.Children.Add(Line(Tool("CaptureCards","采集勾选网卡",CaptureCards),Tool("CopyPlan","复制为草稿",CopyPlan),
            Tool("ExportPlan","导出组合",ExportPlan),Tool("ImportPlan","导入组合",ImportPlan)));
        var fold=Fold("采集多网卡、分类、快捷键与迁移",box);inputs["_PlanSettings"]=fold;
        MoreTools.Children.Add(fold);
        PageTools.Children.Add(Line(Tool("RecognizePlan","识别当前组合",()=>RunRead(new CenterRequest("Read","BundleMatch")))));
    }
    private Adapter[] PlanSelection(){return selectedCards.Where(x=>x.IsChecked==true).Select(x=>(Adapter)x.Tag).ToArray();}
    private void CopyPlan()
    {
        LoadBundle();if(loadedGroup==null)return;
        loadedGroup=null;Set("_PlanKey","");ShowDraft(0);Note("已复制为新草稿。请另存新名称。");
    }
    private void CaptureCards()
    {
        var cards=PlanSelection();
        if(cards.Length<1 || draftSteps.Count+cards.Length>24)throw new ArgumentException("请选择至少一张网卡，加入后不能超过 24 步。");
        var request=new CenterRequest("Read","BundleCapture"){Steps=cards.Select(x=>new CenterRequest("Read","Address",x)).ToArray()};
        RunRead(request);
    }
    private async Task CollectPlans(CenterRequest request)
    {
        var result=new List<CenterRequest>();
        foreach(var step in request.Steps){
            Note("正在采集    "+step.Name+"    "+(result.Count+1)+" / "+request.Steps.Length);
            step.Fields["Capture"]="yes";var data=await Task.Run(()=>channel.Send(step,null));
            CheckReadCancellation(request);data.Check(step);
            if(!data.Fields.Any(x=>ProfileFiles.Keys.Contains(x.Key) && x.Value!="" && x.Value!="keep"))
                throw new InvalidDataException(step.Name+" 没有可采集的配置，未更改草稿。");
            step.Mode="Preview";step.Fields=data.Fields.Where(x=>ProfileFiles.Keys.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
            result.Add(step);
        }
        draftSteps.AddRange(result);ShowDraft(draftSteps.Count-1);Note("已将 "+result.Count+" 张网卡的 IP 和 DNS 加入草稿。保存和应用需要另行确认。");
    }
    private void ExportPlan()
    {
        var text=PortablePlan.Export(draftSteps);
        if(SaveText("导出组合 · 包含网络参数，请妥善保管","网络组合.json","组合文件|*.json",text)!=null)
            Note("已导出明文组合，未携带网卡标识、快捷键或备份令牌。");
    }
    private void ImportPlan()
    {
        var text=OpenText("导入组合到草稿","组合文件|*.json",262144);if(text==null)return;
        var steps=PortablePlan.Import(text,PlanSelection());
        if(draftSteps.Count+steps.Length>24)throw new InvalidDataException("加入后超过 24 步，请先保存或清空当前草稿。");
        draftSteps.AddRange(steps);loadedGroup=null;Set("_PlanKey","");Set("_PlanGroup","");Set("_PlanFavorite","no");ShowDraft(0);
        Note("已导入草稿。请逐步核对映射网卡及地址，预览时会重新验证。");
    }
    private async Task OpenQuickBundle(CenterReply reply)
    {
        var item=reply.Items.FirstOrDefault(x=>x.Token==quickToken && x.Extra("Revision")==quickRevision);
        quickToken="";
        if(item==null){Note("快捷组合已变化，请重新载入。",true);return;}
        if(draftSteps.Count>0 && (loadedGroup==null || loadedGroup.Token!=item.Token)){
            Note("当前已有其他组合草稿，已保留。请保存后再载入。",true);return;
        }
        C<ComboBox>("_BundlePicker").SelectedItem=item;LoadBundle();
        var req=Make("Preview");ConfigureGuard(req);
        var replyPlan=await Task.Run(()=>channel.Send(req,null));
        CheckReadCancellation(req);replyPlan.Check(req);review=req;plan=replyPlan;
        ShowSheet("快捷组合 · "+item.Title,plan.Info+GuardedMessage(plan),plan.Detail,plan.Command,demo?"模拟应用":"确认应用","",false);
        Note("请核对各网卡、出口和变更顺序。");
    }
}
