using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.IO;

internal static class NativeChecks
{
    static void Check(bool ok,string why) { if (!ok) throw new InvalidDataException(why); }
    static int Main(string[] args)
    {
        try {
            var sw=Stopwatch.StartNew();
            var rows=Adapter.ParseInventory(NativeInventory.Read(null,CancellationToken.None).Out);
            var ids=rows.Select(x=>x.Id).ToArray();
            Console.WriteLine("Cold read: {0} devices in {1} ms.",ids.Length,sw.ElapsedMilliseconds);
            sw.Restart();
            var check=NativeInventory.Read(ids,CancellationToken.None);
            Console.WriteLine("Fresh batch {0} ms: {1}",sw.ElapsedMilliseconds,check.Out.Split('\n').Last());
            if (args.Length==0) return 0;
            NativeInventory.CompareBindings();
            var app=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var type=app.GetType("NetworkBackend",true);
            var op=app.GetType("Operation",true);
            var old=Activator.CreateInstance(type,true);
            Func<object,string> unwrap=r=>{
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                Check((int)r.GetType().GetProperty("Code",flags).GetValue(r,null)==0,"Baseline error.");
                return ((string)r.GetType().GetField("Out",flags).GetValue(r)).Trim();
            };
            var source=unwrap(type.GetMethod("Run").Invoke(old,new object[]{Enum.Parse(op,"Inventory"),null,"",null,null}));
            var before=Adapter.ParseInventory(source);
            Check(ids.Length==before.Count && ids.OrderBy(x=>x).SequenceEqual(before.Select(x=>x.Id).OrderBy(x=>x)),"Device set differs.");
            int mismatches=0;
            foreach(var a in before) {
                var b=rows.Single(x=>x.Id==a.Id);
                var diff=new List<string>();
                foreach(var f in typeof(Adapter).GetFields()) if(!Object.Equals(f.GetValue(a),f.GetValue(b))) diff.Add(f.Name);
                foreach(var p in typeof(Adapter).GetProperties()) if(!Object.Equals(p.GetValue(a,null),p.GetValue(b,null))) diff.Add(p.Name);
                if(diff.Count>0) { mismatches++; Console.WriteLine("Mismatch at {0} in {1}",before.IndexOf(a),String.Join(",",diff)); }
            }
            var baseline=unwrap(type.GetMethod("RunBatch").Invoke(old,new object[]{Enum.Parse(op,"Check"),ids,null}));
            var left=baseline.Replace("\r","").Split('\n');
            var right=check.Out.Replace("\r","").Split('\n');
            Console.WriteLine("Total differences: {0} devices; {1}/{2} report lines identical.",mismatches,left.Zip(right,(l,r)=>l==r).Count(x=>x),left.Length);
            Check(mismatches==0 && left.SequenceEqual(right),"Native comparison did not pass.");
            return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex.GetBaseException().GetType().Name+" "+ex.GetBaseException().Message+"\n"+ex.GetBaseException().StackTrace); return 1; }
    }
}

internal static partial class NativeInventory
{
    internal static void CompareBindings()
    {
        var cards=Devices();
        var reference=ProviderBindings(cards);
        for(int round=0;round<4;round++){
            var watch=Stopwatch.StartNew();
            var states=NativeBindings.TryRead();
            long time=watch.ElapsedMilliseconds;
            if(states==null)throw new InvalidDataException("INetCfg unavailable.");
            int different=0, missing=0, conflicts=0;
            foreach(var card in cards){
                NativeBindings.Row item;
                if(!states.TryGetValue(card.Guid,out item)){missing++;continue;}
                var expected=reference[card.Guid];
                if(expected.IPv4!=item.IPv4 || expected.IPv6!=item.IPv6) different++;
                if(!ConsistentBinding(card,2,item.IPv4) || !ConsistentBinding(card,23,item.IPv6)) {
                    conflicts++;
                    if(round==0)Console.WriteLine("Cross-check mismatch: hidden={0}, v4={1}, v6={2}, check4={3}, check6={4}",
                        card.Hidden,item.IPv4,item.IPv6,ConsistentBinding(card,2,item.IPv4),ConsistentBinding(card,23,item.IPv6));
                }
            }
            Console.WriteLine("INetCfg {0} ms, {1} devices. {2} different, {3} missing, {4} IP Helper conflicts.",time,cards.Count,different,missing,conflicts);
            if(missing+different!=0)throw new InvalidDataException("Binding comparison failed.");
            if(CompleteBindings(cards,states)!=(conflicts==0))throw new InvalidDataException("Expected fallback on inconsistent bindings.");
            states.Remove(cards[0].Guid);
            if(CompleteBindings(cards,states) || CompleteBindings(cards,null))throw new InvalidDataException("Incomplete states should use provider.");
        }
    }
}
