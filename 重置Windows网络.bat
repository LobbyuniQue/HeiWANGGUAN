@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
set "NR_SCRIPT_FILE=%~f0"
set "NR_SCRIPT_OPTION=%~1"
if not "%~2"=="" set "NR_SCRIPT_OPTION=invalid"
set "NR_CHILD="
set "NR_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not defined NR_SCRIPT_OPTION if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "NR_PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
"%NR_PS%" -NoLogo -NoProfile -Command "$s=[IO.File]::ReadAllText($env:NR_SCRIPT_FILE,[Text.Encoding]::UTF8);$m=[regex]::Match($s,'(?m)^#<NETWORK_RESET_PS>\r?$');if(-not $m.Success){Write-Error 'Missing PowerShell payload';exit 1};& ([ScriptBlock]::Create($s.Substring($m.Index+$m.Length)));exit $LASTEXITCODE"
set "NR_EXIT=%ERRORLEVEL%"
if defined NR_SCRIPT_OPTION exit /b %NR_EXIT%
if defined NR_WINDOWED exit /b %NR_EXIT%
echo.
pause
exit /b %NR_EXIT%
#<NETWORK_RESET_PS>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$OutputEncoding = New-Object System.Text.UTF8Encoding($false)
[Console]::OutputEncoding = $OutputEncoding

# Single-file batch/PowerShell utility. Check-only never invokes reset functions.
$script:ProxyVariables = @('HTTP_PROXY','HTTPS_PROXY','ALL_PROXY','FTP_PROXY','SOCKS_PROXY','NO_PROXY')
$script:Steps = New-Object 'System.Collections.Generic.List[object]'
$script:LogFile = $null
$script:RunDirectory = $null
$script:AdvancedBackupReady = $false
$script:VerifiedBackup = $null
$script:TraceEvidence = $null
$script:NsiResult = $null
$script:NsiOriginal = $null
$script:Netsh = Join-Path $env:WINDIR 'System32\netsh.exe'
$script:Ipconfig = Join-Path $env:WINDIR 'System32\ipconfig.exe'

# Only the known, protected NSI table is eligible. Never apply a descriptor read
# from disk to the registry, change owner, remove DENY entries or grant inheritance.
function Get-NsiKeyPath {
    return 'SYSTEM\CurrentControlSet\Control\Nsi\{eb004a00-9b1a-11d4-9123-0050047759bc}\26'
}
function Get-NsiRules([string]$Observed) {
    # Two fixed protected descriptors. AI is Windows' auto-inheritance marker.
    # Do not strip arbitrary flags, normalize ACEs or trust a descriptor from disk.
    $original='O:BAD:P(A;OICI;CCDCLCSWRPRC;;;WD)'
    $auto=$original.Replace('D:P(', 'D:PAI(')
    $grant='(A;;SD;;;BA)' # Administrator DELETE on this key only (0x2001f -> 0x3001f).
    if ($Observed -ceq $auto -or $Observed -ceq ($auto+$grant)) { $original=$auto }
    [pscustomobject]@{Original=$original; Temporary=($original+$grant)}
}
function Test-NsiGrant([string]$Descriptor) {
    return ($Descriptor -ceq (Get-NsiRules $Descriptor).Temporary)
}
function Open-NsiKey([switch]$ForChange) {
    $check=[Microsoft.Win32.RegistryKeyPermissionCheck]::Default
    $rights=[Security.AccessControl.RegistryRights]::ReadPermissions
    if ($ForChange) {
        $check=[Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree
        $rights=$rights -bor [Security.AccessControl.RegistryRights]::ChangePermissions
    }
    return [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey((Get-NsiKeyPath),$check,$rights)
}
function Read-NsiDescriptor {
    $handle=Open-NsiKey
    if ($null -eq $handle) { return $null }
    try {
        $parts=[Security.AccessControl.AccessControlSections]'Owner,Access'
        return $handle.GetAccessControl($parts).GetSecurityDescriptorSddlForm($parts)
    } finally { $handle.Dispose() }
}
function Write-NsiDacl($Handle,[string]$Desired) {
    # RegistryKey.SetAccessControl can add AI even to a protected DACL. Use the
    # key-only API. For an existing AI baseline request retention of that bit.
    $sd=[Security.AccessControl.RawSecurityDescriptor]::new($Desired)
    if ($sd.ControlFlags -band [Security.AccessControl.ControlFlags]::DiscretionaryAclAutoInherited) {
        $sd.SetFlags($sd.ControlFlags -bor [Security.AccessControl.ControlFlags]::DiscretionaryAclAutoInheritRequired)
    }
    $bytes=[byte[]]::new($sd.BinaryLength)
    $sd.GetBinaryForm($bytes,0)
    [NetworkReset.Native]::SetKeyDacl($Handle.Handle,$bytes)
}
function Set-NsiDescriptor([string]$Expected,[string]$Desired) {
    $rules=Get-NsiRules $script:NsiOriginal
    $applying=($Expected -ceq $rules.Original -and $Desired -ceq $rules.Temporary)
    $restoring=((Test-NsiGrant $Expected) -and $Desired -ceq $rules.Original)
    if ($script:SelectedMode -cne 'deep' -or $script:NsiOriginal -cne $rules.Original -or
        !($applying -or $restoring)) {
        throw '拒绝不在固定范围内的权限操作。'
    }
    $handle=Open-NsiKey -ForChange
    if ($null -eq $handle) { throw 'NSI 26 已不存在，未写入权限。' }
    try {
        $parts=[Security.AccessControl.AccessControlSections]'Owner,Access'
        $acl=$handle.GetAccessControl($parts)
        if ($acl.GetSecurityDescriptorSddlForm($parts) -cne $Expected) { throw 'NSI 26 权限已变化，未覆盖其他更改。' }
        if ($applying) { $script:NsiResult.WriteAttempted=$true }
        Write-NsiDacl $handle $Desired
    } finally { $handle.Dispose() }
}
function Save-NsiPlan {
    if ($script:SelectedMode -cne 'deep') { return }
    $script:NsiOriginal=$null
    $script:CurrentStep='核对 NSI 26 权限'
    Write-Status '[检查] 正在核对 IPv4 重置涉及的 NSI 26 权限。'
    $script:NsiResult=[ordered]@{Status='INSPECTING'; WriteAttempted=$false; Changed=$false; Verified=$false; Note=''}
    $actual=Read-NsiDescriptor
    $rules=Get-NsiRules $actual
    if ($null -eq $actual -or $actual -cne $rules.Original) {
        $script:NsiResult.Status=if ($null -eq $actual) { 'ABSENT' } else { 'NOT_MATCHED' }
        $script:NsiResult.Note='未发现已确认的受限权限组合，保留原权限。'
        if ($actual -ceq $rules.Temporary) {
            $script:NsiResult.Status='REVIEW_EXISTING'
            $script:NsiResult.Note='NSI 26 已有同样的授权，来源未核实，未主动更改。若上次意外中断，请核对原权限备份。'
        }
        Write-Status ('[权限] '+$script:NsiResult.Note)
        return
    }
    $script:NsiOriginal=$rules.Original
    $snapshot=[ordered]@{
        Version=1; Key=(Get-NsiKeyPath); Original=$rules.Original; Temporary=$rules.Temporary
        CapturedUtc=[datetime]::UtcNow.ToString('o')
    }
    Write-CapturedBackup 'nsi26-before.json' ([pscustomobject]@{Code=0;Text=($snapshot | ConvertTo-Json -Depth 4)})
    $script:NsiResult.Status='PREPARED'
    $script:NsiResult.Note='原权限已备份，等待核验。'
}
function Restore-NsiPermission($State) {
    $rules=Get-NsiRules $script:NsiOriginal
    for ($attempt=0; $attempt -lt 3; $attempt++) {
        try {
            $after=Read-NsiDescriptor
            if ($State.WriteAttempted -and (Test-NsiGrant $after)) {
                $State.Changed=$true
                Set-NsiDescriptor $after $rules.Original
                $after=Read-NsiDescriptor
            }
            if ($null -eq $after) {
                $State.Status='KEY_ABSENT'
                $State.Note='系统重置后原键已不存在，未重建。'
            } elseif ($after -ceq $rules.Original) {
                $State.Status=if ($State.Changed) { 'RESTORED' } else { 'UNCHANGED' }
                $State.Note='已核对原权限，无临时授权残留。'
            } elseif (!$State.WriteAttempted -or !(Test-NsiGrant $after)) {
                $problem='权限与预期不一致，已保留外部更改。'
                break
            } else { throw '临时权限仍然存在。' }
            $State.Verified=$true
            return
        } catch {
            $problem=$_.Exception.Message
            # Only retry the read/compare/restore sequence, never the reset command.
            if ($attempt -lt 2) { Start-Sleep -Milliseconds 150 }
        }
    }
    $State.Status='RESTORE_FAILED'
    $State.Note='未能确认 NSI 26 临时权限已收回，请核对 nsi26-before.json。'+$problem
    throw $State.Note
}
function Invoke-WithNsiPermission([scriptblock]$Action) {
    if (!$script:NsiOriginal) { & $Action; return }
    $manifest=$script:VerifiedBackup
    if ($script:SelectedMode -cne 'deep' -or !$manifest.Nsi26 -or $script:NsiResult.Status -ne 'PREPARED' -or
        !(Test-BackupIntegrity $script:RunDirectory 'deep' $manifest.Advanced $manifest.Files $true)) {
        throw '权限备份未通过复核，已跳过 IPv4 重置。'
    }
    $rules=Get-NsiRules $script:NsiOriginal
    $state=$script:NsiResult
    if ((Read-NsiDescriptor) -cne $rules.Original) {
        $state.Status='STALE'
        $state.Note='权限在备份后发生变化，未覆盖其他设置。'
        throw $state.Note
    }
    Write-Status '[权限] 仅在 IPv4 重置期间为管理员组临时补充 NSI 26 本项的删除权。'
    $state.Status='APPLYING'
    $primaryNsiError=$null
    try {
        Set-NsiDescriptor $rules.Original $rules.Temporary
        $state.Changed=$true
        if (!(Test-NsiGrant (Read-NsiDescriptor))) { throw '临时权限未通过读回核对。' }
        $state.Status='ACTIVE'
        & $Action
    } catch {
        $primaryNsiError=$_.Exception.Message
        if ($state.Status -eq 'APPLYING') { $primaryNsiError='IPv4 重置未启动。'+$primaryNsiError }
        $state['Failure']=$primaryNsiError
        if ($state.Status -eq 'APPLYING') { throw $primaryNsiError }
        throw
    } finally {
        # Keep the primary failure if cleanup also fails. Never retry the command.
        try { Restore-NsiPermission $state }
        catch {
            if ($primaryNsiError) { throw ($primaryNsiError+' '+$_.Exception.Message) }
            throw
        }
        Write-Status ('[权限] '+$state.Note)
    }
}

function Get-TraceProgram {
    $systemBin = if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) { 'Sysnative' } else { 'System32' }
    Join-Path (Join-Path $env:windir $systemBin) 'wpr.exe'
}

function Assert-TraceSupport {
    $wpr=Get-TraceProgram
    try {
        # Some in-box WPR builds advertise named instances on the start page
        # but return an error for advanced. Never infer support from an error.
        $help=Invoke-Native $wpr @('-help','start')
        if ($help.Code -ne 0 -or $help.Text -notmatch '(?i)-instancename\b') {
            $help=Invoke-Native $wpr @('-help','advanced')
            if ($help.Code -ne 0 -or $help.Text -notmatch '(?i)-instancename\b') {
                throw '无法核实独立跟踪实例支持。'
            }
        }
        $profiles=Invoke-Native $wpr @('-profiles')
        if ($profiles.Code -ne 0 -or $profiles.Text -notmatch '\bRegistry\b' -or $profiles.Text -notmatch '\bFileIO\b') {
            throw '未找到可用的 Registry 和 FileIO 跟踪配置。'
        }
    } catch {
        throw ('WPR 兼容性检查未通过，未执行任何网络重置步骤。'+$_.Exception.Message)
    }
}

function Invoke-TcpIpTraceWindow([scriptblock]$Action) {
    if (-not $script:TraceRequested) { & $Action; return }
    $instance = 'NetworkReset-' + [Guid]::NewGuid().ToString('N')
    $traceFile = Join-Path $script:RunDirectory 'tcpip-events.etl'
    $evidence = [ordered]@{ Requested=$true; Status='START_FAILED'; InstanceName=$instance
        TraceFile=$null; Detail=''; Cleanup='NOT_REQUIRED' }
    $script:TraceEvidence = $evidence
    $startAttempted=$false
    $wpr = Get-TraceProgram
    try {
        Write-ResetStage '正在启动本次 IPv4 系统跟踪'
        Write-Status ("[跟踪] WPR 实例 "+$instance+"；意外中断后可用 wpr -status -instancename "+$instance+" 检查。")
        $startAttempted=$true
        $start = Invoke-Native $wpr @('-start','Registry','-start','FileIO','-instancename',$instance)
        if ($start.Code -ne 0) { throw ("WPR 启动返回退出码 "+$start.Code+"。"+$start.Text.Trim()) }
    } catch {
        $evidence.Detail = $_.Exception.Message
        if ($startAttempted -and $_.Exception.Data['NativeTimedOut']) {
            $evidence.Cleanup='CHECK_INSTANCE'
            try {
                $cancel=Invoke-Native $wpr @('-cancel','-instancename',$instance)
                if ($cancel.Code -eq 0) { $evidence.Cleanup='CANCELLED' }
            } catch { $evidence.Detail+=' 无法确认本次跟踪实例已关闭。' }
        }
        throw ("系统跟踪未开始，已跳过本次 IPv4 重置。此前步骤的结果请见 reset.log。"+$evidence.Detail)
    }
    $evidence.Status = 'RECORDING'
    try { & $Action } finally {
        # 保存/清理跟踪的异常不能替换被跟踪命令本身的结果或异常。
        $stopped = $false
        try {
            try { Write-ResetStage 'IPv4 阶段结束，正在保存系统跟踪文件，可能需要数十秒' } catch { }
            $stop = Invoke-Native $wpr @('-stop',$traceFile,'Network reset IPv4 diagnostics','-skipPdbGen','-instancename',$instance)
            if ($stop.Code -ne 0) { throw ("WPR 保存返回退出码 "+$stop.Code+"。"+$stop.Text.Trim()) }
            $stopped = $true
            if (-not [IO.File]::Exists($traceFile) -or (Get-Item -LiteralPath $traceFile).Length -eq 0) {
                throw 'WPR 已停止，但未生成有效长度的 ETL 文件。'
            }
            $evidence['Sha256']=Get-BackupDigest $traceFile
            $evidence.Status = 'SAVED'
            $evidence.TraceFile = $traceFile
        } catch {
            $evidence.Status = 'SAVE_FAILED'
            $evidence.Detail = $_.Exception.Message
            if (-not $stopped) {
                $evidence.Cleanup = 'CHECK_INSTANCE'
                try {
                    $cancel = Invoke-Native $wpr @('-cancel','-instancename',$instance)
                    if ($cancel.Code -eq 0) { $evidence.Cleanup = 'CANCELLED' }
                    else { $evidence.Detail += " 清理本次实例返回退出码 $($cancel.Code)。" }
                } catch { $evidence.Detail += (" 清理本次实例时出错："+$_.Exception.Message) }
            }
        }
    }
}

function Initialize-NativeApi {
    if ('NetworkReset.Native' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace NetworkReset {
    [StructLayout(LayoutKind.Explicit)]
    public struct OptionValue {
        [FieldOffset(0)] public uint Number;
        [FieldOffset(0)] public IntPtr Text;
        [FieldOffset(0)] public System.Runtime.InteropServices.ComTypes.FILETIME Time;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct PerConnOption { public uint Option; public OptionValue Value; }
    [StructLayout(LayoutKind.Sequential)]
    public struct PerConnList {
        public uint Size;
        public IntPtr Connection;
        public uint Count;
        public uint Error;
        public IntPtr Options;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct WinHttpInfo { public uint AccessType; public IntPtr Proxy; public IntPtr Bypass; }
    public class ProxySnapshot {
        public uint Flags;
        public string Proxy;
        public string Bypass;
        public string PacUrl;
    }
    public static class Native {
        [DllImport("advapi32.dll", ExactSpelling=true)]
        static extern int RegSetKeySecurity(Microsoft.Win32.SafeHandles.SafeRegistryHandle handle, uint information, byte[] descriptor);
        public static void SetKeyDacl(Microsoft.Win32.SafeHandles.SafeRegistryHandle handle, byte[] descriptor) {
            const uint DACL_SECURITY_INFORMATION=4;
            int error=RegSetKeySecurity(handle,DACL_SECURITY_INFORMATION,descriptor);
            if (error!=0) throw new Win32Exception(error);
        }
        [DllImport("wininet.dll", EntryPoint="InternetQueryOptionW", SetLastError=true)]
        static extern bool Query(IntPtr h, uint option, ref PerConnList data, ref uint length);
        [DllImport("wininet.dll", EntryPoint="InternetSetOptionW", SetLastError=true)]
        static extern bool Set(IntPtr h, uint option, ref PerConnList data, uint length);
        [DllImport("wininet.dll", EntryPoint="InternetSetOptionW", SetLastError=true)]
        static extern bool Notify(IntPtr h, uint option, IntPtr data, uint length);
        [DllImport("winhttp.dll", SetLastError=true)]
        static extern bool WinHttpGetDefaultProxyConfiguration(out WinHttpInfo info);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr SendMessageTimeout(IntPtr window, uint msg, IntPtr wparam,
            string lparam, uint flags, uint timeout, out IntPtr result);
        static void Require(bool result) {
            if (!result) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public static ProxySnapshot ReadUserProxy() {
            uint[] codes = new uint[] {10,2,3,4};
            int size = Marshal.SizeOf(typeof(PerConnOption));
            IntPtr memory = Marshal.AllocHGlobal(size * codes.Length);
            bool queried = false;
            try {
                for (int i=0;i<codes.Length;i++) {
                    PerConnOption item = new PerConnOption();
                    item.Option = codes[i];
                    Marshal.StructureToPtr(item, IntPtr.Add(memory,size*i), false);
                }
                PerConnList list = new PerConnList();
                list.Size=(uint)Marshal.SizeOf(typeof(PerConnList));
                list.Count=(uint)codes.Length; list.Options=memory;
                uint length=list.Size;
                Require(Query(IntPtr.Zero,75,ref list,ref length));
                queried=true;
                ProxySnapshot snapshot = new ProxySnapshot();
                for (int i=0;i<codes.Length;i++) {
                    PerConnOption item=(PerConnOption)Marshal.PtrToStructure(IntPtr.Add(memory,size*i),typeof(PerConnOption));
                    if (i==0) snapshot.Flags=item.Value.Number;
                    else {
                        string text=item.Value.Text==IntPtr.Zero ? "" : Marshal.PtrToStringUni(item.Value.Text);
                        if(i==1) snapshot.Proxy=text;
                        if(i==2) snapshot.Bypass=text;
                        if(i==3) snapshot.PacUrl=text;
                    }
                }
                return snapshot;
            } finally {
                if(queried) for(int i=1;i<codes.Length;i++) {
                    PerConnOption item=(PerConnOption)Marshal.PtrToStructure(IntPtr.Add(memory,size*i),typeof(PerConnOption));
                    if(item.Value.Text!=IntPtr.Zero) GlobalFree(item.Value.Text);
                }
                Marshal.FreeHGlobal(memory);
            }
        }
        public static void SetUserDirect() {
            uint[] codes=new uint[] {1,2,3,4};
            int size=Marshal.SizeOf(typeof(PerConnOption));
            IntPtr memory=Marshal.AllocHGlobal(size*codes.Length);
            IntPtr empty=Marshal.StringToHGlobalUni("");
            try {
                for(int i=0;i<codes.Length;i++) {
                    PerConnOption item=new PerConnOption();
                    item.Option=codes[i];
                    if(i==0) item.Value.Number=1;
                    else item.Value.Text=empty;
                    Marshal.StructureToPtr(item,IntPtr.Add(memory,size*i),false);
                }
                PerConnList list=new PerConnList();
                list.Size=(uint)Marshal.SizeOf(typeof(PerConnList));
                list.Count=(uint)codes.Length;list.Options=memory;
                Require(Set(IntPtr.Zero,75,ref list,list.Size));
                Require(Notify(IntPtr.Zero,39,IntPtr.Zero,0));
                Require(Notify(IntPtr.Zero,37,IntPtr.Zero,0));
                Require(Notify(IntPtr.Zero,95,IntPtr.Zero,0));
            } finally {
                Marshal.FreeHGlobal(empty);
                Marshal.FreeHGlobal(memory);
            }
        }
        public static uint ReadWinHttpAccessType() {
            WinHttpInfo info;
            Require(WinHttpGetDefaultProxyConfiguration(out info));
            try { return info.AccessType; }
            finally {
                if(info.Proxy!=IntPtr.Zero) GlobalFree(info.Proxy);
                if(info.Bypass!=IntPtr.Zero) GlobalFree(info.Bypass);
            }
        }
        public static bool NotifyEnvironment() {
            IntPtr result;
            return SendMessageTimeout(new IntPtr(0xffff),0x1a,IntPtr.Zero,
                "Environment",2,3000,out result)!=IntPtr.Zero;
        }
        public static int OptionSize() {return Marshal.SizeOf(typeof(PerConnOption));}
        public static int OptionValueOffset() {return Marshal.OffsetOf(typeof(PerConnOption),"Value").ToInt32();}
        public static int ListSize() {return Marshal.SizeOf(typeof(PerConnList));}
    }
}
'@
}

function Write-Status([string]$Text) {
    Write-Host $Text
    if ($script:LogFile) { Add-Content -LiteralPath $script:LogFile -Value $Text -Encoding UTF8 }
}
function Write-ResetStage([string]$Text,[switch]$Finished) {
    if (!$script:TotalStages) {
        Write-Status ("[进度] "+$Text)
        return
    }
    # Backup and final report each count as one stage. The counter is a count of
    # finished stages, including partial failures, not a success percentage.
    $done=if ($Finished) { $script:TotalStages } else { 1+$script:Steps.Count }
    Write-Status ("[进度 {0}/{1}] {2}" -f $done,$script:TotalStages,$Text)
}
function Set-ResetStageCount {
    # These are tool operations. Windows supplies its own IPv4 substeps entirely at runtime.
    $script:StepPlan=@(
        if ($script:SelectedMode -eq 'adapters') { 'adapters' }
        else {
            'user-proxy'; 'winhttp'
            if ($script:AdvancedProxySupported) {
                if ($script:AdvancedBackupReady) { 'advanced-user'; 'advanced-machine' }
                else { 'advanced-unavailable' }
            }
            'autoproxy'; 'environment'; 'dns'
            if ($script:SelectedMode -eq 'deep') { 'winsock'; 'ipv4' }
        }
    )
    $script:TotalStages=2+$script:StepPlan.Count
    Write-Status ('[计划] '+($script:StepPlan -join ' '))
    Write-Status ('[跟踪请求] '+[int][bool]$script:TraceRequested)
}
function Assert-ExecutedPlan {
    if (!$script:StepPlan.Count -or $script:Steps.Count -ne $script:StepPlan.Count -or
        ($script:Steps.StepId -join ' ') -cne ($script:StepPlan -join ' ')) {
        throw '执行明细与开始时的计划不一致，已停止，不能核实全部完成。'
    }
}
function Wait-ResetChild($Process,[string]$Directory,[int]$MaxWaitMs=2400000) {
    # The interactive parent must never block the elevated writer. Publish complete
    # status lines only, even when polling between UTF-8 writes.
    $path=Join-Path $Directory 'reset.log'
    $seen=0
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $nextNotice=5
    do {
        $ended=$Process.WaitForExit(200)
        if (!$ended -and $timer.ElapsedMilliseconds -ge $MaxWaitMs) {
            throw '等待管理员进程超时，后台操作可能仍在进行。请查看本次记录，勿重复运行或强制结束清理。'
        }
        try {
            if ([IO.File]::Exists($path)) {
                $stream=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
                try {
                    $reader=[IO.StreamReader]::new($stream,[Text.Encoding]::UTF8,$true)
                    try { $lines=$reader.ReadToEnd() -split '\r?\n' }
                    finally { $reader.Dispose() }
                } finally { $stream.Dispose() }
                while ($seen -lt $lines.Length-1) {
                    $row=$lines[$seen]
                    if ($row -match '^\[(进度(?: \d+/\d+)?|开始|成功|失败|未核实|部分完成|跟踪|权限|检查|核对|备份|中止|提示)\] ') {
                        Write-Host $row
                        $nextNotice=$timer.Elapsed.TotalSeconds+5
                    }
                    $seen++
                }
            }
        } catch { } # A concurrent append is retried at the next poll.
        if (!$ended -and $timer.Elapsed.TotalSeconds -ge $nextNotice) {
            Write-Host ("[等待] 仍在执行，已用 {0} 秒。请保持窗口打开。" -f [int]$timer.Elapsed.TotalSeconds)
            $nextNotice=$timer.Elapsed.TotalSeconds+5
        }
    } until ($ended)
}

# netiohlp can return ERROR_SUPPRESS_OUTPUT after a full or partial reset.
# Item names, order and counts belong to this invocation, not to the tool.
function Get-TcpIpSubsteps([string]$StdOut, [string]$StdErr) {
    $failures=New-Object 'System.Collections.Generic.List[object]'
    $total=0
    $complete=(!$StdErr.Length -and $StdOut -notmatch '[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F\u00AD\u2028\u2029\uFFFD\p{Cf}]')
    # Do not let text indicating failure hide inside a nominally successful line.
    if ($StdOut -match '(?i)\b(?:access\s+(?:is\s+)?denied|failed|failure|error|unsuccessful|aborted|cancel(?:ed|led))\b|拒绝访问|访问被拒绝?|拒絕存取|存取被拒絕|失败|失敗|错误|錯誤|未完成|未成功') { $complete=$false }
    $pattern='^[ \t]*(?:(?<en>Resetting)\b|(?:正在)?(?:重置|重设|重設))[ \t]*(?<name>.*?)[,，:：][ \t]*(?<status>OK|done|completed|success(?:ful)?|(?:已)?完成|(?:已)?成功|确定|確定|failed|失败|失敗)(?:[.!。！:：][ \t]*|[ \t]+|(?=[,，])|$)(?<detail>.*)$'
    # A name may contain punctuation. Reject a second result, an embedded command or a diagnostic,
    # even if a final success marker follows it. Never maintain a dictionary of interface names.
    $ambiguous='(?i)\b(?:resetting|skipped|timed\s+out|timeout|not\s+(?:executed|reset|completed|ok|done|successful|supported|available|processed)|incomplete|unsuccessful|unsupported|warning|unknown|denied|unable|cannot|pending|invalid|unverified|aborted|cancel(?:ed|led))\b|正在(?:重置|重设|重設)|超时|超時|逾時|未执行|未執行|未能|未重置|未重設|跳过|跳過|略過|忽略|中止|终止|終止|不支持|不支援|警告|取消|未核实|未核實|无法|無法|未知|拒绝|拒絕|无权限|無權限|[,，:：]\s*$|[,，:：]\s*[,，:：]'
    $rowPattern=[regex]::new($pattern,[Text.RegularExpressions.RegexOptions]'IgnoreCase,CultureInvariant')
    foreach ($source in @(@{Name='stdout'; Text=$StdOut}, @{Name='stderr'; Text=$StdErr})) {
        if (!$source.Text.Length) { continue }
        $lines=$source.Text.TrimEnd([char[]]@(13,10)) -split '\r\n|\n|\r'
        if ($source.Name -eq 'stdout') {
            # A restart message can follow a partial failure. Require it last
            # and account for every preceding line, including anonymous rows.
            $end=$lines[-1].Trim(' ',[char]9)
            $english=$end -match '^Restart (?:the|your) computer to complete (?:this|the) (?:action|operation)[.!]?$'
            if (!$english -and $end -notmatch '^(?:请|請)?(?:重新(?:启动|啟動)|重启|重啟)(?:您的|你的)?(?:计算机|电脑|電腦)(?:来|來|以)完成(?:此|该|該|这项|這項)(?:操作|动作|動作)[。.!！]?$') {
                $complete=$false
            }
        }
        $ordinal=0
        $firstFailure=$failures.Count
        for ($i=0; $i -lt $lines.Count; $i++) {
            $row=$rowPattern.Match($lines[$i])
            if (!$row.Success) {
                if ($i -ne $lines.Count-1) { $complete=$false }
                continue
            }
            $ordinal++
            $status=$row.Groups['status'].Value
            $detail=$row.Groups['detail'].Value.Trim(' ',[char]9)
            $name=$row.Groups['name'].Value.Trim()
            if ($status -notin @('failed','失败','失敗')) {
                if ($detail.Length -or $name -match $ambiguous -or
                    $english -ne $row.Groups['en'].Success -or
                    $english -ne ($status -match '^[A-Za-z]+$')) {
                    $complete=$false
                }
                continue
            }
            $complete=$false
            # Streams are drained separately. An error in the other stream has no row-level ordering.
            if (!$detail) {
                $next=$i+1
                while ($next -lt $lines.Count -and [string]::IsNullOrWhiteSpace($lines[$next])) { $next++ }
                if ($next -lt $lines.Count) { $detail=$lines[$next].Trim() }
            }
            $reason=$null
            if ($detail -match '^(?:Access (?:is )?denied|拒绝访问|访问被拒绝|拒絕存取|存取被拒絕)[.!。！]?$') { $reason='AccessDenied' }
            elseif ($detail -match '^(?:The system cannot find the (?:file|path) specified|系统找不到指定的(?:文件|路径))[.!。！]?$') { $reason='NotFound' }
            elseif ($detail -match '^(?:A required privilege is not held by the client|客户端没有所需的特权)[.!。！]?$') { $reason='PrivilegeNotHeld' }
            $failures.Add([pscustomobject]@{
                Name=if ($name) { $name } else { $null }
                Ordinal=$ordinal; StreamTotal=0; Stream=$source.Name; Line=$i+1; Reason=$reason
            })
        }
        if ($source.Name -eq 'stdout' -and $ordinal -ne ($lines.Count-1)) { $complete=$false }
        $total+=$ordinal
        for ($j=$firstFailure; $j -lt $failures.Count; $j++) { $failures[$j].StreamTotal=$ordinal }
    }
    return [pscustomobject]@{Total=$total; Failures=@($failures.ToArray()); Complete=($complete -and $total -gt 0)}
}

function Test-CompletedIPv4Output($Command,[string]$StdOut,[string]$StdErr) {
    if (($Command.ExitCode -isnot [int] -and $Command.ExitCode -isnot [long]) -or $Command.ExitCode -notin @(0,1) -or
        ![string]::Equals($Command.Executable,'netsh.exe',[StringComparison]::OrdinalIgnoreCase) -or
        $Command.Arguments.Count -ne 3 -or ![string]::Equals(($Command.Arguments -join ' '),'interface ipv4 reset') -or
        ![string]::Equals($Command.LogFile,'tcpip-reset.log') -or $Command.Substeps.Total -le 0 -or
        ($Command.Substeps.Total -isnot [int] -and $Command.Substeps.Total -isnot [long]) -or
        $Command.Substeps.Failures -isnot [array] -or $Command.Substeps.Failures.Count -or $StdErr.Length -or
        ($null -ne $Command.Substeps.Complete -and ![object]::Equals($Command.Substeps.Complete,$true))) { return $false }
    $parsed=Get-TcpIpSubsteps $StdOut $StdErr
    return ($parsed.Complete -and $parsed.Total -eq $Command.Substeps.Total)
}
function Get-IPv4CompletionNote($Command) {
    return ('[核对] IPv4 {0}/{0} 个子项已按完整输出核实。netsh 原始退出码 {1}。' -f $Command.Substeps.Total,$Command.ExitCode)
}

# Verify one immutable view of the child transcript. Receipt metadata and
# stdout ordinals have a fixed format. The set of reset items does not.
function Get-VerifiedIPv4Digest([string]$Directory,$Command,$Live,[switch]$RequireDigest,[int]$StepCount=-1) {
    if (!$Command.StartedUtc -or !$Command.FinishedUtc -or [int]$Command.ProcessId -le 0) { return }
    $begin=([datetimeoffset]$Command.StartedUtc).UtcDateTime
    $finish=([datetimeoffset]$Command.FinishedUtc).UtcDateTime
    if ($finish -lt $begin) { return }
    $path=Join-Path $Directory 'tcpip-reset.log'
    if (![IO.File]::Exists($path)) { return }
    $file=Get-Item -LiteralPath $path -ErrorAction Stop
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -gt 1048576) { return }
    $bytes=[IO.File]::ReadAllBytes($path)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $digest=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') }
    finally { $sha.Dispose() }
    if (($RequireDigest -or $Command.TranscriptSha256) -and ![string]::Equals($digest,$Command.TranscriptSha256)) { return }

    $text=[Text.UTF8Encoding]::new($false,$true).GetString($bytes)
    if ($text.Length -and $text[0] -eq [char]0xfeff) { $text=$text.Substring(1) }
    $raw=$text -split '\r?\n'
    # Four headers, payload, two trailers, and the final line terminator.
    if ($raw.Count -le 7 -or $raw[0] -notmatch '^Executable=(?:.*\\)?netsh\.exe$' -or
        !$raw[1].Equals('Arguments=interface ipv4 reset') -or !$raw[2].Equals('PID='+$Command.ProcessId) -or
        !$raw[3].Equals('StartedUtc='+$begin.ToString('o')) -or !$raw[-3].Equals('FinishedUtc='+$finish.ToString('o')) -or
        !$raw[-2].Equals('ExitCode='+$Command.ExitCode) -or $raw[-1].Length) { return }

    $stdout=[Text.StringBuilder]::new()
    for ($i=4; $i -lt $raw.Count-3; $i++) {
        $prefix='[stdout:'+($i-3)+'] '
        if (!$raw[$i].StartsWith($prefix,[StringComparison]::Ordinal)) { return }
        [void]$stdout.AppendLine($raw[$i].Substring($prefix.Length))
    }
    $captured=$stdout.ToString()
    if ($null -ne $Live -and ($Live.StdErr.Length -or !$captured.Equals($Live.StdOut,[StringComparison]::Ordinal))) { return }
    if (!(Test-CompletedIPv4Output $Command $captured '')) { return }
    # reset.log is captured separately from the in-memory streams. Verify the
    # whole block at the same finish time, also for older runs with no digest.
    $main=Join-Path $Directory 'reset.log'
    if (![IO.File]::Exists($main)) { return }
    $mainInfo=Get-Item -LiteralPath $main -ErrorAction Stop
    if (($mainInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $mainInfo.Length -gt 8388608) { return }
    $log=[IO.File]::ReadAllText($main,[Text.UTF8Encoding]::new($false,$true))
    $nl=[Environment]::NewLine
    $block=$nl+$captured+$nl+$nl+'[返回] '+$finish.ToString('o')+' ExitCode='+$Command.ExitCode+$nl
    $pos=$log.IndexOf($block,[StringComparison]::Ordinal)
    if ($pos -le 0 -or $pos -ne $log.LastIndexOf($block,[StringComparison]::Ordinal)) { return }
    $before=$log.Substring(0,$pos)
    if ($before -notmatch '\A\[进度\] [^\r\n]+\r?\n开始：[^\r\n]+；模式：deep\r?\n' -or
        $before -notmatch '(?m)^\[(?:进度 \d+/\d+|权限|跟踪|核对|提示)\] [^\r\n]+\z' -or
        $before -notmatch '(?m)^\[开始\] 重置 TCP/IP 协议栈\r?\n\[准备\] \S+ netsh\.exe interface ipv4 reset\r?$') { return }
    if ($null -eq $Live) {
        # Only a final report with the matching end-of-run record can be reviewed.
        if ($StepCount -ge 0) {
            # Count the steps actually started by the tool. There is no
            # fixed number of steps or netsh output rows across systems.
            $starts=[regex]::Matches($log,'(?m)^\[进度 \d+/\d+\] [^\r\n]+\r?\n\[开始\] [^\r\n]+\r?$')
            if ($starts.Count -ne $StepCount) { return }
        }
        $after=$log.Substring($pos+$block.Length)
        if ($after -notmatch '(?m)^\[进度 ([1-9]\d*)/\1\] 执行结束，请查看报告\r?$' -or
            $after -notmatch '(?m)^请保存工作并手动重启电脑[^\r\n]*。\r?\n\z') { return }
    }
    return $digest
}

function Get-NativeEncoding {
    if (-not $script:NativeEncoding) {
        $codePage = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\CodePage' -Name OEMCP).OEMCP
        $script:NativeEncoding = [Text.Encoding]::GetEncoding([int]$codePage)
    }
    return $script:NativeEncoding
}
function Convert-NativeLine([string]$Text,[int]$ReaderCodePage=28591) {
    # Latin-1 preserves all bytes 1:1 while ReadLineAsync handles buffering. A BOM may
    # already have switched StreamReader to UTF-8/UTF-16. Decode a complete line only.
    if ($ReaderCodePage -ne 28591 -or $Text -notmatch '[^\x00-\x7F]') { return $Text }
    if (!$script:StrictUtf8) { $script:StrictUtf8=[Text.UTF8Encoding]::new($false,$true) }
    $bytes=[Text.Encoding]::GetEncoding(28591).GetBytes($Text)
    try { return $script:StrictUtf8.GetString($bytes) }
    catch [Text.DecoderFallbackException] { return (Get-NativeEncoding).GetString($bytes) }
}
function Invoke-Native([string]$File, [string[]]$Arguments) {
    if (-not [IO.File]::Exists($File)) { throw "找不到系统命令：$File" }
    # Fixed arguments and file names only. No shell and no interpreted command string.
    $parts=foreach ($arg in $Arguments) {
        if ($arg -match '["\r\n]') { throw '系统命令参数格式不正确。' }
        if ($arg -match '\s' -or !$arg.Length) { '"'+$arg+'"' } else { $arg }
    }
    Invoke-TracedNative $File ($parts -join ' ') '' $null
}
function Invoke-TracedNative([string]$File, [string]$CommandLine, [string]$TracePath, [Collections.IDictionary]$CommandRecord,[int]$TimeoutMs=0) {
    $exe=[IO.Path]::GetFileName($File)
    if ($TimeoutMs -le 0) {
        $TimeoutMs=if ($exe -eq 'netcfg.exe' -or ($exe -eq 'wpr.exe' -and $CommandLine -match '^-stop ')) { 900000 }
            elseif ($TracePath -or $exe -eq 'wpr.exe') { 180000 }
            else { 90000 }
    }
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $File
    $info.Arguments = $CommandLine
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.Encoding]::GetEncoding(28591)
    $info.StandardErrorEncoding = $info.StandardOutputEncoding
    $process = New-Object Diagnostics.Process
    $process.StartInfo = $info
    $log = [IO.TextWriter]::Null
    if ($TracePath) {
        $stream = [IO.File]::Open($TracePath,'CreateNew','Write','Read')
        $log = [IO.StreamWriter]::new($stream,[Text.Encoding]::UTF8)
        $log.AutoFlush = $true
    }
    try {
        $log.WriteLine('Executable=' + $info.FileName)
        $log.WriteLine('Arguments=' + $info.Arguments)
        if (-not $process.Start()) { throw '未能启动网络命令。' }
        $processId=$process.Id
        if ($null -ne $CommandRecord) { $CommandRecord['ProcessId']=$processId }
        $startedUtc=$process.StartTime.ToUniversalTime()
        if ($null -ne $CommandRecord) { $CommandRecord['StartedUtc']=$startedUtc.ToString('o') }
        $pipes=@(
            [pscustomobject]@{Name='stdout';Reader=$process.StandardOutput;Next=$null;Number=0;Text=[Text.StringBuilder]::new()}
            [pscustomobject]@{Name='stderr';Reader=$process.StandardError;Next=$null;Number=0;Text=[Text.StringBuilder]::new()}
        )
        foreach ($pipe in $pipes) { $pipe.Next=$pipe.Reader.ReadLineAsync() }
        $logError=$null
        try {
            $log.WriteLine('PID=' + $processId)
            $log.WriteLine('StartedUtc=' + $startedUtc.ToString('o'))
        } catch { $logError=$_.Exception.Message }
        # Each pipe has one pending read. Flush each complete line while the process is alive.
        $active=$pipes
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $nextNotice=5
        while ($active.Count -gt 0 -or !$process.HasExited) {
            $remaining=[long]$TimeoutMs-$watch.ElapsedMilliseconds
            if ($remaining -le 0) {
                # Stop only this owned native command. Keep the runner alive for its ACL and WPR finally blocks.
                $exited=$process.HasExited
                if (!$exited) {
                    try {
                        if (!$process.WaitForExit(500)) { $process.Kill() }
                        $exited=$process.WaitForExit(5000)
                    } catch { $exited=$process.HasExited }
                }
                if ($null -ne $CommandRecord) {
                    $CommandRecord['TimedOut']=$true
                    $CommandRecord['ExitConfirmed']=$exited
                    if ($exited) {
                        $CommandRecord['ExitCode']=$process.ExitCode
                        $CommandRecord['FinishedUtc']=$process.ExitTime.ToUniversalTime().ToString('o')
                    }
                }
                $state=if ($exited) { '已确认该子进程退出' } else { '尚不能确认该子进程退出，请勿重试' }
                try { $log.WriteLine("TimeoutMs=$TimeoutMs ExitConfirmed=$exited") } catch { $logError=$_.Exception.Message }
                $err=[TimeoutException]::new("$exe 等待超时（PID $processId）。$state。请核对记录和当前配置。")
                $err.Data['NetworkResetUnverified']=$true
                $err.Data['NativeTimedOut']=$true
                throw $err
            }
            $poll=[int][Math]::Min([long]1000,$remaining)
            if ($active.Count) { $ready=[Threading.Tasks.Task]::WaitAny([Threading.Tasks.Task[]]@($active.Next),$poll) }
            else { [void]$process.WaitForExit($poll); $ready=-1 }
            if ($watch.Elapsed.TotalSeconds -ge $nextNotice) {
                $nextNotice+=5
                Write-Host ("[等待] {0} 仍在执行，已等待 {1} 秒。" -f [IO.Path]::GetFileName($File),[int]$watch.Elapsed.TotalSeconds)
            }
            if ($ready -lt 0) { continue }
            foreach ($pipe in $active) {
                if (-not $pipe.Next.IsCompleted) { continue }
                $line=$pipe.Next.GetAwaiter().GetResult()
                if ($null -eq $line) { $pipe.Next=$null; continue }
                $line=Convert-NativeLine $line $pipe.Reader.CurrentEncoding.CodePage
                $pipe.Number++
                [void]$pipe.Text.AppendLine($line)
                if ($TracePath -and $line.Trim()) {
                    $tag=if ([IO.Path]::GetFileName($TracePath) -eq 'tcpip-reset.log') { 'IPv4' } else { '网卡重装' }
                    Write-Host ("[$tag] "+$line)
                }
                if (-not $logError) {
                    try { $log.WriteLine(('[{0}:{1}] {2}' -f $pipe.Name,$pipe.Number,$line)) }
                    catch { $logError=$_.Exception.Message }
                }
                $pipe.Next=$pipe.Reader.ReadLineAsync()
            }
            $active=@($pipes | Where-Object { $null -ne $_.Next })
        }
        $finishedUtc=$process.ExitTime.ToUniversalTime()
        if ($null -ne $CommandRecord) {
            $CommandRecord['ExitCode']=$process.ExitCode
            $CommandRecord['FinishedUtc']=$finishedUtc.ToString('o')
        }
        if ($logError) { throw "命令已退出（退出码 $($process.ExitCode)），专用日志写入不完整：$logError" }
        $log.WriteLine('FinishedUtc=' + $finishedUtc.ToString('o'))
        $log.WriteLine('ExitCode=' + $process.ExitCode)
        $stdout=$pipes[0].Text.ToString()
        $stderr=$pipes[1].Text.ToString()
        [pscustomobject]@{
            Code=$process.ExitCode; Text=($stdout + [Environment]::NewLine + $stderr)
            StdOut=$stdout; StdErr=$stderr; ProcessId=$processId; StartedUtc=$startedUtc; FinishedUtc=$finishedUtc
        }
    } finally {
        if ($TracePath) { $log.Dispose() }
        $process.Dispose()
    }
}
function ConvertFrom-AdvancedProxy([string]$Text) {
    $i=$Text.IndexOf('{'); $j=$Text.LastIndexOf('}')
    if ($i -lt 0 -or $j -le $i -or $Text.Substring($j+1).Trim() -or
        $Text.Substring(0,$i) -match '(?i)\b(error|failed|help|usage|denied)\b|拒绝|失败|错误|用法') { throw '高级代理备份格式无效。' }
    try { $item=$Text.Substring($i,$j-$i+1) | ConvertFrom-Json -ErrorAction Stop }
    catch { throw '高级代理备份缺少有效的配置对象。' }
    foreach ($key in 'ProxyIsEnabled','AutoConfigIsEnabled','AutoDetect','PerUserProxySettings') {
        if ($item.$key -isnot [bool] -or [regex]::Matches($Text,('"'+$key+'"\s*:'),'IgnoreCase').Count -ne 1) {
            throw '高级代理备份状态字段不完整。'
        }
    }
    if (($item.ProxyIsEnabled -and [string]::IsNullOrWhiteSpace($item.Proxy)) -or
        ($item.AutoConfigIsEnabled -and [string]::IsNullOrWhiteSpace($item.AutoConfigUrl))) { throw '高级代理备份缺少启用的代理或 PAC 地址。' }
    return $item
}
function Get-WinHttpScopes {
    # show advproxy reports the effective scope only. Record the two stores independently,
    # including the distinction between an absent value and an unreadable one.
    $path='SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections'
    $result=[ordered]@{}
    foreach ($scope in 'User','Machine') {
        $base=if ($scope -eq 'User') { [Microsoft.Win32.Registry]::CurrentUser } else { [Microsoft.Win32.Registry]::LocalMachine }
        $key=$base.OpenSubKey($path,$false)
        $values=[ordered]@{}
        try {
            foreach ($name in 'WinHttpSettings','DefaultConnectionSettings') {
                $present=$null -ne $key -and $key.GetValueNames() -contains $name
                $encoded=$null
                if ($present) {
                    $bytes=$key.GetValue($name)
                    if ($bytes -isnot [byte[]] -or $bytes.Length -lt 12) { throw '无法核实 WinHTTP 原始配置。' }
                    $encoded=[Convert]::ToBase64String($bytes)
                }
                $values[$name]=[ordered]@{Present=[bool]$present; Binary=$encoded}
            }
        } finally { if ($key) { $key.Dispose() } }
        $result[$scope]=$values
    }
    return $result
}
function Assert-WinHttpScopes($Scopes) {
    foreach ($scope in 'User','Machine') {
        foreach ($name in 'WinHttpSettings','DefaultConnectionSettings') {
            $entry=$Scopes.$scope.$name
            if ($entry.Present -isnot [bool] -or !$entry.PSObject.Properties['Binary']) { throw '备份缺少 WinHTTP 作用域的原值。' }
            if ($entry.Present) {
                try { $valid=($entry.Binary -is [string] -and [Convert]::FromBase64String($entry.Binary).Length -ge 12) }
                catch { $valid=$false }
                if (!$valid) { throw '备份中的 WinHTTP 数据不完整。' }
            } elseif ($null -ne $entry.Binary) { throw '备份中的 WinHTTP 原值状态冲突。' }
        }
    }
}
function Test-NativeIssue([string]$Text) {
    # Match diagnostic sentences. Ignore device names and paths in otherwise successful messages.
    if ($Text -match '(?i)\b(?:not\s+(?:successfully|successful|completed|reset|cleared|permitted|allowed|available)|(?:could|can|did|does|was|is)\s+not\s+(?:be\s+)?(?:reset|execute|complete|perform|flush|start|save)|incomplete|unsuccessful|timed\s+out|denied|invalid\s+(?:command|syntax|argument|parameter)|syntax error|skipped|cancel(?:ed|led))\b|未能|未完成|未成功|未重置|未重設|未执行|未執行|未清除|未刷新|无法完成|無法完成|拒绝执行|不支援|并未|逾時') { return $true }
    return $Text -match '(?im)^\s*(?:(?:the\s+)?(?:error\b(?!s?\s*[:=]\s*0\b)|access (?:is )?denied\b|parameter is incorrect\b|system cannot find\b|command (?:was )?not found\b|invalid (?:argument|parameter|syntax)\b|usage\s*:|failed\b|failure\b|unable to\b|cannot\b|timed out\b|not supported\b)|(?:发生|發生)?(?:错误|錯誤|失败|失敗|拒绝访问|拒絕存取|访问被拒|存取被拒|无法|無法|参数错误|參數錯誤|参数不正确|參數不正確|找不到|系统找不到|系統找不到|用法|语法错误|该命令不可用|不支持|超时|未执行))|\b(?:failed|unsuccessful|aborted|access (?:is )?denied|returned error|has occurred|not recognized|not found|operation timed out)\b|失败|失敗|拒绝访问|拒絕存取|发生错误|發生錯誤|\uFFFD'
}
function Test-NativeProof([string]$Executable,[string[]]$Arguments,[string]$Text,[switch]$Legacy) {
    # Old netsh logs contain UTF-8 bytes decoded as code page 936. Accept
    # only a complete known response, never a guess based on a partial line.
    if ($Legacy -and [IO.Path]::GetFileName($Executable) -ieq 'netsh.exe') {
        $known=switch ($Arguments -join ' ') {
            'winsock reset' { '成功地重置 Winsock 目录。'; '你必须重新启动计算机才能完成重置。' }
            'winhttp reset proxy' { '当前的 WinHTTP 代理服务器设置:'; '直接访问(没有代理服务器)。' }
            'winhttp reset autoproxy' { '已重置代理自动发现服务。' }
        }
        if ($known) {
            $oem=[Text.Encoding]::GetEncoding(936)
            $expected=foreach ($line in $known) { $oem.GetString([Text.Encoding]::UTF8.GetBytes($line)) }
            $actual=foreach ($line in $Text -split '\r?\n') { if ($line.Trim()) { $line.Trim() } }
            if ([string]::Equals(($actual -join [char]10),($expected -join [char]10),[StringComparison]::Ordinal)) { return $true }
        }
    }
    if (Test-NativeIssue $Text) { return $false }
    $name=[IO.Path]::GetFileName($Executable)
    $command=$Arguments -join ' '
    if ($name -eq 'ipconfig.exe' -and $command -eq '/flushdns') {
        return ($Text -match '(?i)DNS' -and $Text -match '(?i)\bsuccessfully\b.*\bflush(?:ed)?\b|\bflush(?:ed)?\b.*\bsuccessfully\b|(?:成功|已)(?:地)?(?:清除|刷新|清空|清理)')
    }
    if ($name -eq 'netcfg.exe' -and $command -eq '-d') {
        return $Text -match '(?i)\b(?:successfully|completed|reboot|restart)\b|成功|已完成|重启|重新启动|重新啟動'
    }
    if ($name -ne 'netsh.exe') { return $false }
    switch -Regex ($command) {
        '^winsock reset$' { return ($Text -match '(?i)winsock' -and $Text -match '(?i)\bsuccessfully\b|成功|已重置|已重設') }
        '^winhttp reset proxy$' { return ($Text -match '(?i)direct access|直接访问|直接存取|直接連線|直接连接|no proxy server|沒有 Proxy 伺服器') }
        '^winhttp reset autoproxy$' { return ($Text -match '(?i)^\s*ok[.!]?\s*$|(?:already|successfully|was|has been|is)\s+reset\b|\breset\s+(?:successfully|the (?:auto|winhttp))|(?:已经|已經|已|成功)(?:地)?(?:重置|重設|清除)') }
        '^winhttp set advproxy setting-scope=(user|machine) settings-file=.+' {
            $perUser=$Matches[1] -eq 'user'
            try { $cfg=ConvertFrom-AdvancedProxy $Text } catch { return $false }
            return ($cfg.PerUserProxySettings -eq $perUser -and !$cfg.ProxyIsEnabled -and !$cfg.AutoConfigIsEnabled -and !$cfg.AutoDetect)
        }
    }
    return $false
}
function Invoke-CheckedNative([string]$File, [string[]]$Arguments, [string]$TcpIpLogPath, [int[]]$SuccessCodes=@(0), [string]$CommandLogPath) {
    $script:StepCommand=[ordered]@{
        Executable=[IO.Path]::GetFileName($File); Arguments=$Arguments
        StartedUtc=[datetime]::UtcNow.ToString('o'); FinishedUtc=$null; ExitCode=$null
    }
    $tag=if ($TcpIpLogPath) { '[准备]' } else { '[命令]' }
    Add-Content -LiteralPath $script:LogFile -Encoding UTF8 -Value ($tag+' '+$script:StepCommand.StartedUtc+' '+$script:StepCommand.Executable+' '+($Arguments -join ' '))
    $result = if ($TcpIpLogPath) {
        # 该分支仅接收固定的 netsh 子命令，日志路径不传给 netsh。
        $script:StepCommand.StartedUtc=$null
        $script:StepCommand['LogFile']=[IO.Path]::GetFileName($TcpIpLogPath)
        Invoke-TcpIpTraceWindow {
            Write-ResetStage '核对本次权限后重置 IPv4'
            Invoke-WithNsiPermission {
                Invoke-TracedNative $File ($Arguments -join ' ') $TcpIpLogPath $script:StepCommand
            }
        }
    } elseif ($CommandLogPath) {
        $script:StepCommand['LogFile']=[IO.Path]::GetFileName($CommandLogPath)
        Invoke-TracedNative $File ($Arguments -join ' ') $CommandLogPath $script:StepCommand
    } else { Invoke-Native $File $Arguments }
    if (-not $script:StepCommand.FinishedUtc) { $script:StepCommand.FinishedUtc=[datetime]::UtcNow.ToString('o') }
    $script:StepCommand.ExitCode=$result.Code
    if ($TcpIpLogPath) {
        $script:StepCommand['Substeps']=Get-TcpIpSubsteps $result.StdOut $result.StdErr
        $parsed=$script:StepCommand.Substeps
    }
    Add-Content -LiteralPath $script:LogFile -Value @($result.Text,("[返回] "+$script:StepCommand.FinishedUtc+" ExitCode="+$result.Code)) -Encoding UTF8
    $denied=$result.Text -match '(?i)\baccess\s+(?:is\s+)?denied\b|拒绝访问|访问被拒绝?|拒絕存取|存取被拒絕'
    $hasFailure=$denied -or $result.Text -match '(?i)\bfailed\b|失败|失敗' -or
        ($TcpIpLogPath -and $parsed.Failures.Count -gt 0)
    if ($TcpIpLogPath) {
        # The generic zero-exit shortcut must not bypass proof of completeness.
        if (!$hasFailure -and $script:SelectedMode -ceq 'deep' -and $result.Code -in @(0,1)) {
            $digest=$null
            try { $digest=Get-VerifiedIPv4Digest $script:RunDirectory $script:StepCommand $result }
            catch { Write-Status '[提示] 无法完整读取本次 IPv4 逐行日志。' }
            if ($digest) {
                $script:StepCommand['TranscriptSha256']=$digest
                $script:StepCommand['ResultBasis']='VERIFIED_IPV4_OUTPUT'
                Write-Status (Get-IPv4CompletionNote $script:StepCommand)
                return
            }
        }
        if ($parsed.Total) { Write-Status ("[核对] IPv4 已识别 {0} 个子项，明确失败 {1} 个。" -f $parsed.Total,$parsed.Failures.Count) }
        try { $script:StepCommand['AuditEvidence']=Get-TcpIpAuditEvidence $result.ProcessId $result.StartedUtc $result.FinishedUtc }
        catch { $script:StepCommand['AuditEvidence']=[ordered]@{Status='UNAVAILABLE';Note='失败审计查询未能完成。';Candidates=@()} }
        if (!$hasFailure -and $result.Code -in @(0,1)) {
            $uncertain=[InvalidOperationException]::new("IPv4 输出或日志未通过完整性核对（netsh 原始退出码 $($result.Code)）。请核对 tcpip-reset.log 和 reset.log，勿连续重置。")
            $uncertain.Data['NetworkResetUnverified']=$true
            throw $uncertain
        }
    } elseif ($result.Code -in $SuccessCodes -and !$hasFailure) {
        if ((Test-NativeIssue $result.Text)) { throw "命令输出含错误信息（退出码 $($result.Code)）。请核对 reset.log。" }
        $proved=!( [string]$result.StdErr ).Trim() -and (Test-NativeProof $File $Arguments $result.Text)
        # Some Windows versions request a reboot through an explicit success code with no message.
        if ($CommandLogPath -and $result.Code -in 3010,0x0004A020 -and !$result.Text.Trim()) { $proved=$true }
        if (!$proved) {
            $uncertain=[InvalidOperationException]::new("命令输出无法验证完成状态（退出码 $($result.Code)）。请核对 reset.log。")
            $uncertain.Data['NetworkResetUnverified']=$true
            throw $uncertain
        }
        if ($CommandLogPath) { $script:StepCommand['TranscriptSha256']=Get-BackupDigest $CommandLogPath }
        $script:StepCommand['ResultBasis']='VERIFIED_NATIVE_OUTPUT'
        return
    }

    $reason=if ($denied) { 'Windows 拒绝访问' } elseif ($hasFailure) { '命令报告失败' } else { '命令未成功结束' }
    $exitNote=if ($TcpIpLogPath) { "netsh 原始退出码 $($result.Code)" } else { "退出码 $($result.Code)" }
    if ($TcpIpLogPath -and $hasFailure -and $script:StepCommand.Substeps.Total -gt $script:StepCommand.Substeps.Failures.Count) {
        $failure = [InvalidOperationException]::new("TCP/IP 的部分子项已重置，另有子项未完成：$reason（$exitNote）。请保存工作并重启后检查，详见 reset.log。")
        $failure.Data['NetworkResetPartial'] = $true
        throw $failure
    }
    throw "$reason（$exitNote）。详见 reset.log。"
}
function Invoke-Step([string]$Name, [scriptblock]$Action, [string]$Id) {
    $script:CurrentStep=$Name
    Write-ResetStage $Name
    $script:StepCommand=$null
    $started=[datetime]::UtcNow
    Write-Status "[开始] $Name"
    try {
        & $Action | Out-Null
        $item = [pscustomobject]@{ Name=$Name; Status='OK'; Detail='' }
    } catch {
        $status=if ($_.Exception.Data['NetworkResetPartial']) { 'PARTIAL' }
                elseif ($_.Exception.Data['NetworkResetUnverified']) { 'UNVERIFIED' } else { 'FAILED' }
        $item = [pscustomobject]@{ Name=$Name; Status=$status; Detail=$_.Exception.Message }
    }
    $item | Add-Member NoteProperty StepId $Id
    $item | Add-Member NoteProperty StartedUtc $started.ToString('o')
    $item | Add-Member NoteProperty FinishedUtc ([datetime]::UtcNow.ToString('o'))
    if ($script:StepCommand) { $item | Add-Member NoteProperty Command $script:StepCommand }
    [void]$script:Steps.Add($item)
    if ($item.Status -eq 'OK') { Write-Status "[成功] $Name" }
    elseif ($item.Status -eq 'PARTIAL') { Write-Status "[部分完成] ${Name}：$($item.Detail)" }
    elseif ($item.Status -eq 'UNVERIFIED') { Write-Status "[未核实] $($Name) $($item.Detail)" }
    else { Write-Status "[失败] ${Name}：$($item.Detail)" }
    if ($item.Status -in @('PARTIAL','FAILED') -and $script:StepCommand.Substeps) {
        foreach ($line in @(Format-TcpIpFindings $script:StepCommand.Substeps)) { Write-Status $line }
        if ($script:StepCommand.AuditEvidence) { Write-Status ("  "+$script:StepCommand.AuditEvidence.Note) }
    }
}
function Get-TcpIpAuditEvidence([int]$ProcessId, [datetime]$StartedUtc, [datetime]$FinishedUtc) {
    $result = [ordered]@{Status='NO_MATCH'; Note='未匹配到该进程的 4656 失败审计；这不代表操作成功。'; Candidates=@()}
    $limit = 64
    try {
        $start = $StartedUtc.ToUniversalTime()
        $end = $FinishedUtc.ToUniversalTime()
        if ($ProcessId -le 0 -or $end -lt $start) { throw 'Invalid process window' }
        # Get-WinEvent can round filter timestamps. Recheck each event against the exact UTC lifetime below.
        $filter = @{
            LogName='Security'; ProviderName='Microsoft-Windows-Security-Auditing'; Id=4656
            Keywords=[long][System.Diagnostics.Eventing.Reader.StandardEventKeywords]::AuditFailure
            StartTime=$start.AddSeconds(-1); EndTime=$end.AddSeconds(1)
        }
        $events = @(Get-WinEvent -FilterHashtable $filter -MaxEvents ($limit+1) -ErrorAction Stop)
        foreach ($event in ($events | Select-Object -First $limit)) {
            $time = $event.TimeCreated.ToUniversalTime()
            if ($time -lt $start -or $time -gt $end) { continue }
            # The System/Execution PID belongs to the audit provider. Use the requester's EventData PID.
            [xml]$xml = $event.ToXml()
            $fields = @{}
            foreach ($field in $xml.Event.EventData.Data) { $fields[$field.GetAttribute('Name')] = $field.InnerText }
            if ($fields.ProcessName -notmatch '(?i)(?:^|[\\/])netsh\.exe$') { continue }
            $idText = [string]$fields.ProcessId
            if ($idText -match '^0x[0-9a-f]+$') { $requester = [Convert]::ToInt64($idText.Substring(2),16) }
            elseif ($idText -match '^\d+$') { $requester = [long]$idText }
            else { continue }
            if ($requester -ne $ProcessId) { continue }
            $result.Candidates += [pscustomobject]@{
                TimeUtc=$time.ToString('o'); RecordId=$event.RecordId; ObjectType=$fields.ObjectType
                ObjectName=$fields.ObjectName; AccessMask=$fields.AccessMask
            }
        }
        if ($events.Count -gt $limit) {
            $result.Status='TRUNCATED'
            $result.Note='审计读取达到 64 条上限，候选可能不全；候选与该进程及时间匹配，仍需核对导致失败的操作。'
        } elseif ($result.Candidates.Count) {
            $result.Status='CANDIDATES'
            $result.Note='找到该 netsh 进程在运行期间请求对象句柄被拒的记录；它们是候选，需排除随后重试成功的操作。'
        }
    } catch {
        if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound,*') {
            $result.Status='UNAVAILABLE'
            $result.Note='未能完整读取或解析 Security 失败审计；无法据此确定被拒绝的对象。'
        }
    }
    return [pscustomobject]$result
}
function Get-ProxyEnvironmentSnapshot {
    $values = [ordered]@{}
    foreach ($scope in @('User','Machine','Process')) {
        $one = [ordered]@{}
        foreach ($name in $script:ProxyVariables) {
            $one[$name] = [Environment]::GetEnvironmentVariable($name,$scope)
        }
        $values[$scope]=$one
    }
    return $values
}
function Show-ReadOnlyStatus {
    Initialize-NativeApi
    $proxy = [NetworkReset.Native]::ReadUserProxy()
    $type = [NetworkReset.Native]::ReadWinHttpAccessType()
    $counts = [ordered]@{}
    foreach ($scope in @('User','Machine','Process')) {
        $counts[$scope]=@($script:ProxyVariables | Where-Object {
            -not [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($_,$scope))
        }).Count
    }
    $result = [ordered]@{
        Mode='CHECK_ONLY'
        ChangesApplied=$false
        WindowsDefaultUserProxy=[ordered]@{
            ManualProxyEnabled=[bool]($proxy.Flags -band 2)
            PacEnabled=[bool]($proxy.Flags -band 4)
            AutoDetectEnabled=[bool]($proxy.Flags -band 8)
        }
        WinHttpDefaultDirect=($type -eq 1)
        ProxyEnvironmentVariableCounts=$counts
    }
    if ($env:NR_CHECK_GUARD -eq '1') {
        $result['CheckSwitchRecognized']=($env:NR_SCRIPT_OPTION -eq '/check')
        $result['PowerShellVersion']=$PSVersionTable.PSVersion.ToString()
        $result['PowerShellEdition']=$PSVersionTable.PSEdition
        $result['NativeLayout']=[ordered]@{
            PointerSize=[IntPtr]::Size
            OptionSize=[NetworkReset.Native]::OptionSize()
            ValueOffset=[NetworkReset.Native]::OptionValueOffset()
            ListSize=[NetworkReset.Native]::ListSize()
        }
    }
    if ($env:NR_SCRIPT_OPTION -eq '/check' -or $env:NR_CHECK_GUARD -eq '1') {
        Write-Host ($result | ConvertTo-Json -Depth 5)
    } else {
        $enabled = @(
            if ($result.WindowsDefaultUserProxy.ManualProxyEnabled) { '手动代理' }
            if ($result.WindowsDefaultUserProxy.PacEnabled) { '自动配置脚本（PAC）' }
            if ($result.WindowsDefaultUserProxy.AutoDetectEnabled) { '自动检测' }
        )
        $lan = if ($enabled.Count) { $enabled -join '、' } else { '未启用手动代理、PAC 或自动检测' }
        $winHttp = if ($result.WinHttpDefaultDirect) { '直连' } else { '非直连' }
        Write-Host "当前账户的默认 LAN 配置：$lan"
        Write-Host "WinHTTP 默认代理：$winHttp"
        Write-Host ("代理相关环境变量：用户 {0} 项，系统 {1} 项，当前进程 {2} 项（含 NO_PROXY 绕过规则）。" -f $counts.User,$counts.Machine,$counts.Process)
        if ($enabled.Count -or -not $result.WinHttpDefaultDirect -or $counts.User -or $counts.Machine) {
            Write-Host '检测到已保存的代理相关设置。若这些设置已不再需要，可退出代理软件后选择常规复原。'
        } elseif ($counts.Process) {
            Write-Host '仅当前进程有代理相关变量。请重新打开启动本工具的终端或应用，再检查一次。'
        } else {
            Write-Host '上述项目均未发现代理设置。若仍无法上网，可继续检查网卡、DNS 或应用自身的代理。'
        }
        Write-Host '本次仅检查默认代理配置和环境变量，未测试联网。'
    }
    Write-Host '只读检查完成，未执行网络重置。'
}
function New-PrivateRunDirectory([string]$Path, [string]$UserSid) {
    if (Test-Path -LiteralPath $Path) { throw '本次备份目录已存在，已停止，避免覆盖。' }
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    $principals=@($UserSid,'S-1-5-18','S-1-5-32-544' | Select-Object -Unique)
    foreach ($sid in $principals) {
        $identity = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
            $identity,'FullControl','ContainerInherit,ObjectInherit','None','Allow')
        $acl.AddAccessRule($rule)
    }
    if ($env:NR_APP_HOME -and $env:NR_WINDOWED -eq '1' -and (Split-Path -Parent $Path) -eq (Join-Path $env:NR_APP_HOME 'Data') -and $PSVersionTable.PSEdition -eq 'Desktop') {
        foreach ($base in @($env:NR_APP_HOME,(Join-Path $env:NR_APP_HOME 'Data'))) {
            $node=[IO.Directory]::CreateDirectory($base,$acl)
            if ($node.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '应用数据路径包含重解析点。' }
            $access=$node.GetAccessControl()
            foreach ($entry in $access.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
                if ($entry.AccessControlType -eq 'Allow' -and $entry.IdentityReference.Value -notin $principals) {
                    throw '应用数据目录包含其他用户的访问授权，已停止写入。'
                }
            }
        }
    }
    $parent=[IO.Directory]::CreateDirectory((Split-Path -Parent $Path))
    if (($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw '日志根目录不能是重解析点。' }
    $dir=New-Item -ItemType Directory -Path $Path -ErrorAction Stop
    # Use the runtime ACL API even when cmd has inherited PowerShell 7 module paths.
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        $dir.SetAccessControl($acl)
        $actual=$dir.GetAccessControl()
    } else {
        [IO.FileSystemAclExtensions]::SetAccessControl($dir,$acl)
        $actual=[IO.FileSystemAclExtensions]::GetAccessControl($dir)
    }
    $rules=$actual.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    $grants=@($rules | Where-Object {
        !$_.IsInherited -and $_.AccessControlType -eq 'Allow' -and
        $_.FileSystemRights -eq 'FullControl' -and $_.PropagationFlags -eq 'None' -and
        [int]$_.InheritanceFlags -eq 3 -and $_.IdentityReference.Value -in $principals
    } | ForEach-Object { $_.IdentityReference.Value } | Select-Object -Unique)
    if (!$actual.AreAccessRulesProtected -or $rules.Count -ne $principals.Count -or
        $grants.Count -ne $principals.Count) {
        throw '备份目录权限核对失败，已停止。请解压到支持访问控制的本地目录。'
    }
}
function Get-BackupDigest([string]$Path) {
    # Windows PowerShell launched from cmd may not autoload Get-FileHash.
    $sha=[Security.Cryptography.SHA256]::Create()
    try {
        $stream=[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}
function Get-BackupNames([string]$Mode,[bool]$WithAdvanced,[bool]$Nsi26=$false) {
    $required=@('ipconfig-before.txt','ipv4-before.txt','ipv6-before.txt')
    if ($Mode -eq 'adapters') {
        $required+=@('adapters-before.json','adapter-ip-before.json')
    } elseif ($Mode -in @('normal','deep')) {
        $required+=@('proxy-before.json','winhttp-before.txt')
        if ($WithAdvanced) { $required+=@('winhttp-advanced-before.txt') }
    } else { throw '无法确定备份模式。' }
    if ($Nsi26) {
        if ($Mode -ne 'deep') { throw 'NSI 备份仅适用于深度重置。' }
        $required+='nsi26-before.json'
    }
    return $required
}
function Assert-BackupContent([string]$Name,[string]$Content) {
    if ([string]::IsNullOrWhiteSpace($Content)) { throw "备份 $Name 为空，未开始重置。" }
    if ($Content -match '(?im)^\s*(?:access (?:is )?denied|拒绝访问|访问被拒绝|a required privilege is not held by the client|客户端没有所需的特权)[.!。！]?\s*$') {
        throw "备份 $Name 包含系统拒绝信息，未开始重置。"
    }
    if (!$Name.EndsWith('.json')) {
        if ($Content.Contains([char]0) -or $Content.Contains([char]0xfffd) -or (Test-NativeIssue $Content)) { throw "备份 $Name 收到错误或损坏的输出。" }
        if ($Name -eq 'winhttp-advanced-before.txt') { [void](ConvertFrom-AdvancedProxy $Content); return }
        if ($Name -eq 'ipconfig-before.txt') {
            # Avoid depending on the localized Windows IP Configuration heading.
            $fields=[regex]::Matches($Content,'(?m)^[ \t]+[^\r\n:：]{2,}\s*[:：][^\r\n]*\r?$')
            if ($fields.Count -lt 2 -or $Content -notmatch '(?i)\bWindows\b|(?:[A-F0-9]{2}-){5}[A-F0-9]{2}|\b(?:[0-9]{1,3}\.){3}[0-9]{1,3}\b') {
                throw "备份 $Name 缺少地址配置正文。"
            }
            return
        }
        $context=switch ($Name) {
            'ipv4-before.txt' { 'interface\s+ipv4' }
            'ipv6-before.txt' { 'interface\s+ipv6' }
            'winhttp-before.txt' { 'winhttp' }
            default { throw "备份 $Name 类型未知。" }
        }
        $body=@($Content -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ -and !$_.StartsWith('#') })
        if ($body.Count -lt 2 -or $body[0] -notmatch ('^pushd\s+'+$context+'$') -or $body[-1] -ine 'popd' -or
            ($Name -eq 'winhttp-before.txt' -and $Content -notmatch '(?im)^\s*(?:reset\s+proxy|set\s+(?:adv)?proxy)\b')) {
            throw "备份 $Name 缺少完整的系统导出内容。"
        }
        $inside=$false; $started=$false; $commands=0
        foreach ($line in $body) {
            if ($line -match '^pushd\s+(\S+(?:\s+[\w.-]+)*)$') {
                if ($inside -or ($started -and ($Name -eq 'winhttp-before.txt' -or $Matches[1] -notmatch '^interface\s+'))) {
                    throw "备份 $Name 的配置段顺序异常。"
                }
                $inside=$true; continue
            }
            if (!$inside) { throw "备份 $Name 出现配置段之外的内容。" }
            if ($line -eq 'popd') {
                if (!$started -and !$commands) { throw "备份 $Name 主配置段为空。" }
                $inside=$false; $started=$true; continue
            }
            if ($line -notmatch '^(?:reset|flush)$|^(?:set|add|delete|reset|flush|install|uninstall)\s+\S+') { throw "备份 $Name 中含有不可识别的命令输出。" }
            $commands++
        }
        if ($inside -or !$started) { throw "备份 $Name 配置段未完整结束。" }
        return
    }
    # Never include a parser exception in the public error: snapshots can contain proxy details.
    try { $data=ConvertFrom-Json -InputObject $Content -ErrorAction Stop }
    catch { throw "备份 $Name 不是有效的 JSON，未开始重置。" }
    $valid=$false
    switch ($Name) {
        'nsi26-before.json' {
            $rules=Get-NsiRules $script:NsiOriginal
            $valid=($script:SelectedMode -ceq 'deep' -and $script:NsiOriginal -ceq $rules.Original -and
                $data.Version -eq 1 -and $data.Key -ceq (Get-NsiKeyPath) -and
                $data.Original -ceq $rules.Original -and $data.Temporary -ceq $rules.Temporary)
        }
        'proxy-before.json' {
            if ($script:AdvancedBackupReady) { Assert-WinHttpScopes $data.WinHttpScopes }
            $valid=$data.UserSid -and ($data.UserSid -eq $script:CurrentSid) -and ($data.Mode -eq $script:SelectedMode) -and
                $null -ne $data.WindowsDefaultUserProxy.Flags
            foreach ($scope in @('User','Machine','Process')) {
                $values=$data.ProxyEnvironment.$scope
                if (!$values) { $valid=$false; break }
                foreach ($key in $script:ProxyVariables) {
                    if (!$values.PSObject.Properties[$key]) { $valid=$false; break }
                }
            }
        }
        'adapters-before.json' {
            $valid=($null -ne $data.Adapters -and @($data.Adapters).Count -gt 0)
            foreach ($item in $data.Adapters) {
                $guid=[guid]::Empty
                if (!$item.Name -or ![guid]::TryParse([string]$item.InterfaceGuid,[ref]$guid) -or $guid -eq [guid]::Empty) { $valid=$false; break }
            }
        }
        'adapter-ip-before.json' {
            $valid=($null -ne $data.Interfaces -and @($data.Interfaces).Count -gt 0 -and
                $data.Interfaces -is [array] -and $data.ManualAddresses -is [array] -and $data.DefaultAndManagedRoutes -is [array] -and $data.Dns -is [array])
            foreach ($item in $data.Interfaces) {
                if (!$item.InterfaceAlias -or [int]$item.InterfaceIndex -le 0 -or $item.AddressFamily -notin 'IPv4','IPv6' -or
                    !$item.Dhcp -or !$item.PSObject.Properties['InterfaceMetric']) { $valid=$false; break }
            }
            foreach ($group in 'ManualAddresses','DefaultAndManagedRoutes','Dns') {
                foreach ($item in $data.$group) {
                    if (!$item.InterfaceAlias -or [int]$item.InterfaceIndex -le 0) { $valid=$false }
                    if ($group -eq 'Dns' -and (!$item.AddressFamily -or !$item.PSObject.Properties['ServerAddresses'])) { $valid=$false }
                    if ($group -eq 'ManualAddresses' -and (!$item.IPAddress -or $null -eq $item.PrefixLength)) { $valid=$false }
                    if ($group -eq 'DefaultAndManagedRoutes' -and (!$item.DestinationPrefix -or !$item.NextHop -or $null -eq $item.RouteMetric)) { $valid=$false }
                }
            }
        }
    }
    if (!$valid) { throw "备份 $Name 缺少必需的配置或与本次操作不匹配，未开始重置。" }
}
function Write-CapturedBackup([string]$Name,$Capture) {
    if ($Capture.Code -ne 0 -or ([string]$Capture.StdErr).Trim()) { throw "备份 $Name 的命令未成功结束。" }
    Assert-BackupContent $Name $Capture.Text
    $path=Join-Path $script:RunDirectory $Name
    [IO.File]::WriteAllText($path,$Capture.Text,[Text.Encoding]::UTF8)
    if (![string]::Equals([IO.File]::ReadAllText($path),$Capture.Text,[StringComparison]::Ordinal)) {
        throw "备份 $Name 写入后核对失败。"
    }
}
function Test-BackupIntegrity([string]$Directory,[string]$Mode,[bool]$WithAdvanced,$Files,[bool]$Nsi26=$false) {
    # Only fixed relative names are allowed. A report must never select an arbitrary path.
    $required=@(Get-BackupNames $Mode $WithAdvanced $Nsi26)
    if (!$Files -or @($Files).Count -ne $required.Count) { return $false }
    foreach ($name in $required) {
        $match=@($Files | Where-Object { $_.Name -ceq $name })
        if ($match.Count -ne 1 -or $match[0].Sha256 -notmatch '^[a-fA-F0-9]{64}$') { return $false }
        $path=Join-Path $Directory $name
        if (![IO.File]::Exists($path)) { return $false }
        $file=Get-Item -LiteralPath $path -ErrorAction Stop
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or $file.Length -le 0 -or $file.Length -ne $match[0].Bytes) { return $false }
        if ((Get-BackupDigest $path) -ne $match[0].Sha256) { return $false }
    }
    return $true
}
function Complete-ResetBackup {
    $script:CurrentStep='核对重置前备份'
    $verified=@(foreach ($name in (Get-BackupNames $script:SelectedMode $script:AdvancedBackupReady ([bool]$script:NsiOriginal))) {
        $path=Join-Path $script:RunDirectory $name
        if (![IO.File]::Exists($path)) { throw "缺少备份 $name，未开始重置。" }
        $file=Get-Item -LiteralPath $path -ErrorAction Stop
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "备份 $name 不是普通文件，未开始重置。" }
        Assert-BackupContent $name ([IO.File]::ReadAllText($path))
        [ordered]@{Name=$name; Bytes=$file.Length; Sha256=(Get-BackupDigest $path)}
    })
    $manifest=[ordered]@{
        Version=1; Mode=$script:SelectedMode; VerifiedUtc=[datetime]::UtcNow.ToString('o')
        Advanced=$script:AdvancedBackupReady; Nsi26=[bool]$script:NsiOriginal; Files=$verified
    }
    $finalPath=Join-Path $script:RunDirectory 'backup-manifest.json'
    $tempPath=$finalPath+'.tmp'
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $tempPath -Encoding UTF8 -ErrorAction Stop
    $check=[IO.File]::ReadAllText($tempPath) | ConvertFrom-Json -ErrorAction Stop
    if ($check.Mode -cne $script:SelectedMode -or $check.Advanced -ne $script:AdvancedBackupReady -or
        $check.Nsi26 -ne [bool]$script:NsiOriginal -or
        !(Test-BackupIntegrity $script:RunDirectory $script:SelectedMode $script:AdvancedBackupReady $check.Files $check.Nsi26)) {
        throw '备份清单与磁盘文件不一致，未开始重置。'
    }
    [IO.File]::Move($tempPath,$finalPath)
    $script:VerifiedBackup=$manifest
    Set-ResetStageCount
    Write-Status ("[成功] 已读回并核对 "+$verified.Count+" 份备份，清单见 backup-manifest.json。")
}

function Save-PreResetBackup {
    $proxy = [NetworkReset.Native]::ReadUserProxy()
    $environment = Get-ProxyEnvironmentSnapshot
    $scopes=$null
    $script:AdvancedBackupReady=$false
    $snapshot=[ordered]@{
        UserSid=$script:CurrentSid
        CreatedAt=(Get-Date).ToString('o')
        Mode=$script:SelectedMode
        WindowsDefaultUserProxy=$proxy
        ProxyEnvironment=$environment
    }
    $captures=@(
        @{File=$script:Netsh;Args=@('winhttp','dump');Name='winhttp-before.txt'},
        @{File=$script:Ipconfig;Args=@('/all');Name='ipconfig-before.txt'},
        @{File=$script:Netsh;Args=@('interface','ipv4','dump');Name='ipv4-before.txt'},
        @{File=$script:Netsh;Args=@('interface','ipv6','dump');Name='ipv6-before.txt'}
    )
    foreach ($capture in $captures) {
        $script:CurrentStep='备份 '+$capture.Name
        Write-Status ('[备份] '+$capture.Name)
        $r=Invoke-Native $capture.File $capture.Args
        Write-CapturedBackup $capture.Name $r
    }
    $help = Invoke-Native $script:Netsh @('winhttp','set','?')
    $script:AdvancedProxySupported = ($help.Code -eq 0 -and $help.Text -match '(?i)\badvproxy\b')
    if ($script:AdvancedProxySupported) {
        try {
            $advanced = Invoke-Native $script:Netsh @('winhttp','show','advproxy')
            Write-CapturedBackup 'winhttp-advanced-before.txt' $advanced
            $scopes=Get-WinHttpScopes
            $effective=ConvertFrom-AdvancedProxy $advanced.Text
            $scope=if ($effective.PerUserProxySettings) { 'User' } else { 'Machine' }
            if (($effective.ProxyIsEnabled -or $effective.AutoConfigIsEnabled) -and
                !$scopes.$scope.WinHttpSettings.Present -and !$scopes.$scope.DefaultConnectionSettings.Present) { throw '高级配置没有对应存储。' }
            Assert-WinHttpScopes ($scopes | ConvertTo-Json -Depth 6 | ConvertFrom-Json)
            $snapshot['WinHttpScopes']=$scopes
            $script:AdvancedBackupReady=$true
        } catch {
            Write-Status '[提示] 未取得当前生效的 WinHTTP 高级配置快照，将跳过两项高级配置写入。'
        }
    }
    Write-CapturedBackup 'proxy-before.json' ([pscustomobject]@{Code=0;Text=($snapshot|ConvertTo-Json -Depth 8)})
    Write-Status '[成功] 已保存重置前的代理、代理环境变量及 IP/DNS 配置。'
}
function Invoke-AdapterReset {
    $script:CurrentStep='备份网卡和驱动信息'
    Write-Status ("[开始] "+$script:CurrentStep)
    $systemDir=if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) { 'Sysnative' } else { 'System32' }
    $systemDir=Join-Path ([Environment]::GetFolderPath('Windows')) $systemDir
    $netcfg=Join-Path $systemDir 'netcfg.exe'
    if (-not [IO.File]::Exists($netcfg)) { throw '找不到系统 netcfg.exe，未执行网卡重置。' }

    $adapters=@(Get-NetAdapter -IncludeHidden -ErrorAction Stop)
    if (-not $adapters.Count) { throw '没有取得网卡清单，未执行网卡重置。' }
    $present=@{}
    foreach ($device in @(Get-PnpDevice -Class Net -PresentOnly -ErrorAction Stop)) {
        if ($device.InstanceId) { $present[[string]$device.InstanceId]=$true }
    }
    $infNames=@{}
    $drivers=Get-CimInstance -ClassName Win32_PnPSignedDriver -Filter "DeviceClass='NET'" -Property DeviceID,InfName -ErrorAction Stop
    foreach ($driver in $drivers) {
        if ($driver.DeviceID) { $infNames[[string]$driver.DeviceID]=$driver.InfName }
    }
    $inventory=foreach ($adapter in $adapters) {
        $id=[string]$adapter.PnPDeviceID
        [ordered]@{
            Name=$adapter.Name; InterfaceDescription=$adapter.InterfaceDescription; ifIndex=$adapter.ifIndex
            InterfaceGuid=[string]$adapter.InterfaceGuid; PnPDeviceID=$id; HardwareInterface=$adapter.HardwareInterface
            Hidden=$adapter.Hidden; Status=[string]$adapter.Status
            PresentBefore=if ($id) { $present.ContainsKey($id) } else { $null }
            DriverFileName=$adapter.DriverFileName; DriverVersionString=$adapter.DriverVersionString
            DriverProvider=$adapter.DriverProvider; DriverInfPath=$infNames[$id]
        }
    }
    [ordered]@{CapturedUtc=[datetime]::UtcNow.ToString('o'); Adapters=@($inventory)} | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath (Join-Path $script:RunDirectory 'adapters-before.json') -Encoding UTF8 -ErrorAction Stop

    $script:CurrentStep='备份网卡地址、DNS 和路由'
    Write-Status ("[开始] "+$script:CurrentStep)
    $addresses=@(Get-NetIPAddress -ErrorAction Stop | Where-Object { $_.PrefixOrigin -eq 'Manual' } |
        Select-Object InterfaceAlias,InterfaceIndex,IPAddress,PrefixLength,SkipAsSource)
    $routes=@(Get-NetRoute -ErrorAction Stop | Where-Object { $_.DestinationPrefix -in @('0.0.0.0/0','::/0') -or $_.Protocol -eq 'NetMgmt' } |
        Select-Object InterfaceAlias,InterfaceIndex,DestinationPrefix,NextHop,RouteMetric)
    [ordered]@{
        Interfaces=@(Get-NetIPInterface -ErrorAction Stop | Select-Object InterfaceAlias,InterfaceIndex,
            @{Name='AddressFamily';Expression={[string]$_.AddressFamily}},@{Name='Dhcp';Expression={[string]$_.Dhcp}},InterfaceMetric)
        ManualAddresses=$addresses; DefaultAndManagedRoutes=$routes
        Dns=@(Get-DnsClientServerAddress -ErrorAction Stop | Select-Object InterfaceAlias,InterfaceIndex,AddressFamily,ServerAddresses)
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $script:RunDirectory 'adapter-ip-before.json') -Encoding UTF8 -ErrorAction Stop
    $captures=@(
        @{Command='ipconfig.exe'; Args=@('/all'); Name='ipconfig-before.txt'},
        @{Command='netsh.exe'; Args=@('interface','ipv4','dump'); Name='ipv4-before.txt'},
        @{Command='netsh.exe'; Args=@('interface','ipv6','dump'); Name='ipv6-before.txt'}
    )
    foreach ($capture in $captures) {
        $script:CurrentStep="备份 "+$capture.Name
        Write-Status ('[备份] '+$capture.Name)
        $r=Invoke-Native (Join-Path $systemDir $capture.Command) $capture.Args
        Write-CapturedBackup $capture.Name $r
    }
    Complete-ResetBackup
    Write-Status ("[成功] 已备份 "+$adapters.Count+" 个接口的清单及 IP/DNS 配置。")
    Invoke-Step -Id 'adapters' '重置所有网络适配器（netcfg -d）' {
        # WinError ERROR_SUCCESS_REBOOT_REQUIRED and netcfgx.h NETCFG_S_REBOOT.
        Invoke-CheckedNative $netcfg @('-d') -SuccessCodes @(0,3010,0x0004A020) -CommandLogPath (Join-Path $script:RunDirectory 'adapter-reset.log')
    }
}
function Invoke-AdvancedProxySteps {
    if ($script:AdvancedProxySupported -and !$script:AdvancedBackupReady) {
        Invoke-Step -Id 'advanced-unavailable' 'WinHTTP 高级代理配置' { throw '未取得有效的高级代理快照，未执行高级代理写入。请另行核对当前配置。' }
    } elseif ($script:AdvancedProxySupported) {
        $script:CurrentStep='准备 WinHTTP 高级代理配置'
        $directFile=Join-Path $script:RunDirectory 'winhttp-direct.json'
        [IO.File]::WriteAllText($directFile,'{"Proxy":"","ProxyBypass":"","AutoconfigUrl":"","AutoDetect":false}',(New-Object Text.UTF8Encoding($false)))
        foreach ($scope in @('user','machine')) {
            $currentScope=$scope
            Invoke-Step -Id ("advanced-"+$scope) ("WinHTTP 高级代理（"+$scope+"）切换为直连") {
                $argsForScope=@('winhttp','set','advproxy',('setting-scope='+$currentScope),('settings-file='+$directFile))
                Invoke-CheckedNative $script:Netsh $argsForScope
                $readBack=Invoke-Native $script:Netsh @('winhttp','show','advproxy')
                if ($readBack.Code -ne 0 -or ([string]$readBack.StdErr).Trim() -or !(Test-NativeProof $script:Netsh $argsForScope $readBack.Text)) {
                    throw '高级代理范围或直连状态未通过读回核对。'
                }
                $script:StepCommand['ScopeVerified']=$currentScope
            }
        }
    } else { Write-Status '[跳过] 当前系统未提供 WinHTTP 高级代理命令。' }
}
function Invoke-BasicResetSteps {
    Invoke-Step -Id 'user-proxy' 'Windows 默认用户代理、PAC 与自动检测切换为直连' {
        [NetworkReset.Native]::SetUserDirect()
        $p=[NetworkReset.Native]::ReadUserProxy()
        if (($p.Flags -band 14) -ne 0) { throw '默认用户代理未处于直连状态，请检查代理程序或网络策略。' }
    }
    Invoke-Step -Id 'winhttp' 'WinHTTP 默认代理切换为直连' {
        Invoke-CheckedNative $script:Netsh @('winhttp','reset','proxy')
        if ([NetworkReset.Native]::ReadWinHttpAccessType() -ne 1) { throw 'WinHTTP 默认代理未处于直连状态。' }
    }
    Invoke-AdvancedProxySteps
    Invoke-Step -Id 'autoproxy' '清理 WinHTTP 自动发现缓存' {
        Invoke-CheckedNative $script:Netsh @('winhttp','reset','autoproxy')
    }
    Invoke-Step -Id 'environment' '清理用户和系统级代理环境变量' {
        foreach ($scope in @('User','Machine','Process')) {
            foreach ($name in $script:ProxyVariables) {
                if ($null -ne [Environment]::GetEnvironmentVariable($name,$scope)) {
                    [Environment]::SetEnvironmentVariable($name,$null,$scope)
                }
            }
        }
        foreach ($scope in @('User','Machine')) {
            foreach ($name in $script:ProxyVariables) {
                if (-not [string]::IsNullOrEmpty([Environment]::GetEnvironmentVariable($name,$scope))) {
                    throw "环境变量 $name 的 $scope 级覆盖仍存在。"
                }
            }
        }
    }
    $script:CurrentStep='通知应用重新读取环境变量'
    if (-not [NetworkReset.Native]::NotifyEnvironment()) {
        Write-Status '[提示] 环境变更通知未全部送达，请重新打开浏览器和终端。'
    }
    Invoke-Step -Id 'dns' '刷新 DNS 缓存' {
        Invoke-CheckedNative $script:Ipconfig @('/flushdns')
    }
}
function Invoke-NetworkReset {
    New-PrivateRunDirectory $script:RunDirectory $script:CurrentSid
    $script:LogFile=Join-Path $script:RunDirectory 'reset.log'
    $script:TotalStages=0
    $script:StepPlan=@()
    Write-ResetStage '正在创建并校验本次备份'
    Write-Status ('开始：'+(Get-Date).ToString('o')+'；模式：'+$script:SelectedMode)
    if ($script:SelectedMode -eq 'adapters') {
        Invoke-AdapterReset
        Assert-ExecutedPlan
        Write-ResetStage '正在保存网卡重装结果'
        $closing='[进度 {0}/{0}] 执行结束，请查看报告' -f $script:TotalStages
        Add-Content -LiteralPath $script:LogFile -Value $closing -Encoding UTF8
        Save-RunResult
        Write-Host $closing
        Show-RunReport $script:RunDirectory
        if (@($script:Steps | Where-Object Status -ne 'OK').Count) { return 1 }
        return 0
    }
    $script:CurrentStep='初始化网络配置接口'
    Initialize-NativeApi
    $script:CurrentStep='备份原始配置'
    Write-Status "[开始] $script:CurrentStep"
    Save-PreResetBackup
    Save-NsiPlan
    Complete-ResetBackup
    if ($script:TraceRequested) {
        $script:CurrentStep='核对系统跟踪支持'
        Assert-TraceSupport
    }

    Invoke-BasicResetSteps
    if ($script:SelectedMode -eq 'deep') {
        Invoke-Step -Id 'winsock' '重置 Winsock 目录' {
            Invoke-CheckedNative $script:Netsh @('winsock','reset')
        }
        Invoke-Step -Id 'ipv4' '重置 TCP/IP 协议栈' {
            $tcpIpLog = Join-Path $script:RunDirectory 'tcpip-reset.log'
            Invoke-CheckedNative $script:Netsh @('interface','ipv4','reset') -TcpIpLogPath $tcpIpLog
        }
    }
    Assert-ExecutedPlan
    $failed=@($script:Steps | Where-Object {$_.Status -ne 'OK'}).Count
    $script:CurrentStep='写入执行结果'
    Write-ResetStage $script:CurrentStep
    # Finish the log before hashing it. Publish the completion message only
    # after the final result has been written and atomically renamed.
    $closing=@(
        ('[进度 {0}/{0}] 执行结束，请查看报告' -f $script:TotalStages)
        if ($script:TraceEvidence) {
            '[跟踪] '+$script:TraceEvidence.Status+' '+$script:TraceEvidence.Detail
            if ($script:TraceEvidence.TraceFile) { '跟踪文件：'+$script:TraceEvidence.TraceFile }
        }
        if ($failed -gt 0) { "执行结束，有 $failed 项未完全成功。请先查看相应步骤的说明。" }
        elseif (Test-IncompleteTrace) { '重置步骤已完成，但请求的跟踪未完整保存。请核对跟踪状态。' }
        else { '执行结束，所有已执行的步骤均成功。' }
        '备份及日志：'+$script:RunDirectory
        '请重新打开浏览器和终端，让应用读取新的代理与环境变量设置。'
        if ($script:SelectedMode -eq 'deep') { '请保存工作并手动重启电脑，然后核对联网及静态 IP/DNS 配置。' }
    )
    Add-Content -LiteralPath $script:LogFile -Value $closing -Encoding UTF8
    Save-RunResult
    foreach ($line in $closing) { Write-Host $line }
    if ($failed -gt 0 -or (Test-IncompleteTrace)) { return 1 }
    return 0
}

function Test-IncompleteTrace {
    return ($script:TraceRequested -and (!$script:TraceEvidence -or $script:TraceEvidence.Status -ne 'SAVED'))
}

function Save-RunResult([string]$FatalError) {
    $incomplete=@($script:Steps | Where-Object {$_.Status -ne 'OK'}).Count
    $outcome=if ($FatalError) {'ABORTED'} elseif ($incomplete -or (Test-IncompleteTrace)) {'WITH_ERRORS'} elseif ($script:SelectedMode -eq 'adapters') {'AWAITING_RESTART'} else {'COMPLETED'}
    $summary=[ordered]@{
        LogFormatVersion=6
        StepPlan=@($script:StepPlan)
        Backup=$script:VerifiedBackup
        TraceRequested=[bool]$script:TraceRequested
        TraceIncomplete=(Test-IncompleteTrace)
        WindowsVersion=[Environment]::OSVersion.Version.ToString()
        PowerShellVersion=$PSVersionTable.PSVersion.ToString()
        FinishedAt=(Get-Date).ToString('o')
        Mode=$script:SelectedMode
        Outcome=$outcome
        FailedSteps=$incomplete
        StoppedAt=if ($FatalError) {$script:CurrentStep} else {$null}
        Error=$FatalError
        RestartRecommended=(($script:SelectedMode -eq 'deep' -and
            ($script:Steps.Name -contains '重置 Winsock 目录' -or $script:CurrentStep -in @('重置 Winsock 目录','重置 TCP/IP 协议栈'))) -or
            ($script:SelectedMode -eq 'adapters' -and @($script:Steps | Where-Object { $_.Command.Executable -eq 'netcfg.exe' -and ($_.Command.ProcessId -or $null -ne $_.Command.ExitCode) }).Count -gt 0))
        RunDirectory=$script:RunDirectory
        Steps=@($script:Steps.ToArray())
    }
    if (!$FatalError -and $script:LogFile -and [IO.File]::Exists($script:LogFile)) {
        $summary['MainLogSha256']=Get-BackupDigest $script:LogFile
        $manifest=Join-Path $script:RunDirectory 'backup-manifest.json'
        if ([IO.File]::Exists($manifest)) { $summary['ManifestSha256']=Get-BackupDigest $manifest }
    }
    if ($script:NsiResult) { $summary['NsiPermission']=$script:NsiResult }
    if ($script:TraceEvidence) { $summary['TraceEvidence']=$script:TraceEvidence }
    $tempPath=Join-Path $script:RunDirectory 'result.json.tmp'
    $summary | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $tempPath -Encoding UTF8
    [IO.File]::Move($tempPath,(Join-Path $script:RunDirectory 'result.json'))
}

function Format-TcpIpFindings($Substeps, [int]$LegacyOffset=-1) {
    foreach ($failed in $Substeps.Failures) {
        $name=if ($failed.Name) { $failed.Name } else { 'Windows 未给出子项名' }
        $reason=switch ($failed.Reason) {
            'AccessDenied' { '拒绝访问' }
            'NotFound' { '找不到文件或路径' }
            'PrivilegeNotHeld' { '缺少所需特权' }
            default { '原因见原始输出' }
        }
        $source=if ($LegacyOffset -ge 0) { 'reset.log 第 '+($LegacyOffset+$failed.Line)+' 行' }
                else { 'tcpip-reset.log ['+$failed.Stream+':'+$failed.Line+']' }
        "  子项 $($failed.Ordinal)/$($failed.StreamTotal)（$name）：$reason。位置：$source"
    }
    if (-not $Substeps.Failures.Count) { '  命令未完全成功，输出中没有可识别的失败子项名称或序号。' }
}

function Show-AdapterRecovery([string]$Directory,$FinishedAt) {
    try {
        $boot=(Get-CimInstance Win32_OperatingSystem -Property LastBootUpTime -ErrorAction Stop).LastBootUpTime
        if ($boot.ToUniversalTime() -le ([datetimeoffset]$FinishedAt).UtcDateTime) {
            Write-Host '等待重启。请保存工作后手动重启，让 Windows 重新枚举网卡并加载可用驱动，再用菜单 7 检查。'
            return
        }
        $snapshot=Get-Content -LiteralPath (Join-Path $Directory 'adapters-before.json') -Encoding UTF8 -Raw -ErrorAction Stop | ConvertFrom-Json
        $expected=@($snapshot.Adapters | Where-Object { $_.HardwareInterface -and $_.PresentBefore -and $_.PnPDeviceID })
        if (-not $expected.Count) { Write-Host '已重启。清单中没有可按设备标识比对的在场物理网卡。'; return }
        $devices=@{}
        foreach ($dev in @(Get-PnpDevice -Class Net -PresentOnly -ErrorAction Stop)) { $devices[$dev.InstanceId]=$dev.Status }
        $healthy=0
        foreach ($adapter in $expected) {
            if (-not $devices.ContainsKey($adapter.PnPDeviceID)) { Write-Host ("[未匹配到设备] "+$adapter.Name) }
            elseif ($devices[$adapter.PnPDeviceID] -ne 'OK') { Write-Host ("[设备状态 "+$devices[$adapter.PnPDeviceID]+"] "+$adapter.Name) }
            else { $healthy++ }
        }
        Write-Host ("重启后，原先在场的物理网卡有 "+$healthy+"/"+$expected.Count+" 个按相同设备标识枚举且报告 OK。")
        Write-Host '请再核对联网和静态 IP/DNS。VPN 和虚拟交换机需在对应软件中检查。'
    } catch {
        Write-Host '未能读取启动时间、设备清单或当前即插即用设备状态。请在重启后查看设备管理器，按 adapters-before.json 核对。'
    }
}

function Read-PreviousTcpFindings([string]$Directory,[switch]$LinesOnly) {
    # Only recover the exact old UTF-8-as-936 misdecoding. Never alter raw evidence
    # or infer a substep from a line number when the text cannot be verified.
    $path=Join-Path $Directory 'tcpip-reset.log'
    if (![IO.File]::Exists($path)) { return }
    $item=Get-Item -LiteralPath $path -ErrorAction Stop
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt 1048576) { return }
    $oem=[Text.Encoding]::GetEncoding(936)
    $known=@{}
    foreach ($text in '拒绝访问。','重新启动计算机来完成此操作。') {
        $known[$oem.GetString([Text.Encoding]::UTF8.GetBytes($text))]=$text
    }
    $lines=[Collections.Generic.List[string]]::new()
    foreach ($row in [IO.File]::ReadAllLines($path,[Text.Encoding]::UTF8)) {
        if ($row -match '^\[stderr:\d+\]') { return }
        if ($row -notmatch '^\[stdout:(\d+)\] (.*)$') { continue }
        $text=$Matches[2]
        if ([int]$Matches[1] -ne ($lines.Count+1)) { return }
        if ($text.Length -and !$known.ContainsKey($text)) {
            # A broken final code unit can affect the suffix. Recover the name
            # from the bytes and accept only an exact forward round trip.
            $guess=[Text.Encoding]::UTF8.GetString($oem.GetBytes($text))
            $comma=$guess.LastIndexOf([char]'，')
            if (!$guess.StartsWith('正在重置 ',[StringComparison]::Ordinal) -or $comma -lt '正在重置 '.Length) { return }
            $stem=$guess.Substring(0,$comma)
            if ($stem.Contains([char]0xfffd)) { return }
            foreach ($suffix in '，完成!','，失败。') {
                $candidate=$stem+$suffix
                if ($oem.GetString([Text.Encoding]::UTF8.GetBytes($candidate)).Equals($text,[StringComparison]::Ordinal)) {
                    $known[$text]=$candidate
                    break
                }
            }
            if (!$known.ContainsKey($text)) { return }
        }
        if ($text.Length) { $text=$known[$text] }
        $lines.Add($text)
    }
    if ($LinesOnly) { return $lines.ToArray() }
    if ($lines.Count) { return Get-TcpIpSubsteps ($lines -join [Environment]::NewLine) '' }
}

# Only revisit the old exit-code-only verdict. Never edit a stored result,
# trust a path from JSON, or mask permission, trace or other step failures.
function Test-PreviousIPv4Completion([string]$Directory,$Step,[int]$StepCount=-1) {
    $cmd=$Step.Command
    if ($Step.Status -cne 'FAILED' -or $Step.Name -cne '重置 TCP/IP 协议栈' -or
        $cmd.ExitCode -ne 1 -or $cmd.ResultBasis) { return $false }
    # Only errors generated by the previous two exit-code checks qualify.
    if (![string]::Equals($Step.Detail,'命令未成功结束（退出码 1）。详见 reset.log。') -and
        ![string]::Equals($Step.Detail,'无法根据 IPv4 逐行输出确认全部完成（退出码 1）。详见 reset.log。')) { return $false }
    return [bool](Get-VerifiedIPv4Digest $Directory $cmd -StepCount $StepCount)
}

function Test-RecordFile([string]$Path,[string]$Digest,[long]$Limit) {
    $file=Get-Item -LiteralPath $Path -ErrorAction Stop
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -le 0 -or $file.Length -gt $Limit) { return $false }
    return (!$Digest -or ($Digest -cmatch '^[0-9A-F]{64}$' -and [string]::Equals((Get-BackupDigest $Path),$Digest)))
}
function Test-AdapterTranscript([string]$Directory,$Command,[int]$Version,[string]$Output) {
    if ($Command.Executable -ine 'netcfg.exe' -or ($Command.Arguments -join ' ') -cne '-d' -or $Command.LogFile -cne 'adapter-reset.log' -or
        [int]$Command.ProcessId -le 0 -or !$Command.StartedUtc -or !$Command.FinishedUtc -or
        $Command.ExitCode -notin 0,3010,0x0004A020 -or ($Version -ge 6 -and !$Command.TranscriptSha256)) { return $false }
    $path=Join-Path $Directory 'adapter-reset.log'
    if (!(Test-RecordFile $path $Command.TranscriptSha256 8388608)) { return $false }
    $rows=[IO.File]::ReadAllText($path,[Text.UTF8Encoding]::new($false,$true)) -split '\r?\n'
    if ($rows.Count -lt 7 -or $rows[0] -notmatch '^Executable=(?:.*\\)?netcfg\.exe$' -or $rows[1] -cne 'Arguments=-d' -or
        $rows[2] -cne ('PID='+$Command.ProcessId) -or $rows[3] -cne ('StartedUtc='+([datetimeoffset]$Command.StartedUtc).UtcDateTime.ToString('o')) -or
        $rows[-3] -cne ('FinishedUtc='+([datetimeoffset]$Command.FinishedUtc).UtcDateTime.ToString('o')) -or
        $rows[-2] -cne ('ExitCode='+$Command.ExitCode) -or $rows[-1]) { return $false }
    $out=[Text.StringBuilder]::new()
    for ($i=4;$i -lt $rows.Count-3;$i++) {
        $prefix='[stdout:'+($i-3)+'] '
        if (!$rows[$i].StartsWith($prefix,[StringComparison]::Ordinal)) { return $false }
        [void]$out.AppendLine($rows[$i].Substring($prefix.Length))
    }
    return [string]::Equals($out.ToString().TrimEnd([char[]]@(10,13)),$Output.TrimEnd([char[]]@(10,13)),[StringComparison]::Ordinal)
}
function Test-RunEvidence([string]$Directory,$Record) {
    $version=[int]$Record.LogFormatVersion
    $steps=$Record.Steps
    if ($version -lt 0 -or $version -gt 6 -or $steps -isnot [array] -or !$steps.Count -or
        ($null -ne $Record.LogFormatVersion -and $Record.LogFormatVersion -isnot [int] -and $Record.LogFormatVersion -isnot [long]) -or
        ($Record.FailedSteps -isnot [int] -and $Record.FailedSteps -isnot [long]) -or $Record.FailedSteps -lt 0) { return $false }
    $names=@{}
    foreach ($s in $steps) {
        if ($s.Name -isnot [string] -or !$s.Name.Trim() -or $names.ContainsKey($s.Name) -or $s.Status -cnotin 'OK','FAILED','PARTIAL','UNVERIFIED') { return $false }
        $names[$s.Name]=$true
        if ($s.Status -eq 'OK' -and ($s.Detail -or ($s.Command -and ($s.Command.ExitCode -isnot [int] -and $s.Command.ExitCode -isnot [long])))) { return $false }
        # Member enumeration on several steps can be truthy even when
        # every value is null. Check the receipt fields per step.
        if ($version -lt 4 -and ($s.PSObject.Properties['StepId'] -or ($s.Command -and $s.Command.PSObject.Properties['ResultBasis']))) { return $false }
    }
    $main=Join-Path $Directory 'reset.log'
    if (($version -ge 6 -or ($version -eq 5 -and $Record.Mode -eq 'deep')) -and !$Record.MainLogSha256) { return $false }
    if (!(Test-RecordFile $main $Record.MainLogSha256 8388608)) { return $false }
    $log=[IO.File]::ReadAllText($main,[Text.UTF8Encoding]::new($false,$true))
    if ($log -notmatch ('(?m)^开始：[^\r\n]+；模式：'+$Record.Mode+'\r?$')) { return $false }
    if (!$Record.FinishedAt -or ([datetimeoffset]$Record.FinishedAt) -eq [datetimeoffset]::MinValue) { return $false }
    $traceRows=[regex]::Matches($log,'(?m)^\[跟踪\] (SAVED|SAVE_FAILED|START_FAILED|RECORDING)(?:\s|$)')
    if ($traceRows.Count -gt 1 -or ($traceRows.Count -eq 1 -and $traceRows[0].Groups[1].Value -cne $Record.TraceEvidence.Status)) { return $false }
    if ($version -ge 6) {
        $request=[regex]::Matches($log,'(?m)^\[跟踪请求\] ([01])\r?$')
        if ($request.Count -ne 1 -or $Record.TraceRequested -isnot [bool] -or $Record.TraceIncomplete -isnot [bool] -or
            $request[0].Groups[1].Value -cne [string][int]$Record.TraceRequested) { return $false }
        if ($Record.TraceRequested) {
            $trace=$Record.TraceEvidence
            if ($Record.Mode -cne 'deep' -or $traceRows.Count -ne 1 -or ![object]::Equals($trace.Requested,$true) -or
                $trace.Status -cnotin 'START_FAILED','SAVE_FAILED','SAVED' -or $Record.TraceIncomplete -ne ($trace.Status -cne 'SAVED')) { return $false }
            if ($trace.Status -ceq 'SAVED' -and (!$trace.Sha256 -or [IO.Path]::GetFileName($trace.TraceFile) -cne 'tcpip-events.etl' -or
                $trace.InstanceName -cnotmatch '^NetworkReset-[a-f0-9]{32}$' -or !$log.Contains('[跟踪] WPR 实例 '+$trace.InstanceName))) { return $false }
        } elseif ($Record.TraceEvidence -or $Record.TraceIncomplete -or $traceRows.Count -or [IO.File]::Exists((Join-Path $Directory 'tcpip-events.etl'))) { return $false }
        $manifestPath=Join-Path $Directory 'backup-manifest.json'
        if (!$Record.ManifestSha256 -or !(Test-RecordFile $manifestPath $Record.ManifestSha256 1048576)) { return $false }
        $m=[IO.File]::ReadAllText($manifestPath,[Text.UTF8Encoding]::new($false,$true)) | ConvertFrom-Json -ErrorAction Stop
        if ($m.Version -ne 1 -or $Record.Backup.Version -ne 1 -or !$m.VerifiedUtc -or !$Record.Backup.VerifiedUtc -or
            ([datetimeoffset]$m.VerifiedUtc).UtcDateTime -ne ([datetimeoffset]$Record.Backup.VerifiedUtc).UtcDateTime -or
            $m.Mode -cne $Record.Mode -or $Record.Backup.Mode -cne $m.Mode -or $m.Advanced -isnot [bool] -or $m.Nsi26 -isnot [bool] -or
            ![object]::Equals($m.Advanced,$Record.Backup.Advanced) -or ![object]::Equals($m.Nsi26,$Record.Backup.Nsi26) -or
            ($m.Files.Bytes -join '|') -cne ($Record.Backup.Files.Bytes -join '|') -or
            ($m.Files.Name -join '|') -cne ($Record.Backup.Files.Name -join '|') -or ($m.Files.Sha256 -join '|') -cne ($Record.Backup.Files.Sha256 -join '|')) { return $false }
        $plan=[regex]::Matches($log,'(?m)^\[计划\] ([a-z0-9 -]+)\r?$')
        if ($plan.Count -ne 1 -or $Record.StepPlan -isnot [array] -or $Record.StepPlan.Count -ne $steps.Count -or
            $plan[0].Groups[1].Value -cne ($Record.StepPlan -join ' ') -or ($steps.StepId -join ' ') -cne ($Record.StepPlan -join ' ') -or
            @($Record.StepPlan|Select-Object -Unique).Count -ne $steps.Count) { return $false }
    }
    if ($version -lt 4) {
        # Old receipts lack progress ordinals. Check all non-backup blocks
        # against the recorded steps and use the same command verifier below.
        if ($Record.PSObject.Properties['StepPlan'] -or $Record.PSObject.Properties['MainLogSha256'] -or
            $Record.PSObject.Properties['ManifestSha256'] -or $log -match '(?m)^\[(?:计划|跟踪请求|进度 \d+/\d+)\]') { return $false }
        $starts=@([regex]::Matches($log,'(?m)^\[开始\] ([^\r\n]+)\r?$') | Where-Object { !$_.Groups[1].Value.StartsWith('备份',[StringComparison]::Ordinal) })
        if ($starts.Count -ne $steps.Count) { return $false }
        $finish=$log.Length
        if ($Record.Mode -ne 'adapters') {
            $endings=[regex]::Matches($log,'(?m)^执行结束[，；][^\r\n]+\r?$')
            if ($endings.Count -ne 1 -or $endings[0].Index -le $starts[-1].Index -or
                ($Record.Outcome -ceq 'COMPLETED' -and $endings[0].Value.Trim() -cnotin '执行结束，所有已执行的步骤均成功。','执行结束；失败项目数：0')) { return $false }
            $finish=$endings[0].Index
        }
    } else {
        $starts=[regex]::Matches($log,'(?m)^\[进度 (\d+)/(\d+)\] ([^\r\n]+)\r?\n\[开始\] ([^\r\n]+)\r?$')
        $total=$steps.Count+2
        $final=[regex]::Matches($log,'(?m)^\[进度 (\d+)/(\d+)\] 执行结束，请查看报告\r?$')
        if ($starts.Count -ne $steps.Count -or $final.Count -ne 1 -or [int]$final[0].Groups[1].Value -ne $total -or
            [int]$final[0].Groups[2].Value -ne $total -or $final[0].Index -lt $starts[-1].Index) { return $false }
        $finish=$final[0].Index
    }
    $netcfg=0; $tcp=0
    for ($i=0;$i -lt $steps.Count;$i++) {
        $step=$steps[$i]; $start=$starts[$i]; $cmd=$step.Command
        $until=if ($i+1 -lt $steps.Count) { $starts[$i+1].Index } else { $finish }
        if ($version -lt 4) {
            if ($start.Groups[1].Value -cne $step.Name) { return $false }
        } elseif ([int]$start.Groups[1].Value -ne ($i+1) -or [int]$start.Groups[2].Value -ne $total -or
            $start.Groups[3].Value -cne $step.Name -or $start.Groups[4].Value -cne $step.Name) { return $false }
        $block=$log.Substring($start.Index,$until-$start.Index)
        $labels=[regex]::Matches($block,'(?m)^\[(成功|失败|部分完成|未核实)\] ([^\r\n]+)\r?$')
        if ($labels.Count -ne 1) { return $false }
        $label=$labels[0]
        if ($step.Status -cne 'OK') {
            # Never infer success for a failed step here. The old IPv4 exception is checked separately.
            if ($label.Groups[1].Value -eq '成功') { return $false }
            continue
        }
        if ($label.Groups[1].Value -cne '成功' -or $label.Groups[2].Value -cne $step.Name) { return $false }
        $commands=[regex]::Matches($block,'(?m)^\[(命令|准备)\] (\S+) ([^\r\n]+)\r?$')
        $ends=[regex]::Matches($block,'(?m)^\[返回\] (\S+) ExitCode=(-?\d+)\r?$')
        if (!$cmd) {
            if ($commands.Count -or $ends.Count) { return $false }
            continue
        }
        if ($cmd.TimedOut -or !$cmd.StartedUtc -or !$cmd.FinishedUtc -or
            ([datetimeoffset]$cmd.StartedUtc).UtcDateTime -gt ([datetimeoffset]$cmd.FinishedUtc).UtcDateTime) { return $false }
        if ($commands.Count -ne 1 -or $ends.Count -ne 1 -or $ends[0].Index -le $commands[0].Index -or $label.Index -le $ends[0].Index -or
            $commands[0].Groups[3].Value -cne ($cmd.Executable+' '+($cmd.Arguments -join ' ')) -or
            $ends[0].Groups[2].Value -cne [string]$cmd.ExitCode -or !$cmd.FinishedUtc -or
            ([datetimeoffset]$ends[0].Groups[1].Value).UtcDateTime -ne ([datetimeoffset]$cmd.FinishedUtc).UtcDateTime) { return $false }
        if ($step.Name -ceq '重置 TCP/IP 协议栈') { $tcp++; continue }
        if ($cmd.Executable -ine 'netcfg.exe' -and ([datetimeoffset]$commands[0].Groups[2].Value).UtcDateTime -ne
            ([datetimeoffset]$cmd.StartedUtc).UtcDateTime) { return $false }
        $pos=$commands[0].Index+$commands[0].Length+1
        $output=$block.Substring($pos,$ends[0].Index-$pos)
        if ($version -ge 6 -and $cmd.ResultBasis -cne 'VERIFIED_NATIVE_OUTPUT') { return $false }
        if ($cmd.Executable -ieq 'netcfg.exe') {
            $netcfg++
            if (!(Test-AdapterTranscript $Directory $cmd $version $output)) { return $false }
            if ($cmd.ExitCode -in 3010,0x0004A020 -and !$output.Trim()) { continue }
        } elseif ($cmd.ExitCode -ne 0) { return $false }
        if (!(Test-NativeProof $cmd.Executable $cmd.Arguments $output -Legacy:($version -lt 4))) { return $false }
        if ($version -ge 6 -and $step.StepId -like 'advanced-*' -and $step.StepId -cne ('advanced-'+$cmd.ScopeVerified)) { return $false }
    }
    if (($Record.Mode -ne 'deep' -and $tcp) -or ($Record.Mode -ne 'adapters' -and $netcfg)) { return $false }
    if ($Record.Outcome -eq 'AWAITING_RESTART' -and ($Record.Mode -ne 'adapters' -or $netcfg -ne 1 -or ![object]::Equals($Record.RestartRecommended,$true))) { return $false }
    if ($Record.Mode -eq 'adapters' -and $Record.Outcome -eq 'COMPLETED') { return $false }
    if ($Record.Mode -eq 'deep' -and $Record.Outcome -eq 'COMPLETED' -and $tcp -ne 1) { return $false }
    return $true
}
function Read-RunResult([string]$Path) {
    $file=Get-Item -LiteralPath $Path -ErrorAction Stop
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -gt 4194304) { throw '结果文件类型或大小异常。' }
    $json=[IO.File]::ReadAllText($Path,[Text.UTF8Encoding]::new($false,$true))
    $record=$json | ConvertFrom-Json -ErrorAction Stop
    if ($record.Mode -cnotin @('normal','deep','adapters') -or $null -eq $record.FailedSteps -or $null -eq $record.Steps) {
        throw '结果文件缺少必要字段。'
    }
    return $record
}
function Show-RunReport([string]$Directory) {
    Write-Host ('记录目录：'+$Directory)
    $resultPath=Join-Path $Directory 'result.json'
    $logPath=Join-Path $Directory 'reset.log'
    if (-not (Test-Path -LiteralPath $resultPath -PathType Leaf)) {
        Write-Host '[未核实] 尚无最终报告。此运行可能仍在执行，也可能已中断。'
        if (Test-Path -LiteralPath (Join-Path $Directory 'nsi26-before.json') -PathType Leaf) {
            try {
                if (Test-NsiGrant (Read-NsiDescriptor)) {
                    Write-Host '[警告] 检测到 NSI 26 临时权限。若重置已中断，请核对原权限备份。'
                }
            } catch { Write-Host '[警告] 无法核对 NSI 26 权限。' }
        }
        if (Test-Path -LiteralPath $logPath -PathType Leaf) {
            $phase=Select-String -LiteralPath $logPath -Encoding UTF8 -Pattern '^\[进度(?: \d+/\d+)?\] ' | Select-Object -Last 1
            if ($phase) { Write-Host ('最后阶段：'+$phase.Line) }
            $line=Select-String -LiteralPath $logPath -Encoding UTF8 -Pattern '^\[(开始|成功|失败|未核实|部分完成|中止)\] ' |
                Select-Object -Last 1
            if ($line -and $line.Line.StartsWith('[成功] ')) {
                Write-Host ('最后写入的步骤为「'+$line.Line.Substring(5)+'」。整次执行仍未核实。')
            } elseif ($line) { Write-Host ('最后记录：'+($line.Line -split '：',2)[0]) }
            $file=if ($line -and $line.Line -match 'TCP/IP') { 'tcpip-reset.log' } elseif ($line -and $line.Line -match 'netcfg -d') { 'adapter-reset.log' }
            if ($file -and (Test-Path -LiteralPath (Join-Path $Directory $file) -PathType Leaf)) {
                $raw=Get-Content -LiteralPath (Join-Path $Directory $file) -Tail 100 -Encoding UTF8
                $lastRow=$raw | Select-String -Pattern '^\[(stdout|stderr):\d+\]' | Select-Object -Last 1
                if ($lastRow) { Write-Host ('命令最后写入 '+$lastRow.Matches[0].Value+'，见 '+$file+'。') }
            }
        }
        return
    }
    try { $r=Read-RunResult $resultPath }
    catch {
        Write-Host '[未核实] result.json 缺失必要字段、损坏或无法读取。请保留现场并核对 reset.log。'
        return
    }
    if ($r.Mode -cne 'adapters' -and [IO.File]::Exists((Join-Path $Directory 'adapter-reset.log'))) {
        Write-Host '[未核实] 重置模式与网卡重装日志不一致。'
        return
    }
    if ($r.Mode -cne 'deep' -and [IO.File]::Exists((Join-Path $Directory 'tcpip-reset.log'))) {
        Write-Host '[未核实] 重置模式与 IPv4 逐行日志不一致。'
        return
    }
    $mode=switch ($r.Mode) { 'normal' {'常规复原'} 'deep' {'深度重置'} 'adapters' {'批量重装网卡'} }
    Write-Host ("$mode · "+$r.FinishedAt)
    # A failed integrity check invalidates this run's adapter baseline.
    $canCompare=($r.LogFormatVersion -lt 3)
    $ok=$false
    if ($r.Backup) {
        try { $ok=Test-BackupIntegrity $Directory $r.Mode $r.Backup.Advanced $r.Backup.Files ([bool]$r.Backup.Nsi26) } catch { $ok=$false }
        $canCompare=$ok
        if ($ok) { Write-Host '备份核对通过，文件与执行前的记录一致。' }
        else { Write-Host '[警告] 备份文件已变更、缺失或不可读。请先核对，勿直接依赖这份备份。' }
    } elseif ($r.LogFormatVersion -ge 3) {
        Write-Host '[提示] 本次备份未完成核对，不能视为完整备份。'
    }
    $actualFailures=@($r.Steps | Where-Object { $_.Status -cne 'OK' }).Count
    $traceMissing=($r.TraceIncomplete -or ($r.TraceEvidence.Requested -and $r.TraceEvidence.Status -ne 'SAVED'))
    $traceLost=$false
    if ($r.TraceEvidence.Status -ceq 'SAVED') {
        try {
            $traceLost=(($r.LogFormatVersion -ge 6 -and !$r.TraceEvidence.Sha256) -or
                !(Test-RecordFile (Join-Path $Directory 'tcpip-events.etl') $r.TraceEvidence.Sha256 ([long]::MaxValue)))
        } catch { $traceLost=$true }
        if ($traceLost) { Write-Host '[未核实] 系统跟踪文件已缺失、变化或无法读取。原记录为已保存。' }
    }
    $consistent=($actualFailures -eq $r.FailedSteps -and !$r.Error -and
        (($r.Outcome -ceq 'COMPLETED' -and !$actualFailures -and !$traceMissing) -or
         ($r.Outcome -ceq 'AWAITING_RESTART' -and $r.Mode -ceq 'adapters' -and !$actualFailures -and !$traceMissing) -or
         ($r.Outcome -ceq 'WITH_ERRORS' -and ($actualFailures -or $traceMissing))))
    $early=(!$r.PSObject.Properties['LogFormatVersion'] -and !$r.PSObject.Properties['Outcome'] -and $actualFailures -eq $r.FailedSteps)
    if ($early) {
        Write-Host ('[提示] 这份早期记录缺少最终状态。原记录中未完全成功的项目有 '+$actualFailures+' 项，以下保留各步的原始结果。')
    } elseif (!$consistent -and $r.Outcome -notin @('ABORTED','AWAITING_RESTART')) {
        Write-Host '[警告] 汇总与步骤明细不一致，请按各步结果排查。'
    }
    $evidence=$false
    try { $evidence=Test-RunEvidence $Directory $r } catch { $evidence=$false }
    $evidence=$evidence -and $consistent -and ($ok -or $r.LogFormatVersion -lt 3)
    if ($evidence -and $r.LogFormatVersion -lt 4) { Write-Host '[提示] 旧版记录已核对步骤和命令返回，原格式未提供完整的日志摘要。' }
    if (!$evidence) {
        Write-Host '[未核实] 执行计划、步骤、原始日志或备份不完整，无法确认整次运行成功。'
        $canCompare=$false
    }
    $reviewOld=($ok -and $consistent -and $evidence -and $r.Mode -ceq 'deep' -and $r.LogFormatVersion -eq 4 -and $r.Outcome -ceq 'WITH_ERRORS')
    $permissionOK=if ($r.Backup.Nsi26) {
        [object]::Equals($r.NsiPermission.Verified,$true) -and $r.NsiPermission.Status -cin @('RESTORED','UNCHANGED','KEY_ABSENT')
    } else {
        !$r.NsiPermission.Changed -and !$r.NsiPermission.WriteAttempted -and
            $r.NsiPermission.Status -cin @('ABSENT','NOT_MATCHED','REVIEW_EXISTING')
    }
    $tcpSteps=@($r.Steps | Where-Object Name -CEQ '重置 TCP/IP 协议栈')
    if ($r.Mode -ceq 'deep' -and $r.Outcome -ceq 'COMPLETED' -and $tcpSteps.Count -eq 0) {
        Write-Host '[未核实] 缺少 IPv4 步骤记录，不能确认本次深度重置完成。'
        $actualFailures++
    }
    foreach ($step in $r.Steps) {
        if (!$evidence -and $step.Status -ceq 'OK') {
            if ($early) { Write-Host ('[原记录成功] '+$step.Name); continue }
            Write-Host ('[未核实] '+$step.Name+'（原记录标为成功）')
            $actualFailures++
            continue
        }
        if ($r.Mode -ceq 'deep' -and $step.Name -ceq '重置 TCP/IP 协议栈' -and
            ($step.Status -ceq 'OK' -or ($reviewOld -and $step.Status -ceq 'FAILED'))) {
            $verified=$false
            try {
                if ($ok -and $consistent -and $permissionOK -and $tcpSteps.Count -eq 1) {
                    if ($step.Status -ceq 'FAILED') {
                        $verified=Test-PreviousIPv4Completion $Directory $step $r.Steps.Count
                    } elseif (!$step.Detail -and ($r.LogFormatVersion -eq 4 -or ($r.LogFormatVersion -in 5,6 -and
                        $step.Command.ResultBasis -ceq 'VERIFIED_IPV4_OUTPUT' -and
                        [object]::Equals($step.Command.Substeps.Complete,$true) -and $r.MainLogSha256 -cmatch '^[0-9A-F]{64}$'))) {
                        $verified=[bool](Get-VerifiedIPv4Digest $Directory $step.Command -RequireDigest:($r.LogFormatVersion -in 5,6) -StepCount $r.Steps.Count)
                        if ($verified -and $r.LogFormatVersion -in 5,6) {
                            $verified=[string]::Equals($r.MainLogSha256,(Get-BackupDigest $logPath))
                        }
                    }
                }
            } catch { Write-Host '[提示] 无法读取或核对本次 IPv4 的原始日志。' }
            if ($verified) {
                if ($step.Status -ceq 'FAILED') {
                    $actualFailures--
                    Write-Host '[成功] 重置 TCP/IP 协议栈（按原始输出复核）'
                    Write-Host '  旧版退出码判定已复核，原始文件保持不变。'
                } else { Write-Host '[成功] 重置 TCP/IP 协议栈' }
                Write-Host (Get-IPv4CompletionNote $step.Command)
                continue
            }
            if ($step.Status -ceq 'OK') {
                $actualFailures++
                Write-Host '[未核实] 重置 TCP/IP 协议栈。原报告标记成功，但记录不完整、互相不符或格式不受支持。'
                continue
            }
        }
        $label=switch -CaseSensitive ($step.Status) { 'OK' {'成功'} 'PARTIAL' {'部分完成'} 'FAILED' {'失败'} 'UNVERIFIED' {'未核实'} default {'未知状态'} }
        Write-Host ("[$label] "+$step.Name)
        if ($step.Detail) { Write-Host ('  '+$step.Detail) }
        if ($step.Command -and $step.Status -ne 'OK') {
            $command=$step.Command
            $tcpFailure=($step.Name -eq '重置 TCP/IP 协议栈' -and $command.LogFile -ceq 'tcpip-reset.log')
            if ($tcpFailure -and !$command.ProcessId -and $null -eq $command.ExitCode -and !$command.FinishedUtc) {
                # Version 1.4.0 recorded the time the command was prepared as
                # StartedUtc, even if permission verification prevented startup.
                $legacyGate=($r.LogFormatVersion -eq 4 -and $r.NsiPermission.Status -eq 'RESTORE_FAILED' -and
                    ![IO.File]::Exists((Join-Path $Directory 'tcpip-reset.log')))
                if (!$command.StartedUtc -or $legacyGate) {
                    if ($step.Detail -notmatch 'IPv4 重置未启动') { Write-Host '  IPv4 重置未启动。此前的步骤可能已经改变网络配置。' }
                    continue
                }
            }
            Write-Host ('  命令：'+$command.Executable+' '+($command.Arguments -join ' '))
            if ($command.ProcessId) { Write-Host ("  PID "+$command.ProcessId+"，UTC "+$command.StartedUtc+" 至 "+$command.FinishedUtc) }
            if ($command.LogFile) { Write-Host ('  逐行输出：'+$command.LogFile) }
            $substeps=$command.Substeps
            if ($r.LogFormatVersion -lt 4 -and $step.Name -eq '重置 TCP/IP 协议栈' -and !$substeps.Total) {
                try {
                    $previous=Read-PreviousTcpFindings $Directory
                    if ($previous.Total -gt 0) {
                        $substeps=$previous
                        Write-Host '  已按旧版编码还原子项，原始日志保持不变。'
                    }
                } catch { Write-Host '  未能安全还原旧版输出，请核对原文件。' }
            }
            if ($step.Status -ne 'UNVERIFIED' -and $substeps) { foreach ($finding in @(Format-TcpIpFindings $substeps)) { Write-Host $finding } }
            if ($command.AuditEvidence) {
                Write-Host ('  '+$command.AuditEvidence.Note)
                if ($command.AuditEvidence.Candidates.Count) { Write-Host ('  候选数：'+$command.AuditEvidence.Candidates.Count+'，详见本次 result.json 的 AuditEvidence。') }
            }
        } elseif ($step.Status -in @('PARTIAL','FAILED') -and $step.Name -eq '重置 TCP/IP 协议栈' -and
            (Test-Path -LiteralPath $logPath -PathType Leaf)) {
            $log=Get-Content -LiteralPath $logPath -Raw -Encoding UTF8
            $block=[regex]::Match($log,'(?ms)^(?:\[开始\] 重置 TCP/IP 协议栈|\[(?:成功|失败)\] 重置 Winsock 目录)[^\r\n]*\r?\n(?<tcp>(?:(?!^\[).)*)^\[(?:失败|部分完成)\] 重置 TCP/IP 协议栈')
            if ($block.Success) {
                $tcp=$block.Groups['tcp']
                $offset=[regex]::Matches($log.Substring(0,$tcp.Index),"\n").Count
                $substeps=Get-TcpIpSubsteps $tcp.Value ''
                foreach ($finding in @(Format-TcpIpFindings $substeps $offset)) { Write-Host $finding }
            }
        }
    }
    if ($r.Outcome -eq 'ABORTED') { Write-Host ("运行中止于「"+$r.StoppedAt+"」："+$r.Error) }
    elseif ($early) { Write-Host '以上为旧记录，无法确认整次执行的最终状态。' }
    elseif (!$actualFailures -and (!$evidence -or $traceLost)) { Write-Host '本次记录未通过完整性核对。' }
    elseif (!$actualFailures -and $traceMissing) { Write-Host '重置步骤已完成，系统跟踪不完整。' }
    else { Write-Host ("未完全成功的步骤数："+$actualFailures) }
    if ($traceMissing) {
        Write-Host '[提示] 请求的系统跟踪未完整保存。此项与网络重置步骤分别判定。'
    }
    if ($r.RestartRecommended) {
        if ($r.Mode -eq 'adapters') {
            if ($canCompare) { Show-AdapterRecovery $Directory $r.FinishedAt }
            else { Write-Host '[提示] 已跳过设备比对。请保存工作，若尚未重启请手动重启，并在设备管理器中检查网卡。' }
        }
        else { Write-Host '该次深度重置建议执行后手动重启，再复查联网和静态 IP/DNS。' }
    }
    if ($r.NsiPermission) {
        Write-Host ('NSI 26 权限 ['+$r.NsiPermission.Status+'] '+$r.NsiPermission.Note)
        if ($r.Mode -eq 'deep' -and $r.NsiPermission.Status -eq 'RESTORE_FAILED' -and $ok -and $r.Backup.Nsi26) {
            # A reboot or later maintenance may have changed the key. This is
            # read-only and never alters the recorded outcome or replays a DACL.
            try {
                $saved=Get-Content -LiteralPath (Join-Path $Directory 'nsi26-before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
                $now=Read-NsiDescriptor
                if ($null -eq $now) { Write-Host '当前核对：原键已不存在。' }
                elseif ($now -ceq (Get-NsiRules $now).Original -and $now -ceq $saved.Original) {
                    Write-Host '当前核对：权限与该次备份一致，未发现临时授权残留。当次执行结果仍保留。'
                } elseif (Test-NsiGrant $now) {
                    Write-Host '[警告] 当前仍有同样的管理员删除权。请核对来源及该次备份，勿连续重试。'
                } else { Write-Host '当前核对：权限与该次备份不同，未修改。' }
            } catch { Write-Host '[提示] 无法读取当前权限或原权限备份，请由管理员核对。' }
        }
    }
    if ($r.TraceEvidence -and !$traceLost) {
        Write-Host ('系统跟踪：'+$r.TraceEvidence.Status+' '+$r.TraceEvidence.Detail)
        if ($r.TraceEvidence.TraceFile) { Write-Host ('跟踪文件：'+$r.TraceEvidence.TraceFile) }
    }
}

function Test-RecordedMode([string]$Directory,[string]$Wanted) {
    # Never skip a newer identifiable run just because its JSON was torn.
    $marker=if ($Wanted -eq 'deep') { 'tcpip-reset.log' } else { 'adapter-reset.log' }
    if ([IO.File]::Exists((Join-Path $Directory $marker))) { return $true }
    $result=Join-Path $Directory 'result.json'
    $invalid=$false
    if ([IO.File]::Exists($result)) {
        try { if ((Read-RunResult $result).Mode -ceq $Wanted) { return $true } }
        catch { $invalid=$true }
    }
    $log=Join-Path $Directory 'reset.log'
    if ([IO.File]::Exists($log)) {
        if ((Get-Item -LiteralPath $log).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '日志路径异常。' }
        $head=Get-Content -LiteralPath $log -Encoding UTF8 -TotalCount 6
        if ($head -match ('模式[：:]\s*'+$Wanted+'\s*$')) { return $true }
    }
    if ($invalid) { throw '结果文件不完整，无法确认记录模式。' }
    return $false
}
function Show-TcpTranscript([string]$Directory) {
    $path=Join-Path $Directory 'tcpip-reset.log'
    if (![IO.File]::Exists($path)) { return }
    $file=Get-Item -LiteralPath $path -ErrorAction Stop
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -gt 1048576) { return }
    $decoded=@(Read-PreviousTcpFindings $Directory -LinesOnly)
    if ($decoded.Count) {
        Write-Host ''
        Write-Host 'IPv4 逐行输出（旧版中文已还原，原文件未修改）'
        for ($i=0;$i -lt $decoded.Count;$i++) {
            Write-Host ('[stdout:'+($i+1)+'] '+$decoded[$i])
        }
        return
    }
    $rows=@(Get-Content -LiteralPath $path -Encoding UTF8 | Where-Object {$_ -match '^\[(?:stdout|stderr):\d+\] '})
    if (!$rows.Count) { return }
    Write-Host ''
    Write-Host 'IPv4 逐行输出'
    foreach ($row in $rows) { Write-Host $row }
}
function Show-LastRun([switch]$DeepOnly,[switch]$AdapterOnly,[switch]$ListOnly,[string]$RunId) {
    $root=if($env:NR_APP_HOME -and $env:NR_WINDOWED -eq '1'){Join-Path $env:NR_APP_HOME 'Data'}else{Join-Path (Split-Path -Parent $env:NR_SCRIPT_FILE) 'logs'}
    $candidates=if (Test-Path -LiteralPath $root -PathType Container) {
        if ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '日志根目录不能是重解析点。' }
        Get-ChildItem -LiteralPath $root -Directory | Where-Object {
            $_.Name -match '^\d{8}-\d{6}-[a-f0-9]{8}$' -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
        } | Sort-Object @{Expression={$_.Name.Substring(0,15)}},CreationTimeUtc -Descending
    }
    $skipped=0; $shown=0
    $wanted=if ($DeepOnly) { 'deep' } elseif ($AdapterOnly) { 'adapters' }
    $title=if ($DeepOnly) { '深度重置' } elseif ($AdapterOnly) { '网卡重装' } else { '重置' }
    if ($ListOnly) { Write-Host '按时间从新到旧排列。选择记录或使用 /record-记录编号 复核详情。' }
    foreach ($run in $candidates) {
        if ($RunId -and $run.Name -cne $RunId) { continue }
        if ($ListOnly) {
            $type='中断或待核实'
            try {
                $record=Read-RunResult (Join-Path $run.FullName 'result.json')
                $type=switch ($record.Mode) { 'normal' { '常规复原' } 'adapters' { '批量重装网卡' } 'deep' { '深度重置' } }
            } catch {
                if ([IO.File]::Exists((Join-Path $run.FullName 'adapter-reset.log'))) { $type='网卡重装 · 待核实' }
                elseif ([IO.File]::Exists((Join-Path $run.FullName 'tcpip-reset.log'))) { $type='深度重置 · 待核实' }
            }
            Write-Host ($run.Name+'    '+$type)
            $shown++; continue
        }
        if ($wanted) {
            try { if (!(Test-RecordedMode $run.FullName $wanted)) { continue } }
            catch { $skipped++; continue }
        }
        if ($skipped) { Write-Host "[提示] 有 $skipped 份更新的记录无法判定模式。以下是最近可读取的$title。" }
        Show-RunReport $run.FullName
        if ($DeepOnly -or $RunId) { Show-TcpTranscript $run.FullName }
        return
    }
    if ($shown) { return }
    if ($RunId) { throw '记录不存在或不在当前工具的日志目录。' }
    if ($skipped) { throw '有记录无法判定模式，请检查日志访问权限及 result.json。' }
    Write-Host "尚无$($title)记录。"
}
function Invoke-Main {
    $script:TraceRequested=$false
    if ($env:NR_SCRIPT_OPTION -eq '/check' -or $env:NR_CHECK_GUARD -eq '1') { Show-ReadOnlyStatus; return 0 }
    if ($env:NR_SCRIPT_OPTION -eq '/last') { Show-LastRun; return 0 }
    if ($env:NR_SCRIPT_OPTION -eq '/lastdeep') { Show-LastRun -DeepOnly; return 0 }
    if ($env:NR_SCRIPT_OPTION -eq '/lastadapters') { Show-LastRun -AdapterOnly; return 0 }
    if ($env:NR_SCRIPT_OPTION -eq '/history') { Show-LastRun -ListOnly; return 0 }
    if ($env:NR_SCRIPT_OPTION -cmatch '^/record-(\d{8}-\d{6}-[a-f0-9]{8})$') { Show-LastRun -RunId $Matches[1]; return 0 }
    if ($env:NR_CHILD -ne '1' -and $env:NR_SCRIPT_OPTION) {
        Write-Host '用法：双击打开菜单，/check 只读检查当前状态，/last 查看上次记录，/lastdeep 查看上次深度重置，/lastadapters 复查上次网卡重装，/history 列出记录，/record-记录编号 读取详情。'
        if ($env:NR_SCRIPT_OPTION -in @('/?','/help')) { return 0 }
        return 1
    }
    $script:CurrentSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if ($env:NR_CHILD -eq '1') {
        if ($env:NR_ORIGINAL_SID -ne $script:CurrentSid) {
            return 3
        }
        $script:SelectedMode=$env:NR_SCRIPT_OPTION
        $script:RunDirectory=$env:NR_RUN_DIRECTORY
        if ($script:SelectedMode -notin @('normal','deep','adapters')) { throw '未知运行模式。' }
        if ($env:NR_TRACE_REQUESTED -cnotin @('0','1') -or
            ($env:NR_TRACE_REQUESTED -ceq '1' -and $script:SelectedMode -cne 'deep')) { throw '未知或不兼容的跟踪选项。' }
        $script:TraceRequested=($env:NR_TRACE_REQUESTED -ceq '1')
    } else {
        Write-Host ''
        Write-Host 'Windows 网络环境复原'
        Write-Host '如需重置，请先在代理软件内关闭 TUN，再退出软件。'
        Write-Host ''
        Write-Host '1. 常规复原（推荐）：用户代理/PAC、WinHTTP、代理变量、DNS 缓存'
        Write-Host '2. 深度重置：在常规复原基础上重置 Winsock/TCP/IP，需要重启'
        Write-Host '   深度模式可能清除静态 IP、网关、DNS 等自定义配置。'
        Write-Host '3. 只检查当前代理状态（默认）'
        Write-Host '4. 查看最近一次重置记录'
        Write-Host '5. 批量重装网卡：所有网络设备会断开，手动重启后由 Windows 重新安装'
        Write-Host '6. 查看最近一次深度重置及 IPv4 输出（只读）'
        Write-Host '7. 复查最近一次网卡重装及设备恢复（只读）'
        Write-Host '8. 查看全部记录（只读）'
        Write-Host '0. 退出'
        $selection=Read-Host '请选择 [默认 3]'
        if ([string]::IsNullOrWhiteSpace($selection)) { $selection='3' }
        if ($selection -eq '0') { return 0 }
        if ($selection -eq '3') { Show-ReadOnlyStatus; return 0 }
        if ($selection -eq '4') { Show-LastRun; return 0 }
        if ($selection -eq '6') { Show-LastRun -DeepOnly; return 0 }
        if ($selection -eq '7') { Show-LastRun -AdapterOnly; return 0 }
        if ($selection -eq '8') { Show-LastRun -ListOnly; return 0 }
        if ($selection -notin @('1','2','5')) { throw '选项无效，未执行重置。' }
        $script:SelectedMode=switch ($selection) { '1' {'normal'} '2' {'deep'} '5' {'adapters'} }
        if ($script:SelectedMode -eq 'adapters') {
            Write-Host '此操作会移除物理和虚拟网卡的网络配置，并可能立即断开远程连接。请在本机操作并备好离线网卡驱动。'
            Write-Host '工具将先备份网卡、IP、网关和 DNS。重启后，静态配置、VPN 和虚拟交换机可能需要重新配置。'
            if ((Read-Host '确认批量重装请输入 REINSTALL，其他输入退出') -cne 'REINSTALL') {
                Write-Host '已退出，未更改网卡。'; return 0
            }
        }
        if ($script:SelectedMode -eq 'deep') {
            Write-Host '仅在命中已知受限配置时，临时给管理员组增加 NSI 26 本项删除权。会先备份并在 IPv4 命令结束后核对恢复。'
            Write-Host '维护排查可输入 TRACE：会在 IPv4 重置期间采集全系统注册表和文件活动，ETL 可能包含其他应用访问的路径。'
            $confirm=Read-Host '深度重置输入 RESET；深度重置并跟踪输入 TRACE；其他输入退出'
            if ($confirm -cnotin @('RESET','TRACE')) { Write-Host '已退出，未执行重置。';return 0 }
            $script:TraceRequested=($confirm -ceq 'TRACE')
        }
        $scriptRoot=Split-Path -Parent $env:NR_SCRIPT_FILE
        $runId=(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8)
        $records=if($env:NR_APP_HOME -and $env:NR_WINDOWED -eq '1'){Join-Path $env:NR_APP_HOME 'Data'}else{Join-Path $scriptRoot 'logs'}
        $script:RunDirectory=Join-Path $records $runId
    }
    $principal=New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    $admin=$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $admin) {
        if ($env:NR_CHILD -eq '1') { throw '未获得管理员权限，未执行重置。' }
        Write-Host '正在请求管理员权限，请在 Windows 提示中允许。'
        $payload=[ordered]@{File=$env:NR_SCRIPT_FILE;Mode=$script:SelectedMode;Sid=$script:CurrentSid;RunDirectory=$script:RunDirectory;TraceRequested=$script:TraceRequested}
        $encodedPayload=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress)))
        $loader=@'
$x=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__PAYLOAD__')) | ConvertFrom-Json
$env:NR_SCRIPT_FILE=$x.File
$env:NR_SCRIPT_OPTION=$x.Mode
$env:NR_ORIGINAL_SID=$x.Sid
$env:NR_RUN_DIRECTORY=$x.RunDirectory
$env:NR_TRACE_REQUESTED=if ($x.TraceRequested -is [bool] -and $x.TraceRequested) {'1'} else {'0'}
$env:NR_CHILD='1'
$s=[IO.File]::ReadAllText($x.File,[Text.Encoding]::UTF8)
$m=[regex]::Match($s,'(?m)^#<NETWORK_RESET_PS>\r?$')
if(-not $m.Success){exit 1}
& ([ScriptBlock]::Create($s.Substring($m.Index+$m.Length)))
exit $LASTEXITCODE
'@
        $loader=$loader.Replace('__PAYLOAD__',$encodedPayload)
        $encodedCommand=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($loader))
        try {
            $ps=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
            $process=Start-Process -FilePath $ps -Verb RunAs -WindowStyle Hidden -ArgumentList ('-NoLogo -NoProfile -EncodedCommand '+$encodedCommand) -PassThru
            try {
                Wait-ResetChild $process $script:RunDirectory
                $childExit=$process.ExitCode
            } finally { $process.Dispose() }
        } catch { throw ('未能启动或等到管理员进程结束：'+$_.Exception.Message) }
        if ($childExit -eq 2) { Write-Host '已有重置正在执行。请等待其结束，再用菜单 4 查看结果。'; return 2 }
        if ($childExit -eq 3) { Write-Host '提权使用了不同账户。请使用当前 Windows 账户批准提权。'; return 3 }
        if (-not (Test-Path -LiteralPath $script:RunDirectory -PathType Container)) {
            Write-Host '工具未能建立本次备份目录，请确认工具所在目录可写，并用当前账户重试。'; return 1
        }
        Show-RunReport $script:RunDirectory
        if (-not (Test-Path -LiteralPath (Join-Path $script:RunDirectory 'result.json') -PathType Leaf)) { return 1 }
        if ($childExit -eq 0 -and $script:SelectedMode -ne 'adapters') { Write-Host '请重新打开浏览器和终端。' }
        return $childExit
    }
    return (Invoke-ExclusiveNetworkReset)
}
function Invoke-ExclusiveNetworkReset {
    # The reset changes machine-wide settings, including across interactive sessions.
    $mutex=New-Object System.Threading.Mutex($false,'Global\WindowsNetworkReset-7A801BAE-1F68-4E5A-84EE-3122175A81C1')
    $owned=$false
    try {
        try { $owned=$mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $owned=$true }
        if (-not $owned) { Write-Host '已有重置正在执行。请等待其结束，再用菜单 4 查看结果。'; return 2 }
        try { return (Invoke-NetworkReset) }
        catch {
            $reason=$_.Exception.Message
            if ($script:LogFile -and -not (Test-Path -LiteralPath (Join-Path $script:RunDirectory 'result.json'))) {
                Save-RunResult -FatalError $reason
                Write-Status ("[中止] "+$script:CurrentStep+"："+$reason)
            }
            throw
        }
    } finally {
        if ($owned) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}
try {
    $resultCode=Invoke-Main
    exit ([int]$resultCode)
} catch {
    Write-Host ('[错误] '+$_.Exception.Message) -ForegroundColor Red
    if ($script:LogFile) { Add-Content -LiteralPath $script:LogFile -Value $_.Exception.Message -Encoding UTF8 }
    exit 1
}

