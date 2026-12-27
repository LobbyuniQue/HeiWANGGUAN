using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// The runtime never takes a data root from the command line, the package or the parent process.
internal static class AppStorage
{
    private static readonly string home=Resolve();
    private static readonly object gate=new object();
    internal static string Home {get{return home;}}
    internal static string Data {get{return Path.Combine(home,"Data");}}
    internal static string Cache {get{return Path.Combine(home,"Cache");}}
    internal static string Logs {get{return Path.Combine(home,"Logs");}}

    private static string Resolve()
    {
        var folder=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolderOption.DoNotVerify);
        if(String.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder))throw new IOException("未找到本地用户目录。");
        return Path.Combine(folder,"HWG");
    }
    internal static void CheckNode(string path)
    {
        FileAttributes attributes;
        try{attributes=File.GetAttributes(path);}
        catch(FileNotFoundException){return;}
        catch(DirectoryNotFoundException){return;}
        if((attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("数据路径含重解析点，已停止。请选择普通本地文件夹。");
    }
    internal static string CheckedRoot()
    {
        if(home.Length>178)throw new PathTooLongException("本地数据目录过长，无法安全创建备份。请使用较短的本地用户目录。");
        CheckNode(home);CheckNode(Data);
        return home;
    }
    internal static void CreatePrivate(string path)
    {
        CheckNode(path);
        if(!Directory.Exists(path)){
            var acl=new DirectorySecurity();
            acl.SetAccessRuleProtection(true,false);
            using(var identity=WindowsIdentity.GetCurrent()){
                foreach(string sid in new[]{identity.User.Value,"S-1-5-18","S-1-5-32-544"}.Distinct())
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            }
            Directory.CreateDirectory(path,acl);
        }
        CheckNode(path);
        AssertPrivate(path);
    }
    internal static void AssertPrivate(string path)
    {
        CheckNode(path);
        if(!Directory.Exists(path))return;
        var acl=Directory.GetAccessControl(path);
        using(var identity=WindowsIdentity.GetCurrent()){
            string[] accepted={identity.User.Value,"S-1-5-18","S-1-5-32-544"};
            if(!accepted.Contains(acl.GetOwner(typeof(SecurityIdentifier)).Value))
                throw new UnauthorizedAccessException("数据目录所有者与当前账户不符，未执行。");
            bool user=false;
            foreach(FileSystemAccessRule entry in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))){
                if(entry.AccessControlType!=AccessControlType.Allow)continue;
                if(!accepted.Contains(entry.IdentityReference.Value))
                    throw new UnauthorizedAccessException("数据目录向其他账户开放了访问权限，请先核对。");
                if(entry.IdentityReference.Value==identity.User.Value &&
                    (entry.PropagationFlags&PropagationFlags.InheritOnly)==0)user=true;
            }
            if(!user)throw new UnauthorizedAccessException("数据目录缺少当前账户的访问规则。");
        }
    }
    internal static void Ensure(string directory)
    {
        var root=CheckedRoot();
        if(!directory.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase) || Path.GetFullPath(directory)!=directory)
            throw new InvalidDataException("数据目录不在应用范围内。");
        CreatePrivate(root);
        string current=root;
        foreach(var part in directory.Substring(root.Length+1).Split('\\')){
            current=Path.Combine(current,part);
            CreatePrivate(current);
        }
    }
    internal static void AtomicBytes(string path,byte[] data)
    {
        lock(gate){
            string dir=Path.GetDirectoryName(path);
            Ensure(dir);CheckNode(path);
            string token=Guid.NewGuid().ToString("N").Substring(0,16);
            string temp=Path.Combine(dir,token+".tmp"), backup=Path.Combine(dir,token+".bak");
            if(path.Length>=260||temp.Length>=260||backup.Length>=260)
                throw new PathTooLongException("数据目录过长，无法安全保存。");
            if(File.Exists(backup)||Directory.Exists(backup))throw new IOException("临时备份重名，请重试。");
            bool own=false;
            try{
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    own=true;f.Write(data,0,data.Length);f.Flush(true);
                }
                if(!File.ReadAllBytes(temp).SequenceEqual(data))throw new IOException("写入校验失败。");
                bool replacing=File.Exists(path);
                if(replacing)File.Replace(temp,path,backup);else File.Move(temp,path);
                own=false;
                CheckNode(path);
                using(var final=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                    final.Flush(true);
                    using(var reader=new BinaryReader(final))
                    if(final.Length!=data.Length||!reader.ReadBytes(data.Length).SequenceEqual(data))
                        throw new IOException("正式记录读回不一致，请重新打开核对。");
                }
                if(replacing){
                    try{File.Delete(backup);}
                    catch(IOException){System.Diagnostics.Debug.WriteLine("Encrypted backup is still in use.");}
                    catch(UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine("Encrypted backup retained.");}
                }
            }finally{
                if(own && File.Exists(temp))try{File.Delete(temp);}
                catch(IOException){System.Diagnostics.Debug.WriteLine("Temporary encrypted record retained after a failed save.");}
            }
        }
    }
    private static string Named(string dir,string name)
    {
        if(!Regex.IsMatch(name??"",@"\A[a-zA-Z0-9_-]{1,48}\z"))throw new ArgumentException("无效的数据名称。");
        CheckedRoot();CheckNode(dir);
        string path=Path.Combine(dir,name+".bin");CheckNode(path);return path;
    }
    internal static void Save(string dir,string name,string value)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(value);
        if(bytes.Length>1048576)throw new InvalidDataException("应用记录过大。");
        AtomicBytes(Named(dir,name),ProtectedData.Protect(bytes,Encoding.UTF8.GetBytes("HWG/"+name),DataProtectionScope.CurrentUser));
    }
    internal static string Load(string dir,string name)
    {
        string file=Named(dir,name);
        if(!File.Exists(file))return null;
        if(new FileInfo(file).Length>1100000)throw new InvalidDataException("应用记录异常。");
        return new UTF8Encoding(false,true).GetString(ProtectedData.Unprotect(File.ReadAllBytes(file),
            Encoding.UTF8.GetBytes("HWG/"+name),DataProtectionScope.CurrentUser));
    }
    internal static int ClearCache()
    {
        lock(gate){
            CheckedRoot();CheckNode(Cache);
            int count=0;
            if(!Directory.Exists(Cache))return count;
            AssertPrivate(home);AssertPrivate(Cache);
            foreach(var path in Directory.GetFiles(Cache,"*.bin")){
                if(!Regex.IsMatch(Path.GetFileName(path),@"\A(?:device|index)-[a-f0-9]{32}\.bin\z"))continue;
                CheckNode(path);File.Delete(path);count++;
            }
            return count;
        }
    }
    internal static string Digest(string path)
    {
        CheckNode(path);
        using(var stream=File.OpenRead(path))
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }
}

// Only complete, verified groups are made visible. Import never edits or removes the source.
internal sealed partial class LegacyImport
{
    private static readonly Dictionary<string,string> Main=new Dictionary<string,string>{
        {"network-profiles","profile.dat"},{"network-groups","group.dat"},{"config-changes","before.dat"},
        {"network-snapshots","snapshot.dat"},{"route-plans","route.dat"},{"adapter-repairs","adapter-before.json"}};
    private static readonly Regex Token=new Regex(@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z");
    internal int Saved,Skipped,Pending;
    internal readonly List<string> Errors=new List<string>();
    internal string Summary {get{return "已导入 "+Saved+" 份，已存在 "+Skipped+" 份，需复查 "+Pending+" 份，未导入 "+Errors.Count+" 份。"+
        (Errors.Count==0?"":"\n"+String.Join("\n",Errors.Take(8)));}}
    private static string Value(Dictionary<string,object> data,string key)
    {object x;return data.TryGetValue(key,out x)?Convert.ToString(x):"";}
    private static Dictionary<string,object> Json(string path,bool encrypted)
    {
        AppStorage.CheckNode(path);
        var info=new FileInfo(path);
        if(!info.Exists || info.Length<1 || info.Length>(encrypted?524288:4194304))throw new InvalidDataException("缺少记录或大小异常。");
        byte[] bytes=File.ReadAllBytes(path);
        if(encrypted)bytes=ProtectedData.Unprotect(bytes,Encoding.UTF8.GetBytes("WindowsNetworkTool/2/"+info.Name),DataProtectionScope.CurrentUser);
        var obj=new JavaScriptSerializer{MaxJsonLength=4194304,RecursionLimit=32}.DeserializeObject(
            new UTF8Encoding(false,true).GetString(bytes).TrimStart('\ufeff')) as Dictionary<string,object>;
        if(obj==null)throw new InvalidDataException("记录格式不正确。");
        return obj;
    }
    private static bool Verify(string dir,string branch,string token,bool fromApplication=false)
    {
        if(branch==""){
            string manifest=Path.Combine(dir,"backup-manifest.json");
            if(!File.Exists(manifest)){
                if(!File.Exists(Path.Combine(dir,"reset.log"))&&!File.Exists(Path.Combine(dir,"result.json")))
                    throw new InvalidDataException("不是可辨认的复原记录。");
                return true;
            }
            var header=Json(manifest,false);
            if(Value(header,"Version")!="1")throw new InvalidDataException("不支持的整机备份版本。");
            var files=header["Files"] as object[];
            if(files==null || files.Length==0)throw new InvalidDataException("原备份清单为空。");
            foreach(Dictionary<string,object> f in files){
                string name=Value(f,"Name");
                if(!Regex.IsMatch(name,@"\A[\w.-]+\.(txt|json|reg|xml|csv)\z",RegexOptions.IgnoreCase))throw new InvalidDataException("无效的备份清单文件名。");
                string file=Path.Combine(dir,name);
                if(new FileInfo(file).Length.ToString()!=Value(f,"Bytes") || !String.Equals(AppStorage.Digest(file),Value(f,"Sha256"),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("整机备份校验失败。");
            }
            var summary=Path.Combine(dir,"result.json");
            if(!File.Exists(summary))return true;
            var info=Json(summary,false);
            int version;
            if(!Int32.TryParse(Value(info,"LogFormatVersion"),out version) || version<1 || version>6 ||
               Value(info,"Mode")!=Value(header,"Mode"))throw new InvalidDataException("整机恢复回执版本或模式不符。");
            foreach(var pair in new[]{new[]{"MainLogSha256","reset.log"},new[]{"ManifestSha256","backup-manifest.json"}}){
                string hash=Value(info,pair[0]);
                if(hash!="" && !String.Equals(hash,AppStorage.Digest(Path.Combine(dir,pair[1])),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("整机恢复回执与备份不符。");
            }
            return Value(info,"Outcome")!="COMPLETED" || Value(info,"ManifestSha256")=="" || Value(info,"MainLogSha256")=="";
        }
        string data=Path.Combine(dir,Main[branch]);
        if(branch=="adapter-repairs"){
            var before=Json(data,false);
            Guid id,other;
            var receiptPath=Path.Combine(dir,"adapter-result.json");
            if(fromApplication && !File.Exists(receiptPath)){
                if(!new[]{"1","2","3"}.Contains(Value(before,"FormatVersion")) ||
                   !Guid.TryParse(Value(before,"InterfaceGuid"),out id) || id==Guid.Empty ||
                   Value(before,"Action")=="" || Value(before,"CapturedUtc")=="")
                    throw new InvalidDataException("未完成的网卡记录缺少设备、时间或操作标识。");
                return true;
            }
            var result=Json(receiptPath,false);
            if(!new[]{"1","2","3"}.Contains(Value(before,"FormatVersion")) || Value(result,"FormatVersion")!=Value(before,"FormatVersion") ||
               !Guid.TryParse(Value(before,"InterfaceGuid"),out id)||id==Guid.Empty||!Guid.TryParse(Value(result,"InterfaceGuid"),out other)||id!=other ||
               !String.Equals(Value(result,"BeforeSha256"),AppStorage.Digest(data),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("网卡恢复记录的设备或摘要不一致。");
            if(Value(before,"Action")!=Value(result,"Action")||Value(before,"CapturedUtc")==""||Value(result,"FinishedUtc")=="")
                throw new InvalidDataException("缺少网卡操作标识或时间。");
            return Value(result,"Outcome")!="COMPLETED";
        }
        var record=Json(data,true);
        if(Value(record,"Token")!=token || Value(record,"Branch")!=branch || Value(record,"Version")!="2")
            throw new InvalidDataException("不支持的版本或编号与记录不符。");
        if(branch!="config-changes")return false;
        string receipt=Path.Combine(dir,"result.dat");
        string observation=Path.Combine(dir,"review.dat");
        if(!File.Exists(receipt)){
            if(File.Exists(observation))throw new InvalidDataException("补记缺少原始回执。");
            return true;
        }
        var r=Json(receipt,true);
        if(Value(r,"Token")!=token||Value(r,"Hash")!=AppStorage.Digest(data))throw new InvalidDataException("回执与原始备份不符。");
        if(File.Exists(observation)){
            var review=Json(observation,true);
            if(Value(r,"Outcome")!="需手动复查" || Value(record,"Reversible")!="True" || Value(record,"Kind")=="Sharing" ||
               Value(review,"Token")!=token || Value(review,"Hash")!=Value(r,"Hash") ||
               Value(review,"ReceiptHash")!=AppStorage.Digest(receipt) ||
               !new[]{"补记·现值符合原值","补记·现值符合目标"}.Contains(Value(review,"Outcome")))
                throw new InvalidDataException("补记与原始回执不一致。");
            return false;
        }
        return !new[]{"已核实","写入前停止","已回滚","异常已回滚","补记·现值符合原值","补记·现值符合目标"}.Contains(Value(r,"Outcome"));
    }

    private static bool Eligible(string name,string branch)
    {
        if(branch=="")return Regex.IsMatch(name,@"\A[a-zA-Z0-9._-]+\.(txt|json|log|etl|csv|xml|reg)\z",RegexOptions.IgnoreCase);
        return name==Main[branch] || (branch=="adapter-repairs" && name=="adapter-result.json")
            || (branch=="config-changes" && (name=="result.dat" || name=="review.dat"));
    }
    // title.dat is a disposable display index. The primary record is the source of truth.
    private static string Signature(string source,string branch)
    {
        AppStorage.CheckNode(source);
        if(Directory.GetDirectories(source).Length!=0)throw new InvalidDataException("记录含未知子目录。");
        return String.Join("|",Directory.GetFiles(source).Where(f=>Eligible(Path.GetFileName(f),branch))
            .OrderBy(f=>f,StringComparer.Ordinal).Select(f=>Path.GetFileName(f)+":"+AppStorage.Digest(f)));
    }
    private static void CopyOne(string source,string branch,string token,string expected,string targetRoot=null)
    {
        string parent=branch.Length==0?targetRoot??AppStorage.Data:Path.Combine(targetRoot??AppStorage.Data,branch);
        AppStorage.CheckedRoot();
        AppStorage.CheckNode(parent);
        string dest=Path.Combine(parent,token);
        AppStorage.CheckNode(source);
        AppStorage.CheckNode(dest);
        if(Directory.GetDirectories(source).Length!=0)throw new InvalidDataException("记录含未知子目录。");
        string[] files=Directory.GetFiles(source).Where(f=>Eligible(Path.GetFileName(f),branch)).ToArray();
        foreach(string path in files)AppStorage.CheckNode(path);
        if(Directory.Exists(dest)){
            AppStorage.AssertPrivate(AppStorage.Home);AppStorage.AssertPrivate(AppStorage.Data);
            AppStorage.AssertPrivate(parent);AppStorage.AssertPrivate(dest);
            if(Directory.GetFiles(dest).Count(f=>Eligible(Path.GetFileName(f),branch))!=files.Length)
                throw new InvalidDataException("同编号记录的文件不一致，未覆盖。");
            foreach(string f in files){
                string target=Path.Combine(dest,Path.GetFileName(f));
                if(!File.Exists(target)||AppStorage.Digest(target)!=AppStorage.Digest(f))
                    throw new InvalidDataException("存在同编号的不同内容，未覆盖。");
            }
            return;
        }
        AppStorage.Ensure(parent);
        string stage=Path.Combine(parent,".import-"+Guid.NewGuid().ToString("N").Substring(0,12));
        if(Directory.Exists(stage))throw new IOException("临时目录冲突。");
        AppStorage.CreatePrivate(stage);
        bool committed=false;
        try{
            foreach(string path in files){
                string next=Path.Combine(stage,Path.GetFileName(path));
                using(var input=File.OpenRead(path))
                using(var output=new FileStream(next,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    input.CopyTo(output);output.Flush(true);
                }
                if(AppStorage.Digest(next)!=AppStorage.Digest(path))throw new IOException("来源文件已更改，请重试。");
            }
            Verify(stage,branch,token,targetRoot!=null);
            if(Signature(stage,branch)!=expected || Signature(source,branch)!=expected)throw new InvalidDataException("来源已改变，请重新检查。");
            Directory.Move(stage,dest);
            committed=true;
        }finally{
            if(!committed){
                try{
                    AppStorage.CheckNode(stage);
                    foreach(var f in files)File.Delete(Path.Combine(stage,Path.GetFileName(f)));
                    Directory.Delete(stage,false);
                }catch(IOException){System.Diagnostics.Debug.WriteLine("Staging retained");}
                catch(UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine("Staging access denied");}
            }
        }
    }
    internal string Source;
    internal int Candidates;
    internal readonly Dictionary<string,int> Counts=new Dictionary<string,int>();
    private readonly Dictionary<string,string> approved=new Dictionary<string,string>();
    private static readonly Dictionary<string,string> labels=new Dictionary<string,string>{
        {"network-profiles","单卡方案"},{"network-groups","组合方案"},{"config-changes","更改回执"},
        {"network-snapshots","快照"},{"route-plans","路由跟随"},{"adapter-repairs","网卡修复"},{"reset","整机恢复"}};
    internal string Preview {get{
        return "可导入 "+Candidates+" 份，已存在 "+Skipped+" 份，需复查 "+Pending+" 份，异常 "+Errors.Count+" 份。\n"+
            String.Join("    ",Counts.Select(x=>labels[x.Key]+" "+x.Value))+
            (Errors.Count==0?"":"\n"+String.Join("\n",Errors.Take(8)));
    }}
    internal static LegacyImport Confirm(LegacyImport preview){return Scan(preview.Source,true,preview);}
    internal static LegacyImport Run(string folder,bool apply){return Scan(folder,apply,null);}
    private static LegacyImport Scan(string folder,bool apply,LegacyImport prior)
    {
        string source=Path.GetFullPath(folder).TrimEnd('\\');
        var result=new LegacyImport{Source=source};
        if(!Directory.Exists(source))throw new DirectoryNotFoundException("请选择原版的 logs 文件夹。");
        if(Path.GetFileName(source).ToLowerInvariant()!="logs")source=Path.Combine(source,"logs");
        if(!Directory.Exists(source) || source.StartsWith(AppStorage.Home+"\\",StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(@"\\",StringComparison.Ordinal))
            throw new IOException("请选择旧版在本机的 logs 文件夹。");
        result.Source=source;
        for(var d=new DirectoryInfo(source);d!=null;d=d.Parent)AppStorage.CheckNode(d.FullName);
        foreach(string branch in Main.Keys.Concat(new[]{""})){
            string root=Path.Combine(source,branch);
            AppStorage.CheckNode(root);
            if(!Directory.Exists(root))continue;
            foreach(string record in Directory.GetDirectories(root)){
                string token=Path.GetFileName(record);
                if(!Token.IsMatch(token))continue;
                try{
                    AppStorage.CheckNode(record);
                    bool pending=Verify(record,branch,token);
                    string name=branch==""?"reset":branch;
                    result.Counts[name]=(result.Counts.ContainsKey(name)?result.Counts[name]:0)+1;
                    if(pending)result.Pending++;
                    bool exists=Directory.Exists(Path.Combine(AppStorage.Data,branch,token));
                    string key=branch+"/"+token;
                    string signature=Signature(record,branch);
                    if(prior!=null && (!prior.approved.ContainsKey(key) || signature!=prior.approved[key]))
                        throw new InvalidDataException("来源已改变，请重新检查。");
                    if(exists||apply)CopyOne(record,branch,token,signature);
                    if(!apply)result.approved[key]=signature;
                    if(exists)result.Skipped++;
                    else if(apply)result.Saved++;
                    else result.Candidates++;
                }catch(Exception e){
                    result.Errors.Add(token+" · "+(e is CryptographicException?"当前账户无法解密。":
                        e is PathTooLongException?"原路径过长，请将旧版目录复制到较短的本地路径。":
                        e is InvalidDataException?e.Message:"文件损坏或无法访问，已保留原件。"));
                }
            }
        }
        if(prior!=null){
            foreach(var k in prior.approved.Keys){
                string p=Path.Combine(source,k.Replace('/',Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar));
                if(!Directory.Exists(p))result.Errors.Add(Path.GetFileName(p)+" · 来源已移除，请重新检查。");
            }
        }
        return result;
    }
}
