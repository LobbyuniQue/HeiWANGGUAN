using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Reuse the read-only worker during a burst of work. A write always
// gets a short-lived, dedicated worker that owns the rollback clock and mutex.
internal sealed class CenterTransport : ICenterTransport, IIdlePolicy
{
    private sealed class Session : IDisposable
    {
        internal readonly Process Process;
        internal readonly Task<string> Errors;
        internal readonly bool Writes;
        internal Session(bool write,bool prepare=false)
        {
            Writes=write;
            string code=NetworkBackend.VerifiedScript("Adapter.ps1",ReleaseContent.Adapter)+
                ". ([ScriptBlock]::Create($s)) -Action Library;"+
                NetworkBackend.VerifiedScript("NetworkCenter.ps1",ReleaseContent.Center)+
                ". ([ScriptBlock]::Create($s)); Start-CenterWorker $"+(write?"true":prepare?"false -Prepare":"false");
            Process=Process.Start(NetworkBackend.CreateWorker(code,true,true));
            Errors=Process.StandardError.ReadToEndAsync();
        }
        internal void StopRead()
        {
            if(Writes) return;
            try { if(!Process.HasExited) Process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        public void Dispose()
        {
            try { Process.StandardInput.Close(); }
            catch(IOException) { }
            catch(InvalidOperationException) { }
            if(!Writes && !Process.WaitForExit(600)) StopRead();
            Process.Dispose();
        }
    }
    private readonly object sync=new object();
    private Session cached,current;
    private bool waiting,cancelled,closed,auxiliary;
    private System.Threading.Timer expiry;
    private readonly Stopwatch idleFor=new Stopwatch();
    private PerformanceMode mode;
    private int IdleMs {get{return mode==PerformanceMode.Fast?-1:mode==PerformanceMode.Eco?6000:90000;}}
    public void Configure(PerformanceMode value)
    {
        lock(sync){
            if(closed || mode==value)return;
            mode=value;
            if(current==null || cached!=current)ArmExpiry();
        }
    }
    // Called under sync. Starting a new request and detaching an idle process are mutually exclusive.
    private void ArmExpiry()
    {
        if(closed || cached==null)return;
        if(IdleMs<0){if(expiry!=null)expiry.Change(-1,-1);return;}
        idleFor.Restart();
        if(expiry==null)expiry=new System.Threading.Timer(ReleaseIdle,null,IdleMs,-1);
        else expiry.Change(IdleMs,-1);
    }
    private void ReleaseIdle(object state)
    {
        Session idle=null;
        lock(sync){
            if(closed || cached==null || cached==current || IdleMs<0)return;
            int remaining=IdleMs-(int)Math.Min(IdleMs,idleFor.ElapsedMilliseconds);
            if(remaining>0){expiry.Change(remaining,-1);return;}
            idle=cached;cached=null;
        }
        idle.Dispose();
    }
    // Prewarm after an explicit navigation intent. The first read has priority over module loading.
    public void Prepare()
    {
        Task.Run(delegate {
            lock(sync) {
                if(closed || mode==PerformanceMode.Eco || current!=null) return;
                if(cached!=null && !cached.Process.HasExited)return;
                if(cached!=null){cached.Dispose();cached=null;}
                try { cached=new Session(false,true);ArmExpiry(); }
                catch(Exception e) {
                    // The first explicit read will retry and surface an actionable error.
                    Debug.WriteLine("Unable to prepare read worker: "+e.GetType().Name);
                }
            }
        });
    }
    public CenterReply Send(CenterRequest request,Action<CenterWait> pending)
    {
        request.Validate();
        var json=new JavaScriptSerializer { MaxJsonLength=8388608 };
        string input=Convert.ToBase64String(Encoding.UTF8.GetBytes(json.Serialize(request)));
        if(input.Length>262144) throw new ArgumentException("输入内容过长，请缩短后重试。");
        Session worker;
        lock(sync) {
            if(closed) throw new ObjectDisposedException("配置窗口已关闭。");
            bool optional=request.Kind=="BundleMatch" && request.Mode=="Read" && request.OnVisit;
            if(current!=null && optional && !auxiliary)throw new OperationCanceledException("先完成当前查询。");
            // Only a disposable, read-only selection hint can yield to a foreground operation.
            if(current!=null && auxiliary){
                Cancel();
                while(current!=null && auxiliary && !closed)
                    if(!System.Threading.Monitor.Wait(sync,3000))throw new TimeoutException("后台核对尚未结束，请重试。");
            }
            if(closed)throw new ObjectDisposedException("配置窗口已关闭。");
            if(current!=null)throw new InvalidOperationException("请等待上次配置请求结束。");
            if(!request.Writes && cached!=null && cached.Process.HasExited) { cached.Dispose(); cached=null; }
            current=worker=request.Writes?new Session(true):(cached??(cached=new Session(false)));
            if(request.Kind=="InitialSet")try {worker.Process.PriorityClass=ProcessPriorityClass.BelowNormal;}
            catch(Exception e){Debug.WriteLine("Background worker priority: "+e.Message);}
            auxiliary=optional;cancelled=false;waiting=false;
        }
        bool complete=false;
        try {
            var p=worker.Process;
            p.StandardInput.WriteLine(input);
            p.StandardInput.Flush();
            bool seen=false;
            var elapsed=Stopwatch.StartNew();
            for(int n=0;n<8;n++) {
                int remaining=(worker.Writes?300000:95000)-(int)elapsed.ElapsedMilliseconds;
                var next=p.StandardOutput.ReadLineAsync();
                if(remaining<=0 || !next.Wait(remaining)) {
                    if(!worker.Writes) worker.StopRead();
                    throw new TimeoutException(worker.Writes?"配置执行超时，工作进程可能仍在还原。请稍后查看操作记录。":"查询超时，已结束本次读取。");
                }
                string line=next.Result;
                if(line==null) {
                    if(worker.Errors.Wait(1000) && !String.IsNullOrWhiteSpace(worker.Errors.Result))
                        throw new InvalidDataException("系统组件未能运行。"+worker.Errors.Result.Trim().Split('\n')[0]);
                    throw new EndOfStreamException("未收到完整的配置结果，请检查最近记录。");
                }
                if(line.StartsWith("@WAIT ",StringComparison.Ordinal)) {
                    if(request.Mode!="Apply" || seen) throw new InvalidDataException("确认流程异常，拒绝保留。");
                    var prompt=json.Deserialize<CenterWait>(line.Substring(6));
                    if(prompt==null || prompt.Seconds!=request.Seconds) throw new InvalidDataException("倒计时无效。");
                    seen=true;
                    lock(sync) waiting=true;
                    if(pending!=null) pending(prompt); else Decide(false);
                    continue;
                }
                if(!line.StartsWith("@RESULT ",StringComparison.Ordinal)) continue;
                if(worker.Writes) {
                    p.StandardInput.Close();
                    if(!p.WaitForExit(10000) || p.ExitCode!=0 || !worker.Errors.Wait(3000) || !String.IsNullOrWhiteSpace(worker.Errors.Result))
                        throw new InvalidDataException("工作进程结束状态异常。请在记录中复查操作结果。");
                }
                var result=json.Deserialize<CenterReply>(line.Substring(8));
                if(result==null) throw new InvalidDataException("空白结果。");
                complete=true;
                result.Check(request);
                return result;
            }
            throw new InvalidDataException("无法核实配置结果。");
        } catch(Exception) {
            lock(sync) if(cancelled) throw new OperationCanceledException("已取消只读查询。");
            throw;
        } finally {
            bool dispose;
            lock(sync) {
                waiting=false;
                current=null;auxiliary=false;
                System.Threading.Monitor.PulseAll(sync);
                dispose=closed || worker.Writes || !complete || cancelled;
                if(dispose && worker==cached) cached=null;
                if(!worker.Writes && cached!=null)ArmExpiry();
            }
            if(dispose) worker.Dispose();
        }
    }
    public bool Decide(bool keep)
    {
        lock(sync) {
            if(!waiting || current==null || !current.Writes) return false;
            waiting=false;
            try {
                current.Process.StandardInput.WriteLine(keep?"KEEP":"REVERT");
                current.Process.StandardInput.Flush();
                return true;
            } catch(IOException) { return false; }
            catch(InvalidOperationException) { return false; }
        }
    }
    public bool Cancel()
    {
        lock(sync) {
            if(current==null || current.Writes) return false;
            cancelled=true;
            current.StopRead();
            return true;
        }
    }
    public void Dispose()
    {
        Session idle=null;
        lock(sync) {
            closed=true;
            if(expiry!=null){expiry.Dispose();expiry=null;}
            if(current!=null) {
                if(waiting) Decide(false);
                if(!current.Writes) Cancel();
            }
            if(cached!=null && cached!=current) { idle=cached; cached=null; }
        }
        if(idle!=null) Task.Run(()=>idle.Dispose());
    }
}
