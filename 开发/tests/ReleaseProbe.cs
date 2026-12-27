using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Actual release in a fresh copy. Network operations are strictly read-only.
// A separate directory is used for local sample profiles and bundles only.
internal static class ReleaseProbe
{
    private static Type operation;
    private static object backend;
    private static string Read(string job, Guid? id=null, Guid[] batch=null)
    {
        if(!new[]{"Last","LastDeep","LastAdapters","History","Inventory","Check","ListMetrics","Proxy","Options"}.Contains(job))
            throw new InvalidOperationException("Read-only probe.");
        object op=Enum.Parse(operation,job);
        object result=batch==null
            ? backend.GetType().GetMethod("Run").Invoke(backend,new object[]{op,id,"",null,null})
            : backend.GetType().GetMethod("RunBatch").Invoke(backend,new object[]{op,batch,null});
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        int code=(int)result.GetType().GetProperty("Code",flags).GetValue(result,null);
        string text=(string)result.GetType().GetProperty("AllText",flags).GetValue(result,null);
        if(code!=0 || text.Contains("\ufffd")) throw new InvalidDataException(job+" did not return valid output. Code "+code);
        return text;
    }
    private static void ProbeCenter(Assembly app,object card)
    {
        Type command=app.GetType("CenterRequest",true);
        var api=app.GetType("CenterTransport",true);
        using(var client=(IDisposable)Activator.CreateInstance(api,true)) {
            var run=api.GetMethod("Send");
            foreach(var kind in card==null ? new[]{"Profiles","History","Port","Overview","Doh","Dot","DnsCache","Proxy","Bundle","BundleMatch","ProxyHistory","EffectiveDns"} : new[]{"Address","Route","Device","Stack","Driver","Diagnose","OldDevice","Disabled","Gateways","Tracking","Snapshots","AdapterOptions","Offload","Wifi"}) {
                var request=Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Read",kind,card},null);
                if(kind=="EffectiveDns") ((System.Collections.IDictionary)command.GetField("Fields").GetValue(request)).Add("Domain","service.lab.example");
                if(kind=="Address") ((System.Collections.IDictionary)command.GetField("Fields").GetValue(request)).Add("Capture","yes");
                var timer=System.Diagnostics.Stopwatch.StartNew();
                object reply=run.Invoke(client,new object[]{request,null});
                string info=(string)reply.GetType().GetProperty("Info").GetValue(reply,null);
                var list=(Array)reply.GetType().GetProperty("Items").GetValue(reply,null);
                if(String.IsNullOrEmpty(info) || info.Contains("\ufffd") || list==null)
                    throw new InvalidDataException("Invalid center output: "+kind);
                if(kind=="Offload" && list.Length!=6)throw new InvalidDataException("Missing RSS/RSC/LSO report.");
                if(kind=="Address" && !((string)reply.GetType().GetProperty("Detail").GetValue(reply,null)).Contains("IPv4"))
                    throw new InvalidDataException("Missing snapshot details.");
                Console.WriteLine("Center {0} read only: {1} rows / {2} ms",kind,list.Length,timer.ElapsedMilliseconds);
            }
            if(card!=null) {
                var request=Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Preview","Device",card},null);
                var map=(System.Collections.IDictionary)command.GetField("Fields").GetValue(request);
                map.Add("Control","Rename"); map.Add("Value","测试网卡 仅预览 3.0");
                var result=run.Invoke(client,new object[]{request,null});
                string text=(string)result.GetType().GetProperty("Detail").GetValue(result,null);
                if(!text.Contains("测试网卡 仅预览 3.0")) throw new InvalidDataException("Preview transport mismatch.");
                Console.WriteLine("Read-only preview includes the exact proposed alias. No changes applied.");
            }
        }
    }
    private static void TimeCenter(Assembly app)
    {
        Type command=app.GetType("CenterRequest",true), api=app.GetType("CenterTransport",true);
        var cards=((System.Collections.IEnumerable)app.GetType("Adapter").GetMethod("ParseInventory",
            BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{Read("Inventory")})).Cast<object>();
        var card=cards.First(a=>(bool)a.GetType().GetField("HasIPv4").GetValue(a) && (bool)a.GetType().GetProperty("Online").GetValue(a,null));
        var request=Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Read","Address",card},null);
        string prior=null;
        for(int n=0;n<8;n++) {
            using(var session=(IDisposable)Activator.CreateInstance(api,true)) {
                bool warm=(n%4==1 || n%4==2);
                var timer=System.Diagnostics.Stopwatch.StartNew();
                if(warm) api.GetMethod("Prepare").Invoke(session,null);
                // Identical think time between opening the form and choosing Read.
                System.Threading.Thread.Sleep(2000);
                timer.Restart();
                var answer=api.GetMethod("Send").Invoke(session,new object[]{request,null});
                long ms=timer.ElapsedMilliseconds;
                var fields=(System.Collections.IDictionary)answer.GetType().GetProperty("Fields").GetValue(answer,null);
                if(!fields.Contains("Mode4") || (string)fields["Mode4"]=="keep") throw new InvalidDataException("Missing IPv4 data.");
                string key=String.Join(";",fields.Keys.Cast<string>().OrderBy(k=>k).Select(k=>k+"="+fields[k]));
                if(prior!=null && prior!=key) throw new InvalidDataException("Address profile changed during timing.");
                prior=key;
                Console.WriteLine("First address read, {0}: {1} ms",warm?"prepared":"on demand",ms);
            }
        }
    }
    // Only launch the fixed Save/InitialSet command and read back local
    // encrypted data in an empty private copy of the portable application.
    private static void ProbeSnapshots(Assembly app,string root)
    {
        Type command=app.GetType("CenterRequest",true),api=app.GetType("CenterTransport",true);
        var expected=Path.Combine(root,"Data","network-snapshots");
        int saved=0,opened=0,routes=0,matched=0;
        operation=app.GetType("Operation",true);
        backend=Activator.CreateInstance(app.GetType("NetworkBackend",true),true);
        var cards=((System.Collections.IEnumerable)app.GetType("Adapter").GetMethod("ParseInventory",
            BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{Read("Inventory")})).Cast<object>().ToArray();
        using(var client=(IDisposable)Activator.CreateInstance(api,true)) {
            for(int i=0;i<2;i++) {
                var request=Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Save","InitialSet",null},null);
                var reply=api.GetMethod("Send").Invoke(client,new object[]{request,null});
                var f=(System.Collections.IDictionary)reply.GetType().GetProperty("Fields").GetValue(reply,null);
                int num=Int32.Parse((string)f["Saved"]);
                if(i==0 && num<1 || i==1 && num!=0)throw new InvalidDataException("Initial snapshot creation or deduplication failed.");
                if (i==0) saved=num;
                Console.WriteLine("Initial snapshots, pass {0}: {1} saved, {2} unavailable, {3} no IP protocol.",i+1,num,f["Failed"],f["Skipped"]);
            }
        }
        using(var reader=(IDisposable)Activator.CreateInstance(api,true)){
            foreach(var card in cards.Where(c=>(bool)c.GetType().GetProperty("Online").GetValue(c,null))) {
                var request=Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Read","Snapshots",card},null);
                var reply=api.GetMethod("Send").Invoke(reader,new object[]{request,null});
                var list=(Array)reply.GetType().GetProperty("Items").GetValue(reply,null);
                foreach(var row in list) {
                    string token=(string)row.GetType().GetProperty("Token").GetValue(row,null);
                    var detail=Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Read","SnapshotDetail",card},null);
                    command.GetField("Token").SetValue(detail,token);
                    ((System.Collections.IDictionary)command.GetField("Fields").GetValue(detail)).Add("ChangedOnly","yes");
                    var result=api.GetMethod("Send").Invoke(reader,new object[]{detail,null});
                    var answer=result.GetType();
                    if((string)answer.GetProperty("Token").GetValue(result,null)!=token ||
                        String.IsNullOrWhiteSpace((string)answer.GetProperty("Detail").GetValue(result,null)) ||
                        ((System.Collections.IDictionary)answer.GetProperty("Fields").GetValue(result,null)).Count==0)
                        throw new InvalidDataException("Could not decrypt initial snapshot for this interface.");
                    opened++;
                    foreach(var record in (Array)answer.GetProperty("Items").GetValue(result,null)){
                        routes++;
                        var meta=(System.Collections.IDictionary)record.GetType().GetProperty("Meta").GetValue(record,null);
                        if(meta!=null && (string)meta["Unchanged"]=="yes") matched++;
                    }
                }
            }
        }
        Console.WriteLine("Reopened {0}/{1} initial snapshots in a fresh reader; {2}/{3} manual routes unchanged.",opened,saved,matched,routes);
        if(opened!=saved || !Directory.Exists(expected) || Directory.GetDirectories(expected).Length!=saved ||
            Directory.GetDirectories(Path.GetDirectoryName(expected)).Length!=1)
            throw new InvalidDataException("Unexpected initial storage.");
        foreach(var dir in Directory.GetDirectories(expected)){
            foreach(string file in new[]{"snapshot.dat","title.dat"}){
                byte[] bytes=File.ReadAllBytes(Path.Combine(dir,file));
                if(bytes.Length<100 || new[]{"\"Fields\"","\"Token\"","\"Model\"","\"Label\"","\"Id\""}.Any(x=>System.Text.Encoding.UTF8.GetString(bytes).Contains(x)))throw new InvalidDataException("Snapshot file format.");
            }
        }
    }

    private static void ProbeProfiles(Assembly app,string root)
    {
        Type command=app.GetType("CenterRequest",true), api=app.GetType("CenterTransport",true);
        Func<string,object> request=mode=>Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{mode,"Profiles",null},null);
        Func<object,object> send=req=>{
            string mode=(string)command.GetField("Mode").GetValue(req);
            string kind=(string)command.GetField("Kind").GetValue(req);
            if((kind!="Profiles" && kind!="Bundle") || (mode!="Read" && mode!="Save" && mode!="Delete"))
                throw new InvalidOperationException("Local profile or bundle only.");
            using(var session=(IDisposable)Activator.CreateInstance(api,true))
                return api.GetMethod("Send").Invoke(session,new object[]{req,null});
        };
        Func<Array> list=()=>{
            var reply=send(request("Read"));
            return (Array)reply.GetType().GetProperty("Items").GetValue(reply,null);
        };
        const string title="实验室 · 独立读写 3.0";
        object save=request("Save");
        command.GetField("Label").SetValue(save,title);
        command.GetField("Name").SetValue(save,"模拟网卡");
        var map=(System.Collections.IDictionary)command.GetField("Fields").GetValue(save);
        map.Add("Mode4","static");map.Add("Ip4","192.0.2.8/255.255.255.0");map.Add("Gw4","192.0.2.1@15");map.Add("Dns6","2001:db8::53");
        object stored=send(save);
        string token=(string)stored.GetType().GetProperty("Token").GetValue(stored,null);
        if(!Regex.IsMatch(token,@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z")) throw new InvalidDataException("Profile token was missing.");
        string file=Path.Combine(root,"Data","network-profiles",token,"profile.dat");
        if(!File.Exists(file) || System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("192.0.2.8")) throw new InvalidDataException("Encrypted profile not found.");
        var rows=list();
        if(rows.Length!=1) throw new InvalidDataException("Expected one saved profile.");
        var row=rows.GetValue(0);
        var values=(System.Collections.IDictionary)row.GetType().GetProperty("Values").GetValue(row,null);
        if((string)row.GetType().GetProperty("Title").GetValue(row,null)!=title || (string)values["Ip4"]!="192.0.2.8/24" || (string)values["Dns6"]!="2001:db8::53")
            throw new InvalidDataException("Profile contents changed across worker sessions.");
        object del=request("Delete");
        command.GetField("Label").SetValue(del,title);
        command.GetField("Token").SetValue(del,token);
        send(del);
        if(File.Exists(file) || list().Length!=0) throw new InvalidDataException("Could not delete test profile.");
        Console.WriteLine("Local example: encrypted save, reopen in a new session, exact contents and scoped removal passed.");
        ProbeBundle(command,send,root);
    }
    private static void ProbeBundle(Type command,Func<object,object> send,string root)
    {
        Func<string,string,object> req=(mode,kind)=>Activator.CreateInstance(command,BindingFlags.Instance|BindingFlags.NonPublic,
            null,new object[]{mode,kind,null},null);
        Action<object,string,object> set=(o,k,v)=>command.GetField(k).SetValue(o,v);
        Func<object,System.Collections.IDictionary> fields=o=>(System.Collections.IDictionary)command.GetField("Fields").GetValue(o);
        Func<object,string,string> get=(o,k)=>(string)o.GetType().GetProperty(k).GetValue(o,null);
        Func<Array> list=()=>{
            object page=send(req("Read","Bundle"));
            return (Array)page.GetType().GetProperty("Items").GetValue(page,null);
        };
        var address=req("Preview","Address");
        set(address,"Id",Guid.NewGuid().ToString("D"));set(address,"Name","示例接口");set(address,"Model","示例设备");set(address,"Index","50131");
        fields(address).Add("Dns4","192.0.2.53");
        var proxy=req("Preview","Proxy");
        fields(proxy).Add("Layer","User");fields(proxy).Add("EnvName","HTTP_PROXY");fields(proxy).Add("EnvType","String");
        fields(proxy).Add("EnvValue","http://proxy.example.org:3128");
        var steps=Array.CreateInstance(command,2);
        steps.SetValue(address,0);steps.SetValue(proxy,1);
        string token="",revision="",file="";
        for(int iteration=1;iteration<=2;iteration++){
            string title="离线组合测试 "+iteration;
            var save=req("Save","Bundle");
            set(save,"Label",title);set(save,"Steps",steps);set(save,"Token",token);set(save,"Revision",revision);
            object stored=send(save);
            if(iteration==1)token=get(stored,"Token");
            if(token!=get(stored,"Token") || !Regex.IsMatch(token,@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z"))
                throw new InvalidDataException("Bundle identity.");
            file=Path.Combine(root,"Data","network-groups",token,"group.dat");
            var encrypted=System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file));
            if(encrypted.Contains("192.0.2.53") || encrypted.Contains("proxy.example.org"))throw new InvalidDataException("Plaintext group.");
            var rows=list();
            if(rows.Length!=1)throw new InvalidDataException("Expected exactly one group.");
            object row=rows.GetValue(0);
            var meta=(System.Collections.IDictionary)row.GetType().GetProperty("Meta").GetValue(row,null);
            var saved=(Array)new JavaScriptSerializer().Deserialize((string)meta["Steps"],command.MakeArrayType());
            if(get(row,"Title")!=title || get(row,"Token")!=token || saved.Length!=2 ||
                (string)fields(saved.GetValue(0))["Dns4"]!="192.0.2.53" ||
                (string)fields(saved.GetValue(1))["EnvValue"]!="http://proxy.example.org:3128" ||
                revision==(string)meta["Revision"] || get(stored,"Stamp")!=(string)meta["Revision"])
                throw new InvalidDataException("Bundle data or revision changed during transport.");
            revision=(string)meta["Revision"];
            if(iteration==2){
                var remove=req("Delete","Bundle");
                set(remove,"Label",title);set(remove,"Token",token);set(remove,"Revision",revision);
                send(remove);
            }
        }
        if(File.Exists(file) || list().Length!=0)throw new InvalidDataException("Bundle removal.");
        Console.WriteLine("Two-step local example: encrypted bundle save, reopen, update, revision and scoped removal passed.");
    }
    public static int Main(string[] args)
    {
        try {
            var dir=new DirectoryInfo(args[0]);
            if(!dir.Parent.Name.StartsWith("release-",StringComparison.Ordinal) || Directory.GetFiles(dir.FullName).Length!=1 ||
                Directory.GetDirectories(dir.FullName).Length!=0) throw new InvalidOperationException("Expected a fresh private probe directory.");
            var app=Assembly.LoadFrom(Path.Combine(dir.FullName,"HeiWANGGUAN.exe"));
            // Isolate the loaded release in this test host. No production override flag or inherited data path.
            var home=app.GetType("AppStorage",true).GetField("home",BindingFlags.NonPublic|BindingFlags.Static);
            var dataRoot=Path.Combine(dir.FullName,"HWG");
            home.SetValue(null,dataRoot);
            if((string)home.GetValue(null)!=dataRoot)throw new InvalidOperationException("Failed to isolate data home.");
            if (args.Length==2 && args[1]=="snapshots") { ProbeSnapshots(app,dataRoot); return 0; }
            if (args.Length==2 && args[1]=="profiles") { ProbeProfiles(app,dataRoot); return 0; }
            if (args.Length==2 && args[1]=="center") { ProbeCenter(app,null); return 0; }
            if (app.EntryPoint==null ||
                (int)app.EntryPoint.Invoke(null,new object[]{new[]{"/history"}})!=0 ||
                (int)app.EntryPoint.Invoke(null,new object[]{new[]{"/unknown"}})!=2)
                throw new InvalidDataException("Read-only CLI routing failed.");
            Console.WriteLine("Production entry point: /history and invalid argument handling passed.");
            operation=app.GetType("Operation",true);
            backend=Activator.CreateInstance(app.GetType("NetworkBackend",true),true);
            if(args.Length==2 && args[1]=="center-timing") { TimeCenter(app); return 0; }
            if(args.Length==2 && args[1]=="legacy") {
                const string runId="20260101-010101-abcde123";
                string run=Path.Combine(dataRoot,"Data",runId);
                Directory.CreateDirectory(run);
                string source=Path.Combine(run,"reset.log");
                File.WriteAllText(source,"[开始] 备份网络设置\r\n",new System.Text.UTF8Encoding(true));
                byte[] before=File.ReadAllBytes(source);
                if((int)app.EntryPoint.Invoke(null,new object[]{new[]{"/record-"+runId}})!=0 ||
                   !Read("History").Contains(runId+"    中断或待核实") ||
                   !Read("Last").Contains("最后记录：[开始] 备份网络设置") ||
                   !before.SequenceEqual(File.ReadAllBytes(source)) ||
                   Directory.GetFiles(dir.FullName,"*",SearchOption.AllDirectories).Length!=2)
                    throw new InvalidDataException("Legacy reset.log lookup or preservation failed.");
                Console.WriteLine("Legacy record: /record-ID, history, last line and unchanged bytes verified.");
                return 0;
            }
            foreach(string query in new[]{"Last","LastDeep","LastAdapters","History"})
                if(!Read(query).Contains("尚无")) throw new InvalidDataException("Unexpected history in a fresh folder.");
            Console.WriteLine("Production backend: all 4 history queries passed.");
            ProbeCenter(app,null);
            string proxy=Read("Proxy");
            if (!Regex.IsMatch(proxy,"\"Mode\"\\s*:\\s*\"CHECK_ONLY\"") || !Regex.IsMatch(proxy,"\"ChangesApplied\"\\s*:\\s*false"))
                throw new InvalidDataException("Proxy must be read-only");
            if(args.Length==2 && args[1]=="inventory") {
                string rows=Read("Inventory");
                var cached=backend.GetType().GetField("previous",BindingFlags.Instance|BindingFlags.NonPublic);
                object first=cached.GetValue(backend);
                if(first==null || Read("Inventory")!=rows || !Object.ReferenceEquals(first,cached.GetValue(backend)))
                    throw new InvalidDataException("Short inventory reuse was not verified.");
                backend.GetType().GetMethod("Invalidate").Invoke(backend,null);
                if(cached.GetValue(backend)!=null) throw new InvalidDataException("Inventory invalidation failed.");
                rows=Read("Inventory");
                object fresh=cached.GetValue(backend);
                if(fresh==null || Object.ReferenceEquals(first,fresh)) throw new InvalidDataException("Explicit refresh reused stale data.");
                System.Threading.Thread.Sleep(1600);
                rows=Read("Inventory");
                if(cached.GetValue(backend)==null || Object.ReferenceEquals(fresh,cached.GetValue(backend))) throw new InvalidDataException("Expired inventory reused.");
                Console.WriteLine("Inventory: immediate reuse, explicit invalidation, new snapshot and time-based expiry passed.");
                var items=((System.Collections.IEnumerable)app.GetType("Adapter").GetMethod("ParseInventory",
                    BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{rows})).Cast<object>().ToList();
                var ids=items.Select(a=>(Guid)a.GetType().GetProperty("Id").GetValue(a,null)).ToArray();
                if(ids.Length==0 || ids.Distinct().Count()!=ids.Length) throw new InvalidDataException("No unique inventory.");
                int zero=items.Count(a=>(string)a.GetType().GetField("AutomaticMetric").GetValue(a)=="Disabled" &&
                    (string)a.GetType().GetProperty("Metric").GetValue(a,null)=="0");
                int issues=items.Count(a=>!String.IsNullOrEmpty((string)a.GetType().GetProperty("Issues").GetValue(a,null)));
                if(Read("ListMetrics",ids[0])!="") throw new InvalidDataException("A fresh copy must have no backups.");
                var target=items.Where(a=>(bool)a.GetType().GetField("HasIPv4").GetValue(a))
                    .OrderByDescending(a=>(string)a.GetType().GetField("IPv6Binding").GetValue(a)=="Enabled")
                    .ThenByDescending(a=>(bool)a.GetType().GetProperty("Online").GetValue(a,null)).FirstOrDefault();
                if(target!=null) {
                    ProbeCenter(app,target);
                    var id=(Guid)target.GetType().GetProperty("Id").GetValue(target,null);
                    var options=Read("Options",id);
                    if (!new[]{"Dns4","Dns6","Mtu4","Mtu6","Metric6","Forward6"}.All(value=>options.Contains("\""+value+"\"")) ||
                        !Regex.IsMatch(options,"\"Stamp\"\\s*:\\s*\"[A-F0-9]{64}\"")) throw new InvalidDataException("No verified options.");
                    Console.WriteLine("Single-card preview returned all six protocol settings.");
                }
                var match=Regex.Match(Read("Check",null,ids),@"本次共 (\d+) 张网卡，检查成功 (\d+)，不适用 (\d+)，读取失败 0。");
                if(!match.Success || Int32.Parse(match.Groups[1].Value)!=ids.Length ||
                    Int32.Parse(match.Groups[2].Value)+Int32.Parse(match.Groups[3].Value)!=ids.Length)
                    throw new InvalidDataException("Batch count mismatch.");
                Console.WriteLine("Production backend: {0} adapters, {1} checked, {2} unsupported, {3} partial, {4} manual zero. Empty backup list OK.",
                    ids.Length,match.Groups[2].Value,match.Groups[3].Value,issues,zero);
            }
            if(Directory.GetDirectories(dir.FullName).Length!=0 || Directory.GetFiles(dir.FullName).Length!=1)
                throw new InvalidDataException("Query created unexpected files.");
            Console.WriteLine("Standalone backend ran from an EXE-only directory and created no files.");
            return 0;
        } catch(Exception error) {
            Console.Error.WriteLine(error is TargetInvocationException ? error.GetBaseException().GetType().Name+" "+error.GetBaseException().Message : error.Message);
            return 1;
        }
    }
}
