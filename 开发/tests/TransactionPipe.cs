using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

internal static class TransactionPipe
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException(message);
    }
    private static void Round(string decision)
    {
        var folder=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Check(folder.Name.StartsWith("fixture-"),"Only a fresh fixture directory is allowed.");
        var state=Path.Combine(folder.FullName,"simulated-state.txt");
        File.WriteAllText(state,"absent");
        using(var client=new CenterTransport()) {
            var request=new CenterRequest("Preview","Port"){
                Seconds=decision=="timeout"?15:decision=="keep"?120:decision=="revert"?60:30
            };
            request.Fields.Add("Listen","127.0.0.1");
            request.Fields.Add("Port","31017");
            request.Fields.Add("Remote","192.0.2.1");
            request.Fields.Add("Other","80");
            request.Fields.Add("Rule","set");
            var preview=client.Send(request,null);
            Check(preview.Reversible && preview.Command.Contains("add v4tov4") && File.ReadAllText(state)=="absent","Preview touched state or was incomplete.");
            request.Mode="Apply"; request.Stamp=preview.Stamp;
            var timer=new Stopwatch();
            var result=client.Send(request,wait=>{
                timer.Start();
                Check(wait.Seconds==request.Seconds && wait.Hint=="模拟连接" && File.ReadAllText(state)=="set","No verified change before the wait.");
                Check(!client.Cancel(),"Write worker should not be cancellable.");
                if(decision=="close") client.Dispose();
                else if(decision!="timeout") {
                    Check(client.Decide(decision=="keep"),"Decision rejected.");
                    Check(!client.Decide(true),"A duplicate reply was accepted.");
                }
            });
            long ms=timer.ElapsedMilliseconds;
            Check(timer.IsRunning && (decision!="timeout" || ms>=request.Seconds*1000-150 && ms<request.Seconds*1000+9000),"Invalid deadline.");
            bool keep=decision=="keep";
            Check(result.Status==(keep?"已核实":"已回滚") && File.ReadAllText(state)==(keep?"set":"absent"),"State mismatch.");
            string record=Path.Combine(folder.FullName,"logs","config-changes",result.Token);
            Check(new[]{"before.dat","result.dat"}.All(n=>File.Exists(Path.Combine(record,n))),"Missing receipt.");
            Console.WriteLine("{0}: {1} ({2} ms after prompt).",decision,result.Status,ms);
        }
    }
    public static int Main(string[] args)
    {
        try {
            Round("keep"); Round("revert"); Round("close");
            if(args.Contains("timeout")) Round("timeout");
            return 0;
        } catch(Exception e) {Console.Error.WriteLine(e.ToString());return 1;}
    }
}
