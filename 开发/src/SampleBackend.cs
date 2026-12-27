using System;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

// This backend never reads local adapters, backups or system settings.
internal sealed class SampleBackend : INetworkBackend
{
    private class Card
    {
        public string Guid, Name, Description, Status, Kind, LinkSpeed="—", IPv4="", Gateway="";
        public int Metric, Index;
        public string Forwarding="Disabled", IPv6Binding="Enabled", AutomaticMetric="Enabled";
        public bool HasIPv4=true, Recommended;
        public bool PersistentAuto;
        public int? SavedMetric { get { return PersistentAuto?(int?)null:Metric; } }
        public string SavedForwarding { get { return Forwarding; } }
        public string SavedAutomatic { get { return PersistentAuto?"Enabled":AutomaticMetric; } }
    }
    private readonly System.Collections.Generic.Dictionary<Guid,ProtocolOption[]> options=new System.Collections.Generic.Dictionary<Guid,ProtocolOption[]>();
    private ProtocolOption[] Options(Guid id) {
        var a=cards.Single(c=>c.Guid==id.ToString("D"));
        if (!options.ContainsKey(id)) {
            var rows=new[]{new ProtocolOption {Key="Dns4",Current="192.0.2.53",Stored="auto"},
                new ProtocolOption {Key="Mtu4",Current="1500",Stored="default"},
                new ProtocolOption {Key="Dns6",Current="2001:db8::53",Stored="2001:db8::53"},
                new ProtocolOption {Key="Mtu6",Current="1500",Stored="default"},
                new ProtocolOption {Key="Metric6",Current="auto",Effective="25",Stored="default"},
                new ProtocolOption {Key="Forward6",Current="Disabled",Stored="Disabled"}};
            foreach (var item in rows) { item.Name=a.Name; item.Index=a.Index; item.Guid=a.Guid; item.Stamp=new String('A',64); }
            options[id]=rows;
        }
        foreach (var item in options[id]) item.Error=!item.V4 && a.IPv6Binding!="Enabled"?"此协议没有可用接口。":null;
        return options[id];
    }
    private readonly Card[] cards={
        new Card { Guid="11111111-1111-4111-8111-111111111111", Index=7, Name="以太网", Description="Realtek USB GbE Family Controller",
            Kind="物理", Status="Up", LinkSpeed="1 Gbps", IPv4="192.0.2.24", Gateway="192.0.2.1", Metric=25, Recommended=true },
        new Card { Guid="22222222-2222-4222-8222-222222222222", Index=8, Name="WLAN", Description="Wi-Fi 6 无线网卡",
            Kind="物理", Status="Disconnected", Metric=35 },
        new Card { Guid="33333333-3333-4333-8333-333333333333", Index=13, Name="虚拟以太网", Description="虚拟交换机适配器",
            Kind="虚拟", Status="Up", LinkSpeed="10 Gbps", IPv4="198.51.100.1", Forwarding="Enabled", Metric=15 }
    };
    public Result Run(Operation job, Guid? id, string confirmation, int? metric=null, Action<string> progress=null)
    {
        if (job==Operation.Options) return new Result { Out=new JavaScriptSerializer().Serialize(Options(id.Value)) };
        if (job==Operation.Configure) {
            ProtocolOption.ValidateRequest(confirmation);
            var parts=confirmation.Split('|');
            var row=Options(id.Value).Single(x=>x.Key==parts[0]);
            if (row.Stamp!=parts[1] || row.Error!=null) throw new InvalidOperationException("示例原值已变化。");
            row.Stored=parts[2];
            row.Current=row.Dns && parts[2]=="auto"?(row.V4?"192.0.2.53":"2001:db8::53"):parts[2];
            row.Stamp=new String(row.Stamp[0]=='A'?'B':'A',64);
            return new Result { Out="模拟修改 "+row.Title+"，未修改本机。\r\n"+row.Description };
        }
        if (job==Operation.RestoreMetric && id.HasValue) {
            var card=cards.Single(c=>c.Guid==id.Value.ToString("D"));
            card.AutomaticMetric="Disabled"; card.Metric=confirmation.StartsWith("20261219-")?0:12;
            card.PersistentAuto=card.Metric==0;
            return new Result { Out="模拟还原完成，未读取或修改本机设置。" };
        }
        if (AdapterActions.IsCard(job) && id.HasValue) return RunBatch(job,new[]{id.Value},metric);
        Thread.Sleep(180);
        if (job==Operation.Inventory) return new Result { Out=new JavaScriptSerializer().Serialize(cards) };
        if (job==Operation.Proxy) return new Result { Out = @"{""WindowsDefaultUserProxy"":{""ManualProxyEnabled"":false,""PacEnabled"":false,""AutoDetectEnabled"":true},""WinHttpDefaultDirect"":true,""ProxyEnvironmentVariableCounts"":{""User"":0,""Machine"":0,""Process"":0}}" };
        if (job==Operation.ListMetrics) return new Result { Out="20261219-130405-aabbccdd@"+new String('A',64)+"    活动 手动 0    持久 自动\r\n20261218-093012-1234abcd@"+new String('B',64)+"    活动 手动 12    持久 手动 12" };
        if (job==Operation.LastAdapters) return new Result { Out="示例记录\r\n批量重装网卡 · 设备 3 / 3 已恢复\r\n此演示没有读取本机日志。" };
        if (job==Operation.History) return new Result { Out=String.IsNullOrEmpty(confirmation)?"20261219-130405-aabbccdd    深度重置\r\n20261218-093012-1234abcd    常规复原":"示例记录    "+confirmation+"\r\n此演示没有读取本机日志。" };
        if (job==Operation.LastDeep) return new Result { Out="示例记录\r\n深度重置 · IPv4 子项已核对\r\n[stdout:1] 正在重置 路由，完成!\r\n此演示没有读取本机日志。" };
        if (job==Operation.Last) return new Result { Out = "示例记录\r\n常规复原已完成，未请求重启。\r\n此演示没有读取本机日志。" };
        if (!ResetOptions.Accepts(job,confirmation)) throw new InvalidOperationException("请输入正确的确认词。");
        if (progress!=null)
        {
            string[] phases={"核对本次备份", "检查系统配置", ResetOptions.Titles[ResetOptions.Index(job)], "保存运行记录"};
            for(int i=0;i<phases.Length;i++)
            {
                progress("[进度 "+i+"/"+phases.Length+"] "+phases[i]);
                System.Threading.Thread.Sleep(360);
                progress("[成功] "+phases[i]+"（演示）");
            }
            progress("[进度 4/4] 演示结束");
        }
        return new Result { Out = "模拟完成 · " + ResetOptions.Titles[ResetOptions.Index(job)] + "\r\n未读取本机设置，没有执行重置或生成备份。" };
    }
    public Result RunBatch(Operation job, Guid[] ids, int? metric=null)
    {
        Thread.Sleep(180);
        AdapterActions.ValidateMetric(job,metric);
        var output=new System.Text.StringBuilder();
        foreach (Guid id in ids)
        {
            Card a=cards.Single(c=>c.Guid==id.ToString("D"));
            if (job==Operation.SetMetric || job==Operation.AutoMetric || job==Operation.Repair) a.PersistentAuto=false;
            if (job==Operation.SetMetric) { a.Metric=metric.Value; a.AutomaticMetric="Disabled"; }
            if (job==Operation.AutoMetric) { a.Metric=a.Index==7?25:a.Index==8?35:15; a.AutomaticMetric="Enabled"; }
            if (job==Operation.Repair) { a.Forwarding="Disabled"; a.Metric=5; a.AutomaticMetric="Disabled"; }
            if (job==Operation.ForwardOn || job==Operation.ForwardOff) a.Forwarding=job==Operation.ForwardOn?"Enabled":"Disabled";
            if (job==Operation.LockIPv6 || job==Operation.EnableIPv6) a.IPv6Binding=job==Operation.EnableIPv6?"Enabled":"Disabled";
            output.AppendLine(a.Name+"    ·    "+AdapterActions.Title(job)+"完成");
            output.AppendLine("IPv4 转发"+(a.Forwarding=="Enabled"?"开启":"关闭")+"，"+(a.AutomaticMetric=="Enabled"?"自动":"手动")+
                "跃点数 "+a.Metric+"，IPv6 绑定"+(a.IPv6Binding=="Enabled"?"开启":"关闭")+"。");
        }
        output.Append("此演示没有修改本机网络，也没有保存备份。");
        return new Result { Out=output.ToString() };
    }
}
