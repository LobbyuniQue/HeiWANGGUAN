using System;
using System.IO;
using System.Text;

internal static class ReleaseContent
{
    internal static string Adapter, Batch;
    internal static string Digest(string file)
    {
        using (var stream=typeof(ReleaseContent).Assembly.GetManifestResourceStream(file))
        using (var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }
}

internal static class TransportChecks
{
    private static int count;
    private static void Verify(bool ok,string label)
    {
        if (!ok) throw new InvalidDataException("Test failed "+label);
        count++;
    }
    private static void Stub(string name,string text,Encoding encoding)
    {
        // Refuse to use any existing file. Run only in a new isolated directory created for this test.
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name);
        using(var handle = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var file = new StreamWriter(handle,encoding)) file.Write(text);
        Verify(File.ReadAllText(path,encoding)==text,"confirm fixture");
    }
    public static int Main()
    {
        try
        {
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if (!root.Name.StartsWith("echo-only-",StringComparison.Ordinal) ||
                Directory.GetFiles(root.FullName).Length!=1) throw new InvalidOperationException("Fresh echo-only directory required.");
            ReleaseContent.Adapter=ReleaseContent.Digest("Adapter.ps1");
            ReleaseContent.Batch=ReleaseContent.Digest("Reset.bat");
            Environment.SetEnvironmentVariable("NR_CHILD","1");
            Environment.SetEnvironmentVariable("NR_SCRIPT_OPTION","/history");
            Environment.SetEnvironmentVariable("NR_SCRIPT_FILE","invalid");
            Environment.SetEnvironmentVariable("NR_CHECK_GUARD","1");
            var backend = new NetworkBackend(false);
            var id = Guid.NewGuid();
            var result = backend.Run(Operation.Inventory,null,"");
            Verify(result.Code==0 && result.AllText=="回显 Inventory","inventory");
            Verify(backend.Run(Operation.ListMetrics,id,"").AllText=="回显 ListMetrics "+id.ToString("D"),"metric choices are GUID-scoped");
            Verify(backend.Run(Operation.Options,id,"").AllText=="回显 Options "+id,"single card DNS/MTU options");
            Verify(backend.Run(Operation.Check,new Guid("10000000-0000-0000-0000-000000000002"),"").Code==7,"preserve adapter exit code");
            Verify(backend.Run(Operation.History,null,"20261219-130405-00000000").Code==3,"preserve system exit code");
            foreach(var op in AdapterActions.Buttons.Keys)
            {
                if (op==Operation.Configure) {
                    foreach(string item in new[]{"Dns4|192.0.2.1,192.0.2.2","Dns6|2001:db8::1","Dns6|auto","Mtu4|1420","Mtu6|1280","Metric6|auto","Metric6|17","Forward6|Enabled","Forward6|Disabled"}) {
                        var request=item.Replace("|","|"+new String('A',64)+"|");
                        result=backend.Run(op,id,request);
                        Verify(result.Code==0 && result.AllText=="回显 Configure "+id+" "+request,"typed protocol setting "+item);
                    }
                    foreach(string item in new[]{"Dns4|127.0.0.1;","Dns4|::1","Mtu6|1279","Mtu4|auto","Forward6|auto","Forward6|1","Metric6|10000","Dns4|bad|input","Mtu4|9000\n"}) {
                        bool invalid=false;
                        try { backend.Run(op,id,item.Replace("|","|"+new String('A',64)+"|")); } catch (ArgumentException) { invalid=true; }
                        Verify(invalid,"malformed setting blocked");
                    }
                    bool batch=false;
                    try { backend.RunBatch(op,new[]{id}); } catch (ArgumentException) { batch=true; }
                    Verify(batch,"configure never accepts batch");
                    continue;
                }
                if (op==Operation.RestoreMetric) {
                    var backup="20261219-130405-aabbccdd@"+new String('A',64);
                    result=backend.Run(op,id,backup);
                    Verify(result.Code==0 && result.AllText=="回显 RestoreMetric "+id.ToString("D")+" "+backup,"restore backup and digest");
                    bool invalid=false;
                    try { backend.Run(op,id,"bad path"); } catch (ArgumentException) { invalid=true; }
                    Verify(invalid,"restore restricted to safe record");
                    continue;
                }
                int? metric=op==Operation.SetMetric?(int?)27:null;
                result=backend.Run(op,id,"",metric);
                Verify(result.Code==0 && result.AllText=="回显 "+op+" "+id.ToString("D")+(metric.HasValue?" 27":""),"adapter dispatch "+op);
            }
            Guid other=Guid.NewGuid();
            result=backend.RunBatch(Operation.LockIPv6,new[]{id,other});
            Verify(result.Code==0 && result.AllText=="回显 LockIPv6 "+id+","+other,"fixed GUID list");
            result=backend.RunBatch(Operation.SetMetric,new[]{id,other},9999);
            Verify(result.Code==0 && result.AllText=="回显 SetMetric "+id+","+other+" 9999","batch metric parameter");
            foreach (int? wrong in new int?[]{null,-1,0,10000})
            {
                bool refused=false;
                try { backend.Run(Operation.SetMetric,id,"",wrong); } catch(ArgumentException) { refused=true; }
                Verify(refused,"reject missing or invalid metric");
            }
            bool mixed=false;
            try {backend.RunBatch(Operation.ForwardOn,new[]{id},10);} catch(ArgumentException){mixed=true;}
            Verify(mixed,"reject unrelated metric");
            foreach(var ids in new[]{new Guid[0],new[]{Guid.Empty},new[]{id,id}})
            {
                bool invalid=false;
                try {backend.RunBatch(Operation.Repair,ids);} catch(ArgumentException){invalid=true;}
                Verify(invalid,"bad list rejected");
            }
            bool rejected=false;
            try { backend.Run(Operation.Repair,null,""); } catch (ArgumentException) { rejected=true; }
            Verify(rejected,"no missing GUID");
            Verify(backend.Run(Operation.Proxy,null,"").AllText=="mode=/check","proxy switch");
            Verify(backend.Run(Operation.Last,null,"").AllText=="mode=/last","history switch");
            Verify(backend.Run(Operation.LastDeep,null,"").AllText=="mode=/lastdeep","deep history switch");
            Verify(backend.Run(Operation.LastAdapters,null,"").AllText=="mode=/lastadapters","adapter recovery");
            Verify(backend.Run(Operation.History,null,"").AllText=="mode=/history","history list");
            Verify(backend.Run(Operation.History,null,"20261219-130405-aabbccdd").AllText=="mode=/record-20261219-130405-aabbccdd","history detail");
            rejected=false;
            try { backend.Run(Operation.History,null,".."); } catch (ArgumentException) { rejected=true; }
            Verify(rejected,"bad record id");
            string[] expected={"1:","2:RESET","2:TRACE","5:REINSTALL"};
            for(int i=0;i<expected.Length;i++)
            {
                var observed=new System.Collections.Generic.List<string>();
                result=backend.Run(ResetOptions.Jobs[i],null,ResetOptions.Tokens[i],null,delegate(string status) {
                    observed.Add(status);
                    if(status=="[IPv4] 中文完成") File.WriteAllText(Path.Combine(root.FullName,"stream.received"),"ok");
                });
                string stdout=result.AllText;
                if(i==2)
                {
                    Verify(result.Code==0 && observed.Count==3 && observed[0]=="[进度 2/5] 读取中" && observed[1]=="[IPv4] 中文完成","child waited for progress receipt before exit "+stdout);
                    Verify(stdout.StartsWith("[进度") && stdout.EndsWith("错误流已读取") && !stdout.Contains("Word"),"no menu prompts or lost stderr");
                    stdout=stdout.Substring(0,stdout.IndexOf("错误流已读取",StringComparison.Ordinal)).Trim();
                }
                Verify(result.Code==0 && stdout.EndsWith("menu="+expected[i],StringComparison.Ordinal),"menu dispatch "+i+" "+result.AllText);
                rejected=false;
                try {backend.Run(ResetOptions.Jobs[i],null,"invalid");} catch(ArgumentException){rejected=true;}
                Verify(rejected,"wrong word");
            }
            Verify(Directory.GetFiles(root.FullName).Length==2 && Directory.GetDirectories(root.FullName).Length==0,"no scripts left behind, only test exe and progress receipt");
            Stub("网卡操作.ps1","throw 'unexpected sidecar'",Encoding.UTF8);
            Stub("重置Windows网络.bat","@exit /b 27",Encoding.UTF8);
            Verify(backend.Run(Operation.Inventory,null,"").AllText=="回显 Inventory","external adapter ignored");
            Verify(backend.Run(Operation.Last,null,"").AllText=="mode=/last","external reset ignored");
            foreach(bool adapter in new[]{true,false}) {
                string digest=adapter?ReleaseContent.Adapter:ReleaseContent.Batch;
                try {
                    if (adapter) ReleaseContent.Adapter=new String('0',64); else ReleaseContent.Batch=new String('0',64);
                    result=backend.Run(adapter?Operation.Inventory:Operation.Last,null,"");
                    Verify(result.Code!=0 && result.AllText.Contains("Invalid embedded content"),"invalid embedded content refused");
                } finally {
                    if (adapter) ReleaseContent.Adapter=digest; else ReleaseContent.Batch=digest;
                }
            }
            var idle=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),"-NoProfile -NonInteractive -Command Start-Sleep -Seconds 30") {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true
            };
            using(var p=System.Diagnostics.Process.Start(idle)) {
                bool timed=false;
                try { backend.WaitForResult(p,p.StandardOutput.ReadToEndAsync(),p.StandardError.ReadToEndAsync(),true,150); }
                catch(TimeoutException) { timed=true; }
                Verify(timed && p.WaitForExit(3000),"bounded read deadline");
            }
            Verify(!backend.TryCancelRead(),"no process to cancel");
            var pending=System.Threading.Tasks.Task.Run(()=>backend.Run(Operation.Check,new Guid("10000000-0000-0000-0000-000000000001"),""));
            string signal=Path.Combine(root.FullName,"waiting.pid");
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while((!File.Exists(signal) || new FileInfo(signal).Length==0) && watch.ElapsedMilliseconds<8000) System.Threading.Thread.Sleep(40);
            Verify(File.Exists(signal),"check child started");
            using(var child=System.Diagnostics.Process.GetProcessById(Int32.Parse(File.ReadAllText(signal)))) {
                Verify(backend.TryCancelRead(),"cancel explicit read");
                bool cancelled=false;
                try { pending.GetAwaiter().GetResult(); } catch(OperationCanceledException) { cancelled=true; }
                Verify(cancelled && child.WaitForExit(4000),"explicit cancel reaps read child");
            }
            Verify(!backend.TryCancelRead() && backend.Run(Operation.Inventory,null,"").Code==0,"cancel state cleared on next read");
            idle.Arguments="-NoProfile -NonInteractive -Command Start-Sleep -Seconds 1";
            using(var p=System.Diagnostics.Process.Start(idle)) {
                bool timed=false;
                try { backend.WaitForResult(p,p.StandardOutput.ReadToEndAsync(),p.StandardError.ReadToEndAsync(),false,120); }
                catch(TimeoutException) { timed=true; }
                Verify(timed && !p.HasExited && !backend.TryCancelRead() && p.WaitForExit(6000) && p.ExitCode==0,"never terminate a write owner on timeout");
            }
            Console.WriteLine("Passed "+count+" transport checks. Echo fixtures only.");
            return 0;
        }
        catch(Exception error){ Console.Error.WriteLine(error); return 1; }
    }
}
