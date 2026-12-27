#requires -Version 5.1
# No real registry handles, system reset entry point, client settings, WPR or netsh.
# Run the shipping state/ACL code against an in-memory registry handle. The only
# process opened by these tests is a fixed child PowerShell which emits test bytes.
param([switch]$AllCounts)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'BackupFixtures.ps1')
$ProgressPreference='SilentlyContinue'
$dev=Split-Path -Parent $PSScriptRoot
$root=Split-Path -Parent $dev
$testsRoot=Join-Path (Join-Path $dev 'test-results\运行明细\权限与重置') ('reset-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testsRoot)
$script:checked=0
function Assert-Condition([bool]$Condition,[string]$Label) {
    if (!$Condition) { throw "Failed check: $Label" }
    $script:checked++
}
function Assert-Exception([scriptblock]$Test,[string]$Pattern) {
    $message=$null
    try { & $Test | Out-Null } catch { $message=$_.Exception.Message }
    Assert-Condition ($message -and $message -match $Pattern) "Expected $Pattern, got $message"
}
$source=[IO.File]::ReadAllText((Join-Path $root '重置Windows网络.bat'))
$payload=($source -split '(?m)^#<NETWORK_RESET_PS>\r?\n',2)[1]
$t=$null; $e=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($payload,[ref]$t,[ref]$e)
Assert-Condition (!$e.Count) 'batch syntax'
$decls=$ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst]},$false)
$functions=@('Get-NsiKeyPath','Get-NsiRules','Test-NsiGrant','Read-NsiDescriptor','Set-NsiDescriptor','Save-NsiPlan','Restore-NsiPermission',
    'Invoke-WithNsiPermission','Get-BackupNames','Get-BackupDigest','Test-BackupIntegrity','Write-CapturedBackup','Test-NativeIssue','Test-NativeProof','ConvertFrom-AdvancedProxy','Assert-WinHttpScopes','Assert-BackupContent',
    'Complete-ResetBackup','Set-ResetStageCount','Write-Status','Write-ResetStage','Invoke-TracedNative','Invoke-Native',
    'Convert-NativeLine','Get-NativeEncoding','Get-TcpIpSubsteps','Get-VerifiedIPv4Digest','Test-CompletedIPv4Output','Get-IPv4CompletionNote','Test-PreviousIPv4Completion',
    'Format-TcpIpFindings','Read-PreviousTcpFindings','Invoke-CheckedNative',
    'Get-TraceProgram','Assert-TraceSupport','Invoke-TcpIpTraceWindow','Invoke-Step','Save-RunResult','Test-IncompleteTrace','Test-RecordFile','Test-AdapterTranscript','Test-RunEvidence','Assert-ExecutedPlan','Read-RunResult','Show-RunReport','Wait-ResetChild')
foreach ($name in $functions) {
    $entry=@($decls | Where-Object Name -CEQ $name)
    Assert-Condition ($entry.Count -eq 1) "unique function $name"
    $body=$entry[0].Extent.Text
    if ($body -match '(?i)LocalMachine\.OpenSubKey|Set-Acl|\[NetworkReset\.Native\]|Invoke-NetworkReset') { throw "Unsafe import $name" }
    . ([scriptblock]::Create($body))
}

$script:rules=Get-NsiRules
$script:fullSections=[Security.AccessControl.AccessControlSections]'Owner,Access'
$script:other='O:SYD:P(A;OICI;CCDCLCSWRPRC;;;WD)'
$script:ProxyVariables=@('HTTP_PROXY')
$script:CurrentSid='TEST'
$script:NativeEncoding=[Text.Encoding]::GetEncoding(936)
$script:simulatedWrites=[Collections.Generic.List[string]]::new()
function Open-NsiKey([switch]$ForChange) {
    $script:openCount++
    if (!$script:aclNow) { return }
    if ($ForChange -and $script:swapBeforeSet) {
        $script:aclNow=$script:swapBeforeSet
        $script:swapBeforeSet=$false
    }
    $key=[pscustomobject]@{Writable=[bool]$ForChange}
    $key | Add-Member ScriptMethod GetAccessControl {
        param($sections)
        if ($sections -ne $script:fullSections) { throw 'unexpected ACL sections' }
        $acl=[Security.AccessControl.RegistrySecurity]::new()
        $acl.SetSecurityDescriptorSddlForm($script:aclNow)
        return $acl
    }
    $key | Add-Member ScriptMethod Dispose { $script:closeCount++ }
    return $key
}
function Write-NsiDacl($Handle,[string]$Desired) {
    if (!$Handle.Writable) { throw 'write on read handle' }
    $expected=Get-NsiRules $script:NsiOriginal
    if ($Desired -ceq $expected.Temporary) {
        if (!$script:VerifiedBackup.Nsi26 -or !(Test-Path -LiteralPath (Join-Path $script:RunDirectory 'backup-manifest.json'))) {
            throw 'grant attempted without a verified backup'
        }
        if ($script:deny) { throw 'simulated denial' }
    } elseif ($Desired -ceq $expected.Original) {
        $script:restoreAttempts++
        if ($script:restoreAttempts -le $script:restoreErrors) { throw 'synthetic restore I/O error' }
    } else { throw 'unexpected descriptor' }
    $script:simulatedWrites.Add($Desired)
    $script:aclNow=$Desired
    if ($Desired -ceq $expected.Temporary) {
        if ($script:grantResult) { $script:aclNow=$script:grantResult }
        if ($script:throwAfterGrant) { throw 'post-write error' }
    }
}
function New-Case([string]$Mode='deep',$Descriptor=$script:rules.Original,[bool]$Advanced=$false) {
    $script:RunDirectory=Join-Path $testsRoot ([guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($script:RunDirectory)
    $script:SelectedMode=$Mode
    $script:NsiResult=$null
    $script:NsiOriginal=$null
    $script:VerifiedBackup=$null
    $script:AdvancedBackupReady=$Advanced
    $script:AdvancedProxySupported=$Advanced
    $script:TraceEvidence=$null
    $script:TraceRequested=$false
    $script:Steps=New-Object 'System.Collections.Generic.List[object]'
    $script:LogFile=Join-Path $script:RunDirectory 'reset.log'
    $script:TotalStages=0
    $script:simulatedWrites.Clear()
    $script:aclNow=$Descriptor
    $script:executed=0
    $script:restoreErrors=0
    $script:restoreAttempts=0
    $script:openCount=0
    $script:closeCount=0
    $script:swapBeforeSet=$false
    $script:deny=$false
    $script:grantResult=$null
    $script:throwAfterGrant=$false
    $script:StepCommand=$null
    $script:CurrentStep='isolated'
    $script:fakeWprStopped=$false
    foreach ($name in (Get-BackupNames $Mode $Advanced)) {
        $data=Get-SampleText $name
        if ($name -eq 'proxy-before.json') {
            $scope=@{HTTP_PROXY=$null}
            $data=@{UserSid='TEST';Mode=$Mode;WindowsDefaultUserProxy=@{Flags=1};WinHttpScopes=New-SampleScopes
                ProxyEnvironment=@{User=$scope;Machine=$scope;Process=$scope}}|ConvertTo-Json -Depth 6
        }
        Write-CapturedBackup $name ([pscustomobject]@{Code=0;Text=$data})
    }
    Write-ResetStage '准备模拟备份' 6>$null
    Save-NsiPlan 6>$null
    Complete-ResetBackup 6>$null
}

# Exact, non-inherited, reversible change. Confirm no grant when the ACL is unknown.
Assert-Condition ((Get-NsiKeyPath) -ceq 'SYSTEM\CurrentControlSet\Control\Nsi\{eb004a00-9b1a-11d4-9123-0050047759bc}\26') 'fixed table'
Assert-Condition ($rules.Original -ceq 'O:BAD:P(A;OICI;CCDCLCSWRPRC;;;WD)') 'fixed owner and protected ACL'
$sd=[Security.AccessControl.RawSecurityDescriptor]::new($rules.Temporary)
$dacl=$sd.DiscretionaryAcl
Assert-Condition ($sd.Owner.Value -eq 'S-1-5-32-544' -and $dacl.Count -eq 2) 'owner and ACE count'
Assert-Condition ($dacl[0].SecurityIdentifier.Value -eq 'S-1-1-0' -and $dacl[0].AccessMask -eq 131103) 'original rights preserved'
Assert-Condition ($dacl[1].SecurityIdentifier.Value -eq 'S-1-5-32-544' -and $dacl[1].AccessMask -eq 65536 -and $dacl[1].AceFlags -eq 0 -and $dacl[1].AceType -eq 0) 'admin DELETE only, key only'
Assert-Condition (($dacl[0].AccessMask -bor $dacl[1].AccessMask) -eq 0x3001f) 'no additional rights beyond target access mask'
New-Case 'normal'
Assert-Condition (!$NsiOriginal -and !$openCount -and $TotalStages -eq 7) 'normal never touches ACL'
Assert-Exception { Set-NsiDescriptor $rules.Original $rules.Temporary } '固定范围'
$script:SelectedMode='adapters'
Save-NsiPlan
Set-ResetStageCount
Assert-Condition (!$NsiOriginal -and !$openCount -and $TotalStages -eq 3) 'adapter removal never touches ACL'
New-Case 'deep' $null
Assert-Condition ($NsiResult.Status -eq 'ABSENT' -and !$NsiOriginal) 'missing key'
New-Case 'deep' $rules.Temporary
Assert-Condition (!$NsiOriginal -and $NsiResult.Status -eq 'REVIEW_EXISTING' -and !$simulatedWrites.Count) 'unknown previous grant left intact and flagged'
New-Case 'deep' $other
Assert-Condition ($NsiResult.Status -eq 'NOT_MATCHED' -and !$NsiOriginal) 'other owner'
Invoke-WithNsiPermission { $script:executed++ } 6>$null
Assert-Condition ($executed -eq 1 -and !$simulatedWrites.Count) 'preserve third-party ACL'
New-Case 'deep' $rules.Original $true
Assert-Condition ($TotalStages -eq 11 -and $VerifiedBackup.Files.Count -eq 7 -and $VerifiedBackup.Nsi26) 'deep and advanced manifest'
$snapshot=[IO.File]::ReadAllText((Join-Path $RunDirectory 'nsi26-before.json'))|ConvertFrom-Json
Assert-Condition ($snapshot.Key -ceq (Get-NsiKeyPath) -and $snapshot.Original -ceq $rules.Original -and $snapshot.Temporary -ceq $rules.Temporary) 'snapshot on disk'
Assert-Exception { Set-NsiDescriptor $rules.Original $other } '固定范围'
Assert-Exception { Assert-BackupContent 'nsi26-before.json' '{"Key":"other","Version":1}' } '缺少必需'
$answer=Invoke-WithNsiPermission {
    Assert-Condition ($script:aclNow -ceq $script:rules.Temporary -and $script:NsiResult.Status -eq 'ACTIVE') 'grant scoped to command'
    $script:executed++
    'only child output'
} 6>$null
Assert-Condition ($answer -is [string] -and $answer -ceq 'only child output') 'no status contamination of pipeline'
Assert-Condition ($executed -eq 1 -and $simulatedWrites.Count -eq 2 -and $aclNow -ceq $rules.Original) 'restore after success'
Assert-Condition ($NsiResult.Verified -and $NsiResult.Status -eq 'RESTORED' -and $closeCount -eq $openCount) 'verified original and closed handles'
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } } '备份未通过'
New-Case
Assert-Condition ($TotalStages -eq 9) 'no advanced settings'
$script:AdvancedProxySupported=$true
Set-ResetStageCount
Assert-Condition ($TotalStages -eq 10) 'one skipped advanced setting'
$script:restoreErrors=1
Assert-Exception { Invoke-WithNsiPermission { $script:executed++; throw 'native command failed' } 6>$null } 'native command failed'
Assert-Condition ($executed -eq 1 -and $restoreAttempts -eq 2 -and $aclNow -ceq $rules.Original -and $NsiResult.Verified) 'retry cleanup without retrying command'
New-Case
$script:restoreErrors=4
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } 'nsi26-before.json'
Assert-Condition ($executed -eq 1 -and $restoreAttempts -eq 3 -and $NsiResult.Status -eq 'RESTORE_FAILED' -and !$NsiResult.Verified) 'permanent cleanup error surfaced'
$report=Show-RunReport $RunDirectory 6>&1 | Out-String
Assert-Condition ($report -match '检测到 NSI 26 临时权限') 'unfinished run displays a warning'
New-Case
$script:deny=$true
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } 'simulated denial'
Assert-Condition (!$executed -and !$simulatedWrites.Count -and $NsiResult.Status -eq 'UNCHANGED' -and $openCount -eq $closeCount) 'access refused without taking ownership'
New-Case
$script:throwAfterGrant=$true
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } 'post-write error'
Assert-Condition (!$executed -and $simulatedWrites.Count -eq 2 -and $aclNow -ceq $rules.Original -and $NsiResult.Status -eq 'RESTORED') 'read after setter threw'
New-Case
Invoke-WithNsiPermission { $script:aclNow=$null } 6>$null
Assert-Condition ($simulatedWrites.Count -eq 1 -and $NsiResult.Status -eq 'KEY_ABSENT' -and !$aclNow) 'deleted key not recreated'
New-Case
$script:aclNow=$other
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } '发生变化'
Assert-Condition (!$executed -and !$simulatedWrites.Count -and $NsiResult.Status -eq 'STALE') 'stale snapshot'
New-Case
$script:swapBeforeSet=$other
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } '外部更改'
Assert-Condition (!$executed -and !$simulatedWrites.Count -and $aclNow -ceq $other) 'write handle recheck'
New-Case
Assert-Exception { Invoke-WithNsiPermission { $script:aclNow=$script:other } 6>$null } '外部更改'
Assert-Condition ($simulatedWrites.Count -eq 1 -and $aclNow -ceq $other -and !$NsiResult.Verified) 'no overwrite of third-party changes'
# Windows may mark a protected DACL as auto-inherited. Only the exact known
# descriptor pair is valid. An extra ACE or losing protection is not equivalent.
$aiOriginal=$rules.Original.Replace('D:P(', 'D:PAI(')
$aiTemporary=$rules.Temporary.Replace('D:P(', 'D:PAI(')
New-Case
$script:grantResult=$aiTemporary
Invoke-WithNsiPermission { $script:executed++ } 6>$null
Assert-Condition ($executed -eq 1 -and $NsiResult.Verified -and $aclNow -ceq $rules.Original -and $simulatedWrites.Count -eq 2) 'original v1.4.0 failure shape'
New-Case 'deep' $aiOriginal
Assert-Condition ($script:NsiOriginal -ceq $aiOriginal -and $VerifiedBackup.Nsi26) 'AI baseline retained'
Invoke-WithNsiPermission { $script:executed++ } 6>$null
Assert-Condition ($executed -eq 1 -and $NsiResult.Verified -and $aclNow -ceq $aiOriginal) 'restore actual AI baseline'
New-Case 'deep' $aiTemporary
Assert-Condition (!$NsiOriginal -and $NsiResult.Status -eq 'REVIEW_EXISTING' -and !$simulatedWrites.Count) 'prior AI grant flagged, not taken over'
New-Case
$script:swapBeforeSet=$aiTemporary
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } '已变化.*外部更改'
Assert-Condition (!$NsiResult.WriteAttempted -and !$executed -and !$simulatedWrites.Count -and $aclNow -ceq $aiTemporary) 'unowned grant in race must not be revoked'
foreach ($unexpected in @(
    $aiTemporary.Replace('D:PAI(', 'D:AI('),
    $aiTemporary.Replace('O:BA', 'O:SY'),
    $aiTemporary.Replace(';;SD;;;BA',';CI;SD;;;BA'),
    ($aiTemporary+'(A;;KR;;;SY)'),
    $aiTemporary.Replace(';;SD;;;BA',';;KA;;;BA')
)) {
    New-Case
    $script:grantResult=$unexpected
    Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } 'IPv4 重置未启动.*临时权限未通过.*外部更改'
    Assert-Condition (!$executed -and $simulatedWrites.Count -eq 1 -and $aclNow -ceq $unexpected -and $NsiResult.Status -eq 'RESTORE_FAILED') 'reject changed owner, flags or rights on readback'
    Assert-Condition ($NsiResult.Failure -match '临时权限未通过' -and $NsiResult.Note -match '保留外部更改') 'preserve both causes'
}
New-Case
$script:restoreErrors=4
Assert-Exception { Invoke-WithNsiPermission { $script:executed++;throw 'synthetic command error' } 6>$null } 'synthetic command error.*nsi26-before.json'
Assert-Condition ($executed -eq 1 -and $restoreAttempts -eq 3 -and $NsiResult.Failure -eq 'synthetic command error') 'original exception survives cleanup failure'
New-Case
$path=Join-Path $RunDirectory 'nsi26-before.json'
$bytes=[IO.File]::ReadAllBytes($path)
$bytes[$bytes.Length-1]=32
[IO.File]::WriteAllBytes($path,$bytes)
Assert-Exception { Invoke-WithNsiPermission { $script:executed++ } 6>$null } '备份未通过'
Assert-Condition (!$executed -and !$simulatedWrites.Count) 'same-size tampering blocks grant and child'

# Exercise the real pipe reader with mixed encodings, split writes and both streams.
foreach ($cp in 65001,936) {
    $phrase='正在重置 ，失败。拒绝访问。'
    $latin=[Text.Encoding]::GetEncoding(28591).GetString([Text.Encoding]::GetEncoding($cp).GetBytes($phrase))
    Assert-Condition ((Convert-NativeLine $latin) -ceq $phrase) "UTF-8/OEM $cp"
}
Assert-Condition ((Convert-NativeLine '已解码' 1200) -ceq '已解码') 'BOM handled by reader'
$helper=Join-Path $testsRoot '中文 测试管道.ps1'
$child=@'
param([int]$Code=0)
$ErrorActionPreference='Stop'
$out=[Console]::OpenStandardOutput()
$err=[Console]::OpenStandardError()
function Send-Bytes($Stream,[string]$Line,[int]$Page) {
    $bytes=[Text.Encoding]::GetEncoding($Page).GetBytes($Line+[Environment]::NewLine)
    $Stream.Write($bytes,0,2)
    $Stream.Flush()
    Start-Sleep -Milliseconds 15
    $Stream.Write($bytes,2,$bytes.Length-2)
    $Stream.Flush()
}
Send-Bytes $out '正在重置 路由，完成!' 65001
Send-Bytes $out '正在重置 接口，完成!' 936
Send-Bytes $err '标准错误流示例' 936
Send-Bytes $out '正在重置 ，失败。' 65001
Send-Bytes $out '拒绝访问。' 65001
exit $Code
'@
[IO.File]::WriteAllText($helper,$child,[Text.UTF8Encoding]::new($true))
$script:psExe=Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe'
$argsList=@('-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-File',$helper,'-Code','1')
$r=Invoke-Native $script:psExe $argsList
Assert-Condition ($r.Code -eq 1 -and $r.Text.Contains('正在重置 路由，完成!') -and $r.Text.Contains('正在重置 接口，完成!')) 'UTF-8 and CP936 within one stream'
Assert-Condition ($r.StdErr.Trim() -ceq '标准错误流示例' -and $r.StdOut.Contains('拒绝访问。') -and !$r.StdOut.Contains('标准错误流')) 'independent output and error'
Assert-Condition ($r.ProcessId -gt 0 -and $r.StartedUtc -le $r.FinishedUtc) 'PID and time stamps'
Assert-Exception { Invoke-Native $script:psExe @('bad"arg') } '参数格式'


# Win32 pipe and interactive relay: a slow child, then a writer held open
# while the foreground parent observes a line split into separate writes.
$quiet=@('-NoProfile','-NonInteractive','-Command','Start-Sleep -Milliseconds 5300')
$messages=@(Invoke-Native $script:psExe $quiet 6>&1)
Assert-Condition ($messages[-1].Code -eq 0 -and ($messages | Out-String) -match '\[等待\] .*仍在执行') 'silent native child still produces a heartbeat'
New-Case
$timed=@{}
$clock=[Diagnostics.Stopwatch]::StartNew()
$timeoutLog=Join-Path $RunDirectory 'timeout.log'
Assert-Exception { Invoke-WithNsiPermission { Invoke-TracedNative $psExe '-NoProfile -NonInteractive -Command "Start-Sleep -Seconds 30"' $timeoutLog $timed -TimeoutMs 300 } 6>$null } '等待超时'
Assert-Condition ($timed.TimedOut -and $timed.ExitConfirmed -and $clock.Elapsed.TotalSeconds -lt 12) 'only owned silent child is stopped'
Assert-Condition ($NsiResult.Verified -and $aclNow -ceq $rules.Original -and $NsiResult.Status -eq 'RESTORED') 'ACL cleanup after command timeout'
Assert-Condition ([IO.File]::ReadAllText($timeoutLog).Contains('ExitConfirmed=True')) 'timeout recorded'
$stall=[pscustomobject]@{Exited=$false}
$stall | Add-Member ScriptMethod WaitForExit { param($ms) return $false }
Assert-Exception { Wait-ResetChild $stall $RunDirectory 0 } '后台操作可能仍在进行'
$script:splitDirectory=Join-Path $testsRoot 'relay'
[void][IO.Directory]::CreateDirectory($script:splitDirectory)
$script:relayOutput=[IO.File]::Open((Join-Path $splitDirectory 'reset.log'),'CreateNew','Write','ReadWrite')
try {
    $relay=[pscustomobject]@{Round=0}
    $relay|Add-Member ScriptMethod WaitForExit {
        param($delay)
        $this.Round++
        $stage=if ($this.Round -eq 1) { '[进度 1/3] 正在' } else { '读取中文'+[Environment]::NewLine+'[核对] 结束'+[Environment]::NewLine }
        $part=[Text.Encoding]::UTF8.GetBytes($stage)
        $script:relayOutput.Write($part,0,$part.Length)
        $script:relayOutput.Flush()
        return ($this.Round -gt 1)
    }
    $tail=@(Wait-ResetChild $relay $splitDirectory 6>&1)
    Assert-Condition ($tail.Count -eq 2 -and $tail[0].ToString() -ceq '[进度 1/3] 正在读取中文' -and $tail[1].ToString() -ceq '[核对] 结束') 'open writer, complete lines, no duplicate'
} finally { $script:relayOutput.Dispose() }

# Stub both WPR and the simulated Winsock command before enabling trace mode.
function Invoke-Native([string]$File,[string[]]$Arguments) {
    if ($File -ceq $script:Netsh -and ($Arguments -join ' ') -ceq 'winsock reset') {
        $script:winsockCalls++
        return [pscustomobject]@{Code=0;Text='Successfully reset the Winsock Catalog.'}
    }
    if ([IO.Path]::GetFileName($File) -cne 'wpr.exe') { throw 'unexpected external command' }
    switch ($Arguments[0]) {
        '-help' {
            # In-box 19044 rejects "-help advanced" while "-help start" succeeds.
            $advanced=$Arguments[1] -eq 'advanced'
            if($script:helpMode -eq 'inbox' -and $advanced){return [pscustomobject]@{Code=-983562750;Text='-instancename'}}
            if($script:helpMode -eq 'unnamed' -or ($script:helpMode -eq 'advanced' -and !$advanced)){
                return [pscustomobject]@{Code=0;Text='-start'}
            }
            return [pscustomobject]@{Code=0;Text='-instancename'}
        }
        '-profiles' {
            $profiles=if($script:helpMode -eq 'incomplete'){'Registry'}else{"Registry`r`nFileIO"}
            return [pscustomobject]@{Code=0;Text=$profiles}
        }
        '-start' {
            if ($script:aclNow -cne $script:rules.Original) { throw 'grant before trace' }
            return [pscustomobject]@{Code=0;Text='started'}
        }
        '-stop' {
            if ($script:aclNow -cne $script:rules.Original) { throw 'grant during trace serialization' }
            $script:fakeWprStopped=$true
            if ($script:saveError) { return [pscustomobject]@{Code=1;Text='synthetic trace failure'} }
            if ($Arguments[1] -cne (Join-Path $script:RunDirectory 'tcpip-events.etl')) { throw 'unexpected trace path' }
            [IO.File]::WriteAllText($Arguments[1],'mock WPR output')
            return [pscustomobject]@{Code=0;Text='saved'}
        }
        '-cancel' { return [pscustomobject]@{Code=0;Text='cancelled'} }
        default { throw 'unexpected WPR operation' }
    }
}
function Get-TcpIpAuditEvidence { [ordered]@{Note='模拟审计';Candidates=@()} }
# Record the failed gate separately from the child. No real command is used
# even if the gate is broken; the selected child is the same byte fixture.
New-Case
$script:grantResult=$other
$script:pipeLog=Join-Path $RunDirectory 'tcpip-reset.log'
$script:childArgs=@('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-File',('"'+$helper+'"'),'-Code','0')
$live=Invoke-Step '重置 TCP/IP 协议栈' {
    Invoke-CheckedNative $script:psExe $script:childArgs -TcpIpLogPath $script:pipeLog
} 6>&1 | Out-String -Width 2048
Save-RunResult
$summaryPath=Join-Path $RunDirectory 'result.json'
$summary=[IO.File]::ReadAllText($summaryPath)|ConvertFrom-Json
Assert-Condition ($summary.Outcome -eq 'WITH_ERRORS' -and !$summary.Steps[0].Command.StartedUtc -and !$summary.Steps[0].Command.ProcessId -and !(Test-Path -LiteralPath $pipeLog)) 'no false child start or phantom output'
Assert-Condition ($live.Contains('IPv4 重置未启动') -and $live.Contains('外部更改') -and $summary.NsiPermission.Failure.Contains('读回核对')) 'primary and cleanup diagnostics'
$view=Show-RunReport $RunDirectory 6>&1 | Out-String -Width 2048
Assert-Condition ($view.Contains('当前核对：权限与该次备份不同') -and !$view.Contains('逐行输出：tcpip-reset.log')) 'distinguish live mismatched state'
$script:aclNow=$aiTemporary
$view=Show-RunReport $RunDirectory 6>&1|Out-String -Width 2048
Assert-Condition ($view.Contains('当前仍有同样的管理员删除权') -and $aclNow -ceq $aiTemporary) 'existing same temporary grant reported read-only'
$script:aclNow=$rules.Original
# Recreate a 1.4.0 receipt which had a preparation timestamp but no process.
$summary.LogFormatVersion=4
$summary.Steps[0].Command.StartedUtc='2026-12-17T07:36:08Z'
$summary.Steps[0].Detail='未能确认 NSI 26 临时权限已收回。'
$summary|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $summaryPath -Encoding UTF8
$beforeHash=Get-BackupDigest $summaryPath
$view=Show-RunReport $RunDirectory 6>&1|Out-String -Width 2048
Assert-Condition ($view.Contains('IPv4 重置未启动') -and $view.Contains('未发现临时授权残留') -and !$view.Contains('逐行输出：tcpip-reset.log')) 'legacy preparation timestamp is not a launch'
Assert-Condition ((Get-BackupDigest $summaryPath) -ceq $beforeHash -and $simulatedWrites.Count -eq 1) 'read-only legacy status'
New-Case 'deep' $rules.Original $true
$script:TraceRequested=$true
$script:saveError=$false
1..8 | ForEach-Object { Invoke-Step "模拟步骤 $_" { } 6>$null }
$script:pipeLog=Join-Path $RunDirectory 'tcpip-reset.log'
$live=Invoke-Step '重置 TCP/IP 协议栈' {
    Invoke-CheckedNative $script:psExe $script:childArgs -TcpIpLogPath $script:pipeLog
} 6>&1 | Out-String -Width 2048
Assert-Condition ($fakeWprStopped -and $TraceEvidence.Status -eq 'SAVED' -and $NsiResult.Status -eq 'RESTORED') 'grant restored before stop'
Assert-Condition ($live.Contains('[IPv4] 正在重置 路由，完成!') -and $live.Contains('[IPv4] 拒绝访问。')) 'live text'
Assert-Condition ($live.Contains('[进度 9/11]') -and $live.Contains('正在保存系统跟踪文件') -and $live.Contains('失败 1 个')) 'phase visible during trace save'
Assert-Condition ($live.IndexOf('已核对原权限') -lt $live.IndexOf('正在保存系统跟踪文件') -and $live.Contains('已核对原权限')) 'live statuses in correct order'
$step=$Steps[-1]
Assert-Condition ($step.Status -eq 'PARTIAL' -and $step.Command.ExitCode -eq 0 -and $step.Detail.Contains('拒绝访问')) 'denied even if exit code zero'
Assert-Condition ($step.Command.Substeps.Total -eq 3 -and $step.Command.Substeps.Failures[0].Ordinal -eq 3 -and $step.Command.Substeps.Failures[0].Reason -eq 'AccessDenied') 'substep detail'
$raw=[IO.File]::ReadAllText($pipeLog,[Text.UTF8Encoding]::new($false,$true))
Assert-Condition ($raw.Contains('[stdout:4] 拒绝访问。') -and $raw.Contains('[stderr:1] 标准错误流示例') -and $raw.Contains('ExitCode=0')) 'strict UTF-8 command log'
Write-ResetStage '写入执行结果' 6>$null
Save-RunResult
Write-ResetStage '执行结束，请查看报告' -Finished 6>$null
$log=[IO.File]::ReadAllText($LogFile,[Text.UTF8Encoding]::new($false,$true))
Assert-Condition ($log.Contains('正在重置 接口，完成!') -and $log.Contains('[进度 10/11]') -and $log.Contains('[进度 11/11]')) 'correct stage totals'
Assert-Condition ($log.Contains('[部分完成]') -and $log.Contains('子项 3/3') -and !$log.Contains([string][char]0xfffd)) 'no replacement marks'
$receipt=[IO.File]::ReadAllText((Join-Path $RunDirectory 'result.json')) | ConvertFrom-Json
Assert-Condition ($receipt.LogFormatVersion -eq 6 -and $receipt.Outcome -eq 'WITH_ERRORS' -and $receipt.FailedSteps -eq 1 -and $receipt.NsiPermission.Verified -and $receipt.Backup.Nsi26) 'v5 receipt'
$report=Show-RunReport $RunDirectory 6>&1 | Out-String -Width 2048
Assert-Condition ($report.Contains('NSI 26 权限 [RESTORED]') -and $report.Contains('备份核对通过') -and $report.Contains('拒绝访问')) 'history includes grant outcome'
$relay=[pscustomobject]@{}
$relay|Add-Member ScriptMethod WaitForExit { param($delay) return $true }
$tail=Wait-ResetChild $relay $RunDirectory 6>&1 | Out-String -Width 2048
Assert-Condition ($tail.Contains('[进度 11/11]') -and $tail.Contains('[权限]') -and !$tail.Contains('[命令]')) 'interactive parent only relays status'
New-Case
$script:saveError=$true
$script:TraceRequested=$true
Invoke-TcpIpTraceWindow { Invoke-WithNsiPermission { $script:executed++ } } 6>$null
Assert-Condition ($fakeWprStopped -and $TraceEvidence.Status -eq 'SAVE_FAILED' -and $TraceEvidence.Cleanup -eq 'CANCELLED' -and (Test-IncompleteTrace)) 'trace save error distinct from reset'
Assert-Condition ($executed -eq 1 -and $NsiResult.Status -eq 'RESTORED') 'no repeated network write for trace failure'

# Reproduce the exact legacy corruption, read back without changing its bytes.
New-Case
$previous=Join-Path $RunDirectory 'tcpip-reset.log'
$original=@('正在重置 接口，完成!','正在重置 ，失败。','拒绝访问。','重新启动计算机来完成此操作。')
$rows=for ($i=0;$i -lt $original.Count;$i++) {
    '[stdout:'+($i+1)+'] '+[Text.Encoding]::GetEncoding(936).GetString([Text.Encoding]::UTF8.GetBytes($original[$i]))
}
[IO.File]::WriteAllLines($previous,[string[]]$rows,[Text.Encoding]::UTF8)
$before=Get-BackupDigest $previous
$legacy=Read-PreviousTcpFindings $RunDirectory
Assert-Condition ($legacy.Total -eq 2 -and $legacy.Failures[0].Reason -eq 'AccessDenied' -and $legacy.Failures[0].Ordinal -eq 2) 'recover old misdecoded lines'
Assert-Condition ($before -eq (Get-BackupDigest $previous)) 'old output remains byte identical'
[IO.File]::AppendAllText($previous,'[stdout:5] 未知输出'+[Environment]::NewLine)
Assert-Condition ($null -eq (Read-PreviousTcpFindings $RunDirectory)) 'do not guess unknown lines'

# Top-level workflow with the genuine backup, stage, ACL, trace and report code.
# Network writes, setup, inventory queries and every external command are stubs.
$orchestrator=@($decls | Where-Object Name -CEQ 'Invoke-NetworkReset')
Assert-Condition ($orchestrator.Count -eq 1) 'workflow found'
$workflow=$orchestrator[0].Extent.Text
if ($workflow -match '(?i)LocalMachine|SetEnvironmentVariable|NetworkReset\.Native|Start-Process|Process\]::|Invoke-TracedNative|OpenSubKey|Set-Acl|&\s*\$') {
    throw 'unsafe workflow'
}
. ([scriptblock]::Create($workflow))
function New-PrivateRunDirectory {
    if (!$script:RunDirectory.StartsWith($testsRoot) -or (Test-Path -LiteralPath $script:RunDirectory)) { throw 'unsafe test path' }
    [void][IO.Directory]::CreateDirectory($script:RunDirectory)
}
function Initialize-NativeApi {}
function Save-PreResetBackup {
    foreach ($name in (Get-BackupNames $script:SelectedMode $script:AdvancedBackupReady)) {
        $data=Get-SampleText $name
        if ($name -eq 'proxy-before.json') {
            $scope=@{HTTP_PROXY=$null}
            $data=@{UserSid='TEST';Mode=$script:SelectedMode;WindowsDefaultUserProxy=@{Flags=1};WinHttpScopes=New-SampleScopes
                ProxyEnvironment=@{User=$scope;Machine=$scope;Process=$scope}}|ConvertTo-Json -Depth 6
        }
        Write-CapturedBackup $name ([pscustomobject]@{Code=0;Text=$data})
    }
}
function Invoke-BasicResetSteps {
    $num=5+[int]$script:AdvancedProxySupported+[int]$script:AdvancedBackupReady
    1..$num | ForEach-Object { Invoke-Step -Id $script:StepPlan[$_-1] "模拟常规步骤 $_" {} }
}
function Invoke-AdapterReset {
    Set-ResetStageCount
    Invoke-Step -Id adapters '模拟网卡重装' {}
}
# Saved-output fixtures are independent of the production parser. The stub
# receives a path under the test folder where no executable exists.
function New-IPv4Sample([switch]$English) {
    $labels=if ($English) {
        'Compartment Forwarding|Compartment|Control Protocol|Echo Sequence Request|Global|Interface|Anycast Address|Multicast Address|Unicast Address|Neighbor|Path|Potential|Prefix Policy|Proxy Neighbor|Route|Site Prefix|Subinterface|Wakeup Pattern|Resolve Neighbor'
    } else { '分段转发|分段|控制协议|回显顺序请求|全局|接口|任意广播地址|多播地址|单播地址|邻居|路径|潜在|前缀策略|代理邻居|路由|站点前缀|子接口|唤醒模式|解析邻居' }
    foreach ($label in ($labels.Split('|') + @('') * 15)) {
        if ($English) { 'Resetting '+$label+', OK!' } else { '正在重置 '+$label+'，完成!' }
    }
    if ($English) { 'Restart the computer to complete this action.' } else { '重新启动计算机来完成此操作。' }
}
$cn=@(New-IPv4Sample)
$en=@(New-IPv4Sample -English)
$command=[pscustomobject]@{Executable='netsh.exe';Arguments=@('interface','ipv4','reset');LogFile='tcpip-reset.log';
    ExitCode=1;Substeps=@{Total=34;Failures=@()}}
$full=$cn -join [Environment]::NewLine

# These counts, labels and permutations are intentionally independent of the
# one real-machine fixture above. A missing row must contradict its receipt.
$matrixStart=$checked
foreach ($size in 1,2,7,19,33,34,35,57,128) {
    foreach ($english in $false,$true) {
        $items=@(for ($i=$size; $i -gt 0; $i--) {
            $label=switch ($i%4) { 0 {''} 1 {'Ω #2 (vNext)'} 2 {'v6 - 新項目'} 3 {'Ω #2 (vNext)'} }
            if ($english) { 'Resetting '+$label+', OK!' } else { '正在重置 '+$label+'，完成!' }
        })
        $end=if ($english) { 'Restart your computer to complete the operation.' } else { '请重启电脑以完成该操作。' }
        $testRows=($items+$end) -join [Environment]::NewLine
        foreach ($code in 0,1) {
            $command.ExitCode=$code
            $command.Substeps=@{Total=$size;Failures=@()}
            $label="n=$size English=$english exit=$code"
            Assert-Condition (Test-CompletedIPv4Output $command $testRows '') "variable rows $label"
            $command.Substeps.Total=$size+1
            Assert-Condition (!(Test-CompletedIPv4Output $command $testRows '')) "missing item per independent count $label"
            $command.Substeps.Total=$size
            $failure=$items.Clone()
            $failure[[int][Math]::Floor($size/2)]=if ($english) { 'Resetting , failed.' } else { '正在重置 ，失败。' }
            Assert-Condition (!(Test-CompletedIPv4Output $command (($failure+$end) -join [char]10) '')) "failure with intact footer $label"
            Assert-Condition (!(Test-CompletedIPv4Output $command ($items -join [char]10) '')) "no footer $label"
        }
    }
}
$command.Substeps=@{Total=1;Failures=@()}
foreach ($badRow in 'Resetting Access is denied, OK!','Resetting old, failed. Resetting new, OK!',
        'Resetting new, OK! error','Resetting new, unknown','Resetting new, OK! more',
    'Resetting old, OK, OK!', 'Resetting task, skipped, OK!', 'Resetting task, not completed, OK!',
    'Resetting task, not supported, OK!', 'Resetting task, , OK!', 'Resetting task, unknown, OK!',
        ('Resetting new, OK!'+[char]0x2028),('Resetting new, OK!'+[char]0x2029)) {
    Assert-Condition (!(Test-CompletedIPv4Output $command ($badRow+[char]10+$en[-1]) '')) 'ambiguous or contradictory success'
}
foreach ($badRow in '正在重置 接口，完成，完成!','正在重置 接口，未能执行，完成!','正在重置 接口，跳过，完成!',
    '正在重置 路由，未知，完成!','正在重置 路由，超时，完成!','正在重置 路由，失败，完成!') {
    Assert-Condition (!(Test-CompletedIPv4Output $command ($badRow+[char]10+$cn[-1]) '')) 'reject contradictory Chinese statuses'
}
foreach ($goodRow in '正在重置 内部：新节点 #123，完成!', '正在重置 Gen 11，ext.，完成!', '正在重置 X, Y: vNext，完成!') {
    Assert-Condition (Test-CompletedIPv4Output $command ($goodRow+[char]10+$cn[-1]) '') 'allow punctuation in a name without contradictory statuses'
}
$command.Substeps=@{Total=34;Failures=@()}
$command.ExitCode=1
$matrixCount=$checked-$matrixStart
Assert-Condition (Test-CompletedIPv4Output $command $full '') 'complete Chinese response'
Assert-Condition (Test-CompletedIPv4Output $command ($en -join [char]10) '') 'complete English response'
Assert-Condition (!(Test-CompletedIPv4Output $command $full 'warning')) 'stderr invalidates clean evidence'
Assert-Condition (!(Test-CompletedIPv4Output $command ($cn[0..33] -join [char]10) '')) 'missing restart footer'
Assert-Condition (!(Test-CompletedIPv4Output $command (($cn[0..32]+$cn[-1]) -join [char]10) '')) 'truncated anonymous rows'
Assert-Condition (!(Test-CompletedIPv4Output $command (($cn+$cn[0]) -join [char]10) '')) 'unknown text after footer'
# A repeated label is legal. A duplicated log line or replacement in just one record must fail below.
Assert-Condition (!(Test-CompletedIPv4Output $command ($full.Replace('完成!', '完成! additional text')) '')) 'inline warning'
foreach ($mark in @(0xfffd,0,0x200b,0x00ad,0xfeff)) {
    Assert-Condition (!(Test-CompletedIPv4Output $command ($full.Replace('路由', '路由'+[char]$mark)) '')) "invalid or invisible $mark"
}
Assert-Condition (!(Test-CompletedIPv4Output $command ($full.Replace($cn[-1],$en[-1])) '')) 'mixed output'
Assert-Condition (!(Test-CompletedIPv4Output $command '没有用户指定的设置要进行重置。' '')) 'no-op alone is not evidence'
$command.ExitCode=2
Assert-Condition (!(Test-CompletedIPv4Output $command $full '')) 'never promote other codes'
$command.ExitCode=1
$command.Executable='test.exe'
Assert-Condition (!(Test-CompletedIPv4Output $command $full '')) 'not a different program'
$command.Executable='netsh.exe'
foreach ($wrong in 'winsock reset','interface ipv6 reset','interface ipv4 reset extra') {
    $command.Arguments=$wrong.Split(' ')
    Assert-Condition (!(Test-CompletedIPv4Output $command $full '')) "not $wrong"
}
$command.Arguments=@('interface','ipv4','reset')
$command.Substeps.Failures=@(@{Ordinal=24})
Assert-Condition (!(Test-CompletedIPv4Output $command $full '')) 'conflict with parsed failures'

$script:Netsh=Join-Path $testsRoot 'netsh.exe'
if (Test-Path -LiteralPath $script:Netsh) { throw 'Expected no test executable.' }
$script:simulatedStdOut=$cn
$script:simulatedStdErr=''
$script:simulatedCode=1
function Invoke-TracedNative([string]$File,[string]$Arguments,[string]$TracePath,$CommandRecord) {
    if ($File -cne $script:Netsh -or $Arguments -cne 'interface ipv4 reset' -or
        $TracePath -cne (Join-Path $script:RunDirectory 'tcpip-reset.log')) { throw 'unexpected simulated command' }
    if ($script:aclNow -cne $script:rules.Temporary) { throw 'missing temporary grant' }
    $script:executed++
    if ($script:simulateFailure) { throw '模拟拒绝访问' }
    $CommandRecord.ProcessId=1234
    $CommandRecord.StartedUtc='2026-01-02T03:04:05.0000000Z'
    $CommandRecord.FinishedUtc='2026-01-02T03:04:06.0000000Z'
    $CommandRecord.ExitCode=$script:simulatedCode
    $data=@('Executable=C:\Windows\System32\netsh.exe','Arguments=interface ipv4 reset','PID=1234',('StartedUtc='+$CommandRecord.StartedUtc))
    $n=0
    foreach ($row in $script:simulatedStdOut) { $data+='[stdout:'+(++$n)+'] '+$row }
    $data+='[stdout:'+(++$n)+'] '
    if ($script:simulatedStdErr) { $data+='[stderr:1] '+$script:simulatedStdErr }
    $data+='FinishedUtc='+$CommandRecord.FinishedUtc
    $data+='ExitCode='+$CommandRecord.ExitCode
    # Corrupt only the copy written to disk, not the live in-memory stream.
    switch ($script:damageLog) {
        'replace' { $data[5]='[stdout:2] '+$script:simulatedStdOut[0] }
        'sequence' { $data[5]=$data[5].Replace('stdout:2','stdout:1') }
        'remove' { $data=$data[0..4]+$data[6..($data.Count-1)] }
        'renumber' {
            $data=$data[0..4]+$data[6..($data.Count-1)]
            for ($k=5;$k -lt $data.Count-2;$k++) { $data[$k]=$data[$k] -replace '^\[stdout:\d+\]',('[stdout:'+($k-3)+']') }
        }
        'pid' { $data[2]='PID=12' }
        'tail' { $data=$data[0..($data.Count-2)] }
        'empty' { $data=@() }
    }
    if ($script:damageLog -ne 'absent') { [IO.File]::WriteAllLines($TracePath,[string[]]$data,[Text.Encoding]::UTF8) }
    $out=($script:simulatedStdOut -join [Environment]::NewLine)+[Environment]::NewLine+[Environment]::NewLine
    [pscustomobject]@{Code=$script:simulatedCode;StdOut=$out;StdErr=$script:simulatedStdErr;
        Text=($out+[Environment]::NewLine+$script:simulatedStdErr);ProcessId=1234;
        StartedUtc=$CommandRecord.StartedUtc;FinishedUtc=$CommandRecord.FinishedUtc}
}
foreach($case in 'unnamed','incomplete'){
    New-Case
    $script:RunDirectory=Join-Path $testsRoot ([guid]::NewGuid().ToString('N'))
    $script:SelectedMode='deep'
    $script:TraceRequested=$true
    $script:helpMode=$case
    $script:winsockCalls=0
    Assert-Exception {Invoke-NetworkReset 6>$null} 'WPR.*未执行'
    Assert-Condition (!$script:Steps.Count -and !$script:winsockCalls -and !$script:simulatedWrites.Count -and !$script:executed) "trace capability checked before changes $case"
}
$script:helpMode='advanced'
Assert-TraceSupport
Assert-Condition (!$script:winsockCalls -and !$script:Steps.Count) 'alternate help page is read-only'
$script:helpMode='inbox'
$plans=@(
    @('normal',0,$false,$false,7,'COMPLETED'),
    @('normal',1,$false,$false,8,'COMPLETED'),
    @('normal',2,$false,$false,9,'COMPLETED'),
    @('deep',0,$false,$false,9,'COMPLETED'),
    @('deep',1,$false,$false,10,'COMPLETED'),
    @('deep',2,$true,$false,11,'COMPLETED'),
    @('deep',2,$true,$true,11,'WITH_ERRORS'),
    @('adapters',0,$false,$false,3,'AWAITING_RESTART')
)
foreach ($plan in $plans) {
    New-Case
    $script:RunDirectory=Join-Path $testsRoot ([guid]::NewGuid().ToString('N'))
    $script:SelectedMode=$plan[0]
    $script:AdvancedProxySupported=($plan[1] -gt 0)
    $script:AdvancedBackupReady=($plan[1] -eq 2)
    $script:TraceRequested=$plan[2]
    $script:simulateFailure=$plan[3]
    $script:NsiOriginal=$null
    $script:VerifiedBackup=$null
    $script:NsiResult=$null
    $script:saveError=$false
    $script:winsockCalls=0
    $script:openCount=0
    $script:closeCount=0
    $name=$plan -join ' '
    $reply=@(Invoke-NetworkReset 6>$null)
    $receipt=[IO.File]::ReadAllText((Join-Path $RunDirectory 'result.json'))|ConvertFrom-Json
    $events=[IO.File]::ReadAllText($LogFile,[Text.UTF8Encoding]::new($false,$true))
    $last='[进度 '+$plan[4]+'/'+$plan[4]+']'
    Assert-Condition ($reply.Count -eq 1 -and $reply[0] -eq [int]$simulateFailure) "one exit value $name"
    Assert-Condition ($receipt.Outcome -eq $plan[5] -and $receipt.Steps.Count -eq ($plan[4]-2)) "receipt $name"
    Assert-Condition ($events.Contains($last) -and $events.Contains('[进度] 正在创建')) "progress markers $name"
    Assert-Condition ($executed -eq [int]($plan[0] -eq 'deep') -and $winsockCalls -eq $executed -and $simulatedWrites.Count -eq 2*$executed) "dispatch $name"
    Assert-Condition ($aclNow -ceq $rules.Original -and $openCount -eq $closeCount -and $fakeWprStopped -eq $plan[2]) "final state $name"
    if ($plan[0] -eq 'deep' -and !$simulateFailure) {
        $ipv4=$receipt.Steps[-1]
        Assert-Condition ($ipv4.Status -eq 'OK' -and $ipv4.Command.ExitCode -eq 1 -and $ipv4.Command.ResultBasis -ceq 'VERIFIED_IPV4_OUTPUT') "retain the raw child code $name"
        Assert-Condition ($receipt.FailedSteps -eq 0 -and $receipt.RestartRecommended -and $events.Contains('IPv4 34/34') -and $events.Contains('ExitCode=1')) "summary and restart $name"
        $view=Show-RunReport $RunDirectory 6>&1|Out-String -Width 2048
        Assert-Condition ($view.Contains('未完全成功的步骤数：0') -and $view.Contains('IPv4 34/34') -and !$view.Contains('[失败]')) "new report $name"
        if ($plan[2]) { $tracked=$RunDirectory }
    }
}

# Recreate a 1.4.1 report inside the synthetic test directory, and ensure
# old history can be re-evaluated only when the matching raw receipt is intact.
$stored=Join-Path $tracked 'result.json'
$rawPath=Join-Path $tracked 'tcpip-reset.log'
# Change only synthetic files. The v6 report must invalidate a previous OK on
# either damaged transcript, even if a substituted row is itself well formed.
$histStart=$checked
$mainPath=Join-Path $tracked 'reset.log'
$cleanReceipt=[IO.File]::ReadAllBytes($stored)
$cleanRaw=[IO.File]::ReadAllBytes($rawPath)
$cleanMain=[IO.File]::ReadAllBytes($mainPath)
$rawText=[IO.File]::ReadAllText($rawPath)
$mainText=[IO.File]::ReadAllText($mainPath)
$receiptText=[IO.File]::ReadAllText($stored)
$replaced='正在重置 改名，完成!'
$utf8=[Text.UTF8Encoding]::new($true)
foreach ($change in 'raw tail','main tail','raw empty','main empty','invalid UTF8','main different','both different',
    'receipt total','receipt failure','receipt raw hash','receipt main hash','receipt evidence','receipt incomplete','receipt basis',
    'permission incomplete','permission missing','failed summary','missing step','missing other step','unexpected detail','duplicate step','result mismatch','other exit','other denial','other duplicate','no steps','plan','manifest digest','manifest bytes','request','no trace','no trace hash','trace status','trace instance','timeout','start changed','downgrade','unknown version') {
    $record=$receiptText|ConvertFrom-Json
    $item=$record.Steps[-1]
    switch ($change) {
        'raw tail' { [IO.File]::WriteAllBytes($rawPath,$cleanRaw[0..($cleanRaw.Length-2)]) }
        'main tail' { [IO.File]::WriteAllBytes($mainPath,$cleanMain[0..($cleanMain.Length-2)]) }
        'raw empty' { [IO.File]::WriteAllText($rawPath,'') }
        'main empty' { [IO.File]::WriteAllText($mainPath,'') }
        'invalid UTF8' { [IO.File]::WriteAllBytes($rawPath,[byte[]]@(255,254,128)) }
        'main different' {
            [IO.File]::WriteAllText($mainPath,$mainText.Replace('模拟常规步骤','常规测试步骤'),$utf8)
        }
        'both different' {
            [IO.File]::WriteAllText($rawPath,$rawText.Replace($cn[0],$replaced),$utf8)
            [IO.File]::WriteAllText($mainPath,$mainText.Replace($cn[0],$replaced),$utf8)
            $record.MainLogSha256=Get-BackupDigest $mainPath
        }
        'receipt total' { $item.Command.Substeps.Total-- }
        'receipt failure' { $item.Command.Substeps.Failures=@(@{Ordinal=1; Reason='AccessDenied'}) }
        'receipt raw hash' { $item.Command.PSObject.Properties.Remove('TranscriptSha256') }
        'receipt main hash' { $record.PSObject.Properties.Remove('MainLogSha256') }
        'receipt evidence' { $item.Command.Substeps.PSObject.Properties.Remove('Complete') }
        'receipt incomplete' { $item.Command.Substeps.Complete=$false }
        'receipt basis' { $item.Command.ResultBasis='OTHER' }
        'permission incomplete' { $record.NsiPermission.Verified=$false }
        'permission missing' { $record.PSObject.Properties.Remove('NsiPermission') }
        'failed summary' { $record.FailedSteps=1 }
        'missing step' { $record.Steps=@($record.Steps | Where-Object Name -ne $item.Name) }
        'missing other step' { $record.Steps=$record.Steps[1..($record.Steps.Count-1)] }
        'unexpected detail' { $item.Detail='拒绝访问。' }
        'duplicate step' { $record.Steps+=$item }
        'result mismatch' { $record.Outcome='WITH_ERRORS' }
        'other exit' { $record.Steps[-2].Command.ExitCode=5 }
        'other denial' { $record.Steps[-2].Detail='拒绝访问。' }
        'other duplicate' { $record.Steps[0]=$record.Steps[1] }
        'no steps' { $record.Steps=@() }
        'plan' { $record.StepPlan[0]='other' }
        'manifest digest' { $record.ManifestSha256='F'*64 }
        'manifest bytes' { $record.Backup.Files[0].Bytes++ }
        'request' { $record.TraceRequested=$false }
        'no trace' { $record.PSObject.Properties.Remove('TraceEvidence') }
        'no trace hash' { $record.TraceEvidence.PSObject.Properties.Remove('Sha256') }
        'trace status' { $record.TraceEvidence.Status='START_FAILED' }
        'trace instance' { $record.TraceEvidence.InstanceName='NetworkReset-'+('0'*32) }
        'timeout' { $record.Steps[-2].Command | Add-Member NoteProperty TimedOut $true }
        'start changed' { $record.Steps[-2].Command.StartedUtc='2020-05-01T11:23:54.0000000Z' }
        'downgrade' { $record.PSObject.Properties.Remove('LogFormatVersion') }
        'unknown version' { $record.LogFormatVersion=100 }
    }
    $record|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $stored -Encoding UTF8
    $view=Show-RunReport $tracked 6>&1|Out-String -Width 2048
    Assert-Condition ($view.Contains('[未核实]') -and !$view.Contains('[成功] 重置 TCP/IP') -and
        !$view.Contains('未完全成功的步骤数：0') -and !$view.Contains('[核对] IPv4')) "v6 report refuses $change"
    [IO.File]::WriteAllBytes($rawPath,$cleanRaw)
    [IO.File]::WriteAllBytes($mainPath,$cleanMain)
    [IO.File]::WriteAllBytes($stored,$cleanReceipt)
}
$etl=Join-Path $tracked 'tcpip-events.etl'
$cleanEtl=[IO.File]::ReadAllBytes($etl)
[IO.File]::AppendAllText($etl,'invalid')
$view=Show-RunReport $tracked 6>&1|Out-String -Width 2048
Assert-Condition ($view.Contains('[未核实] 系统跟踪文件') -and !$view.Contains('未完全成功的步骤数：0') -and
    $view.Contains('[成功] 重置 TCP/IP')) 'damaged ETL blocks overall confirmation independently of verified reset'
[IO.File]::WriteAllBytes($etl,$cleanEtl)
$histCount=$checked-$histStart
$old=[IO.File]::ReadAllText($stored)|ConvertFrom-Json
$old.LogFormatVersion=4
$old.PSObject.Properties.Remove('MainLogSha256')
$old.Outcome='WITH_ERRORS'
$old.FailedSteps=1
$previous=$old.Steps[-1]
$previous.Status='FAILED'
$previous.Detail='命令未成功结束（退出码 1）。详见 reset.log。'
$previous.Command.PSObject.Properties.Remove('ResultBasis')
$previous.Command.PSObject.Properties.Remove('TranscriptSha256')
$previous.Command.Substeps.PSObject.Properties.Remove('Complete')
$old|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $stored -Encoding UTF8
$conflict=Show-RunReport $tracked 6>&1|Out-String -Width 2048
Assert-Condition ($conflict.Contains('[未核实]') -and !$conflict.Contains('按原始输出复核')) 'do not reinterpret a legacy receipt inconsistent with the log'
$legacyMain=$mainText.Replace('[成功] 重置 TCP/IP 协议栈','[失败] 重置 TCP/IP 协议栈：'+$previous.Detail)
[IO.File]::WriteAllText($mainPath,$legacyMain,$utf8)
$before=(Get-FileHash -LiteralPath $stored).Hash
$beforeText=(Get-FileHash -LiteralPath $rawPath).Hash
$view=Show-RunReport $tracked 6>&1|Out-String -Width 2048
Assert-Condition ($view.Contains('按原始输出复核') -and $view.Contains('IPv4 34/34') -and $view.Contains('未完全成功的步骤数：0') -and !$view.Contains('[失败]')) 'verified historical false positive'
Assert-Condition ((Get-FileHash -LiteralPath $stored).Hash -ceq $before -and (Get-FileHash -LiteralPath $rawPath).Hash -ceq $beforeText) 'review never overwrites evidence'
$old.Steps[0].Status='FAILED'
$old.FailedSteps=2
[IO.File]::WriteAllText($mainPath,$legacyMain.Replace('[成功] 模拟常规步骤 1','[失败] 模拟常规步骤 1：测试错误'),$utf8)
$old|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $stored -Encoding UTF8
$view=Show-RunReport $tracked 6>&1|Out-String -Width 2048
Assert-Condition ($view.Contains('未完全成功的步骤数：1') -and $view.Contains('[失败] 模拟常规步骤') -and $view.Contains('按原始输出复核')) 'preserve other failure'
$old.NsiPermission.Status='RESTORE_FAILED'
$old.NsiPermission.Verified=$false
$old|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $stored -Encoding UTF8
$view=Show-RunReport $tracked 6>&1|Out-String -Width 2048
Assert-Condition (!$view.Contains('按原始输出复核') -and $view.Contains('未完全成功的步骤数：2')) 'do not override failed cleanup'
$lines=[IO.File]::ReadAllLines($rawPath)
foreach ($change in @(@(2,'PID=9999'),@(3,'StartedUtc=2025-01-02T03:04:05.0000000Z'),
              @(9,('[stdout:6] '+$cn[0])),@(4,('[stdout:2] '+$cn[0])),@(5,'[stderr:1] warning'),@(27,'[stdout:24] 正在重置 ，失败。'),
              @(38,('[stdout:35] '+$cn[-1]+[char]0xfffd)),@(-1,'ExitCode=0'))) {
    $modified=$lines.Clone()
    $modified[$change[0]]=$change[1]
    [IO.File]::WriteAllLines($rawPath,$modified,[Text.Encoding]::UTF8)
    Assert-Condition (!(Test-PreviousIPv4Completion $tracked $previous)) "mismatched transcript line $($change[0])"
}
[IO.File]::WriteAllLines($rawPath,[string[]]$lines[0..30],[Text.Encoding]::UTF8)
Assert-Condition (!(Test-PreviousIPv4Completion $tracked $previous)) 'missing end of log'
Assert-Condition (!(Test-PreviousIPv4Completion $testsRoot $previous)) 'no raw transcript'

# Run the full workflow for nonzero, partial and independent trace errors.
$denied=$cn.Clone()
$denied[23]='正在重置 ，失败。'
$denied=$denied[0..23]+@('拒绝访问。')+$denied[24..34]
$reversed=$cn[33..0]+$cn[-1]
$renamed=@('正在重置 新增接口 V2，完成!','正在重置 ，完成!','正在重置 新增接口 V2，完成!',$cn[-1])
$traditional=@('正在重設 網路介面，已完成！','重置 ，成功。','請重新啟動電腦以完成此操作。')
$englishShort=@('Resetting , OK!','Resetting arbitrary name, OK!',$en[-1])
$cases=@(
    @('one item',@($cn[0],$cn[-1]),'',1,$false,'OK',0),
    @('short English',$englishShort,'',0,$false,'OK',0),
    @('traditional ok',@('正在重設 ，確定!','請重新啟動電腦以完成此動作。'),'',0,$false,'OK',0),
    @('traditional',$traditional,'',1,$false,'OK',0),
    @('33 emitted',($cn[0..32]+$cn[-1]),'',1,$false,'OK',0),
    @('35 emitted',(@('正在重置 2027，完成!')+$cn),'',1,$false,'OK',0),
    @('reversed',$reversed,'',1,$false,'OK',0),
    @('new duplicate and anonymous',$renamed,'',0,$false,'OK',0),
    @('English',$en,'',1,$false,'OK',0),
    @('ordinary zero',$cn,'',0,$false,'OK',0),
    @('denied',$denied,'',1,$false,'PARTIAL',1),
    @('denied zero',$denied,'',0,$false,'PARTIAL',1),
    @('all failed',@('Resetting , failed.','Access is denied.',$en[-1]),'',0,$false,'FAILED',1),
    @('mixed status',@('Resetting x, OK!','Resetting y, failed.',$en[-1]),'',1,$false,'PARTIAL',1),
    @('access denied on stderr',$englishShort,'Access is denied.',0,$false,'PARTIAL',1),
    @('other code',$cn,'',2,$false,'FAILED',1),
    @('unknown stderr',$cn,'unexpected warning',1,$false,'UNVERIFIED',1),
    @('stderr zero',$renamed,'unexpected warning',0,$false,'UNVERIFIED',1),
    @('incomplete',$cn[0..33],'',1,$false,'UNVERIFIED',1),
    @('missing footer zero',$en[0..4],'',0,$false,'UNVERIFIED',1),
    @('footer only',@($cn[-1]),'',1,$false,'UNVERIFIED',1),
    @('no output',@(),'',0,$false,'UNVERIFIED',1),
    @('noise',@($cn[0],'未知状态',$cn[-1]),'',1,$false,'UNVERIFIED',1),
    @('empty middle',@($cn[0],'',$cn[2],$cn[-1]),'',0,$false,'UNVERIFIED',1),
    @('two footers',($renamed+$cn[-1]),'',1,$false,'UNVERIFIED',1),
    @('unsupported locale',@('Réinitialisation de x, OK !','Redémarrez.'),'',0,$false,'UNVERIFIED',1),
    @('garbled',@(('正在重置 '+[char]0xfffd+'，完成!'),$cn[-1]),'',0,$false,'UNVERIFIED',1),
    @('merged items',@('正在重置 接口，超时。正在重置 路由，完成!',$cn[-1]),'',1,$false,'UNVERIFIED',1),
    @('contradictory status',@('正在重置 接口，未执行，完成!',$cn[-1]),'',0,$false,'UNVERIFIED',1),
    @('english ambiguous',@('Resetting Route, skipped, OK!',$en[-1]),'',1,$false,'UNVERIFIED',1),
    @('multi-result name',@('Resetting Route. Resetting Proxy, OK!',$en[-1]),'',0,$false,'UNVERIFIED',1),
    @('trace failure',$cn,'',1,$true,'OK',1)
)
foreach ($damage in 'replace','sequence','remove','renumber','tail','pid','empty','absent') {
    foreach ($code in 0,1) {
        $cases+=,@("damaged $damage $code",$renamed,'',$code,$false,'UNVERIFIED',1,$damage)
    }
}
foreach ($case in $cases) {
    New-Case
    $script:RunDirectory=Join-Path $testsRoot ([guid]::NewGuid().ToString('N'))
    $script:TraceRequested=$true
    $script:TraceEvidence=$null
    $script:simulateFailure=$false
    $script:simulatedStdOut=$case[1]
    $script:simulatedStdErr=$case[2]
    $script:simulatedCode=$case[3]
    $script:saveError=$case[4]
    $script:damageLog=$case[7]
    $script:winsockCalls=0
    $reply=@(Invoke-NetworkReset 6>$null)
    $receipt=[IO.File]::ReadAllText((Join-Path $RunDirectory 'result.json'))|ConvertFrom-Json
    $last=$receipt.Steps[-1]
    Assert-Condition ($executed -eq 1 -and $winsockCalls -eq 1 -and $receipt.NsiPermission.Status -eq 'RESTORED') "single run $($case[0])"
    Assert-Condition ($reply.Count -eq 1 -and $reply[0] -eq $case[6] -and $last.Status -eq $case[5] -and $last.Command.ExitCode -eq $case[3]) "independent outcomes $($case[0])"
    Assert-Condition ($receipt.TraceIncomplete -eq $case[4] -and ($receipt.Outcome -eq 'COMPLETED') -eq ($case[6] -eq 0)) "overall status $($case[0])"
    $view=Show-RunReport $RunDirectory 6>&1|Out-String -Width 2048
    $events=[IO.File]::ReadAllText($LogFile)
    if ($case[5] -eq 'OK') {
        $total=@($case[1]).Count-1
        $expected="IPv4 $total/$total "
        $rawDigest=Get-BackupDigest (Join-Path $RunDirectory 'tcpip-reset.log')
        Assert-Condition ($last.Command.TranscriptSha256 -ceq $rawDigest -and $receipt.MainLogSha256 -ceq (Get-BackupDigest $LogFile) -and
            $last.Command.Substeps.Complete -and $last.Command.Substeps.Total -eq $total -and $last.Command.ResultBasis -eq 'VERIFIED_IPV4_OUTPUT') "v6 evidence $($case[0])"
        Assert-Condition ($view.Contains($expected) -and $events.Contains($expected) -and $view.Contains('[成功] 重置 TCP/IP') -and !$view.Contains('[未核实]')) "same live and saved total $($case[0])"
        if ($case[0] -eq '33 emitted') {
            # Recreate the old 1.4.2 fixed-list verdict for a different item count.
            $receipt.LogFormatVersion=4
            $receipt.Outcome='WITH_ERRORS'
            $receipt.FailedSteps=1
            $receipt.PSObject.Properties.Remove('MainLogSha256')
            $last.Status='FAILED'
            $last.Detail='无法根据 IPv4 逐行输出确认全部完成（退出码 1）。详见 reset.log。'
            $last.Command.PSObject.Properties.Remove('TranscriptSha256')
            $last.Command.PSObject.Properties.Remove('ResultBasis')
            $last.Command.Substeps.PSObject.Properties.Remove('Complete')
            $receipt|ConvertTo-Json -Depth 10|Set-Content -LiteralPath (Join-Path $RunDirectory 'result.json') -Encoding UTF8
            [IO.File]::WriteAllText($LogFile,$events.Replace('[成功] 重置 TCP/IP 协议栈','[失败] 重置 TCP/IP 协议栈：'+$last.Detail),$utf8)
        $fixed=Show-RunReport $RunDirectory 6>&1|Out-String -Width 2048
            Assert-Condition ($fixed.Contains('按原始输出复核') -and $fixed.Contains('IPv4 33/33') -and $fixed.Contains('未完全成功的步骤数：0')) 'legacy fixed-list false alarm is reviewable'
        }
    } else {
        Assert-Condition (!$view.Contains('[成功] 重置 TCP/IP') -and !$events.Contains('所有已执行的步骤均成功') -and
            !$last.Command.ResultBasis -and !$last.Command.TranscriptSha256) "no false success $($case[0])"
        if ($case[5] -eq 'UNVERIFIED') {
            Assert-Condition ($view.Contains('[未核实]') -and $events.Contains('[未核实]') -and $receipt.FailedSteps -eq 1) "incomplete status $($case[0])"
        }
    }
    if ($case[0] -eq 'denied') {
        Assert-Condition ($last.Command.Substeps.Total -eq 34 -and $last.Command.Substeps.Failures[0].Ordinal -eq 24 -and $last.Detail.Contains('拒绝访问')) 'real failure remains 24/34'
    }
    if ($case[0] -eq 'trace failure') {
        Assert-Condition ($receipt.FailedSteps -eq 0 -and $receipt.TraceEvidence.Status -eq 'SAVE_FAILED' -and $last.Command.ResultBasis -eq 'VERIFIED_IPV4_OUTPUT') 'failed trace independent from 34 successful rows'
    }
}
# Fixed seed for repeatability across both PowerShell hosts.
if ($AllCounts) {
    $beginChecks=$checked
    $rng=[Random]::new(143)
    foreach ($size in 1..128) {
        foreach ($en in $false,$true) {
            $items=@(for ($n=0; $n -lt $size; $n++) {
                $name=switch ($rng.Next(0,6)) {
                    0 {''}
                    1 {'vNext (2a)'}
                    2 {'内部：新节点 #'+$rng.Next(100000)}
                    3 {'route '+$rng.Next(100000)}
                    4 {'IPv4 Prefix - '+'x' * $rng.Next(1,12)}
                    5 {'Gen '+$rng.Next(1000)+'，ext.'}
                }
                if($en){'Resetting '+$name+', OK!'}else{'正在重置 '+$name+'，完成!'}
            })
            $footer=if($en){'Restart the computer to complete this action.'}else{'重新启动计算机来完成此操作。'}
            $fail=if($en){'Resetting unknown, failed.'}else{'正在重置 ，失败。'}
            $idx=$rng.Next($size)
            $ok=($items+$footer) -join [Environment]::NewLine
            $bad=$items.Clone()
            $bad[$idx]=$fail
            $bad=($bad+$footer) -join [Environment]::NewLine
            $lost=($items|Select-Object -Skip 1) -join [Environment]::NewLine
            $lost=if($size -eq 1){$footer}else{$lost+[Environment]::NewLine+$footer}
            $parsed=Get-TcpIpSubsteps $bad ''
            Assert-Condition (!$parsed.Complete -and $parsed.Total -eq $size -and $parsed.Failures.Count -eq 1 -and
                $parsed.Failures[0].Ordinal -eq $idx+1) "injected failure at index $idx for $size rows"
            foreach ($code in 0,1) {
                $c=[pscustomobject]@{Executable='netsh.exe';Arguments=@('interface','ipv4','reset');LogFile='tcpip-reset.log';
                    ExitCode=$code;Substeps=@{Total=$size;Failures=@()}}
                $variations=@(
                    @($ok,'',$true),
                    @($ok,'warning',$false),
                    @($bad,'',$false),
                    @($lost,'',$false),
                    @(($items -join [char]10),'',$false),
                    @(($ok+[char]10+'unclassified'),'',$false)
                )
                foreach ($variant in $variations){
                    $result=Test-CompletedIPv4Output $c $variant[0] $variant[1]
                    Assert-Condition ($result -eq $variant[2]) "count=$size en=$en code=$code expected=$($variant[2])"
                }
            }
        }
    }
    Write-Output "Extended size and failure-position checks: $($checked-$beginChecks)."
}
Write-Output "Variation checks $matrixCount, history mutations $histCount, end-to-end verdict cases $($cases.Count)."
Write-Output "Passed $checked reset checks. Registry, system reset and WPR simulated."
