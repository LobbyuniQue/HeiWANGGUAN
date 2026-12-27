#requires -Version 5.1
param([switch]$CheckProxy)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$dir=Join-Path (Join-Path $root 'test-results\运行明细\记录读取') ('readonly-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$bat='重置Windows网络.bat'
Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $root) $bat) -Destination (Join-Path $dir $bat)
function Read-Entry([ValidatePattern('^/(?:check|last|lastdeep|lastadapters|history|record-\d{8}-\d{6}-[a-f0-9]{8})$')][string]$Option) {
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.FileName=Join-Path ([Environment]::SystemDirectory) 'cmd.exe'
    $info.WorkingDirectory=$dir
    $info.Arguments='/d /q /v:off /c .\重置Windows网络.bat '+$Option
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.StandardOutputEncoding=[Text.Encoding]::UTF8
    $info.StandardErrorEncoding=[Text.Encoding]::UTF8
    if ($Option -eq '/check') { $info.EnvironmentVariables['NR_CHECK_GUARD']='1' }
    else { $info.EnvironmentVariables.Remove('NR_CHECK_GUARD') }
    $proc=[Diagnostics.Process]::Start($info)
    try {
        $proc.StandardInput.Close()
        $o=$proc.StandardOutput.ReadToEndAsync()
        $e=$proc.StandardError.ReadToEndAsync()
        $proc.WaitForExit()
        if($proc.ExitCode -ne 0) { throw ("Read-only mode "+$Option+' returned '+$proc.ExitCode) }
        return $o.Result
    } finally { $proc.Dispose() }
}
if ($CheckProxy) {
    $raw=Read-Entry '/check'
    $start=$raw.IndexOf('{'); $finish=$raw.LastIndexOf('}')
    if ($start -lt 0 -or $finish -le $start) { throw 'No status object returned.' }
    $status=$raw.Substring($start,$finish-$start+1) | ConvertFrom-Json
    if (!$status.CheckSwitchRecognized -or $status.ChangesApplied -ne $false -or $status.Mode -ne 'CHECK_ONLY') {
        throw 'Read-only check switches failed.'
    }
    Write-Host 'Guarded /check succeeded. No addresses, proxy values or counts are printed by this test.'
}
if ((Read-Entry '/last') -notmatch '尚无重置记录') { throw 'Expected no previous report.' }
if (Test-Path -LiteralPath (Join-Path $dir 'logs')) { throw 'Unexpected logs created on query.' }
$run=Join-Path $dir 'logs\20260101-010101-abcde123'
[void][IO.Directory]::CreateDirectory($run)
$source=Join-Path $run 'reset.log'
Set-Content -LiteralPath $source -Encoding utf8 -Value '[开始] 备份网络设置'
if ((Read-Entry '/last') -notmatch '最后记录：\[开始\] 备份网络设置') {throw 'Incomplete-report fallback failed.'}
$result=Join-Path $run 'result.json'
$sample=[ordered]@{
    LogFormatVersion=2; Mode='normal'; FailedSteps=0; Outcome='COMPLETED'; Steps=@(@{Name='sample';Status='OK'})
    RestartRecommended=$false; FinishedAt='2026-01-01T01:01:02Z'
}
$sample | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $result -Encoding utf8
$view=Read-Entry '/last'
if (!$view.Contains('[未核实]') -or $view.Contains('未完全成功的步骤数：0')) { throw 'Incomplete v2 main log was accepted.' }
$oldLines=@('开始：2026-01-01T01:01:01Z；模式：normal','[开始] 备份原始配置','[成功] 已保存原始配置。','[开始] sample','[成功] sample')
$end='执行结束，所有已执行的步骤均成功。'
[IO.File]::WriteAllLines($source,[string[]]($oldLines+$end),[Text.Encoding]::UTF8)
if ((Read-Entry '/last') -notmatch '未完全成功的步骤数：0') { throw 'Legacy report failed.' }
$sample.Steps+=@(@{Name='another';Status='OK'})
$sample | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $result -Encoding utf8
$oldLines+=@('[开始] another','[成功] another')
[IO.File]::WriteAllLines($source,[string[]]($oldLines+$end),[Text.Encoding]::UTF8)
$view=Read-Entry '/last'
if (!$view.Contains('未完全成功的步骤数：0') -or !$view.Contains('[成功] another')) { throw 'Multi-step v2 record was rejected.' }
foreach ($wrong in @('truncated','mismatched','additional step')) {
    $changed=switch ($wrong) {
        'truncated' { $oldLines }
        'mismatched' { $oldLines[0..5]+'[失败] another：模拟失败。'+$end }
        'additional step' { $oldLines+'[开始] hidden'+'[成功] hidden'+$end }
    }
    [IO.File]::WriteAllLines($source,[string[]]$changed,[Text.Encoding]::UTF8)
    $view=Read-Entry '/last'
    if (!$view.Contains('[未核实]') -or $view.Contains('未完全成功的步骤数：0')) { throw "Invalid multi-step v2 log accepted ($wrong)." }
}
[IO.File]::WriteAllLines($source,[string[]]($oldLines+$end),[Text.Encoding]::UTF8)
$files=@(foreach($name in @('proxy-before.json','winhttp-before.txt','ipconfig-before.txt','ipv4-before.txt','ipv6-before.txt')){
    $path=Join-Path $run $name
    [IO.File]::WriteAllText($path,'sample')
    @{Name=$name; Bytes=(Get-Item -LiteralPath $path).Length; Sha256=(Get-FileHash -LiteralPath $path).Hash}
})
$sample.LogFormatVersion=3
$sample.Backup=@{Advanced=$false;Files=$files}
$sample | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $result -Encoding utf8
$view=Read-Entry '/last'
if (!$view.Contains('备份核对通过') -or !$view.Contains('未完全成功的步骤数：0')) {throw 'Version 3 multi-step integrity check failed.'}
$hash=(Get-FileHash -LiteralPath $result).Hash
[IO.File]::WriteAllText((Join-Path $run 'ipv4-before.txt'),'change')
$view=Read-Entry '/last'
if (!$view.Contains('备份文件已变更') -or $view.Contains('未完全成功的步骤数：0')) {throw 'Version 3 backup mismatch missed.'}
if ((Get-FileHash -LiteralPath $result).Hash -ne $hash){throw 'Original result was modified.'}
Write-Host 'Passed /last with empty history, interrupted, single/multi-step v2/v3, incomplete, mismatched and modified records. Source report unchanged.'

if ((Read-Entry '/lastdeep') -notmatch '尚无深度重置记录') {throw 'Normal reset incorrectly selected.'}
$deep=Join-Path $dir 'logs\20251220-235959-abcde456'
[void][IO.Directory]::CreateDirectory($deep)
$legacy=[ordered]@{
    LogFormatVersion=3; Mode='deep'; FailedSteps=1; Outcome='WITH_ERRORS'; FinishedAt='2025-12-20T23:59:59Z'
    Steps=@(@{Name='重置 TCP/IP 协议栈';Status='FAILED';Command=@{Executable='netsh.exe';Arguments=@('interface','ipv4','reset');Substeps=@{Total=0;Failures=@()}}})
}
$legacy | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $deep 'result.json') -Encoding utf8
$old=Join-Path $deep 'tcpip-reset.log'
$lines='正在重置 接口，完成!','正在重置 ，失败。','拒绝访问。'
$out=for($i=0;$i -lt $lines.Count;$i++){
    '[stdout:'+($i+1)+'] '+[Text.Encoding]::GetEncoding(936).GetString([Text.Encoding]::UTF8.GetBytes($lines[$i]))
}
[IO.File]::WriteAllLines($old,[string[]]$out,[Text.Encoding]::UTF8)
$oldHash=(Get-FileHash -LiteralPath $old).Hash
$view=Read-Entry '/lastdeep'
if (!$view.Contains('子项 2/2') -or !$view.Contains('[stdout:3] 拒绝访问。') -or !$view.Contains('旧版中文已还原')) {throw 'Deep-only legacy decoding failed.'}
if ($oldHash -ne (Get-FileHash -LiteralPath $old).Hash) {throw 'Old trace changed.'}
$newest=Join-Path $dir 'logs\20260210-100000-a123b456'
[void][IO.Directory]::CreateDirectory($newest)
[IO.File]::WriteAllLines((Join-Path $newest 'reset.log'),[string[]]@('开始：test；模式：deep','[开始] 重置 TCP/IP 协议栈','[进度 9/11] 正在保存跟踪'),[Text.Encoding]::UTF8)
$view=Read-Entry '/lastdeep'
if (!$view.Contains('尚无最终报告') -or !$view.Contains('最后阶段：[进度 9/11] 正在保存跟踪')) {throw 'Latest incomplete run missed.'}
$legacy.LogFormatVersion=4
$legacy.NsiPermission=@{Status='RESTORED';Note='已核对原权限'}
$legacy.Steps[0].Command.Substeps=@{Total=2; Failures=@(@{Name='接口';Ordinal=2;StreamTotal=2;Stream='stdout';Line=2;Reason='AccessDenied'})}
$legacy | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $newest 'result.json') -Encoding utf8
[IO.File]::WriteAllLines((Join-Path $newest 'tcpip-reset.log'),[string[]]@('Executable=PRIVATE_PATH','[stdout:1] 正在重置 路由，完成!','[stderr:1] 标准错误流'),[Text.Encoding]::UTF8)
$view=Read-Entry '/lastdeep'
if (!$view.Contains('NSI 26 权限 [RESTORED]') -or !$view.Contains('[stderr:1] 标准错误流') -or $view.Contains('PRIVATE_PATH') -or $view.Contains('旧版中文已还原')) {throw 'New UTF-8 transcript failed.'}
Write-Host 'Passed /lastdeep with normal-only, v3 legacy Chinese, interrupted and v4 UTF-8 histories. Source trace unchanged.'

# The most recent identifiable deep run is still the target if its receipt is
# corrupt. Neither an earlier completed report nor a final-looking line suffices.
$torn=Join-Path $dir 'logs\20260211-103030-aaaabbbb'
[void][IO.Directory]::CreateDirectory($torn)
$tornMain=Join-Path $torn 'reset.log'
$tornResult=Join-Path $torn 'result.json'
[IO.File]::WriteAllLines($tornMain,[string[]]@('开始：test；模式：deep','[成功] 重置 TCP/IP 协议栈'),[Text.Encoding]::UTF8)
foreach ($mode in 'no receipt','broken JSON','missing fields','inconsistent mode') {
    if ($mode -eq 'broken JSON') { [IO.File]::WriteAllText($tornResult,'{"Mode":"deep",') }
    if ($mode -eq 'missing fields') {
        [IO.File]::WriteAllText($tornResult,'{"Mode":"deep"}')
        [IO.File]::WriteAllText((Join-Path $torn 'tcpip-reset.log'),'[stdout:1] Resetting , OK!')
    }
    if ($mode -eq 'inconsistent mode') {
        [IO.File]::WriteAllText($tornResult,'{"Mode":"normal","FailedSteps":0,"Steps":[{"Name":"x","Status":"OK"}]}')
    }
    $view=Read-Entry '/lastdeep'
    if (!$view.Contains($torn) -or !$view.Contains('[未核实]') -or $view.Contains('[成功]') -or
        $view.Contains('未完全成功的步骤数：0') -or $view.Contains('NSI 26 权限 [RESTORED]')) { throw "Torn history check failed ($mode)" }
}
Write-Host 'Passed /lastdeep with absent, truncated, incomplete and inconsistent latest receipts.'
$reinstall=Join-Path $dir 'logs\20260208-124512-aa112233'
[void][IO.Directory]::CreateDirectory($reinstall)
[IO.File]::WriteAllLines((Join-Path $reinstall 'reset.log'),[string[]]@('开始：test；模式：adapters','[开始] 重置所有网络适配器（netcfg -d）'),[Text.Encoding]::UTF8)
$view=Read-Entry '/lastadapters'
if (!$view.Contains($reinstall) -or !$view.Contains('尚无最终报告') -or $view.Contains($torn)) { throw 'Recent reinstall hidden by other mode' }
$view=Read-Entry '/history'
if (!$view.Contains('20260208-124512-aa112233') -or !$view.Contains('20260211-103030-aaaabbbb') -or !$view.Contains('20260101-010101-abcde123')) { throw 'History list incomplete' }
$view=Read-Entry '/record-20260101-010101-abcde123'
if (!$view.Contains($run) -or $view.Contains($reinstall)) { throw 'Indexed record read did not match' }
foreach ($mode in 'normal','adapters') {
    $record=@{LogFormatVersion=5; Mode=$mode; FailedSteps=0; Outcome=if ($mode -eq 'normal') {'COMPLETED'} else {'AWAITING_RESTART'}; Steps=@()}
    $record | ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $reinstall 'result.json') -Encoding UTF8
    $view=Read-Entry '/record-20260208-124512-aa112233'
    if (!$view.Contains('[未核实]') -or $view.Contains('未完全成功的步骤数：0') -or $view.Contains('[成功]')) { throw "empty $mode cannot pass" }
}
Write-Host 'Passed latest reinstall, full list, selected record and empty normal/reinstall reports.'
