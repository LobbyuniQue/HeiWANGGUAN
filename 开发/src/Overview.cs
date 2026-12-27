using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

// All entry points are views of this session. Nothing here changes an adapter.
internal sealed partial class NetworkForm
{
    private QuickView compact;
    private CenterItem[] groups=new CenterItem[0],shortcuts=new CenterItem[0];
    private SystemPathView currentPath;
    private ConnectionCheck connection;
    private CancellationTokenSource checking;
    private long networkGeneration;
    private string checkFailure="";
    private bool keepSelection;
    private int unfinished=0;
    private long checkNumber;
    private long pathReadAt;
    private CenterItem highlighted;
    private bool CanStart {get{return !Closed && !centerOpen && !showingReport && pending==null && !busy && !adminPending && !appDialogOpen;}}
    private bool CanPause {get{return ruleBook!=null && !ruleBook.Paused && ruleBook.Rules.Count!=0 && !pauseRequested && ruleError=="";}}
    private void SetupOverview()
    {
        C<Button>("ShowPanel").Click+=delegate{ShowQuickPanel();};
        C<Button>("CheckExit").Click+=delegate{StartConnectionCheck();};
        C<Button>("CancelExit").Click+=delegate{CancelQuery();};
        C<Button>("CheckDetails").Click+=delegate{ShowCheckDetails();};
        C<Button>("EntryCard").Click+=delegate{OpenBoard(false);};
        C<Button>("PathDetails").Click+=delegate{OpenPathPage("Paths");};
        C<Button>("EntryTests").Click+=delegate{OpenPathPage("Diagnose");};
        C<Button>("EntryDns").Click+=delegate{OpenPathPage("Dns");};
        C<Button>("EntryProxy").Click+=delegate{OpenPathPage("Proxy");};
        C<Button>("BoardRules").Click+=delegate{OpenRules();};
        C<Button>("BoardSnapshots").Click+=delegate{OpenPathPage(unfinished>0?"RecoveryGuide":"History");};
        C<Button>("AllPlans").Click+=delegate{OpenPathPage("Bundle");};
        C<Button>("PlanPreview").Click+=delegate{PreviewSaved(highlighted);};
        C<Button>("CheckExit").ToolTip=ConnectionCheck.Consent;
        C<Button>("WorkCheck").Click+=delegate{StartConnectionCheck();};
        C<Button>("WorkCheck").ToolTip=ConnectionCheck.Consent;
        C<Button>("WorkHealth").Click+=delegate{ShowCheckDetails();};
        Window.Closed+=delegate{
            if(checking!=null)checking.Cancel();
            if(compact!=null)compact.Window.Close();
        };
        studio.Changed+=delegate{if(!Closed)DrawOverview();};
#if NETWORK_DEMO
        LoadDemoPlans();
#endif
    }
#if NETWORK_DEMO
    private void LoadDemoPlans()
    {
        var sample=WorkspaceChannel() as SampleCenter;
        shortcuts=sample==null?new CenterItem[0]:sample.Profiles;
    }
#endif
    private void OpenBoard(bool overview)
    {
        if(!CanStart)return;
        C<RadioButton>(overview?"Dashboard":"Devices").IsChecked=true;
    }
    private Adapter PathCard()
    {
        if(currentPath==null || !currentPath.Device.HasValue)return null;
        var candidates=inventory.Where(a=>a.Id==currentPath.Device.Value).Take(2).ToArray();
        return candidates.Length==1?candidates[0]:null;
    }
    private void OpenPathPage(string kind)
    {
        if(!CanStart || topologyDirty)return;
        LaunchCenter(kind,PathCard(),null,false,true);
    }
    private void PreviewSaved(CenterItem plan)
    {
        if(!CanStart || topologyDirty){Status("正在刷新设备或处理另一项操作，完成后再预览。",true);return;}
        if(plan==null){OpenPathPage("Address");return;}
        if(plan.Extra("Kind")=="Bundle"){
            LaunchCenter("Bundle",null,plan,false,true);
            return;
        }
        var bound=inventory.Where(a=>CenterForm.BindingMatches(plan,a)).Take(2).ToArray();
        if(bound.Length!=1 || plan.Extra("Binding")==""){
            Status("方案没有唯一的绑定目标，请在工作台选卡后从 IP 与方案进入预览。",true);
            return;
        }
        LaunchCenter("Address",bound[0],plan,false,true);
    }
    private void ShowCheckDetails()
    {
        if(!CanStart)return;
        if(connection!=null)ShowText("本次检查 · "+connection.Path.Name,connection.Details,false);
        else if(currentPath!=null)ShowText("系统选路",currentPath.Detail+"\r\n\r\n"+ConnectionCheck.Consent,false);
        else OpenPathPage("Paths");
    }
    private void ResetConnection()
    {
        networkGeneration++;
        if(checking!=null)checking.Cancel();
        checkFailure="";connection=null;currentPath=null;
        homeExit="核对中";homeRoutes="等待系统重新确认出口。";
        DrawOverview();
    }
    private void ApplyPath(SystemPathView path)
    {
        checkFailure="";
        if(connection!=null && connection.Path.Signature!=path.Signature)connection=null;
        currentPath=path;pathReadAt=System.Diagnostics.Stopwatch.GetTimestamp();homeExit=path.Name;homeRoutes=path.Detail;
        UpdateOverview();
    }
    private void InventoryArrived(SystemPathView snapshot=null)
    {
        if(compact!=null)compact.Refresh(inventory,shortcuts.Concat(groups).ToArray());
        if(snapshot!=null && !topologyDirty)ApplyPath(snapshot);
        else if(demo && !topologyDirty)ApplyPath(SystemPathView.Read(inventory.ToArray(),true));
        else if(!Closed)DrawOverview();
    }
    private void StartConnectionCheck()
    {
        if(!CanStart || checking!=null || topologyDirty || !OperationGate.TryEnter()){
            if(!Closed && !busy)Status("正在刷新网络或等待其他操作结束，请稍后再试。",true);
            return;
        }
        checkNumber++;
        checking=new CancellationTokenSource();
        Current=CheckSystemPath(checking);
    }
    private async Task CheckSystemPath(CancellationTokenSource source)
    {
        long generation=networkGeneration;
        var list=inventory.ToArray();
        try{
            connection=null;checkFailure="";
            SetBusy(true);canCancel=true;
            Status("正在检查系统出口、网关、DNS 与网页访问…  Esc 取消");
            var path=await Task.Run(()=>SystemPathView.Read(list,demo),source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(Closed || generation!=networkGeneration)return;
            ApplyPath(path);
            var report=await ConnectionCheck.Run(path,demo,source.Token);
            var current=await Task.Run(()=>SystemPathView.Read(list,demo),source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(Closed || generation!=networkGeneration)return;
            if(current.Signature!=path.Signature){
                ApplyPath(current);checkFailure="检查期间系统选路已变化，请重新检查。";
                Status(checkFailure,true);return;
            }
            connection=report;
            Status(report.Title+" · "+report.At.ToString("HH:mm:ss"),report.Issue);
        }catch(OperationCanceledException){
            if(!Closed)Status(generation==networkGeneration?"已取消检查。":"网络已变化，已丢弃原检查结果。");
        }catch(Exception ex){
            if(!Closed && generation==networkGeneration){
                checkFailure="无法完成检查。"+ex.GetBaseException().Message;Status(checkFailure,true);
            }
        }finally{
            checking=null;source.Dispose();
            try{if(!Closed)SetBusy(false);}
            finally{OperationGate.Leave();}
            if(!Closed){
#if !NETWORK_DEMO
                UpdateTrayText();
#endif
                ResumeDesktopRefresh();
            }
        }
    }
    private void DrawStep(string key,string value,bool issue,bool verified)
    {
        Label("Stage"+key,value);
        C<TextBlock>("Stage"+key).Foreground=Resource(issue?"Warning":verified?"Teal":"Muted");
        var node=C<Border>("Node"+key);
        node.Background=Resource(issue?"WarningBg":verified?"Tint":"Subtle");
        node.BorderBrush=Resource(issue?"WarningBg":verified?"Tint":"Line");
        C<System.Windows.Shapes.Path>("Icon"+key).Stroke=Resource(issue?"Warning":verified?"Teal":"Muted");
    }
    private void DrawOverview()
    {
        if(studio==null || adapters==null || Closed)return;
        var path=currentPath;var report=connection;
        bool active=checking!=null,available=path!=null && path.Linked,unverified=path==null;
        bool can=CanStart && !topologyDirty;
        string title=active?"正在检查网络…":checkFailure!=""?"检查未完成":report!=null?report.Title:
            inventory.Count==0?(firstInventory!=null || busy?"正在读取网卡…":"没有可用的网卡"):
            !inventory.Any(a=>a.Online)?"没有已连接的网卡":unverified?"正在核对系统出口…":!available?"未找到系统出口":"当前出口  ·  "+path.Name;
        string note=active?"正在核对当前出口，暂未得出结论。":checkFailure!=""?checkFailure:report!=null?report.Note:
            !available?"检查连接，或在专业工作台查看网卡和路由。":
            (String.IsNullOrWhiteSpace(path.Address)?"":path.Address+"    ·    ")+"网页访问尚未验证";
        string time=report!=null?"最近检查    "+report.At.ToString("HH:mm:ss")+"    ·    "+report.Path.Name:
            active?"系统出口    "+homeExit:!unverified && !available?"没有可用出口时，仅核对本机选路。":"点击检查会探测网关、DNS 和微软站点。";
        bool issue=report!=null && report.Issue || checkFailure!="";
        Label("HealthTitle",title);Label("HealthNote",note);Label("CheckedAt",time);
        C<TextBlock>("HealthTitle").Foreground=Resource(issue?"Warning":"Ink");
        var analysis=C<Button>("PathDetails");
        analysis.ToolTip="出口分析 · "+homeExit+"\n"+homeRoutes;
        AutomationProperties.SetName(analysis,"出口分析，系统出口 · "+homeExit);
        Label("CheckLabel",active?"检查中…":report==null?"检查网络":"重新检查");
        Show("CancelExit",active);
        C<Button>("CheckExit").IsEnabled=can && inventory.Count!=0;
        C<Button>("CheckDetails").IsEnabled=can;
        C<Button>("WorkHealth").IsEnabled=can;
        C<Button>("PathDetails").IsEnabled=can;
        C<Button>("CheckDetails").Content=report==null?"选路详情  ›":"检查详情  ›";
        DrawStep("Link",unverified?"未核实":available?"已选路":"未找到",!unverified && !available,available);
        DrawStep("Gateway",report==null?"未验证":report.Gateway,report!=null && report.Gateway=="需核对",report!=null && report.Gateway=="有回应");
        DrawStep("Dns",report==null?"未验证":report.Dns,report!=null && report.Dns=="未通过",report!=null && report.Dns=="返回地址");
        DrawStep("Web",report==null?"未验证":report.Web,report!=null && (report.Web=="部分可达" || report.Web=="未通过"),report!=null && report.Web=="测试站点可达");
        Label("BoardRuleState",automationText);
        C<Button>("BoardRules").IsEnabled=studio.OpenRules!=null && can;
        C<Button>("BoardSnapshots").Content=unfinished>0?"复核记录  "+unfinished:"备份与还原";
        C<Button>("BoardSnapshots").Foreground=Resource(unfinished>0?"Warning":"Ink");
        C<Button>("WorkCheck").IsEnabled=can && inventory.Count!=0;
        string workLabel="系统出口 · "+homeExit+(active?"   /   正在检查…":report==null?"   /   未检查":"   /   "+report.At.ToString("HH:mm")+"  "+report.Title);
        Label("WorkHealthLabel",workLabel);AutomationProperties.SetName(C<Button>("WorkHealth"),workLabel);
        C<Button>("WorkHealth").ToolTip=homeRoutes;
        C<Button>("WorkHealth").Foreground=Resource(issue?"Warning":"Teal");
        DrawSavedPlan();
        if(compact!=null)compact.Display(title,note,homeExit,automationText,CanPause,report,can,active);
    }
    private void DrawSavedPlan()
    {
        highlighted=groups.Concat(shortcuts.Where(x=>x.Extra("Binding")!=""))
            .OrderByDescending(x=>x.Extra("Favorite")=="yes").ThenBy(CenterForm.Priority).FirstOrDefault();
        var p=highlighted;
        bool bundle=p!=null && p.Extra("Kind")=="Bundle";
        var targets=p==null || bundle?new Adapter[0]:inventory.Where(a=>CenterForm.BindingMatches(p,a)).Take(2).ToArray();
        Label("PlanName",p==null?shortcuts.Length==0?"还没有常用方案":"方案尚未绑定网卡":p.Title);
        Label("PlanNote",p==null?"在「IP 与方案」保存配置并绑定网卡。":bundle?"组合方案 · 打开后逐项复核目标":targets.Length!=1?"目标不在场或绑定不唯一，暂不能预览。":targets[0].Name+"  ·  先预览差异，再决定是否应用");
        var preview=C<Button>("PlanPreview");
        preview.Content=p==null?"管理 IP 方案":"预览方案";
        preview.IsEnabled=CanStart && !topologyDirty && (p==null || bundle || targets.Length==1);
    }
    private void ResizeOverview(Size size,bool tight,bool small)
    {
        Show("Wordmark",size.Width>880);
        Show("AppName",size.Width>570);
        Show("Demo",demo && size.Width>705);
        Show("ResetLabel",size.Width>710);
        C<RadioButton>("Dashboard").Content=size.Width>657?"综合概览":"概览";
        C<RadioButton>("Devices").Content=size.Width>657?"专业工作台":"工作台";
        C<RadioButton>("Dashboard").Padding=new Thickness(tight?7:13,6,tight?7:13,6);
        // Keep the diagnostic actions above the scroll edge on the shortest window.
        bool shortView=size.Height<390;
        C<DockPanel>("OverviewHeader").Margin=new Thickness(0,0,0,shortView?5:14);
        C<DockPanel>("OverviewDetails").Margin=new Thickness(0,shortView?4:9,0,0);
        C<Grid>("OverviewBody").Margin=new Thickness(tight?12:24,shortView?5:small?10:18,tight?12:24,small?10:18);
        C<Border>("OverviewHero").Padding=new Thickness(tight?14:24,shortView?8:small?10:20,tight?14:24,shortView?5:small?9:15);
        C<TextBlock>("HealthTitle").FontSize=tight?20:25;
        C<Grid>("RouteStages").Margin=new Thickness(0,shortView?8:small?12:22,0,shortView?6:small?10:16);
        C<Grid>("BoardLower").Margin=new Thickness(0,small?9:15,0,0);
        C<Border>("ToolCard").Margin=new Thickness(tight?8:15,0,0,0);
        C<Border>("ToolCard").Padding=new Thickness(tight?10:19,14,tight?9:19,11);
        C<Border>("PlanCard").Padding=new Thickness(tight?12:20,14,tight?12:20,11);
    }
    private QuickView EnsureQuickPanel()
    {
        if(compact==null){
            compact=new QuickView(FromTray,Window,StartConnectionCheck,RequestRulePause,()=>CancelQuery());
            compact.Window.Closed+=delegate{compact=null;};
        }
        return compact;
    }
    private void ShowQuickPanel()
    {
        if(Closed || centerOpen || showingReport || pending!=null || adminPending || appDialogOpen){
            if(!Closed)Status("请先完成当前窗口里的操作。",true);
            return;
        }
        EnsureQuickPanel();
        compact.Refresh(inventory,shortcuts.Concat(groups).ToArray());DrawOverview();
        compact.Window.Show();if(compact.Window.ShowActivated)compact.Window.Activate();
    }
    private void FromTray(string kind,Adapter target,CenterItem profile=null)
    {
        if(compact!=null)compact.Window.Hide();
#if NETWORK_DEMO
        Window.Show();Window.Activate();
#else
        ShowMain();
#endif
        if(!CanStart || topologyDirty || OperationGate.IsBusy){
            if(!Closed)Status("请先完成正在进行的操作，再打开快捷方案。",true);return;
        }
        if(kind=="Dashboard" || kind=="Devices"){OpenBoard(kind=="Dashboard");return;}
        if(kind=="Details"){ShowCheckDetails();return;}
        if(target!=null) {
            var matches=inventory.Where(x=>x.SameTarget(target)).Take(2).ToArray();
            if(matches.Length!=1){Status("目标网卡已变化，请刷新后重新选择。",true);return;}
            target=matches[0];
        }
        if(profile!=null && kind!="Bundle" && (target==null || !CenterForm.BindingMatches(profile,target))){
            Status("方案与当前网卡不匹配，未执行。",true);return;
        }
        LaunchCenter(kind,target,profile,false,true);
    }
}
