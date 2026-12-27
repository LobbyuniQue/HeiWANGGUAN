using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
[assembly:DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly:System.Reflection.AssemblyTitle("网管 · 安装与免安装")]
[assembly:System.Reflection.AssemblyProduct("网管 · HeiWANGGUAN")]
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
internal static partial class PackageContent
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiOpenDatabase(string path,IntPtr mode,out int db);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiDatabaseOpenView(int db,string sql,out int view);
    [DllImport("msi.dll")] static extern int MsiViewExecute(int view,int row);
    [DllImport("msi.dll")] static extern int MsiViewFetch(int view,out int row);
    [DllImport("msi.dll")] static extern int MsiRecordReadStream(int row,int field,byte[] bytes,ref int len);
    [DllImport("msi.dll")] static extern int MsiCloseHandle(int handle);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiInstallProduct(string package,string properties);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiQueryProductState(string product);
    [DllImport("msi.dll")] static extern int MsiSetInternalUI(int level,IntPtr owner);
    internal const string App="HeiWANGGUAN.exe";
    internal static bool Installed {get{return MsiQueryProductState(Payload.Product)==5;}}
    internal static bool IsAdmin {
        get{using(var id=WindowsIdentity.GetCurrent())return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);}
    }
    private static void Check(int code){if(code!=0)throw new InvalidDataException("无法读取安装数据，Windows Installer 错误 "+code+"。");}
    private static void Verify(string file,string hash){
        using(var stream=File.OpenRead(file))
        using(var sha=SHA256.Create())if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=hash)
            throw new InvalidDataException("文件完整性检查未通过，请重新下载。");
    }
    private static bool OrdinaryDirectory(DirectoryInfo parent)
    {
        if(!parent.Exists||parent.FullName.StartsWith(@"\\",StringComparison.Ordinal))return false;
        if(new DriveInfo(parent.Root.FullName).DriveType==DriveType.Network)return false;
        for(var p=parent;p!=null;p=p.Parent)
            if((p.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    private static string StageName(string folder,string name)
    {
        if(String.IsNullOrEmpty(folder)||!Path.IsPathRooted(folder))return null;
        string directory=Path.Combine(folder,name);
        // Framework applications on systems without long-path support still have
        // both a directory and a file limit. Validate before creating anything.
        if(directory.Length>=248||Path.Combine(directory,"Application.msi").Length>=260)return null;
        if(!OrdinaryDirectory(new DirectoryInfo(folder)))return null;
        return directory;
    }
    private static string Stage(bool install)
    {
        string name="HWG-"+Guid.NewGuid().ToString("N");
        string directory=null;
        if(install){
            directory=StageName(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Temp"),name);
        }else{
            try{directory=StageName(Path.GetTempPath(),name);}
            catch(PathTooLongException){/* Try this user's standard local profile. */}
            if(directory==null)directory=StageName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),name);
        }
        if(directory==null)throw new IOException("未找到长度合适的本地暂存目录。请检查本机临时目录及用户目录。");
        if(Directory.Exists(directory))throw new IOException("临时目录冲突。");
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        using(var id=WindowsIdentity.GetCurrent()){
            // The elevated MSI source is for administrators and the installer service.
            // Portable extraction needs the initiating user's access as well.
            if(install)acl.SetOwner(new SecurityIdentifier("S-1-5-32-544"));
            string[] owners=install?new[]{"S-1-5-18","S-1-5-32-544"}:new[]{id.User.Value,"S-1-5-18","S-1-5-32-544"};
            foreach(string sid in owners)
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        }
        Directory.CreateDirectory(directory,acl);
        if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new IOException("安装暂存目录无效。");
        return directory;
    }
    internal static void WriteInstaller(string path)
    {
        using(var source=typeof(PackageContent).Assembly.GetManifestResourceStream("Application.msi"))
        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            if(source==null)throw new InvalidDataException("缺少内置安装程序。");
            source.CopyTo(output);output.Flush(true);
        }
        Verify(path,Payload.PackageHash);
    }
    private static void Cleanup(string directory)
    {
        try{
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)return;
            foreach(string name in new[]{"Application.msi","wnt.cab","ToolFile"})File.Delete(Path.Combine(directory,name));
            Directory.Delete(directory,false);
        }catch(IOException){Debug.WriteLine("Setup staging file still open");}
        catch(UnauthorizedAccessException){Debug.WriteLine("Setup staging access denied");}
    }
    private static void Expand(string folder)
    {
        int db,view=0,row=0;
        string file=Path.Combine(folder,"Application.msi");
        WriteInstaller(file);
        Check(MsiOpenDatabase(file,IntPtr.Zero,out db));
        try{
            Check(MsiDatabaseOpenView(db,"SELECT \u0060Data\u0060 FROM \u0060_Streams\u0060 WHERE \u0060Name\u0060='wnt.cab'",out view));
            Check(MsiViewExecute(view,0));Check(MsiViewFetch(view,out row));
            using(var cab=new FileStream(Path.Combine(folder,"wnt.cab"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                byte[] buf=new byte[65536];
                while(true){int n=buf.Length;Check(MsiRecordReadStream(row,1,buf,ref n));if(n==0)break;cab.Write(buf,0,n);}
            }
        }finally{if(row!=0)MsiCloseHandle(row);if(view!=0)MsiCloseHandle(view);MsiCloseHandle(db);}
        var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"expand.exe"),"wnt.cab ToolFile"){
            WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        using(var expand=Process.Start(psi)){
            if(!expand.WaitForExit(60000)||expand.ExitCode!=0)throw new IOException("解压内置程序失败。");
        }
        Verify(Path.Combine(folder,"ToolFile"),Payload.ApplicationHash);
    }
    internal static string Extract(string selected)
    {
        var parent=new DirectoryInfo(Path.GetFullPath(selected));
        if(!OrdinaryDirectory(parent))throw new IOException("请选择已存在、未设置目录链接的本地文件夹。");
        string dest=Path.Combine(parent.FullName,App);
        if(dest.Length>=260)throw new PathTooLongException("文件夹路径太长，请选择更短的本地目录。");
        if(File.Exists(dest)){
            if((File.GetAttributes(dest)&FileAttributes.ReparsePoint)!=0)throw new IOException("目标文件是重解析点，未覆盖。");
            try{Verify(dest,Payload.ApplicationHash);return dest;}catch(InvalidDataException){throw new IOException("该目录已有其他版本。请选择空文件夹，原文件已保留。");}
        }
        string temp=Stage(false);
        try{
            Expand(temp);
            string partial=Path.Combine(parent.FullName,Guid.NewGuid().ToString("N").Substring(0,9)+".t");
            bool created=false;
            try{
                using(var input=File.OpenRead(Path.Combine(temp,"ToolFile")))
                using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    created=true;input.CopyTo(output);output.Flush(true);
                }
                Verify(partial,Payload.ApplicationHash);
                File.Move(partial,dest);created=false;
            }finally{if(created)File.Delete(partial);}
            return dest;
        }finally{Cleanup(temp);}
    }
    internal static bool InUse()
    {
        using(var self=Process.GetCurrentProcess()){
            foreach(var app in new[]{App,LegacyInstall.Binary})
                foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app)))using(p){if(p.Id!=self.Id)return true;}
        }
        try{
            Mutex pending;
            using(var identity=WindowsIdentity.GetCurrent()){
                if(Mutex.TryOpenExisting(@"Global\WNT-Desktop-"+identity.User.Value,out pending)){pending.Dispose();return true;}
            }
            if(Mutex.TryOpenExisting(@"Global\WindowsNetworkReset-7A801BAE-1F68-4E5A-84EE-3122175A81C1",out pending)){
                using(pending){
                    try{if(!pending.WaitOne(0))return true;}
                    catch(AbandonedMutexException){}
                    pending.ReleaseMutex();
                }
            }
        }catch(UnauthorizedAccessException){return true;}
        return false;
    }
    internal static void VerifyInstalled()
    {
        string destination=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"HeiWANGGUAN",App);
        if(!Installed || !File.Exists(destination))throw new IOException("安装已返回，但未能核对程序位置。请检查安装记录或选择修复。");
        Verify(destination,Payload.ApplicationHash);
        if(Related(LegacyInstall.Family)!="")throw new IOException("仍检测到旧版安装，请在 Windows 设置中核对。");
    }
}

internal sealed class InstallerWindow
{
    internal readonly Window Window;
    readonly Button install,extract,close;
    readonly TextBlock status;
    bool busy;
    string inspected="";
    readonly ResourceDictionary original=new ResourceDictionary();
    void UpdateColors(bool contrast)
    {
        foreach(string key in original.Keys){
            Brush brush;
            switch(key){
                case "Paper":case "Page":case "Hover":case "Tint":brush=SystemColors.WindowBrush;break;
                case "Mark":brush=SystemColors.HighlightBrush;break;
                case "OnMark":brush=SystemColors.HighlightTextBrush;break;
                default:brush=SystemColors.WindowTextBrush;break;
            }
            var selected=contrast?brush:(Brush)original[key];
            if(Window.Resources[key]!=selected)Window.Resources[key]=selected;
        }
    }
    void PreferenceChanged(object sender,Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if(!Window.Dispatcher.HasShutdownStarted)
            Window.Dispatcher.BeginInvoke(new Action(()=>UpdateColors(SystemParameters.HighContrast)));
    }
    internal InstallerWindow()
    {
        using(var stream=typeof(InstallerWindow).Assembly.GetManifestResourceStream("Setup.xaml"))
            Window=(Window)XamlReader.Load(stream);
        OfflineFont.Apply(Window,"Setup");
        foreach(object key in Window.Resources.Keys)
            if(key is string && Window.Resources[key] is Brush)original.Add(key,Window.Resources[key]);
        UpdateColors(SystemParameters.HighContrast);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged+=PreferenceChanged;
        Window.Closed+=delegate{Microsoft.Win32.SystemEvents.UserPreferenceChanged-=PreferenceChanged;};
        ((TextBlock)Window.FindName("ReleaseLabel")).Text="x64  ·  "+ReleaseIdentity.Label;
        Window.Width=Math.Min(Window.Width,SystemParameters.WorkArea.Width);
        Window.Height=Math.Min(Window.Height,SystemParameters.WorkArea.Height);
        install=(Button)Window.FindName("Install");extract=(Button)Window.FindName("Extract");close=(Button)Window.FindName("Close");
        status=(TextBlock)Window.FindName("Status");
        close.Click+=delegate{Window.Close();};
        ((Button)Window.FindName("Info")).Click+=delegate{if(!busy)ProductInfo.Create(Window).ShowDialog();};
        Window.PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Escape && !busy){e.Handled=true;Window.Close();}
        };
        Window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
        install.Click+=delegate{Start(true);};
        extract.Click+=delegate{Start(false);};
        Refresh();
        string problem=RuntimeSupport.Problem();
        if(problem!=""){install.IsEnabled=false;Result(problem,true);}
    }
    void Refresh()
    {
        try{
            var old=PackageContent.Inspect();
            inspected=old==null?"":old.Product;
            string caption=old!=null?"安装并接替旧版":PackageContent.Installed?"修复或重新安装":"安装到此电脑";
            ((TextBlock)Window.FindName("InstallTitle")).Text=caption;
            System.Windows.Automation.AutomationProperties.SetName(install,caption);
            ((TextBlock)Window.FindName("InstallNote")).Text=old!=null?
                "已核对 Windows 网络工具 "+old.Version+"。替换程序，保留原版用户资料。":
                PackageContent.Installed?"重新部署程序并保留本机的方案、备份和设置。":
                "安装到 Program Files，创建开始菜单入口。需要管理员授权。";
            install.IsEnabled=!busy;
        }catch(Exception e){
            inspected=null;install.IsEnabled=false;Result("无法接替安装。"+e.GetBaseException().Message,true);
        }
    }
    void Result(string message,bool failed)
    {
        status.Text=message;status.ToolTip=message;
        status.SetResourceReference(TextBlock.ForegroundProperty,failed?"Error":"Accent");
    }
    int RunInstallation(string consent)
    {
        if(PackageContent.IsAdmin)return PackageContent.Install(consent);
        var info=new ProcessStartInfo(typeof(InstallerWindow).Assembly.Location,PackageContent.InstallArgs(consent)){
            Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory};
        using(var process=Process.Start(info)){process.WaitForExit();return process.ExitCode;}
    }
    async void Start(bool deploy)
    {
        if(busy)return;
        string problem=RuntimeSupport.Problem();
        if(deploy && problem!=""){Result(problem,true);return;}
        string dir=null,consent=inspected;
        if(deploy){
            LegacyInstall old;
            try{old=PackageContent.Inspect();}
            catch(Exception e){Result(e.GetBaseException().Message,true);return;}
            if(!LegacyInstall.Approved(old,consent)){Refresh();Result("安装信息已经变化，请确认最新版本。",true);return;}
            if(old!=null && OfflineFont.Show(Window,
                "将用网管替换这台电脑上的 Windows 网络工具 "+old.Version+" 和开始菜单入口。\n\n"+
                "原用户资料保留。各账户首次打开网管时会复制并核对自己的方案和恢复记录。旧版规则将全部暂停，需要重新授权。\n\n继续安装并接替吗？",
                "确认接替旧版",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){
                Result("已取消接替，原程序保持不变。",false);return;
            }
            if(PackageContent.InUse()){Result("请先等待网络任务完成，并退出正在运行的网络工具（含托盘）。",true);return;}
        }else using(var browser=new Forms.FolderBrowserDialog{Description=OfflineFont.Native("选择解压目录，将只写入 HeiWANGGUAN.exe","Select a folder for HeiWANGGUAN.exe"),ShowNewFolderButton=true}){
            if(browser.ShowDialog()!=Forms.DialogResult.OK)return;
            dir=browser.SelectedPath;
        }
        busy=true;install.IsEnabled=extract.IsEnabled=close.IsEnabled=false;
        Result(deploy?"正在验证并安装…":"正在验证并解压…",false);
        try{
            if(deploy){
                int rc=await Task.Run(()=>RunInstallation(consent));
                if(rc==0||rc==3010){
                    if(rc==0)PackageContent.VerifyInstalled();
                    Result(rc==0?"安装完成，可从开始菜单打开「网管」。":"安装完成，请在方便时重启电脑。",false);
                    Refresh();
                }else Result(rc==1602?"已取消安装。":rc==1638?"版本或接替授权有变化，请重新核对。":rc==1618?"程序仍在使用中，请退出后重试。":"未能完成安装，系统错误 "+rc+"。",true);
            }else{
                var output=await Task.Run(()=>PackageContent.Extract(dir));
                Result("已解压至 "+output+(problem==""?"":"。"+problem),problem!="");
            }
        }catch(System.ComponentModel.Win32Exception e){Result(e.NativeErrorCode==1223?"已取消授权。":e.Message,true);}
        catch(Exception e){Result(e.GetBaseException().Message,true);}
        finally{busy=false;install.IsEnabled=problem=="" && inspected!=null;extract.IsEnabled=close.IsEnabled=true;}
    }
    [STAThread]
    static int Main(string[] args)
    {
        try{
            if(args.Length>0 && args[0]=="/install")return PackageContent.RequestInstall(args);
            if(args.Length==2 && args[0]=="/extract"){PackageContent.Extract(args[1]);return 0;}
            if(args.Length!=0)return 87;
            var app=new Application();
            return app.Run(new InstallerWindow().Window);
        }catch(Exception e){
            if(args.Length==0)OfflineFont.Show(e.GetBaseException().Message,"网管 · HeiWANGGUAN");
            return 1;
        }
    }
}
