using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Threading.Tasks;

// Read-only accelerator. It feeds the same PS address parser and DNS source
// checks as the full provider. No cached data, no role in preview or mutation.
public static class NetworkAddressDisplay
{
    public static Hashtable Read(Guid id,int index,string alias)
    {
        return NativeInventory.ReadAddressView(id,index,alias);
    }
}

internal static partial class NativeInventory
{
    private static int ValueOf(ManagementObject row,string key)
    {
        object value=row[key];
        if(value==null)throw new InvalidDataException("缺少系统配置字段。");
        return Convert.ToInt32(value,CultureInfo.InvariantCulture);
    }
    private static bool AddressOwner(ManagementObject row,int index,string alias,bool persistent)
    {
        Require(ValueOf(row,"Store")== (persistent?0:1));
        int seen=Convert.ToInt32(row["InterfaceIndex"],CultureInfo.InvariantCulture);
        string name=Convert.ToString(row["InterfaceAlias"],CultureInfo.InvariantCulture);
        if(!persistent)Require(seen==index);
        if(seen>0 && seen!=index)return false;
        return String.Equals(alias,name,StringComparison.OrdinalIgnoreCase) || name=="" && seen==index;
    }
    private static TimeSpan AddressLifetime(ManagementObject row,string key)
    {
        var raw=row[key];
        if(raw is TimeSpan)return (TimeSpan)raw;
        var text=raw as string;
        if(text==null || text.Length!=25 || !text.EndsWith(":000",StringComparison.Ordinal))throw new InvalidDataException("未知的地址有效期格式。");
        // The WMI DMTF interval may exceed TimeSpan.MaxValue. Only the
        // comparison with uint.MaxValue seconds is used by the address view.
        int days=Int32.Parse(text.Substring(0,8),NumberStyles.None,CultureInfo.InvariantCulture);
        return days>49710?TimeSpan.MaxValue:ManagementDateTimeConverter.ToTimeSpan(text);
    }
    private static int DisplayFamily(ManagementObject row)
    {
        int family=ValueOf(row,"AddressFamily");
        Require(family==2 || family==23);
        return family==2?4:6;
    }
    private static List<Hashtable> ManualAddressRows(string filter,int index,string alias,bool persistent)
    {
        return Query("SELECT * FROM MSFT_NetIPAddress"+filter,row=>{
            if(!AddressOwner(row,index,alias,persistent) || ValueOf(row,"PrefixOrigin")!=1)return null;
            int kind=ValueOf(row,"Type");
            if(kind==2)return null;
            Require(kind==1 && row["SkipAsSource"] is bool);
            int state=persistent?4:ValueOf(row,"AddressState");Require(state>=0 && state<=4);
            return new Hashtable{
                {"Family",DisplayFamily(row)},{"Type","Unicast"},{"PrefixOrigin","Manual"},
                {"IPAddress",Convert.ToString(row["IPAddress"])},{"PrefixLength",ValueOf(row,"PrefixLength")},
                {"ValidLifetime",AddressLifetime(row,"ValidLifetime")},{"PreferredLifetime",AddressLifetime(row,"PreferredLifetime")},
                {"SkipAsSource",row["SkipAsSource"]},{"AddressState",new[]{"Invalid","Tentative","Duplicate","Deprecated","Preferred"}[state]}};
        },persistent?new[]{"PolicyStore"}:new string[0]);
    }
    private static Hashtable DisplayRows(List<Hashtable> data)
    {
        var groups=new Hashtable();
        foreach(int family in new[]{4,6})groups[family]=data.Where(x=>x!=null && (int)x["Family"]==family).ToArray();
        return groups;
    }
    internal static Hashtable ReadAddressView(Guid id,int index,string alias)
    {
        Require(id!=Guid.Empty && index>0 && !String.IsNullOrEmpty(alias));
        string filter=" WHERE InterfaceIndex="+index.ToString(CultureInfo.InvariantCulture);
        var interfaces=Task.Run(()=>Query("SELECT * FROM MSFT_NetIPInterface"+filter,row=>{
            Require(AddressOwner(row,index,alias,false) && Convert.ToString(row["InterfaceAlias"])==alias);
            int dhcp=ValueOf(row,"Dhcp");Require(dhcp==0 || dhcp==1);
            return new {Family=DisplayFamily(row),Dhcp=dhcp==1?"Enabled":"Disabled"};
        }));
        var dns=Task.Run(()=>Query("SELECT * FROM MSFT_DnsClientServerAddress"+filter,row=>{
            Require(ValueOf(row,"InterfaceIndex")==index && Convert.ToString(row["InterfaceAlias"])==alias);
            int family=ValueOf(row,"AddressFamily");Require(family==2 || family==23);
            Require(row["ServerAddresses"]==null || row["ServerAddresses"] is string[]);
            var servers=row["ServerAddresses"] as string[] ?? new string[0];
            foreach(string server in servers)IPAddress.Parse(server);
            return new Hashtable{{"InterfaceAlias",alias},{"InterfaceIndex",index},{"AddressFamily",family},{"ServerAddresses",servers}};
        }));
        var active=Task.Run(()=>ManualAddressRows(filter,index,alias,false));
        var persistent=Task.Run(()=>ManualAddressRows("",index,alias,true));
        var savedRoutes=Task.Run(()=>Query("SELECT * FROM MSFT_NetRoute",row=>{
            if(!AddressOwner(row,index,alias,true))return null;
            string dest=Convert.ToString(row["DestinationPrefix"]);Require(dest.Length>0);
            if(dest!="0.0.0.0/0" && dest!="::/0")return null;
            if(ValueOf(row,"Protocol")!=3 || ValueOf(row,"Publish")!=0)return null;
            return new Hashtable{{"Family",DisplayFamily(row)},{"DestinationPrefix",dest},{"Protocol","NetMgmt"},{"Publish","No"},
                {"NextHop",Convert.ToString(row["NextHop"])},{"RouteMetric",ValueOf(row,"RouteMetric")},
                {"ValidLifetime",AddressLifetime(row,"ValidLifetime")},{"PreferredLifetime",AddressLifetime(row,"PreferredLifetime")}};
        },"PolicyStore"));
        Task.WaitAll(interfaces,dns,active,persistent,savedRoutes);
        Require(interfaces.Result.Any(x=>x.Family==4) && interfaces.Result.Select(x=>x.Family).Distinct().Count()==interfaces.Result.Count);
        Require(interfaces.Result.All(x=>dns.Result.Count(r=>(int)r["AddressFamily"]==(x.Family==4?2:23))==1));
        var live=DisplayRoutes(id,index);
        var view=new Hashtable(StringComparer.OrdinalIgnoreCase){
            {"MergeFamilies",true},{"AllActiveStore",true},{"DnsRows",dns.Result.ToArray()}
        };
        foreach(var iface in interfaces.Result){
            var item=new Hashtable{{"InterfaceAlias",alias},{"InterfaceIndex",index},{"Dhcp",iface.Dhcp}};
            view["IPv"+iface.Family+"ActiveStore"]=new Hashtable{{"Rows",new[]{item}}};
        }
        if(!interfaces.Result.Any(x=>x.Family==6)){
            var card=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Single(x=>String.Equals(x.Id.Trim('{','}'),id.ToString("D"),StringComparison.OrdinalIgnoreCase));
            Require(card.Name==alias && !card.Supports(System.Net.NetworkInformation.NetworkInterfaceComponent.IPv6)
                && !live.Any(r=>r.Family==6));
            view["Absent6"]=true;
        }
        string prefix=id.ToString("D")+"|";
        view[prefix+"ip|ActiveStore"]=DisplayRows(active.Result);
        view[prefix+"ip|PersistentStore"]=DisplayRows(persistent.Result);
        view[prefix+"route|PersistentStore"]=DisplayRows(savedRoutes.Result);
        view[prefix+"route|ActiveStore"]=new Hashtable{{4,live.Where(x=>x.Family==4).ToArray()},{6,live.Where(x=>x.Family==6).ToArray()}};
        return view;
    }
}
