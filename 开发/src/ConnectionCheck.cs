using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

// System paths depend on the destination. Selecting an adapter never sets an exit.
internal sealed class SystemPathView
{
    internal string Name,Detail,Signature,Address,Gateways,Scope;
    internal Guid? Device;
    internal bool Linked;
    internal static SystemPathView Read(Adapter[] cards,bool demo)
    {
        if(demo){
            var first=cards.FirstOrDefault(a=>a.Online && a.Recommended)??cards.FirstOrDefault(a=>a.Online);
            if(first==null)return Empty();
            return new SystemPathView{Name=first.Name,Detail="示例选路 · 仅供演示",Signature="demo/"+first.Id+"/"+first.Gateway,
                Device=first.Id,Address=first.IPv4,Gateways=first.Gateway,Scope=first.Index,Linked=true};
        }
        var rows=ExitRow.Targets(ExitRow.Defaults).Select(ip=>new{Target=ip,Path=ExitRow.Actual(ip,null,false)}).ToArray();
        var active=rows.Where(x=>x.Path!=null).Select(x=>x.Path).ToArray();
        if(active.Length==0)return Empty();
        var indices=active.Select(x=>x.Index).Distinct().ToArray();
        var candidates=indices.Length==1?cards.Where(x=>x.Index==indices[0].ToString()).ToArray():new Adapter[0];
        Adapter adapter=candidates.Length==1?candidates[0]:null;
        var lines=rows.Select(x=>{
            if(x.Path==null)return x.Target+" → 无路由";
            string ix=x.Path.Index.ToString();
            var matches=cards.Where(c=>c.Index==ix).ToArray();
            string via=matches.Length==1?matches[0].Name:"接口 "+ix;
            return x.Target+" → "+via+"   "+x.Path.Source+"   下一跳 "+x.Path.Hop;
        });
        var next=adapter==null?new string[0]:active.Where(x=>x.Hop!=null && !x.Hop.Equals(IPAddress.Any) && !x.Hop.Equals(IPAddress.IPv6Any))
            .Select(x=>x.Hop.ToString()).Distinct().ToArray();
        return new SystemPathView{
            Name=adapter!=null?adapter.Name:indices.Length>1?"多条路径":"接口 "+indices[0],
            Address=adapter==null?"":(active[0].Source==null?adapter.IPv4:active[0].Source.ToString()),
            Device=adapter==null?(Guid?)null:adapter.Id,Linked=true,Scope=adapter==null?"":adapter.Index,Gateways=String.Join(",",next),
            Detail="按代表性目标查询本机路由。不同目标可能使用不同出口。\n"+String.Join("\n",lines),
            Signature=String.Join("|",rows.Select(x=>x.Path==null?"-":x.Path.Index+"/"+x.Path.Source+"/"+x.Path.Hop+"/"+x.Path.Length))+
                (adapter==null?"":"/"+adapter.Id+"/"+adapter.Name+"/"+adapter.State)
        };
    }
    private static SystemPathView Empty()
    {
        return new SystemPathView{Name="无可用路径",Detail="没有找到代表性目标的可用路由。仅连接内网时可能属于正常现象。",Signature="none",Address="",Scope="",Gateways=""};
    }
}
internal sealed class ConnectionCheck
{
    internal readonly DateTime At;
    internal readonly SystemPathView Path;
    internal readonly string Title,Note,Gateway,Dns,Web,Details;
    internal readonly bool Issue;
    internal const string Consent="仅点击检查时，才会探测当前出口网关、系统 DNS 与微软 HTTP / HTTPS 测试站点。不会修改设置。";
    private ConnectionCheck(SystemPathView path,string title,string note,string gateway,string dns,string web,bool issue,string details)
    {
        At=DateTime.Now;Path=path;Title=title;Note=note;Gateway=gateway;Dns=dns;Web=web;Issue=issue;
        Details=At.ToString("yyyy-MM-dd HH:mm:ss")+"    "+title+"\r\n"+note+"\r\n\r\n"+path.Detail+"\r\n\r\n"+details;
    }
    internal static ConnectionCheck Summarize(SystemPathView path,int gatewayCount,ProbeLine[] results)
    {
        // ProbeSet emits gateway results (or one explicit empty slot), system DNS,
        // then HTTP and HTTPS. No custom comparator is used on this page.
        int system=Math.Max(1,gatewayCount);
        if(results==null || results.Length!=system+3 || results.Any(x=>x==null))
            throw new InvalidOperationException("检查返回的项目不完整，请重试。");
        bool gateway=gatewayCount!=0 && results.Take(system).Any(p=>p.Issue);
        bool dns=results[system].Issue,http=results[system+1].Issue,https=results[system+2].Issue;
        string access=http&&https?"未通过":http||https?"部分可达":"测试站点可达";
        string title=dns?"系统 DNS 未返回地址":http&&https?"未能验证网页访问":http?"请核对网页认证":https?"HTTPS 测试未通过":
            gateway?"网关响应不稳定":"测试站点可达";
        string note=dns?"请核对 DNS 和系统选路。":http||https?"站点限制、网络认证或系统时间都可能影响结果。":
            gateway?"网页测试成功。部分网关可能限制了 ICMP 回应。":"只表示本次微软站点测试结果，不代表所有网站。";
        return new ConnectionCheck(path,title,note,gatewayCount==0?"未验证":gateway?"需核对":"有回应",dns?"未通过":"返回地址",access,
            dns||http||https||gateway,String.Join("\r\n",results.Select(x=>x.Text)));
    }
    internal static async Task<ConnectionCheck> Run(SystemPathView path,bool demo,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!path.Linked)return new ConnectionCheck(path,"未找到系统出口","先查看网卡是否已连接，再核对路由。","未验证","未验证","未验证",true,
            "没有执行外部探测。此结果不代表局域网资源不可用。");
        if(demo){
            await Task.Delay(130,token);
            return Summarize(path,1,new[]{new ProbeLine("网关   4 次回应，平均 3 ms",""),
                new ProbeLine("系统 DNS   示例域名未返回地址","",true),new ProbeLine("HTTP   无法确认访问","",true),
                new ProbeLine("HTTPS   无法确认访问","",true)});
        }
        int scope;Int32.TryParse(path.Scope,out scope);
        int count=ProbeSet.Addresses(path.Gateways,scope).Take(3).Count();
        ProbeLine[] lines=await Task.WhenAll(ProbeSet.Run(path.Gateways,"",path.Scope,false,false,token));
        token.ThrowIfCancellationRequested();
        return Summarize(path,count,lines);
    }
}
