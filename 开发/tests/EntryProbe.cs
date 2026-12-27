using System;
using System.IO;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

// Each call starts a fresh CLR. The only worker modes allowed by this probe
// are listing and saving synthetic local bundles. The installed path is staged.
internal static class EntryProbe
{
    const BindingFlags helper=BindingFlags.Static|BindingFlags.NonPublic;
    static Type request,transport;
    static object Make(string mode,string kind)
    {
        return Activator.CreateInstance(request,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{mode,kind,null},null);
    }
    static object Send(object q)
    {
        string mode=(string)request.GetField("Mode").GetValue(q);
        if((mode!="Read" && mode!="Save") || (string)request.GetField("Kind").GetValue(q)!="Bundle")
            throw new InvalidOperationException("Only local bundles allowed.");
        using(var client=(IDisposable)Activator.CreateInstance(transport,true))
            return transport.GetMethod("Send").Invoke(client,new object[]{q,null});
    }
    static IDictionary Values(object q){return (IDictionary)request.GetField("Fields").GetValue(q);}
    static void Set(object q,string key,object value){request.GetField(key).SetValue(q,value);}
    static string Get(object o,string key){return (string)o.GetType().GetProperty(key).GetValue(o,null);}
    static int Count(object o,string key){return (int)o.GetType().GetField(key,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(o);}
    static string Hash(string path)
    {
        using(var file=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
    }
    static Array Example()
    {
        var address=Make("Preview","Address");
        Set(address,"Id","78a76d94-f767-4115-9d0c-d140f76b7a09");
        Set(address,"Name","实验室测试卡");Set(address,"Index","50131");Set(address,"Model","模拟设备");
        Values(address).Add("Dns4","192.0.2.53");
        var proxy=Make("Preview","Proxy");
        Values(proxy).Add("Layer","User");Values(proxy).Add("EnvName","HTTP_PROXY");
        Values(proxy).Add("EnvType","String");Values(proxy).Add("EnvValue","http://proxy.example.org:3128");
        var steps=Array.CreateInstance(request,2);
        steps.SetValue(address,0);steps.SetValue(proxy,1);return steps;
    }
    static string Save(string name,Array steps,string token="",string revision="")
    {
        object cmd=Make("Save","Bundle");
        Set(cmd,"Label",name);Set(cmd,"Token",token);Set(cmd,"Revision",revision);Set(cmd,"Steps",steps);
        return Get(Send(cmd),"Token");
    }
    static void RoundTrip(string token,int stage,bool original)
    {
        string[] names={"实验室有线","实验室有线 · 免安装","实验室有线 · 安装副本"};
        var page=Send(Make("Read","Bundle"));
        var rows=(Array)page.GetType().GetProperty("Items").GetValue(page,null);
        if(rows.Length!=1)throw new InvalidDataException("Expected one bundle.");
        object item=rows.GetValue(0);
        var meta=(IDictionary)item.GetType().GetProperty("Meta").GetValue(item,null);
        var steps=(Array)new JavaScriptSerializer().Deserialize((string)meta["Steps"],request.MakeArrayType());
        string expect="192.0.2."+(53+stage);
        if(Get(item,"Token")!=token || Get(item,"Title")!=names[stage] || steps.Length!=2 ||
            (string)Values(steps.GetValue(0))["Dns4"]!=expect ||
            (string)Values(steps.GetValue(1))["EnvValue"]!="http://proxy.example.org:3128")throw new InvalidDataException("Migrated fields mismatch.");
        if(stage==2)return;
        Values(steps.GetValue(0))["Dns4"]="192.0.2."+(54+stage);
        try{
            if(Save(names[stage+1],steps,token,(string)meta["Revision"])!=token)
                throw new InvalidDataException("Replaced bundle token.");
        }catch(TargetInvocationException e){
            if(!original || !(e.GetBaseException() is InvalidOperationException))throw;
            return;
        }
        if(original)throw new InvalidDataException("3.0 did not reproduce the failing update.");
    }
    static void CheckRun(string[] args)
    {
        var test=new DirectoryInfo(args[0]);
        if(!test.Name.StartsWith("entry-") || test.Parent.Name!="test-results")throw new InvalidDataException("Invalid test root.");
        string root=test.FullName;
        string exe=Path.GetFullPath(args[1]);
        if(!exe.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)||Hash(exe)!=args[2])throw new InvalidDataException("Unexpected application.");
        string phase=args[3];
        var app=Assembly.LoadFrom(exe);
        request=app.GetType("CenterRequest",true);transport=app.GetType("CenterTransport",true);
        string info=Path.Combine(root,"test-record.txt");
        if(phase=="old"){
            if(app.GetType("AppStorage")!=null || File.Exists(info))throw new InvalidDataException("Original only.");
            string token=Save("实验室有线",Example());
            string path=Path.Combine(Path.GetDirectoryName(exe),"logs","network-groups",token,"group.dat");
            if(Path.GetDirectoryName(path).Length+37!=261)throw new InvalidDataException("Wrong legacy path length.");
            string digest=Hash(path);
            RoundTrip(token,0,true);
            if(Hash(path)!=digest)throw new InvalidDataException("Old file changed.");
            File.WriteAllLines(info,new[]{path,token,digest});
            Console.WriteLine("3.0 application worker: original saved, update at 261 failed, bytes retained.");
            return;
        }
        var data=File.ReadAllLines(info);
        if(!data[0].StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase) || Hash(data[0])!=data[2])throw new InvalidDataException("Legacy data changed.");
        string home=Path.Combine(root,"HWG");
        var storage=app.GetType("AppStorage",true);
        var field=storage.GetField("home",helper);
        field.SetValue(null,home);
        if(!String.Equals(field.GetValue(null),home))throw new InvalidDataException("Non-isolated run.");
        if(phase=="portable"){
            if(Directory.Exists(home))throw new InvalidDataException("Not an empty store.");
            var importer=app.GetType("LegacyImport",true);
            var logs=new FileInfo(data[0]).Directory.Parent.Parent.FullName;
            var scan=importer.GetMethod("Run",helper).Invoke(null,new object[]{logs,false});
            if(Count(scan,"Candidates")!=1 || Directory.Exists(home))throw new InvalidDataException("Bad migration preview.");
            var saved=importer.GetMethod("Confirm",helper).Invoke(null,new object[]{scan});
            if(Count(saved,"Saved")!=1)throw new InvalidDataException("Import did not save the expected record.");
            RoundTrip(data[1],0,false);
            Console.WriteLine("Portable application worker: checked old files and updated the imported copy.");
        }else if(phase=="cabinet"){
            RoundTrip(data[1],1,false);
            var cache=(string)storage.GetProperty("Cache",helper).GetValue(null,null);
            storage.GetMethod("Save",helper).Invoke(null,new object[]{cache,"device-"+new string('3',32),"demo"});
            if((int)storage.GetMethod("ClearCache",helper).Invoke(null,null)!=1)throw new InvalidDataException("Cache clear failed.");
            Console.WriteLine("Staged MSI file: reopened portable edit, updated and cleared one sample cache item.");
        }else if(phase=="moved"){
            string dir=Path.Combine(home,"Data","network-groups");
            if(Directory.GetDirectories(dir).Length!=1)throw new InvalidDataException("Duplicated records.");
            string saved=Path.Combine(dir,data[1],"group.dat");
            string prior=Hash(saved);
            RoundTrip(data[1],2,false);
            if(Hash(saved)!=prior)throw new InvalidDataException("Read altered sample.");
            Console.WriteLine("Moved portable copy: both changes present, same token, no duplicates, original still unchanged.");
        }else throw new InvalidDataException("Unsupported test phase.");
        if(Hash(data[0])!=data[2] || Directory.GetFileSystemEntries(Path.GetDirectoryName(exe)).Length!=1)
            throw new InvalidDataException("Migration changed source files or application directory.");
    }
    public static int Main(string[] args)
    {
        try{CheckRun(args);return 0;}
        catch(Exception e){Console.Error.WriteLine(e.GetBaseException().Message);return 1;}
    }
}
