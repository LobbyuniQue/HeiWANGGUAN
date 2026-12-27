#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Inventory','Check','Backup','Repair','ForwardOn','ForwardOff','LockIPv6','EnableIPv6','SetMetric','AutoMetric','RestoreMetric','ListMetrics','Options','Configure','Library')]
    [string]$Action,
    [string]$BackupId,
    [string]$Setting,
    [ValidateRange(1,9999)][int]$Metric,
    [string]$AdapterGuid,
    [string]$AdapterGuids,
    [switch]$AllAdapters,
    [switch]$DefaultRealtek
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$PSNativeCommandUseErrorActionPreference = $false
# In a single-file build the script has no physical path.
$appRecordFolder='logs'
$toolDirectory=if ($PSScriptRoot) { $PSScriptRoot } elseif ($env:NR_APP_HOME -and $env:NR_WINDOWED -eq '1') {
    $appRecordFolder='Data'
    $env:NR_APP_HOME
} else { [IO.Path]::GetDirectoryName($env:NR_SCRIPT_FILE) }
$realtekPattern = '^Realtek USB GbE Family Controller(?:\s+#\d+)?$'

function Get-PresentAdapters {
    Get-NetAdapter -IncludeHidden | Where-Object {
        $_.Status -ne 'Not Present' -and $_.InterfaceGuid -and [guid]$_.InterfaceGuid -ne [guid]::Empty
    }
}
function Get-IPBindings {
    # Adapter aliases can contain wildcard characters. Match the actual component instance by GUID.
    Get-NetAdapterBinding -IncludeHidden -AllBindings | Where-Object { $_.ComponentID -in 'ms_tcpip','ms_tcpip6' }
}
function Get-DeviceBindings($Adapter,[switch]$TargetOnly) {
    if (!$TargetOnly) {
        try { $rows=@(Get-IPBindings); return $rows } catch { }
    }
    # The bulk provider may fail because of another driver. Still require the exact matching GUID below.
    Get-NetAdapterBinding -Name ([Management.Automation.WildcardPattern]::Escape($Adapter.Name)) -IncludeHidden -AllBindings -ErrorAction Stop
}
function Find-IPBinding($Adapter,$Bindings,[string]$Component) {
    $key=([guid]$Adapter.InterfaceGuid).ToString('B')+'::'+$Component
    $found=@($Bindings | Where-Object {
        $_.ComponentID -eq $Component -and
        ($_.InstanceID -eq $key -or (!$_.InstanceID -and $_.Name -ceq $Adapter.Name))
    })
    if ($found.Count -gt 1 -or ($found.Count -eq 1 -and $found[0].Name -cne $Adapter.Name)) {
        throw "网卡 $Component 绑定发生变化，请刷新列表。"
    }
    if ($found.Count) { return $found[0] }
}
function Get-V4Interfaces([string]$Store) {
    try {
        Get-NetIPInterface -AddressFamily IPv4 -PolicyStore $Store -ErrorAction Stop
    } catch {
        if ($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*') { throw }
    }
}
function Read-ManualMetric([string]$Netsh,[int]$Index,[string]$Store,[ValidateSet('ipv4','ipv6')][string]$Protocol='ipv4') {
    # Never infer zero from an absent CIM value. Column labels vary by OS language.
    if ($Store -notin 'active','persistent' -or $Index -le 0) { return }
    try {
        $lines=Invoke-AdapterNetsh $Netsh @('interface',$Protocol,'show','interfaces',"interface=$Index",'level=verbose',"store=$Store")
        foreach ($line in $lines) {
            if ($line -match '^\s*(?:IfIndex|Interface\s+Index|接口索引|介面索引)\s*[:：]\s*(\d+)\s*$' -and [int]$Matches[1] -ne $Index) { return }
        }
        $values=@(foreach ($line in $lines) {
            if ($line -match '^\s*(?:Interface\s+Metric|Metric|接口跃点数?|接口跃点|介面計量|介面躍點數?|跃点数|計量)\s*[:：]\s*([0-9]+)\s*$') {
                [uint32]$Matches[1]
            }
        })
        if ($values.Count -eq 1) { return $values[0] }
    } catch { return }
}
function Resolve-StoreMetric($Row,[string]$Netsh,[int]$Index,[string]$Store,[string]$Protocol='ipv4') {
    if ($null -eq $Row -or $Row.AutomaticMetric -ne 'Disabled' -or
        (![string]::IsNullOrWhiteSpace([string]$Row.InterfaceMetric) -and $Row.InterfaceMetric -ne 'Default')) { return $Row }
    $metric=Read-ManualMetric $Netsh $Index $Store $Protocol
    if ($null -eq $metric) { return $Row }
    # Keep the CIM object unchanged. The fallback concerns only this snapshot.
    return [pscustomobject]@{
        Forwarding=$Row.Forwarding; AutomaticMetric=$Row.AutomaticMetric
        InterfaceMetric=$metric; MetricSource='netsh'
    }
}
function Test-MissingManualMetric($Row) {
    return ($null -ne $Row -and $Row.AutomaticMetric -eq 'Disabled' -and
        ([string]::IsNullOrWhiteSpace([string]$Row.InterfaceMetric) -or $Row.InterfaceMetric -eq 'Default'))
}
function Get-Inventory($adapters,[switch]$AsObjects,[switch]$Discover) {
    # Load NetAdapter and NetTCPIP concurrently on the initial read. Flatten
    # CIM display properties in their own runspace before returning them.
    $worker=$null
    if ($Discover) {
        try {
            $worker=[PowerShell]::Create()
            $query={
                $ErrorActionPreference='Stop'
                $cards=@(Get-PresentAdapters | Select-Object InterfaceGuid,ifIndex,Name,InterfaceDescription,
                    HardwareInterface,Virtual,Hidden,@{n='Status';e={[string]$_.Status}},@{n='LinkSpeed';e={[string]$_.LinkSpeed}})
                $failed=$false
                try { $bindings=@(Get-IPBindings | Select-Object ComponentID,InstanceID,Name,Enabled) }
                catch { $bindings=@(); $failed=$true }
                [pscustomobject]@{Cards=$cards;Bindings=$bindings;Failed=$failed}
            }
            [void]$worker.AddScript('function Get-PresentAdapters {'+(Get-Command Get-PresentAdapters).Definition+
                '};function Get-IPBindings {'+(Get-Command Get-IPBindings).Definition+'};'+$query)
            $pending=$worker.BeginInvoke()
        } catch {
            if ($worker) { $worker.Dispose(); $worker=$null }
        }
    }
    # Optional columns and each protocol fail independently. Never guess a binding on a replacement device.
    $netsh=Join-Path $env:SystemRoot 'System32\netsh.exe'
    $addresses=@()
    $routes=@()
    try { $addresses=@(Get-NetIPAddress -AddressFamily IPv4 -PolicyStore ActiveStore -ErrorAction Stop) } catch { $addresses=@() }
    try { $routes=@(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -PolicyStore ActiveStore -ErrorAction Stop) } catch { $routes=@() }
    $missingActive=$false; $missingSaved=$false; $missingBindings=$false
    try { $interfaces=@(Get-V4Interfaces ActiveStore) } catch { $interfaces=@(); $missingActive=$true }
    try { $saved=@(Get-V4Interfaces PersistentStore) } catch { $saved=@(); $missingSaved=$true }
    $snapshot=$null
    if ($worker) {
        try { $snapshot=$worker.EndInvoke($pending)[0] } catch { $snapshot=$null }
        finally { $worker.Dispose() }
    }
    if ($snapshot) {
        $adapters=$snapshot.Cards; $bindings=$snapshot.Bindings; $missingBindings=$snapshot.Failed
    } else {
        if ($Discover) { $adapters=@(Get-PresentAdapters) }
        try { $bindings=@(Get-IPBindings) } catch { $bindings=@(); $missingBindings=$true }
    }
    $items = @(foreach ($nic in $adapters) {
        $ip = @($addresses | Where-Object { $_.InterfaceIndex -eq $nic.ifIndex -and $_.AddressState -eq 'Preferred' } |
            Select-Object -ExpandProperty IPAddress | Sort-Object -Unique)
        $gw = @($routes | Where-Object InterfaceIndex -eq $nic.ifIndex | Select-Object -ExpandProperty NextHop | Sort-Object -Unique)
        $v4=$null; $v6=$null; $iface=$null; $persist=@()
        $error4=''; $error6=''; $metricError=''; $forwardError=''
        $bindingRows=$bindings
        if ($missingBindings) {
            try {
                $bindingRows=@(Get-DeviceBindings $nic -TargetOnly)
            } catch { $bindingRows=@(); $error4='IPv4 绑定读取失败'; $error6='IPv6 绑定读取失败' }
        }
        try { $v4=Find-IPBinding $nic $bindingRows ms_tcpip } catch { $error4='IPv4 绑定冲突' }
        try { $v6=Find-IPBinding $nic $bindingRows ms_tcpip6 } catch { $error6='IPv6 绑定冲突' }
        try {
            $activeRows=if ($missingActive) { @(Get-NetIPInterface -AddressFamily IPv4 -InterfaceIndex $nic.ifIndex -PolicyStore ActiveStore -ErrorAction Stop) } else { $interfaces }
            $matching=@($activeRows | Where-Object { $_.InterfaceIndex -eq $nic.ifIndex -and $_.InterfaceAlias -ceq $nic.Name })
            if ($matching.Count -gt 1) { throw '活动配置不唯一' }
            if ($matching.Count) { $iface=Resolve-StoreMetric $matching[0] $netsh $nic.ifIndex active }
        } catch { if ($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*') { $error4='IPv4 活动配置读取失败' } }
        if (!$iface -and $v4.Enabled -and !$error4) { $error4='IPv4 已绑定，但未读到对应的活动接口' }
        if ($iface) {
            try {
                $savedRows=if ($missingSaved) { @(Get-NetIPInterface -AddressFamily IPv4 -InterfaceIndex $nic.ifIndex -PolicyStore PersistentStore -ErrorAction Stop) } else { $saved }
                $persist=@(Select-SavedConfigurations $nic $savedRows)
                if ($persist.Count -gt 1) { throw '持久配置不唯一' }
                if ($persist.Count) { $persist[0]=Resolve-StoreMetric $persist[0] $netsh $nic.ifIndex persistent }
            } catch { if ($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*') { $error4='IPv4 持久配置读取失败或不唯一' } }
            if ($iface.AutomaticMetric -notin 'Enabled','Disabled' -or (Test-MissingManualMetric $iface) -or (Test-MissingManualMetric $persist[0])) { $metricError='跃点原值未核实' }
            if ($iface.Forwarding -notin 'Enabled','Disabled') { $forwardError='转发原值未核实' }
        }
        $physical = $nic.HardwareInterface -and !$nic.Virtual -and !$nic.Hidden
        $can4 = !$error4 -and $null -ne $iface -and ($null -eq $v4 -or $v4.Enabled)
        $can6 = !$error6 -and $null -ne $v6.Enabled
        [pscustomobject]@{
            Guid=([guid]$nic.InterfaceGuid).ToString('D'); Index=[int]$nic.ifIndex
            Name=$nic.Name; Description=$nic.InterfaceDescription; Status=[string]$nic.Status
            LinkSpeed=[string]$nic.LinkSpeed; IPv4=($ip -join ', '); Gateway=($gw -join ', ')
            Metric=$iface.InterfaceMetric; AutomaticMetric=[string]$iface.AutomaticMetric
            Forwarding=[string]$iface.Forwarding; HasIPv4=$can4
            IPv4Issue=$error4; IPv6Issue=$error6; MetricIssue=$metricError; ForwardIssue=$forwardError
            SavedForwarding=if ($persist.Count -eq 1) { [string]$persist[0].Forwarding } else { $null }
            SavedAutomatic=if ($persist.Count -eq 1) { [string]$persist[0].AutomaticMetric } else { $null }
            SavedMetric=if ($persist.Count -eq 1) { $persist[0].InterfaceMetric } else { $null }
            IPv6Binding=if (!$can6) { 'Unavailable' } elseif ($v6.Enabled) { 'Enabled' } else { 'Disabled' }
            Kind=if (!$can4 -and !$can6) { if ($error4 -or $error6) { '读取异常' } else { '无可用 IP 接口' } } elseif ($nic.Hidden) { '隐藏' } elseif ($physical) { '物理' } else { '虚拟' }
            Physical=$physical; Recommended=$false
        }
    })
    $eligible = @($items | Where-Object { $_.Physical -and $_.HasIPv4 -and $_.Status -eq 'Up' })
    $realtek = @($eligible | Where-Object Description -match $realtekPattern)
    if ($realtek.Count -eq 1) {
        $realtek[0].Recommended = $true
    } elseif ($realtek.Count -eq 0) {
        $uplinks = @($eligible | Where-Object {
            $_.IPv4 -and $_.IPv4 -notmatch '^169\.254\.' -and $_.Gateway -and
            $_.Description -notmatch 'Remote NDIS|RNDIS|Internet Sharing|Tether|Apple Mobile|iPhone|WWAN|Mobile Broadband|MBIM'
        })
        if ($uplinks.Count -eq 1) { $uplinks[0].Recommended = $true }
    }
    $sorted=@($items | Sort-Object @{Expression='Recommended';Descending=$true},
        @{Expression={ !$_.HasIPv4 -and $_.IPv6Binding -eq 'Unavailable' }},
        @{Expression={ !$_.Physical }},@{Expression={ $_.Status -ne 'Up' }},Name)
    if ($AsObjects) { return $sorted }
    ConvertTo-Json -InputObject $sorted -Compress -Depth 3
}

function Get-OriginalMetric($Store,[switch]$Persistent) {
    if ($Persistent -and $null -eq $Store.AutomaticMetric -and $null -eq $Store.InterfaceMetric) {
        return @{Mode='AutoMetric'; Value=0; Name='继承默认值'; Inherited=$true}
    }
    if ($Store.AutomaticMetric -ceq 'Enabled') { return @{Mode='AutoMetric'; Value=0; Name='自动'; Inherited=$false} }
    $m=$Store.InterfaceMetric
    if ($Store.AutomaticMetric -cne 'Disabled' -or ($m -isnot [int] -and $m -isnot [long]) -or $m -lt 0 -or $m -gt [int]::MaxValue) {
        throw '备份没有可验证的原始手动跃点，不能推断空值为零。'
    }
    return @{Mode='SetMetric'; Value=[int]$m; Name="手动 $m"; Inherited=$false}
}
function Read-MetricPlan($Adapter,[string]$Reference,[string]$BaseDirectory=$toolDirectory) {
    if ($Reference -cnotmatch '\A(\d{8}-\d{6}-[a-f0-9]{8})(?:@([A-Fa-f0-9]{64}))?\z') { throw '请选择本工具生成的网卡备份目录。' }
    $id=$Matches[1]; $expected=$Matches[2]
    $dir=$BaseDirectory
    foreach ($part in $(if($appRecordFolder){$appRecordFolder}else{'logs'}),'adapter-repairs',$id) {
        $dir=Join-Path $dir $part
        $node=Get-Item -LiteralPath $dir -ErrorAction Stop
        if (!$node.PSIsContainer -or ($node.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '备份目录类型无效。' }
    }
    $data=@{}
    foreach ($file in 'adapter-result.json','adapter-before.json') {
        $path=Join-Path $dir $file
        $node=Get-Item -LiteralPath $path -ErrorAction Stop
        if ($node.PSIsContainer -or ($node.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $node.Length -gt 65536) { throw '网卡备份大小或类型异常。' }
        $bytes=[IO.File]::ReadAllBytes($path)
        $data[$file]=[Text.UTF8Encoding]::new($false,$true).GetString($bytes).TrimStart([char]0xfeff) | ConvertFrom-Json -ErrorAction Stop
    }
    $before=$data['adapter-before.json']; $receipt=$data['adapter-result.json']
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $digest=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') } finally { $sha.Dispose() }
    $version=$before.FormatVersion
    if (($expected -and $digest -ne $expected) -or $receipt.BeforeSha256 -isnot [string] -or $receipt.BeforeSha256 -ne $digest -or
        ($version -isnot [int] -and $version -isnot [long]) -or $version -notin 1,2 -or
        ![object]::Equals($receipt.FormatVersion,$version) -or !$before.CapturedUtc -or !$receipt.FinishedUtc -or
        !$before.ActiveStore -or !$before.PSObject.Properties['PersistentStore'] -or
        $before.PersistentEntryPresent -isnot [bool] -or $before.PersistentEntryPresent -ne ($null -ne $before.PersistentStore) -or
        [guid]$before.InterfaceGuid -ne [guid]$Adapter.InterfaceGuid -or [guid]$receipt.InterfaceGuid -ne [guid]$Adapter.InterfaceGuid) {
        throw '备份已变化、不完整或网卡 GUID 不匹配。不能跨网卡还原。'
    }
    # v1.2.0 could only save IPv4 repair snapshots. Its format predates
    # Action and IPv4Captured, and required complete numeric metrics.
    if ($version -eq 1) {
        if ($before.PSObject.Properties['Action'] -or $receipt.PSObject.Properties['Action'] -or $before.PSObject.Properties['IPv4Captured']) {
            throw '网卡备份的版本与字段不一致。'
        }
    } elseif ($before.Action -isnot [string] -or !$before.Action -or $receipt.Action -cne $before.Action -or
              ![object]::Equals($before.IPv4Captured,$true)) {
        throw '这份备份没有可确认的 IPv4 配置。'
    }
    foreach ($store in @($before.ActiveStore,$before.PersistentStore)) {
        if ($null -eq $store) { continue }
        if (!$store.PSObject.Properties['AutomaticMetric'] -or !$store.PSObject.Properties['InterfaceMetric']) { throw '备份缺少跃点字段。' }
        if ($version -eq 1 -and ($store.Forwarding -cnotin 'Enabled','Disabled' -or $store.AutomaticMetric -cnotin 'Enabled','Disabled' -or
            ($store.InterfaceMetric -isnot [int] -and $store.InterfaceMetric -isnot [long]) -or
            $store.InterfaceMetric -lt 0 -or $store.InterfaceMetric -gt [int]::MaxValue)) { throw '旧版网卡备份缺少完整的 IPv4 原值。' }
    }
    [pscustomobject]@{
        Id=$id; Digest=$digest
        Active=Get-OriginalMetric $before.ActiveStore
        Saved=Get-OriginalMetric $before.PersistentStore -Persistent
    }
}
function Get-MetricChoices($Adapter,[string]$BaseDirectory=$toolDirectory) {
    $root=$BaseDirectory
    foreach ($part in $(if($appRecordFolder){$appRecordFolder}else{'logs'}),'adapter-repairs') {
        $root=Join-Path $root $part
        if (![IO.Directory]::Exists($root)) { return }
        if ([IO.File]::GetAttributes($root) -band [IO.FileAttributes]::ReparsePoint) { throw '备份根目录类型无效。' }
    }
    # The same verifier is used for preview and for the final commit, including the original SHA-256.
    $entries=Get-ChildItem -LiteralPath $root -Directory -ErrorAction Stop | Where-Object {
        $_.Name -cmatch '^\d{8}-\d{6}-[a-f0-9]{8}$' -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
    } | Sort-Object @{Expression={$_.Name.Substring(0,15)}},CreationTimeUtc -Descending
    foreach ($entry in $entries) {
        try { $plan=Read-MetricPlan $Adapter $entry.Name $BaseDirectory }
        catch { continue } # Also skips unrelated devices, incomplete pairs and unrecoverable legacy values.
        $plan.Id+'@'+$plan.Digest+'    活动 '+$plan.Active.Name+'    持久 '+$plan.Saved.Name
    }
}
function Test-MetricRestore($Store,$Target) {
    if ($Target.Inherited) { return ($null -eq $Store.AutomaticMetric -and $null -eq $Store.InterfaceMetric) }
    return (Test-DesiredSettings $Store $Target.Mode $Target.Value)
}
function Test-DesiredSettings($settings,[string]$Mode='Repair',[int]$DesiredMetric=0,[switch]$Persistent,$MetricPlan=$null) {
    if ($Mode -eq 'RestoreMetric') {
        if ($Persistent) { return (Test-MetricRestore $settings $MetricPlan.Saved) }
        return (Test-MetricRestore $settings $MetricPlan.Active)
    }
    if ($Mode -eq 'AutoMetric') {
        # A missing per-interface override is valid only in the persistent store.
        if ($Persistent -and $null -eq $settings.AutomaticMetric -and $null -eq $settings.InterfaceMetric) { return $true }
        return ($null -ne $settings -and $settings.AutomaticMetric -eq 'Enabled')
    }
    if ($Mode -eq 'SetMetric') {
        return ($null -ne $settings -and $settings.AutomaticMetric -eq 'Disabled' -and $settings.InterfaceMetric -eq $DesiredMetric)
    }
    $want=if ($Mode -eq 'ForwardOn') { 'Enabled' } else { 'Disabled' }
    $null -ne $settings -and $settings.Forwarding -eq $want -and
        ($Mode -ne 'Repair' -or ($settings.AutomaticMetric -eq 'Disabled' -and $settings.InterfaceMetric -eq 5))
}
function Select-SavedConfigurations($Adapter,$Rows) {
    # A removed card may still occupy an old row with the same alias. A positive, mismatched
    # index never identifies this card. The native current-index lookup below must also agree.
    foreach ($row in $Rows) {
        if ($null -eq $row) { continue }
        if ($row.InterfaceIndex -and $row.InterfaceIndex -ne $Adapter.ifIndex) { continue }
        if ($row.InterfaceAlias -eq $Adapter.Name -or
            (!$row.InterfaceAlias -and $row.InterfaceIndex -and $row.InterfaceIndex -eq $Adapter.ifIndex)) { $row }
    }
}
function Get-SavedSettings {
    Get-V4Interfaces PersistentStore
}
function Invoke-AdapterNetsh([string]$Netsh,[string[]]$Arguments,[switch]$Changing,[switch]$PortProxy) {
    # All arguments here are fixed keywords or bounded numbers, never an adapter alias.
    if ($PortProxy) {
        if (!$Changing -or ($Arguments -join ' ') -cnotmatch '\Ainterface portproxy (?:delete|add|set) v[46]tov[46] listenaddress=[a-f0-9.:]+ listenport=[0-9]{1,5} protocol=tcp(?: connectaddress=[a-f0-9.:]+ connectport=[0-9]{1,5})?\z') { throw '端口转发命令参数无效。' }
    } elseif (!$Arguments.Count -or @($Arguments | Where-Object { $_ -notmatch '^[a-z0-9=]+$' }).Count) { throw '网卡命令参数无效。' }
    $info=[Diagnostics.ProcessStartInfo]::new($Netsh,($Arguments -join ' '))
    $info.UseShellExecute=$false; $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true; $info.RedirectStandardError=$true
    # Redirected netsh may emit UTF-8 even on a GBK desktop. Retain the original bytes until validation.
    $info.StandardOutputEncoding=[Text.Encoding]::GetEncoding(28591)
    $info.StandardErrorEncoding=$info.StandardOutputEncoding
    $child=[Diagnostics.Process]::Start($info)
    try {
        $outTask=$child.StandardOutput.ReadToEndAsync()
        $errTask=$child.StandardError.ReadToEndAsync()
        $limit=if ($Changing) { 90000 } else { 12000 }
        if (!$child.WaitForExit($limit)) {
            if (!$child.HasExited) { $child.Kill() }
            if (!$child.WaitForExit(5000)) { throw "网卡命令超时，进程 $($child.Id) 尚未确认退出。请勿连续重试。" }
            throw '网卡命令超时，已停止本次子进程。请重新检查配置和备份。'
        }
        if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($outTask,$errTask),5000)) { throw '网卡命令输出未结束，结果未核实。' }
        if ($child.ExitCode -ne 0) { throw "网卡命令失败（netsh $($child.ExitCode)）。" }
        $output=$outTask.Result
        if ($child.StandardOutput.CurrentEncoding.CodePage -eq 28591) {
            $bytes=[Text.Encoding]::GetEncoding(28591).GetBytes($output)
            try { $output=[Text.UTF8Encoding]::new($false,$true).GetString($bytes) }
            catch [Text.DecoderFallbackException] {
                $oem=(Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\CodePage' -Name OEMCP).OEMCP
                $output=[Text.Encoding]::GetEncoding([int]$oem).GetString($bytes)
            }
        }
        if ($errTask.Result.Trim() -or $output -match '(?im)^\s*(?:error\b|failed\b|failure\b|access (?:is )?denied\b|拒绝访问|失败|错误)') { throw '网卡命令返回异常信息，结果未核实。' }
        return $output -split '\r?\n'
    } finally { $child.Dispose() }
}
function Test-SavedEntry([string]$Netsh,[int]$Index) {
    $detail=Invoke-AdapterNetsh $Netsh @('interface','ipv4','show','interfaces',"interface=$Index",'level=verbose','store=persistent')
    return ![string]::IsNullOrWhiteSpace(($detail -join ' '))
}
function Get-TargetIds($Adapters) {
    $sources=@($AdapterGuid,$AdapterGuids,$AllAdapters,$DefaultRealtek | Where-Object { $_ })
    if ($sources.Count -ne 1) { throw '请明确指定一张网卡、网卡 GUID 列表或全部网卡。' }
    if ($DefaultRealtek) {
        $cards = @($Adapters | Where-Object { $_.HardwareInterface -and !$_.Virtual -and !$_.Hidden -and $_.InterfaceDescription -match $realtekPattern })
        if ($cards.Count -eq 1) { return [guid]$cards[0].InterfaceGuid }
        $up = @($cards | Where-Object Status -eq 'Up')
        if ($up.Count -eq 1) { return [guid]$up[0].InterfaceGuid }
        throw '无法唯一选择 Realtek USB GbE 网卡，请手动选择。'
    }
    if ($AllAdapters) { $values=@($Adapters | ForEach-Object { ([guid]$_.InterfaceGuid).ToString('D') }) }
    elseif ($AdapterGuids) { $values=$AdapterGuids.Split(',') }
    else { $values=@($AdapterGuid) }
    if (!$values.Count) { throw '未找到在场网卡。' }
    $seen=@{}
    foreach ($value in $values) {
        $id=[guid]::Empty
        if (![guid]::TryParseExact($value,'D',[ref]$id) -or $id -eq [guid]::Empty -or $seen[$id]) {
            throw '网卡 GUID 无效或重复。'
        }
        $seen[$id]=$true
        $id
    }
}
function Get-TargetAdapter($adapters,[guid]$Id) {
    $byId = @($adapters | Where-Object { [guid]$_.InterfaceGuid -eq $Id })
    if ($byId.Count -ne 1) { throw '网卡已移除或无法唯一识别。请刷新后选择当前网卡。' }
    return $byId[0]
}
function Assert-AdapterIdentity($Adapter,$AfterRead=$null) {
    if ($null -eq $AfterRead) { $AfterRead=@(Get-PresentAdapters) }
    $same = @($AfterRead | Where-Object { [guid]$_.InterfaceGuid -eq [guid]$Adapter.InterfaceGuid })
    if ($same.Count -ne 1 -or $same[0].ifIndex -ne $Adapter.ifIndex -or $same[0].Name -cne $Adapter.Name) {
        throw '所选网卡已变化或移除。请刷新列表后重新选择。'
    }
}
function Get-AdapterStores($Adapter, [string]$Netsh,$Snapshot=$null) {
    if($null -ne $Snapshot -and $Snapshot.MergeFamilies){$active=@(Get-ProtocolRows $Adapter IPv4 ActiveStore $Snapshot)}
    else { $active = @(Get-NetIPInterface -AddressFamily IPv4 -InterfaceIndex $Adapter.ifIndex -PolicyStore ActiveStore -ErrorAction Stop) }
    if ($active.Count -ne 1 -or $active[0].InterfaceAlias -cne $Adapter.Name) { throw '无法唯一核对网卡的活动配置。' }
    try {
        if($null -ne $Snapshot -and $Snapshot.MergeFamilies){$persistent=@(Get-ProtocolRows $Adapter IPv4 PersistentStore $Snapshot)}
        else {$persistent=@(Get-SavedSettings)}
    }
    catch {
        try { $persistent=@(Get-NetIPInterface -AddressFamily IPv4 -InterfaceIndex $Adapter.ifIndex -PolicyStore PersistentStore -ErrorAction Stop) }
        catch {
            if ($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*') { throw }
            $persistent=@()
        }
    }
    $saved = @(Select-SavedConfigurations $Adapter $persistent)
    if ($saved.Count -gt 1) { throw '存在多条同名持久配置，未选择其中任何一条。' }
    $present = if($null -ne $Snapshot -and $Snapshot.ContainsKey('SavedPresent')){[bool]$Snapshot.SavedPresent}
        else{Test-SavedEntry $Netsh $Adapter.ifIndex}
    if ($present -ne ($saved.Count -eq 1)) { throw '持久配置的两次查询结果不一致，请重新检查网卡。' }
    [pscustomobject]@{
        Active=Resolve-StoreMetric $active[0] $Netsh $Adapter.ifIndex active
        Saved=if ($saved.Count) { Resolve-StoreMetric $saved[0] $Netsh $Adapter.ifIndex persistent } else { $null }
        SavedExists=[bool]$present
    }
}
function Get-StoreSnapshot($Settings) {
    if ($null -eq $Settings) { return $null }
    # A present PersistentStore row can consist entirely of inherited settings.
    # Preserve these as JSON null, including metrics omitted by tunnel drivers.
    $copy=[ordered]@{}
    foreach ($field in 'Forwarding','AutomaticMetric','InterfaceMetric') {
        $value=[string]$Settings.$field
        if ([string]::IsNullOrWhiteSpace($value) -or $value -eq 'Default') { $copy[$field]=$null }
        elseif ($field -eq 'InterfaceMetric' -and $value -match '^\d+$') { $copy[$field]=[uint32]$value }
        elseif ($field -ne 'InterfaceMetric' -and $value -in 'Enabled','Disabled') { $copy[$field]=$value }
        else { throw "无法识别网卡配置字段 $field，已停止。" }
    }
    if ($Settings.MetricSource -eq 'netsh') { $copy['MetricSource']='netsh' }
    return $copy
}
function New-RepairDirectory([string]$BaseDirectory=$toolDirectory,[ValidateSet("adapter-repairs","config-changes","network-profiles","network-snapshots","route-plans","network-groups")][string]$Branch="adapter-repairs") {
    $acl=New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $principals=@($sid,'S-1-5-18','S-1-5-32-544' | Select-Object -Unique)
    foreach ($id in $principals) {
        $identity=[Security.Principal.SecurityIdentifier]::new($id)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $identity,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    }
    if ($appRecordFolder -eq 'Data' -and $BaseDirectory -eq $toolDirectory -and $PSVersionTable.PSEdition -eq 'Desktop') {
        foreach ($base in @($BaseDirectory,(Join-Path $BaseDirectory 'Data'))) {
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
    $root = Join-Path $BaseDirectory $(if($appRecordFolder){$appRecordFolder}else{'logs'})
    $repairs = Join-Path $root $Branch
    foreach ($parent in @($root,$repairs)) {
        $info = [IO.Directory]::CreateDirectory($parent)
        if (($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw '备份目录不能是重解析点，请使用普通的本地用户数据文件夹。'
        }
    }
    $name=(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)
    $path=Join-Path $repairs $name
    $dir=New-Item -ItemType Directory -Path $path -ErrorAction Stop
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
    return $dir.FullName
}
function Get-RepairDigest([string]$Path) {
    # Windows PowerShell launched from cmd may not autoload Get-FileHash.
    $sha=[Security.Cryptography.SHA256]::Create()
    try {
        $stream=[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}
function Write-RepairRecord([string]$Directory,[string]$Name,$Record) {
    $file=Join-Path $Directory $Name
    $tmp=$file+'.tmp'
    $text=$Record | ConvertTo-Json -Depth 6
    $stream=[IO.File]::Open($tmp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $bytes=[Text.Encoding]::UTF8.GetBytes($text)
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
    if (![string]::Equals([IO.File]::ReadAllText($tmp),$text,[StringComparison]::Ordinal)) { throw '修复记录写入后核对失败。' }
    [IO.File]::Move($tmp,$file)
    return (Get-RepairDigest $file)
}
function Set-RepairPersistent([string]$Netsh,[int]$Index,[string]$Mode,[int]$DesiredMetric) {
    if ($Mode -eq 'AutoMetric') {
        # Without -PolicyStore Windows applies AutomaticMetric to both stores. Verify both below.
        Set-NetIPInterface -InterfaceIndex $Index -AddressFamily IPv4 -AutomaticMetric Enabled -ErrorAction Stop
        return
    }
    $parameters=@('interface','ipv4','set','interface',"interface=$Index")
    if ($Mode -eq 'SetMetric') {
        $parameters+="metric=$DesiredMetric"
    } else {
        if ($Mode -eq 'Repair') { $parameters+='metric=5' }
        $forward=if ($Mode -eq 'ForwardOn') { 'enabled' } else { 'disabled' }
        $parameters+="forwarding=$forward"
    }
    $parameters+='store=persistent'
    [void](Invoke-AdapterNetsh $Netsh $parameters -Changing)
}
function Set-RepairActive([int]$Index,[string]$Mode,[int]$DesiredMetric) {
    $parameters=@{InterfaceIndex=$Index; AddressFamily='IPv4'; PolicyStore='ActiveStore'}
    switch ($Mode) {
        'SetMetric' { $parameters.AutomaticMetric='Disabled'; $parameters.InterfaceMetric=$DesiredMetric }
        'AutoMetric' { $parameters.AutomaticMetric='Enabled' }
        'ForwardOn' { $parameters.Forwarding='Enabled' }
        'ForwardOff' { $parameters.Forwarding='Disabled' }
        'Repair' { $parameters.AutomaticMetric='Disabled'; $parameters.InterfaceMetric=5; $parameters.Forwarding='Disabled' }
        default { throw '无效的 IPv4 操作。' }
    }
    Set-NetIPInterface @parameters -ErrorAction Stop
}
function Set-IPv6Binding($Binding,[bool]$Enabled) {
    Set-NetAdapterBinding -InputObject $Binding -Enabled $Enabled -Confirm:$false -ErrorAction Stop
}
function Wait-IPv6Binding($Adapter,[bool]$Enabled) {
    # A binding change may restart the adapter. Its GUID must survive the restart.
    for ($attempt=0; $attempt -lt 12; $attempt++) {
        if ($attempt) { Start-Sleep -Milliseconds 500 }
        try {
            $same=@(Get-PresentAdapters | Where-Object { [guid]$_.InterfaceGuid -eq [guid]$Adapter.InterfaceGuid })
            if ($same.Count -ne 1) { continue }
            $binding=Find-IPBinding $same[0] @(Get-DeviceBindings $same[0]) ms_tcpip6
            if ($null -ne $binding.Enabled -and $binding.Enabled -eq $Enabled) {
                Assert-AdapterIdentity $same[0]
                return $binding.Enabled
            }
        } catch {
            if ($attempt -eq 11) { throw }
        }
    }
    throw '切换后未能在原网卡上核实 IPv6 绑定，请稍后刷新并检查。'
}
function Read-AdapterState($Adapter,[string]$Netsh,[string]$Mode,$CheckSnapshot=$null) {
    if ($Mode -eq 'Check' -and $null -ne $CheckSnapshot) {
        if ($CheckSnapshot.Failed) { $bindings=@(Get-DeviceBindings $Adapter -TargetOnly) }
        else { $bindings=$CheckSnapshot.Bindings }
    } else { $bindings=@(Get-DeviceBindings $Adapter) }
    $ipv6Only=$Mode -in 'LockIPv6','EnableIPv6'
    $v4=$null; $v6=$null; $stores=$null; $note=$null; $errors=@(); $v4Conflict=$false
    try { $v6=Find-IPBinding $Adapter $bindings ms_tcpip6 }
    catch {
        if ($ipv6Only -or $Mode -eq 'Backup') { throw }
        $errors+='IPv6 绑定读取失败，请刷新。'
    }
    try { $v4=Find-IPBinding $Adapter $bindings ms_tcpip }
    catch {
        if (!$ipv6Only -and $Mode -ne 'Check') { throw }
        $v4Conflict=$true; $errors+='IPv4 绑定读取失败，请刷新。'
    }
    if ($ipv6Only) {
        if ($null -eq $v6.Enabled) { throw '此网卡未提供可切换的 IPv6 绑定。' }
    } elseif ($null -ne $v4 -and !$v4.Enabled) {
        $note='此网卡未启用 IPv4 绑定。'
    } elseif (!$v4Conflict) {
        try { $stores=Get-AdapterStores $Adapter $Netsh }
        catch {
            if ($_.FullyQualifiedErrorId -like 'CmdletizationQuery_NotFound*' -and $null -eq $v4) {
                $note='此网卡没有可用 IPv4 接口。'
            } elseif ($Mode -eq 'Check') { $errors+="无法读取 IPv4 配置。$($_.Exception.Message)" }
            else { throw }
        }
        if ($Mode -in 'Check','Backup' -and $stores) {
            if ($stores.Active.Forwarding -notin 'Enabled','Disabled' -or $stores.Active.AutomaticMetric -notin 'Enabled','Disabled') {
                if ($Mode -eq 'Backup') { throw '活动配置不完整，无法核实转发或跃点模式。' }
                $errors+='活动配置的转发或跃点模式未核实。'
            }
            if ((Test-MissingManualMetric $stores.Active) -or (Test-MissingManualMetric $stores.Saved)) {
                if ($Mode -eq 'Backup') { throw '无法核实原手动跃点，未建立不完整的参数备份。' }
                $errors+='手动跃点原值未核实。'
            }
        }
    }
    if ($note -and ($Mode -notin 'Check','Backup' -or ($Mode -eq 'Backup' -and $null -eq $v6.Enabled))) { throw $note }
    [pscustomobject]@{
        Active=$stores.Active; Saved=$stores.Saved; SavedExists=$stores.SavedExists; Note=$note
        IPv4Enabled=$v4.Enabled; IPv6Enabled=$v6.Enabled
        ReadErrors=$errors; Status=''; BackupDirectory=$null
    }
}
function New-AdapterSnapshot($Adapter,$State,[string]$Mode) {
    [ordered]@{
        FormatVersion=2
        CapturedUtc=[datetime]::UtcNow.ToString('o')
        Action=$Mode
        InterfaceGuid=([guid]$Adapter.InterfaceGuid).ToString('D')
        Name=$Adapter.Name
        InterfaceIndex=[int]$Adapter.ifIndex
        IPv4Binding=$State.IPv4Enabled
        IPv6Binding=$State.IPv6Enabled
        IPv4Captured=($null -ne $State.Active)
        ActiveStore=Get-StoreSnapshot $State.Active
        PersistentEntryPresent=$State.SavedExists
        PersistentStore=Get-StoreSnapshot $State.Saved
        Note=$State.Note
    }
}
function Assert-SnapshotFields($Original,$Current,[bool]$Forward,[bool]$Metric) {
    $now=Get-StoreSnapshot $Current
    if (($null -eq $Original) -ne ($null -eq $now) -or
        ($Forward -and $Original.Forwarding -cne $now.Forwarding) -or
        ($Metric -and ($Original.AutomaticMetric -cne $now.AutomaticMetric -or
            ($Original.AutomaticMetric -ne 'Enabled' -and ![object]::Equals($Original.InterfaceMetric,$now.InterfaceMetric))))) {
        throw '备份后 IPv4 配置已变化，未覆盖外部设置。请刷新后重试。'
    }
}
function Invoke-VerifiedRepair($Adapter,[string]$Netsh,[string]$Mode='Repair',[switch]$PlanOnly,[int]$DesiredMetric=0,[string]$Reference) {
    if ($Mode -eq 'SetMetric' -and ($DesiredMetric -lt 1 -or $DesiredMetric -gt 9999)) { throw '请指定 1 至 9999 的 IPv4 接口跃点数。' }
    $ipv6=$Mode -in 'LockIPv6','EnableIPv6'
    $enable=$Mode -eq 'EnableIPv6'
    $metricPlan=$null
    $savedMode=$activeMode=$Mode
    $savedMetric=$activeMetric=$DesiredMetric
    $directory=$null
    $reason=$null
    $receipt=[ordered]@{
        FormatVersion=2; InterfaceGuid=([guid]$Adapter.InterfaceGuid).ToString('D'); Action=$Mode; BeforeSha256=$null
        RequestedMetric=if ($Mode -eq 'SetMetric') { $DesiredMetric } elseif ($Mode -eq 'Repair') { 5 } else { $null }
        Attempted=@(); Verified=@(); Outcome='ABORTED'; Stage='读取当前配置'; Error=$null; FinishedUtc=$null
    }
    try {
        Assert-AdapterIdentity $Adapter
        $state=Read-AdapterState $Adapter $Netsh $Mode
        Assert-AdapterIdentity $Adapter
        $before=New-AdapterSnapshot $Adapter $state $Mode
        if ($Mode -eq 'RestoreMetric') {
            $receipt.Stage='核对原跃点备份'
            $metricPlan=Read-MetricPlan $Adapter $Reference
            $receipt['RestoredFrom']=$metricPlan
            $activeMode=$metricPlan.Active.Mode; $activeMetric=$metricPlan.Active.Value
            $savedMode=$metricPlan.Saved.Mode; $savedMetric=$metricPlan.Saved.Value
            $state.Note="还原来源 $($metricPlan.Id) · 活动 $($metricPlan.Active.Name) · 持久 $($metricPlan.Saved.Name)"
        }
        if ($Mode -ne 'Backup') {
            $needForward=$Mode -in 'ForwardOn','ForwardOff','Repair'
            $needMetric=$Mode -in 'SetMetric','AutoMetric','RestoreMetric','Repair'
            if (($needForward -and !$before.ActiveStore.Forwarding) -or ($needMetric -and (!$before.ActiveStore.AutomaticMetric -or
                (Test-MissingManualMetric $before.ActiveStore) -or (Test-MissingManualMetric $before.PersistentStore)))) {
                throw 'IPv4 配置不完整，无法确定待修改参数的原值。'
            }
            $done=if ($ipv6) { $state.IPv6Enabled -eq $enable }
                else { (Test-DesiredSettings $state.Active $Mode $DesiredMetric -MetricPlan $metricPlan) -and (Test-DesiredSettings $state.Saved $Mode $DesiredMetric -MetricPlan $metricPlan -Persistent) }
            if ($done) { $state.Status='已符合目标，无需写入。'; return $state }
        }
        if ($PlanOnly) { $state.Status='已通过备份预检，未写入。'; return $state }

        $receipt.Stage='保存本次备份'
        $directory=New-RepairDirectory
        $digest=Write-RepairRecord $directory 'adapter-before.json' $before
        if (!$digest -or (Get-RepairDigest (Join-Path $directory 'adapter-before.json')) -ne $digest) {
            throw '无法验证本次网卡备份，未写入。'
        }
        $receipt.BeforeSha256=$digest
        Assert-AdapterIdentity $Adapter
        if ($Mode -eq 'Backup') {
            $state.Status='已保存本次配置，未修改网络。'
        } elseif ($ipv6) {
            $receipt.Stage='IPv6 绑定'
            $binding=Find-IPBinding $Adapter @(Get-DeviceBindings $Adapter) ms_tcpip6
            if ($null -eq $binding.Enabled -or $binding.Enabled -ne $state.IPv6Enabled) { throw '备份后 IPv6 绑定已变化，请重新检查。' }
            Assert-AdapterIdentity $Adapter
            $receipt.Attempted+=@('IPv6Binding')
            Set-IPv6Binding $binding $enable
            $receipt.Stage='核对 IPv6 绑定'
            $state.IPv6Enabled=Wait-IPv6Binding $Adapter $enable
            $receipt.Verified+=@('IPv6Binding')
            $state.Status='IPv6 绑定已读回核实。'
        } else {
            $receipt.Stage='核对本次备份和当前 IPv4 配置'
            $stores=Read-AdapterState $Adapter $Netsh $Mode
            Assert-AdapterIdentity $Adapter
            if ($before.IPv4Binding -ne $stores.IPv4Enabled -or $before.PersistentEntryPresent -ne $stores.SavedExists) {
                throw '备份后 IPv4 绑定或持久条目已变化。请重新检查。'
            }
            Assert-SnapshotFields $before.ActiveStore $stores.Active $needForward $needMetric
            Assert-SnapshotFields $before.PersistentStore $stores.Saved $needForward $needMetric
            if (!(Test-DesiredSettings $stores.Saved $Mode $DesiredMetric -MetricPlan $metricPlan -Persistent)) {
                $receipt.Stage='持久配置'
                $receipt.Attempted+=@('PersistentStore')
                if ($savedMode -eq 'AutoMetric') { $receipt.Attempted+=@('ActiveStore') }
                Set-RepairPersistent $Netsh $Adapter.ifIndex $savedMode $savedMetric
                Assert-AdapterIdentity $Adapter
                $stores=Get-AdapterStores $Adapter $Netsh
                if (!(Test-DesiredSettings $stores.Saved $Mode $DesiredMetric -MetricPlan $metricPlan -Persistent)) { throw '持久配置未通过读回核对，已停止后续写入。' }
                $receipt.Verified+=@('PersistentStore')
            }
            if (!(Test-DesiredSettings $stores.Active $Mode $DesiredMetric -MetricPlan $metricPlan)) {
                Assert-AdapterIdentity $Adapter
                # Switching the persistent metric to automatic may itself enable it in the active store.
                $coupledAuto=($savedMode -eq 'AutoMetric' -and $receipt.Verified -contains 'PersistentStore' -and $stores.Active.AutomaticMetric -eq 'Enabled')
                if (!$coupledAuto) { Assert-SnapshotFields $before.ActiveStore $stores.Active $needForward $needMetric }
                $receipt.Stage='活动配置'
                if ($receipt.Attempted -notcontains 'ActiveStore') { $receipt.Attempted+=@('ActiveStore') }
                Set-RepairActive $Adapter.ifIndex $activeMode $activeMetric
            }
            $receipt.Stage='最终核对'
            Assert-AdapterIdentity $Adapter
            $stores=Get-AdapterStores $Adapter $Netsh
            Assert-AdapterIdentity $Adapter
            if (!(Test-DesiredSettings $stores.Active $Mode $DesiredMetric -MetricPlan $metricPlan)) { throw '活动配置没有达到预期状态。' }
            if ($receipt.Attempted -contains 'ActiveStore') { $receipt.Verified+=@('ActiveStore') }
            if (!(Test-DesiredSettings $stores.Saved $Mode $DesiredMetric -MetricPlan $metricPlan -Persistent)) { throw '最终持久配置没有达到预期状态。' }
            $state.Active=$stores.Active
            $state.Saved=$stores.Saved
            $state.SavedExists=$stores.SavedExists
            $state.Status='活动和持久配置均已核实。'
        }
        $receipt.Outcome='COMPLETED'
    } catch {
        if ($PlanOnly) { throw }
        $reason=$_.Exception.Message
        $receipt.Error=$reason
        if ($receipt.Verified.Count) { $receipt.Outcome='PARTIAL' }
        elseif ($receipt.Attempted.Count) { $receipt.Outcome='UNCONFIRMED' }
    }
    $receipt.FinishedUtc=[datetime]::UtcNow.ToString('o')
    try {
        # Even a failure before snapshot construction should leave a diagnostic receipt.
        if (!$directory) { $directory=New-RepairDirectory }
        [void](Write-RepairRecord $directory 'adapter-result.json' $receipt)
    } catch { throw "结果记录未能保存。$reason $($_.Exception.Message) 请检查当前配置。$directory" }
    if ($reason) {
        $stage=switch ($receipt.Outcome) {
            'ABORTED' {'未开始写入'}
            'PARTIAL' {'仅部分写入已核实'}
            default {'写入结果未确认'}
        }
        throw "$stage。$reason 记录目录 $directory"
    }
    $state.BackupDirectory=$directory
    return $state
}

# Protocol settings are single-interface edits. A stale preview must not authorize a
# change after a reconnect, DHCP renewal, VPN policy update or external edit.
function Convert-ProtocolValue([string]$Key,[string]$Value) {
    if ($Key -cnotin 'Dns4','Dns6','Mtu4','Mtu6','Metric6','Forward6') { throw '未知设置项。' }
    if ($Key -eq 'Forward6') {
        if ($Value -cnotin 'Enabled','Disabled') { throw 'IPv6 转发仅支持开启或关闭。' }
        return $Value
    }
    if ($Key -eq 'Metric6') {
        if ($Value -cne 'auto' -and $Value -cnotmatch '\A[1-9][0-9]{0,3}\z') { throw 'IPv6 跃点只接受自动或 1 至 9999。' }
        return $Value
    }
    $v4=$Key.EndsWith('4')
    if ($Key.StartsWith('Mtu')) {
        $min=if ($v4) { 576 } else { 1280 }
        if ($Value -cnotmatch '\A[1-9][0-9]{2,4}\z' -or [int]$Value -lt $min -or [int]$Value -gt 65535) {
            throw "请输入 $min 至 65535 的 MTU。"
        }
        return $Value
    }
    if ($Value -ceq 'auto') { return $Value }
    $values=$Value.Split(',')
    if ($values.Count -gt 4) { throw '最多指定 4 个 DNS 地址。' }
    $unique=@()
    foreach ($item in $values) {
        $ip=$null
        if (![Net.IPAddress]::TryParse($item,[ref]$ip) -or $ip.ToString() -cne $item -or
            ($v4 -and ($ip.AddressFamily -ne 'InterNetwork' -or $ip.GetAddressBytes()[0] -in 0,255 -or $ip.GetAddressBytes()[0] -ge 224)) -or
            (!$v4 -and ($ip.AddressFamily -ne 'InterNetworkV6' -or $item -eq '::' -or $item.Contains('%') -or $ip.IsIPv6Multicast -or $ip.IsIPv4MappedToIPv6))) {
            throw 'DNS 地址无效或协议不匹配。'
        }
        if ($unique -contains $item) { throw 'DNS 地址重复。' }
        $unique+=$item
    }
    return ($unique -join ',')
}
function Get-StaticDns($Adapter,[string]$Family) {
    $service=if ($Family -eq 'IPv4') { 'Tcpip' } else { 'Tcpip6' }
    $path='HKLM:\SYSTEM\CurrentControlSet\Services\'+$service+'\Parameters\Interfaces\'+([guid]$Adapter.InterfaceGuid).ToString('B')
    $key=Get-Item -LiteralPath $path -ErrorAction Stop
    try { $raw=$key.GetValue('NameServer','',[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
    if ($raw -isnot [string]) { throw '无法确认 DNS 来源。' }
    if (!$raw.Trim()) { return '' }
    $items=foreach ($address in ($raw.Trim() -split '[,\s]+')) { ([ipaddress]$address).ToString() }
    return ($items -join ',')
}
function Get-IPv6MetricValue($Row,[int]$Index,[string]$Store) {
    if ($Store -eq 'persistent' -and (!$Row -or ([string]::IsNullOrWhiteSpace([string]$Row.AutomaticMetric) -and $null -eq $Row.InterfaceMetric))) { return 'default' }
    if ($Row.AutomaticMetric -eq 'Enabled') { return 'auto' }
    if ($Row.AutomaticMetric -ne 'Disabled') { throw '无法确认 IPv6 跃点模式。' }
    $verified=Resolve-StoreMetric $Row (Join-Path $env:SystemRoot 'System32\netsh.exe') $Index $Store ipv6
    if ([string]$verified.InterfaceMetric -notmatch '^\d+$') { throw '原 IPv6 手动跃点未核实。' }
    return [string]$verified.InterfaceMetric
}
function Test-ProtocolValue($Data,[string]$Value) {
    if ($Data.Key -eq 'Metric6' -and $Value -eq 'auto') {
        return $Data.Current -ceq 'auto' -and $Data.Stored -cin 'default','auto'
    }
    return $Data.Stored -ceq $Value -and ($Value -ceq 'auto' -or $Data.Current -ceq $Value)
}
# A snapshot is allocated for one read-only list only. Single-setting
# previews, writes and verification always read live, independent values.
function Get-ProtocolRows($Adapter,[string]$Family,[string]$Store,$Snapshot=$null) {
    $slot=$Family+$Store
    if($null -ne $Snapshot -and $Snapshot.MergeFamilies -and !$Snapshot.ContainsKey("All"+$Store)) {
        $Snapshot["All"+$Store]=$true
        try {
            if($Store -eq 'ActiveStore'){
                $dual=@(Get-NetIPInterface -InterfaceIndex ([int]$Adapter.ifIndex) -PolicyStore ActiveStore -ErrorAction Stop)
            }else{
                $dual=@(Get-NetIPInterface -PolicyStore PersistentStore -ErrorAction Stop)
                $dual=@(Select-SavedConfigurations $Adapter $dual)
            }
            foreach($v in 4,6) {
                $af=if($v -eq 4){2}else{23}
                $group=@($dual | Where-Object { [string]$_.AddressFamily -in "IPv$v",[string]$af })
                if($group.Count){ $Snapshot["IPv"+$v+$Store]=@{Rows=$group} }
                elseif($Store -eq 'PersistentStore' -and !@($dual|Where-Object {!$_.AddressFamily}).Count) {
                    $Snapshot["IPv"+$v+$Store]=@{Rows=@()}
                }
            }
        } catch { Write-Verbose 'Dual family read unavailable, retrying each family separately.' }
    }
    if ($null -ne $Snapshot -and $Snapshot.ContainsKey($slot)) {
        $cached=$Snapshot[$slot]
        if ($cached.Error) { throw $cached.Error }
        return $cached.Rows
    }
    try {
        if ($Store -eq 'ActiveStore') {
            $rows=@(Get-NetIPInterface -InterfaceIndex ([int]$Adapter.ifIndex) -AddressFamily $Family -PolicyStore ActiveStore -ErrorAction Stop)
        } else {
            try { $rows=@(Get-NetIPInterface -AddressFamily $Family -PolicyStore PersistentStore -ErrorAction Stop) }
            catch { if ($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*') { throw }; $rows=@() }
            $rows=@(Select-SavedConfigurations $Adapter $rows)
        }
        if ($null -ne $Snapshot) { $Snapshot[$slot]=@{Rows=$rows} }
        return $rows
    } catch {
        if ($null -ne $Snapshot) { $Snapshot[$slot]=@{Error=$_} }
        throw
    }
}
function Read-ProtocolOption($Adapter,[string]$Key,$Snapshot=$null) {
    $family='IPv'+$Key[-1]
    $idx=[int]$Adapter.ifIndex
    $active=@(Get-ProtocolRows $Adapter $family ActiveStore $Snapshot)
    if ($idx -le 0 -or $active.Count -ne 1 -or $active[0].InterfaceAlias -cne $Adapter.Name -or $active[0].InterfaceIndex -ne $idx) {
        throw "无法核实 $family 接口。"
    }
    $row=$null
    if ($Key.StartsWith('Dns')) {
        $af=if ($family -eq 'IPv4') { 2 } else { 23 }
        if($null -ne $Snapshot -and $Snapshot.MergeFamilies) {
            if(!$Snapshot.ContainsKey('DnsRows')){
                try{$Snapshot.DnsRows=@(Get-DnsClientServerAddress -InterfaceIndex $idx -ErrorAction Stop)}
                catch{$Snapshot.DnsRows=@()}
            }
            $matchesDns=@($Snapshot.DnsRows|Where-Object {[int]$_.AddressFamily -eq $af})
            if(!$matchesDns.Count){$matchesDns=@(Get-DnsClientServerAddress -InterfaceIndex $idx -AddressFamily $family -ErrorAction Stop)}
        } else {
            $matchesDns=@(Get-DnsClientServerAddress -InterfaceIndex $idx -AddressFamily $family -ErrorAction Stop)
        }
        $row=$matchesDns[0]
        if ($matchesDns.Count -ne 1 -or $row.InterfaceIndex -ne $idx -or $row.InterfaceAlias -cne $Adapter.Name -or [int]$row.AddressFamily -ne $af) {
            throw '无法确认此接口的 DNS 配置。'
        }
        $current=(@(foreach ($address in $row.ServerAddresses) { ([ipaddress]$address).ToString() }) -join ',')
        $stored=Get-StaticDns $Adapter $family
        if ($stored -and $stored -cne $current) { throw '当前 DNS 与网卡的手动配置不一致，请检查 VPN 或策略。' }
        if (!$stored) { $stored='auto' }
    } else {
        $entries=@(Get-ProtocolRows $Adapter $family PersistentStore $Snapshot)
        if ($entries.Count -gt 1) { throw '持久配置不唯一。' }
        if ($Key -eq 'Metric6') {
            $current=Get-IPv6MetricValue $active[0] $idx active
            $stored=Get-IPv6MetricValue $entries[0] $idx persistent
        } elseif ($Key -eq 'Forward6') {
            $current=[string]$active[0].Forwarding
            $stored=[string]$entries[0].Forwarding
            if (!$stored -or $stored -eq 'Default') { $stored='default' }
            if ($current -notin 'Enabled','Disabled' -or $stored -notin 'Enabled','Disabled','default') { throw '无法确认原 IPv6 转发状态。' }
        } else {
            $current=[string]$active[0].NlMtu
            if ($current -notmatch '^[1-9][0-9]*$') { throw '无法确认当前 MTU。' }
            $stored=[string]$entries[0].NlMtu
            if (!$stored -or $stored -eq 'Default') { $stored='default' }
            elseif ($stored -notmatch '^[1-9][0-9]*$') { throw '无法核实持久 MTU。' }
        }
    }
    $data=[ordered]@{Key=$Key;Current=$current;Stored=$stored;Index=$idx;Name=$Adapter.Name;Guid=([guid]$Adapter.InterfaceGuid).ToString('D')}
    if ($Key -eq 'Metric6' -and $current -eq 'auto') { $data['Effective']=[string]$active[0].InterfaceMetric }
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $data['Stamp']=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($data|ConvertTo-Json -Compress)))).Replace('-','') }
    finally { $sha.Dispose() }
    [pscustomobject]@{Data=$data;DnsRow=$row}
}
function Get-ProtocolOptions($Adapter) {
    $snapshot=@{}
    $items=@(foreach ($key in 'Dns4','Mtu4','Dns6','Mtu6','Metric6','Forward6') {
        try { (Read-ProtocolOption $Adapter $key $snapshot).Data }
        catch {
            $message=if ($_.FullyQualifiedErrorId -like 'CmdletizationQuery_NotFound*') { '此协议没有可用接口。' } else { $_.Exception.Message }
            @{Key=$key;Error=$message}
        }
    })
    Assert-AdapterIdentity $Adapter
    ConvertTo-Json -InputObject $items -Compress -Depth 3
}
function Invoke-ProtocolChange($Adapter,[string]$Request,[bool]$PlanOnly) {
    if ($Request -cnotmatch '\A(Dns[46]|Mtu[46]|Metric6|Forward6)\|([A-F0-9]{64})\|([^|\r\n]{1,200})\z') { throw '请先读取此网卡的协议设置并核对原值。' }
    $key=$Matches[1]; $stamp=$Matches[2]
    $value=Convert-ProtocolValue $key $Matches[3]
    $family='IPv'+$key[-1]
    $first=(Read-ProtocolOption $Adapter $key).Data
    Assert-AdapterIdentity $Adapter
    if ($first.Stamp -cne $stamp) { throw '网卡或原值已改变，请重新打开协议设置核对。' }
    if (Test-ProtocolValue $first $value) { return '已符合目标，无需写入。' }
    if ($PlanOnly) { return '已核对原值，未写入网卡或创建备份。' }
    $dir=New-RepairDirectory
    $record=[ordered]@{FormatVersion=3;InterfaceGuid=$first.Guid;Action=$key;Requested=$value;Outcome='ABORTED';Error=$null}
    try {
        $snapshot=[ordered]@{FormatVersion=3;CapturedUtc=[datetime]::UtcNow.ToString('o');InterfaceGuid=$first.Guid;Action=$key;Original=$first}
        $hash=Write-RepairRecord $dir 'adapter-before.json' $snapshot
        if (!$hash -or $hash -cne (Get-RepairDigest (Join-Path $dir 'adapter-before.json'))) { throw '原值备份核对失败，未写入。' }
        $record['BeforeSha256']=$hash
        $check=Read-ProtocolOption $Adapter $key
        Assert-AdapterIdentity $Adapter
        if ($check.Data.Stamp -cne $stamp) { throw '备份后配置已变化，未覆盖外部修改。' }
        $record.Outcome='UNCONFIRMED'
        if ($key.StartsWith('Dns')) {
            # Target the exact per-family CIM object, never a wildcard name or both families.
            if ($value -ceq 'auto') { Set-DnsClientServerAddress -InputObject $check.DnsRow -ResetServerAddresses -ErrorAction Stop }
            else { Set-DnsClientServerAddress -InputObject $check.DnsRow -ServerAddresses ($value.Split(',')) -ErrorAction Stop }
        } elseif ($key -eq 'Metric6') {
            if ($value -ceq 'auto') { Set-NetIPInterface -InterfaceIndex $first.Index -AddressFamily IPv6 -AutomaticMetric Enabled -ErrorAction Stop }
            else { Set-NetIPInterface -InterfaceIndex $first.Index -AddressFamily IPv6 -InterfaceMetric ([uint32]$value) -ErrorAction Stop }
        } elseif ($key -eq 'Forward6') {
            Set-NetIPInterface -InterfaceIndex $first.Index -AddressFamily IPv6 -Forwarding $value -ErrorAction Stop
        } else {
            Set-NetIPInterface -InterfaceIndex $first.Index -AddressFamily $family -NlMtuBytes ([uint32]$value) -ErrorAction Stop
        }
        Assert-AdapterIdentity $Adapter
        $after=(Read-ProtocolOption $Adapter $key).Data
        Assert-AdapterIdentity $Adapter
        $record['ReadBack']=$after
        if (!(Test-ProtocolValue $after $value)) { throw '写入后重新读取的配置与目标不符。' }
        $record.Outcome='COMPLETED'
    } catch {
        $record.Error=$_.Exception.Message
        $reason=if ($record.Outcome -eq 'ABORTED') { '未执行写入' } else { '修改可能已生效，结果未核实' }
        throw "$reason。$($record.Error) 记录目录 $dir"
    } finally {
        $record['FinishedUtc']=[datetime]::UtcNow.ToString('o')
        try { [void](Write-RepairRecord $dir 'adapter-result.json' $record) }
        catch { throw "无法保存操作结果，请检查网络和备份。$dir $($record.Error) $($_.Exception.Message)" }
    }
    $name=if ($key.StartsWith('Dns')) { 'DNS' } elseif ($key -eq 'Metric6') { '跃点' } elseif ($key -eq 'Forward6') { '转发' } else { 'MTU' }
    $labels=@{auto='自动';default='系统默认';Enabled='开启';Disabled='关闭'}
    $display=@(foreach ($item in $value,$after.Current,$first.Current,$first.Stored) {
        if ($labels.ContainsKey($item)) { $labels[$item] } elseif (!$item) { '无' } else { $item }
    })
    "$family $name 已核实 · $($display[0])。当前值 $($display[1])"
    "原活动值 $($display[2]) · 原持久配置 $($display[3])"
    "备份与操作记录 $dir"
}

function Format-IPStore($Store,[string]$DefaultText) {
    $copy=Get-StoreSnapshot $Store
    $flag=if ($copy.Forwarding -eq 'Enabled') { '开启' } elseif ($copy.Forwarding -eq 'Disabled') { '关闭' } else { $DefaultText }
    $auto=if ($copy.AutomaticMetric -eq 'Enabled') { '自动' } elseif ($copy.AutomaticMetric -eq 'Disabled') { '手动' } else { $DefaultText }
    $metric=if ($null -eq $copy.InterfaceMetric) { $DefaultText } else { $copy.InterfaceMetric }
    "IPv4 转发 $flag，跃点 $auto / $metric"
}
function Write-AdapterState($State) {
    if ($State.Status) { Write-Output $State.Status }
    if ($State.BackupDirectory) { Write-Output ("备份与操作记录 "+$State.BackupDirectory) }
    if ($State.Note) { Write-Output $State.Note }
    foreach ($errorText in $State.ReadErrors) { Write-Output $errorText }
    if ($null -ne $State.Active) {
        Write-Output ('当前    '+(Format-IPStore $State.Active '未返回'))
        if (!$State.SavedExists) { Write-Output '持久    无独立条目，使用系统默认配置。' }
        else { Write-Output ('持久    '+(Format-IPStore $State.Saved '默认')) }
    }
    $v6=if ($null -eq $State.IPv6Enabled) { '不可用' } elseif ($State.IPv6Enabled) { '已开启' } else { '已关闭' }
    Write-Output "IPv6 绑定    $v6"
}
function Invoke-AdapterBatch($Ids,[string]$Mode,[string]$Netsh,[bool]$PlanOnly,[int]$DesiredMetric=0,[string]$Reference,$CheckCards=$null) {
    # Only share discovery within a single read-only check. Keep per-card identity
    # checks and independent netsh verification. Writes always re-read live data.
    $observed=@{}
    $afterRead=$null
    if ($Mode -eq 'Check') {
        if ($null -eq $CheckCards) { $CheckCards=@(Get-PresentAdapters) }
        $snapshot=@{Failed=$false;Bindings=@()}
        try { $snapshot.Bindings=@(Get-IPBindings) } catch { $snapshot.Failed=$true }
        foreach ($id in $Ids) {
            try {
                $nic=Get-TargetAdapter $CheckCards $id
                $observed[$id]=Read-AdapterState $nic $Netsh $Mode $snapshot
            } catch { $observed[$id]=$_.Exception }
        }
        # Read the final identities together, after every single-interface read.
        # Fall back to a fresh enumeration per adapter on provider failure.
        try { $afterRead=@(Get-PresentAdapters) } catch { $afterRead=$null }
    }
    $failed=0
    $passed=0
    $skipped=0
    $verifiedIds=[Collections.Generic.List[string]]::new()
    foreach ($id in $Ids) {
        $name=$id.ToString('D')
        try {
            if ($Mode -eq 'Check' -and $null -ne $CheckCards) { $adapter=Get-TargetAdapter $CheckCards $id }
            else { $adapter=Get-TargetAdapter @(Get-PresentAdapters) $id }
            $name=$adapter.Name
            Write-Output "〔$name〕接口 $($adapter.ifIndex) · $($adapter.Status)"
            if ($Mode -eq 'Check') {
                $state=$observed[$id]
                if ($state -is [Exception]) { throw $state }
                if (!$state) { throw '未收到此网卡的检查结果。' }
                Assert-AdapterIdentity $adapter $afterRead
            } else {
                $state=Invoke-VerifiedRepair $adapter $Netsh $Mode -PlanOnly:$PlanOnly -DesiredMetric $DesiredMetric -Reference $Reference
            }
            Write-AdapterState $state
            if ($Mode -eq 'Check') {
                if ($state.ReadErrors.Count) { $failed++; continue }
                if ($null -eq $state.Active -and $null -eq $state.IPv6Enabled) { $skipped++; Write-Output '[不适用] 没有可检查的 IP 接口。'; continue }
            }
            $passed++
            if (!$PlanOnly -and $Mode -in 'Repair','LockIPv6') { $verifiedIds.Add($id.ToString('D')) }
        } catch {
            Write-Output "未完成 · $name · $($_.Exception.Message)"
            $failed++
        }
    }
    if ($Mode -eq 'Check') { Write-Output "本次共 $($Ids.Count) 张网卡，检查成功 $passed，不适用 $skipped，读取失败 $failed。" }
    elseif ($Ids.Count -gt 1) { Write-Output "本次共 $($Ids.Count) 张网卡，完成 $passed，未完成 $failed。" }
    if ($failed) {
        if ($verifiedIds.Count) { Write-Output ('[已核实网卡] '+($verifiedIds -join ',')) }
        throw "有 $failed 张网卡未完成，请查看逐卡结果。"
    }
}

# Shared, verified helpers for the embedded configuration window.
if ($Action -eq 'Library') { return }

$previousEncoding = [Console]::OutputEncoding
$mutex = $null
$owned = $false
try {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    if (($Action -eq 'SetMetric') -ne $PSBoundParameters.ContainsKey('Metric')) {
        throw '仅 SetMetric 操作需要指定 -Metric，范围为 1 至 9999。'
    }
    if (($Action -eq 'RestoreMetric') -ne $PSBoundParameters.ContainsKey('BackupId') -or
        ($Action -eq 'RestoreMetric' -and (!$AdapterGuid -or !$BackupId))) { throw '还原跃点须指定一张网卡的 -AdapterGuid 和本机 -BackupId。' }
    if (($Action -eq 'Configure') -ne $PSBoundParameters.ContainsKey('Setting')) { throw '仅 Configure 操作需指定 -Setting。' }
    if ($Action -in 'Options','Configure' -and !$AdapterGuid) { throw '协议设置仅支持指定一张网卡。' }
    if ($Action -eq 'Inventory') { Get-Inventory -Discover; return }
    $devices=@(Get-PresentAdapters)
    if ($Action -eq 'Options') {
        $ids=@(Get-TargetIds $devices)
        Get-ProtocolOptions (Get-TargetAdapter $devices $ids[0])
    }
    elseif ($Action -eq 'ListMetrics') {
        if (!$AdapterGuid) { throw '查看可还原备份须指定单张网卡的 -AdapterGuid。' }
        $ids=@(Get-TargetIds $devices)
        Get-MetricChoices (Get-TargetAdapter $devices $ids[0])
    }
    else {
        $ids=@(Get-TargetIds $devices)
        if ($AllAdapters -and $Action -ne 'Check') {
            $ids=@(foreach ($item in (Get-Inventory $devices -AsObjects)) {
                $supported=if ($Action -eq 'Backup') { $item.HasIPv4 -or $item.IPv6Binding -ne 'Unavailable' }
                elseif ($Action -in 'LockIPv6','EnableIPv6') { $item.IPv6Binding -ne 'Unavailable' }
                elseif ($Action -eq 'Repair') { $item.HasIPv4 -and !$item.MetricIssue -and !$item.ForwardIssue }
                elseif ($Action -in 'SetMetric','AutoMetric') { $item.HasIPv4 -and !$item.MetricIssue }
                else { $item.HasIPv4 -and !$item.ForwardIssue }
                if ($supported) { [guid]$item.Guid }
                else { $why=(@($item.IPv4Issue,$item.IPv6Issue,$item.MetricIssue,$item.ForwardIssue) | Where-Object { $_ }) -join '、'
                    if (!$why) { $why='没有适用的协议接口' }
                    [Console]::Error.WriteLine("跳过 $($item.Name)，$why。") }
            })
            if (!$ids.Count) { throw '未找到支持该操作的网卡。' }
        }
        $plan=$false
        if ($Action -ne 'Check') {
            $label=@{
                Configure="修改单卡协议设置（$Setting）"
                Backup='保存网卡参数备份'; Repair='关闭 IPv4 转发，设手动跃点数 5'
                ForwardOn='开启 IPv4 转发'; ForwardOff='关闭 IPv4 转发'
                LockIPv6='关闭 IPv6 绑定'; EnableIPv6='开启 IPv6 绑定'
                SetMetric="设 IPv4 接口跃点为 $Metric"; AutoMetric='恢复 IPv4 自动跃点'; RestoreMetric='从本机同 GUID 备份还原原始跃点'
            }
            $approved=$PSCmdlet.ShouldProcess(($ids -join ', '),$label[$Action])
            if (!$approved -and !$WhatIfPreference) { return }
            $plan=[bool]$WhatIfPreference
            if (!$plan) {
                $user=[Security.Principal.WindowsIdentity]::GetCurrent()
                if ($Action -ne 'Backup' -and !([Security.Principal.WindowsPrincipal]::new($user)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
                    throw '写入网卡配置需要管理员权限。'
                }
                $mutex=[Threading.Mutex]::new($false,'Global\WindowsNetworkReset-7A801BAE-1F68-4E5A-84EE-3122175A81C1')
                try { $owned=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
                if (!$owned) { throw '已有网卡操作或全机网络重置正在执行，请在结束后重试。' }
            }
        }
        if ($Action -eq 'Configure') {
            Invoke-ProtocolChange (Get-TargetAdapter $devices $ids[0]) $Setting $plan
            return
        }
        Invoke-AdapterBatch $ids $Action (Join-Path $env:SystemRoot 'System32\netsh.exe') $plan $Metric $BackupId $devices
    }
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
} finally {
    if ($owned) { $mutex.ReleaseMutex() }
    if ($null -ne $mutex) { $mutex.Dispose() }
    [Console]::OutputEncoding = $previousEncoding
}
