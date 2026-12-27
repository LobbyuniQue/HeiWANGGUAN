using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class CenterForm
{
    private string proxyNotes="";
    private TextBlock proxyScope;
    private void ProxyTools()
    {
        proxyScope=Caption("点击读取，再从列表选择要核对的范围。");fields.Children.Add(proxyScope);
        fields.Children.Add(Field("Manual","手动代理","off","off=关闭手动代理|on=启用手动代理"));
        fields.Children.Add(Field("Server","代理服务器","",null,"例如 127.0.0.1:7890，或 http=host:port;https=host:port。请勿输入凭证。"));
        fields.Children.Add(Field("Bypass","绕过列表","",null,"使用分号分隔，例如 localhost;127.*;<local>"));
        fields.Children.Add(Field("AutoDetect","自动检测设置","off","on=启用|off=关闭"));
        fields.Children.Add(Field("UsePac","使用自动配置脚本","off","on=启用|off=关闭"));
        fields.Children.Add(Field("Pac","PAC 脚本 URL","",null,"仅接受可信的 HTTP 或 HTTPS 地址，不带账号、参数或片段。工具不会执行脚本。"));
        fields.Children.Add(Field("EnvType","环境变量操作","Absent","String=写入字符串|ExpandString=写入可展开字符串|Absent=移除此变量"));
        fields.Children.Add(Field("EnvValue","变量内容","",null,"无凭据的代理地址，例如 http://127.0.0.1:7890。NO_PROXY 使用绕过列表。"));
        C<ComboBox>("EnvType").SelectionChanged+=delegate{inputs["EnvValue"].IsEnabled=Get("EnvType")!="Absent";};
        ProxyInspector();
        ShowProxyRow(null);
    }
    private void ShowProxyRow(CenterItem item)
    {
        bool valid=item!=null && item.Values.Count>0;
        string layer=valid?item.Get("Layer"):"";
        bool web=layer=="Lan" || layer=="Http";
        foreach(var key in new[]{"Manual","Server","Bypass"})Toggle(key,web);
        foreach(var key in new[]{"AutoDetect","UsePac","Pac"})Toggle(key,layer=="Lan");
        foreach(var key in new[]{"EnvValue","EnvType"})Toggle(key,valid && !web);
        inputs["_ProxySave"].IsEnabled=valid;
        inputs["_ProxyTest"].IsEnabled=valid && item.Get("Manual")=="on";
        inputs["_PacTest"].IsEnabled=valid && layer=="Lan" && item.Get("Pac")!="";
        proxyScope.Text=item==null?"选择一项后显示完整设置。":item.Title;
        if(valid){
            Populate(item.Values);inputs["EnvValue"].IsEnabled=Get("EnvType")!="Absent";
            if(layer=="Http")proxyScope.Text+="    仅管理 WinHTTP 默认静态代理，关闭时会清空服务器和绕过列表。";
        }
        Detail((item==null?"":item.Detail+"\r\n\r\n")+proxyNotes);
    }
    private void LoadProxy(CenterReply reply)
    {
        proxyNotes=reply.Detail;
        var layers=ProxySignals.Describe(reply.Items,demo).ToArray();
        FillTable(C<DataGrid>("_ProxyGrid"),layers);
        loading=true;
        try{rows.ItemsSource=reply.Items;rows.SelectedIndex=-1;rows.MaxHeight=225;}
        finally{loading=false;}
        ShowProxyRow(null);
        Visible("ListBoxPanel",reply.Items.Length>0);Text("ListLabel","配置范围 · 一次更改一项");
    }
    private void ProxyRequest(CenterRequest req,CenterItem item)
    {
        req.Fields.Clear();
        if(item==null)return;
        req.Revision=item.Extra("Revision");
        foreach(var value in item.Values){
            if(value.Key=="Layer" || value.Key=="EnvName" || value.Key=="Direct")req.Fields[value.Key]=value.Value;
            else req.Fields[value.Key]=Get(value.Key);
        }
    }
}

internal sealed class ProxySignals
{
    public string Scope {get;set;}
    public string State {get;set;}
    public string Details {get;set;}
    internal static IEnumerable<ProxySignals> Describe(CenterItem[] items,bool demo)
    {
        var lan=items.FirstOrDefault(x=>x.Get("Layer")=="Lan");
        var http=items.FirstOrDefault(x=>x.Get("Layer")=="Http");
        if(lan!=null && http!=null) {
            bool enabled=lan.Get("Manual")=="on",win=http.Get("Manual")=="on";
            bool same=enabled==win && (!enabled || lan.Get("Server")==http.Get("Server") && lan.Get("Bypass")==http.Get("Bypass"));
            yield return new ProxySignals{Scope="Windows / WinHTTP",State=same?"手动项一致":"存在差异",
                Details="用户代理 "+(enabled?"开启":"关闭")+" · WinHTTP "+(win?"开启":"关闭")+(lan.Get("UsePac")=="on"?" · 用户 PAC 已启用":"")};
        }
        if(lan!=null && (lan.Get("Manual")=="off" && lan.Get("Server")!="" || lan.Get("UsePac")=="off" && lan.Get("Pac")!=""))
            yield return new ProxySignals{Scope="未启用项",State="保留旧值",Details="仍保存关闭的代理地址或 PAC 地址，未据此判定代理在用。"};
        foreach(string key in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","NO_PROXY"}){
            var user=items.FirstOrDefault(x=>x.Get("EnvName")==key && x.Get("Layer")=="User");
            var machine=items.FirstOrDefault(x=>x.Get("EnvName")==key && x.Get("Layer")=="Machine");
            if(user==null || machine==null)continue;
            string source=user.Get("EnvType")!="Absent"?"用户":machine.Get("EnvType")!="Absent"?"系统":"未设置";
            string current=demo?"":Environment.GetEnvironmentVariable(key)??"";
            var expected=source=="用户"?user:machine;
            bool equal=current==expected.Get("EnvValue");
            yield return new ProxySignals{Scope=key,State=equal?"现值一致":"存在差异",Details="预期来源 · "+source+
                (equal?"，与本进程的值一致。":"。进程继承、变量展开或启动环境可能不同。")};
        }
    }
    internal static Uri ValidPac(string value)
    {
        Uri uri;
        if(value.Length>2000 || Regex.IsMatch(value,@"[\s\\@?#\p{Cc}\p{Cf}]|(?i:password|token|secret|api[_-]?key)\s*=") ||
            !Uri.TryCreate(value,UriKind.Absolute,out uri) || (uri.Scheme!="http" && uri.Scheme!="https") ||
            uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="" || uri.Host=="")throw new ArgumentException("请从配置中选择无凭据、无参数的 HTTP 或 HTTPS PAC 地址。");
        return uri;
    }
    internal static Uri Loopback(string server)
    {
        foreach(string text in server.Split(';').OrderByDescending(s=>s.StartsWith("https=",StringComparison.OrdinalIgnoreCase))){
            Uri uri;IPAddress ip;
            string value=Regex.Replace(text,@"^(?:http|https)=","",RegexOptions.IgnoreCase);
            if(!Regex.IsMatch(value,@"\A(?:127(?:\.\d{1,3}){3}|localhost|\[::1\]):\d{1,5}\z",RegexOptions.IgnoreCase) ||
                !Uri.TryCreate("http://"+value,UriKind.Absolute,out uri) || uri.Port<=0)continue;
            if(uri.Host=="localhost" || IPAddress.TryParse(uri.Host.Trim('[',']'),out ip) && IPAddress.IsLoopback(ip))return uri;
        }
        throw new ArgumentException("仅支持已开启的本机回环 HTTP 代理，请先核对 Windows 或 WinHTTP 配置。");
    }
    internal static async Task<string> Head(Uri target,Uri proxy,CancellationToken ct)
    {
        var req=WebRequest.CreateHttp(target);
        req.Proxy=proxy==null?null:new WebProxy(proxy,false){UseDefaultCredentials=false,Credentials=null};
        req.Method="HEAD";req.AllowAutoRedirect=false;req.Credentials=null;req.UseDefaultCredentials=false;
        req.KeepAlive=false;req.ReadWriteTimeout=4000;req.Timeout=4800;
        req.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct)){
            limit.CancelAfter(4800);
            using(limit.Token.Register(req.Abort)){
                int status;
                try{using(var reply=(HttpWebResponse)await req.GetResponseAsync())status=(int)reply.StatusCode;}
                catch(WebException ex){
                    ct.ThrowIfCancellationRequested();
                    if(ex.Response==null)return limit.IsCancellationRequested?"请求超时 · 未核实协议与业务":"未能确认 HTTP 响应 · "+ex.Status;
                    using(var reply=(HttpWebResponse)ex.Response)status=(int)reply.StatusCode;
                }
                if(proxy==null)return "PAC 主机响应 HTTP "+status+(status>=200 && status<300?" · 地址可达":" · 未确认文件可用")+"。未执行脚本。";
                if(status==407)return "代理协议有响应 · 需要认证，未发送凭据，业务未核实。";
                return (status>=200 && status<300?"HTTP 代理与 HTTPS 站点有响应":"收到 HTTP 响应，未确认业务正常")+" · HTTP "+status+"。";
            }
        }
    }
}

internal sealed partial class CenterForm
{
    private void ProxyInspector()
    {
        PageTools.Children.Add(ResultTable("ProxyGrid","代理设置与进程继承",155,"范围|Scope|166","状态|State|104","核对结果|Details|0"));
        var box=new StackPanel();
        box.Children.Add(Line(Tool("ProxyOwners","查看本机代理进程",()=>InspectProxyLayer("Local")),
            Tool("ProxySave","另存独立方案",SaveProxyPlan),Tool("PacTest","检查 PAC 地址",()=>InspectProxyLayer("PAC"))));
        box.Children.Add(Field("_Business","业务域名（通过当前生效的本机 HTTP 代理测试）"));
        box.Children.Add(Caption("只测选中行的已读取值。PAC 直连发送 HEAD，业务测试仅请求填写域名的 HTTPS 首页。不执行脚本，不跟随重定向，不发送凭据。"));
        box.Children.Add(Line(Tool("ProxyTest","测试代理与业务",()=>InspectProxyLayer("Web"))));
        var history=new ComboBox{MinHeight=32,Margin=new Thickness(0,3,0,7)};inputs["_ProxyHistory"]=history;
        AutomationName(history,"代理配置原值备份");box.Children.Add(history);
        box.Children.Add(Line(Tool("ProxyBackups","列出代理备份",()=>RunRead(new CenterRequest("Read","ProxyHistory"))),
            Tool("ProxyRestore","预览恢复原值",delegate{
                var pick=history.SelectedItem as CenterItem;
                if(pick==null)throw new ArgumentException("请先列出并选择一份代理备份。");
                RunRead(new CenterRequest("Preview","History"){Token=pick.Token,RestoreMode="original"});
            })));
        var fold=Fold("本机监听、业务测试、独立方案与恢复",box);
        inputs["_ProxyInspector"]=fold;PageTools.Children.Add(fold);
    }
    private void SaveProxyPlan()
    {
        var item=rows.SelectedItem as CenterItem;
        if(item==null || item.Values.Count==0)return;
        var req=Make("Preview");req.Revision="";
        if(req.Fields.Values.Any(x=>Regex.IsMatch(x,@"[@?#]|(?i:password|token|secret|api[_-]?key)\s*=")))throw new ArgumentException("包含凭据或敏感内容，不能保存。");
        review=new CenterRequest("Save","Bundle"){Steps=new[]{req},Group="代理",Favorite="no"};plan=null;
        ShowSheet("独立代理方案","保存本行当前表单为单步组合。",DraftTitle(req),"按当前用户加密保存，应用时重新读取原值并预览。","保存方案","",true);
        C<TextBox>("ExtraInput").Text="代理 "+DateTime.Now.ToString("yyyyMMdd-HHmmss");
    }
    private void InspectProxyLayer(string mode)
    {
        if(rows.Items.Count==0)throw new ArgumentException("请先读取代理配置。");
        var item=rows.SelectedItem as CenterItem;
        var check=new CenterRequest("Read","ProxyProbe");
        check.Fields["Mode"]=mode;
        if(mode=="Web"){
            string host=Get("_Business");
            if(!host.Contains(".") || host.Length>253 || Uri.CheckHostName(host)!=UriHostNameType.Dns || host.Contains("_"))
                throw new ArgumentException("请指定一个完整业务域名。");
            check.Fields["Target"]="https://"+host+"/";
            check.Fields["Proxy"]=ProxySignals.Loopback(item.Get("Server")).AbsoluteUri;
        }else if(mode=="PAC")check.Fields["Target"]=ProxySignals.ValidPac(item.Get("Pac")).AbsoluteUri;
        RunRead(check);
    }
    private async Task RunProxyProbe(CenterRequest req)
    {
        string mode=req.Fields["Mode"];
        var list=rows.Items.OfType<CenterItem>().ToArray();
        var lines=new List<string>();
        using(var stop=new CancellationTokenSource()){
            probeStop=stop;
            try{
                if(mode!="PAC"){
                    var local=await Task.Run(()=>LocalEndpoint.Read(demo,stop.Token,true));CheckReadCancellation(req);
                    foreach(var layer in list){
                        string address=layer.Get("Server")+";"+(layer.Get("EnvName")=="NO_PROXY"?"":layer.Get("EnvValue"));
                        foreach(Match m in Regex.Matches(address,@"(?i)(?:^|;|=|//)(127(?:\.\d+){3}|localhost|\[[a-f0-9:.]+\]):(\d+)\b")){
                            string host=m.Groups[1].Value;int port=Int32.Parse(m.Groups[2].Value);
                            string[] names=local.Where(x=>x.Matches(host,port)).Select(x=>x.Program+" · PID "+x.Pid+" · "+x.Family).Distinct().ToArray();
                            lines.Add(layer.Title+"\r\n"+host+":"+port+"    "+(names.Length>0?String.Join("、",names):"没有匹配的 TCP 监听"));
                        }
                    }
                    if(lines.Count==0)lines.Add("已读取条目中没有显式本机代理端口。");
                }
                if(mode!="Local"){
                    var target=new Uri(req.Fields["Target"]);
                    var proxy=mode=="Web"?new Uri(req.Fields["Proxy"]):null;
                    string result=demo?"演示 · 已返回 HTTP 200，未联网。":await ProxySignals.Head(target,proxy,stop.Token);
                    lines.Add(result);
                }
                CheckReadCancellation(req);Detail(String.Join("\r\n\r\n",lines));
                C<Expander>("DetailFold").IsExpanded=true;C<ScrollViewer>("FormScroll").ScrollToEnd();
                Note(mode=="Local"?"仅核对本机监听和 PID。端口存在不能证明代理可用。":lines.Last());
            }finally{probeStop=null;}
        }
    }
}
