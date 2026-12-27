using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

internal sealed partial class NetworkForm
{
    private bool compactCards, narrowCards;
    private string metricSource;
    private bool AllCards { get { return C<CheckBox>("ApplyAll").IsChecked==true; } }
    // A null scope is only created by an explicit, separate opt-in to include future adapters.
    private sealed class Maintenance
    {
        internal Guid? Scope;
        internal readonly HashSet<Guid> Paused=new HashSet<Guid>();
        internal bool Covers(Guid id) { return (!Scope.HasValue || Scope.Value==id) && !Paused.Contains(id); }
    }
    private readonly Dictionary<Operation,Maintenance> guard=new Dictionary<Operation,Maintenance>();
    private readonly DispatcherTimer scanTimer=new DispatcherTimer();
    private bool topologyDirty;
    private DateTime nextScan;
    private IDisposable changes;
    private DateTime settle;
    private void InvalidateInventory(bool invalidateReport=true)
    {
        if(invalidateReport)ResetConnection();
        var feed=backend as IInventoryFeed;
        if(feed!=null) feed.Invalidate();
    }
    private void QueueNetworkChange()
    {
        if(!topologyDirty) settle=DateTime.UtcNow.AddMilliseconds(220);
        topologyDirty=true;
        InvalidateInventory();
        QueueRuleCheck();
        if(workspace!=null) workspace.InvalidateViews();
        ScheduleDesktopRefresh(false);
    }

    private void BindAdapterEvents()
    {
        foreach (var pair in AdapterActions.Buttons)
        {
            Operation job=pair.Key;
            C<Button>(pair.Value).Click+=delegate {
                if (page!=Page.Devices || busy) return;
                if (job==Operation.RestoreMetric || job==Operation.Configure) {
                    if (pending==null && !showingReport && !AllCards && Selected!=null && Selected.Supports(job))
                        Current=job==Operation.Configure?ChooseProtocol(Selected):ChooseMetric(Selected);
                }
                else if (AdapterActions.Changes(job)) BeginReview(job);
                else StartRead(job,false);
            };
        }
        C<ComboBox>("ProtocolChoice").SelectionChanged+=delegate { if (EditingProtocol) SelectProtocol(); };
        C<CheckBox>("ProtocolSwitch").Click+=delegate { UpdateProtocol(); };
        C<TextBox>("ProtocolInput").TextChanged+=delegate { if (EditingProtocol) UpdateProtocol(); };
        var metric=C<TextBox>("ManualMetric");
        metric.GotKeyboardFocus+=delegate { C<Border>("MetricInputBox").BorderBrush=teal; metric.SelectAll(); };
        metric.LostKeyboardFocus+=delegate { C<Border>("MetricInputBox").BorderBrush=line; };
        C<CheckBox>("ApplyAll").Click+=delegate {
            SetDeviceDetails(); ShowReport();
            Status(AllCards?"范围为全部网卡，包含虚拟、隐藏及未连接网卡，不受搜索影响。":"仅操作左侧选中的网卡。");
        };
        C<Button>("StopGuard").Click+=delegate {
            StopMaintenance();
            Status("已停止持续维护。已写入的设置保留，可用开关调整。");
        };
        if (!demo)
        {
            scanTimer.Interval=TimeSpan.FromMilliseconds(250);
            scanTimer.Tick+=delegate { PollAdapters();ResumeDesktopRefresh();TickRules(); };
            Window.SourceInitialized+=delegate {
                var source=PresentationSource.FromVisual(Window) as HwndSource;
                if (source!=null) source.AddHook(WatchHardware);
            };
            Window.Loaded+=delegate {
                var feed=backend as IInventoryFeed;
                if(feed!=null) changes=feed.Subscribe(()=>NetworkChanged(null,EventArgs.Empty));
                NetworkChange.NetworkAddressChanged+=NetworkChanged;
                scanTimer.Start();
            };
            Window.Closed+=delegate {
                NetworkChange.NetworkAddressChanged-=NetworkChanged;
                if(changes!=null) changes.Dispose();
                scanTimer.Stop();
                guard.Clear();
            };
        }
    }

    private IntPtr WatchHardware(IntPtr hwnd,int message,IntPtr action,IntPtr data,ref bool handled)
    {
        // Even disconnected replacements can change the device list without changing any address.
        const int WM_DEVICECHANGE=0x0219, DBT_DEVNODES_CHANGED=0x0007;
        if (message==WM_DEVICECHANGE && action.ToInt64()==DBT_DEVNODES_CHANGED) QueueNetworkChange();
        return IntPtr.Zero;
    }
    private void NetworkChanged(object sender,EventArgs args)
    {
        if (!Window.Dispatcher.HasShutdownStarted)
            Window.Dispatcher.BeginInvoke(new Action(delegate { if (!Closed) QueueNetworkChange(); }));
    }
    private bool EditingProtocol { get { return pending!=null && pending.Job==Operation.Configure && pending.Setting==null; } }
    private ProtocolOption ActiveOption { get { return C<ComboBox>("ProtocolChoice").SelectedItem as ProtocolOption; } }

    private async Task ChooseProtocol(Adapter target)
    {
        if (!OperationGate.TryEnter()) { Status("已有操作在执行，请稍后重试。",true); return; }
        try {
            SetBusy(true); canCancel=true;
            Status("正在读取这张网卡的协议设置…  Esc 取消读取");
            var data=await Call(Operation.Options,target.Id,"");
            var options=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<ProtocolOption[]>(data.Out);
            if (options==null || !options.Select(x=>x.Key).SequenceEqual(ProtocolOption.Keys) ||
                options.Any(x=>String.IsNullOrEmpty(x.Error) && (x.Name!=target.Name || x.Guid!=target.Id.ToString("D") ||
                    x.Index.ToString()!=target.Index || !Regex.IsMatch(x.Stamp??"",@"\A[A-F0-9]{64}\z") || String.IsNullOrEmpty(x.Stored))))
                throw new InvalidOperationException("网卡标识或配置发生变化，请按 F5 刷新。");
            var list=C<ComboBox>("ProtocolChoice");
            list.DisplayMemberPath="Title";
            list.ItemsSource=options;
            list.SelectedItem=options.FirstOrDefault(x=>String.IsNullOrEmpty(x.Error))??options[0];
        } catch (OperationCanceledException) { Status("已取消读取。"); return; }
        catch (Exception ex) { Publish("无法读取协议设置",ex.Message,true); Status("读取设置失败，未修改网卡。",true); return; }
        finally { try { if (!Closed) SetBusy(false); } finally { OperationGate.Leave(); } }
        if (!Closed && !AllCards && target.SameTarget(Selected)) {
            Status("已读取单卡设置。");
            BeginReview(Operation.Configure);
        }
    }
    private void SelectProtocol()
    {
        var item=ActiveOption;
        if (!EditingProtocol || item==null) return;
        bool available=String.IsNullOrEmpty(item.Error);
        Label("ProtocolCurrent",item.Description);
        C<TextBlock>("ProtocolCurrent").Foreground=available?muted:risk;
        var toggle=C<CheckBox>("ProtocolSwitch");
        toggle.Content=item.Dns?"自动获取 DNS 服务器地址":item.Metric?"自动计算 IPv6 跃点":"开启 IPv6 接口转发";
        toggle.IsChecked=item.Dns?item.Stored=="auto":item.Metric?item.Current=="auto":item.Forward && item.Current=="Enabled";
        Show("ProtocolSwitch",available && !item.Mtu);
        Label("ProtocolPrompt",item.Dns?"DNS 地址（按使用顺序）":item.Metric?"手动 IPv6 跃点（1 至 9999）":"新的 MTU（字节）");
        C<TextBox>("ProtocolInput").Text=(item.Metric && item.Current=="auto"?item.Effective:item.Current)??"";
        UpdateProtocol();
    }
    private string ProtocolRequest()
    {
        var item=ActiveOption;
        if (item==null || !String.IsNullOrEmpty(item.Error)) return null;
        try {
            string value=item.Value(C<TextBox>("ProtocolInput").Text,C<CheckBox>("ProtocolSwitch").IsChecked==true);
            bool same=item.Matches(value);
            Label("ProtocolHint",same?"与现有设置相同。":item.Dns?(value=="auto"?"清除手动指定的 DNS 地址。":"可输入 1 至 4 个地址，用逗号分隔。"):
                item.Forward?"仅影响此接口的 IPv6 转发。":item.Metric?"路由条件相同时，跃点越小，优先级越高。":"请确认网卡和上游链路支持此值。");
            C<TextBlock>("ProtocolHint").Foreground=muted;
            return same?null:item.Key+"|"+item.Stamp+"|"+value;
        } catch (ArgumentException ex) {
            Label("ProtocolHint",ex.Message);
            C<TextBlock>("ProtocolHint").Foreground=risk;
            return null;
        }
    }
    private void UpdateProtocol()
    {
        if (!EditingProtocol || ActiveOption==null) return;
        bool available=String.IsNullOrEmpty(ActiveOption.Error);
        bool input=available && !ActiveOption.Forward && (ActiveOption.Mtu || C<CheckBox>("ProtocolSwitch").IsChecked!=true);
        Show("ProtocolPrompt",input); Show("ProtocolInput",input); Show("ProtocolHint",available);
        C<Button>("Approve").IsEnabled=TokenMatches();
    }
    private void ReviewProtocol()
    {
        string request=ProtocolRequest();
        if (request==null) return;
        var item=ActiveOption;
        string value=request.Split('|')[2];
        pending.Setting=request;
        Show("ProtocolBox",false);
        Label("ConfirmTitle",(demo?"模拟确认 · ":"确认修改 · ")+item.Title);
        Label("ReviewTarget",DescribeTargets(pending.Targets,false)+"\n\n原设置    "+item.Description+
            "\n新设置    "+item.Display(value));
        Show("ConfirmBody",true);
        Label("ConfirmBody",demo?"本次演示只使用示例数据。":
            "仅修改本卡所选协议，写前备份，写后核对。此处没有倒计时。如需自动回滚，请返回主窗口按 F2，选「接口协议」。"+
            (item.Dns?"错误的 DNS 可能导致域名无法解析，或影响 VPN 和内部域名访问。":
                item.Metric?"更改跃点可能切换 IPv6 出网接口，影响 VPN 或远程连接。":
                item.Forward?(value=="Enabled"?"允许此接口转送 IPv6 流量，请核对路由和防火墙。":"依赖此接口转发的 IPv6 连接可能中断。"):
                "MTU 过大可能导致部分网站无法访问，过小可能降低传输效率。"));
        C<Button>("Approve").Content=demo?"确认演示":AdminDraft.Elevated?"确认修改":"管理员复核…";
        C<ScrollViewer>("ReviewScroll").ScrollToHome();
        C<Button>("Cancel").Focus();
    }

    private async Task ChooseMetric(Adapter target)
    {
        if(!OperationGate.TryEnter()) { Status("已有操作在执行，请稍后重试。",true); return; }
        var choices=C<ComboBox>("BackupChoice");
        try {
            SetBusy(true); canCancel=true; choices.Items.Clear();
            Status("正在核对这张网卡的备份…  Esc 取消读取");
            var list=await Call(Operation.ListMetrics,target.Id,"");
            foreach(string row in list.Out.Split('\n')) {
                var m=Regex.Match(row.Trim(),@"^("+RecordId+@")@([A-Fa-f0-9]{64})\s+(活动 .+\s+持久 .+)$");
                if (!m.Success) continue;
                string id=m.Groups[1].Value, detail=m.Groups[3].Value;
                string when=id.Substring(0,4)+"-"+id.Substring(4,2)+"-"+id.Substring(6,2)+" "+id.Substring(9,2)+":"+id.Substring(11,2)+":"+id.Substring(13,2);
                choices.Items.Add(new ComboBoxItem {Tag=id+"@"+m.Groups[2].Value,Content=when+"    "+detail,ToolTip=id+"\n"+detail});
            }
            if (choices.Items.Count==0) {
                Publish("没有可还原的网卡备份","未找到同一 GUID 且可核实跃点原值的备份。请保留 logs\\adapter-repairs 中的原始备份和结果文件。其他网卡、缺件、无法识别的手动跃点或校验失败的备份会跳过。",true);
                Status("未找到可用的跃点备份。未修改网卡。",true);
                return;
            }
        } catch(OperationCanceledException) { Status("已取消读取备份。"); return; }
        catch(Exception ex) { Publish("无法读取备份",ex.Message,true); Status("读取备份失败，未修改网卡。",true); return; }
        finally { try { if (!Closed) SetBusy(false); } finally { OperationGate.Leave(); } }
        if (!Closed && !AllCards && target.SameTarget(Selected)) {
            Status("已找到 "+choices.Items.Count+" 份可还原的备份。");
            BeginReview(Operation.RestoreMetric);
        }
    }
    private Adapter[] Targets(Operation job)
    {
        if (AllCards && (job==Operation.RestoreMetric || job==Operation.Configure)) return new Adapter[0];
        if (AllCards) return inventory.Where(a=>a.Supports(job)).ToArray();
        return Selected!=null && Selected.Supports(job)?new[]{Selected}:new Adapter[0];
    }
    private static bool SameTargets(IEnumerable<Adapter> reviewed,IEnumerable<Adapter> actual)
    {
        var rows=actual.ToDictionary(x=>x.Id);
        return reviewed.Count()==rows.Count && reviewed.All(a=>rows.ContainsKey(a.Id) && a.SameTarget(rows[a.Id]));
    }
    private string DescribeTargets(Adapter[] targets,bool all)
    {
        if (all)
        {
            string skipped=String.Join("、",inventory.Where(x=>!targets.Any(t=>t.Id==x.Id)).Select(a=>a.Name+(a.Issues==""?"":"（"+a.Issues+"）")));
            return "全部网卡中适用 "+targets.Length+" / "+inventory.Count+" 张（不受搜索影响）\r\n"+
                String.Join("\r\n",targets.Select(a=>a.Name+" · "+a.TypeLabel+" · 接口 "+a.Index))+
                (skipped.Length>0?"\r\n跳过不适用的网卡    "+skipped:"");
        }
        var card=targets[0];
        return String.Format("{0}   ·   {1}   ·   接口 {2}\r\n{3}\r\nGUID    {4:D}\r\nIPv4    {5}       网关    {6}",
            card.Name,card.StateName,card.Index,card.Description,card.Id,card.IPv4,card.Gateway);
    }
    private static string OnOff(string value)
    {
        return value=="Enabled"?"已开启":value=="Disabled"?"已关闭":"未知";
    }
    private void SetDeviceDetails()
    {
        var a=Selected;
        bool all=AllCards, ok=a!=null && !all;
        Show("DeviceGuid",false);Show("AdapterLinks",!compactCards && ok && C<Grid>("Root").ActualWidth>=700);
        Show("ValuesPanel",!compactCards && !all);
        Show("DeviceModel",C<Grid>("Root").ActualHeight>=432);
        Label("DeviceName",all?"全部网卡 · "+inventory.Count+" 张":ok?a.Name:"选择一张网卡");
        Label("DeviceModel",all?"包含未连接、虚拟和隐藏设备，不受搜索筛选影响。":ok?a.Description:"在左侧选择设备，或点击「自动定位网卡」。");
        Show("StateBox",ok);
        Label("DeviceState",ok?a.StateName:"");
        C<Border>("StateBox").Background=ok && a.Online?tint:Resource("Line");
        C<TextBlock>("DeviceState").Foreground=ok && a.Online?teal:muted;
        Label("Ip",ok?a.IPv4:"—"); Label("Gateway",ok?a.Gateway:"—");
        Label("Speed",ok?a.Speed:"—"); Label("Metric",ok?a.Metric:"—");
        Label("DeviceGuid",ok?"GUID    "+a.Id.ToString("D")+"      ·      接口 "+a.Index:"GUID    —");
        string v4=all?"适用 "+inventory.Count(x=>x.Supports(Operation.ForwardOn))+" 张":ok?(a.HasIPv4?OnOff(a.Forwarding):"不可用"):"—";
        string v6=all?"适用 "+inventory.Count(x=>x.Supports(Operation.LockIPv6))+" 张":ok?(a.HasIPv6?OnOff(a.IPv6Binding):"不可用"):"—";
        Label("ForwardState","IPv4 转发    "+v4);
        Label("IPv6State","IPv6 绑定    "+v6);
        string metricMode=all?"适用 "+inventory.Count(x=>x.Supports(Operation.SetMetric))+" 张":!ok?"—":!a.HasIPv4?"不可用":a.BlockedMetric?"未核实":a.AutomaticMetric=="Enabled"?"自动":a.AutomaticMetric=="Disabled"?"手动":"未知";
        Label("MetricState",(narrowCards?"优先级  ":"IPv4 优先级    ")+metricMode+(narrowCards || !ok?"":" · "+a.Metric));
        var input=C<TextBox>("ManualMetric");
        input.IsEnabled=!busy && Targets(Operation.SetMetric).Length>0;
        string source=all?"all":ok?a.Id+"|"+a.Metric+"|"+a.AutomaticMetric:"";
        if (source!=metricSource)
        {
            metricSource=source;
            input.Text=ok && a.HasIPv4 && a.Metric!="—"?a.Metric:"";
        }
        if (ok && !a.HasIPv4 && !a.HasIPv6) Label("DeviceModel",a.Description+" · 未提供可用的 IP 接口");
        int affected=all?inventory.Count(x=>x.Issues!=""):ok && a.Issues!=""?1:0;
        C<TextBlock>("DeviceModel").Foreground=affected>0?risk:muted;
        if (affected>0) {
            Show("DeviceModel",true);
            Label("DeviceModel",all?affected+" 张网卡部分配置读取异常，请检查后再操作。":a.Issues+"。仅受影响的功能不可用。");
        }
        foreach (var pair in AdapterActions.Buttons)
            C<Button>(pair.Value).IsEnabled=!busy && Targets(pair.Key).Length>0;
        // Keep both choices for bulk operations and divergent active/persistent values.
        bool stable=ok && !all && a.HasIPv4 && a.ForwardIssue=="" && a.SavedForwarding==a.Forwarding;
        Show("ForwardOn",!stable || a.Forwarding!="Enabled");
        Show("ForwardOff",!stable || a.Forwarding!="Disabled");
        Show("EnableIPv6",!ok || all || a.IPv6Binding!="Enabled");
        Show("LockIPv6",!ok || all || a.IPv6Binding!="Disabled");
        Show("AutoMetric",!ok || all || a.BlockedMetric || a.AutomaticMetric!="Enabled" || a.SavedAutomatic!="Enabled");
        C<CheckBox>("ApplyAll").IsEnabled=!busy && inventory.Count>0;
        UpdateHomeActions();
        Label("Scope",demo?"仅演示 · 不修改本机":all?"范围 · 全部网卡":"范围 · 选中网卡");
    }

    private async Task<Result> CallAdapters(Operation job,Adapter[] targets,int? metric=null,string backup="")
    {
        Guid[] ids=targets.Select(t=>t.Id).ToArray();
        if (ids.Length==0) throw new InvalidOperationException("没有适用的网卡。");
        Result r=await Task.Run(()=>ids.Length==1?backend.Run(job,ids[0],backup,metric):backend.RunBatch(job,ids,metric));
        if (r==null) throw new InvalidOperationException("脚本没有返回结果。");
        return r;
    }
    // A nonzero process exit never authorizes another write to an unverified target.
    private static HashSet<Guid> VerifiedTargets(Result result,Adapter[] targets)
    {
        var ids=new HashSet<Guid>(targets.Select(a=>a.Id));
        if (result!=null && result.Code==0) return ids;
        var valid=new HashSet<Guid>();
        if (result==null || ids.Count<2) return valid;
        var rows=Regex.Matches(result.Out,@"(?m)^\[已核实网卡\] ([a-f0-9,-]+)\r?$");
        if(rows.Count!=1) return valid;
        foreach (string value in rows[0].Groups[1].Value.Split(',')) {
            Guid id;
            if(!Guid.TryParseExact(value,"D",out id) || !ids.Contains(id) || !valid.Add(id)) return new HashSet<Guid>();
        }
        return valid.Count<ids.Count?valid:new HashSet<Guid>();
    }
    private static string AdapterReport(Result result)
    {
        string body=result.AllText;
        var summary=Regex.Match(body,@"(?m)^本次共 \d+ 张网卡，检查成功 \d+，不适用 \d+，读取失败 \d+。");
        if (summary.Success) body=summary.Value+"\r\n"+body.Remove(summary.Index,summary.Length).Trim();
        return result.Code==0?body:"退出码 "+result.Code+"\r\n"+body;
    }
    private async Task ExecuteAdapters(Operation job,Adapter[] targets,bool all,bool watch,int? metric=null,string backup="")
    {
        if(!OperationGate.TryEnter()) { Status("已有网络操作在执行，请稍后重试。",true); return; }
        bool change=AdapterActions.Changes(job), started=false;
        string title=AdapterActions.Title(job)+" · "+(all?"全部适用网卡（"+targets.Length+"）":targets[0].Name);
        try
        {
            SetBusy(true);
            if (change)
            {
                Status("正在核对设备标识、当前设置和本次范围…");
                var now=await ReadInventory();
                var current=now.Where(a=>a.Supports(job) && (all || a.Id==targets[0].Id));
                if (!SameTargets(targets,current))
                {
                    SetRows(now,false);
                    Status("网卡或配置已改变，未执行。请按最新列表重新确认。",true);
                    return;
                }
                // A manual choice always takes precedence over an older, conflicting session rule.
                guard.Remove(WatchType(job)); ShowMaintenance();
            }
            canCancel=job==Operation.Check;
            Status("正在"+title+"…"+(canCancel?"  Esc 取消读取":""));
            reports.Remove(ReportKey()); ShowReport();
            Label("BlankLabel","正在处理，请稍候…");
            var previous=change?await ChangeEvidence.LocalSnapshot(demo,true):null;
            started=true;
            string body;
            bool failed=false;
            Result outcome=null;
            try {
                outcome=await CallAdapters(job,targets,metric,backup);
                body=AdapterReport(outcome); failed=outcome.Code!=0;
            }
            catch (OperationCanceledException) { Status("已取消只读查询。"); ShowReport(); return; }
            catch (Exception error) { body=error.Message; failed=true; }
            finally { canCancel=false; }
            if(change)body+=await ChangeEvidence.LocalChanges(previous,demo);
            if (change || (failed && job!=Operation.Check))
            {
                try { metricSource=null; SetRows(await ReadInventory(),false); }
                catch(Exception error) {
                    SetRows(new List<Adapter>(),false);
                    Publish(title,body+"\r\n网卡列表刷新失败，按 F5 重试。\r\n"+error.Message,true);
                    Status("网卡列表刷新失败，按 F5 重新读取。",true);
                    return;
                }
            }
            if (watch)
            {
                var verified=VerifiedTargets(outcome,targets);
                if (verified.Count>0) {
                    var rule=new Maintenance {Scope=all?(Guid?)null:targets[0].Id};
                    foreach(var t in targets) if (!verified.Contains(t.Id)) rule.Paused.Add(t.Id);
                    guard[job]=rule;
                    nextScan=DateTime.UtcNow.AddSeconds(20);
                    body+="\r\n本次会话持续"+AdapterActions.Title(job)+(all?"，包含新接入的适用网卡。":"，仅限已确认的网卡。");
                    if (rule.Paused.Count>0) body+="\r\n已暂停 "+rule.Paused.Count+" 张未核实的网卡，重新确认此规则后才会重试。";
                } else body+="\r\n没有已核实的目标，未启用本次持续维护。";
                ShowMaintenance();
            }
            if(all && job!=Operation.Check) body="已选范围    "+targets.Length+" 张适用网卡\r\n"+body;
            Publish(title+(failed?" · 未完成":""),body,failed);
            if (failed) Status(change?"有操作未完成，请核对逐卡结果和备份。":"操作未完成，请查看结果。",true);
            else if (job==Operation.Check && body.Contains("检查成功 ")) Status(body.Split('\n').First(s=>s.Contains("检查成功 ")).Trim());
            else if (!all && Selected==null) Status("原设备已不在列表中，请重新选择。",true);
            else Status(title+" 已完成。"+(watch?"正在持续维护。":""));
        }
        catch(Exception ex)
        {
            Publish(title+" · 未完成",ex.Message,true);
            Status(change && started?"部分设置可能已改变，请检查。":"网卡核对未完成，请刷新重试。",true);
        }
        finally
        {
            try { if (!Closed) SetBusy(false); }
            finally { OperationGate.Leave(); }
        }
    }

    private static Operation WatchType(Operation job)
    {
        if (job==Operation.Configure) return job;
        return AdapterActions.IsIPv6(job)?Operation.LockIPv6:Operation.Repair;
    }
    private void ShowMaintenance()
    {
        bool active=guard.Count>0;
        Show("StopGuard",active);
        Show("Scope",!narrowCards && !active);
        var stop=C<Button>("StopGuard");
        int paused=guard.Values.Sum(r=>r.Paused.Count);
        int waiting=guard.Values.Count(r=>r.Scope.HasValue && !inventory.Any(a=>a.Id==r.Scope.Value));
        string suffix=(paused>0?" · 已暂停 "+paused:"")+(waiting>0?" · 等待接入 "+waiting:"");
        string label=String.Join("、",guard.Select(p=>(p.Key==Operation.Repair?"自动修复":"IPv6 锁定")+
            (p.Value.Scope.HasValue?"（单卡）":"（全部及新卡）")));
        stop.Content=(narrowCards || guard.Count>1?"":label+" · ")+"停止维护"+suffix;
        stop.ToolTip="停止 "+label+"。保留已写入的设置。"+suffix+String.Concat(guard.SelectMany(p=>p.Value.Paused.Select(id=>{
            var card=inventory.FirstOrDefault(a=>a.Id==id);
            return "\n暂停"+AdapterActions.Title(p.Key)+" · "+(card==null?id.ToString("D"):card.Name);
        })));
    }
    private void StopMaintenance()
    {
        guard.Clear();
        ShowMaintenance();
    }

    internal void PollAdapters(bool force=false)
    {
        if (Closed || appDialogOpen || busy || pending!=null || OperationGate.IsBusy) return;
        bool due=guard.Count>0 && (force || DateTime.UtcNow>=nextScan);
        if (!due && (!topologyDirty || (!force && DateTime.UtcNow<settle))) return;
        topologyDirty=false;
        Current=ScanAdapters(due);
    }
    private void PauseTargets(Operation job,Maintenance rule,IEnumerable<Adapter> failed,List<string> notes)
    {
        foreach (var target in failed) {
            rule.Paused.Add(target.Id);
            notes.Add(target.Name+" · 已暂停"+AdapterActions.Title(job)+"，再次确认此规则后才会重试。");
        }
        if (rule.Scope.HasValue && rule.Paused.Contains(rule.Scope.Value)) guard.Remove(job);
    }
    private async Task ScanAdapters(bool maintain)
    {
        if (!OperationGate.TryEnter()) return;
        bool wrote=false, failed=false;
        var notes=new List<string>();
        try
        {
            SetBusy(true,page==Page.Devices);
            var fresh=await ReadInventory(maintain);
            if (maintain)
            {
                foreach (var pair in guard.ToArray())
                {
                    var rule=pair.Value;
                    var targets=fresh.Where(a=>rule.Covers(a.Id) && a.NeedsMaintenance(pair.Key)).ToArray();
                    if (targets.Length==0) continue;
                    if (!wrote) SetBusy(true);
                    wrote=true;
                    Status("正在按已确认的设置持续"+AdapterActions.Title(pair.Key)+"…");
                    Result outcome=null;
                    try {
                        outcome=await CallAdapters(pair.Key,targets);
                        notes.Add(AdapterReport(outcome));
                    } catch(Exception error) { notes.Add(error.Message); }
                    var verified=VerifiedTargets(outcome,targets);
                    try {
                        fresh=await ReadInventory();
                    } catch {
                        PauseTargets(pair.Key,rule,targets,notes);
                        throw;
                    }
                    var incomplete=targets.Where(t=>!verified.Contains(t.Id) ||
                        fresh.Any(a=>t.Id==a.Id && (!a.Supports(pair.Key) || a.NeedsMaintenance(pair.Key)))).ToArray();
                    if (incomplete.Length>0) {
                        failed=true;
                        PauseTargets(pair.Key,rule,incomplete,notes);
                    }
                }
            }
            // Preserve write identity semantics. A speed-only change still needs to be painted.
            var displayed=inventory.ToDictionary(c=>c.Id);
            bool changed=displayed.Count!=fresh.Count;
            for(int i=0;i<fresh.Count;i++) {
                Adapter old;
                if(displayed.TryGetValue(fresh[i].Id,out old) && old.SameDisplay(fresh[i])) {
                    fresh[i]=old;
                    if(!changed && inventory[i].Id!=old.Id) changed=true;
                } else changed=true;
            }
            if(!changed && !wrote && !topologyDirty && currentPath==null){InventoryArrived();ScheduleDesktopRefresh(false);}
            if (changed || wrote)
            {
                if(wrote || currentPath!=null)ResetConnection();
                SetRows(fresh,false);
                if (wrote && page==Page.Devices) Publish("持续维护记录",String.Join("\r\n",notes),failed);
                if (failed) Status(guard.Count>0?"未核实的网卡已暂停，其他维护继续。":"未核实的网卡已停止维护。",true);
                else Status(wrote?"持续维护已完成，已保存本次变更前的备份。":"已检测到网卡变化，列表已更新。");
            }
        }
        catch(Exception ex)
        {
            string message=maintain?(guard.Count>0?"本轮读取未完成，稍后仅复查仍在维护的网卡。":"本轮维护未核实，请检查网卡。"):"网卡变化后读取失败，请按 F5 刷新。";
            if (page==Page.Devices) Publish(message,String.Join("\r\n",notes)+"\r\n"+ex.Message,true);
            Status(message+" "+ex.Message,true);
        }
        finally
        {
            if (maintain) nextScan=DateTime.UtcNow.AddSeconds(20);
            try { if (!Closed) { SetBusy(false); ShowMaintenance(); } }
            finally { OperationGate.Leave(); }
        }
    }
}
