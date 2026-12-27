using System;
using System.IO;
using Microsoft.Win32;

// Keep the bootstrapper and the portable application on the same support baseline.
internal static class RuntimeSupport
{
    internal static string Problem()
    {
        if(!Environment.Is64BitOperatingSystem || Environment.OSVersion.Version.Major<10)
            return "请使用 Windows 10 或 Windows 11 的 x64 系统。";
        try{
            using(var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry32))
            using(var runtime=machine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full",false)){
                if(runtime==null || Convert.ToInt32(runtime.GetValue("Release",0))<528040)
                    return "需要 .NET Framework 4.8 或更高版本。请先通过 Windows 更新安装运行环境。";
            }
            if(!File.Exists(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")))
                return "未找到 Windows PowerShell 5.1。请先修复 Windows 系统组件。";
        }catch(UnauthorizedAccessException){return "无法读取运行环境。请检查系统和注册表访问权限。";}
        catch(System.Security.SecurityException){return "系统策略限制了运行环境检查，请联系管理员。";}
        return "";
    }
}
