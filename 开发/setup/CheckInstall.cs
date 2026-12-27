using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;

internal static partial class PackageContent
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern int MsiEnumRelatedProducts(string family,uint reserved,uint index,StringBuilder product);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern int MsiGetProductInfo(string product,string property,StringBuilder buffer,ref uint capacity);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)]
    private static extern int MsiGetComponentPath(string product,string component,StringBuilder path,ref uint capacity);
    private static string Related(string family)
    {
        var item=new StringBuilder(39);
        int status=MsiEnumRelatedProducts(family,0,0,item);
        if(status==259)return ""; // ERROR_NO_MORE_ITEMS
        Check(status);
        string product=item.ToString().ToUpperInvariant();
        if(MsiEnumRelatedProducts(family,0,1,item)!=259 || MsiQueryProductState(product)!=5)
            throw new InvalidDataException("安装登记不唯一或不完整，请先在 Windows 设置中核对原安装。");
        return product;
    }
    private static string ProductValue(string product,string property)
    {
        var value=new StringBuilder(512);uint capacity=(uint)value.Capacity;
        Check(MsiGetProductInfo(product,property,value,ref capacity));
        return value.ToString();
    }
    private static void CheckDestination(bool registered)
    {
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"HeiWANGGUAN");
        var directory=new DirectoryInfo(path);
        if(directory.Exists && !OrdinaryDirectory(directory))throw new IOException("安装位置不是普通本地目录。");
        var entry=new FileInfo(Path.Combine(path,App));
        if(entry.Exists && (!registered || (entry.Attributes&FileAttributes.ReparsePoint)!=0))
            throw new IOException("目标位置已有未登记的文件或链接。请核对后再安装。");
    }
    internal static LegacyInstall Inspect()
    {
        string current=Related(ReleaseIdentity.UpgradeCode);
        if(current!="" && current!=Payload.Product){
            var version=new Version(ProductValue(current,"VersionString"));
            if(version>=new Version(ReleaseIdentity.Version))throw new InvalidDataException("本机已有相同或更新的网管版本。");
        }
        CheckDestination(current!="");
        string legacy=Related(LegacyInstall.Family);
        if(legacy=="")return null;
        if(current!="")throw new InvalidDataException("旧版和网管已有独立安装。为保留两边的文件，请先核对旧版安装。");
        var old=LegacyInstall.Match(legacy,ProductValue(legacy,"VersionString"));
        var actual=new StringBuilder(512);uint length=(uint)actual.Capacity;
        string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Windows Network Toolkit",LegacyInstall.Binary);
        if(ProductValue(legacy,"Publisher")!="LobbyuniQue" ||
            MsiGetComponentPath(legacy,LegacyInstall.Component,actual,ref length)!=3 ||
            !String.Equals(actual.ToString(),expected,StringComparison.OrdinalIgnoreCase) ||
            !OrdinaryDirectory(new FileInfo(expected).Directory) ||
            (File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("旧版安装位置或发布者不符，无法自动接替。请先核对或修复旧版。");
        Verify(expected,old.Hash);
        return old;
    }
    internal static string InstallArgs(string consent)
    {
        return "/install"+(consent==""?"":" /replace:"+consent);
    }
    internal static int RequestInstall(string[] args)
    {
        string consent="";
        if(args.Length!=1){
            if(args.Length!=2 || !args[1].StartsWith("/replace:",StringComparison.Ordinal))return 87;
            consent=args[1].Substring(9);
            Guid code;
            if(!Guid.TryParseExact(consent,"B",out code) || code.ToString("B").ToUpperInvariant()!=consent)return 87;
        }
        return Install(consent);
    }
    internal static int Install(string consent)
    {
        if(!IsAdmin)return 740;
        if(RuntimeSupport.Problem()!="")return 1633;
        bool created;
        using(var session=new Mutex(false,@"Global\HeiWANGGUAN-Install",out created)){
            if(!created || InUse())return 1618;
            if(!LegacyInstall.Approved(Inspect(),consent))return 1638;
            string folder=Stage(true);
            try{
                string file=Path.Combine(folder,"Application.msi");
                WriteInstaller(file);
                if(InUse())return 1618;
                if(!LegacyInstall.Approved(Inspect(),consent))return 1638;
                MsiSetInternalUI(3,IntPtr.Zero);
                string mode=Installed?"REINSTALL=ALL REINSTALLMODE=vamus ":"";
                if(consent!="")mode+="APPROVEDLEGACY="+consent+" ";
                int code=MsiInstallProduct(file,mode+"REBOOT=ReallySuppress");
                if(code==0)VerifyInstalled();
                return code;
            }finally{Cleanup(folder);}
        }
    }
}
