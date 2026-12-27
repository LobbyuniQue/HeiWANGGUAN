using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

internal static partial class LocalSignals
{
    internal static ProbeLine Inspect(Guid card,bool demo)
    {
        if(demo)return new ProbeLine("无线    模拟信号 82%    ·    WinHTTP 静态代理未启用","无线    82%\r\nWinHTTP    未设置静态代理");
        string wireless="非无线接口或不可用",proxy="未知";
#if !NETWORK_DEMO
        try{
            Guid key;
            if(NetworkInterface.GetAllNetworkInterfaces().Any(x=>x.NetworkInterfaceType==NetworkInterfaceType.Wireless80211 && Guid.TryParse(x.Id,out key) && key==card)){
                var wifi=Connection(card);
                wireless=wifi==null?"未连接或系统未授权，信号未知":wifi.Describe();
            }
        }catch(NetworkInformationException){wireless="未核实";}
        proxy=WinHttpStatus();
#endif
        return new ProbeLine("无线    "+wireless+"    ·    WinHTTP    "+proxy,"无线    "+wireless+"\r\nWinHTTP    "+proxy);
    }
#if !NETWORK_DEMO
    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyInfo {internal uint Access;internal IntPtr Server,Bypass;}
    [DllImport("winhttp.dll",SetLastError=true)] private static extern bool WinHttpGetDefaultProxyConfiguration(out ProxyInfo info);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    private static string WinHttpStatus()
    {
        ProxyInfo info;
        if(!WinHttpGetDefaultProxyConfiguration(out info))return "静态设置未核实";
        try{
            return info.Access==3?"使用静态代理":info.Access==1?"没有静态代理":"系统管理";
        }finally{
            if(info.Server!=IntPtr.Zero)GlobalFree(info.Server);
            if(info.Bypass!=IntPtr.Zero)GlobalFree(info.Bypass);
        }
    }
    [DllImport("wlanapi.dll")]private static extern uint WlanOpenHandle(uint version,IntPtr reserved,out uint client,out IntPtr handle);
    [DllImport("wlanapi.dll")]private static extern uint WlanQueryInterface(IntPtr handle,ref Guid guid,int op,IntPtr reserved,out uint size,out IntPtr data,IntPtr valueType);
    [DllImport("wlanapi.dll")]private static extern uint WlanCloseHandle(IntPtr handle,IntPtr reserved);
    [DllImport("wlanapi.dll")]private static extern void WlanFreeMemory(IntPtr data);
    // WLAN_CONNECTION_ATTRIBUTES begins with two DWORDs and a WCHAR[256]
    // profile, then WLAN_ASSOCIATION_ATTRIBUTES. Read only the current SSID
    // and signal percentage, never scan or query a saved wireless key.
    internal static Wifi Connection(Guid id)
    {
        uint version,size;IntPtr h;
        if(WlanOpenHandle(2,IntPtr.Zero,out version,out h)!=0)return null;
        try {
            IntPtr buffer;
            if(WlanQueryInterface(h,ref id,7,IntPtr.Zero,out size,out buffer,IntPtr.Zero)!=0)return null;
            try {
                if(buffer==IntPtr.Zero || size<580 || Marshal.ReadInt32(buffer)!=1)return null;
                int length=Marshal.ReadInt32(buffer,520),strength=Marshal.ReadInt32(buffer,576);
                if(length<1 || length>32 || strength<0 || strength>100)return null;
                byte[] bytes=new byte[length]; Marshal.Copy(IntPtr.Add(buffer,524),bytes,0,length);
                var wifi=new Wifi{Name=new UTF8Encoding(false,true).GetString(bytes),Quality=strength};
                RadioDetails(h,id,buffer,size,wifi);return wifi;
            }catch(DecoderFallbackException){return null;}
            finally{if(buffer!=IntPtr.Zero)WlanFreeMemory(buffer);}
        }finally{WlanCloseHandle(h,IntPtr.Zero);}
    }
    internal static Dictionary<Guid,Wifi> Networks(CenterItem[] profiles)
    {
        var connected=new Dictionary<Guid,Wifi>();
        if(!profiles.Any(x=>x.Extra("Wifi")!=""))return connected;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
            Guid id;
            if(nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211 || nic.OperationalStatus!=OperationalStatus.Up || !Guid.TryParse(nic.Id,out id)) continue;
            var current=Current(id,false);
            if(current!=null)connected[id]=current;
        }
        return connected;
    }
#endif
}

internal sealed partial class NetworkForm
{
#if NETWORK_DEMO
    private void ScheduleDesktopRefresh(bool records) {}
    private void ResumeDesktopRefresh() {}
#else
    private Forms.NotifyIcon tray;
    private Forms.ContextMenuStrip trayMenu;
    private System.Drawing.Icon trayIcon;
    private DispatcherTimer desktopDebounce,retryInitial;
    private int initialRetries;
    private bool desktopBusy,reloadRecords,minimizeToTray,desktopQueued;
    private Dictionary<Guid,LocalSignals.Wifi> connectedWifi=new Dictionary<Guid,LocalSignals.Wifi>();
    private readonly HashSet<Guid> initialConfirmed=new HashSet<Guid>();
    private Guid[] pendingRoutes=new Guid[0];
    private string startupStatus="正在等待网卡列表";
    private Action balloonAction;
    private bool backupReminder;
    private DateTime reminderChecked=DateTime.MinValue;
    internal void EnableDesktop()
    {
        Window.ContentRendered+=delegate{StartRules();};
        backupReminder=StudioSettings.GetList("BackupReminder",false).Contains("weekly");
        desktopDebounce=new DispatcherTimer(DispatcherPriority.Background,Window.Dispatcher){Interval=TimeSpan.FromMilliseconds(850)};
        desktopDebounce.Tick+=RefreshDesktop;
        retryInitial=new DispatcherTimer(DispatcherPriority.Background,Window.Dispatcher);
        retryInitial.Tick+=delegate{retryInitial.Stop(); ScheduleDesktopRefresh(false);};
        reloadRecords=true;
        Window.ContentRendered+=delegate { if(!Closed && tray==null) InstallTray(); };
        Window.StateChanged+=delegate { if(tray!=null && minimizeToTray && Window.WindowState==WindowState.Minimized && !centerOpen && !busy && pending==null)Window.Hide(); };
        Window.Closed+=delegate {
            desktopDebounce.Stop();desktopDebounce.Tick-=RefreshDesktop;retryInitial.Stop();
            ReleaseQuickAccess();
            DisposeTray();
        };
    }
    private void DisposeTray()
    {
        if(tray!=null){tray.Visible=false;tray.Dispose();tray=null;}
        if(trayMenu!=null){trayMenu.Dispose();trayMenu=null;}
        if(trayIcon!=null){trayIcon.Dispose();trayIcon=null;}
    }
    private void InstallTray()
    {
        try {
            trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(typeof(NetworkForm).Assembly.Location);
            trayMenu=new Forms.ContextMenuStrip();
            trayMenu.Opening+=delegate { RebuildTray(); };
            tray=new Forms.NotifyIcon { Icon=trayIcon,Text=OfflineFont.Native("网管 · 双击查看详情，右键打开菜单","HeiWANGGUAN - Quick actions"),ContextMenuStrip=trayMenu };
            tray.DoubleClick+=delegate { ShowMain(); };
            tray.BalloonTipClicked+=delegate {var action=balloonAction;if(action!=null)Window.Dispatcher.BeginInvoke(action);};
            tray.Visible=true;RebuildTray();
        } catch(Exception e) {
            DisposeTray();Status("托盘不可用，仍可从配置中心切换方案。"+e.GetBaseException().Message,true);
        }
    }
    private void ShowMain()
    {
        if(Closed)return;
        Window.Show(); if(Window.WindowState==WindowState.Minimized) Window.WindowState=WindowState.Normal;
        Window.Activate();
    }
    private Forms.ToolStripMenuItem MenuEntry(string title,Action action)
    {
        var item=new Forms.ToolStripMenuItem(title.Replace("&","&&"));
        item.Click+=delegate {Window.Dispatcher.BeginInvoke(action);};
        return item;
    }
    private void RebuildTray()
    {
        if(trayMenu==null)return;
        while(trayMenu.Items.Count>0){var old=trayMenu.Items[0];trayMenu.Items.RemoveAt(0);old.Dispose();}
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("显示主窗口","Open main window"),ShowMain));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("托盘快捷面板","Quick panel"),ShowQuickPanel));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native(automationText+"…","Automation..."),()=>{ShowMain();OpenRules();}));
        if(ruleBook!=null && !ruleBook.Paused && ruleError=="" && !pauseRequested && ruleBook.Rules.Count!=0)
            trayMenu.Items.Add(MenuEntry(OfflineFont.Native("立即暂停全部规则","Pause all rules"),RequestRulePause));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("组合方案","Combined profiles"),()=>FromTray("Bundle",AllCards?null:Selected)));
        var quick=new Forms.ToolStripMenuItem(OfflineFont.Native("快捷切换方案","Switch profile"));
        foreach(var saved in shortcuts.OrderByDescending(x=>x.Extra("Favorite")=="yes").ThenBy(CenterForm.Priority)){
            var choices=inventory.Where(x=>CenterForm.BindingMatches(saved,x)).ToArray();
            if(choices.Length==1) {
                var target=choices[0];
                quick.DropDownItems.Add(MenuEntry(saved.ProfileLabel+" · "+target.Name,()=>FromTray("Address",target,saved)));
            }else{
                var sub=new Forms.ToolStripMenuItem(saved.ProfileLabel.Replace("&","&&")){Enabled=choices.Length>0};
                foreach(var card in choices)sub.DropDownItems.Add(MenuEntry(card.Name,()=>FromTray("Address",card,saved)));
                quick.DropDownItems.Add(sub);
            }
        }
        foreach(var saved in groups.OrderByDescending(x=>x.Extra("Favorite")=="yes").ThenBy(x=>x.Extra("Group")).ThenBy(x=>x.Title))
            quick.DropDownItems.Add(MenuEntry(OfflineFont.Native("组合 · ","Group - ")+saved.GroupLabel,()=>FromTray("Bundle",null,saved)));
        quick.DropDownItems.Add(MenuEntry(OfflineFont.Native("管理方案…","Manage profiles..."),()=>FromTray("Address",AllCards?null:Selected)));
        trayMenu.Items.Add(quick);
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("分层诊断","Diagnostics"),()=>FromTray("Diagnose",AllCards?null:Selected)));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("实时监测","Live monitor"),()=>FromTray("Monitor",AllCards?null:Selected)));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("配置快照","Snapshots"),()=>FromTray("Snapshots",AllCards?null:Selected)));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("备份与还原"+(unfinished>0?" · "+unfinished+" 份待核实":""),"Backup and recovery ("+unfinished+" pending)"),()=>FromTray("History",null)));
        foreach(var card in inventory.Where(x=>pendingRoutes.Contains(x.Id)))
            trayMenu.Items.Add(MenuEntry(OfflineFont.Native("同步网关 · ","Sync gateway - ")+card.Name,()=>FromTray("Tracking",card)));
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add(new Forms.ToolStripMenuItem(OfflineFont.Native(startupStatus,"For details, open the main window")){Enabled=false});
        var hide=MenuEntry(OfflineFont.Native("最小化到托盘","Minimize to tray"),()=>{minimizeToTray=!minimizeToTray;});hide.Checked=minimizeToTray;
        trayMenu.Items.Add(hide);
        var reminder=MenuEntry(OfflineFont.Native("提醒备份 · 在线网卡超过 7 天无快照","Remind me about missing backups after 7 days"),delegate {
            try{
                StudioSettings.SetList("BackupReminder",new[]{backupReminder?"off":"weekly"},false);
                backupReminder=!backupReminder;reminderChecked=DateTime.MinValue;
                ScheduleDesktopRefresh(true);
            }catch(Exception ex){Status("未保存提醒偏好。"+ex.GetBaseException().Message,true);}
        });
        reminder.Checked=backupReminder;trayMenu.Items.Add(reminder);
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("刷新方案和提醒","Refresh profiles and notifications"),()=>ScheduleDesktopRefresh(true)));
        trayMenu.Items.Add(MenuEntry(OfflineFont.Native("退出","Exit"),()=>{ShowMain();if(!Closed && !centerOpen)Window.Close();}));
    }
    private void Alert(string message,Action click)
    {
        if(Closed || tray==null)return;
        balloonAction=click;
        tray.ShowBalloonTip(5500,OfflineFont.Native("网管","HeiWANGGUAN"),
            OfflineFont.Native(message,"A network event needs review. Open HeiWANGGUAN for details."),Forms.ToolTipIcon.Info);
    }
    private void RetryInitialCapture()
    {
        if(Closed || initialRetries>=3 || retryInitial.IsEnabled)return;
        retryInitial.Interval=TimeSpan.FromSeconds(new int[]{10,30,90}[initialRetries++]);
        retryInitial.Start();
    }
    private void ScheduleDesktopRefresh(bool records)
    {
        if(desktopDebounce==null || Closed)return;
        reloadRecords|=records;
        desktopQueued=true;
        ResumeDesktopRefresh();
    }
    private void ResumeDesktopRefresh()
    {
        if(Closed || !desktopQueued || desktopBusy || desktopDebounce==null || desktopDebounce.IsEnabled ||
           appDialogOpen || adminPending || busy || pending!=null || centerOpen || OperationGate.IsBusy)return;
        desktopDebounce.Start();
    }
    private static CenterReply DesktopQuery(CenterRequest request)
    {
        using(var api=new CenterTransport()){
            var response=api.Send(request,null);response.Check(request);return response;
        }
    }
    private bool baselineWarning;
    private async void RefreshDesktop(object sender,EventArgs e)
    {
        desktopDebounce.Stop();
        if(Closed || desktopBusy)return;
        if(appDialogOpen || adminPending || busy || pending!=null || centerOpen || OperationGate.IsBusy){desktopQueued=true;return;}
        desktopBusy=true;desktopQueued=false;
        try{
            long generation=networkGeneration,previousCheck=checkNumber;
            var ids=new Dictionary<int,string>();
            foreach(var a in inventory){int index;if(Int32.TryParse(a.Index,out index))ids[index]=a.Id.ToString("N");}
            try{
                var rows=inventory.ToArray();
                if(currentPath==null || System.Diagnostics.Stopwatch.GetTimestamp()-pathReadAt>System.Diagnostics.Stopwatch.Frequency*2L){
                    var path=await Task.Run(()=>SystemPathView.Read(rows,false));
                    if(Closed || generation!=networkGeneration)return;
                    if(checking==null && previousCheck==checkNumber)ApplyPath(path);
                }
                bool differs=await Task.Run(()=>ExitRow.Diverged(ExitRow.Baseline(),ids));
                if(Closed || generation!=networkGeneration)return;
                if(differs && !baselineWarning)Alert("出口与已保存的基准不同。点击比较默认路由和分流路径。",()=>FromTray("Paths",Selected));
                baselineWarning=differs;
            }catch(Exception error){if(Closed || generation!=networkGeneration || previousCheck!=checkNumber || checking!=null)return;currentPath=null;connection=null;homeExit="未核实";homeRoutes="请在出口分析中重新核对。";checkFailure=homeRoutes;UpdateOverview();System.Diagnostics.Debug.WriteLine(error.GetType().Name);}

            var folder=AppStorage.Data;
            bool tracking=Directory.Exists(Path.Combine(folder,"route-plans"));
            bool checkBackups=backupReminder && reminderChecked.Date!=DateTime.Today;
            if(reloadRecords || tracking || checkBackups){
                reloadRecords=false;
                var prior=pendingRoutes;
                int lastCount=unfinished;
                if(checkBackups || tracking || Directory.Exists(Path.Combine(folder,"network-groups")) || Directory.Exists(Path.Combine(folder,"network-profiles")) || Directory.Exists(Path.Combine(folder,"config-changes"))){
                    var query=new CenterRequest("Read","Overview");
                    if(checkBackups)query.Fields["BackupReminder"]="yes";
                    var reply=await Task.Run(()=>DesktopQuery(query));
                    if(Closed || generation!=networkGeneration){reloadRecords=true;return;}
                    groups=reply.Items.Where(x=>x.Extra("Kind")=="Bundle").ToArray();
                shortcuts=reply.Items.Except(groups).ToArray();Int32.TryParse(reply.Fields[reply.Fields.ContainsKey("Review")?"Review":"Pending"],out unfinished);
                    pendingRoutes=reply.Fields["Follow"].Split(',').Where(x=>x!="").Select(Guid.Parse).ToArray();
                    if(checkBackups && backupReminder && reply.Fields.ContainsKey("Recent")){
                        var protectedIds=new HashSet<string>(reply.Fields["Recent"].Split(','),StringComparer.OrdinalIgnoreCase);
                        var due=inventory.FirstOrDefault(a=>a.Online && a.Supports(Operation.Configure) && !protectedIds.Contains(a.Id.ToString("D")));
                        reminderChecked=DateTime.Now;
                        if(due!=null && unfinished==0 && !baselineWarning && !centerOpen && !busy)
                            Alert("有在线网卡近 7 天没有可核实的快照。点击查看备份范围。",()=>FromTray("Snapshots",due));
                    }
                }else{groups=shortcuts=new CenterItem[0];pendingRoutes=new Guid[0];unfinished=0;}
                if(unfinished>0 && unfinished!=lastCount){
                    Alert("有 "+unfinished+" 份配置记录需要复核。点击检查原值与现状。",()=>FromTray("RecoveryGuide",null));
                    if(!busy && !centerOpen) Status("有 "+unfinished+" 份改动待核实，请在配置中心的「备份与还原」中查看。",true);
                }else{
                    var changed=inventory.FirstOrDefault(x=>pendingRoutes.Contains(x.Id) && !prior.Contains(x.Id));
                    if(changed!=null)Alert("网关或跟随路由有变化，点击查看。",()=>FromTray("Tracking",changed));
                }
            }
            var current=await Task.Run(()=>LocalSignals.Networks(shortcuts));
            if(Closed || generation!=networkGeneration)return;
            foreach(var entry in current){
                if(connectedWifi.ContainsKey(entry.Key) && connectedWifi[entry.Key].Signature==entry.Value.Signature)continue;
                var card=inventory.FirstOrDefault(x=>x.Id==entry.Key);
                var match=shortcuts.Where(x=>entry.Value.Matches(x) && CenterForm.BindingMatches(x,card)).OrderByDescending(x=>x.Extra("Favorite")=="yes").ThenBy(CenterForm.Priority).FirstOrDefault();
                if(card!=null && match!=null && unfinished==0){
                    Alert("当前 Wi-Fi 有匹配的配置方案，点击预览。不会自动切换。",()=>FromTray("Address",card,match));break;
                }
            }
            connectedWifi=current;
            UpdateOverview();UpdateQuickAccess();
            bool missing=inventory.Any(x=>x.Online && x.Supports(Operation.Configure) && !initialConfirmed.Contains(x.Id));
            if(missing && !busy && !centerOpen && !OperationGate.IsBusy){
                startupStatus="正在核对初始快照…";
                var result=await Task.Run(()=>DesktopQuery(new CenterRequest("Save","InitialSet")));
                string confirmed;
                if(result.Fields.TryGetValue("Confirmed",out confirmed))foreach(string text in confirmed.Split(',')){
                    Guid id;if(Guid.TryParse(text,out id))initialConfirmed.Add(id);
                }
                if(result.Fields["Failed"]!="0")RetryInitialCapture();
                else {retryInitial.Stop();initialRetries=0;}
                startupStatus=result.Fields["Failed"]=="0" && result.Fields["Skipped"]=="0"?"已核对在线网卡初始快照":result.Info;
            }else if(initialConfirmed.Count==0)startupStatus="等待网卡连接";
        }catch(Exception ex){
            startupStatus="后台核对未完成，可手动刷新。";RetryInitialCapture();
            if(!Closed && !busy && !centerOpen)Status(startupStatus+" "+ex.GetBaseException().Message,true);
        }finally{desktopBusy=false;if(desktopQueued && !Closed)ScheduleDesktopRefresh(false);}
    }
#endif
}
