using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

internal static class ResetOptions
{
    internal static readonly Operation[] Jobs = { Operation.Recover, Operation.Reset, Operation.Trace, Operation.Reinstall };
    internal static readonly string[] Titles = { "常规复原", "深度重置", "深度重置并采集跟踪", "批量重装网卡" };
    internal static readonly string[] Warnings = {
        "清理当前用户和系统代理、代理环境变量，刷新 DNS 缓存。会影响本机其他应用。请先关闭 TUN 并退出代理软件。",
        "重置代理、Winsock 与 IPv4，可能断网。请退出 TUN 并备好 IP、DNS 和网关配置。命中已知权限问题时，先备份，再临时为管理员组补充 NSI 26 本项的删除权，结束即核对恢复。完成后手动重启。",
        "深度重置并跟踪系统注册表和文件活动，可能含私有路径。命中已知问题时，备份后临时为管理员组补充 NSI 26 本项删除权，命令结束即核对恢复。请退出 TUN 并备份网络配置，完成后手动重启。",
        "清理全部物理和虚拟网卡配置，本机、远程会话和虚拟机可能立即断网。请在本机操作，先备好离线驱动及 IP、DNS、VPN 和虚拟交换机配置。完成后手动重启。"
    };
    internal static readonly string[] Impact = { "影响系统代理和 DNS 缓存", "可能断网 · 需手动重启", "网络重置 · 跟踪含本机活动", "可能立即断网 · 需手动重启" };
    internal static readonly string[] Tokens = { "", "RESET", "TRACE", "REINSTALL" };
    internal static int Index(Operation job) { return Array.IndexOf(Jobs,job); }
    internal static bool Accepts(Operation job,string text)
    {
        int index=Index(job);
        return index>=0 && String.Equals(text,Tokens[index],StringComparison.Ordinal);
    }

    internal static string FormatCheck(string raw)
    {
        try {
            // /check writes one JSON object followed by a localized completion message.
            raw = raw.TrimStart('\uFEFF',' ','\n','\r','\t');
            int end = raw.LastIndexOf('}');
            if (!raw.StartsWith("{", StringComparison.Ordinal) || end < 0) return raw;
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(raw.Substring(0, end + 1));
            var user = (Dictionary<string, object>)data["WindowsDefaultUserProxy"];
            var counts = (Dictionary<string, object>)data["ProxyEnvironmentVariableCounts"];
            return String.Format("用户 LAN 代理    {0}      ·      PAC 脚本    {1}\r\n自动检测    {2}      ·      WinHTTP    {3}\r\n\r\n代理环境变量数量\r\n当前用户    {4}      系统    {5}      当前进程    {6}",
                (bool)user["ManualProxyEnabled"] ? "启用" : "关闭", (bool)user["PacEnabled"] ? "启用" : "关闭",
                (bool)user["AutoDetectEnabled"] ? "启用" : "关闭", (bool)data["WinHttpDefaultDirect"] ? "直连" : "使用代理",
                counts["User"], counts["Machine"], counts["Process"]);
        } catch (Exception) { return raw; }
    }
}
