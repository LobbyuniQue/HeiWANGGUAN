using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

// Never use installer credentials, an argument, a registry path or a network
// share for an account transfer. The previous application keeps its own copy.
internal sealed partial class LegacyImport
{
    private static string Previous {get{return Path.Combine(Path.GetDirectoryName(AppStorage.Home),"WNT","Data");}}
    private static bool Folder(string path)
    {
        FileAttributes flags;
        try{flags=File.GetAttributes(path);}
        catch(DirectoryNotFoundException){return false;}
        catch(FileNotFoundException){return false;}
        if((flags&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)
            throw new IOException("接替路径不是普通目录。请检查同名文件、链接和权限。");
        return true;
    }
    internal static bool NeedsTransfer()
    {
        if(Folder(AppStorage.Home) && Folder(AppStorage.Data))return false;
        return Folder(Path.GetDirectoryName(Previous)) && Folder(Previous);
    }
    private sealed class SourceEntry
    {
        internal string File,Folder,Branch,Id,Hash;
        internal bool Pending;
    }
    private static List<SourceEntry> Entries(CancellationToken stop)
    {
        var folder=Previous;
        var parent=Path.GetDirectoryName(folder);
        if(!Folder(parent) || !Folder(folder))throw new IOException("旧版数据已移动，请重新检查。");
        AppStorage.AssertPrivate(parent);AppStorage.AssertPrivate(folder);
        var result=new List<SourceEntry>();
        foreach(string file in Directory.GetFiles(folder)){
            stop.ThrowIfCancellationRequested();
            string name=Path.GetFileName(file);
            if(name!="rules.bin" && !Regex.IsMatch(name,@"\Apref-[a-zA-Z0-9_-]{1,43}\.bin\z"))continue;
            AppStorage.CheckNode(file);
            if(new FileInfo(file).Length>1100000)throw new InvalidDataException("旧版设置记录超过可读取范围。");
            result.Add(new SourceEntry{File=file,Id=Path.GetFileNameWithoutExtension(file),Hash=AppStorage.Digest(file)});
        }
        foreach(var branch in Main.Keys.Concat(new[]{""})){
            string dir=Path.Combine(folder,branch);
            if(!Folder(dir))continue;
            AppStorage.AssertPrivate(dir);
            foreach(var source in Directory.GetDirectories(dir)){
                stop.ThrowIfCancellationRequested();
                string id=Path.GetFileName(source);
                if(!Token.IsMatch(id))continue;
                AppStorage.AssertPrivate(source);
                foreach(var file in Directory.GetFiles(source))AppStorage.CheckNode(file);
                try{
                    result.Add(new SourceEntry{Folder=source,Branch=branch,Id=id,Hash=Signature(source,branch),
                        Pending=Verify(source,branch,id,true)});
                }catch(Exception ex){
                    if(!(ex is InvalidDataException || ex is CryptographicException || ex is IOException ||
                        ex is UnauthorizedAccessException || ex is ArgumentException || ex is KeyNotFoundException))throw;
                    throw new InvalidDataException("无法核对旧版记录 "+id+"。请使用原账户检查备份、权限或回执。",ex);
                }
            }
        }
        return result.OrderBy(x=>x.File??x.Folder,StringComparer.Ordinal).ToList();
    }
    private static string TransferSetting(SourceEntry entry,out int rules,out int pending)
    {
        rules=pending=0;
        var bytes=File.ReadAllBytes(entry.File);
        string text=new UTF8Encoding(false,true).GetString(ProtectedData.Unprotect(bytes,
            Encoding.UTF8.GetBytes("WNT/"+entry.Id),DataProtectionScope.CurrentUser));
        if(entry.Id!="rules")return text;
        var book=RuleBook.Parse(text,RuleBook.User);
        rules=book.Rules.Count;
        book.Paused=true;
        foreach(var r in book.Rules){
            r.Grant=r.Proof=r.Latest="";
            r.Paused=true;
            if(r.Busy){
                pending++;
                r.LastResult=NetworkRule.ReviewNeeded+"旧版执行记录未完成，请先核对回执。";
            }else{
                r.Origin=r.Scope=r.Proxy=r.Route=r.Hop=r.Stamp="";
                r.LastResult="已从旧版接替。请重新试算并逐条授权。";
            }
        }
        var output=new JavaScriptSerializer().Serialize(book);
        var verify=RuleBook.Parse(output,RuleBook.User,false);
        if(!verify.Paused || verify.Rules.Any(r=>!r.Paused || r.Granted || r.Grant!="" || r.Latest!="" || r.Proof!=""))
            throw new InvalidDataException("未能确认旧授权已清除。");
        return output;
    }
    private static void DiscardStage(string root,string folder)
    {
        if(folder!=root && !folder.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("暂存目录异常。");
        AppStorage.AssertPrivate(folder);
        foreach(string file in Directory.GetFiles(folder)){AppStorage.CheckNode(file);File.Delete(file);}
        foreach(string sub in Directory.GetDirectories(folder))DiscardStage(root,sub);
        Directory.Delete(folder,false);
    }
    internal static string Transfer(bool independent,CancellationToken stop)
    {
        bool review;
        return TransferCore(independent,stop,out review);
    }
    private static string TransferCore(bool independent,CancellationToken stop,out bool review)
    {
        review=false;
        if(!NeedsTransfer())return "";
        var home=AppStorage.CheckedRoot();
        if(home.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("仅支持在本地用户目录接替。");
        AppStorage.CreatePrivate(home);
        var set=independent?new List<SourceEntry>():Entries(stop);
        string stage=Path.Combine(home,"M"+Guid.NewGuid().ToString("N").Substring(0,7));
        if(Folder(stage))throw new IOException("临时目录已存在，请重试。");
        AppStorage.Ensure(stage);
        bool committed=false;
        try{
            int settings=0,records=0,rules=0,pending=0;
            foreach(var item in set){
                stop.ThrowIfCancellationRequested();
                if(item.File!=null){
                    int count,incomplete;
                    string value=TransferSetting(item,out count,out incomplete);
                    AppStorage.Save(stage,item.Id,value);
                    if(AppStorage.Load(stage,item.Id)!=value)throw new IOException("设置写入后核对失败。");
                    if(item.Id!="rules")settings++;
                    rules+=count;pending+=incomplete;
                }else{
                    CopyOne(item.Folder,item.Branch,item.Id,item.Hash,stage);
                    records++;
                    if(item.Pending)pending++;
                }
            }
            if(!independent){
                var after=Entries(stop);
                if(after.Count!=set.Count || set.Where((a,i)=>a.File!=after[i].File || a.Folder!=after[i].Folder ||
                    a.Hash!=after[i].Hash || a.Pending!=after[i].Pending).Any())
                    throw new IOException("旧版数据在接替期间发生了变化，请退出旧程序后重试。");
            }
            string summary=DateTime.Now.ToString("yyyy-MM-dd HH:mm")+"  ·  "+(independent?
                "已按选择使用独立资料。旧版数据保留在原处。":
                "从旧版接替了 "+records+" 份记录、"+settings+" 项偏好和 "+rules+" 条规则。"+
                (rules>0?"规则全部暂停，原授权不继承。":"")+(pending>0?"有 "+pending+" 项待人工复核。":"")+"原件保留在旧目录。");
            if(independent){
                AppStorage.Save(stage,"independent","1");
                if(AppStorage.Load(stage,"independent")!="1")throw new IOException("无法确认独立资料设置。");
            }
            AppStorage.Save(stage,"transfer",summary);
            if(AppStorage.Load(stage,"transfer")!=summary)throw new IOException("接替摘要读回不一致。");
            stop.ThrowIfCancellationRequested();
            AppStorage.AssertPrivate(home);AppStorage.AssertPrivate(stage);
            if(Folder(AppStorage.Data))throw new IOException("目标目录已创建，未覆盖本机数据。");
            // The rename publishes all records and the encrypted marker together.
            Directory.Move(stage,AppStorage.Data);
            committed=true;
            review=independent || rules>0 || pending>0;
            return summary;
        }finally{
            if(!committed && Directory.Exists(stage)){
                try{DiscardStage(stage,stage);}
                catch(IOException){System.Diagnostics.Debug.WriteLine("Incomplete transfer left in private staging.");}
                catch(UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine("Private staging cannot be removed.");}
            }
        }
    }
    private static Tuple<string,bool> WithWriterLock(bool independent,CancellationToken token)
    {
        using(var mutex=new Mutex(false,@"Global\WindowsNetworkReset-7A801BAE-1F68-4E5A-84EE-3122175A81C1")){
            try{if(!mutex.WaitOne(0))throw new IOException("网络任务仍在运行。请先完成操作，再重试。");}
            catch(AbandonedMutexException){ }
            try{
                bool review;
                string text=TransferCore(independent,token,out review);
                return Tuple.Create(text,review);
            }
            finally{mutex.ReleaseMutex();}
        }
    }
    internal static bool StartUpgrade()
    {
        if(!NeedsTransfer())return true;
        var view=new Window{Title=OfflineFont.Native("网管 · 接替旧版资料","HeiWANGGUAN - Import"),
            FontFamily=OfflineFont.Family,FontSize=14,UseLayoutRounding=true,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,ResizeMode=ResizeMode.NoResize,
            Width=Math.Min(550,SystemParameters.WorkArea.Width),SizeToContent=SizeToContent.Height,Background=SystemColors.WindowBrush};
        var body=new StackPanel{Margin=new Thickness(24,19,24,20)};
        view.Content=body;
        var title=new TextBlock{FontWeight=FontWeights.SemiBold,FontSize=20,Foreground=SystemColors.WindowTextBrush};
        var note=new TextBlock{TextWrapping=TextWrapping.Wrap,LineHeight=23,Margin=new Thickness(0,10,0,18),
            Foreground=SystemColors.WindowTextBrush};
        var progress=new ProgressBar{Height=4,Margin=new Thickness(0,0,0,16)};
        body.Children.Add(title);body.Children.Add(note);body.Children.Add(progress);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        body.Children.Add(actions);
        Func<string,Button> add=label=>{
            var button=new Button{Padding=new Thickness(13,5,13,5),Margin=new Thickness(6,5,0,0),Content=label,MinHeight=32};
            actions.Children.Add(button);return button;
        };
        var empty=add("使用独立资料…");var retry=add("重试");var exit=add("退出");
        CancellationTokenSource active=null;
        bool done=false,review=false;
        Action<bool> begin=async independent=>{
            if(active!=null)return;
            empty.Visibility=retry.Visibility=Visibility.Collapsed;
            title.Text=independent?"创建独立资料":"正在接替旧版资料";
            note.Text="只处理当前账户的方案、偏好和恢复记录。旧版原件会保留，自动化授权不继承。";
            progress.Visibility=Visibility.Visible;progress.IsIndeterminate=true;exit.Content="取消";
            active=new CancellationTokenSource();
            try{
                var result=await Task.Run(()=>WithWriterLock(independent,active.Token));
                review=result.Item2;
                if(result.Item1!=""){
                    title.Text=independent?"已创建新资料":"资料接替完成";
                    note.Text=result.Item1;
                }
                done=true;
            }catch(OperationCanceledException){note.Text="操作已取消，旧版资料未改动。";}
            catch(Exception ex){
                note.Text="没有启用部分复制的资料。"+(ex is CryptographicException?"请使用原来保存资料的 Windows 账户。":ex.Message);
            }finally{
                active.Dispose();active=null;
                progress.Visibility=Visibility.Collapsed;progress.IsIndeterminate=false;
            }
            if(done){
                if(review){
                    exit.Content="打开网管";exit.IsDefault=true;exit.Focus();
                }else view.Close();
                return;
            }
            title.Text="接替未完成";
            exit.Content="退出";empty.Visibility=retry.Visibility=Visibility.Visible;
        };
        view.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){
            if(active!=null){active.Cancel();note.Text="正在停止并保留旧版原件…";e.Cancel=true;}
        };
        exit.Click+=delegate{view.Close();};
        retry.Click+=delegate{begin(false);};
        empty.Click+=delegate{
            if(OfflineFont.Show(view,"改用空白资料？网管将单独保存新记录，以后不会自动合并旧资料。旧版原件仍保留在原处。请先完成旧版未完成的恢复操作。","使用独立资料",
                MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)begin(true);
        };
        view.Loaded+=delegate{begin(false);};
        view.ShowDialog();
        return done;
    }
}
