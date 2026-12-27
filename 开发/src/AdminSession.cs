using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// A review is not an authorization to write. The new process accepts only a typed
// preview or a UI destination. It re-reads state and requires its own confirmation.
internal sealed class AdminDraft
{
    public string Page="",Device="",Action="",Reference="";
    public string[] Targets=new string[0];
    public bool All;
    public int? Metric;
    public CenterRequest Preview;
    private const int Limit=256*1024;
    internal static bool Elevated {
        get {using(var identity=WindowsIdentity.GetCurrent())return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);}
    }
    internal void Validate()
    {
        Guid id;
        if(Reference==null || Reference!="" && Action!="Configure" && Action!="RestoreMetric" || Page==null || Device==null || Action==null || Targets==null || Targets.Length>1024 ||
            Device!="" && !Guid.TryParseExact(Device,"D",out id))throw new InvalidDataException("复核目标无效。");
        if(Preview!=null){
            if(Action!="" || All || Metric.HasValue || Targets.Length!=0 || Preview.Mode!="Preview" ||
                Preview.Stamp!="" || Preview.Fields==null || Preview.Steps==null || Preview.Steps.Length>24 ||
                !new[]{"Address","Route","Routes","Stack","Device","Driver","AdapterOptions","Wifi","Proxy","History","GroupUndo",
                    "Bundle","Domain","Port","Doh","DohTemplate","Dot","Firewall","Sharing","Binding","DnsCache","Retention",
                    "Recovery","Follow","OldDevice"}.Contains(Preview.Kind) ||
                Preview.Kind!="Bundle" && Preview.Steps.Length!=0 ||
                Preview.Steps.Any(s=>s==null || s.Mode!="Preview" || s.Stamp!="" || s.Steps==null || s.Steps.Length!=0 || s.Fields==null ||
                    !new[]{"Address","Route","Routes","Stack","Driver","Proxy","Binding","Domain"}.Contains(s.Kind)))
                throw new InvalidDataException("只允许重新预览有效的配置草稿。");
            Preview.Validate();
        }
        if(Action!=""){
            Operation op;
            if(!Enum.TryParse(Action,false,out op) || op.ToString()!=Action || (!AdapterActions.Changes(op) && ResetOptions.Index(op)<0) ||
                Page!="" || Preview!=null || Targets.Any(v=>!Guid.TryParseExact(v,"D",out id)) ||
                Targets.Distinct().Count()!=Targets.Length || (AdapterActions.Changes(op)?Targets.Length<1:Targets.Length!=0 || All))
                throw new InvalidDataException("管理员操作范围不正确。");
            AdapterActions.ValidateMetric(op,Metric);
            if(AdapterActions.Changes(op) && (All?Device!="":Targets.Length!=1 || Targets[0]!=Device))
                throw new InvalidDataException("网卡选择与复核范围不符。");
            if(op==Operation.Configure || op==Operation.RestoreMetric){
                if(All)throw new InvalidDataException("此操作只能指定一张网卡。");
                if(op==Operation.Configure)ProtocolOption.ValidateRequest(Reference);
                else if(!System.Text.RegularExpressions.Regex.IsMatch(Reference,@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}@[0-9a-fA-F]{64}\z"))
                    throw new InvalidDataException("无效的跃点备份引用。");
            }
        }else if(Metric.HasValue || Targets.Length!=0 || All)throw new InvalidDataException("不能传递未指定操作的参数。");
        if(Page!="" && !CenterForm.KnownPage(Page) || Preview!=null && Page=="")throw new InvalidDataException("未知复核页面。");
    }
    // A disabled interface can be present in PnP without appearing in the normal inventory.
    internal bool EnablingDevice()
    {
        string control,value;
        return Page=="Device" && Device!="" && Preview!=null && Preview.Kind=="Device" && Preview.Id==Device &&
            Preview.Fields.TryGetValue("Control",out control) && control=="Power" &&
            Preview.Fields.TryGetValue("Value",out value) && value=="on";
    }
    private static string MapName(Guid token){return @"Local\HeiWANGGUAN-Review-"+token.ToString("N");}
    private static byte[] Purpose(Guid token,int pid){return Encoding.ASCII.GetBytes(MapName(token)+"/"+pid);}
    internal MemoryMappedFile Share(Guid token,int pid)
    {
        Validate();
        byte[] plain=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
        if(plain.Length>Limit-2048)throw new InvalidOperationException("草稿过大，请分批预览。");
        byte[] data=ProtectedData.Protect(plain,Purpose(token,pid),DataProtectionScope.CurrentUser);
        Array.Clear(plain,0,plain.Length);
        var rights=new MemoryMappedFileSecurity();rights.SetAccessRuleProtection(true,false);
        using(var user=WindowsIdentity.GetCurrent())rights.AddAccessRule(new AccessRule<MemoryMappedFileRights>(user.User,MemoryMappedFileRights.FullControl,AccessControlType.Allow));
        var map=MemoryMappedFile.CreateNew(MapName(token),Limit,MemoryMappedFileAccess.ReadWrite,MemoryMappedFileOptions.None,rights,HandleInheritability.None);
        try{
            using(var writer=map.CreateViewAccessor(0,Limit,MemoryMappedFileAccess.Write)){
                writer.Write(0,data.Length);writer.WriteArray(4,data,0,data.Length);
            }
            return map;
        }catch{map.Dispose();throw;}
    }
    internal static AdminDraft Read(Guid token,int pid)
    {
        using(var map=MemoryMappedFile.OpenExisting(MapName(token),MemoryMappedFileRights.Read))
        using(var reader=map.CreateViewAccessor(0,Limit,MemoryMappedFileAccess.Read)){
            int length=reader.ReadInt32(0);
            if(length<=0 || length>Limit-4)throw new InvalidDataException("复核草稿不完整。");
            var data=new byte[length];
            if(reader.ReadArray(4,data,0,length)!=length)throw new EndOfStreamException();
            var plain=ProtectedData.Unprotect(data,Purpose(token,pid),DataProtectionScope.CurrentUser);
            try{
                var value=new JavaScriptSerializer{MaxJsonLength=Limit,RecursionLimit=12}.Deserialize<AdminDraft>(new UTF8Encoding(false,true).GetString(plain));
                if(value==null)throw new InvalidDataException();
                value.Validate();return value;
            }finally{Array.Clear(plain,0,plain.Length);}
        }
    }
#if !NETWORK_DEMO
    internal static AdminDraft Receive(string[] args,out Process parent)
    {
        int pid;Guid token;
        if(args.Length!=3 || args[0]!="/review" || !Elevated || !Int32.TryParse(args[1],out pid) || pid<=0 ||
           !Guid.TryParseExact(args[2],"N",out token))throw new InvalidOperationException("管理员复核入口仅供同一程序请求。");
        parent=Process.GetProcessById(pid);
        if(parent.HasExited || !String.Equals(parent.MainModule.FileName,typeof(AdminDraft).Assembly.Location,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请从原网络工具窗口重新打开。");
        try{return Read(token,pid);}
        catch(UnauthorizedAccessException){throw new InvalidOperationException("请使用原 Windows 账户授权。不同用户的配置与备份相互隔离。");}
        catch(CryptographicException){throw new InvalidOperationException("无法以当前 Windows 用户读取复核草稿。请使用原账户授权。");}
    }
    internal async Task Launch()
    {
        var token=Guid.NewGuid();
        string path=typeof(AdminDraft).Assembly.Location;
        using(var process=Process.GetCurrentProcess())
        using(var map=Share(token,process.Id)){
            var start=new ProcessStartInfo(path,"/review "+process.Id+" "+token.ToString("N")){
                UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(path)};
            using(var child=Process.Start(start)){
                if(child==null)throw new InvalidOperationException("未取得管理员复核进程。");
                await Task.Run(()=>child.WaitForExit());
                if(child.ExitCode!=0)throw new InvalidOperationException("管理员窗口未正常完成。请核对本地记录。");
            }
        }
    }
#endif
}
internal sealed partial class CenterForm
{
    internal static bool KnownPage(string name){return kinds.Contains(name);}
    internal Action<AdminDraft> Elevate {get;set;}
    private bool NeedsAdmin {get{return !demo && Elevate!=null && !AdminDraft.Elevated;}}
    private bool HandoffPreview()
    {
        if(!NeedsAdmin || review.Mode!="Preview" || review.Kind=="Retention")return false;
        var draft=new AdminDraft{Page=Kind,Device=Selected==null || Global && Kind!="Dns"?"":Selected.Id.ToString("D"),Preview=review};
        try{draft.Validate();}catch(Exception ex){Note(ex.Message,true);return true;}
        EndSheet();plan=null;review=null;
        Elevate(draft);
        return true;
    }
    internal void OnAdminReturn(string message,bool error,bool cancelled)
    {
        if(closing)return;
        if(!cancelled){InvalidateViews();Changed=true;LocalListsChanged=true;}
        Note(message,error);
    }
    internal async Task<bool> LocateDisabled(AdminDraft draft)
    {
        if(Kind!="Device" || busy || confirmOpen || closing || !draft.EnablingDevice())return false;
        Current=Send(new CenterRequest("Read","Disabled"){OnVisit=true});
        await Current;
        if(Kind!="Device" || busy || confirmOpen || closing || !attached)return false;
        var device=adapters.SingleOrDefault(a=>a.Id.ToString("D")==draft.Device && a.State=="Disabled" &&
            a.Name==draft.Preview.Name && a.Description==draft.Preview.Model);
        if(device==null)return false;
        target.SelectedItem=device;
        return Selected==device;
    }
    internal void Recheck(CenterRequest request)
    {
        if(request.Mode!="Preview" || busy || confirmOpen)throw new InvalidOperationException("请等待页面读取完成再预览。");
        decisionSeconds=request.Seconds;checkTarget=request.CheckTarget??"";
        if(inputs.ContainsKey("_Seconds"))Set("_Seconds",decisionSeconds.ToString());
        if(inputs.ContainsKey("_CheckHost"))Set("_CheckHost",checkTarget);
        Current=Send(request);
    }
}
internal sealed partial class NetworkForm
{
    private bool adminPending=false;
    private void InitAccess()
    {
        var btn=C<Button>("Access");
        btn.Visibility=demo?Visibility.Collapsed:Visibility.Visible;
        if(demo)return;
        bool admin=AdminDraft.Elevated;
        btn.Content=admin?"管理员":"普通权限";
        btn.ToolTip=admin?"本窗口具有管理员权限。":"只读检查无需提权。点击后可在同一 EXE 的管理员窗口复核受限设置。";
        btn.IsEnabled=!admin;
        btn.Click+=delegate{if(!busy && pending==null && !showingReport)OpenAdmin(new AdminDraft{Device=Selected==null?"":Selected.Id.ToString("D")});};
        Window.Title+=admin?OfflineFont.Native(" · 管理员"," - Administrator"):OfflineFont.Native(" · 普通权限"," - Standard user");
    }
    private bool RequestReview(Operation job,Adapter[] targets,int? metric,string reference="")
    {
        if(demo || AdminDraft.Elevated)return false;
        OpenAdmin(new AdminDraft{Action=job.ToString(),Reference=reference,All=targets!=null && AllCards,
            Device=targets!=null && !AllCards?targets[0].Id.ToString("D"):"",
            Targets=targets==null?new string[0]:targets.Select(x=>x.Id.ToString("D")).ToArray(),Metric=metric});
        return true;
    }
    private bool RestoreReviewSelection(Operation job,string reference)
    {
        if(job==Operation.RestoreMetric){
            var choices=C<ComboBox>("BackupChoice");
            choices.SelectedItem=choices.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>String.Equals((string)x.Tag,reference,StringComparison.Ordinal));
            return choices.SelectedIndex>=0 && Choice(choices)==reference;
        }
        var parts=reference.Split('|');
        var list=C<ComboBox>("ProtocolChoice");
        var item=list.Items.OfType<ProtocolOption>().FirstOrDefault(x=>x.Key==parts[0] && x.Stamp==parts[1] && String.IsNullOrEmpty(x.Error));
        if(item==null)return false;
        list.SelectedItem=item;
        C<CheckBox>("ProtocolSwitch").IsChecked=item.Forward?parts[2]=="Enabled":parts[2]=="auto";
        if(!item.Forward && parts[2]!="auto")C<TextBox>("ProtocolInput").Text=parts[2];
        UpdateProtocol();
        if(ProtocolRequest()!=reference)return false;
        ReviewProtocol();
        return pending!=null && pending.Setting==reference;
    }
    private void OpenAdmin(AdminDraft draft)
    {
#if !NETWORK_DEMO
        if(demo || busy || Closed || adminPending || AdminDraft.Elevated)return;
        Current=RunAdmin(draft);
#endif
    }
#if !NETWORK_DEMO
    private async Task RunAdmin(AdminDraft draft)
    {
        adminPending=true;Window.IsEnabled=false;
        string message="管理员窗口已关闭，草稿已保留，请重新读取现状。";bool error=false,cancelled=false;
        try{await draft.Launch();}
        catch(Win32Exception ex){cancelled=ex.NativeErrorCode==1223;error=!cancelled;message=cancelled?"已取消授权，未发送写入请求。":ex.Message;}
        catch(Exception ex){error=true;message="无法完成复核。"+ex.GetBaseException().Message;}
        finally{
            adminPending=false;
            if(!Closed){
                Window.IsEnabled=true;Window.Activate();if(!cancelled)InvalidateInventory();
                if(activeCenter!=null)activeCenter.OnAdminReturn(message,error,cancelled);
                else{
                    if(!error && !cancelled && pending!=null)Dismiss(false);
                    if(!cancelled){QueueNetworkChange();ScheduleDesktopRefresh(true);}
                    Status(message,error);
                }
            }
        }
    }
    internal void BindReview(AdminDraft draft,Process parent)
    {
        var lifetime=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        lifetime.Tick+=delegate{if(parent.HasExited && !Closed)Window.Close();};
        Window.Closed+=delegate{lifetime.Stop();parent.Dispose();};
        lifetime.Start();
        EventHandler loaded=null;
        loaded=async delegate{
            Window.ContentRendered-=loaded;
            try{
                await Current;if(Closed || parent.HasExited)return;
                Adapter card=null;
                if(draft.Device!=""){
                    card=inventory.SingleOrDefault(x=>x.Id.ToString("D")==draft.Device);
                    if(card==null && !draft.EnablingDevice())throw new InvalidOperationException("原设备已离开，未接收草稿。");
                    if(card!=null)adapters.SelectedItem=card;
                }
                if(draft.Page!=""){
                    LaunchCenter(draft.Page,card,null,true);
                    var c=activeCenter;
                    if(c==null)throw new InvalidOperationException("无法加载配置页面。");
                    await c.Current;
                    if(Closed || activeCenter!=c || c.Kind!=draft.Page || parent.HasExited || draft.Preview==null)return;
                    if(draft.Device!="" && card==null){
                        if(!await c.LocateDisabled(draft))throw new InvalidOperationException("无法核实原网卡仍在场且已禁用，未执行。");
                        if(Closed || activeCenter!=c || parent.HasExited)return;
                    }
                    c.Recheck(draft.Preview);return;
                }
                if(draft.Action=="")return;
                var job=(Operation)Enum.Parse(typeof(Operation),draft.Action);
                if(ResetOptions.Index(job)>=0){
                    C<RadioButton>("Reset").IsChecked=true;modes.SelectedIndex=ResetOptions.Index(job);
                }else{
                    C<RadioButton>("Devices").IsChecked=true;
                    C<CheckBox>("ApplyAll").IsChecked=draft.All;SetDeviceDetails();
                    var actual=Targets(job).Select(x=>x.Id.ToString("D")).OrderBy(s=>s);
                    if(!actual.SequenceEqual(draft.Targets.OrderBy(s=>s)))throw new InvalidOperationException("在场网卡范围已变化，必须重新选择。");
                    if(draft.Metric.HasValue)C<TextBox>("ManualMetric").Text=draft.Metric.Value.ToString();
                    if(job==Operation.RestoreMetric || job==Operation.Configure){
                        Current=job==Operation.RestoreMetric?ChooseMetric(Selected):ChooseProtocol(Selected);
                        await Current;
                        if(Closed || parent.HasExited || pending==null || pending.Job!=job)return;
                        if(!RestoreReviewSelection(job,draft.Reference)){
                            Dismiss(false);Status("原配置或备份已变化，管理员未执行操作。请重新预览。",true);
                        }
                        return;
                    }
                }
                BeginReview(job);
            }catch(Exception e){if(!Closed)Status("复核中止。"+e.GetBaseException().Message,true);}
        };
        Window.ContentRendered+=loaded;
    }
#endif
}