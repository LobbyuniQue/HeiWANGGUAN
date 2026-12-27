#requires -Version 5.1
# No reset entry point or native setter is loaded. All change operations use in-memory stand-ins.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'BackupFixtures.ps1')
$root=Split-Path -Parent $PSScriptRoot
$testsRoot=Join-Path (Join-Path $root 'test-results\运行明细\核心') ('core-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testsRoot)
$script:count=0
function Confirm-Test([bool]$Pass,[string]$Name) {
    if (!$Pass) { throw "Failed check: $Name" }
    $script:count++
}
function Confirm-Throws([scriptblock]$Test,[string]$Match) {
    $problem=$null
    try { & $Test | Out-Null } catch { $problem=$_.Exception.Message }
    Confirm-Test ($problem -and $problem -match $Match) ("Expected "+$Match+", got "+$problem)
}

$imports=@{
    '网卡操作.ps1'=@('Get-ProtocolRows','Get-IPv6MetricValue','Test-ProtocolValue','Convert-ProtocolValue','Read-ProtocolOption','Get-ProtocolOptions','Invoke-ProtocolChange','Get-OriginalMetric','Read-MetricPlan','Get-MetricChoices','Test-MetricRestore','Get-Inventory','Test-MissingManualMetric','Read-ManualMetric','Resolve-StoreMetric','Assert-SnapshotFields','Test-DesiredSettings','Assert-AdapterIdentity','Get-AdapterStores','Get-StoreSnapshot',
        'New-RepairDirectory','Get-RepairDigest','Write-RepairRecord','Invoke-VerifiedRepair','Get-TargetAdapter',
        'Select-SavedConfigurations','Read-AdapterState','Get-DeviceBindings','Find-IPBinding','New-AdapterSnapshot','Wait-IPv6Binding','Get-TargetIds',
        'Invoke-AdapterBatch','Write-AdapterState','Format-IPStore','Set-RepairPersistent','Set-RepairActive','Set-IPv6Binding')
    '重置Windows网络.bat'=@('Get-BackupDigest','Get-BackupNames','Test-NativeIssue','Test-NativeProof','ConvertFrom-AdvancedProxy','Assert-WinHttpScopes','Assert-BackupContent','Write-CapturedBackup','Test-BackupIntegrity',
        'Save-PreResetBackup','Complete-ResetBackup','Get-TcpIpSubsteps','Format-TcpIpFindings','Test-IncompleteTrace','Save-RunResult',
        'Test-RecordFile','Test-AdapterTranscript','Test-RunEvidence','Assert-ExecutedPlan','Read-RunResult','Show-RunReport','Invoke-CheckedNative','Invoke-Step','Write-ResetStage','Set-ResetStageCount','Invoke-WithNsiPermission','Read-PreviousTcpFindings','New-PrivateRunDirectory','Invoke-AdvancedProxySteps')
}
foreach ($file in $imports.Keys) {
    $source=[IO.File]::ReadAllText((Join-Path (Split-Path -Parent $root) $file))
    if ($file.EndsWith('.bat')) { $source=($source -split '(?m)^#<NETWORK_RESET_PS>\r?\n',2)[1] }
    $tokens=$null; $errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseInput($source,[ref]$tokens,[ref]$errors)
    Confirm-Test ($errors.Count -eq 0) "parse $file"
    $decls=$ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst]},$false)
    foreach ($name in $imports[$file]) {
        $function=@($decls | Where-Object Name -EQ $name)
        Confirm-Test ($function.Count -eq 1) "unique function $name"
        . ([scriptblock]::Create($function[0].Extent.Text))
    }
}

# Capture the exact parameters from the shipping command wrappers in an isolated scope.
# Only the private echo function can be passed in place of the native path.
& {
    function Invoke-AdapterNetsh([string]$Netsh,[string[]]$Arguments,[switch]$Changing) {
        if (!$Changing -or $Netsh -ne 'Test-OnlyNetsh') { throw 'Real native execution disabled' }
        $script:argumentsSent=$Arguments
        if ($script:nativeResult) { throw "netsh $script:nativeResult" }
    }
    function Set-NetIPInterface {
        [CmdletBinding()]
        param([int]$InterfaceIndex,[string]$PolicyStore,[string]$AddressFamily,[string]$Forwarding,
              [string]$AutomaticMetric,[int]$InterfaceMetric)
        $script:sent=$PSBoundParameters
    }
    function Set-NetAdapterBinding {
        [CmdletBinding(SupportsShouldProcess)]
        param($InputObject,[bool]$Enabled)
        $script:sent=$PSBoundParameters
    }
    $script:nativeResult=0
    foreach ($switch in 'ForwardOn','ForwardOff','Repair') {
        $expected=if ($switch -eq 'ForwardOn') { 'Enabled' } else { 'Disabled' }
        Set-RepairPersistent 'Test-OnlyNetsh' 42 $switch
        Confirm-Test (($argumentsSent[0..4] -join ' ') -eq 'interface ipv4 set interface interface=42') 'native target uses current interface index'
        Confirm-Test ($argumentsSent -contains 'store=persistent' -and $argumentsSent -contains "forwarding=$expected") 'native store and flag'
        Confirm-Test (($argumentsSent -contains 'metric=5') -eq ($switch -eq 'Repair')) 'native metric only for repair'
        Set-RepairActive 42 $switch
        Confirm-Test ($sent.InterfaceIndex -eq 42 -and $sent.PolicyStore -eq 'ActiveStore' -and $sent.AddressFamily -eq 'IPv4') 'active store target'
        Confirm-Test ($sent.Forwarding -eq $expected) 'active forwarding flag'
        if ($switch -eq 'Repair') {
            Confirm-Test ($sent.AutomaticMetric -eq 'Disabled' -and $sent.InterfaceMetric -eq 5) 'repair arguments'
        } else {
            Confirm-Test (!$sent.ContainsKey('AutomaticMetric') -and !$sent.ContainsKey('InterfaceMetric')) 'no hidden metric change'
        }
    }
    Set-RepairPersistent 'Test-OnlyNetsh' 11 'SetMetric' 17
    Confirm-Test (($argumentsSent -join ' ') -eq 'interface ipv4 set interface interface=11 metric=17 store=persistent') 'metric-only persistent arguments'
    Set-RepairActive 11 SetMetric 17
    Confirm-Test ($sent.InterfaceMetric -eq 17 -and $sent.AutomaticMetric -eq 'Disabled' -and !$sent.ContainsKey('Forwarding')) 'manual active without forwarding'
    Set-RepairPersistent 'Test-OnlyNetsh' 11 AutoMetric
    Confirm-Test (!$sent.ContainsKey('PolicyStore') -and !$sent.ContainsKey('Forwarding') -and $sent.AutomaticMetric -eq 'Enabled') 'automatic both stores'
    Set-RepairActive 11 AutoMetric
    Confirm-Test ($sent.PolicyStore -eq 'ActiveStore' -and !$sent.ContainsKey('InterfaceMetric') -and $sent.AutomaticMetric -eq 'Enabled') 'automatic active store only'
    $script:nativeResult=5
    Confirm-Throws { Set-RepairPersistent 'Test-OnlyNetsh' 42 ForwardOff } 'netsh 5'
    foreach ($enable in $true,$false) {
        $fake=[pscustomobject]@{ComponentID='ms_tcpip6'}
        Set-IPv6Binding $fake $enable
        Confirm-Test ([object]::ReferenceEquals($fake,$sent.InputObject) -and $sent.Enabled -eq $enable -and !$sent.Confirm) 'binding uses only the reviewed CIM object'
    }
}

# Exercise the real directory creators only against the new test tree.
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$systemPath=Join-Path $testsRoot 'logs\reset-private'
New-PrivateRunDirectory $systemPath $sid
$singlePath=New-RepairDirectory $testsRoot
foreach($path in @($systemPath,$singlePath)) {
    $ac=Get-Acl -LiteralPath $path
    Confirm-Test $ac.AreAccessRulesProtected 'private directory does not inherit a parent grant'
    $allowed=@($sid,'S-1-5-18','S-1-5-32-544' | Select-Object -Unique | Sort-Object)
    $rules=$ac.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    $ids=@($rules | ForEach-Object { $_.IdentityReference.Value } | Sort-Object)
    Confirm-Test (($ids -join ',') -eq ($allowed -join ',')) 'private directory principals'
    Confirm-Test (@($rules | Where-Object { $_.IsInherited -or $_.AccessControlType -ne 'Allow' -or
        $_.FileSystemRights -ne 'FullControl' -or [int]$_.InheritanceFlags -ne 3 }).Count -eq 0) 'private files inherit full control'
}
Confirm-Throws { New-PrivateRunDirectory $systemPath $sid } '已存在'

$card=[pscustomobject]@{Name='模拟网卡';InterfaceGuid=[guid]::NewGuid();ifIndex=12}
function New-TestSettings([int]$Metric=15,[string]$Flag='Enabled') {
    [pscustomobject]@{InterfaceAlias='模拟网卡';Forwarding=$Flag;AutomaticMetric=$Flag;InterfaceMetric=$Metric}
}
function New-RepairDirectory {
    $script:folder=Join-Path $testsRoot ([guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($script:folder)
    return $script:folder
}
function Get-PresentAdapters {
    if ($script:missing) { return }
    [pscustomobject]@{Name=$script:aliasNow;InterfaceGuid=$script:guidNow;ifIndex=$script:indexNow}
}
function Get-IPBindings {
    foreach ($component in 'ms_tcpip','ms_tcpip6') {
        if ($component -eq 'ms_tcpip6' -and $script:no6) { continue }
        $flag=if ($component -eq 'ms_tcpip') { $script:ipv4 } else { $script:ipv6 }
        [pscustomobject]@{Name=$script:aliasNow;InstanceID=$script:guidNow.ToString('B')+'::'+$component;ComponentID=$component;Enabled=$flag}
    }
}
function Set-IPv6Binding($Binding,[bool]$Enabled) {
    if ($Binding.ComponentID -ne 'ms_tcpip6' -or !(Test-Path -LiteralPath (Join-Path $script:folder 'adapter-before.json'))) { throw 'bad binding or missing backup' }
    $script:writes+=@('v6')
    if ($script:breakAt -eq 'v6swap') { $script:guidNow=[guid]::NewGuid() }
    if ($script:breakAt -eq 'v6restart') { $script:indexNow=45 }
    $script:ipv6=$Enabled
}
function Start-Sleep {}
function Invoke-AdapterNetsh { if ($script:metricLines) { return $script:metricLines } throw 'Unplanned native query' }
function Get-NetIPInterface { return $script:live }
function Get-SavedSettings { return $script:savedCopy }
function Test-SavedEntry { return $script:present }
function Set-RepairPersistent([string]$Netsh,[int]$Index,[string]$Mode,[int]$DesiredMetric) {
    if (!(Test-Path -LiteralPath (Join-Path $script:folder 'adapter-before.json'))) { throw 'missing backup' }
    $script:writes+=@('saved')
    if ($script:breakAt -eq 'saved') { throw 'mock saved failure' }
    if ($script:breakAt -eq 'swap') { $script:indexNow=17 }
    if ($script:breakAt -eq 'nochange') { return }
    $script:present=$true
    if ($Mode -eq 'SetMetric') { $script:savedCopy.AutomaticMetric='Disabled'; $script:savedCopy.InterfaceMetric=$DesiredMetric }
    elseif ($Mode -eq 'AutoMetric') {
        $script:savedCopy.AutomaticMetric=$null
        $script:savedCopy.InterfaceMetric=$null
        $script:live.AutomaticMetric='Enabled'
    }
    elseif ($Mode -eq 'Repair') { $script:savedCopy=New-TestSettings 5 'Disabled' }
    else {
        if (!$script:savedCopy) { $script:savedCopy=New-TestSettings }
        $script:savedCopy.Forwarding=if ($Mode -eq 'ForwardOn') { 'Enabled' } else { 'Disabled' }
    }
    if ($script:breakAt -eq 'coupled') { $script:live=New-TestSettings 5 'Disabled' }
}
function Set-RepairActive([int]$Index,[string]$Mode,[int]$DesiredMetric) {
    $script:writes+=@('active')
    if ($script:breakAt -eq 'active') { throw 'mock active failure' }
    if ($script:breakAt -eq 'skip-active') { return }
    if ($Mode -eq 'SetMetric') { $script:live.AutomaticMetric='Disabled'; $script:live.InterfaceMetric=$DesiredMetric }
    elseif ($Mode -eq 'AutoMetric') { $script:live.AutomaticMetric='Enabled' }
    elseif ($Mode -eq 'Repair') { $script:live=New-TestSettings 5 'Disabled' }
    else { $script:live.Forwarding=if ($Mode -eq 'ForwardOn') { 'Enabled' } else { 'Disabled' } }
}
function Reset-Fixture {
    $script:guidNow=$card.InterfaceGuid
    $script:ipv4=$true
    $script:ipv6=$true
    $script:no6=$false
    $script:folder=''
    $script:missing=$false
    $script:writes=@()
    $script:aliasNow=$card.Name
    $script:indexNow=12
    $script:present=$true
    $script:live=New-TestSettings
    $script:savedCopy=New-TestSettings
    $script:breakAt=''
}
function Read-Receipt {
    return (Get-Content -LiteralPath (Join-Path $script:folder 'adapter-result.json') -Raw -Encoding UTF8 | ConvertFrom-Json)
}
Reset-Fixture
$result=Invoke-VerifiedRepair $card 'mock'
$receipt=Read-Receipt
$before=Join-Path $result.BackupDirectory 'adapter-before.json'
Confirm-Test (($writes -join ',') -eq 'saved,active') 'persistent before active'
Confirm-Test ($receipt.Outcome -eq 'COMPLETED' -and $receipt.Verified.Count -eq 2) 'both stores read back'
Confirm-Test ($receipt.BeforeSha256 -eq (Get-FileHash -LiteralPath $before).Hash) 'snapshot digest'
$original=Get-Content -LiteralPath $before -Raw -Encoding utf8 | ConvertFrom-Json
Confirm-Test ($original.ActiveStore.InterfaceMetric -eq 15 -and $original.PersistentStore.InterfaceMetric -eq 15) 'original values'
Confirm-Test ($original.InterfaceGuid -eq $card.InterfaceGuid.ToString('D')) 'snapshot identifies card'
$script:writes=@()
[void](Invoke-VerifiedRepair $card 'mock')
Confirm-Test ($writes.Count -eq 0) 'idempotent repair'
Reset-Fixture
$script:live=New-TestSettings 5 'Disabled'
[void](Invoke-VerifiedRepair $card 'mock')
Confirm-Test (($writes -join ',') -eq 'saved') 'persistent only'
Reset-Fixture
$script:savedCopy=New-TestSettings 5 'Disabled'
[void](Invoke-VerifiedRepair $card 'mock')
Confirm-Test (($writes -join ',') -eq 'active') 'active only'
Reset-Fixture
$script:present=$false; $script:savedCopy=$null
[void](Invoke-VerifiedRepair $card 'mock')
$old=Get-Content -LiteralPath (Join-Path $folder 'adapter-before.json') -Raw -Encoding utf8 | ConvertFrom-Json
Confirm-Test (!$old.PersistentEntryPresent -and $null -eq $old.PersistentStore) 'absent original persistent entry'
Reset-Fixture
$script:savedCopy=$null
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '不一致'
Confirm-Test ($writes.Count -eq 0 -and (Read-Receipt).Outcome -eq 'ABORTED') 'contradiction logged without writing'
Reset-Fixture
$script:live.AutomaticMetric=$null
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '不完整'
Confirm-Test ($writes.Count -eq 0) 'invalid snapshot rejected'
Reset-Fixture
$script:missing=$true
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '网卡已变化'
Reset-Fixture
$script:aliasNow='同名的替换设备'
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '网卡已变化'
Reset-Fixture
$script:savedCopy=@((New-TestSettings),(New-TestSettings))
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '多条同名'
foreach($stage in 'saved','swap','nochange','active','skip-active') {
    Reset-Fixture
    $script:breakAt=$stage
    Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '核实|未确认'
    $r=Read-Receipt
    if ($stage -in 'active','skip-active') {
        Confirm-Test ($r.Outcome -eq 'PARTIAL' -and $r.Verified.Count -eq 1) 'partial receipt'
    } else {
        Confirm-Test ($r.Outcome -eq 'UNCONFIRMED' -and ($writes -join ',') -eq 'saved') 'unverified persistent blocks active'
    }
}
Reset-Fixture
$script:breakAt='coupled'
[void](Invoke-VerifiedRepair $card 'mock')
Confirm-Test (($writes -join ',') -eq 'saved') 'do not repeat implicit change'
Reset-Fixture
& {
    function Write-RepairRecord { throw 'mock write denied' }
    Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } 'mock write denied'
    Confirm-Test ($script:writes.Count -eq 0) 'backup write failure stops mutation'
}

Reset-Fixture
$script:live.InterfaceMetric=23
$script:savedCopy.InterfaceMetric=42
$script:savedCopy.Forwarding=$null
[void](Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric 17)
Confirm-Test ($live.InterfaceMetric -eq 17 -and $savedCopy.InterfaceMetric -eq 17 -and $live.AutomaticMetric -eq 'Disabled') 'independent priority set in both stores'
Confirm-Test ($live.Forwarding -eq 'Enabled' -and $null -eq $savedCopy.Forwarding -and $ipv6) 'custom priority preserves forwarding and binding'
Confirm-Test ((Read-Receipt).RequestedMetric -eq 17 -and $writes.Count -eq 2) 'manual priority receipt'
$before=Get-Content -LiteralPath (Join-Path $folder 'adapter-before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Confirm-Test ($before.ActiveStore.InterfaceMetric -eq 23 -and $before.PersistentStore.InterfaceMetric -eq 42) 'prior distinct metric values retained'
$script:writes=@()
[void](Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric 17)
Confirm-Test (!$writes.Count) 'manual priority idempotent'
[void](Invoke-VerifiedRepair $card 'mock' AutoMetric)
Confirm-Test ($live.AutomaticMetric -eq 'Enabled' -and $null -eq $savedCopy.AutomaticMetric -and $null -eq $savedCopy.InterfaceMetric) 'automatic accepts inherited persistent settings'
Confirm-Test ($writes.Count -eq 1 -and (Read-Receipt).Verified.Count -eq 2 -and $live.Forwarding -eq 'Enabled') 'automatic dual-store change verified without mutating forwarding'
$script:writes=@()
[void](Invoke-VerifiedRepair $card 'mock' AutoMetric)
Confirm-Test (!$writes.Count) 'automatic priority idempotent'
$script:live.AutomaticMetric='Disabled'
[void](Invoke-VerifiedRepair $card 'mock' AutoMetric)
Confirm-Test (($writes -join ',') -eq 'active' -and $live.AutomaticMetric -eq 'Enabled') 'automatic only live change needed'
Reset-Fixture
foreach($badMetric in 0,-1,10000) { Confirm-Throws { Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric $badMetric } '至 9999' }
Confirm-Test (!$writes.Count) 'invalid number cannot reach a write'
foreach ($boundary in 1,9999) {
    [void](Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric $boundary)
    Confirm-Test ($live.InterfaceMetric -eq $boundary -and $savedCopy.InterfaceMetric -eq $boundary) 'accepted priority boundary'
}
Reset-Fixture
$script:breakAt='nochange'
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric 88 } '持久配置未通过'
Confirm-Test (($writes -join ',') -eq 'saved') 'failure precedes active priority change'

# Reinstallation can leave an existing row with inherited values, or no row at all.
Reset-Fixture
$script:savedCopy.Forwarding=$null
$script:savedCopy.InterfaceMetric=$null
$script:savedCopy.AutomaticMetric=$null
$script:live.InterfaceMetric=$null
[void](Invoke-VerifiedRepair $card 'mock')
$before=Get-Content -LiteralPath (Join-Path $folder 'adapter-before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Confirm-Test ($before.FormatVersion -eq 2 -and $before.PersistentEntryPresent -and $null -eq $before.PersistentStore.Forwarding) 'inherited forwarding preserved'
Confirm-Test ($null -eq $before.PersistentStore.AutomaticMetric -and $null -eq $before.PersistentStore.InterfaceMetric) 'inherited metric preserved'
Confirm-Test ($null -eq $before.ActiveStore.InterfaceMetric -and $writes.Count -eq 2) 'tunnel adapter with omitted metric repaired'
$oldFolder=$folder
[IO.File]::WriteAllText((Join-Path $oldFolder 'adapter-before.json'),'broken old snapshot')
Reset-Fixture
$card.InterfaceGuid=[guid]::NewGuid()
$script:guidNow=$card.InterfaceGuid
$script:live.Forwarding='Disabled'
$script:savedCopy.Forwarding='Disabled'
$script:savedCopy.InterfaceMetric=31
$script:live.AutomaticMetric=$null
[void](Invoke-VerifiedRepair $card 'mock' ForwardOn)
$before=Get-Content -LiteralPath (Join-Path $folder 'adapter-before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Confirm-Test ($folder -ne $oldFolder -and $before.InterfaceGuid -eq $card.InterfaceGuid.ToString('D')) 'fresh replacement GUID ignores broken old snapshot'
Confirm-Test ($live.Forwarding -eq 'Enabled' -and $savedCopy.Forwarding -eq 'Enabled') 'enable both stores'
Confirm-Test ($live.InterfaceMetric -eq 15 -and $null -eq $live.AutomaticMetric -and $savedCopy.InterfaceMetric -eq 31 -and $ipv6) 'forwarding only preserves metrics and IPv6'
[void](Invoke-VerifiedRepair $card 'mock' ForwardOff)
Confirm-Test ($live.Forwarding -eq 'Disabled' -and $savedCopy.Forwarding -eq 'Disabled' -and $live.InterfaceMetric -eq 15 -and $savedCopy.InterfaceMetric -eq 31) 'forwarding off is not repair'
$script:writes=@()
[void](Invoke-VerifiedRepair $card 'mock' ForwardOff)
Confirm-Test (!$writes.Count) 'idempotent switch'
Reset-Fixture
$script:savedCopy.InterfaceMetric=$null
$script:savedCopy.AutomaticMetric=$null
$script:savedCopy.Forwarding=$null
[void](Invoke-VerifiedRepair $card 'mock' Backup)
Confirm-Test (!$writes.Count -and (Read-Receipt).Action -eq 'Backup') 'manual backup without writes'
$before=Get-Content -LiteralPath (Join-Path $folder 'adapter-before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Confirm-Test ($before.IPv6Binding -and $before.IPv4Binding -and $before.IPv4Captured) 'manual backup includes both protocols'
Reset-Fixture
$script:ipv4=$false
$script:live=$null
$script:savedCopy=$null
$script:breakAt='v6restart'
[void](Invoke-VerifiedRepair $card 'mock' LockIPv6)
$before=Get-Content -LiteralPath (Join-Path $folder 'adapter-before.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Confirm-Test (!$ipv6 -and ($writes -join ',') -eq 'v6' -and $before.IPv6Binding -and !$before.IPv4Captured) 'IPv6 lock does not require IPv4'
Confirm-Test ($indexNow -eq 45 -and (Read-Receipt).Verified[0] -eq 'IPv6Binding') 'rebind same GUID with changed index'
Reset-Fixture
$script:ipv6=$false
$script:savedCopy=@((New-TestSettings),(New-TestSettings))
[void](Invoke-VerifiedRepair $card 'mock' EnableIPv6)
Confirm-Test ($ipv6 -and $writes.Count -eq 1 -and $live.InterfaceMetric -eq 15) 'IPv6 can be restored with unusable IPv4 data'
[void](Invoke-VerifiedRepair $card 'mock' EnableIPv6)
Confirm-Test ($writes.Count -eq 1) 'IPv6 already enabled'
Reset-Fixture
$script:breakAt='v6swap'
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' LockIPv6 } '未能在原网卡'
Confirm-Test ((Read-Receipt).Outcome -eq 'UNCONFIRMED' -and $writes.Count -eq 1) 'never rebind a replacement card'
Reset-Fixture
$script:no6=$true
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' LockIPv6 } '未提供'
Confirm-Test (!$writes.Count -and (Read-Receipt).Error -match '未提供') 'unsupported binding leaves diagnostic'
[void](Invoke-VerifiedRepair $card 'mock' ForwardOff)
Confirm-Test ($live.Forwarding -eq 'Disabled') 'IPv4 works without IPv6'
Reset-Fixture
$script:savedCopy | Add-Member NoteProperty InterfaceIndex 99
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '不一致'
Confirm-Test (!$writes.Count -and (Read-Receipt).Stage -eq '读取当前配置') 'old alias different index rejected'
$script:present=$false
[void](Invoke-VerifiedRepair $card 'mock')
Confirm-Test ($writes.Count -eq 2 -and $live.InterfaceMetric -eq 5) 'stale same-name row does not block a new adapter with no native record'
Reset-Fixture
$ghost=New-TestSettings
$ghost | Add-Member NoteProperty InterfaceIndex 98
$liveRow=New-TestSettings
$liveRow | Add-Member NoteProperty InterfaceIndex 12
$script:savedCopy=@($ghost,$liveRow)
[void](Invoke-VerifiedRepair $card 'mock')
Confirm-Test ($writes.Count -eq 2) 'ghost row cannot hide the matching current row'
Reset-Fixture
$script:guidNow=[guid]::NewGuid()
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '网卡已变化'
Confirm-Test (!$writes.Count) 'same name same index different GUID blocked'
Reset-Fixture
$script:savedCopy.Forwarding='UnknownValue'
Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '无法识别'
Confirm-Test (!$writes.Count) 'invalid values are not default values'
Reset-Fixture
foreach ($mode in 'Repair','Backup','ForwardOn','ForwardOff','LockIPv6','EnableIPv6') {
    [void](Invoke-VerifiedRepair $card 'mock' $mode -PlanOnly)
    Confirm-Test (!$folder -and !$writes.Count) "preview has no side effects for $mode"
}
Reset-Fixture
& {
    function Get-RepairDigest { return [guid]::NewGuid().ToString() }
    Confirm-Throws { Invoke-VerifiedRepair $card 'mock' } '无法验证'
    Confirm-Test ($script:writes.Count -eq 0) 'corrupt new backup blocks all writes'
}
# 1.4.4: read a missing manual value only from an unambiguous per-interface answer.
Reset-Fixture
$script:live.AutomaticMetric='Disabled'
$script:live.InterfaceMetric=$null
$script:savedCopy.AutomaticMetric=$null; $script:savedCopy.InterfaceMetric=$null
$script:metricLines=@('Metric   : 0','Use Automatic Metric   : disabled')
[void](Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric 8)
$zeroFolder=$folder
$before=[IO.File]::ReadAllText((Join-Path $folder 'adapter-before.json')) | ConvertFrom-Json
Confirm-Test ($null -ne $before.ActiveStore.InterfaceMetric -and $before.ActiveStore.InterfaceMetric -eq 0 -and $before.ActiveStore.MetricSource -eq 'netsh') 'native zero backup survives JSON'
& {
    $id='20261219-130405-aabbccdd'
    $source=Join-Path $testsRoot ('logs\adapter-repairs\'+$id)
    [void][IO.Directory]::CreateDirectory($source)
    foreach ($item in 'adapter-before.json','adapter-result.json') { [IO.File]::Copy((Join-Path $zeroFolder $item),(Join-Path $source $item)) }
    $originalPlan=(Get-Command Read-MetricPlan).ScriptBlock
    function Read-MetricPlan($Adapter,$Reference) { & $originalPlan $Adapter $Reference $testsRoot }
    $plan=Read-MetricPlan $card $id
    $choices=@(Get-MetricChoices $card $testsRoot)
    Confirm-Test (@($choices | Where-Object { $_ -eq ($id+'@'+$plan.Digest+'    活动 手动 0    持久 继承默认值') }).Count -eq 1) 'preview includes native zero and digest'
    Confirm-Test (@(Get-MetricChoices ([pscustomobject]@{InterfaceGuid=[guid]::NewGuid()}) $testsRoot).Count -eq 0) 'preview excludes other adapters'
    Confirm-Test ($plan.Active.Value -eq 0 -and $plan.Saved.Mode -eq 'AutoMetric' -and $plan.Saved.Inherited) 'restore plan distinguishes current and saved settings'
    Confirm-Throws { Read-MetricPlan $card ($id+'@'+('0'*64)) } '变化'
    Confirm-Throws { Read-MetricPlan ([pscustomobject]@{InterfaceGuid=[guid]::NewGuid()}) $id } 'GUID'
    Confirm-Throws { Read-MetricPlan $card '..\..\bad' } '备份目录'
    $script:writes=@()
    [void](Invoke-VerifiedRepair $card 'mock' RestoreMetric -Reference ($id+'@'+$plan.Digest))
    Confirm-Test ($live.InterfaceMetric -eq 0 -and $null -ne $live.InterfaceMetric -and $live.AutomaticMetric -eq 'Disabled' -and $null -eq $savedCopy.InterfaceMetric) 'restore original manual zero and automatic persistent'
    Confirm-Test ($writes.Count -eq 2 -and (Read-Receipt).Outcome -eq 'COMPLETED') 'restore verified and reversible'
    $explicit=Get-OriginalMetric ([pscustomobject]@{AutomaticMetric='Enabled'}) -Persistent
    Confirm-Test (!(Test-MetricRestore $savedCopy $explicit)) 'inherited state does not silently pass as explicit'
    Confirm-Test ((Get-OriginalMetric $null -Persistent).Inherited) 'absent row is inherited'
    Confirm-Test (!(Test-MetricRestore ([pscustomobject]@{AutomaticMetric='Enabled'}) (Get-OriginalMetric $null -Persistent))) 'distinguish inherited from explicit'
    Confirm-Throws { Get-OriginalMetric ([pscustomobject]@{AutomaticMetric='Disabled';InterfaceMetric=$null}) } '不能推断'
    [IO.File]::AppendAllText((Join-Path $source 'adapter-before.json'),' ')
    Confirm-Throws { Read-MetricPlan $card $id } '变化'
    Confirm-Test (@(Get-MetricChoices $card $testsRoot | Where-Object { $_.StartsWith($id) }).Count -eq 0) 'damaged backup excluded from preview'

    # A v1.2.0 pair has no Action and no IPv4Captured marker. Use its own
    # format contract and check for incomplete, downgraded and mixed pairs.
    $legacyId='20261219-130405-11223344'
    $legacyDir=Join-Path $testsRoot ('logs\adapter-repairs\'+$legacyId)
    [void][IO.Directory]::CreateDirectory($legacyDir)
    $legacyBefore=Join-Path $legacyDir 'adapter-before.json'
    $legacyReceipt=Join-Path $legacyDir 'adapter-result.json'
    function Save-LegacyFixture([string]$Case) {
        $snapshot=[ordered]@{
            FormatVersion=1;CapturedUtc='2026-12-19T13:04:05Z';Name='旧名称';InterfaceIndex=31;InterfaceGuid=$card.InterfaceGuid.ToString('D')
            ActiveStore=@{AutomaticMetric='Disabled';Forwarding='Enabled';InterfaceMetric=9}
            PersistentEntryPresent=$true
            PersistentStore=@{AutomaticMetric='Disabled';Forwarding='Disabled';InterfaceMetric=11}
        }
        $receipt=[ordered]@{
            FormatVersion=1;InterfaceGuid=$snapshot.InterfaceGuid;FinishedUtc='2026-12-19T13:04:06Z'
            Attempted=@('ActiveStore');Verified=@('ActiveStore');Stage='最终核对';Outcome='COMPLETED'
        }
        switch ($Case) {
            'wrong version' { $receipt.FormatVersion=2 }
            'missing'       { $snapshot.ActiveStore.InterfaceMetric=$null }
            'no saved'      { $snapshot.Remove('PersistentStore');$snapshot.PersistentEntryPresent=$false }
            'mixed'         { $snapshot.IPv4Captured=$true }
            'wrong guid'    { $receipt.InterfaceGuid=[guid]::NewGuid().ToString('D') }
            'string'        { $snapshot.FormatVersion=$receipt.FormatVersion='1' }
            'lost flag'     { $snapshot.PersistentStore.Remove('AutomaticMetric') }
            'partial'       { $snapshot.PersistentStore.Remove('Forwarding') }
            'no action'     { $snapshot.FormatVersion=$receipt.FormatVersion=2;$snapshot.IPv4Captured=$true }
        }
        [IO.File]::WriteAllText($legacyBefore,($snapshot|ConvertTo-Json -Depth 6))
        $receipt.BeforeSha256=Get-RepairDigest $legacyBefore
        [IO.File]::WriteAllText($legacyReceipt,($receipt|ConvertTo-Json -Depth 6))
        $receipt.BeforeSha256
    }
    Reset-Fixture
    $legacyHash=Save-LegacyFixture 'valid'
    $token=$legacyId+'@'+$legacyHash
    $restored=Read-MetricPlan $card $token
    Confirm-Test ($restored.Active.Value -eq 9 -and $restored.Saved.Value -eq 11) 'v1 paired numeric snapshots'
    Confirm-Test (@(Get-MetricChoices $card $testsRoot | Where-Object { $_.StartsWith($token) }).Count -eq 1) 'v1 selectable from the same GUID after a rename'
    [void](Invoke-VerifiedRepair $card 'mock' RestoreMetric -Reference $token)
    Confirm-Test ($live.InterfaceMetric -eq 9 -and $savedCopy.InterfaceMetric -eq 11 -and (Read-Receipt).Outcome -eq 'COMPLETED') 'v1 two-store restore'
    Confirm-Test ($live.Forwarding -eq 'Enabled' -and $savedCopy.Forwarding -eq 'Enabled' -and $ipv6) 'metric restore leaves forwarding and IPv6 alone'
    Confirm-Test ($legacyHash -ceq (Get-RepairDigest $legacyBefore) -and (Read-Receipt).RestoredFrom.Digest -ceq $legacyHash) 'record provenance without changing source'
    foreach ($case in 'wrong version','missing','no saved','mixed','wrong guid','string','lost flag','partial','no action') {
        $hash=Save-LegacyFixture $case
        Confirm-Throws { Read-MetricPlan $card ($legacyId+'@'+$hash) } '备份'
    }
}
foreach ($text in @('接口跃点数 : 9','介面計量：9','Interface Metric : 9')) {
    $script:metricLines=@($text)
    Confirm-Test ((Read-ManualMetric mock 12 active) -eq 9) 'localized metric'
}
foreach ($store in 'live','savedCopy') {
    foreach ($action in 'Repair','AutoMetric','SetMetric','Backup') {
        Reset-Fixture
        $row=Get-Variable -Name $store -Scope Script -ValueOnly
        $row.AutomaticMetric='Disabled'; $row.InterfaceMetric=$null
        $script:metricLines=@('Metric : 0','Metric : 88')
        Confirm-Throws { Invoke-VerifiedRepair $card 'mock' $action -DesiredMetric 9 } '不完整|手动跃点'
        Confirm-Test (!$writes.Count) 'ambiguous manual metric blocks only affected operations'
    }
}
$script:metricLines=@()
[void](Invoke-VerifiedRepair $card 'mock' ForwardOff)
Confirm-Test ($live.Forwarding -eq 'Disabled') 'manual metric omission does not block forwarding'
Reset-Fixture
& {
    $script:live.AutomaticMetric='Disabled'
    $script:readCount=0
    function Get-NetIPInterface {
        if ((++$script:readCount) -gt 1) { $script:live.InterfaceMetric=88 }
        return $script:live
    }
    Confirm-Throws { Invoke-VerifiedRepair $card 'mock' SetMetric -DesiredMetric 9 } '备份后'
    Confirm-Test (!$writes.Count -and $live.InterfaceMetric -eq 88) 'concurrent manual edit after backup stops both stores'
}
Reset-Fixture
& {
    foreach ($field in 'Forwarding','AutomaticMetric') {
        Reset-Fixture
        $script:live.$field=$null
        $script:messages=@()
        Confirm-Throws { Invoke-AdapterBatch @($card.InterfaceGuid) Check 'mock' $false | ForEach-Object { $script:messages+=$_ } } '1 张网卡未完成'
        Confirm-Test (($script:messages -join ' ') -match '检查成功 0，不适用 0，读取失败 1') "missing active $field is not a successful check"
        Confirm-Throws { Invoke-VerifiedRepair $card 'mock' Backup } '活动配置不完整'
    }
    Reset-Fixture
}
& {
    function Get-AdapterStores { throw '超时' }
    $script:messages=@()
    Confirm-Throws { Invoke-AdapterBatch @($card.InterfaceGuid) Check 'mock' $false | ForEach-Object { $script:messages+=$_ } } '1 张网卡未完成'
    Confirm-Test (($script:messages -join ' ') -match '检查成功 0，不适用 0，读取失败 1') 'real read failure counted'
}
& {
    function Get-IPBindings {}
    function Get-AdapterStores { Write-Error -ErrorId CmdletizationQuery_NotFound_Test -Message 'missing' -ErrorAction Stop }
    $result=Invoke-AdapterBatch @($card.InterfaceGuid) Check 'mock' $false
    Confirm-Test (($result -join ' ') -match '检查成功 0，不适用 1，读取失败 0') 'unsupported device excluded from successes'
}
& {
    $hostCards=@($card,[pscustomobject]@{InterfaceGuid=[guid]::NewGuid();ifIndex=45;Name='other'})
    function Get-NetIPAddress {}
    function Get-NetRoute {}
    function Get-IPBindings {
        foreach ($a in $hostCards) {
            foreach ($c in 'ms_tcpip','ms_tcpip6') {
                $obj=[pscustomobject]@{ComponentID=$c;Name=$a.Name;Enabled=$true;InstanceID=$a.InterfaceGuid.ToString('B')+'::'+$c}
                $obj
                if ($a.ifIndex -eq 45 -and $c -eq 'ms_tcpip') { $obj }
            }
        }
    }
    function Get-V4Interfaces($Store) {
        if ($Store -eq 'PersistentStore' -and $script:failRead) { throw 'persistent denied' }
        foreach ($a in $hostCards) {
            [pscustomobject]@{InterfaceAlias=$a.Name;InterfaceIndex=$a.ifIndex;Forwarding='Enabled';AutomaticMetric='Enabled';InterfaceMetric=9}
        }
    }
    function Get-NetIPInterface { throw 'per-device query unavailable' }
    foreach ($script:failRead in $false,$true) {
        $items=@(Get-Inventory $hostCards -AsObjects)
        Confirm-Test ($items.Count -eq 2 -and @($items|Where-Object IPv6Binding -eq 'Enabled').Count -eq 2) 'IPv6 survives bad IPv4 lookup and duplicate binding'
        Confirm-Test (@($items|Where-Object HasIPv4).Count -eq [int](!$script:failRead)) 'affected adapters isolated'
    }
    $state=Read-AdapterState $hostCards[1] 'mock' LockIPv6
    Confirm-Test $state.IPv6Enabled 'IPv6 can be queried even on card with duplicate IPv4 bindings'
}
Reset-Fixture
& {
    function Get-IPBindings { throw 'another binding unavailable' }
    function Get-NetAdapterBinding {
        [CmdletBinding()]param([string]$Name,[switch]$IncludeHidden,[switch]$AllBindings)
        if ($Name -cne [Management.Automation.WildcardPattern]::Escape($card.Name)) { throw 'wrong adapter' }
        foreach ($component in 'ms_tcpip','ms_tcpip6') {
            [pscustomobject]@{ ComponentID=$component;Name=$card.Name;Enabled=$true;InstanceID=$card.InterfaceGuid.ToString('B')+'::'+$component }
        }
    }
    function Get-SavedSettings { throw 'another store unavailable' }
    function Get-NetIPInterface {
        [CmdletBinding()]param($InterfaceIndex,$AddressFamily,$PolicyStore)
        if ($InterfaceIndex -ne $card.ifIndex) { throw 'wrong index' }
        if ($PolicyStore -eq 'PersistentStore') { return $script:savedCopy }
        return $script:live
    }
    $local=Read-AdapterState $card mock Check
    Confirm-Test ($local.IPv6Enabled -and !$local.ReadErrors.Count -and $local.SavedExists -and $local.Saved.InterfaceMetric -eq $savedCopy.InterfaceMetric) 'bulk failure falls back to the same adapter for both stores'
    [void](Invoke-VerifiedRepair $card mock ForwardOff)
    Confirm-Test ($script:live.Forwarding -eq 'Disabled' -and $script:savedCopy.Forwarding -eq 'Disabled') 'targeted fallback also works at commit'
}
Reset-Fixture
# One read-only batch may share discovery, but never write-time identity checks.
& {
    $script:bindReads=0
    $other=[pscustomobject]@{Name='模拟网卡二';InterfaceGuid=[guid]::NewGuid();ifIndex=21}
    $script:cardReads=0
    $script:replaceAtEnd=$false
    function Get-PresentAdapters {
        $script:cardReads++
        $card
        if ($script:replaceAtEnd -and $script:cardReads -eq 2) {
            [pscustomobject]@{Name=$other.Name;InterfaceGuid=[guid]::NewGuid();ifIndex=$other.ifIndex}
        } else { $other }
    }
    function Get-IPBindings {
        $script:bindReads++
        foreach ($device in @($card,$other)) {
            [pscustomobject]@{ComponentID='ms_tcpip6';InstanceID=$device.InterfaceGuid.ToString('B')+'::ms_tcpip6';Name=$device.Name;Enabled=($device.ifIndex -eq 12)}
        }
    }
    function Get-AdapterStores { Write-Error -ErrorId CmdletizationQuery_NotFound_Test -Message 'missing' -ErrorAction Stop }
    $output=Invoke-AdapterBatch @($card.InterfaceGuid,$other.InterfaceGuid) Check mock $false
    Confirm-Test ($script:bindReads -eq 1 -and $output[-1] -match '检查成功 2') 'one binding read per check'
    Confirm-Test (($output -join ' ') -match 'IPv6 绑定    已开启.+IPv6 绑定    已关闭') 'per-device values stay isolated'
    Confirm-Test ($script:cardReads -eq 2) 'one fresh identity comparison for all results'
    $script:replaceAtEnd=$true
    $script:cardReads=0
    $script:messages=@()
    Confirm-Throws { Invoke-AdapterBatch @($card.InterfaceGuid,$other.InterfaceGuid) Check mock $false | ForEach-Object { $script:messages+=$_ } } '1 张网卡未完成'
    Confirm-Test ($messages[-1] -match '检查成功 1，不适用 0，读取失败 1' -and ($messages -join ' ') -match '网卡已变化') 'replaced GUID never accepted by final identity comparison'
    $script:replaceAtEnd=$false
    function Get-IPBindings { throw 'driver busy' }
    function Get-DeviceBindings($Adapter,[switch]$TargetOnly) {
        if (!$TargetOnly -or $Adapter.ifIndex -eq 21) { throw 'binding provider error' }
        [pscustomobject]@{ComponentID='ms_tcpip6';Name=$Adapter.Name;Enabled=$true}
    }
    $script:messages=@()
    Confirm-Throws { Invoke-AdapterBatch @($card.InterfaceGuid,$other.InterfaceGuid) Check mock $false | ForEach-Object { $script:messages+=$_ } } '1 张网卡未完成'
    Confirm-Test ($messages[-1] -match '检查成功 1，不适用 0，读取失败 1') 'per-device fallback retains failed count'
}
# No real network cmdlet may be reached by the protocol-edit suite.
& {
    function Reset-Protocol {
        Reset-Fixture
        $script:dns=@{IPv4='192.0.2.53';IPv6='2001:db8::53'}
        $script:static=@{IPv4='';IPv6='2001:db8::53'}
        $script:mtu=@{IPv4=1500;IPv6=1280}
        $script:stored=@{IPv4=$null;IPv6=1280}
        $script:v6forward='Disabled'
        $script:v6metric=25
        $script:v6automatic='Enabled'
        $script:metricLines=@()
        $script:reads=0
    }
    function Get-NetIPInterface {
        [CmdletBinding()]param($InterfaceIndex,$AddressFamily,$PolicyStore)
        if ($AddressFamily -notin 'IPv4','IPv6') { throw 'wrong family' }
        if ($PolicyStore -eq 'ActiveStore') {
            if ($InterfaceIndex -ne 12) { throw 'wrong interface' }
            if ($script:breakAt -eq 'concurrent' -and (++$script:reads) -eq 2) { $script:mtu[$AddressFamily]=1400 }
            $value=$script:mtu[$AddressFamily]
        } else { $value=$script:stored[$AddressFamily] }
        [pscustomobject]@{InterfaceIndex=12;InterfaceAlias=$card.Name;NlMtu=$value
            Forwarding=$script:v6forward;AutomaticMetric=$script:v6automatic;InterfaceMetric=$script:v6metric}
    }
    function Get-DnsClientServerAddress {
        [CmdletBinding()]param($InterfaceIndex,$AddressFamily)
        $af=if ($AddressFamily -eq 'IPv4') { 2 } else { 23 }
        if ($breakAt -eq 'family') { $af=0 }
        [pscustomobject]@{InterfaceIndex=$InterfaceIndex;InterfaceAlias=$card.Name;AddressFamily=$af;ServerAddresses=$dns[$AddressFamily].Split(',')}
    }
    function Get-StaticDns($Adapter,$Family) { return $script:static[$Family] }
    function Set-NetIPInterface {
        [CmdletBinding()]param([int]$InterfaceIndex,[string]$AddressFamily,[uint32]$NlMtuBytes,[uint32]$InterfaceMetric,[string]$AutomaticMetric,[string]$Forwarding)
        if ($InterfaceIndex -ne 12 -or !(Test-Path -LiteralPath (Join-Path $script:folder 'adapter-before.json'))) { throw 'target or backup missing' }
        $script:writes+=$AddressFamily
        if ($script:breakAt -eq 'write') { throw 'provider rejected' }
        if ($Forwarding) { $script:v6forward=$Forwarding; return }
        if ($AutomaticMetric) { $script:v6automatic=$AutomaticMetric; $script:v6metric=25; return }
        if ($InterfaceMetric) { $script:v6automatic='Disabled'; $script:v6metric=$InterfaceMetric; return }
        if (!$NlMtuBytes) { throw 'missing parameter' }
        $script:mtu[$AddressFamily]=$NlMtuBytes
        if ($script:breakAt -ne 'saved') { $script:stored[$AddressFamily]=$NlMtuBytes }
        if ($script:breakAt -eq 'swap') { $script:guidNow=[guid]::NewGuid() }
    }
    function Set-DnsClientServerAddress {
        [CmdletBinding()]param($InputObject,[string[]]$ServerAddresses,[switch]$ResetServerAddresses)
        if ($InputObject.InterfaceIndex -ne 12 -or !(Test-Path -LiteralPath (Join-Path $script:folder 'adapter-before.json'))) { throw 'target or backup missing' }
        $family=if ($InputObject.AddressFamily -eq 2) { 'IPv4' } elseif ($InputObject.AddressFamily -eq 23) { 'IPv6' } else { throw 'wrong family' }
        $script:writes+=$family
        if ($script:breakAt -eq 'ignored') { return }
        if ($ResetServerAddresses) { $script:static[$family]='' }
        else { $script:static[$family]=$script:dns[$family]=$ServerAddresses -join ',' }
    }
    function Request($key,$value) {
        $info=(Read-ProtocolOption $card $key).Data
        return $key+'|'+$info.Stamp+'|'+$value
    }
    Reset-Protocol
    $rows=@((Get-ProtocolOptions $card | ConvertFrom-Json))
    Confirm-Test ($rows.Count -eq 6 -and $rows[4].Current -ceq 'auto' -and $rows[5].Current -ceq 'Disabled' -and $rows[0].Stored -eq 'auto' -and $rows[1].Stored -eq 'default' -and $rows[2].Stored -eq '2001:db8::53' -and $rows[3].Stored -eq '1280') 'preview keeps source and persistent settings separate'
    foreach ($invalid in 'Dns4|0.0.0.0','Dns4|192.0.2.1,192.0.2.1','Dns4|1.1.1.1,','Dns4|::1','Dns4|127.1','Dns4|224.0.0.1','Dns6|192.0.2.1','Dns6|::','Dns6|ff02::1','Mtu4|575','Mtu6|1279','Mtu4|65536','Mtu6|+1500','Mtu6|1500;','Metric6|0','Metric6|10000','Forward6|auto','Forward6|1') {
        $parts=$invalid.Split('|')
        $expected=switch -Wildcard ($parts[0]) { 'Dns*' { 'DNS' } 'Mtu*' { 'MTU' } 'Metric6' { 'IPv6 跃点' } 'Forward6' { 'IPv6 转发' } }
        Confirm-Throws { Convert-ProtocolValue $parts[0] $parts[1] } $expected
    }
    foreach ($pair in 'Mtu4|576','Mtu6|65535','Dns4|192.0.2.11,192.0.2.12','Dns6|auto','Dns6|2001:db8::2','Forward6|Enabled','Metric6|13') {
        Reset-Protocol
        $key,$value=$pair.Split('|')
        $req=Request $key $value
        [void](Invoke-ProtocolChange $card $req $true)
        Confirm-Test (!$script:writes.Count -and !$script:folder) "preview only $pair"
        [void](Invoke-ProtocolChange $card $req $false)
        $receipt=Read-Receipt
        $path=Join-Path $script:folder 'adapter-before.json'
        $old=(Get-Content -LiteralPath $path -Raw -Encoding utf8|ConvertFrom-Json)
        Confirm-Test ($receipt.Outcome -eq 'COMPLETED' -and $receipt.ReadBack.Stored -ceq $value -and $receipt.BeforeSha256 -eq (Get-FileHash -LiteralPath $path).Hash) "verified readback and digest $pair"
        Confirm-Test ($script:writes.Count -eq 1 -and $writes[0] -eq ('IPv'+$key[-1]) -and $req.Contains($old.Original.Stamp)) "exact family and original data $pair"
        Confirm-Throws { Invoke-ProtocolChange $card $req $false } '原值已改变'
        [void](Invoke-ProtocolChange $card (Request $key $value) $false)
        Confirm-Test ($script:writes.Count -eq 1) "no repeat on stale or redundant input $pair"
    }
    Reset-Protocol
    $script:v6automatic='Disabled'
    $script:v6metric=$null
    Confirm-Throws { Read-ProtocolOption $card Metric6 } '手动跃点未核实'
    $script:metricLines=@('Interface Index : 12','Interface Metric : 0')
    $manual=(Read-ProtocolOption $card Metric6).Data
    Confirm-Test ($manual.Current -ceq '0' -and $manual.Stored -ceq '0') 'verified v6 zero is not inherited'
    $script:metricLines=@('Interface Index : 22','Interface Metric : 0')
    Confirm-Throws { Read-ProtocolOption $card Metric6 } '手动跃点未核实'
    $script:v6metric=13
    [void](Invoke-ProtocolChange $card (Request Metric6 auto) $false)
    Confirm-Test ($script:v6automatic -ceq 'Enabled' -and $script:v6forward -ceq 'Disabled' -and $script:mtu.IPv6 -eq 1280) 'IPv6 automatic preserves forwarding and MTU'
    $script:v6forward='Enabled'
    [void](Invoke-ProtocolChange $card (Request Forward6 Disabled) $false)
    Confirm-Test ($script:v6forward -ceq 'Disabled' -and $script:v6automatic -ceq 'Enabled') 'IPv6 forwarding independent'
    Confirm-Test (Test-ProtocolValue @{Key='Metric6';Stored='default';Current='auto'} 'auto') 'inherited v6 automatic supported'
    Confirm-Test (!(Test-ProtocolValue @{Key='Metric6';Stored='default';Current='5'} 'auto')) 'manual v6 active metric never treated as automatic'
    foreach ($break in 'saved','write','swap','concurrent','ignored') {
        Reset-Protocol
        $req=if ($break -eq 'ignored') { Request Dns4 '192.0.2.2' } else { Request Mtu4 '1450' }
        $script:breakAt=$break
        Confirm-Throws { Invoke-ProtocolChange $card $req $false } '未核实|未执行写入'
        if ($break -eq 'concurrent') { Confirm-Test (!(Read-Receipt).Error.Contains('未核实') -and (Read-Receipt).Outcome -eq 'ABORTED' -and !$writes.Count) 'concurrent setting preserved' }
        else { Confirm-Test ((Read-Receipt).Outcome -eq 'UNCONFIRMED' -and $writes.Count -eq 1) "fail closed after $break" }
    }
    Reset-Protocol
    $script:breakAt='family'
    $rows=@((Get-ProtocolOptions $card | ConvertFrom-Json))
    Confirm-Test ($rows[0].Error -and $rows[2].Error -and $rows[1].Stamp -and $rows[3].Stamp) 'DNS mismatch isolated from MTU'
    Reset-Protocol
    $script:static.IPv4='192.0.2.101'
    Confirm-Throws { Read-ProtocolOption $card Dns4 } '不一致'
    Reset-Protocol
    $req=Request Mtu6 1500
    function Get-RepairDigest { return [guid]::NewGuid().ToString() }
    Confirm-Throws { Invoke-ProtocolChange $card $req $false } '备份核对失败'
    Confirm-Test ($writes.Count -eq 0 -and (Read-Receipt).Outcome -eq 'ABORTED') 'no write without verified backup'
}
Reset-Fixture
$missingId=[guid]::NewGuid()
Confirm-Throws { Invoke-AdapterBatch @($missingId,$card.InterfaceGuid) ForwardOff 'mock' $false } '1 张网卡未完成'
Confirm-Test ($writes.Count -eq 2 -and $live.Forwarding -eq 'Disabled') 'one missing adapter does not stop remaining cards'
Reset-Fixture
$script:partialRows=@()
Confirm-Throws { Invoke-AdapterBatch @($missingId,$card.InterfaceGuid) Repair 'mock' $false | ForEach-Object { $script:partialRows+=$_ } } '1 张网卡未完成'
Confirm-Test ($script:partialRows[-1] -ceq ('[已核实网卡] '+$card.InterfaceGuid.ToString('D'))) 'partial watch reports only verified IDs'
& {
    $AdapterGuid=$null
    $AdapterGuids=$null
    $DefaultRealtek=$false
    $AllAdapters=$false
    Confirm-Throws { Get-TargetIds @($card) } '明确指定'
    $AdapterGuid='*'
    Confirm-Throws { Get-TargetIds @($card) } '无效'
    $AdapterGuid=$card.InterfaceGuid.ToString('D')
    $AllAdapters=$true
    Confirm-Throws { Get-TargetIds @($card) } '明确指定'
    $AdapterGuid=''
    Confirm-Test ((Get-TargetIds @($card)) -eq $card.InterfaceGuid) 'explicit all only'
    $AllAdapters=$false
    $AdapterGuids=($card.InterfaceGuid,$card.InterfaceGuid -join ',')
    Confirm-Throws { Get-TargetIds @($card) } '重复'
    $AdapterGuids=($card.InterfaceGuid,$missingId -join ',')
    Confirm-Test (@(Get-TargetIds @($card)).Count -eq 2) 'exact reviewed list preserved'
}

$script:ProxyVariables=@('HTTP_PROXY','HTTPS_PROXY','ALL_PROXY','FTP_PROXY','SOCKS_PROXY','NO_PROXY')
$script:CurrentSid='SYNTHETIC-IDENTITY'
$script:RunDirectory=$null
$script:messages=@()
function Write-Status([string]$Text) { $script:messages+=@($Text) }
function New-RunFixture([string]$Mode='normal',[bool]$Advanced=$false) {
    $script:RunDirectory=Join-Path $testsRoot ([guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($script:RunDirectory)
    $script:SelectedMode=$Mode
    $script:AdvancedBackupReady=$Advanced
    $script:VerifiedBackup=$null
    $script:LogFile=Join-Path $script:RunDirectory 'reset.log'
    if ($Mode -eq 'deep') { [IO.File]::WriteAllText($script:LogFile,'Mock log for receipt hashing') }
    $script:Steps=New-Object 'System.Collections.Generic.List[object]'
    $script:TraceEvidence=$null
    $script:TraceRequested=$false
    $script:CurrentStep='单元测试'
    $script:StepCommand=$null
    $script:messages=@()
}
function Save-FakeBackups([string]$Skip='') {
    foreach($name in (Get-BackupNames $script:SelectedMode $script:AdvancedBackupReady)) {
        if ($name -eq $Skip) { continue }
        $text=Get-SampleText $name
        if ($name -eq 'proxy-before.json') {
            $scope=@{}
            foreach($key in $script:ProxyVariables) { $scope[$key]=$null }
            $text=@{
                UserSid=$script:CurrentSid; Mode=$script:SelectedMode; WinHttpScopes=New-SampleScopes
                WindowsDefaultUserProxy=@{Flags=1}
                ProxyEnvironment=@{User=$scope;Machine=$scope;Process=$scope}
            } | ConvertTo-Json -Depth 6
        } elseif ($name -eq 'adapters-before.json') {
            $text=@{Adapters=@(@{Name='示例';InterfaceGuid=$card.InterfaceGuid.ToString()})} | ConvertTo-Json -Depth 5
        } elseif ($name -eq 'adapter-ip-before.json') {
            $text=@{Interfaces=@(@{InterfaceIndex=12;InterfaceAlias='Test';AddressFamily='IPv4';Dhcp='Enabled';InterfaceMetric=9});ManualAddresses=@();DefaultAndManagedRoutes=@();Dns=@()} | ConvertTo-Json -Depth 5
        }
        Write-CapturedBackup $name ([pscustomobject]@{Code=0;Text=$text})
    }
}
function Read-Result {
    Get-Content -LiteralPath (Join-Path $script:RunDirectory 'result.json') -Encoding UTF8 -Raw | ConvertFrom-Json
}
foreach($mode in 'normal','deep','adapters') {
    New-RunFixture $mode ($mode -eq 'deep')
    Save-FakeBackups
    Complete-ResetBackup
    $backup=$script:VerifiedBackup
    $expected=if($mode -eq 'deep'){6}else{5}
    Confirm-Test ($backup.Files.Count -eq $expected) "$mode backup count"
    Confirm-Test (Test-BackupIntegrity $RunDirectory $mode $AdvancedBackupReady $backup.Files) "$mode hashes"
    Confirm-Test (Test-Path -LiteralPath (Join-Path $RunDirectory 'backup-manifest.json')) 'published manifest'
    $testFile=Join-Path $RunDirectory 'ipconfig-before.txt'
    $bytes=[IO.File]::ReadAllBytes($testFile)
    $bytes[$bytes.Length-1]=($bytes[$bytes.Length-1] -bxor 1)
    [IO.File]::WriteAllBytes($testFile,$bytes)
    Confirm-Test (!(Test-BackupIntegrity $RunDirectory $mode $AdvancedBackupReady $backup.Files)) 'same-size change detected'
    if($mode -eq 'normal') {
        Save-RunResult
        $report=(Show-RunReport $RunDirectory 6>&1 | Out-String)
        Confirm-Test ($report -match '备份文件已变更') 'last report warns when files differ'
    }
    $backup.Files[0].Name='other.txt'
    Confirm-Test (!(Test-BackupIntegrity $RunDirectory $mode $AdvancedBackupReady $backup.Files)) 'unknown backup name'
}
New-RunFixture
Save-FakeBackups 'ipv4-before.txt'
Confirm-Throws { Complete-ResetBackup } '缺少备份'
Confirm-Test (!$script:VerifiedBackup) 'missing capture stops manifest'
foreach($bad in @('','  ',"Access is denied.`r`n",'拒绝访问。')) {
    Confirm-Throws { Write-CapturedBackup 'ipv4-before.txt' ([pscustomobject]@{Code=0;Text=$bad}) } '备份'
}
Confirm-Throws { Write-CapturedBackup 'ipv4-before.txt' ([pscustomobject]@{Code=5;Text='data'}) } '未成功结束'
foreach($entry in @(
    @('winhttp-advanced-before.txt','Error: 5'),@('winhttp-advanced-before.txt','help only'),
    @('winhttp-advanced-before.txt','{"ProxyIsEnabled":true,"AutoConfigIsEnabled":false,"AutoDetect":false,"PerUserProxySettings":true}'),
    @('ipv4-before.txt','用法: netsh'),@('ipv6-before.txt',("pushd interface ipv6","reset","pushd interface ipv6","popd" -join [Environment]::NewLine)),
    @('ipv4-before.txt',("pushd interface ipv4","reset" -join [Environment]::NewLine)),@('ipconfig-before.txt','Windows IP Configuration'),
    @('adapter-ip-before.json','{"Interfaces":[{}],"Dns":[],"ManualAddresses":[],"DefaultAndManagedRoutes":[]}'))) {
    Confirm-Throws { Assert-BackupContent $entry[0] $entry[1] } '备份'
}
$scopes=New-SampleScopes | ConvertTo-Json -Depth 6 | ConvertFrom-Json
$scopes.Machine.WinHttpSettings.Present=$true
Confirm-Throws { Assert-WinHttpScopes $scopes } '备份'
$scopes.Machine=$null
Confirm-Throws { Assert-WinHttpScopes $scopes } '备份'
& {
    New-RunFixture
    foreach ($case in @(
        @('netsh.exe','winhttp reset autoproxy','已重置代理自动发现服务。',$true),
        @('netsh.exe','winhttp reset autoproxy','The AutoProxy service has been reset.',$true),
        @('netsh.exe','winhttp reset autoproxy','The service was not reset.',$false),
        @('netsh.exe','winhttp reset autoproxy','重置命令用法',$false),
        @('netsh.exe','winsock reset','Winsock was not successfully reset.',$false),
        @('netsh.exe','winsock reset','未能成功重置 Winsock 目录。',$false),
        @('netcfg.exe','-d','Configuration not completed. Restart required.',$false),
        @('ipconfig.exe','/flushdns','Successfully flushed the DNS Resolver Cache.',$true),
        @('ipconfig.exe','/flushdns','已成功刷新 DNS 解析缓存。',$true),
        @('ipconfig.exe','/flushdns','未能成功刷新 DNS 解析缓存。',$false),
        @('ipconfig.exe','/flushdns','DNS not successfully flushed.',$false))) {
        Confirm-Test ((Test-NativeProof $case[0] ($case[1] -split ' ') $case[2]) -eq $case[3]) ('command proof '+$case[1]+' '+$case[2])
    }
    function Invoke-Native { return $script:commandOutput }
    foreach ($sample in @(@('Error: 87',''),@('Successfully reset the Winsock Catalog.','warning'),@('','The parameter is incorrect.'),
        @('发生错误。',''),@('该命令不可用。',''),@('','系统找不到指定的文件。'),@('',''),@('some unrelated text',''))) {
        $script:commandOutput=[pscustomobject]@{Code=0;StdErr=$sample[1];Text=$sample[0]+[Environment]::NewLine+$sample[1]}
        Invoke-Step '重置 Winsock 目录' { Invoke-CheckedNative 'netsh.exe' @('winsock','reset') }
        Confirm-Test ($script:Steps[-1].Status -in 'FAILED','UNVERIFIED') 'non-IPv4 errors never succeed with exit zero'
    }
}
Confirm-Throws { Assert-BackupContent 'proxy-before.json' '{bad data' } '不是有效的 JSON'
Confirm-Throws { Assert-BackupContent 'proxy-before.json' '{"UserSid":"other"}' } '缺少必需'
Confirm-Throws { Assert-BackupContent 'adapters-before.json' '{"Adapters":[]}' } '缺少必需'
Confirm-Throws { Assert-BackupContent 'adapter-ip-before.json' '{"Interfaces":[]}' } '缺少必需'
New-RunFixture 'deep'
$script:TraceRequested=$true
$script:TraceEvidence=[ordered]@{Requested=$true;Status='SAVE_FAILED';Detail='mock'}
$script:Steps.Add([pscustomobject]@{Name='重置 TCP/IP 协议栈';Status='OK'})
Save-RunResult
$r=Read-Result
Confirm-Test ($r.Outcome -eq 'WITH_ERRORS' -and $r.TraceIncomplete -and $r.FailedSteps -eq 0) 'trace failure is not a reset success'
Confirm-Test ((Show-RunReport $RunDirectory 6>&1 | Out-String) -match '跟踪未完整') 'print trace warning'
New-RunFixture 'deep'
$script:TraceRequested=$true
$script:TraceEvidence=[ordered]@{Requested=$true;Status='SAVED'}
$script:Steps.Add([pscustomobject]@{Name='重置 Winsock 目录';Status='OK'})
Save-RunResult
$r=Read-Result
Confirm-Test ($r.Outcome -eq 'COMPLETED' -and !$r.TraceIncomplete -and $r.RestartRecommended) 'complete trace metadata'
Confirm-Test ($r.MainLogSha256 -ceq (Get-BackupDigest $LogFile)) 'deep receipt captures the main log digest'
Confirm-Test ((Show-RunReport $RunDirectory 6>&1|Out-String) -match '缺少 IPv4 步骤记录') 'missing step cannot be verified from trace metadata'
New-RunFixture
Save-RunResult -FatalError 'mock backup failure'
$r=Read-Result
Confirm-Test ($r.Outcome -eq 'ABORTED' -and !$r.Backup -and $r.StoppedAt -eq '单元测试') 'abort receipt'
New-RunFixture
$partial=Get-TcpIpSubsteps ("Resetting Interface, OK!" + [Environment]::NewLine + "Resetting , failed." + [Environment]::NewLine + 'Access is denied.') '正在重置 邻居，失败。拒绝访问。'
Confirm-Test ($partial.Total -eq 3 -and $partial.Failures.Count -eq 2) 'mixed language rows'
Confirm-Test ($partial.Failures[0].Reason -eq 'AccessDenied' -and $partial.Failures[1].Stream -eq 'stderr') 'separate stream positions'
function Invoke-TcpIpTraceWindow([scriptblock]$Action) { & $Action }
function Invoke-TracedNative {
    $text="Resetting Interface, OK!"+[Environment]::NewLine+"Resetting , failed."+[Environment]::NewLine+"Access is denied."
    [pscustomobject]@{Code=0;Text=$text;StdOut=$text;StdErr='';ProcessId=100}
}
function Get-TcpIpAuditEvidence { [ordered]@{Note='fixture';Candidates=@()} }
Invoke-Step 'sample partial' { Invoke-CheckedNative 'fixture.exe' @('read') -TcpIpLogPath 'fake.log' }
Confirm-Test ($script:Steps[0].Status -eq 'PARTIAL') 'exit code 0 does not hide a failed substep'
Save-RunResult
Confirm-Test ((Read-Result).Outcome -eq 'WITH_ERRORS') 'partial result not marked success'
New-RunFixture
[IO.File]::WriteAllText((Join-Path $RunDirectory 'result.json'),'{"Mode":"normal","Steps":[{"Status":"FAILED","Name":"sample"}],"FailedSteps":0,"Outcome":"COMPLETED"}')
Confirm-Test ((Show-RunReport $RunDirectory 6>&1 | Out-String) -match '汇总与步骤明细不一致') 'inconsistent legacy report'
New-RunFixture
$legacyPath=Join-Path $RunDirectory 'result.json'
[IO.File]::WriteAllText($legacyPath,'{"Mode":"normal","Steps":[{"Status":"OK","Name":"sample"}],"FailedSteps":0}')
$earlyView=Show-RunReport $RunDirectory 6>&1 | Out-String
Confirm-Test ($earlyView.Contains('[未核实]') -and !$earlyView.Contains('未完全成功的步骤数：0') -and !$earlyView.Contains('汇总与步骤明细不一致')) 'no final state in earliest report'
[IO.File]::WriteAllText($legacyPath,'{"Mode":"normal","Steps":[{"Status":"OK","Name":"sample"}],"FailedSteps":0,"Outcome":"COMPLETED","FinishedAt":"2026-01-01T01:01:02Z"}')
Confirm-Test ((Show-RunReport $RunDirectory 6>&1 | Out-String) -match '未核实') 'legacy report without main log'
[IO.File]::WriteAllLines($script:LogFile,[string[]]@('开始：2026-01-01T01:01:01Z；模式：normal','[开始] sample','[成功] sample','执行结束，所有已执行的步骤均成功。'),[Text.Encoding]::UTF8)
Confirm-Test ((Show-RunReport $RunDirectory 6>&1 | Out-String) -match '未完全成功的步骤数：0') 'legacy report without digest'
$legacyCommand=@('winsock','reset')
$legacyText=@('成功地重置 Winsock 目录。','你必须重新启动计算机才能完成重置。') -join [Environment]::NewLine
$misdecoded=[Text.Encoding]::GetEncoding(936).GetString([Text.Encoding]::UTF8.GetBytes($legacyText))
Confirm-Test (Test-NativeProof 'netsh.exe' $legacyCommand $misdecoded -Legacy) 'known code page mix in early netsh'
Confirm-Test (!(Test-NativeProof 'netsh.exe' $legacyCommand $misdecoded)) 'no legacy exception for current commands'
Confirm-Test (!(Test-NativeProof 'netsh.exe' $legacyCommand ($misdecoded -split '\r?\n')[0] -Legacy)) 'partial old native output rejected'
Confirm-Test (!(Test-NativeProof 'netsh.exe' $legacyCommand ($misdecoded+[Environment]::NewLine+'Access denied.') -Legacy)) 'contradictory old native output rejected'
Confirm-Test (!(Test-NativeProof 'netsh.exe' @('winhttp','reset','proxy') $misdecoded -Legacy)) 'a legacy response must match its command'
$legacyRecord=Read-RunResult $legacyPath
$legacyRecord.Steps[0] | Add-Member -NotePropertyName StepId -NotePropertyValue $null
Confirm-Test (!(Test-RunEvidence $RunDirectory $legacyRecord)) 'null marker is not a legacy record'
# The command stand-in is scoped to this block. The real executable is never selected.
& {
    $script:Netsh=Join-Path $testsRoot 'netsh.exe'
    if (Test-Path -LiteralPath $script:Netsh) { throw 'Unexpected real program' }
    function Invoke-Native {
        $json=Get-SampleText 'winhttp-advanced-before.txt'
        if ($script:capturedScopes[-1] -eq 'setting-scope=machine') { $json=$json.Replace(':true',':false') }
        return [pscustomobject]@{Code=0;Text=$json;StdErr=''}
    }
    function Invoke-CheckedNative([string]$File,[string[]]$Arguments) {
        $script:StepCommand=@{}
        $script:capturedScopes+=@($Arguments[3])
    }
    $script:capturedScopes=@()
    New-RunFixture
    $script:AdvancedProxySupported=$false
    Invoke-AdvancedProxySteps
    Confirm-Test (!$script:capturedScopes.Count -and !$Steps.Count) 'advanced proxy unsupported'
    $script:AdvancedProxySupported=$true
    Invoke-AdvancedProxySteps
    Confirm-Test (!$script:capturedScopes.Count -and $Steps.Count -eq 1 -and $Steps[0].Status -eq 'FAILED') 'missing snapshot blocks both settings'
    Confirm-Test (!(Test-Path -LiteralPath (Join-Path $RunDirectory 'winhttp-direct.json'))) 'no file prepared without snapshot'
    Save-RunResult
    Confirm-Test ((Read-Result).Outcome -eq 'WITH_ERRORS') 'skipped advanced settings are reported'
    New-RunFixture 'normal' $true
    Save-FakeBackups
    Complete-ResetBackup
    Invoke-AdvancedProxySteps
    Confirm-Test (@($Steps|Where-Object Status -ne 'OK').Count -eq 0) 'per-scope readback must pass'
    Confirm-Test (!(Test-NativeProof netsh.exe @('winhttp','set','advproxy','setting-scope=machine','settings-file=temp') (Get-SampleText 'winhttp-advanced-before.txt'))) 'scope mismatch blocked'
    Confirm-Test (($script:capturedScopes -join ',') -eq 'setting-scope=user,setting-scope=machine') 'verified snapshot enables intended scopes only'
}
# Run the shipping backup path without loading Windows network APIs. All native responses and
# scope values are synthetic, and this substitute has no setter.
if ('NetworkReset.Native' -as [type]) { throw 'Unexpected network provider in the test process.' }
Add-Type -TypeDefinition 'namespace NetworkReset { public static class Native { public static object ReadUserProxy() {return new { Flags=1 };} } }'
& {
    $script:Netsh='netsh.exe'
    $script:Ipconfig='ipconfig.exe'
    function Get-ProxyEnvironmentSnapshot {
        $fake=@{}
        foreach ($k in $script:ProxyVariables) { $fake[$k]=$null }
        return @{User=$fake;Machine=$fake;Process=$fake}
    }
    function Get-WinHttpScopes {
        if ($case -eq 'unreadable') { throw 'inaccessible' }
        $values=New-SampleScopes
        $values.Machine=(New-SampleScopes).Machine
        $values.Machine.WinHttpSettings=@{Present=$true;Binary='AQEBAQEBAQEBAQEBAQEBAQ=='}
        if ($case -eq 'broken') { $values.Machine.WinHttpSettings.Binary='bad' }
        if ($case -eq 'absent') { $values.User.DefaultConnectionSettings=@{Present=$false;Binary=$null} }
        return $values
    }
    function Invoke-Native($File,$Arguments) {
        $value=switch ($Arguments -join ' ') {
            '/all' { Get-SampleText 'ipconfig-before.txt' }
            'winhttp dump' { Get-SampleText 'winhttp-before.txt' }
            'interface ipv4 dump' { Get-SampleText 'ipv4-before.txt' }
            'interface ipv6 dump' { Get-SampleText 'ipv6-before.txt' }
            'winhttp set ?' { if ($case -eq 'legacy') { 'proxy' } else { 'advproxy' } }
            'winhttp show advproxy' {
                if ($case -eq 'bad-output') { 'Invalid parameter' }
                elseif ($case -eq 'absent') { '{"ProxyIsEnabled":true,"Proxy":"example.invalid","AutoConfigIsEnabled":false,"AutoDetect":false,"PerUserProxySettings":true}' }
                else { Get-SampleText 'winhttp-advanced-before.txt' }
            }
            default { throw 'Unplanned command' }
        }
        [pscustomobject]@{Code=0;Text=$value;StdErr=''}
    }
    foreach ($case in 'legacy','both','unreadable','broken','bad-output','absent') {
        New-RunFixture
        Save-PreResetBackup
        Complete-ResetBackup
        $state=[IO.File]::ReadAllText((Join-Path $RunDirectory 'proxy-before.json')) | ConvertFrom-Json
        Confirm-Test ($script:AdvancedProxySupported -eq ($case -ne 'legacy')) "detect advanced proxy support $case"
        Confirm-Test ($script:AdvancedBackupReady -eq ($case -eq 'both') -and $script:VerifiedBackup.Advanced -eq ($case -eq 'both')) "scope backup gate $case"
        if ($case -eq 'both') {
            Confirm-Test ($state.WinHttpScopes.Machine.WinHttpSettings.Binary -ceq 'AQEBAQEBAQEBAQEBAQEBAQ==' -and
                !$state.WinHttpScopes.User.WinHttpSettings.Present -and $state.WinHttpScopes.User.DefaultConnectionSettings.Present) 'preserve independent scope values and absence'
            Confirm-Test (($script:StepPlan -contains 'advanced-user') -and ($script:StepPlan -contains 'advanced-machine')) 'two verified scopes in plan'
        } else {
            Confirm-Test (!$state.WinHttpScopes -and ($script:StepPlan -notcontains 'advanced-machine') -and
                (($script:StepPlan -contains 'advanced-unavailable') -eq ($case -ne 'legacy'))) "no unverifiable scope in plan $case"
        }
    }
}
function Show-AdapterRecovery { $script:compared=$true }
New-RunFixture 'adapters'
$script:compared=$false
Save-FakeBackups
Complete-ResetBackup
$stamp='2026-01-02T03:04:05.0000000Z'
$commandLog=Join-Path $RunDirectory 'adapter-reset.log'
[IO.File]::WriteAllLines($commandLog,[string[]]@('Executable=netcfg.exe','Arguments=-d','PID=72',"StartedUtc=$stamp",'[stdout:1] Successfully removed devices.',"FinishedUtc=$stamp",'ExitCode=0'))
[IO.File]::WriteAllLines($LogFile,[string[]]@('开始：test；模式：adapters','[计划] adapters','[跟踪请求] 0','[进度 1/3] 网卡重装','[开始] 网卡重装',
    "[命令] $stamp netcfg.exe -d",'Successfully removed devices.',"[返回] $stamp ExitCode=0",'[成功] 网卡重装','[进度 2/3] 正在保存网卡重装结果','[进度 3/3] 执行结束，请查看报告'))
$script:Steps.Add([pscustomobject]@{Name='网卡重装';StepId='adapters';Status='OK';Command=@{
    Executable='netcfg.exe';Arguments=@('-d');ProcessId=72;StartedUtc=$stamp;FinishedUtc=$stamp;ExitCode=0;LogFile='adapter-reset.log'
    ResultBasis='VERIFIED_NATIVE_OUTPUT';TranscriptSha256=Get-BackupDigest $commandLog}})
Save-RunResult
$report=Show-RunReport $RunDirectory 6>&1 | Out-String
Confirm-Test ($script:compared -and (Read-Result).Outcome -eq 'AWAITING_RESTART') 'verified adapter snapshot permits comparison'
$script:compared=$false
$currentBackup=Read-Result
$currentBackup.PSObject.Properties.Remove('TraceRequested')
Confirm-Test (!(Test-RunEvidence $RunDirectory $currentBackup)) 'record must state if tracing was requested'
$rawCommand=[IO.File]::ReadAllBytes($commandLog)
[IO.File]::WriteAllText($commandLog,'truncated')
$report=Show-RunReport $RunDirectory 6>&1 | Out-String
Confirm-Test (!$script:compared -and $report.Contains('[未核实]') -and !$report.Contains('未完全成功的步骤数：0')) 'torn adapter transcript cannot pass'
[IO.File]::WriteAllBytes($commandLog,$rawCommand)
[IO.File]::WriteAllText((Join-Path $RunDirectory 'adapters-before.json'),'{}')
$report=Show-RunReport $RunDirectory 6>&1 | Out-String
Confirm-Test (!$script:compared -and $report -match '已跳过设备比对') 'do not compare broken snapshot'
Write-Host "Passed $count core checks. Synthetic snapshots and mock network stores only."
