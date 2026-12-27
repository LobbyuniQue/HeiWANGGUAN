using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// Read-only integration test for the actual WPF view and backend. This runs
// under the caller's account, never requests elevation or approves a change.
internal static class ReleaseWindow
{
    private static void Idle(Window view)
    {
        view.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate {}));
        view.UpdateLayout();
    }
    private static void Wait(Window view,object ui)
    {
        Idle(view);
        Task task=(Task)ui.GetType().GetProperty("Current",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(ui,null);
        var clock=Stopwatch.StartNew();
        while(task!=null && !task.IsCompleted && clock.ElapsedMilliseconds<80000) {
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
            timer.Tick+=delegate {timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);
        }
        if(task==null || !task.IsCompleted)throw new InvalidDataException("No completed operation in "+ui.GetType().Name+(task==null?" (missing task)":" (timed out)"));
        task.GetAwaiter().GetResult();
        Idle(view);
    }
    private static void Click(Window view,string name)
    {
        if(!new[]{"Guide","CloseReport","Configure","Cancel","RefreshAdapters","Read","Capture","Decline","Preview","Find","CloseSearch","Center","Back"}.Contains(name)) throw new ArgumentException("Read-only buttons only.");
        var b=(Button)view.FindName(name);
        if(!b.IsEnabled || !b.IsVisible) throw new InvalidDataException("Unavailable "+name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Idle(view);
    }
    private static void Center(Assembly asm,Window view,object ui,object selection)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=asm.GetType("CenterForm",true);
        Click(view,"Center");
        object window=ui.GetType().GetField("activeCenter",flags).GetValue(ui);
        if(window==null)throw new InvalidDataException("Embedded configuration workspace unavailable.");
        var center=(Window)type.GetProperty("Window",flags).GetValue(window,null);
        if(center.IsVisible || Window.GetWindow((FrameworkElement)center.FindName("CenterRoot"))!=view)
            throw new InvalidDataException("Workspace must share the existing window.");
        Wait(view,window);
        var input=(System.Collections.IDictionary)type.GetField("inputs",flags).GetValue(window);
        var sections=(ListBox)center.FindName("Sections");
        if(sections.Items.Count!=24 || !((Button)center.FindName("Capture")).IsEnabled) throw new InvalidDataException("Configuration menu or adapter missing.");
        Click(center,"Capture"); Wait(center,window);
        if(!((Grid)center.FindName("Decision")).IsVisible || !((TextBox)center.FindName("DecisionText")).Text.Contains("IPv4"))
            throw new InvalidDataException("No snapshot preview.");
        Click(center,"Decline");
        sections.SelectedIndex=1; Wait(center,window);
        if(((ListBox)center.FindName("Rows")).Items.Count<1) throw new InvalidDataException("No route rows.");
        sections.SelectedIndex=3; Wait(center,window);
        if(((ListBox)center.FindName("Rows")).Items.Count!=10) throw new InvalidDataException("Protocol scope regression.");
        sections.SelectedIndex=10; Idle(center); Click(center,"Read"); Wait(center,window);
        if(String.IsNullOrWhiteSpace(((TextBox)center.FindName("Detail")).Text)) throw new InvalidDataException("No local diagnostics.");
        if(((DataGrid)input["_ProbeTable"]).Items.Count<5)throw new InvalidDataException("Structured local diagnosis is incomplete.");
        sections.SelectedIndex=11; Wait(center,window);
        if(((Button)center.FindName("Preview")).IsEnabled || (bool)type.GetProperty("Changed",flags).GetValue(window,null))
            throw new InvalidDataException("History controls or write flag were incorrect.");
        sections.SelectedIndex=12;Wait(center,window);
        if(((Button)center.FindName("Preview")).IsEnabled)throw new InvalidDataException("Empty snapshot must not be actionable.");
        sections.SelectedIndex=13;Idle(center);Click(center,"Read");Wait(center,window);
        var current=type.GetField("measured",flags).GetValue(window);
        if(current==null || String.IsNullOrWhiteSpace(Convert.ToString(current.GetType().GetField("Routes",flags).GetValue(current))))
            throw new InvalidDataException("Native traffic sample missing.");
        if(current.GetType().GetField("Connections",flags).GetValue(current)==null)throw new InvalidDataException("Native TCP statistics missing.");
        Click(center,"Read");Idle(center);
        sections.SelectedIndex=14;Wait(center,window);
        int presetCount=((ListBox)center.FindName("Rows")).Items.Count;
        if(presetCount>0) {
            ((ListBox)center.FindName("Rows")).SelectedIndex=0;Idle(center);
            if(!((TextBox)center.FindName("Detail")).Text.StartsWith("https://"))throw new InvalidDataException("DoH template missing.");
        }
        sections.SelectedIndex=15;Idle(center);Click(center,"Read");Wait(center,window);
        if(!((TextBox)center.FindName("Detail")).Text.Contains("预演"))throw new InvalidDataException("No local system routes.");
        sections.SelectedIndex=16;Idle(center);
        var get=type.GetMethod("Get",flags,null,new[]{typeof(string)},null);
        if((string)get.Invoke(window,new object[]{"Scope"})!="local")throw new InvalidDataException("Expected local-only quality mode.");
        Click(center,"Read");Wait(center,window);
        var detail=(TextBox)center.FindName("Detail");
        if(!detail.Text.Contains("接收错误") && !detail.Text.Contains("网卡不支持"))throw new InvalidDataException("No interface quality counters.");
        sections.SelectedIndex=17;Idle(center);
        type.GetMethod("LocalResolvers",flags).Invoke(window,null);Wait(center,window);
        if(!((Button)center.FindName("Read")).IsEnabled)throw new InvalidDataException("DNS tools unavailable.");
        sections.SelectedIndex=18;Idle(center);Click(center,"Read");Wait(center,window);
        sections.SelectedIndex=19;Idle(center);Click(center,"Read");Wait(center,window);
        var scopes=(ListBox)center.FindName("Rows");
        if(scopes.Items.Count!=10)throw new InvalidDataException("Expected 10 proxy scopes.");
        for(int i=0;i<10;i++){scopes.SelectedIndex=i;Idle(center);}
        sections.SelectedIndex=20;Wait(center,window);Click(center,"Read");Wait(center,window);
        if(((Button)center.FindName("Preview")).IsEnabled || (bool)type.GetProperty("Changed",flags).GetValue(window,null))
            throw new InvalidDataException("Empty bundle or write flag was incorrect.");
        sections.SelectedIndex=21;Idle(view);Click(center,"Read");Wait(view,window);
        if(((DataGrid)input["_Sockets"]).Items.Count==0)throw new InvalidDataException("Native endpoint table empty.");
        sections.SelectedIndex=22;Idle(view);Click(center,"Read");Wait(view,window);
        if(scopes.Items.Count!=12 || (bool)type.GetProperty("Changed",flags).GetValue(window,null))
            throw new InvalidDataException("Incomplete adapter capability list or unexpected write.");
        int supported=scopes.Items.Cast<object>().Count(x=>((System.Collections.IDictionary)x.GetType().GetProperty("Values").GetValue(x,null)).Count>0);
        Console.WriteLine("Read-only adapter settings: {0} with verifiable initial values, {1} read only.",supported,12-supported);
        sections.SelectedIndex=23;Idle(view);Click(center,"Read");Wait(view,window);
        if(((Button)center.FindName("Preview")).IsEnabled)throw new InvalidDataException("No wireless profile explicitly selected.");
        Click(center,"Find");((TextBox)center.FindName("CommandFilter")).Text="CIDR";Idle(center);
        if(((ListBox)center.FindName("CommandList")).Items.Count!=1)throw new InvalidDataException("Unable to find route tools.");
        Click(center,"CloseSearch");
        Click(center,"Back");Wait(view,ui);
        if(!((Grid)view.FindName("Root")).IsVisible || ((ContentControl)view.FindName("Workspace")).IsVisible)
            throw new InvalidDataException("Failed to return to overview.");
        Console.WriteLine("Read-only integrated links: snapshots, monitor sample (Ping off), DoH ({0} presets) and command search.",presetCount);
        Console.WriteLine("Production WPF center: 24 entries including wireless preference read, actual embedded workspace, adapter options and endpoints, paths, quality, local resolvers, cache, proxy scopes, bundles, capture/cancel, routes, 10 protocol rows, local diagnostics and empty history passed.");
    }
    [STAThread] public static int Main(string[] args)
    {
        try {
            var dir=new DirectoryInfo(args[0]);
            if (!dir.Parent.Name.StartsWith("release-",StringComparison.Ordinal) || dir.GetFileSystemInfos().Length!=1)
                throw new InvalidDataException("Expected fresh EXE-only directory.");
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var asm=Assembly.LoadFrom(Path.Combine(dir.FullName,"HeiWANGGUAN.exe"));
            var storage=asm.GetType("AppStorage",args.Length!=2 || args[1]!="timing");
            if(storage!=null){
                var home=storage.GetField("home",BindingFlags.NonPublic|BindingFlags.Static);
                string fixture=Path.Combine(dir.Parent.FullName,"view-"+Guid.NewGuid().ToString("N").Substring(0,8));
                home.SetValue(null,fixture);
                if((string)home.GetValue(null)!=fixture)throw new InvalidOperationException("Failed to isolate data home.");
            }
            var backend=Activator.CreateInstance(asm.GetType("NetworkBackend",true),true);
            var form=asm.GetType("NetworkForm",true);
            var watch=Stopwatch.StartNew();
            var ui=Activator.CreateInstance(form,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{backend,false},null);
            var view=(Window)form.GetProperty("Window").GetValue(ui,null);
            view.WindowStartupLocation=WindowStartupLocation.Manual;
            view.Left=-15000;view.Top=-15000;view.ShowActivated=false;view.ShowInTaskbar=false;
            var body=(Grid)view.FindName("Body");
            var dashboard=(RadioButton)view.FindName("Dashboard");
            bool economy=args.Length==2 && args[1]=="eco";
            bool flash=false,laidOut=false;
            var flags=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
            if(economy){
                var studio=form.GetField("studio",flags).GetValue(ui);
                var mode=studio.GetType().GetProperty("Performance",flags);
                mode.SetValue(studio,Enum.Parse(mode.PropertyType,"Eco"),null);
                body.LayoutUpdated+=delegate{
                    if(!body.IsVisible && body.IsArrangeValid && body.ActualWidth>0 && body.ActualHeight>0)
                        laidOut=true;
                };
            }
            body.IsVisibleChanged+=delegate{if(body.IsVisible && dashboard.IsChecked==true)flash=true;};
            view.Show(); Wait(view,ui);
            var deadline=Stopwatch.StartNew();
            do{
                var frame=new DispatcherFrame();
                var pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
                pulse.Tick+=delegate{pulse.Stop();frame.Continue=false;};
                pulse.Start();Dispatcher.PushFrame(frame);
            }while(deadline.ElapsedMilliseconds<450);
            Idle(view);
            var path=form.GetField("currentPath",BindingFlags.NonPublic|BindingFlags.Instance);
            var result=form.GetField("connection",BindingFlags.NonPublic|BindingFlags.Instance);
            if(path.GetValue(ui)==null || result.GetValue(ui)!=null || flash || body.Visibility!=Visibility.Collapsed ||
                dashboard.IsChecked!=true || !dashboard.IsVisible || ((ListBox)view.FindName("AdapterList")).IsVisible)
                throw new InvalidDataException("Unexpected view or test during startup.");
            Console.WriteLine("Overview queried local routes. No external check or workstation flash.");
            var list=(ListBox)view.FindName("AdapterList");
            if (list.Items.Count==0) throw new InvalidDataException("Empty initial inventory.");
            if(economy){
                var worker=form.GetField("workChannel",flags);
                if(!laidOut || worker.GetValue(ui)!=null)
                    throw new InvalidDataException("Eco must prepare the hidden layout without opening a query channel.");
                ((RadioButton)view.FindName("Devices")).IsChecked=true;
                Idle(view);
                if(!list.IsVisible || !list.IsEnabled || !list.IsArrangeValid || worker.GetValue(ui)!=null)
                    throw new InvalidDataException("Eco workbench did not stay usable without a query channel.");
                Console.WriteLine("Eco workbench prepared out of view. No query channel before a read.");
                view.Close();app.Shutdown();
                if(dir.GetFileSystemInfos().Length!=1)throw new InvalidDataException("Eco startup created files.");
                return 0;
            }
            if(args.Length==2 && args[1]=="timing") {
                Console.WriteLine("{0} Window {1} ms, {2} adapters",asm.GetName().Version,watch.ElapsedMilliseconds,list.Items.Count);
                view.Close();app.Shutdown();
                if(dir.GetFileSystemInfos().Length!=1) throw new InvalidDataException("Startup created files.");
                return 0;
            }
            Console.WriteLine("WPF form creation to populated device list: {0} ms",watch.ElapsedMilliseconds);
            Click(view,"Guide");
            if(!((TextBox)view.FindName("ReportText")).Text.Contains("单卡协议设置")) throw new InvalidDataException("Guide not embedded.");
            Click(view,"CloseReport");
            if(((RadioButton)view.FindName("Dashboard")).IsChecked!=true)throw new InvalidDataException("Overview not visible at startup.");
            ((RadioButton)view.FindName("Devices")).IsChecked=true;Idle(view);
            var candidates=list.Items.Cast<object>().Where(a=>(bool)a.GetType().GetField("HasIPv4").GetValue(a));
            var selection=candidates.OrderByDescending(a=>(string)a.GetType().GetField("IPv6Binding").GetValue(a)=="Enabled")
                .ThenByDescending(a=>(bool)a.GetType().GetProperty("Online").GetValue(a,null)).First();
            list.SelectedItem=selection;Idle(view);
            Click(view,"Configure");Wait(view,ui);
            var choice=(ComboBox)view.FindName("ProtocolChoice");
            if(!choice.IsVisible || choice.Items.Count!=6) throw new InvalidDataException("Protocol selection was not displayed.");
            int count=0;
            for(int i=0;i<choice.Items.Count;i++){
                choice.SelectedIndex=i;Idle(view);
                var item=choice.SelectedItem;
                if(string.IsNullOrEmpty((string)item.GetType().GetProperty("Error").GetValue(item,null))) count++;
            }
            if(count==0) throw new InvalidDataException("No applicable settings on selected adapter.");
            Click(view,"Cancel");
            Click(view,"RefreshAdapters"); Wait(view,ui);
            if (list.SelectedItem==null || list.Items.Count==0 ||
                !selection.GetType().GetProperty("Id").GetValue(selection,null).Equals(list.SelectedItem.GetType().GetProperty("Id").GetValue(list.SelectedItem,null))) throw new InvalidDataException("Selection was not retained.");
            Console.WriteLine("Production WPF: {0} adapters, {1} applicable protocol rows. Open guide, select, preview, cancel and refresh passed.",list.Items.Count,count);
            Center(asm,view,ui,list.SelectedItem);
            const BindingFlags internalMethods=BindingFlags.Instance|BindingFlags.NonPublic;
            var menu=form.GetField("trayMenu",internalMethods);
            using(var popup=(IDisposable)Activator.CreateInstance(menu.FieldType)){
                menu.SetValue(ui,popup);
                var rebuild=form.GetMethod("RebuildTray",internalMethods);
                for(int i=0;i<5;i++)rebuild.Invoke(ui,null);
                var commands=(System.Collections.ICollection)menu.FieldType.GetProperty("Items").GetValue(popup,null);
                if(commands.Count<8)throw new InvalidDataException("Incomplete tray shortcuts.");
                Console.WriteLine("Tray menu rebuilt five times without displaying or applying any shortcut.");
                menu.SetValue(ui,null);
            }
            view.Close();app.Shutdown();
            if(dir.GetFileSystemInfos().Length!=1) throw new InvalidDataException("Read-only preview generated unexpected files.");
            return 0;
        } catch(Exception e) {
            Console.Error.WriteLine(e.GetBaseException() is InvalidDataException?e.GetBaseException().Message:e.GetBaseException().GetType().Name);
            return 1;
        }
    }
}
