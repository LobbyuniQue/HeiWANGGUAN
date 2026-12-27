using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

internal sealed partial class NetworkForm
{
    private RuleBook ruleBook;
    private readonly RuleEvents ruleEvents=new RuleEvents();
    private volatile bool ruleStopping,pauseRequested;
    private bool StopRuleWork { get { return ruleStopping || pauseRequested || Closed || SessionEnding; } }
    private bool ruleScanning=false,ruleWriting=false;
    private readonly System.Diagnostics.Stopwatch ruleClock=System.Diagnostics.Stopwatch.StartNew();
    private long nextRuleCheck=Int64.MaxValue;
    private AppDialog ruleConfirmation;
    private string ruleError="";
    private void StartRules()
    {
        if(ruleBook!=null || ruleError!="")return;
        studio.OpenRules=OpenRules;
        try{ruleBook=demo?new RuleBook():RuleBook.Load();}
        catch(Exception e){ruleError=e.GetBaseException().Message;}
        UpdateRuleStatus();
        Window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(ruleWriting && e.Cancel && !SessionEnding)RequestRulePause();
            else if(!e.Cancel || SessionEnding)ruleStopping=true;
        };
        Window.Closed+=delegate{ruleStopping=true;};
        if(ruleBook!=null && !ruleBook.Paused && ruleBook.Rules.Count>0)nextRuleCheck=ruleClock.ElapsedMilliseconds+4000;
    }
    // The worker owns its book until the in-flight transaction has a final
    // receipt. Signal immediately, then persist the global pause on the UI thread.
    private void RequestRulePause()
    {
        if(Closed || ruleBook==null || ruleError!="")return;
        pauseRequested=true;
        if(ruleConfirmation!=null)ruleConfirmation.View.Close();
        if(ruleScanning){
            UpdateRuleStatus();
            Status("已停止新任务，正在核对当前操作。如尚未保留，将尝试回滚。",true);
        }else FinishRulePause();
    }
    private void FinishRulePause()
    {
        if(!pauseRequested || ruleBook==null || ruleError!="")return;
        ruleBook.Paused=true;pauseRequested=false;
        try{SaveRuleBook();}
        catch(Exception e){if(!Closed)Status("规则已停止，无法保存暂停状态。"+e.GetBaseException().Message,true);}
    }
    private void UpdateRuleStatus()
    {
        if(ruleBook==null || ruleError!="")automationText="规则 · 待复核";
        else if(pauseRequested)automationText="规则 · 正在暂停";
        else if(ruleBook.Rules.Any(r=>r.Busy))automationText="规则 · 待复核";
        else if(ruleBook.Paused)automationText="规则 · 全部暂停";
        else if(ruleBook.Rules.Count==0)automationText="自动化 · 未启用";
        else{
            int enabled=ruleBook.Rules.Count(r=>!r.Paused),granted=ruleBook.Rules.Count(r=>!r.Paused && r.Granted);
            automationText=enabled==0?"规则 · 已暂停":granted>0?"执行 "+granted+" · 提示 "+(enabled-granted):"仅提示 · "+enabled+" 条";
        }
        UpdateOverview();
    }
    private void SaveRuleBook()
    {
        ruleEvents.ResetFailures();
        if(!demo){
            try{ruleBook.Save();}
            catch(Exception ex){ruleBook.Paused=true;ruleError=ex.GetBaseException().Message;UpdateRuleStatus();throw;}
        }
        UpdateRuleStatus();
        nextRuleCheck=ruleClock.ElapsedMilliseconds+4000;
    }
    private void OpenRules()
    {
        if(ruleError!=""){
            OfflineFont.Show(Window,"自动化已停用。请先核对本地数据和备份记录。\n"+ruleError,"规则需要复核",MessageBoxButton.OK,MessageBoxImage.Warning);return;
        }
        if(ruleBook==null || Closed || appDialogOpen || ruleScanning || ruleWriting || busy || pending!=null ||
           adminPending || (activeCenter!=null && activeCenter.Busy)){
            Status("请稍候，当前任务结束后可管理规则。",true);return;
        }
        appDialogOpen=true;
        try{RuleDialog().View.ShowDialog();}
        finally{appDialogOpen=false;ResumeDesktopRefresh();}
    }
    private static void RuleLabel(FrameworkElement control,string label)
    {
        AutomationProperties.SetName(control,label);
        control.MinHeight=33;control.Margin=new Thickness(0,0,0,5);
    }
    private static Grid RuleRow(AppDialog ui,Panel panel,string label,FrameworkElement control)
    {
        var line=new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(118)});
        line.ColumnDefinitions.Add(new ColumnDefinition());
        var caption=ui.Text(label,"Muted",13);
        caption.VerticalAlignment=VerticalAlignment.Center;
        RuleLabel(control,label);line.Children.Add(caption);Grid.SetColumn(control,1);line.Children.Add(control);panel.Children.Add(line);
        return line;
    }
    private static string RuleSummaryText(NetworkRule r)
    {
        return r.Label+"    ·    "+r.Name+"    ·    "+r.Model+"\n"+
            (r.Trigger=="Daily"?"每天 "+r.At:r.Trigger=="Fault"?"业务连续两次异常":"连接到指定网络")+
            "    ·    "+(r.Wifi==""?"有线或其他":r.Wifi)+(r.Gateway==""?"":"    ·    网关 "+r.Gateway)+
            (r.Gateway6==""?"":"    ·    IPv6 网关 "+r.Gateway6)+"\n"+
            "网络 ID    "+r.Network+"\n"+"方案修订    "+r.Revision.Substring(0,12)+"…    ·    "+
            (r.Source=="Bundle"?r.Scope.Replace("Address","DNS").Replace("Route","内网路由").Replace("Proxy","用户代理").Replace("+"," → "):
                String.Join("    ",r.Values.Select(x=>(x.Key=="Dns4"?"IPv4 DNS  ":"IPv6 DNS  ")+(x.Value=="auto"?"自动":x.Value))))+
            (r.Route==""?"":"\n内网路由    "+r.Route+"    下一跳 "+r.Hop)+
            (r.Proxy==""?"":"\n用户代理    "+r.Proxy+"    经代理 "+r.Via+"    直连 "+r.Host)+
            "\n验证    "+r.Host+"  ·  TCP "+r.Port+"  ·  "+r.Ranges;
    }
    private static void CheckProfile(CenterItem p,RuleLink link,Adapter card)
    {
        if(p!=null && p.Extra("Kind")=="Bundle")return;
        if(p==null || p.Extra("Binding")!=card.Id.ToString("D") || p.Values.Count==0 || p.Values.Keys.Any(x=>x!="Dns4" && x!="Dns6"))
            throw new InvalidOperationException("仅允许绑定这张网卡、只调整 DNS 的方案。请在 IP 与方案中将地址选择为保持现状。");
        if((p.Extra("Wifi")!="" && p.Extra("Wifi")!=link.Wifi) || (p.Extra("MatchNetwork")!="" && p.Extra("MatchNetwork")!=link.Network) ||
           (p.Extra("MatchGateway")!="" && !String.Equals(p.Extra("MatchGateway"),link.Gateway,StringComparison.OrdinalIgnoreCase) &&
            !String.Equals(p.Extra("MatchGateway"),link.Gateway6,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("接入条件与方案保存的匹配条件不同。");
    }
    private AppDialog RuleDialog()
    {
        var ui=new AppDialog(Window,"自动化规则",demo?"演示使用模拟业务和网络。关闭程序后不会继续运行。":
            ValidationPolicy.RuleExecution?"只在前台或托盘运行。逐条授权，首次执行须手动保留。关闭程序后停止。":
            "仅允许试算和提示。此构建不自动写入网络。",775,795);
        var list=ui.Section("已保存的规则");
        var choose=new ComboBox{MaxDropDownHeight=230};RuleLabel(choose,"已保存的规则");list.Children.Add(choose);
        var info=ui.Text("","Muted",13);list.Children.Add(info);
        var tools=new WrapPanel();list.Children.Add(tools);
        var edit=ui.Section("目标与触发条件");
        var card=new ComboBox{DisplayMemberPath="Name"};
        var profile=new ComboBox{DisplayMemberPath="Title",MaxDropDownHeight=235};
        var trigger=new ComboBox{ItemsSource=new[]{"连接到指定网络","每天一次","连续两次业务异常（每分钟检查）"},SelectedIndex=0};
        var time=new TextBox{Text="08:30",Padding=new Thickness(7,5,5,3)};
        RuleRow(ui,edit,"网卡",card);RuleRow(ui,edit,"单卡或组合方案",profile);RuleRow(ui,edit,"触发条件",trigger);
        var at=RuleRow(ui,edit,"本地时间",time);at.Visibility=Visibility.Collapsed;
        trigger.SelectionChanged+=delegate{at.Visibility=trigger.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;};
        var network=ui.Text("","Muted",13);edit.Children.Add(network);
        var check=ui.Section("业务验证");
        TextBox host=new TextBox{MaxLength=253},ranges=new TextBox{MaxLength=400},port=new TextBox{Text="443",MaxLength=5};
        foreach(var box in new[]{host,ranges,port})box.Padding=new Thickness(7,5,5,3);
        RuleRow(ui,check,"业务域名",host);RuleRow(ui,check,"预期网段",ranges);RuleRow(ui,check,"TCP 端口",port);
        var via=new TextBox{MaxLength=253,Padding=new Thickness(7,5,5,3)};
        var viaRow=RuleRow(ui,check,"经代理的域名",via);viaRow.Visibility=Visibility.Collapsed;
        check.Children.Add(ui.Text("只填获准检查的业务服务。所有解析结果须走所选网卡并落在指定网段。组合含代理时，业务域名须在绕过列表，另填一个经代理的域名。两者都要能响应 HEAD 请求，端口 443 使用 HTTPS，其他端口使用 HTTP。","Muted",13));
        var preview=ui.Text("","Ink",13);check.Children.Add(preview);
        CenterItem[] profiles=new CenterItem[0];
        bool loading=false;
        NetworkRule existing=null,draft=null;
        string tested="";
        Button pause=null,grant=null,remove=null,stopAll=null,clear=null;
        Action dirty=()=>{if(loading)return;draft=null;tested="";preview.Text="";if(grant!=null)grant.IsEnabled=existing!=null && existing.Granted;};
        Action pick=()=>{
            var target=card.SelectedItem as Adapter;
            profile.ItemsSource=profiles.Where(x=>target!=null && (x.Extra("Kind")=="Bundle"?
                x.Extra("Binding")=="" || x.Extra("Binding")==target.Id.ToString("D"):
                x.Extra("Binding")==target.Id.ToString("D") && x.Values!=null && x.Values.Count>0 &&
                x.Values.Keys.All(k=>k=="Dns4" || k=="Dns6"))).ToArray();
            profile.SelectedIndex=-1;
            network.Text=profile.Items.Count==0?"请先保存绑定此卡的 DNS 方案，或按 DNS、单条内网临时路由、当前用户固定代理的顺序保存组合。":
                "可依次选择 DNS、内网临时路由、固定代理。网络标识改变会暂停规则。未识别网络的首条路由建议手动处理。";
            dirty();
        };
        card.SelectionChanged+=delegate{pick();};
        profile.SelectionChanged+=delegate{var p=profile.SelectedItem as CenterItem;viaRow.Visibility=p!=null && p.Extra("ProxyStep")=="yes"?Visibility.Visible:Visibility.Collapsed;dirty();};trigger.SelectionChanged+=delegate{dirty();};
        foreach(var box in new[]{time,host,ranges,port,via})box.TextChanged+=delegate{dirty();};
        Action show=()=>{
            if(loading)return;
            loading=true;draft=null;tested="";preview.Text="";
            existing=choose.SelectedItem as NetworkRule;
            var r=existing;
            info.Text=r==null?"新规则默认为仅提示，计时与网络变化共用同一份授权。":
                RuleSummaryText(r)+"\n"+(r.LastResult==""?"尚未触发。":r.LastResult);
            pause.IsEnabled=remove.IsEnabled=r!=null && !r.Busy;
            pause.Content=r!=null && r.Paused?"恢复此条":"暂停此条";
            clear.Visibility=r!=null && r.Busy?Visibility.Visible:Visibility.Collapsed;
            grant.Content=r!=null && r.Granted?"撤销授权":"授权此条…";
            grant.IsEnabled=r!=null && r.Granted && !r.Busy;
            stopAll.Content=ruleBook.Paused?"恢复全部开关":"全部暂停";
            card.SelectedItem=r==null?Selected:inventory.FirstOrDefault(x=>x.Id.ToString("D")==r.Device);
            pick();
            if(r!=null)profile.SelectedItem=profile.Items.OfType<CenterItem>().FirstOrDefault(p=>p.Token==r.Profile && (p.Extra("Kind")=="Bundle")==(r.Source=="Bundle"));
            trigger.SelectedIndex=r==null || r.Trigger=="Network"?0:r.Trigger=="Daily"?1:2;
            time.Text=r==null || String.IsNullOrEmpty(r.At)?"08:30":r.At;
            host.Text=r==null?(demo?"service.lab.example":""):r.Host;
            ranges.Text=r==null?(demo?"192.0.2.0/24":""):r.Ranges;
            via.Text=r==null?"":r.Via;
            port.Text=r==null?"443":r.Port.ToString(CultureInfo.InvariantCulture);
            loading=false;
        };
        Action<NetworkRule> refresh=selection=>{
            loading=true;
            choose.ItemsSource=new object[]{"＋ 新建规则"}.Concat(ruleBook.Rules.Cast<object>()).ToArray();
            if(selection==null)choose.SelectedIndex=0;else choose.SelectedItem=selection;
            loading=false;show();
        };
        Action<NetworkRule,string> save=(selection,note)=>{
            try{SaveRuleBook();refresh(selection);ui.Note(note);}
            catch(Exception ex){ui.Note("未保存，规则暂停。"+ex.GetBaseException().Message,true);ui.Body.IsEnabled=false;}
        };
        choose.SelectionChanged+=delegate{show();};
        pause=ui.Button("暂停此条",()=>{
            if(existing==null || existing.Busy)return;
            if(existing.Paused && existing.Granted && ruleBook.HasConflict(existing)){
                ui.Note("此网络已有其他执行规则，请先暂停或撤销该规则。",true);return;
            }
            existing.Paused=!existing.Paused;save(existing,existing.Paused?"已暂停此条。":"已恢复此条，仍须符合全部条件。");
        });
        stopAll=ui.Button("全部暂停",()=>{
            ruleBook.Paused=!ruleBook.Paused;save(existing,ruleBook.Paused?"已暂停全部规则。":"已恢复总开关，单独暂停的规则保持暂停。");
        });
        grant=ui.Button("授权此条…",()=>{
            if(existing==null || existing.Busy)return;
            if(existing.Granted){existing.Withdraw();save(existing,"已撤销授权，改为仅提示。");return;}
            if(!ValidationPolicy.RuleExecution || tested!=existing.Key || draft==null || draft.Key!=tested)return;
            if(ruleBook.HasConflict(existing)){ui.Note("此网络已有自动执行规则，请先暂停或撤销旧规则。",true);return;}
            if(!demo && !AdminDraft.Elevated){ui.Note("请手动以管理员身份启动。规则不会请求自动提权。",true);return;}
            try{if(!demo)RequireAutomation();}catch(Exception ex){ui.Note(ex.GetBaseException().Message,true);return;}
            if(OfflineFont.Show(ui.View,RuleSummaryText(existing)+"\n\n允许此规则在前台或托盘按本次试算的原值和顺序执行？\n首次必须在 60 秒内手动保留，之后每次均须通过业务验证。失败或超时将尝试恢复并暂停。",
                "逐条授权",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            existing.Grant=tested;existing.Paused=false;existing.Proof=existing.Latest="";
            save(existing,"已授权。首次保留仍需手动确认。");
        });
        remove=ui.Button("删除",()=>{
            if(existing==null || existing.Busy)return;
            if(OfflineFont.Show(ui.View,"删除规则「"+existing.Label+"」？原方案、当前网络和备份不变。","删除规则",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes){
                ruleBook.Rules.Remove(existing);save(null,"已删除规则。");
            }
        });
        clear=ui.Button("复核后解除…",()=>ui.Execute("核对全部回执…",async ()=>{
            if(existing==null || !existing.Busy)return;
            var q=new CenterRequest("Read","RuleReview");
            if(!demo){var api=WorkspaceChannel();var result=await Task.Run(()=>api.Send(q,null));result.Check(q);
                if(result.Status!="已核实")throw new InvalidOperationException("仍有状态待复核。");}
            if(OfflineFont.Show(ui.View,"请先在备份与还原中核对上次执行结果和当前配置。\n已完成人工复核并解除待处理状态？本条会撤销授权并保留暂停。","复核中断的规则",
                MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            existing.Pending="";existing.Withdraw();existing.Paused=true;existing.LastResult="人工复核后解除。尚未重新授权。";save(existing,"已解除，未自动重试。");
        }));
        foreach(var button in new[]{stopAll,pause,grant,remove,clear})tools.Children.Add(button);
        var trial=ui.Button("试算",()=>ui.Execute("核对身份、方案和业务服务…",async ()=>{
            dirty();
            var target=card.SelectedItem as Adapter;var selected=profile.SelectedItem as CenterItem;
            if(existing!=null && existing.Busy)throw new InvalidOperationException("先复核未完成的事务。");
            if(target==null || selected==null)throw new InvalidOperationException("请明确选择网卡和已保存的方案。");
            int tcp;
            if(!Int32.TryParse(port.Text,NumberStyles.None,CultureInfo.InvariantCulture,out tcp))throw new InvalidOperationException("TCP 端口无效。");
            var proposed=new NetworkRule{Device=target.Id.ToString("D"),Name=target.Name,Model=target.Description,
                Source=selected.Extra("Kind")=="Bundle"?"Bundle":"Profile",Via=viaRow.Visibility==Visibility.Visible?via.Text.Trim().ToLowerInvariant():"",
                Profile=selected.Token,Revision=selected.Extra("Revision"),Label=selected.Title,Values=new Dictionary<string,string>(selected.Values),
                Trigger=trigger.SelectedIndex==0?"Network":trigger.SelectedIndex==1?"Daily":"Fault",At=trigger.SelectedIndex==1?time.Text.Trim():"",
                Host=host.Text.Trim().ToLowerInvariant(),Ranges=ranges.Text.Trim(),Port=tcp};
            if(existing!=null)proposed.Id=existing.Id;
            var link=await Task.Run(()=>ReadRuleLink(target));
            CheckProfile(selected,link,target);
            proposed.Network=link.Network;proposed.Gateway=link.Gateway;proposed.Gateway6=link.Gateway6;proposed.Wifi=link.Wifi;proposed.Validate();
            string details="模拟差异    DNS 从自动获取改为 192.0.2.53";
            bool passed=true;
            if(!demo){
                var api=WorkspaceChannel();
                var runner=CreateRuleRunner();
                var plan=await Task.Run(()=>runner.Inspect(proposed,target,api));
                details=plan.Status+"    "+plan.Info+"\n"+plan.Detail;
                if(plan.Status=="有差异"){
                    passed=false;details+="\n将在应用后验证全部路径和服务。";
                }else{
                    try{await Task.Run(()=>ValidateBusiness(proposed,target));}
                    catch(Exception e){passed=false;details+="\n当前服务未通过    "+e.GetBaseException().Message;}
                }
            }
            preview.Text=RuleSummaryText(proposed)+"\n"+details+"\n"+(passed?"业务验证通过。":"验证失败会回滚并暂停。");
            preview.BringIntoView();
            draft=proposed;tested=draft.Key;
            grant.IsEnabled=existing!=null && (existing.Granted || (tested==existing.Key && ValidationPolicy.RuleExecution));
            ui.Note(existing!=null && existing.Key==tested?"试算完成，未修改网络。":"试算完成，可先保存为仅提示。");
        }),true);
        var store=ui.Button("保存为仅提示",()=>{
            if(draft==null){ui.Note("请先试算当前条件。",true);return;}
            if(existing==null && ruleBook.Rules.Count>=32){ui.Note("最多保存 32 条规则。",true);return;}
            if(existing!=null){
                if(existing.Busy)return;
                if(existing.Granted && OfflineFont.Show(ui.View,"保存会撤销本条授权和首次保留记录。继续？","更新规则",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                ruleBook.Rules[ruleBook.Rules.IndexOf(existing)]=draft;
            }else ruleBook.Rules.Add(draft);
            string id=tested;save(draft,"已保存为仅提示。");
            if(existing!=null && existing.Key==id && ValidationPolicy.RuleExecution && ruleError==""){
                draft=existing;tested=id;grant.IsEnabled=true;
            }
        });
        ui.Actions.Children.Add(trial);ui.Actions.Children.Add(store);ui.Actions.Children.Add(ui.Button("关闭",()=>ui.View.Close()));
        ui.View.Loaded+=delegate{
            card.ItemsSource=inventory.ToArray();
            refresh(ruleBook.Rules.FirstOrDefault());
            ui.Execute("读取绑定的方案…",async ()=>{
                if(demo){
                    profiles=inventory.Select(a=>new CenterItem{Token="20260102-083000-abcdef10",Title="实验室有线",
                        Values=new Dictionary<string,string>{{"Dns4","192.0.2.53"}},
                        Meta=new Dictionary<string,string>{{"Binding",a.Id.ToString("D")},{"Revision",new string('B',64)}}}).ToArray();
                }else{
                    var q=new CenterRequest("Read","RuleOptions");
                    var api=WorkspaceChannel();
                    var result=await Task.Run(()=>api.Send(q,null));result.Check(q);profiles=result.Items;
                }
                show();ui.Note("试算不会修改网络。");
            });
        };
        return ui;
    }
    private RuleLink ReadRuleLink(Adapter card)
    {
#if NETWORK_DEMO
        return new RuleLink{Network="e86d1afe-d83e-427b-9b80-9f963f249e45",Gateway="192.0.2.1"};
#else
        return RuleLink.Read(card);
#endif
    }
    private void ValidateBusiness(NetworkRule r,Adapter card)
    {
#if !NETWORK_DEMO
        ReadRuleLink(card).Match(r,card);
        RuleHealth.Verify(r,Int32.Parse(card.Index,CultureInfo.InvariantCulture));
        ReadRuleLink(card).Match(r,card);
#endif
    }
    private void RequireAutomation()
    {
        if(!ValidationPolicy.RuleExecution)throw new UnauthorizedAccessException("当前构建只允许试算和提示。");
#if !NETWORK_DEMO
        RuleAccess.RequireConsole();
#endif
    }
    private RuleRunner CreateRuleRunner()
    {
        return new RuleRunner(ruleBook,ruleBook.Save,RequireAutomation,(r,c)=>ReadRuleLink(c).Match(r,c),ValidateBusiness,
            ()=>StopRuleWork,ConfirmFirstRule);
    }
    private bool ConfirmFirstRule(NetworkRule r,CenterReply plan,int left)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        return Window.Dispatcher.Invoke(new Func<bool>(()=>{
            if(StopRuleWork || left<=watch.Elapsed.TotalSeconds)return false;
#if !NETWORK_DEMO
            ShowMain();
#endif
            var ui=new AppDialog(Window,"首次应用 · 等待确认","已读回配置，并核对业务地址、出口和 TCP 服务。关闭窗口或超时将尝试回滚。",690,604);
            ruleConfirmation=ui;
            ui.Section("执行规则").Children.Add(ui.Text(RuleSummaryText(r)));
            ui.Section("本次变更").Children.Add(ui.Text(plan.Detail));
            bool keep=false;
            ui.Actions.Children.Add(ui.Button("立即回滚",()=>ui.View.Close()));
            ui.Actions.Children.Add(ui.Button("确认保留",()=>{keep=true;ui.View.Close();},true));
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
            Action tick=()=>{
                int seconds=left-(int)watch.Elapsed.TotalSeconds;
                if(seconds<=0 || StopRuleWork){ui.View.Close();return;}
                ui.Note(seconds+" 秒内确认，保留前将再次验证。");
            };
            timer.Tick+=delegate{tick();};timer.Start();
            try{ui.View.Loaded+=delegate{tick();};ui.View.ShowDialog();}
            finally{timer.Stop();ruleConfirmation=null;}
            return keep && watch.Elapsed.TotalSeconds<left && !StopRuleWork;
        }));
    }
    private void QueueRuleCheck()
    {
        if(ruleBook!=null && !ruleBook.Paused && ruleBook.Rules.Count>0 && !ruleWriting)
            nextRuleCheck=Math.Min(nextRuleCheck,ruleClock.ElapsedMilliseconds+3000);
    }
#if !NETWORK_DEMO
    private long nextFaultCheck;
#endif
    private async void TickRules()
    {
#if !NETWORK_DEMO
        long tick=ruleClock.ElapsedMilliseconds;
        if(tick<nextRuleCheck || StopRuleWork || demo || ruleBook==null ||
           ruleBook.Paused || ruleError!="" || ruleScanning || ruleWriting || !ReadyToCheck())return;
        var now=DateTime.Now;
        bool fault=tick>=nextFaultCheck;
        if(fault)nextFaultCheck=tick+60000;
        nextRuleCheck=tick+20000;
        var cards=inventory.ToArray();
        var rules=ruleBook.Rules.Where(x=>!x.Paused && !x.Busy && (x.Trigger!="Fault" || fault)).ToArray();
        if(rules.Length==0 || ruleBook.Rules.Any(x=>x.Busy))return;
        ruleScanning=true;
        try{
            if(ruleBook.PauseConflicts()){
                await Task.Run(()=>ruleBook.Save());
                Alert("同一网络有多条执行规则，相关规则已全部暂停。请手动恢复一条。",OpenRules);
                return;
            }
            var observed=await Task.Run(()=>{
                var matches=new Dictionary<string,Adapter>();
                var links=new Dictionary<Guid,RuleLink>();
                foreach(var r in rules){
                    if(StopRuleWork)break;
                    try{
                        var target=cards.SingleOrDefault(x=>x.Id.ToString("D")==r.Device);
                        if(target==null || !target.Online)continue;
                        RuleLink link;
                        if(!links.TryGetValue(target.Id,out link))links[target.Id]=link=ReadRuleLink(target);
                        link.Match(r,target);
                        matches[r.Id]=target;
                    }catch(Exception e){System.Diagnostics.Debug.WriteLine("Rule context: "+e.GetType().Name);}
                }
                return matches;
            });
            if(StopRuleWork || !ReadyToCheck())return;
            foreach(var r in rules){
                if(StopRuleWork || !ReadyToCheck())return;
                var original=r.Observed;
                Adapter card;bool matched=observed.TryGetValue(r.Id,out card);
                bool healthy=false;
                if(matched && r.Trigger=="Fault" && RuleEvents.Ready(r,now)){
                    try{await Task.Run(()=>ValidateBusiness(r,card));healthy=true;}
                    catch(Exception e){System.Diagnostics.Debug.WriteLine("Service check: "+e.GetType().Name);}
                    if(StopRuleWork || !ReadyToCheck())return;
                }
                bool due=ruleEvents.Observe(r,now,matched,()=>healthy);
                if(!due){if(r.Observed!=original)await Task.Run(()=>ruleBook.Save());continue;}
                if(!ReadyToCheck() || StopRuleWork)return;
                if(guard.Count>0){
                    r.LastResult="持续维护正在运行，规则已暂停。";
                    r.Paused=true;await Task.Run(()=>ruleBook.Save());
                    Alert(r.LastResult,OpenRules);continue;
                }
                await Task.Run(()=>ruleBook.Save());
                if(StopRuleWork || !ReadyToCheck() || !OperationGate.TryEnter()){
                    r.Observed=original;r.LastEvent="";r.LastUtc=0;
                    await Task.Run(()=>ruleBook.Save());return;
                }
                try{
                    ruleWriting=r.Granted;
                    if(ruleWriting){SetBusy(true);Status("已命中授权规则，正在核对备份和业务连接…");}
                    using(var api=new CenterTransport()){
                        var runner=CreateRuleRunner();
                        await Task.Run(()=>runner.Run(r,card,api));
                    }
                    if(!Closed){
                        if(ruleWriting){InvalidateInventory();QueueNetworkChange();ScheduleDesktopRefresh(true);}
                        if(r.Paused || r.Trigger=="Fault" || r.LastResult.IndexOf("已符合",StringComparison.Ordinal)<0)
                            Alert("规则「"+r.Label+"」 · "+r.LastResult,()=>{ShowMain();OpenRules();});
                        Status(r.LastResult,r.Paused);
                    }
                }finally{
                    if(ruleWriting && !Closed)SetBusy(false);
                    ruleWriting=false;OperationGate.Leave();
                }
                if(StopRuleWork || r.Busy)return;
            }
        }catch(Exception e){
            ruleError=e.GetBaseException().Message;ruleBook.Paused=true;
            if(!Closed)Status("规则未完成，已全部暂停。"+ruleError,true);
        }finally{ruleScanning=false;FinishRulePause();if(!Closed)UpdateRuleStatus();}
#else
        await Task.FromResult(false);
#endif
    }
    private bool ReadyToCheck()
    {
        return !Closed && !SessionEnding && !busy && !OperationGate.IsBusy && !centerOpen && !appDialogOpen &&
           !adminPending && !showingReport && pending==null && !topologyDirty && !DesktopBusyForSettings();
    }
}
