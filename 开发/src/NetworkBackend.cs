using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading.Tasks;

// The demo does not include this backend. Transport tests supply only isolated echo scripts.
internal sealed partial class NetworkBackend : INetworkBackend, IReadControl, IInventoryFeed
{
    private static readonly string program=typeof(NetworkBackend).Assembly.Location;
    private static readonly string folder=Path.GetDirectoryName(program);

    // The worker reads only the named resource in this assembly. No search for
    // scripts in the working directory, no extraction, and no user text in code.
    private static ProcessStartInfo Worker(bool adapter,string arguments)
    {
        string name=adapter?"Adapter.ps1":"Reset.bat";
        string hash=adapter?ReleaseContent.Adapter:ReleaseContent.Batch;
        string command=VerifiedScript(name,hash)+
            (adapter ? "" : "$m=[regex]::Match($s,'(?m)^#<NETWORK_RESET_PS>\\r?$');if(!$m.Success){throw 'Missing reset resource'};$s=$s.Substring($m.Index+$m.Length);")+
            "& ([ScriptBlock]::Create($s))"+arguments;
        return CreateWorker(command,adapter,!adapter);
    }
    internal static string VerifiedScript(string name,string hash)
    {
        return
            "$r=[Reflection.Assembly]::LoadFrom($env:NR_SCRIPT_FILE).GetManifestResourceStream('"+name+"');"+
            "$h=[Security.Cryptography.SHA256]::Create();"+
            "try{if([BitConverter]::ToString($h.ComputeHash($r)).Replace('-','') -cne '"+hash+"'){throw 'Invalid embedded content'};"+
            "$r.Position=0;$s=[IO.StreamReader]::new($r,[Text.UTF8Encoding]::new($false,$true)).ReadToEnd()}finally{$h.Dispose();$r.Dispose()};";
    }
    internal static ProcessStartInfo CreateWorker(string code,bool nonInteractive,bool redirectInput)
    {
        string command="$ErrorActionPreference='Stop';[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);"+code;
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoLogo -NoProfile "+(nonInteractive?"-NonInteractive ":"")+"-Command \""+command+"\"") {
            WorkingDirectory=folder, UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=redirectInput,
            RedirectStandardOutput=true, RedirectStandardError=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8
        };
        start.EnvironmentVariables["NR_SCRIPT_FILE"]=program;
#if WNT_APPLICATION
        // Replace inherited values, including on the administrator review path.
        start.EnvironmentVariables["NR_APP_HOME"]=AppStorage.CheckedRoot();
#else
        start.EnvironmentVariables.Remove("NR_APP_HOME");
#endif
        start.EnvironmentVariables.Remove("NR_CHILD");
        start.EnvironmentVariables.Remove("NR_CHECK_GUARD");
        start.EnvironmentVariables.Remove("NR_SCRIPT_OPTION");
        start.EnvironmentVariables["NR_WINDOWED"]="1";
        return start;
    }

    private readonly bool useNative;
    private System.Threading.CancellationTokenSource nativeRead;
    private readonly object readLock=new object();
    private string previous;
    private int generation;
    private readonly Stopwatch age=new Stopwatch();
    internal NetworkBackend():this(true) {}
    internal NetworkBackend(bool useNativeReader) { useNative=useNativeReader; }

    public void Invalidate()
    {
        lock(readLock) { previous=null; generation++; }
    }
    public IDisposable Subscribe(Action changed)
    {
        return new InterfaceEvents(changed);
    }
    private Result ReadCards(Guid[] ids)
    {
        if(useNative) {
            using(var stop=new System.Threading.CancellationTokenSource()) {
                int start;
                lock(readLock) {
                    if(ids==null && previous!=null && age.ElapsedMilliseconds<1500) return new Result { Out=previous };
                    start=generation;
                    nativeRead=stop;
                }
                try {
                    var result=NativeInventory.Read(ids,stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    if(ids==null) lock(readLock) {
                        if(generation==start) { previous=result.Out; age.Restart(); }
                    }
                    return result;
                } catch(OperationCanceledException) { throw; }
                catch(Exception e) {
                    stop.Token.ThrowIfCancellationRequested();
                    if(e is OutOfMemoryException || e is AccessViolationException) throw;
                    Debug.WriteLine("Native reader unavailable: "+e.GetBaseException().GetType().Name);
                    Invalidate();
                }
                finally { lock(readLock) nativeRead=null; }
            }
        }
        return RunAdapter(ids==null?"Inventory":"Check",ids,null);
    }
    private Process reading;
    private SafeFileHandle readGroup;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    // Only read-only processes can be grouped. Some managed hosts disallow nested jobs.
    private static SafeFileHandle GroupRead(Process process)
    {
        var job=CreateJobObject(IntPtr.Zero,null);
        try {
            if (!job.IsInvalid && AssignProcessToJobObject(job,process.Handle)) return job;
        } catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        job.Dispose();
        return null;
    }
    private bool cancelled;
    private const string RunPattern=@"\d{8}-\d{6}-[a-f0-9]{8}";

    public bool TryCancelRead()
    {
        lock(readLock) {
            if (nativeRead!=null) { nativeRead.Cancel(); return true; }
            if (reading==null) return false;
            try {
                if (readGroup==null || !TerminateJobObject(readGroup,1223)) {
                    if (reading.HasExited) return false;
                    reading.Kill();
                }
                cancelled=true;
                return true;
            }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
    }

    internal void WaitForResult(Process process,Task output,Task error,bool readOnly,int timeoutMs,SafeFileHandle group=null)
    {
        if (readOnly) lock(readLock) { reading=process; readGroup=group; cancelled=false; }
        try {
            if (!process.WaitForExit(timeoutMs)) {
                if (readOnly) {
                    TryCancelRead();
                    bool ended=process.WaitForExit(3000);
                    throw new TimeoutException(ended?"只读查询超时。请检查设备状态后重新读取。":"只读查询超时，尚无法核实进程是否退出。");
                }
                // A reset worker owns the global mutex and the ACL/WPR cleanup. Never kill its parent here.
                throw new TimeoutException("等待网络操作超时，后台可能仍在清理。请核对最近记录，勿重复运行。");
            }
            if (readOnly) lock(readLock) { if(cancelled) throw new OperationCanceledException("已取消只读查询。"); }
            if (!Task.WaitAll(new[]{output,error},10000)) {
                if(readOnly) TryCancelRead();
                throw new TimeoutException("命令已退出，但输出不完整。请查看记录。");
            }
            if (readOnly) lock(readLock) { if(cancelled) throw new OperationCanceledException("已取消只读查询。"); }
        } finally {
            if (readOnly) lock(readLock) { reading=null; readGroup=null; cancelled=false; }
        }
    }

    // Keep command-line access to diagnostics when only the GUI exe was copied.
    // Restrict this entry to reads. All modifications go through the GUI review.
    internal static int Query(string[] args)
    {
        using(var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))) {
            try {
                var backend=new NetworkBackend();
                Result r;
                Guid id;
                if (args.Length==2 && args[0]=="/options" && Guid.TryParseExact(args[1],"D",out id) && id!=Guid.Empty)
                    r=backend.Run(Operation.Options,id,"");
                else if (args.Length==1) {
                    Operation op;
                    string record="";
                    switch(args[0]) {
                        case "/inventory": op=Operation.Inventory; break;
                        case "/check": op=Operation.Proxy; break;
                        case "/last": op=Operation.Last; break;
                        case "/lastdeep": op=Operation.LastDeep; break;
                        case "/lastadapters": op=Operation.LastAdapters; break;
                        case "/history": op=Operation.History; break;
                        default:
                            if (!args[0].StartsWith("/record-",StringComparison.Ordinal)) return 2;
                            op=Operation.History; record=args[0].Substring(8);
                            if (record=="") return 2;
                            break;
                    }
                    r=backend.Run(op,null,record);
                } else return 2;
                output.WriteLine(r.AllText);
                return r.Code;
            } catch (Exception error) { output.WriteLine(error.Message); return 1; }
        }
    }

    public Result Run(Operation job, Guid? id, string confirmation, int? metric=null, Action<string> progress=null)
    {
        AdapterActions.ValidateMetric(job,metric);
        if (job==Operation.Inventory) return ReadCards(null);
        if(AdapterActions.Changes(job) || ResetOptions.Index(job)>=0) Invalidate();
        if (AdapterActions.IsCard(job) || job==Operation.ListMetrics || job==Operation.Options)
        {
            if (!id.HasValue || id.Value==Guid.Empty) throw new ArgumentException("请选择有效的网卡。");
            if (job==Operation.Check) return ReadCards(new[]{id.Value});
            if (job==Operation.Configure) {
                ProtocolOption.ValidateRequest(confirmation);
                return RunAdapter("Configure",new[]{id.Value},null,null,confirmation);
            }
            string restore=null;
            if (job==Operation.RestoreMetric) {
                if (!Regex.IsMatch(confirmation??"", @"\A"+RunPattern+@"@[A-Fa-f0-9]{64}\z"))
                    throw new ArgumentException("请选择当前工具目录中的已核对备份。");
                restore=confirmation;
            }
            return RunAdapter(job.ToString(),new[] { id.Value },metric,restore);
        }
        if (job==Operation.History) {
            if (!String.IsNullOrEmpty(confirmation) && !Regex.IsMatch(confirmation,@"\A"+RunPattern+@"\z"))
                throw new ArgumentException("记录编号无效。");
            return RunSystem(String.IsNullOrEmpty(confirmation)?"/history":"/record-"+confirmation,-1,"");
        }
        if (job==Operation.Proxy || job==Operation.Last || job==Operation.LastDeep || job==Operation.LastAdapters)
            return RunSystem(job==Operation.Proxy?"/check":job==Operation.LastDeep?"/lastdeep":job==Operation.LastAdapters?"/lastadapters":"/last",-1,"");
        int mode = ResetOptions.Index(job);
        if (mode<0 || !ResetOptions.Accepts(job,confirmation)) throw new ArgumentException("系统操作尚未确认。");
        return RunSystem("",mode,confirmation,progress);
    }

    public Result RunBatch(Operation job, Guid[] ids, int? metric=null)
    {
        AdapterActions.ValidateMetric(job,metric);
        if (job==Operation.RestoreMetric || job==Operation.Configure || !AdapterActions.IsCard(job) || ids==null || ids.Length==0 || ids.Contains(Guid.Empty) || ids.Distinct().Count()!=ids.Length)
            throw new ArgumentException("请确认有效且不重复的网卡清单。");
        if (job==Operation.Check) return ReadCards(ids);
        if (AdapterActions.Changes(job)) Invalidate();
        return RunAdapter(job.ToString(),ids,metric);
    }

    private Result RunAdapter(string action, Guid[] ids,int? metric,string backup=null,string setting=null)
    {
        string args=" -Action "+action;
        if (ids!=null) args+=(ids.Length==1?" -AdapterGuid '":" -AdapterGuids '")+String.Join(",",ids.Select(id=>id.ToString("D")))+"'";
        if (backup!=null) args+=" -BackupId '"+backup+"'";
        if (metric.HasValue) args+=" -Metric "+metric.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (setting!=null) args+=" -Setting $env:NR_SETTING";
        var start=Worker(true,args);
        if (setting!=null) start.EnvironmentVariables["NR_SETTING"]=setting;
        else start.EnvironmentVariables.Remove("NR_SETTING");
        bool readOnly=action=="Check" || action=="Inventory" || action=="ListMetrics" || action=="Options";
        using (Process p = Process.Start(start))
        using (var group=readOnly?GroupRead(p):null)
        {
            Task<string> stdout = p.StandardOutput.ReadToEndAsync();
            Task<string> stderr = p.StandardError.ReadToEndAsync();
            int count=ids==null?1:ids.Length;
            int timeout=readOnly ? Math.Min(600000,60000+count*12000) : Math.Min(2400000,180000+count*90000);
            WaitForResult(p,stdout,stderr,readOnly,timeout,group);
            return new Result { Code = p.ExitCode, Out = stdout.Result.Trim(), Err = stderr.Result.Trim() };
        }
    }

    // Drain immediately. Never block a redirected child on the WPF dispatcher.
    private static async Task<string> ReadStatus(StreamReader stream,Action<string> progress)
    {
        var text=new StringBuilder();
        bool started=false;
        string line;
        while ((line=await stream.ReadLineAsync().ConfigureAwait(false))!=null)
        {
            int marker=line.IndexOf("[进度",StringComparison.Ordinal);
            if (!started && marker>=0)
            {
                line=line.Substring(marker);
                started=true;
                text.Clear(); // omit the piped menu and confirmation word
            }
            text.AppendLine(line);
            if (started && progress!=null && line.Length!=0) progress(line);
        }
        return text.ToString();
    }

    private Result RunSystem(string option,int mode,string token,Action<string> progress=null)
    {
        bool changes = option=="";
        int code;
        var info=Worker(false,"");
        if (!changes) info.EnvironmentVariables["NR_SCRIPT_OPTION"]=option;
        string report;
        using (var process = Process.Start(info))
        using (var group=changes?null:GroupRead(process)) {
            var stdout = changes ? ReadStatus(process.StandardOutput,progress) : process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (changes) {
                process.StandardInput.WriteLine(new[] { "1", "2", "2", "5" }[mode]);
                if (token.Length > 0) process.StandardInput.WriteLine(token);
            }
            process.StandardInput.Close();
            WaitForResult(process,stdout,stderr,!changes,changes?2400000:120000,group);
            report = (stdout.Result + Environment.NewLine + stderr.Result).Trim();
            code = process.ExitCode;
        }
        return new Result { Code=code, Out=report };
    }
}
