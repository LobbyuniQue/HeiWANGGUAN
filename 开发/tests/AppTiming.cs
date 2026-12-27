using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// Each sample runs in a fresh CLR. Exercise the production WPF code off-screen without
// calling EnableDesktop (no shell notifications, hotkeys, initial captures or profile writes).
internal static class AppTiming
{
    const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    private static Window view;
    private static object ui;
    private static string mode,salt;
    private static readonly Dictionary<string,string> row=new Dictionary<string,string>();
    private static object Field(object obj,string key)
    {
        if(obj==null)return null;
        var field=obj.GetType().GetField(key,flags);
        if(field==null)throw new MissingFieldException(key);
        return field.GetValue(obj);
    }
    private static object Prop(object obj,string key){return obj.GetType().GetProperty(key,flags).GetValue(obj,null);}
    private static void Mark(string name,double value){row[name]=value.ToString("0.00",CultureInfo.InvariantCulture);}
    private static void Layout()
    {
        view.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
        view.UpdateLayout();
    }
    private static void Wait(object obj)
    {
        var task=(Task)Prop(obj,"Current");
        if(task==null)throw new InvalidDataException("Missing read task");
        if(!task.IsCompleted){
            var frame=new DispatcherFrame();
            task.ContinueWith(t=>view.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>frame.Continue=false)));
            var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(80)};
            timer.Tick+=delegate{timer.Stop();frame.Continue=false;};timer.Start();
            Dispatcher.PushFrame(frame);timer.Stop();
        }
        if(!task.IsCompleted)throw new TimeoutException("WPF read");
        task.GetAwaiter().GetResult();Layout();
    }
    private static void WaitSeconds(double seconds)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(seconds)};
        timer.Tick+=delegate{timer.Stop();frame.Continue=false;};timer.Start();
        Dispatcher.PushFrame(frame);
    }
    private static Button Control(Window window,string key)
    {
        var b=(Button)window.FindName(key);
        if(!b.IsVisible || !b.IsEnabled || !new[]{"Center","Read","Back"}.Contains(key))throw new InvalidDataException("Unavailable "+key);
        return b;
    }
    private static void Click(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout();
    }
    private static string Digest(string value)
    {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(salt+"/"+value))).Replace("-","").Substring(0,24);
    }
    private static Process Worker()
    {
        var cached=Field(Field(ui,"workChannel"),"cached");
        return cached==null?null:(Process)Field(cached,"Process");
    }
    private static void MeasureSession(string label)
    {
        var worker=Worker();
        if(worker!=null && !worker.HasExited)worker.Refresh();
        using(var app=Process.GetCurrentProcess()){
            Mark(label+"AppMiB",app.WorkingSet64/1048576.0);
            Mark(label+"WorkerMiB",worker==null || worker.HasExited?0:worker.WorkingSet64/1048576.0);
            Mark(label+"PrivateMiB",(app.PrivateMemorySize64+(worker==null || worker.HasExited?0:worker.PrivateMemorySize64))/1048576.0);
        }
    }
    private static void ReadFirst(string prefix)
    {
        var b=Control(view,"Center");
        var begin=Stopwatch.StartNew();
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(delegate{}));view.UpdateLayout();
        var status=(TextBlock)view.FindName("OperationStatus");
        var workspace=(FrameworkElement)view.FindName("Workspace");
        if(!(workspace!=null && workspace.IsVisible && workspace.IsArrangeValid) &&
           !(status!=null && status.IsVisible && status.IsArrangeValid && status.Text=="正在打开配置中心…"))
            throw new InvalidDataException("No visible navigation feedback");
        Mark(prefix+"OpenFeedbackMs",begin.Elapsed.TotalMilliseconds);
        Layout();
        Mark(prefix+"OpenMs",begin.Elapsed.TotalMilliseconds);
        var center=Field(ui,"activeCenter");
        if(center==null)throw new InvalidDataException("Workspace unavailable");
        var panel=(Window)Prop(center,"Window");
        Wait(center);
        var read=Control(panel,"Read");
        var q=Stopwatch.StartNew();
        read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.Dispatcher.Invoke(DispatcherPriority.Loaded,new Action(delegate{}));view.UpdateLayout();
        var notice=(TextBlock)panel.FindName("Notice");
        if(notice==null || !notice.IsVisible || !notice.IsArrangeValid || String.IsNullOrWhiteSpace(notice.Text))
            throw new InvalidDataException("Missing visible read feedback");
        Mark(prefix+"FeedbackMs",q.Elapsed.TotalMilliseconds);
        Layout();
        Mark(prefix+"FeedbackIdleMs",q.Elapsed.TotalMilliseconds);
        Wait(center);
        Mark(prefix+"ReadMs",q.Elapsed.TotalMilliseconds);
        Mark(prefix+"TotalMs",begin.Elapsed.TotalMilliseconds);
        var get=center.GetType().GetMethod("Get",flags);
        var fields=new[]{"Mode4","Ip4","Gw4","Dns4","Mode6","Ip6","Gw6","Dns6"}.Select(k=>(string)get.Invoke(center,new object[]{k})).ToArray();
        if(fields[0]!="auto" && fields[0]!="static" || String.IsNullOrWhiteSpace(fields[3]) ||
           (bool)Prop(center,"Busy") || (bool)Prop(center,"Changed"))
            throw new InvalidDataException("Missing or invalid address data");
        row["Family"]=fields[0]+"/"+fields[4];
        string hash=Digest(String.Join("|",fields));
        if(row.ContainsKey("Values") && row["Values"]!=hash)throw new InvalidDataException("Data changed between reads");
        row["Values"]=hash;
        Click(Control(panel,"Back"));Wait(ui);
        if(Field(ui,"activeCenter")!=null)throw new InvalidDataException("Workspace did not close");
    }
    private static void Idle(int seconds,bool resources)
    {
        var watch=Stopwatch.StartNew();
        view.Hide();Layout();
        var timer=(DispatcherTimer)Field(ui,"scanTimer");
        int pulses=0;EventHandler count=delegate{pulses++;};
        timer.Tick+=count;
        int dispatch=0;
        DispatcherHookEventHandler hook=delegate{dispatch++;};
        view.Dispatcher.Hooks.OperationStarted+=hook;
        var current=Process.GetCurrentProcess();
        var worker=Worker();
        TimeSpan start=current.TotalProcessorTime,childStart=worker==null?TimeSpan.Zero:worker.TotalProcessorTime;
        // Duplicate the process object to observe CPU after a normal idle retirement.
        Process borrowed=worker==null?null:Process.GetProcessById(worker.Id);
        IntPtr handle=borrowed==null?IntPtr.Zero:borrowed.Handle;
        MeasureSession("Enter");
        if(resources){
            WaitSeconds(12);MeasureSession("After12");
            WaitSeconds(85);MeasureSession("After97");
            WaitSeconds(Math.Max(0.01,seconds-watch.Elapsed.TotalSeconds));
        }else WaitSeconds(seconds);
        Mark("AsleepSec",watch.Elapsed.TotalSeconds);
        timer.Tick-=count;view.Dispatcher.Hooks.OperationStarted-=hook;
        Mark("TimerTicks",pulses);Mark("DispatchCalls",dispatch);
        current.Refresh();
        Mark("AppCpuMs",(current.TotalProcessorTime-start).TotalMilliseconds);
        if(borrowed!=null){
            try{borrowed.Refresh();Mark("WorkerCpuMs",(borrowed.TotalProcessorTime-childStart).TotalMilliseconds);}
            catch(InvalidOperationException){row["WorkerCpuMs"]="";}
            borrowed.Dispose();
        }else Mark("WorkerCpuMs",0);
        MeasureSession("Idle");current.Dispose();
        var show=Stopwatch.StartNew();view.Show();Layout();Wait(ui);
        Mark("ReshowMs",show.Elapsed.TotalMilliseconds);
        if(!resources)ReadFirst("AfterIdle");
    }
    private static void Test(string[] args)
    {
        var begin=Stopwatch.StartNew();
        double start;
        using(var process=Process.GetCurrentProcess()){start=(DateTime.Now-process.StartTime).TotalMilliseconds;}
        string path=args[0];mode=args[1];salt=args[2];
        var dir=new DirectoryInfo(Path.GetDirectoryName(path));
        if(!dir.Parent.Name.StartsWith("app-bench-") || dir.GetFileSystemInfos().Length!=1)throw new ArgumentException("Fresh application copy required");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var assembly=Assembly.LoadFrom(path);
        var storage=assembly.GetType("AppStorage",mode!="Original");
        string home=Path.Combine(dir.Parent.FullName,"view-"+Guid.NewGuid().ToString("N").Substring(0,8));
        if(storage!=null){
            var field=storage.GetField("home",BindingFlags.Static|BindingFlags.NonPublic);
            field.SetValue(null,home);
            if(field.GetValue(null).ToString()!=home)throw new Exception("Isolation failed");
        }
        var backend=Activator.CreateInstance(assembly.GetType("NetworkBackend",true),true);
        var form=assembly.GetType("NetworkForm",true);
        ui=Activator.CreateInstance(form,flags,null,new object[]{backend,false},null);
        view=(Window)Prop(ui,"Window");
        view.WindowStartupLocation=WindowStartupLocation.Manual;view.Left=view.Top=-15000;
        view.ShowActivated=view.ShowInTaskbar=false;
        if(storage!=null){
            var settings=Field(ui,"studio");
            var pref=settings.GetType().GetProperty("Performance",flags);
            pref.SetValue(settings,Enum.Parse(pref.PropertyType,mode=="Prior"?"Balanced":mode),null);
        }
        double rendered=-1;
        view.ContentRendered+=delegate{if(rendered<0)rendered=start+begin.Elapsed.TotalMilliseconds;};
        view.Show();Wait(ui);
        var list=(ListBox)view.FindName("AdapterList");
        Mark("HomeMs",start+begin.Elapsed.TotalMilliseconds);
        var dashboard=view.FindName("Dashboard") as RadioButton;
        if(mode!="Original" && mode!="Prior"){
            if(dashboard==null || dashboard.IsChecked!=true || !dashboard.IsVisible || Field(ui,"currentPath")==null ||
                !((Button)view.FindName("CheckExit")).IsEnabled || Field(ui,"connection")!=null)
                throw new InvalidDataException("Local overview not ready, or unsolicited probe");
            var watch=Stopwatch.StartNew();
            ((RadioButton)view.FindName("Devices")).IsChecked=true;
            Layout();
            Mark("EnterDeskMs",watch.Elapsed.TotalMilliseconds);
        }else Mark("EnterDeskMs",0);
        if(list.Items.Count==0 || !list.IsEnabled || !list.IsVisible || rendered<0)throw new InvalidDataException("Inventory was not usable");
        Mark("ClrMs",start);Mark("RenderMs",rendered);
        Mark("ReadyMs",start+begin.Elapsed.TotalMilliseconds);
        Mark("AdapterCount",list.Items.Count);
        var selected=list.Items.Cast<object>().Where(a=>(bool)Field(a,"HasIPv4") && (bool)Prop(a,"Online"))
            .OrderByDescending(a=>(string)Field(a,"IPv6Binding")=="Enabled").ThenBy(a=>(int)Int32.Parse((string)Field(a,"Index"))).First();
        row["Device"]=Digest(Prop(selected,"Id").ToString());
        var select=Stopwatch.StartNew();
        var alternate=list.Items.Cast<object>().FirstOrDefault(x=>x!=selected && x!=list.SelectedItem);
        if(alternate!=null){list.SelectedItem=alternate;Layout();select.Restart();}
        list.SelectedItem=selected;Layout();
        Mark("SelectMs",select.Elapsed.TotalMilliseconds);
        if(args[3]=="Resources"){
            row["Values"]=Digest(String.Join("|",list.Items.Cast<object>().Select(a=>String.Join(":",Prop(a,"Id"),
                Prop(a,"State"),Prop(a,"IPv4"),Prop(a,"Gateway"),Prop(a,"Metric"))).OrderBy(x=>x,StringComparer.Ordinal)));
            WaitSeconds(6);Idle(300,true);
        }
        else{
            ReadFirst("");
            if(args[3]=="Idle")Idle(120,false);
        }
        var last=Worker();
        int pid=last!=null && !last.HasExited?last.Id:0;
        view.Close();app.Shutdown();
        if(pid!=0)try{
            using(var child=Process.GetProcessById(pid))if(!child.WaitForExit(4000))throw new InvalidDataException("Idle worker did not exit");
        }catch(ArgumentException){}
        if(Directory.Exists(home) || dir.GetFileSystemInfos().Length!=1)throw new InvalidDataException("Unexpected records on a read");
    }
    [STAThread] public static int Main(string[] args)
    {
        try{
            Test(args);
            Console.WriteLine(String.Join(",",row.Select(x=>x.Key+"="+x.Value)));return 0;
        }catch(Exception ex){
            Exception root=ex.GetBaseException();
            Console.WriteLine("FAIL "+root.GetType().Name+" "+(root is InvalidDataException || root is MissingFieldException?root.Message:"")+
                " "+String.Join(" ",new StackTrace(root).GetFrames().Where(f=>f.GetMethod().DeclaringType==typeof(AppTiming)).Select(f=>f.GetMethod().Name)));
            return 1;
        }
    }
}
