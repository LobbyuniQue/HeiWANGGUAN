using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;

// Called only by the embedded worker. The WLAN service supplies preference order for one GUID.
// Never request a plain text key or return a profile XML document to the caller.
public static class WirelessProfiles
{
    public sealed class Profile
    {
        public string Name,Mode;
        public int Position;
        public bool Managed,Current,User;
    }
    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint v,IntPtr reserved,out uint version,out IntPtr client);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr client,IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr p);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr client,IntPtr reserved,out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetProfileList(IntPtr client,ref Guid id,IntPtr reserved,out IntPtr list);
    [DllImport("wlanapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint WlanGetProfile(IntPtr client,ref Guid id,string name,IntPtr reserved,out IntPtr xml,ref uint flags,out uint access);
    [DllImport("wlanapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint WlanSetProfilePosition(IntPtr client,ref Guid id,string name,uint position,IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr client,ref Guid id,int opcode,IntPtr reserved,out uint len,out IntPtr data,IntPtr type);

    private static void Check(uint rc)
    {
        if(rc==0)return;
        if(rc==5)throw new UnauthorizedAccessException("Windows 不允许读取或修改无线配置。请检查位置权限和组织策略。");
        if(rc==1062 || rc==1722)throw new InvalidOperationException("WLAN 自动配置服务未运行。");
        if(rc==1168 || rc==87)throw new InvalidOperationException("该网卡没有可访问的无线配置，请选择可用的 Wi-Fi 网卡。");
        throw new InvalidOperationException("无线配置服务返回错误 "+rc+"，请刷新后重试。");
    }
    private static IntPtr Open()
    {
        uint v;IntPtr client;
        try{Check(WlanOpenHandle(2,IntPtr.Zero,out v,out client));}
        catch(DllNotFoundException ex){throw new InvalidOperationException("此系统未安装无线网络组件。",ex);}
        return client;
    }
    // Stop at the first connectionMode or the start of the security subsection.
    // Process only the header in small chunks without converting the XML buffer to a managed string.
    private sealed class HeaderReader:TextReader
    {
        readonly IntPtr start;int index;
        internal HeaderReader(IntPtr p){start=p;}
        public override int Read(char[] buffer,int offset,int count)
        {
            int n=0;
            while(n<Math.Min(96,count) && index<65536){
                char c=(char)Marshal.ReadInt16(start,index*2);
                if(c==0)break;
                buffer[offset+n++]=c;index++;
            }
            return n;
        }
    }
    private static string Preference(IntPtr client,Guid id,string name)
    {
        IntPtr xml=IntPtr.Zero;uint access,flags=0;
        try{
            if(WlanGetProfile(client,ref id,name,IntPtr.Zero,out xml,ref flags,out access)!=0 || xml==IntPtr.Zero)return "";
            using(var text=new HeaderReader(xml))
            using(var reader=XmlReader.Create(text,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536})){
                while(reader.Read()){
                    if(reader.NodeType!=XmlNodeType.Element)continue;
                    if(reader.LocalName=="MSM" || reader.LocalName=="security")break;
                    if(reader.LocalName=="connectionType" && reader.Depth==1 && reader.ReadString()!="ESS")return "";
                    if(reader.LocalName=="connectionMode" && reader.Depth==1){
                        string mode=reader.ReadElementContentAsString();
                        return mode=="auto" || mode=="manual"?mode:"";
                    }
                }
            }
        }catch(XmlException){return "";}
        finally{if(xml!=IntPtr.Zero)WlanFreeMemory(xml);}
        return "";
    }
    private static string Connected(IntPtr client,Guid id)
    {
        uint size;IntPtr data=IntPtr.Zero;
        try{
            if(WlanQueryInterface(client,ref id,7,IntPtr.Zero,out size,out data,IntPtr.Zero)!=0 || size<520 ||
                data==IntPtr.Zero || Marshal.ReadInt32(data)!=1)return "";
            return Marshal.PtrToStringUni(IntPtr.Add(data,8),256).Split('\0')[0];
        }finally{if(data!=IntPtr.Zero)WlanFreeMemory(data);}
    }
    // WLAN_INTERFACE_INFO_LIST has two DWORDs followed by GUID, WCHAR[256], WLAN_INTERFACE_STATE.
    private static Guid[] Interfaces(IntPtr client)
    {
        IntPtr list=IntPtr.Zero;
        try{
            Check(WlanEnumInterfaces(client,IntPtr.Zero,out list));
            if(list==IntPtr.Zero)throw new InvalidDataException("无线接口清单不可用。");
            int count=Marshal.ReadInt32(list);
            if(count<0 || count>1024)throw new InvalidDataException("无线接口数量异常。");
            var ids=new HashSet<Guid>();
            for(int i=0;i<count;i++){
                var id=(Guid)Marshal.PtrToStructure(IntPtr.Add(list,8+i*(16+256*2+4)),typeof(Guid));
                if(id==Guid.Empty || !ids.Add(id))throw new InvalidDataException("无线接口标识无法唯一确认。");
            }
            return ids.ToArray();
        }finally{if(list!=IntPtr.Zero)WlanFreeMemory(list);}
    }
    public static Guid[] Interfaces()
    {
        var client=Open();
        try{return Interfaces(client);}
        finally{WlanCloseHandle(client,IntPtr.Zero);}
    }
    public static Profile[] Read(Guid id)
    {
        if(id==Guid.Empty)throw new ArgumentException("缺少网卡标识。");
        var client=Open();IntPtr list=IntPtr.Zero;
        try{
            Guid[] present=Interfaces(client);
            if(present.Length==0)throw new InvalidOperationException("Windows 未检测到可用的无线网卡。");
            if(!present.Contains(id))throw new InvalidOperationException("所选网卡不在当前无线接口列表中，请重新选择 Wi-Fi 网卡。");
            Check(WlanGetProfileList(client,ref id,IntPtr.Zero,out list));
            if(list==IntPtr.Zero)throw new InvalidDataException("无线配置清单不可用。");
            int count=Marshal.ReadInt32(list);
            if(count<0 || count>1024)throw new InvalidDataException("无线配置数量异常。");
            var current=Connected(client,id);
            var result=new List<Profile>();
            for(int i=0;i<count;i++){
                var row=IntPtr.Add(list,8+i*516);
                int flags=Marshal.ReadInt32(row,512);
                string name=Marshal.PtrToStringUni(row,256).Split('\0')[0];
                if(String.IsNullOrEmpty(name) || name.Contains("\0"))throw new InvalidDataException("无线配置名称无效。");
                result.Add(new Profile{Name=name,Position=i+1,Managed=(flags&1)!=0,User=(flags&2)!=0,
                    Current=name==current,Mode=Preference(client,id,name)});
            }
            return result.ToArray();
        }finally{if(list!=IntPtr.Zero)WlanFreeMemory(list);WlanCloseHandle(client,IntPtr.Zero);}
    }
    private static bool Literal(string name)
    {
        return !String.IsNullOrWhiteSpace(name) && name==name.Trim() && name.Length<=255 &&
               name.IndexOfAny(new[]{'"','\\','*','?','[',']'})<0 && !Regex.IsMatch(name,@"[\x00-\x1f]");
    }
    public static void Change(Guid id,string adapter,string name,string option,string value)
    {
        if(!ValidationPolicy.WirelessWrites)throw new InvalidOperationException("当前仅允许核对无线偏好和预览差异。");
        if(id==Guid.Empty || !Literal(adapter) || !Literal(name))throw new ArgumentException("请确认无线网卡和配置名称。");
        var all=Read(id);
        var row=all.Single(x=>String.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase));
        if(row.Managed || row.Name!=name || row.Mode=="")throw new InvalidOperationException("无线配置已改变或由策略管理。");
        if(option=="Order"){
            int position;
            if(!Int32.TryParse(value,out position) || position<1 || position>all.Length ||
                all.Any(x=>x.Managed && x.Position>=Math.Min(position,row.Position) && x.Position<=Math.Max(position,row.Position)))
                throw new ArgumentException("无法移过策略管理的无线配置。");
            var client=Open();
            try{Check(WlanSetProfilePosition(client,ref id,name,(uint)(position-1),IntPtr.Zero));}
            finally{WlanCloseHandle(client,IntPtr.Zero);}
            return;
        }
        if(option!="Connection" || value!="auto" && value!="manual")throw new ArgumentException("自动连接参数错误。");
        var target=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Single(n=>n.Name==adapter);
        if(Guid.Parse(target.Id)!=id)throw new InvalidOperationException("无线网卡已经变化。");
        string arguments="wlan set profileparameter name=\""+name+"\" interface=\""+adapter+"\" ConnectionMode="+value;
        var config=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netsh.exe"),arguments){
            WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        using(var process=Process.Start(config)){
            process.BeginOutputReadLine();process.BeginErrorReadLine();
            if(!process.WaitForExit(15000)){
                try{process.Kill();process.WaitForExit(2000);}catch(InvalidOperationException){}
                throw new TimeoutException("Windows 应用偏好超时，请复核无线设置。");
            }
            if(process.ExitCode!=0)throw new InvalidOperationException("Windows 未能设置自动连接偏好，请核对权限。");
        }
    }
}
