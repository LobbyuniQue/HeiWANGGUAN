using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Diagnostics;

// Build-time only. Standard MSI tables, no custom actions and no downloaded tooling.
internal static class Package
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiOpenDatabase(string file,IntPtr mode,out int db);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiDatabaseImport(int db,string dir,string file);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiDatabaseOpenView(int db,string sql,out int view);
    [DllImport("msi.dll")] static extern int MsiViewExecute(int view,int row);
    [DllImport("msi.dll")] static extern int MsiViewFetch(int view,out int row);
    [DllImport("msi.dll")] static extern int MsiViewClose(int view);
    [DllImport("msi.dll")] static extern int MsiDatabaseCommit(int db);
    [DllImport("msi.dll")] static extern int MsiCloseHandle(int handle);
    [DllImport("msi.dll")] static extern int MsiCreateRecord(int fields);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiRecordSetString(int row,int pos,string value);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiRecordGetString(int row,int pos,StringBuilder value,ref int count);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiRecordSetStream(int row,int pos,string file);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiGetSummaryInformation(int db,string file,int count,out int info);
    [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern int MsiSummaryInfoSetProperty(int info,int id,int kind,int num,IntPtr time,string text);
    [DllImport("msi.dll")] static extern int MsiSummaryInfoPersist(int info);
    static string folder;
    static int db;
    static void Check(int result,string what)
    {
        if(result!=0)throw new InvalidDataException(what+" returned MSI "+result);
    }
    static void Import(string name,string data)
    {
        File.WriteAllText(Path.Combine(folder,name+".idt"),data,Encoding.ASCII);
        Check(MsiDatabaseImport(db,folder,name+".idt"),"Import "+name);
    }
    static void Table(string name,string fields,string types,string keys,params string[] data)
    {
        Import(name,fields.Replace(' ','\t')+"\r\n"+types.Replace(' ','\t')+"\r\n"+name+"\t"+keys.Replace(' ','\t')+"\r\n");
        var columns=fields.Split(' ');
        string cmd="INSERT INTO "+Quote(name)+" ("+String.Join(",",columns.Select(Quote))+") VALUES ("+String.Join(",",columns.Select(x=>"?"))+")";
        foreach(var line in data){
            var cells=line.Split('|');
            if(cells.Length!=columns.Length)throw new InvalidDataException("Column count "+name+" "+line);
            Execute(cmd,cells,false);
        }
    }
    static string Quote(string s){return "\x0060"+s+"\x0060";}
    static void Execute(string sql,string[] cells,bool cabinet)
    {
        int view;Check(MsiDatabaseOpenView(db,sql,out view),sql);
        int row=MsiCreateRecord(cells.Length);
        try{
            for(int i=0;i<cells.Length;i++){
                if(cells[i].Length==0)continue;
                if(i==1 && cabinet)Check(MsiRecordSetStream(row,2,cells[i]),"cabinet");
                else Check(MsiRecordSetString(row,i+1,cells[i].Replace('~','|')),"field");
            }
            Check(MsiViewExecute(view,row),sql+" "+cells[0]);
        }finally{MsiCloseHandle(row);MsiViewClose(view);MsiCloseHandle(view);}
    }
    static void CheckTable(string table,string col,string expected)
    {
        int view;Check(MsiDatabaseOpenView(db,"SELECT "+Quote(col)+" FROM "+Quote(table),out view),table);
        try{
            Check(MsiViewExecute(view,0),table);
            int row;
            while(MsiViewFetch(view,out row)==0){
                try{
                    int len=300;var text=new StringBuilder(len);
                    Check(MsiRecordGetString(row,1,text,ref len),table);
                    if(text.ToString()==expected)return;
                }finally{MsiCloseHandle(row);}
            }
            throw new InvalidDataException(table+" readback failed");
        }finally{MsiViewClose(view);MsiCloseHandle(view);}
    }
    static void Summary()
    {
        int info;Check(MsiGetSummaryInformation(db,null,16,out info),"Summary");
        try{
            Action<int,int> number=(id,n)=>Check(MsiSummaryInfoSetProperty(info,id,id==1?2:3,n,IntPtr.Zero,null),"Summary "+id);
            Action<int,string> text=(id,x)=>Check(MsiSummaryInfoSetProperty(info,id,30,0,IntPtr.Zero,x),"Summary "+id);
            number(1,936);text(2,"Installation Database");text(3,"HeiWANGGUAN");
            text(4,"LobbyuniQue");text(7,"x64;2052");text(9,Guid.NewGuid().ToString("B").ToUpperInvariant());
            number(14,500);number(15,2);text(18,"HeiWANGGUAN");number(19,2);
            Check(MsiSummaryInfoPersist(info),"Summary commit");
        }finally{MsiCloseHandle(info);}
    }
    static void Write(string file,string cab,string product,string version,string upgrade)
    {
        Import("_ForceCodepage","\r\n\r\n936\t_ForceCodepage\r\n");
        Summary();
        Table("Property","Property Value","s72 l0","Property",
            "ProductName|网管 · HeiWANGGUAN","ProductVersion|"+version,"ProductCode|"+product,
            "UpgradeCode|"+upgrade,"Manufacturer|LobbyuniQue","ProductLanguage|2052","ALLUSERS|1","ARPNOMODIFY|1",
            "INSTALLLEVEL|1","MSIRESTARTMANAGERCONTROL|DisableShutdown","SecureCustomProperties|OLDERHWG;NEWERHWG;OLDLEGACY;LOWLEGACY;HIGHLEGACY;APPROVEDLEGACY",
            "ARPHELPLINK|https://github.com/LobbyuniQue/HeiWANGGUAN");
        Table("Directory","Directory Directory_Parent DefaultDir","s72 S72 l255","Directory",
            "TARGETDIR||SourceDir","ProgramFiles64Folder|TARGETDIR|.","INSTALLDIR|ProgramFiles64Folder|HEIWAN~HeiWANGGUAN",
            "ProgramMenuFolder|TARGETDIR|.");
        Table("Component","Component ComponentId Directory_ Attributes Condition KeyPath","s72 S38 s72 i2 S255 S72","Component",
            "MainProgram|{8401CF33-E830-4AB6-9950-9AE88D1A5CDA}|INSTALLDIR|256||ToolFile");
        Table("Feature","Feature Feature_Parent Title Description Display Level Directory_ Attributes","s38 S38 L64 L255 I2 i2 S72 i2","Feature",
            "Application||网管|配置、诊断与恢复网络设置|1|1|INSTALLDIR|0");
        Table("FeatureComponents","Feature_ Component_","s38 s72","Feature_ Component_","Application|MainProgram");
        Table("File","File Component_ FileName FileSize Version Language Attributes Sequence","s72 s72 l255 i4 S72 S20 I2 i2","File",
            "ToolFile|MainProgram|HEIWAN.EXE~HeiWANGGUAN.exe|"+new FileInfo(file).Length+"|"+FileVersionInfo.GetVersionInfo(file).FileVersion+"||16384|1");
        Table("Media","DiskId LastSequence DiskPrompt Cabinet VolumeLabel Source","i2 i2 L64 S255 S32 S72","DiskId","1|1||#wnt.cab||");
        Table("Shortcut","Shortcut Directory_ Name Component_ Target Arguments Description Hotkey Icon_ IconIndex ShowCmd WkDir DisplayResourceDLL DisplayResourceId DescriptionResourceDLL DescriptionResourceId",
            "s72 s72 l128 s72 s72 S255 L255 I2 S72 I2 I2 S72 S255 I2 S255 I2","Shortcut",
            "LaunchHWG|ProgramMenuFolder|HWG~网管|MainProgram|Application||网管 · HeiWANGGUAN||||1|INSTALLDIR||||");
        Table("Upgrade","UpgradeCode VersionMin VersionMax Language Attributes Remove ActionProperty",
            "s38 S20 S20 S255 i4 S255 s72","UpgradeCode VersionMin VersionMax Language Attributes",
            upgrade+"||"+version+"||0||OLDERHWG",upgrade+"|"+version+"|||258||NEWERHWG",
            LegacyInstall.Family+"|3.0.0|4.0.0||768||OLDLEGACY",
            LegacyInstall.Family+"||3.0.0||2||LOWLEGACY",LegacyInstall.Family+"|4.0.0|||2||HIGHLEGACY");
        Table("LaunchCondition","Condition Description","s255 l255","Condition",
            "VersionNT64|请使用 64 位 Windows 系统。","Installed OR NOT NEWERHWG|本机已有相同或更新版本。",
            "Installed OR (NOT LOWLEGACY AND NOT HIGHLEGACY)|无法接替此版本的旧安装。",
            "Installed OR ((NOT OLDLEGACY AND NOT APPROVEDLEGACY) OR (OLDLEGACY AND OLDLEGACY = APPROVEDLEGACY))|旧版信息已变化或尚未确认接替。请重新运行安装向导。");
        Table("InstallExecuteSequence","Action Condition Sequence","s72 S255 I2","Action",
            "FindRelatedProducts||25","LaunchConditions||100","CostInitialize||800","FileCost||900","CostFinalize||1000",
            "InstallValidate||1400","InstallInitialize||1500","RemoveExistingProducts|OLDERHWG OR OLDLEGACY|1510","ProcessComponents||1600",
            "UnpublishFeatures||1800","RemoveShortcuts||3200","RemoveFiles||3500","InstallFiles||4000","CreateShortcuts||4500",
            "RegisterUser||6000","RegisterProduct||6100","PublishFeatures||6300","PublishProduct||6400","InstallFinalize||6600");
        Execute("INSERT INTO "+Quote("_Streams")+" ("+Quote("Name")+","+Quote("Data")+") VALUES (?,?)",new[]{"wnt.cab",cab},true);
        Check(MsiDatabaseCommit(db),"Commit MSI");
    }
    public static int Main(string[] args)
    {
        try{
            folder=Path.GetDirectoryName(args[0]);
            string database=Path.Combine(folder,"Application.msi");
            Check(MsiOpenDatabase(database,new IntPtr(3),out db),"Open");
            try{Write(args[0],args[1],args[2],args[3],args[4]);}finally{MsiCloseHandle(db);}
            Check(MsiOpenDatabase(database,IntPtr.Zero,out db),"Read");
            try{
                CheckTable("File","FileName","HEIWAN.EXE|HeiWANGGUAN.exe");CheckTable("Media","Cabinet","#wnt.cab");
                CheckTable("Property","Value",args[2]);CheckTable("Property","Value","网管 · HeiWANGGUAN");
                CheckTable("InstallExecuteSequence","Action","InstallFinalize");CheckTable("_Streams","Name","wnt.cab");
            }finally{MsiCloseHandle(db);}
            Console.WriteLine("Windows Installer: x64, product, file, sequence and embedded cabinet checked.");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
    }
}
