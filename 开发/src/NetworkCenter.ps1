#requires -Version 5.1
# Loaded in a separate, noninteractive worker after the verified adapter library.
# This file only declares functions. Nothing runs until the host sends a typed request.
function Get-CenterDigest($Value) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try {
        $raw=ConvertTo-Json -InputObject $Value -Compress -Depth 12
        [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($raw))).Replace('-','')
    } finally { $sha.Dispose() }
}
function Convert-FieldMap($Object) {
    $map=[ordered]@{}
    if ($null -eq $Object) { return $map }
    $names=if ($Object -is [Collections.IDictionary]) { $Object.Keys } else { $Object.PSObject.Properties.Name }
    foreach ($key in ($names | Sort-Object)) {
        if ($key -cnotmatch '\A[A-Za-z][A-Za-z0-9]{0,31}\z' -or $map.Count -ge 48) { throw '选项名称无效。' }
        $value=$Object.$key
        if ($null -ne $value -and $value -isnot [string]) { throw '选项必须为文本。' }
        if (([string]$value).Length -gt 2000 -or $value -match '[\x00-\x08\x0b-\x1f]') { throw '选项过长或含控制字符。' }
        $map[$key]=([string]$value).Trim()
    }
    return $map
}
function Test-Maps($A,$B) {
    (Get-CenterDigest (Convert-FieldMap $A)) -ceq (Get-CenterDigest (Convert-FieldMap $B))
}
function Get-FixedNumber([string]$Value,[int]$Min,[int]$Max,[string]$Label) {
    if ($Value -cnotmatch '\A(0|[1-9][0-9]{0,8})\z' -or [int]$Value -lt $Min -or [int]$Value -gt $Max) {
        throw "$Label 请输入 $Min 到 $Max 的整数。"
    }
    return [int]$Value
}
function Get-IpText([string]$Value,[int]$Family=0,[switch]$AllowZero,[switch]$HostAddress) {
    $ip=$null
    $text=$Value.Trim()
    if ($text -notmatch '\A[0-9A-Fa-f.:]+\z' -or ![Net.IPAddress]::TryParse($text,[ref]$ip)) { throw "IP 地址格式不正确，请检查 $Value" }
    $v4=$ip.AddressFamily -eq 'InterNetwork'
    if (($Family -eq 4 -and !$v4) -or ($Family -eq 6 -and $v4) -or ($v4 -and $text -cne $ip.ToString()) -or
        (!$v4 -and ($ip.IsIPv4MappedToIPv6 -or $ip.IsIPv6Multicast)) -or ($v4 -and $ip.GetAddressBytes()[0] -ge 224)) { throw "协议或地址不适用，请检查 $Value" }
    if (($v4 -and $ip.GetAddressBytes()[0] -eq 0 -and (!$AllowZero -or $text -ne '0.0.0.0')) -or (!$v4 -and !$AllowZero -and $ip.Equals([Net.IPAddress]::IPv6Any))) { throw '此处需要具体的单播地址。' }
    if ($HostAddress -and ([Net.IPAddress]::IsLoopback($ip) -or (!$v4 -and $ip.IsIPv6LinkLocal))) { throw '不能手动分配环回地址或 IPv6 链路本地地址。' }
    $ip.ToString()
}
function Get-PrefixLength([string]$Value,[int]$Family,[int]$Minimum=1) {
    if ($Family -eq 4 -and $Value.Contains('.')) {
        if ($Value -notmatch '\A[0-9]{1,3}(\.[0-9]{1,3}){3}\z') { throw '请输入有效的子网掩码。' }
        $bits=($Value.Split('.') | ForEach-Object {
            $octet=Get-FixedNumber $_ 0 255 '掩码'
            [Convert]::ToString($octet,2).PadLeft(8,'0')
        }) -join ''
        if ($bits -notmatch '^1*0*$') { throw '子网掩码中的 1 必须连续。' }
        $Value=[string]$bits.TrimEnd('0').Length
    }
    $max=if ($Family -eq 4) {32} else {128}
    Get-FixedNumber $Value $Minimum $max '前缀长度'
}
function Get-NetworkPrefix([string]$Address,[int]$Length) {
    $bytes=([ipaddress]$Address).GetAddressBytes()
    for ($i=0;$i -lt $bytes.Length;$i++) {
        $bits=[math]::Max(0,[math]::Min(8,$Length-8*$i))
        $bytes[$i]=$bytes[$i] -band (255 -shl (8-$bits))
    }
    [ipaddress]::new($bytes).ToString()
}
function Split-AddressList([string]$Text) {
    foreach ($part in ($Text -split '[,，;；\s]+')) { if ($part) { $part.Trim() } }
}
function Convert-DnsList([string]$Text,[int]$Family) {
    if ($Text -eq 'auto' -and $Family) { return 'auto' }
    $servers=@()
    foreach ($ip in (Split-AddressList $Text)) {
        $address=Get-IpText $ip $Family
        if ($servers -contains $address) { throw 'DNS 服务器不能重复。' }
        $servers+=$address
    }
    if (!$servers.Count -or $servers.Count -gt 4) { throw '请填写 1 至 4 个 DNS 地址，自动获取请填 auto。' }
    $servers -join ','
}
function Test-IPv4Endpoint([string]$Address,[int]$Prefix) {
    if ($Prefix -ge 31) { return $true }
    $bits=([ipaddress]$Address).GetAddressBytes() | ForEach-Object { [Convert]::ToString($_,2).PadLeft(8,'0') }
    return (($bits -join '').Substring($Prefix) -notmatch '^(0+|1+)$')
}
function Convert-Hosts([string]$Text,[int]$Family) {
    $rows=@(); $seen=@()
    foreach ($part in (Split-AddressList $Text)) {
        $p=$part.Split('/')
        if ($p.Count -ne 2) { throw '每个地址需要附带 /前缀长度 或 /子网掩码。' }
        $addr=Get-IpText $p[0] $Family -HostAddress
        $prefix=Get-PrefixLength $p[1] $Family
        if ($seen -contains $addr) { throw 'IP 地址重复。' }
        if ($Family -eq 4 -and !(Test-IPv4Endpoint $addr $prefix)) { throw '请勿使用网络号或广播地址。' }
        $seen+=$addr
        $rows+="$addr/$prefix"
    }
    if (!$rows.Count -or $rows.Count -gt 32) { throw '请输入 1 至 32 个不同的固定地址。' }
    ($rows | Sort-Object) -join ','
}
function Convert-Gateways([string]$Text,[int]$Family,[string]$Addresses) {
    $rows=@(); $seen=@()
    foreach ($part in (Split-AddressList $Text)) {
        $p=$part.Split('@')
        if ($p.Count -gt 2) { throw '网关格式为 地址@跃点。' }
        $hop=Get-IpText $p[0] $Family
        if ([ipaddress]::IsLoopback([ipaddress]$hop) -or $seen -contains $hop) { throw '网关不能是环回地址或重复地址。' }
        $cost=if ($p.Count -eq 1) { 0 } else { Get-FixedNumber $p[1] 0 65535 '网关跃点' }
        $reachable=$Family -eq 6 -and ([ipaddress]$hop).IsIPv6LinkLocal
        foreach($entry in $Addresses.Split(',')) {
            $pair=$entry.Split('/')
            if ($hop -eq $pair[0]) { throw '网关必须与本机地址不同。' }
            if ((Get-NetworkPrefix $hop $pair[1]) -eq (Get-NetworkPrefix $pair[0] $pair[1])) {
                if ($Family -eq 4 -and !(Test-IPv4Endpoint $hop $pair[1])) { throw '网关不能是网络号或广播地址。' }
                $reachable=$true
            }
        }
        if (!$reachable) { throw "网关 $hop 不在所填地址的网段内。请核对前缀或掩码。" }
        $seen+=$hop
        $rows+="$hop@$cost"
    }
    if ($rows.Count -gt 8) { throw '最多输入 8 个网关。' }
    ($rows|Sort-Object) -join ','
}
function Convert-AddressPlan($F) {
    $map=[ordered]@{}
    foreach($family in 4,6) {
        $mode=[string]$F."Mode$family"
        if (!$mode) { $mode='keep' }
        if ($mode -cnotin 'auto','static','keep') { throw '请选择自动、手动或保持现状。' }
        if ($mode -ne 'keep') {
            $map["Mode$family"]=$mode
            $addresses=''; $gateways=''
            if ($mode -eq 'static') {
                $addresses=Convert-Hosts $F."Ip$family" $family
                $gateways=Convert-Gateways $F."Gw$family" $family $addresses
            }
            $map["Ip$family"]=$addresses
            $map["Gw$family"]=$gateways
        }
        $dns=[string]$F."Dns$family"
        if ($dns -and $dns -cne 'keep') { $map["Dns$family"]=Convert-DnsList $dns $family }
    }
    if (!$map.Count) { throw '至少选择一个协议的地址或 DNS。' }
    return $map
}
function Get-CenterDevice([string]$Id,[switch]$IncludeOff,$ReadView=$null) {
    $guid=[guid]::Empty
    if (![guid]::TryParseExact($Id,'D',[ref]$guid) -or $guid -eq [guid]::Empty) { throw '请先指定一张网卡。' }
    $list=@(Get-NetAdapter -IncludeHidden -ErrorAction Stop)
    if($null -ne $ReadView){$ReadView.Cards=$list}
    $matchesCard=@($list | Where-Object {
        $_.InterfaceGuid -and [guid]$_.InterfaceGuid -eq $guid -and ($IncludeOff -or $_.Status -ne 'Not Present')
    })
    if ($matchesCard.Count -ne 1 -or (!$IncludeOff -and [int]$matchesCard[0].ifIndex -lt 1)) { throw '设备不在场或已更换，请刷新后重新确认。' }
    return $matchesCard[0]
}
function Get-CenterIdentity($Card) {
    if (!$Card) { return 'local' }
    [ordered]@{Guid=([guid]$Card.InterfaceGuid).ToString('D');Name=[string]$Card.Name;Index=[int]$Card.ifIndex;Model=[string]$Card.InterfaceDescription}
}
# A read-only view needs the four identity fields only. Require an exact
# live match, including index, at both ends of the request. Disconnected,
# IPv6-only and unusual virtual interfaces retain the full provider fallback.
function Get-ViewDevice($Request,[switch]$IdentityOnly,$ReadView=$null) {
    # Driver and Offload must build their revisions with the full provider.
    # Only the final name / model / GUID / index comparison can use IP Helper.
    if ($Request.Index -and (($IdentityOnly -and $Request.Kind -in 'Diagnose','Device','Driver','Offload') -or $Request.Kind -in 'Address','Route','RouteLookup','Stack','Profiles','Tracking','Gateways','SnapshotDetail','Snapshots','Tunnel','Quality','DNSLab')) {
        try {
            $id=[guid]::ParseExact([string]$Request.Id,'D')
            $candidates=@(foreach ($adapter in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
                if ($adapter.Id.Trim('{}') -eq $Request.Id) { $adapter }
            })
            if ($candidates.Count -eq 1 -and $id -ne [guid]::Empty) {
                $n=$candidates[0]
                if ($n.Name -ceq $Request.Name -and $n.Description -ceq $Request.Model -and $n.OperationalStatus -eq 'Up' -and
                    $n.Supports([Net.NetworkInformation.NetworkInterfaceComponent]::IPv4)) {
                    $index=$n.GetIPProperties().GetIPv4Properties().Index
                    if ($index -gt 0 -and $index -eq [int]$Request.Index) {
                        return [pscustomobject]@{InterfaceGuid=$id;Name=$n.Name;InterfaceDescription=$n.Description;ifIndex=$index;FastIdentity=$true}
                    }
                }
            }
        } catch { Write-Verbose 'Interface identity unavailable via IP Helper. Trying complete adapter provider.' }
    }
    Get-CenterDevice $Request.Id -IncludeOff:($Request.Kind -eq 'Device') -ReadView $ReadView
}
function Assert-ViewDevice($Card,$Request) {
    $latest=Get-ViewDevice $Request -IdentityOnly
    if($latest.Name -cne $Card.Name -or $latest.InterfaceDescription -cne $Card.InterfaceDescription -or
        [int]$latest.ifIndex -ne [int]$Card.ifIndex -or [guid]$latest.InterfaceGuid -ne [guid]$Card.InterfaceGuid) {
        throw '读取期间网卡身份已变化，请重新加载。'
    }
}
function Assert-CenterDevice($Card,[switch]$IncludeOff,[switch]$PassThru) {
    if (!$Card) { return }
    $target=Get-CenterDevice ([guid]$Card.InterfaceGuid).ToString('D') -IncludeOff:$IncludeOff
    if ((Get-CenterDigest (Get-CenterIdentity $Card)) -cne (Get-CenterDigest (Get-CenterIdentity $target))) { throw '网卡名称、型号或接口编号已改变，请重新核对。' }
    if($PassThru){return $target}
}
function New-CenterItem([string]$Title,$Values,[string]$Detail='',[string]$Token='',[string[]]$Options=@()) {
    [pscustomobject]@{Title=$Title;Values=$Values;Detail=$Detail;Token=$Token;Options=$Options}
}
function Get-OptionalNetRows([scriptblock]$Read) {
    try { & $Read }
    catch { if ($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*') { throw } }
}
function Get-FamilyInterface($Card,$Family,$Snapshot=$null) {
    $row=@(Get-ProtocolRows $Card "IPv$Family" ActiveStore $Snapshot)
    if ($row.Count -ne 1 -or $row[0].InterfaceAlias -cne $Card.Name -or [int]$row[0].InterfaceIndex -ne [int]$Card.ifIndex) { throw "IPv$Family 未启用或接口身份不一致。" }
    $row[0]
}
function Get-FamilyRows($Card,[int]$Family,[string]$Type,[string]$Store,$View=$null,$MatchRoute=$null) {
    # Each preview and verification uses a new isolated view. Only display requests may reuse a recent route read.
    $key=[string]$Card.InterfaceGuid+'|'+$Type+'|'+$Store
    if ($null -ne $View -and $View.ContainsKey($key)) { return $View[$key][$Family] }
    $filter=@{PolicyStore=$Store;ErrorAction='Stop'}
    if($MatchRoute -and $null -eq $View){$filter.DestinationPrefix=$MatchRoute.Dest;$filter.NextHop=$MatchRoute.Hop}
    if ($null -eq $View) { $filter.AddressFamily="IPv$Family" }
    if ($Store -eq 'ActiveStore') { $filter.InterfaceIndex=[int]$Card.ifIndex }
    $records=if ($Type -eq 'route') { @(Get-OptionalNetRows {Get-NetRoute @filter}) } else { @(Get-OptionalNetRows {Get-NetIPAddress @filter}) }
    if ($null -eq $View) { Select-SavedConfigurations $Card @($records);return }
    $groups=@{4=[Collections.Generic.List[object]]::new();6=[Collections.Generic.List[object]]::new()}
    foreach ($row in (Select-SavedConfigurations $Card @($records))) {
        if ([string]$row.AddressFamily -in 'IPv4','2') { $groups[4].Add($row) }
        elseif ([string]$row.AddressFamily -in 'IPv6','23') { $groups[6].Add($row) }
        else { throw '无法区分路由或地址的协议类型。' }
    }
    $View[$key]=$groups
    $groups[$Family]
}
function Test-StaticRoute($Row) {
    # One independent verdict per input. A DHCP-installed default can also
    # be reported as NetMgmt, but has a finite lifetime. Unknowns stay read-only.
    foreach($r in $Row) {
        $r.Protocol -eq 'NetMgmt' -and $r.Publish -eq 'No' -and
            $r.ValidLifetime -is [timespan] -and $r.ValidLifetime.TotalSeconds -ge [uint32]::MaxValue -and
            $r.PreferredLifetime -is [timespan] -and $r.PreferredLifetime.TotalSeconds -ge [uint32]::MaxValue
    }
}
function Get-ManualConfig($Card,[int]$Family,[string]$Store,[string[]]$Recoverable=@(),$View=$null) {
    $addresses=@(Get-FamilyRows $Card $Family 'ip' $Store $View | Where-Object { $_.PrefixOrigin -eq 'Manual' -and $_.Type -ne 'Anycast' })
    $default=if ($Family -eq 4) { '0.0.0.0/0' } else { '::/0' }
    $gateways=@(Get-FamilyRows $Card $Family 'route' $Store $View | Where-Object { $_.DestinationPrefix -eq $default -and (Test-StaticRoute $_) })
    $ipList=@(foreach($a in $addresses) {
        $entry="$($a.IPAddress)/$($a.PrefixLength)"
        # Relative lifetimes cannot be restored by replaying an IP/prefix alone.
        foreach ($key in 'ValidLifetime','PreferredLifetime') {
            $life=$a.$key
            if (($null -ne $life -or $a -is [Microsoft.Management.Infrastructure.CimInstance]) -and
                ($life -isnot [timespan] -or $life.TotalSeconds -lt [uint32]::MaxValue)) {
                throw "IPv$Family 含有限或未核实有效期的手动地址，不能无损恢复。已停止。"
            }
        }
        if ($a.SkipAsSource -or ($Store -eq 'ActiveStore' -and $a.AddressState -in 'Duplicate','Invalid' -and $entry -notin $Recoverable)) {
            throw "IPv$Family 含跳过源地址或冲突地址，不能可靠回放。请先在系统中检查。"
        }
        $entry
    })
    $gwList=@(foreach($g in $gateways) {
        if ($null -eq $g.RouteMetric -or $g.Publish -in 'Yes','Age') { throw '默认路由含特殊属性，不能可靠还原。' }
        "$($g.NextHop)@$($g.RouteMetric)"
    })
    [pscustomobject]@{Addresses=($ipList|Sort-Object) -join ',';Gateways=($gwList|Sort-Object) -join ',';IpRows=$addresses;Routes=$gateways}
}

function Read-AddressPlan($Card,$Scope,$RecoverablePlan=$null,$View=$null) {
    $map=[ordered]@{}
    foreach($f in 4,6) {
        if($Scope.Contains("Mode$f")) {
            $iface=Get-FamilyInterface $Card $f $View
            $recoverable=@()
            if ($RecoverablePlan) {
                $original=@(Split-AddressList $RecoverablePlan.Before."Ip$f")
                $recoverable=@(Split-AddressList $RecoverablePlan.After."Ip$f" | Where-Object { $_ -notin $original })
            }
            $active=Get-ManualConfig $Card $f 'ActiveStore' -Recoverable $recoverable -View $View
            $saved=Get-ManualConfig $Card $f 'PersistentStore' -View $View
            if ($active.Addresses -cne $saved.Addresses -or $active.Gateways -cne $saved.Gateways) {
                if($null -ne $View -and $View.DisplayOnly){$View["KnownKeep$f"]=$true}
                throw "IPv$f 的手动地址或网关在活动和持久配置中不同，不能可靠恢复。"
            }
            if ($f -eq 4) {
                if ($iface.Dhcp -notin 'Enabled','Disabled') { throw '无法核实 DHCP 状态。' }
                $auto=$iface.Dhcp -eq 'Enabled'
                if (!$auto -and !$active.Addresses) {
                    if($null -ne $View -and $View.DisplayOnly){$View.KnownKeep4=$true}
                    throw '此接口没有可管理的手动地址，系统或虚拟网络管理的地址将保持现状。'
                }
                if ($auto -and $active.Addresses) { throw '混合 DHCP 与固定地址的网卡需在系统中单独处理。' }
            } else { $auto=!$active.Addresses }
            if ($auto -and $active.Gateways) { throw '自动获取地址时存在额外手动默认路由，请先通过路由管理核实。' }
            $map["Mode$f"]=if ($auto) {'auto'} else {'static'}
            $map["Ip$f"]=$active.Addresses
            $map["Gw$f"]=$active.Gateways
        }
        if($Scope.Contains("Dns$f")) {
            $map["Dns$f"]=(Read-ProtocolOption $Card "Dns$f" $View).Data.Stored
        }
    }
    $canonical=Convert-AddressPlan $map
    if (!(Test-Maps $map $canonical)) { throw '原配置含不能无损还原的格式，已停止。' }
    return $canonical
}
function Get-AddressSummary($Card,$View=@{}) {
    $View.MergeFamilies=$true
    $values=[ordered]@{}; $notes=@(); $disabled=0
    foreach ($f in 4,6) {
        $values["Mode$f"]='keep'; $values["Dns$f"]='keep'
        if($f -eq 6 -and $View.Absent6){
            $disabled++;$notes+="此网卡未启用 IPv6，地址与 DNS 保持现状。"
            continue
        }
        try {
            $scope=[ordered]@{}; $scope["Mode$f"]='auto'
            $group=Read-AddressPlan $Card $scope -View $View
            foreach ($key in $group.Keys) { $values[$key]=$group[$key] }
        } catch {
            if ($_.FullyQualifiedErrorId -like 'CmdletizationQuery_NotFound*') {
                $disabled++
                $notes+="此网卡未启用 IPv$f，地址与 DNS 保持现状。"
                continue
            }
            $notes+="IPv$f 地址未载入 · $($_.Exception.Message)"
        }
        try { $values["Dns$f"]=(Read-AddressPlan $Card @{"Dns$f"='auto'} -View $View)."Dns$f" }
        catch { $notes+="IPv$f DNS 未载入 · $($_.Exception.Message)" }
    }
    @{Fields=$values;NotApplicable=($disabled -eq 2);Info=if($notes.Count){$notes -join [Environment]::NewLine}else{'已读取当前配置。未启用的协议可选择保持现状。'}}
}
function Write-DnsValue($Card,[int]$Family,[string]$Text,[string]$Previous,$Journal=$null,[switch]$Recover) {
    $row=Read-ProtocolOption $Card "Dns$Family"
    if ($row.Data.Stored -ceq $Text) {
        if(!$Recover -and $Previous -and $Previous -cne $Text){throw "IPv$Family DNS 已在写入前改变，请重新预览。"}
        return
    }
    if ($Previous -and $row.Data.Stored -cne $Previous) { throw "IPv$Family DNS 已由其他程序改变，已停止覆盖。" }
    Assert-CenterDevice $Card
    if(!$Recover -and $null -ne $Journal){$Journal["Dns$Family"]=$true}
    if ($Text -eq 'auto') { Set-DnsClientServerAddress -InputObject $row.DnsRow -ResetServerAddresses -ErrorAction Stop }
    else { Set-DnsClientServerAddress -InputObject $row.DnsRow -ServerAddresses $Text.Split(',') -ErrorAction Stop }
}
function Assert-AddressScope($Current,$Target,$Previous,$Family) {
    if (!$Previous) { return }
    $ips=@(Split-AddressList $Target."Ip$Family") + @(Split-AddressList $Previous."Ip$Family")
    $gws=@(Split-AddressList $Target."Gw$Family") + @(Split-AddressList $Previous."Gw$Family")
    foreach ($ip in (Split-AddressList $Current.Addresses)) {
        if ($ip -notin $ips) { throw "IPv$Family 存在预览以外的手动地址，已停止覆盖。" }
    }
    foreach ($gw in (Split-AddressList $Current.Gateways)) {
        if ($gw -notin $gws) { throw "IPv$Family 存在预览以外的手动网关，已停止覆盖。" }
    }
}
function Get-Dhcp6State($Card) {
    $state=[string](Get-FamilyInterface $Card 6).Dhcp
    if ($state -cnotin 'Enabled','Disabled') { throw '无法核实 DHCPv6 原值。' }
    $state
}
function Restore-Dhcp6State($Card,[string]$State) {
    if ($State -cnotin 'Enabled','Disabled') { throw '没有可核实的 DHCPv6 状态。' }
    if ((Get-Dhcp6State $Card) -cne $State) {
        Assert-CenterDevice $Card
        Set-NetIPInterface -InterfaceIndex ([int]$Card.ifIndex) -AddressFamily IPv6 -Dhcp $State -ErrorAction Stop
        if ((Get-Dhcp6State $Card) -cne $State) { throw 'DHCPv6 未恢复到原值。' }
    }
}
function Set-AddressPlan($Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null) {
    # Never remove a lease, an SLAAC address, an RA route, or an unrelated subnet.
    $idx=[int]$Card.ifIndex
    foreach($f in 4,6) {
        $family="IPv$f"
        if ($Target.Contains("Mode$f")) {
            if(!$Recover -and $Previous -and $null -ne $Journal){
                $scope=(Select-ChangeUnits $Previous $Target @("Mode$f")).Before
                $view=@{}
                Assert-ExpectedValue (Read-AddressPlan $Card $scope -View $view) $scope $family
                $iface=Get-FamilyInterface $Card $f $view
            }else{ $iface=Get-FamilyInterface $Card $f }
            $auto=$Target."Mode$f" -eq 'auto'
            $ipList=@(Split-AddressList $Target."Ip$f")
            $gwList=@(Split-AddressList $Target."Gw$f")
            # DAD may reject a new address. During recovery only an address introduced
            # by this operation may bypass the conflict check, solely for removal.
            $recoverable=@()
            if ($Recover -and $Previous) {
                $recoverable=@(Split-AddressList $Previous."Ip$f" | Where-Object { $_ -notin $ipList })
            }
            $default=if($f -eq 4){'0.0.0.0/0'}else{'::/0'}
            Assert-CenterDevice $Card
            if ($f -eq 4 -and !$auto -and $iface.Dhcp -ne 'Disabled') {
                if(!$Recover -and $null -ne $Journal){$Journal["Mode$f"]=$true}
                Set-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4 -Dhcp Disabled -ErrorAction Stop
            }
            # Delete active entries first. A surviving persistent row can be replayed
            # into ActiveStore alone without duplicating an address or gateway.
            foreach($store in 'ActiveStore','PersistentStore') {
                $current=Get-ManualConfig $Card $f $store -Recoverable $recoverable
                Assert-AddressScope $current $Target $Previous $f
                foreach ($r in $current.Routes) {
                    if ("$($r.NextHop)@$($r.RouteMetric)" -in $gwList) { continue }
                    Assert-CenterDevice $Card
                    if(!$Recover -and $null -ne $Journal){$Journal["Mode$f"]=$true}
                    Remove-NetRoute -InterfaceIndex $idx -AddressFamily $family -DestinationPrefix $default -NextHop $r.NextHop -Protocol NetMgmt -PolicyStore $store -Confirm:$false -ErrorAction Stop
                }
                foreach ($a in $current.IpRows) {
                    if ("$($a.IPAddress)/$($a.PrefixLength)" -in $ipList) { continue }
                    Assert-CenterDevice $Card
                    if(!$Recover -and $null -ne $Journal){$Journal["Mode$f"]=$true}
                    Remove-NetIPAddress -InterfaceIndex $idx -AddressFamily $family -IPAddress $a.IPAddress -PrefixLength $a.PrefixLength -PrefixOrigin Manual -PolicyStore $store -Confirm:$false -ErrorAction Stop
                }
            }
            if ($f -eq 4 -and $auto -and $iface.Dhcp -ne 'Enabled') {
                Assert-CenterDevice $Card
                if(!$Recover -and $null -ne $Journal){$Journal["Mode$f"]=$true}
                Set-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4 -Dhcp Enabled -ErrorAction Stop
            }
            if (!$auto) {
                $current=Get-ManualConfig $Card $f 'ActiveStore'
                $persist=Get-ManualConfig $Card $f 'PersistentStore'
                $adding=$false
                try {
                    foreach ($address in $ipList) {
                        if ($address -in $current.Addresses.Split(',') -and $address -in $persist.Addresses.Split(',')) { continue }
                        if ($address -in $current.Addresses.Split(',')) { throw '手动地址仅在活动配置中存在，已停止重复创建。' }
                        Assert-CenterDevice $Card
                        $pair=$address.Split('/')
                        $targetArgs=@{InterfaceIndex=$idx;IPAddress=$pair[0];PrefixLength=[byte]$pair[1];AddressFamily=$family}
                        if ($address -in $persist.Addresses.Split(',')) { $targetArgs.PolicyStore='ActiveStore' }
                        $adding=$true
                        if(!$Recover -and $null -ne $Journal){$Journal["Mode$f"]=$true}
                        [void](New-NetIPAddress @targetArgs -ErrorAction Stop)
                    }
                } finally {
                    if ($f -eq 6 -and $adding) { Restore-Dhcp6State $Card ([string]$iface.Dhcp) }
                }
                foreach ($gateway in $gwList) {
                    if ($gateway -in $current.Gateways.Split(',') -and $gateway -in $persist.Gateways.Split(',')) { continue }
                    Assert-CenterDevice $Card
                    if ($gateway -in $current.Gateways.Split(',')) { throw '网关仅在活动配置中存在，已停止重复创建。' }
                    $pair=$gateway.Split('@')
                    $routeArgs=@{InterfaceIndex=$idx;DestinationPrefix=$default;NextHop=$pair[0];RouteMetric=[uint16]$pair[1];AddressFamily=$family}
                    if ($gateway -in $persist.Gateways.Split(',')) { $routeArgs.PolicyStore='ActiveStore' }
                    if(!$Recover -and $null -ne $Journal){$Journal["Mode$f"]=$true}
                    [void](New-NetRoute @routeArgs -ErrorAction Stop)
                }
            }
        }
        if($Target.Contains("Dns$f")) {
            Write-DnsValue $Card $f $Target."Dns$f" $Previous."Dns$f" -Journal $Journal -Recover:$Recover
        }
    }
}
function Assert-AddressReady($Card,$Target) {
    foreach ($f in 4,6) {
        if ($Target."Mode$f" -ne 'static') { continue }
        $stop=[Diagnostics.Stopwatch]::StartNew()
        do {
            $rows=@(Get-FamilyRows $Card $f 'ip' 'ActiveStore' | Where-Object { $_.PrefixOrigin -eq 'Manual' })
            if (@($rows|Where-Object { $_.AddressState -in 'Duplicate','Invalid' }).Count) { throw "IPv$f 检测到冲突或不合法的地址。" }
            if (!@($rows|Where-Object { $_.AddressState -eq 'Tentative' }).Count) { break }
            if ($stop.ElapsedMilliseconds -gt 5500) { throw "IPv$f 地址尚未通过重复地址检测。" }
            Start-Sleep -Milliseconds 250
        } while($true)
    }
}
function Convert-RoutePlan($F) {
    $p=([string]$F.Dest).Split('/')
    if ($p.Count -ne 2) { throw '目标网段需要前缀长度，例如 192.0.2.0/24。' }
    $family=if ($p[0].Contains(':')) {6} else {4}
    $addr=Get-IpText $p[0] $family -AllowZero
    $prefix=Get-PrefixLength $p[1] $family 0
    $network=Get-NetworkPrefix $addr $prefix
    if ($addr -ne $network) { throw "请使用网段起始地址 $network/$prefix" }
    $next=Get-IpText $F.Hop $family -AllowZero
    if ([ipaddress]::IsLoopback([ipaddress]$next)) { throw '下一跳不能是环回地址。' }
    if ($F.Lifetime -cnotin 'absent','active','persistent') { throw '请选择临时、永久或删除路由。' }
    $cost=if($F.Lifetime -eq 'absent'){''}else{ [string](Get-FixedNumber $F.Cost 0 65535 '路由跃点') }
    [ordered]@{Dest="$network/$prefix";Hop=$next;Lifetime=$F.Lifetime;Cost=$cost}
}
function Get-RouteChoice($Card,[string]$Destination) {
    # Find-NetRoute consults the system route table. An IP literal is required,
    # so looking up a route never triggers name resolution or a probe.
    $ip=Get-IpText $Destination
    $argsRoute=@{RemoteIPAddress=$ip;ErrorAction='Stop'}
    $linkLocal=([ipaddress]$ip).IsIPv6LinkLocal
    if ($linkLocal) { $argsRoute.InterfaceIndex=[uint32]$Card.ifIndex }
    try { $answer=@(Find-NetRoute @argsRoute) }
    catch { throw '系统无法选择到这个目标的路由。请核对协议、网卡连接和路由表。' }
    $source=@($answer|Where-Object { $_.IPAddress })
    $route=@($answer|Where-Object { $_.DestinationPrefix })
    if($source.Count -ne 1 -or $route.Count -ne 1 -or !$route[0].InterfaceIndex -or
        $source[0].InterfaceIndex -ne $route[0].InterfaceIndex -or $source[0].InterfaceAlias -cne $route[0].InterfaceAlias) {
        throw '系统没有返回唯一的源地址和出口，请核对连接状态。'
    }
    $row=$route[0]
    $selected=$row.InterfaceIndex -eq $Card.ifIndex -and $row.InterfaceAlias -ceq $Card.Name
    $info=if($linkLocal) {'链路本地目标按选中网卡查询。'}elseif ($selected) {'系统选中了当前网卡。'}else{'系统选择了另一张网卡，请核实路由优先级或 VPN 分流。'}
    $hop=if($row.NextHop -in '0.0.0.0','::') {'本地直连'}else{$row.NextHop}
    $detail=@(
        "查询目标    $ip"
        "系统出口    $($row.InterfaceAlias) · 接口 $($row.InterfaceIndex)"
        "源地址        $($source[0].IPAddress)"
        "匹配网段    $($row.DestinationPrefix)"
        "下一跳        $hop"
        if ($null -ne $row.RouteMetric -and $null -ne $row.InterfaceMetric) {
            '总跃点        '+([long]$row.RouteMetric+[long]$row.InterfaceMetric)+"（路由 $($row.RouteMetric) + 接口 $($row.InterfaceMetric)）"
        }
        '仅查询 Windows 选路，没有发出探测请求。应用代理、VPN 策略可能改变实际路径。'
    )
    @{Info=$info;Detail=$detail -join [Environment]::NewLine}
}
function Get-RouteView($Card,$View=@{}) {
    $tunnel=Test-TunnelCard $Card
    $rows=[Collections.Generic.List[object]]::new()
    $defaults=@()
    # Native route strings are canonical. Exclude reserved and multicast ranges
    # from edit payloads even if the driver labels them NetMgmt.
    $reserved='^(?:22[4-9]\.|2[3-5]\d\.|0\.(?!0\.0\.0(?:/|$))|ff[0-9a-f]{2}:|::ffff:)|%'
    foreach($f in 4,6) {
        $saved=@(Get-FamilyRows $Card $f 'route' 'PersistentStore' $View)
        $active=@(Get-FamilyRows $Card $f 'route' 'ActiveStore' $View)
        $stored=@{}; $live=@{}; $duplicate=@{}
        # Check both stores in batches, without a new PowerShell invocation per row.
        $persistable=@(Test-StaticRoute $saved)
        $editable=@(Test-StaticRoute $active)
        for($i=0;$i -lt $saved.Count;$i++) {
            $r=$saved[$i]
            $key=$r.DestinationPrefix+"`t"+$r.NextHop
            if ($stored.ContainsKey($key)) { $duplicate[$key]=$true }
            $stored[$key]=if($persistable[$i]){[string]$r.RouteMetric}else{$null}
        }
        # Reuse the identity key for sorting. The separator sorts before digits
        # so a /1 row comes before /10, as with a separate prefix column.
        $keys=[string[]]::new($active.Count)
        $indices=[int[]]::new($active.Count)
        for($i=0;$i -lt $active.Count;$i++) {
            $r=$active[$i]
            $key=$r.DestinationPrefix+"`t"+$r.NextHop
            $keys[$i]=$key;$indices[$i]=$i
            if ($live.ContainsKey($key)) { $duplicate[$key]=$true }
            $live[$key]=$true
        }
        [array]::Sort($keys,$indices,[StringComparer]::CurrentCultureIgnoreCase)
        for($i=0;$i -lt $active.Count;$i++) {
            $r=$active[$indices[$i]]
            $key=$keys[$i]
            $dest=[string]$r.DestinationPrefix;$hop=[string]$r.NextHop
            $protocol=[string]$r.Protocol;$interfaceCost=$r.InterfaceMetric
            $cost=[string]$r.RouteMetric
            $both=$stored.ContainsKey($key)
            $scope=if($both){'persistent'}else{'active'}
            $label=if($both){'永久'}else{'当前'}
            if ($editable[$indices[$i]] -and !$duplicate[$key] -and $cost -and
                $dest -notmatch $reserved -and $hop -notmatch $reserved -and
                $hop -notmatch '^(?:127\.|::1$)' -and
                (!$both -or $stored[$key] -ceq $cost)) {
                $values=[ordered]@{Dest=$dest;Hop=$hop;Cost=$cost;Lifetime=$scope}
                if(!$both -and $tunnel){$label='临时 · 可能由隧道管理'}
            } else { $values=[ordered]@{}; $label="$protocol · 只读" }
            $total=if($null -ne $interfaceCost -and $cost){[string]([long]$interfaceCost+[long]$r.RouteMetric)}else{'—'}
            $detail="协议 $protocol    接口跃点 $interfaceCost    路由跃点 $cost    总跃点 $total"
            $item=[pscustomobject]@{Title="$dest  →  $hop    ·    总跃点 $total    ·    $label"
                Values=$values;Detail=$detail;Score=$total;Meta=@{Dest=$dest;Hop=$hop;Cost=$cost;Scope=$label;Source=$protocol}}
            $rows.Add($item)
            if($dest -in '0.0.0.0/0','::/0'){ $defaults+=$item.Title }
        }
        foreach($r in $saved) {
            if (!$live.ContainsKey($r.DestinationPrefix+"`t"+$r.NextHop)) {
                $dest=[string]$r.DestinationPrefix;$hop=[string]$r.NextHop
                $rows.Add([pscustomobject]@{Title="$dest  →  $hop    ·    仅持久 · 只读"
                    Values=@{};Detail='此条目尚未激活，工具保留原条目。'
                    Meta=@{Dest=$dest;Hop=$hop;Cost=[string]$r.RouteMetric;Scope='仅持久 · 只读';Source=[string]$r.Protocol}})
            }
        }
    }
    @{Items=$rows.ToArray();Info="本卡 $($rows.Count) 条路由。只允许修改来源、存储和租期均已核实的手动路由。";Detail=($defaults -join [Environment]::NewLine)}
}
function Convert-RouteEntry([string]$Line) {
    $parts=$Line.Split('|')
    if ($parts.Count -ne 4) { throw '每行需包括目标网段、下一跳、保存方式和跃点。' }
    Convert-RoutePlan @{Dest=$parts[0];Hop=$parts[1];Lifetime=$parts[2];Cost=$parts[3]}
}
function Get-RouteLine($F) { $F.Dest+'|'+$F.Hop+'|'+$F.Lifetime+'|'+$F.Cost }
function Convert-RouteBatch($F) {
    if (!$F.Count -or $F.Count -gt 40) { throw '每次请提供 1 至 40 条手动路由。' }
    $map=[ordered]@{}; $seen=@{}
    foreach ($key in $F.Keys|Sort-Object) {
        if ($key -cne ('R{0:00}' -f $map.Count)) { throw '请按顺序提供路由。' }
        $row=Convert-RouteEntry $F[$key]
        $id=$row.Dest+'|'+$row.Hop
        if ($seen.ContainsKey($id)) { throw '同一个网段和下一跳只能出现一次。' }
        $seen[$id]=$true
        $map[$key]=Get-RouteLine $row
    }
    $map
}
function Read-RouteBatch($Card,$F,$view=@{MergeFamilies=$true}) {
    $values=[ordered]@{}
    foreach ($key in $F.Keys) {
        $row=Convert-RouteEntry $F[$key]
        $values[$key]=Get-RouteLine (Get-RouteState $Card $row $view)
    }
    $values
}
function Set-RouteBatch($Card,$Target,$Previous,[switch]$Recover,$Journal=$null) {
    # Add before removing. Recheck the individual route at the provider boundary.
    $errors=@()
    foreach ($remove in $false,$true) {
        foreach ($key in $Target.Keys) {
            if (($Recover -and $null -ne $Journal -and !$Journal.ContainsKey($key)) -or $Target[$key] -ceq $Previous[$key]) { continue }
            $row=Convert-RouteEntry $Target[$key]
            if (($row.Lifetime -eq 'absent') -ne $remove) { continue }
            try {
                $old=Convert-RouteEntry $Previous[$key]
                Set-RoutePlan $Card $row $old -Recover:$Recover -Journal $Journal -Unit $key
            } catch {
                if (!$Recover) { throw }
                $errors+="$($row.Dest) $($_.Exception.Message)"
            }
        }
    }
    if ($errors.Count) { throw ($errors -join ' / ') }
}
function Get-RouteState($Card,$F,$View=$null) {
    $fnum=if($F.Dest.Contains(':')){6}else{4}
    [void](Get-FamilyInterface $Card $fnum $View)
    $values=[ordered]@{Dest=$F.Dest;Hop=$F.Hop;Lifetime='absent';Cost=''}
    foreach ($store in 'ActiveStore','PersistentStore') {
        if($null -eq $View) {
            $matchesRoute=@(Get-FamilyRows $Card $fnum 'route' $store $null $F | Where-Object { $_.DestinationPrefix -eq $F.Dest -and $_.NextHop -eq $F.Hop })
        } else {
            $slot='Lookup|'+$Card.InterfaceGuid+'|'+$fnum+'|'+$store
            if(!$View.ContainsKey($slot)) {
                $index=@{}
                foreach($r in (Get-FamilyRows $Card $fnum 'route' $store $View)) {
                    $id=$r.DestinationPrefix+'|'+$r.NextHop
                    if(!$index.ContainsKey($id)){$index[$id]=@()}
                    $index[$id]+=$r
                }
                $View[$slot]=$index
            }
            $matchesRoute=$View[$slot][$F.Dest+'|'+$F.Hop]
        }
        if (!$matchesRoute.Count) { continue }
        $row=$matchesRoute[0]
        if ($matchesRoute.Count -ne 1 -or !(Test-StaticRoute $row) -or $null -eq $row.RouteMetric) { throw '自动、广播、非唯一或未核实的路由不可覆盖。' }
        if ($store -eq 'PersistentStore' -and ($values.Lifetime -ne 'active' -or [string]$row.RouteMetric -cne $values.Cost)) { throw '活动和持久路由不一致，未覆盖。' }
        $values.Lifetime=if($store -eq 'ActiveStore'){'active'}else{'persistent'}
        $values.Cost=[string]$row.RouteMetric
    }
    Convert-RoutePlan $values
}
function Set-RoutePlan($Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null,[string]$Unit='Route') {
    if ($Previous -and !$Recover -and !(Test-Maps $Previous (Get-RouteState $Card $Target))) {
        throw '预览后条目已变化。'
    }
    $mutating=$false
    $fnum=if($Target.Dest.Contains(':')){6}else{4}
    $key=@{InterfaceIndex=[int]$Card.ifIndex;DestinationPrefix=$Target.Dest;NextHop=$Target.Hop;AddressFamily="IPv$fnum";Protocol='NetMgmt'}
    $live=$false; $persisted=$false
    foreach($store in 'PersistentStore','ActiveStore') {
        $rows=@(Get-FamilyRows $Card $fnum 'route' $store $null $Target | Where-Object { $_.DestinationPrefix -eq $Target.Dest -and $_.NextHop -eq $Target.Hop })
        if(!$Recover -and $Previous -and !$mutating){
            $expected=$Previous.Lifetime -eq 'persistent' -or ($store -eq 'ActiveStore' -and $Previous.Lifetime -eq 'active')
            if([bool]$rows.Count -ne $expected -or ($rows.Count -and [string]$rows[0].RouteMetric -cne $Previous.Cost)){
                throw '路由存储位置或跃点已变化。'
            }
        }
        if (!$rows.Count) { continue }
        if ($rows.Count -ne 1 -or !(Test-StaticRoute $rows[0]) -or $null -eq $rows[0].RouteMetric -or
            ($Previous -and [string]$rows[0].RouteMetric -notin $Previous.Cost,$Target.Cost)) { throw '路由已变化。' }
        Assert-CenterDevice $Card
        if ($Target.Lifetime -eq 'absent' -or ($Target.Lifetime -eq 'active' -and $store -eq 'PersistentStore') -or
            ($Target.Lifetime -eq 'persistent' -and !$persisted -and $store -eq 'ActiveStore')) {
            $mutating=$true
            if(!$Recover -and $null -ne $Journal){$Journal[$Unit]=$true}
            Remove-NetRoute @key -PolicyStore $store -Confirm:$false -ErrorAction Stop
        } else {
            if ($rows[0].RouteMetric -ne [uint16]$Target.Cost) {
                $mutating=$true
                if(!$Recover -and $null -ne $Journal){$Journal[$Unit]=$true}
                Set-NetRoute @key -PolicyStore $store -RouteMetric ([uint16]$Target.Cost) -Confirm:$false -ErrorAction Stop
            }
            if ($store -eq 'PersistentStore') { $persisted=$true } else { $live=$true }
        }
    }
    if (!$live -and $Target.Lifetime -ne 'absent') {
        Assert-CenterDevice $Card
        if ($Target.Lifetime -eq 'active' -or $persisted) { $key.PolicyStore='ActiveStore' }
        if(!$Recover -and $null -ne $Journal){$Journal[$Unit]=$true}
        [void](New-NetRoute @key -RouteMetric ([uint16]$Target.Cost) -ErrorAction Stop)
    }
}

function Get-NetworkNodes {
    if ('NetworkPnp' -as [type]) {
        try { return [NetworkPnp]::Read() }
        catch { Write-Verbose 'Device list changed, rechecking through PnP.' }
    }
    Get-PnpDevice -Class Net -ErrorAction Stop
}
function Get-DeviceStatus($Card,$Nodes=$null) {
    if ($Card.Status -eq 'Disabled' -or [int]$Card.InterfaceAdminStatus -eq 2) {
        if ($Card.Status -eq 'Not Present') {
            if (!$Card.PnPDeviceID) { throw '设备不在场，无法启用。' }
            if (!$Nodes) { $Nodes=@(Get-NetworkNodes) }
            $present=@($Nodes | Where-Object { $_.Present -and $_.InstanceId -eq $Card.PnPDeviceID })
            if ($present.Count -ne 1 -or [int]$present[0].ConfigManagerErrorCode -ne 22) { throw '未核实此设备处于已禁用状态。' }
        }
        return 'off'
    }
    if ($Card.Status -eq 'Not Present' -or [int]$Card.InterfaceAdminStatus -ne 1) { throw '网卡不在场或状态未知。' }
    'on'
}
function Get-OfflineDevices {
    $items=@(); $nodes=@(Get-NetworkNodes)
    foreach($nic in (Get-NetAdapter -IncludeHidden -ErrorAction Stop)) {
        if (!$nic.InterfaceGuid -or $nic.Status -notin 'Not Present','Disabled') { continue }
        try { $state=Get-DeviceStatus $nic $nodes } catch { continue }
        if ($state -eq 'off') {
            $items+=New-CenterItem "$($nic.Name) · $($nic.InterfaceDescription)" @{Id=([guid]$nic.InterfaceGuid).ToString('D');Name=[string]$nic.Name;Model=[string]$nic.InterfaceDescription}
        }
    }
    @{Items=$items;Info="核实到 $($items.Count) 张已禁用的在场网卡。"}
}
function Read-NetworkCategory($Card) {
    $profile=@(Get-NetConnectionProfile -InterfaceIndex ([int]$Card.ifIndex) -ErrorAction Stop)
    if ($profile.Count -ne 1 -or $profile[0].InterfaceAlias -cne $Card.Name -or $profile[0].NetworkCategory -notin 'Public','Private') {
        throw '此网卡没有唯一的非域网络配置，不改动域策略。'
    }
    $profile[0]
}
function Convert-DevicePlan($F) {
    $value=[string]$F.Value
    switch -CaseSensitive ($F.Control) {
        'Power' { if ($value -cnotin 'on','off') { throw '请选择启用或禁用。' } }
        'Rename' {
            if ($value -notmatch '\A[^\\/:*?"<>|\[\]\x00-\x1f]{1,80}\z' -or $value -in '.','..') { throw '名称须为 1 至 80 个字符，不含路径或通配符。' }
        }
        'Category' { if ($value -cnotin 'Public','Private') { throw '网络类型仅支持公用和专用。' } }
        'Restart' { $value='restart' }
        'Renew' { $value='renew' }
        default { throw '请选择网卡操作。' }
    }
    [ordered]@{Control=$F.Control;Value=$value}
}
function Get-DevicePlan($Card,$F) {
    $status=Get-DeviceStatus $Card
    if ($status -eq 'off' -and $F.Control -ne 'Power') { throw '请先启用网卡。' }
    $value=switch($F.Control) {
        'Power' { $status }
        'Rename' {
            if (@(Get-NetAdapter -IncludeHidden -ErrorAction Stop | Where-Object { $_.Name -eq $F.Value -and [guid]$_.InterfaceGuid -ne [guid]$Card.InterfaceGuid }).Count) { throw '该名称已被占用。' }
            [string]$Card.Name
        }
        'Category' {
            $profile=Read-NetworkCategory $Card
            return [ordered]@{Control='Category';Value=[string]$profile.NetworkCategory;Network=[string]$profile.Name;NetworkId=(Get-ConnectedNetworkId $Card $profile)}
        }
        'Restart' { 'on' }
        'Renew' {
            if ((Get-FamilyInterface $Card 4).Dhcp -ne 'Enabled') { throw '此网卡使用静态地址，已阻止 DHCP 续租。' }
            'dhcp'
        }
        default { throw '未选择网卡操作。' }
    }
    [ordered]@{Control=$F.Control;Value=[string]$value}
}
function Set-DevicePlan($Card,$Target,$Previous=$null,$Journal=$null) {
    $now=Assert-CenterDevice $Card -IncludeOff -PassThru
    switch($Target.Control) {
        'Power' {
            if($Previous -and (Get-DeviceStatus $now) -cne $Previous.Value){throw '网卡启用状态已变化，请重新预览。'}
            if($null -ne $Journal){$Journal.Device=$true}
            if ($Target.Value -eq 'on') { Enable-NetAdapter -InputObject $Card -Confirm:$false -ErrorAction Stop }
            else { Disable-NetAdapter -InputObject $Card -Confirm:$false -ErrorAction Stop }
        }
        'Restart' { Restart-NetAdapter -InputObject $Card -Confirm:$false -ErrorAction Stop }
        'Renew' {
            if ((Get-FamilyInterface $Card 4).Dhcp -ne 'Enabled') { throw '当前不是 DHCP，已放弃续租。' }
            $configs=@(Get-CimInstance -ClassName Win32_NetworkAdapterConfiguration -Filter "InterfaceIndex = $([int]$Card.ifIndex)" -ErrorAction Stop |
                Where-Object { $_.SettingID -and [guid]$_.SettingID -eq [guid]$Card.InterfaceGuid -and $_.DHCPEnabled -and $_.IPEnabled })
            if ($configs.Count -ne 1) { throw '无法核实当前 DHCP 租约。' }
            $done=Invoke-CimMethod -InputObject $configs[0] -MethodName RenewDHCPLease -ErrorAction Stop
            if ($null -eq $done.ReturnValue -or $done.ReturnValue -ne 0) { throw "DHCP 续租未完成，系统返回 $($done.ReturnValue)。" }
        }
        'Rename' {
            if($null -ne $Journal){$Journal.Device=$true}
            Rename-NetAdapter -InputObject $Card -NewName $Target.Value -Confirm:$false -ErrorAction Stop
        }
        'Category' {
            $profile=Read-NetworkCategory $Card
            if ([string]$profile.Name -cne $Target.Network -or !$Target.NetworkId -or (Get-ConnectedNetworkId $Card $profile) -cne $Target.NetworkId -or ($Previous -and $Previous.Value -cne [string]$profile.NetworkCategory)) { throw '当前所在网络已切换，未改动。' }
            if($null -ne $Journal){$Journal.Device=$true}
            Set-NetConnectionProfile -InputObject $profile -NetworkCategory $Target.Value -Confirm:$false -ErrorAction Stop
        }
        default { throw '未知网卡操作。' }
    }
}
function Test-VlanProperty([string]$Keyword) {
    $Keyword -match '\A(?:Reg|\*)?Vlan_?ID\z'
}
function Get-VlanRange($Property) {
    if([string]$Property.NumericParameterBaseValue -cne '10'){return}
    foreach($v in $Property.NumericParameterMinValue,$Property.NumericParameterMaxValue,$Property.NumericParameterStepValue){
        if([string]$v -cnotmatch '\A(?:0|[1-9][0-9]{0,3})\z'){return}
    }
    $min=[int]$Property.NumericParameterMinValue
    $max=[Math]::Min(4094,[int]$Property.NumericParameterMaxValue)
    $step=[int]$Property.NumericParameterStepValue
    if($step -lt 1 -or $min+$step -gt $max){return}
    @{Min=$min;Max=$max;Step=$step}
}
function Test-VlanValue($Range,[string]$Value) {
    $Range -and $Value -cmatch '\A(?:0|[1-9][0-9]{0,3})\z' -and [int]$Value -ge $Range.Min -and
        [int]$Value -le $Range.Max -and (([int]$Value-$Range.Min)%$Range.Step) -eq 0
}
function Get-DriverRevision($Card) {
    Get-CenterDigest ([ordered]@{Guid=([guid]$Card.InterfaceGuid).ToString('D');Model=[string]$Card.InterfaceDescription
        Device=[string]$Card.PnPDeviceID;Version=[string]$Card.DriverVersion;Date=[string]$Card.DriverDate;Driver=[string]$Card.DriverFileName})
}
function Test-OffloadProperty([string]$Keyword){
    $Keyword -in '*RSS','*RscIPv4','*RscIPv6','*LsoV2IPv4','*LsoV2IPv6','*LsoV1IPv4'
}
function Test-ReadOnlyDriverProperty([string]$Keyword) {
    # Ancillary RSS queue/processor controls are not the reversible RSS toggle.
    # Do not expose them through the generic enumerated-property editor.
    $Keyword -in '*RSSProfile','*RssBaseProcNumber','*RssBaseProcGroup','*RssMaxProcNumber','*RssMaxProcGroup',
        '*NumaNodeId','*MaxRssProcessors','*NumRSSQueues'
}
function Test-HardwareWritesEnabled($Card,[string]$Keyword='') {
    if(!('ValidationPolicy' -as [type])){return $false}
    if(!$Keyword){return [ValidationPolicy]::WirelessWrites}
    if(!$Card -or (Test-ReadOnlyDriverProperty $Keyword)){return $false}
    [ValidationPolicy]::SupportsDriver([string]$Card.PnPDeviceID,[string]$Card.DriverProvider,
        [string]$Card.DriverFileName,[string]$Card.DriverVersion,$Keyword)
}
function Get-HardwareReview($Plan,[switch]$Pending){
    if($Plan.Kind -eq 'Wifi'){
        if(!$Pending -or !(Test-HardwareWritesEnabled)){return 'Wifi'}
    }elseif($Plan.Kind -eq 'Driver'){
        if(!$Pending -or !(Test-HardwareWritesEnabled $Plan.Card $Plan.After.Property)){
            if(Test-OffloadProperty $Plan.After.Property){return 'Offload'}
            return 'Driver'
        }
    }
    return ''
}
function Assert-HardwareApproval($Kind,$Target,$Card=$null){
    if($Kind -eq 'Driver' -and (Test-ReadOnlyDriverProperty $Target.Property)){throw 'RSS 队列及处理器分配参数仅供查看。'}
    if(Get-HardwareReview @{Kind=$Kind;After=$Target;Card=$Card} -Pending){
        throw '该项目尚未通过隔离设备的恢复验收，仅开放预览。'
    }
}
function Get-OffloadView($Card) {
    $escaped=[Management.Automation.WildcardPattern]::Escape($Card.Name)
    $result=@{};$why=@{}
    foreach($type in 'RSS','RSC','LSO'){
        try{
            $candidate=switch($type){
                'RSS' {Get-NetAdapterRss -Name $escaped -IncludeHidden -ErrorAction Stop}
                'RSC' {Get-NetAdapterRsc -Name $escaped -IncludeHidden -ErrorAction Stop}
                'LSO' {Get-NetAdapterLso -Name $escaped -IncludeHidden -ErrorAction Stop}
            }
            $match=@($candidate|Where-Object {$_.Name -ceq $Card.Name -and (!$_.InterfaceDescription -or $_.InterfaceDescription -ceq $Card.InterfaceDescription)})
            if($match.Count -eq 1){$result[$type]=$match[0]}else{$why[$type]='无法唯一识别设备'}
        }catch{$why[$type]='驱动或系统未提供此项'}
    }
    $choices=try{@(Get-DriverChoices $Card)}catch{@()}
    $properties=[ordered]@{'*RSS'='接收端缩放 RSS';'*RscIPv4'='接收分段合并 RSC · IPv4';'*RscIPv6'='接收分段合并 RSC · IPv6'
        '*LsoV2IPv4'='大包发送卸载 LSO v2 · IPv4';'*LsoV2IPv6'='大包发送卸载 LSO v2 · IPv6';'*LsoV1IPv4'='大包发送卸载 LSO v1 · IPv4'}
    $readable=0;$editable=0
    $status=[ordered]@{DriverRevision=(Get-DriverRevision $Card);DriverVersion=[string]$Card.DriverVersion}
    $items=@(foreach($key in $properties.Keys){
        $type=if($key -eq '*RSS'){'RSS'}elseif($key -like '*Rsc*'){'RSC'}else{'LSO'}
        $family=if($key.EndsWith('6')){'IPv6'}else{'IPv4'}
        $field=if($type -eq 'RSS'){'Enabled'}elseif($key -eq '*LsoV1IPv4'){'V1IPv4Enabled'}else{$family+'Enabled'}
        $provider=$result[$type]
        $value=$provider.$field
        $title=$properties[$key]
        $detail='';$state='不可用';$operating='未核实'
        $applicable=$provider -and $value -is [bool]
        if($applicable){
            $readable++
            $state=if($value){'已配置开启'}else{'已配置关闭'}
            if($type -eq 'RSS'){
                $queues=[int]$provider.NumberOfReceiveQueues
                $detail=if($queues -gt 0){"接收队列 $queues 个。"}else{'驱动未报告队列数。'}
                $status['Queues']=[string]$queues
            }
            if($type -eq 'RSC'){
                $running=$provider.($family+'OperationalState')
                if($running -is [bool]){
                    $operating=if($running){'已生效'}elseif($value){'未生效'}else{'已停用'}
                    $reason=[string]$provider.($family+'FailureReason')
                    if(!$running -and $reason -and $reason -notin 'None','NoFailure','0'){$detail="驱动报告 $reason。"}
                }
            }
            if($operating -eq '未核实'){$detail+=' 系统只返回配置，不能据此判断运行状态。'}
        }else{$detail=if($why[$type]){$why[$type]}else{'没有可核对的布尔配置值。'}}
        $candidate=@($choices|Where-Object {$_.Item.RegistryKeyword -ieq $key})
        $values=@{};$options=@()
        if($applicable -and $candidate.Count -eq 1 -and $candidate[0].Choices.Count -ge 2){
            $p=$candidate[0].Item
            $raw=@($p.RegistryValue)
            if($raw.Count -eq 1 -and [string]$raw[0] -in '0','1'){
                if(([int]$raw[0] -eq 1) -ne $value){
                    $operating='配置不一致';$detail+=' 驱动与系统报告不同，可能待重启，请人工检查后刷新。'
                }else{
                    $values=@{Property=[string]$p.RegistryKeyword;Value=[string]$p.DisplayValue}
                    $options=$candidate[0].Choices;$editable++
                    if(!(Test-HardwareWritesEnabled $Card $key)){
                        $detail+=' 可预览驱动公布的值，待对应设备完成恢复验收后开放写入。'
                    }else{$detail+=' 可在下方选择驱动公布的值。写入后不会自动重启网卡。'}
                }
            }
        }
        if(!$values.Count){$detail+=' 只读。'}
        $status[$key]=$state+' · '+$operating
        $display="$title    ·    $state"
        if($operating -ne '未核实'){$display+="    ·    $operating"}
        if($key -eq '*RSS' -and $status.Queues -gt 0){$display+='    ·    '+$status.Queues+' 队列'}
        $row=New-CenterItem $display $values $detail '' $options
        $row|Add-Member NoteProperty Meta @{Offload=$key;DriverRevision=$status.DriverRevision}
        $row
    })
    $latest=Get-CenterDevice (([guid]$Card.InterfaceGuid).ToString('D'))
    if((Get-DriverRevision $latest) -cne $status.DriverRevision){throw '驱动或设备已经更换，请重新获取运行状态。'}
    @{Items=$items;Fields=$status;Info="可读取 $readable 项，$editable 项有可还原的驱动参数。重启网卡需单独确认。"
        Detail=($items|ForEach-Object {$_.Title+[Environment]::NewLine+$_.Detail}) -join ([Environment]::NewLine+[Environment]::NewLine)}
}
function Get-DriverChoices($Card) {
    $escaped=[Management.Automation.WildcardPattern]::Escape($Card.Name)
    $properties=@(Get-OptionalNetRows { Get-NetAdapterAdvancedProperty -Name $escaped -IncludeHidden -ErrorAction Stop } |
        Where-Object { $_.Name -ceq $Card.Name -and $_.DisplayName -and $_.RegistryKeyword } | Sort-Object DisplayName)
    foreach ($property in $properties) {
        $valid=@($property.ValidDisplayValues | Where-Object { $_ -and ([string]$_).Length -le 180 } | Select-Object -Unique)
        if(!$valid.Count -and (Test-VlanProperty $property.RegistryKeyword)) {
            # An absent registry value does not prove the factory default is in use.
            $range=Get-VlanRange $property
            $data=@($property.RegistryValue)
            $editable=(Test-VlanValue $range $property.DisplayValue) -and $data.Count -eq 1 -and [string]$data[0] -ceq [string]$property.DisplayValue
            [pscustomobject]@{Item=$property;Vlan=$true;Range=$range;Editable=$editable}
            continue
        }
        if ($valid.Count -lt 2 -or $valid -cnotcontains [string]$property.DisplayValue) { continue }
        [pscustomobject]@{Item=$property;Choices=$valid;Vlan=$false}
    }
}
function Get-DriverView($Card) {
    $list=@(foreach ($entry in (Get-DriverChoices $Card)) {
        $p=$entry.Item
        if(Test-ReadOnlyDriverProperty $p.RegistryKeyword){
            New-CenterItem "$($p.DisplayName)    ·    $($p.DisplayValue)    ·    只读" @{} 'RSS 队列及处理器分配参数仅供查看。'
            continue
        }
        if($entry.Vlan) {
            $range=$entry.Range
            $note=if($range){"VLAN ID 范围 $($range.Min)–$($range.Max)，步长 $($range.Step)。"}else{'驱动未公布可验证的数值范围。'}
            if(!$entry.Editable){
                New-CenterItem "$($p.DisplayName)    ·    VLAN ID 只读" @{} ($note+'无法确认当前 ID 和可还原的原值。不会使用出厂默认值代替当前设置。')
                continue
            }
            if(!(Test-HardwareWritesEnabled $Card $p.RegistryKeyword)){$note+='此设备的 VLAN ID 仅可预览。'}
            $row=New-CenterItem "$($p.DisplayName)    ·    $($p.DisplayValue)" @{Property=[string]$p.RegistryKeyword;Value=[string]$p.DisplayValue} ($note+'仅调整当前网卡的驱动属性，交换机端口需另行匹配。')
            $row|Add-Member NoteProperty Meta @{Editor='Vlan';Range=$note}
            $row
            continue
        }
        $note=[string]$p.DisplayName
        if(!(Test-HardwareWritesEnabled $Card $p.RegistryKeyword)){
            $note+=' · 对应设备、驱动和系统组合未完成验收，仅可预览。'
        }
        New-CenterItem "$($p.DisplayName)    ·    $($p.DisplayValue)" @{Property=[string]$p.RegistryKeyword;Value=[string]$p.DisplayValue} $note '' $entry.Choices
    })
    $revision=Get-DriverRevision $Card
    foreach($item in $list){
        if(!$item.Meta){$item|Add-Member NoteProperty Meta @{}}
        $item.Meta.DriverRevision=$revision
    }
    @{Items=$list;Info=if ($list.Count) {"列出 $($list.Count) 个驱动属性。只读项不可写入，保存后不自动重启网卡。"}else{'驱动没有提供可核实的属性。'}}
}
function Get-DriverEntry($Card,$F) {
    $match=@(Get-DriverChoices $Card | Where-Object { $_.Item.RegistryKeyword -ceq $F.Property })
    if ($match.Count -ne 1) { throw '驱动没有公布唯一匹配的属性。' }
    $entry=$match[0]
    if($entry.Vlan) {
        if(!$entry.Editable -or !(Test-VlanValue $entry.Range $F.Value)){throw '无法核实当前 VLAN ID，或所填 ID 不符合驱动范围与步长。'}
    }elseif ($entry.Choices -cnotcontains $F.Value) { throw '此属性或取值不在驱动公布的可选列表中。' }
    $entry.Item
}
function Convert-StackPlan($F,[switch]$Original) {
    $key=[string]$F.Property; $value=[string]$F.Value
    if ($key -cnotmatch '\A(Host|Metric|Forward|Mtu|Dns)[46]\z') { throw '未知协议选项。' }
    if ($key.StartsWith('Host')) {
        if ($value -cnotin 'strong','weak','send','receive') { throw '请选择强主机或弱主机模型。' }
    } elseif ($key.StartsWith('Metric')) {
        if ($value -eq 'auto') { $value='auto' }
        else {
            if ($Original) { [void](Get-FixedNumber $value 0 65535 '原跃点') }
            else { [void](Get-FixedNumber $value 1 9999 '跃点') }
        }
    } elseif ($key.StartsWith('Forward')) {
        if ($value -cnotin 'Enabled','Disabled') { throw '转发仅支持开启或关闭。' }
    } elseif ($key.StartsWith('Dns')) { $value=Convert-DnsList $value ([int][string]$key[-1]) }
    else { $value=Convert-ProtocolValue $key $value }
    [ordered]@{Property=$key;Value=$value}
}
function Get-HostMode($iface) {
    if ($iface.WeakHostSend -notin 'Enabled','Disabled' -or $iface.WeakHostReceive -notin 'Enabled','Disabled') { throw '无法确认强弱主机配置。' }
    if ($iface.WeakHostSend -eq 'Enabled') {
        if ($iface.WeakHostReceive -eq 'Enabled') { 'weak' } else { 'send' }
    } elseif ($iface.WeakHostReceive -eq 'Enabled') { 'receive' } else { 'strong' }
}
function Read-StackPlan($Card,$F,$Snapshot=$null,[switch]$VerifyStored) {
    $key=$F.Property; $family=[int][string]$key[-1]
    if ($key.StartsWith('Host')) {
        $iface=Get-FamilyInterface $Card $family $Snapshot
        $value=Get-HostMode $iface
        $saved=@(Get-ProtocolRows $Card "IPv$family" PersistentStore $Snapshot)
        if($saved.Count -gt 1) { throw '持久配置不唯一。' }
        foreach ($field in 'WeakHostSend','WeakHostReceive') {
            $valueInStore=if ($saved.Count) { [string]$saved[0].$field } else { '' }
            if ($valueInStore -in 'Enabled','Disabled' -and $valueInStore -ne $iface.$field) { throw '主机模型活动值与持久值不一致。' }
            if ($VerifyStored -and $iface.$field -eq 'Enabled' -and $valueInStore -ne 'Enabled') { throw '弱主机选项未能在持久配置中核实。' }
        }
    } elseif ($key -in 'Metric4','Forward4') {
        if ($null -ne $Snapshot -and $Snapshot.ContainsKey('Stores4')) { $stores=$Snapshot.Stores4 }
        else {
            $stores=Get-AdapterStores $Card (Join-Path $env:WINDIR 'System32\netsh.exe') $Snapshot
            if ($null -ne $Snapshot) { $Snapshot.Stores4=$stores }
        }
        if ($key -eq 'Metric4') {
            if ($stores.Active.AutomaticMetric -notin 'Enabled','Disabled' -or (Test-MissingManualMetric $stores.Active)) { throw '手动跃点原值未核实。' }
            $value=if ($stores.Active.AutomaticMetric -eq 'Enabled') { 'auto' } else { [string]$stores.Active.InterfaceMetric }
            if ($VerifyStored -and $value -ne 'auto' -and $stores.Saved.AutomaticMetric -ne 'Disabled') { throw '未核实持久跃点。' }
            if ($stores.Saved.AutomaticMetric -eq 'Enabled' -and $value -ne 'auto' -or
                $stores.Saved.AutomaticMetric -eq 'Disabled' -and [string]$stores.Saved.InterfaceMetric -ne $value) { throw '跃点的活动和持久配置不同，请使用主窗口的专用备份还原。' }
        } else {
            $value=[string]$stores.Active.Forwarding
            if ($VerifyStored -and $value -eq 'Enabled' -and $stores.Saved.Forwarding -ne 'Enabled') { throw '未核实持久转发设置。' }
            if ($stores.Saved.Forwarding -in 'Enabled','Disabled' -and $stores.Saved.Forwarding -ne $value) { throw '转发活动值与持久值不一致。' }
        }
    } else {
        $data=(Read-ProtocolOption $Card $key $Snapshot).Data
        if ($key.StartsWith('Dns')) { $value=$data.Stored }
        else {
            if ($data.Stored -ne 'default' -and $data.Stored -ne $data.Current) { throw '当前与持久配置不同，未覆盖差异。' }
            if ($VerifyStored -and $data.Stored -eq 'default' -and $data.Current -notin 'auto','Disabled') { throw '未能核实写入的持久配置。' }
            $value=$data.Current
        }
    }
    Convert-StackPlan @{Property=$key;Value=[string]$value} -Original
}
function Set-StackPlan($Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null) {
    $key=$Target.Property; $value=$Target.Value
    $num=[int][string]$key[-1]
    if ($key.StartsWith('Dns')) { Write-DnsValue $Card $num $value $Previous.Value -Recover:$Recover -Journal $Journal; return }
    $fields=@{InterfaceIndex=[int]$Card.ifIndex;AddressFamily="IPv$num";ErrorAction='Stop'}
    if ($key.StartsWith('Host')) {
        $fields.WeakHostSend=if ($value -in 'weak','send') {'Enabled'}else{'Disabled'}
        $fields.WeakHostReceive=if ($value -in 'weak','receive') {'Enabled'}else{'Disabled'}
    } elseif ($key.StartsWith('Metric')) {
        if ($value -eq 'auto') { $fields.AutomaticMetric='Enabled' }
        else { $fields.AutomaticMetric='Disabled'; $fields.InterfaceMetric=[uint32]$value }
    } elseif ($key.StartsWith('Forward')) { $fields.Forwarding=$value }
    elseif ($key.StartsWith('Mtu')) { $fields.NlMtuBytes=[uint32]$value }
    else { throw '不支持的协议字段。' }
    Assert-CenterDevice $Card
    if($Previous -and !$Recover){ Assert-ExpectedValue (Read-StackPlan $Card $Target) $Previous '接口协议' }
    if($null -ne $Journal){$Journal.Stack=$true}
    Set-NetIPInterface @fields
}

function Convert-DomainPlan($F) {
    $domain=([string]$F.Domain).ToLowerInvariant().TrimEnd('.')
    if ($domain.Length -gt 253 -or $domain -cnotmatch '\A\.?[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+\z' -or $domain -notmatch '[a-z]') {
        throw '请输入完整域名或以点开头的域后缀，例如 .lab.example。国际域名请使用 ASCII 形式。'
    }
    if ($F.Rule -cnotin 'set','absent') { throw '请选择设置或删除规则。' }
    $dns=if($F.Rule -eq 'set'){Convert-DnsList $F.Servers 0}else{''}
    [ordered]@{Domain=$domain;Servers=$dns;Rule=$F.Rule}
}
function Find-DomainRule([string]$Domain) {
    $list=@(Get-DnsClientNrptRule -ErrorAction Stop | Where-Object { @($_.Namespace) -contains $Domain })
    if (!$list.Count) { return }
    $r=$list[0]
    if ($list.Count -ne 1 -or !(Test-PlainDomainRule $r)) {
        throw '此域已有其他程序、域策略或更复杂的规则，工具不覆盖它。'
    }
    $r
}
function Get-DomainView {
    $items=@(foreach($row in (Get-DnsClientNrptRule -ErrorAction Stop)) {
        $domain=$row.Namespace -join ','
        $servers=$row.NameServers -join ','
        $own=if (Test-PlainDomainRule $row) {'本工具'}else{'仅查看'}
        New-CenterItem "$domain   →   $servers   ·   $own" @{Domain=$domain;Servers=$servers;Rule='set'}
    })
    @{Items=$items;Info="本机共 $($items.Count) 条名称解析规则。只编辑由本工具创建的普通 DNS 规则。"}
}
function Set-DomainPlan($Target,$Previous=$null,$Journal=$null) {
    $row=Find-DomainRule $Target.Domain
    if($Previous){
        $live=if($row){Convert-DomainPlan @{Domain=$Target.Domain;Rule='set';Servers=($row.NameServers -join ',')}}
            else{Convert-DomainPlan @{Domain=$Target.Domain;Rule='absent'}}
        Assert-ExpectedValue $live $Previous '条件 DNS'
    }
    if($null -ne $Journal){$Journal.Domain=$true}
    if ($Target.Rule -eq 'absent') {
        if ($row) { Remove-DnsClientNrptRule -Name $row.Name -Force -ErrorAction Stop }
    } elseif ($row) {
        Set-DnsClientNrptRule -Name $row.Name -NameServers $Target.Servers.Split(',') -ErrorAction Stop
    } else {
        Add-DnsClientNrptRule -Namespace $Target.Domain -NameServers $Target.Servers.Split(',') -Comment 'WindowsNetworkTool/2/NRPT' -ErrorAction Stop
    }
}
function Convert-PortPlan($F) {
    if ($F.Rule -cnotin 'set','absent') { throw '请选择设置或删除转发。' }
    $local=Get-IpText $F.Listen 0 -AllowZero
    $port=[string](Get-FixedNumber $F.Port 1 65535 '监听端口')
    $remote=''; $other=''
    if ($F.Rule -eq 'set') {
        $remote=Get-IpText $F.Remote
        $other=[string](Get-FixedNumber $F.Other 1 65535 '目标端口')
        if ($port -eq $other -and ($local -eq $remote -or $local -in '0.0.0.0','::' -and [ipaddress]::IsLoopback([ipaddress]$remote))) { throw '转发不能指回自身。' }
    }
    [ordered]@{Listen=$local;Port=$port;Remote=$remote;Other=$other;Rule=$F.Rule}
}
function Get-PortEntries {
    foreach($direction in 'v4tov4','v4tov6','v6tov4','v6tov6') {
        $path="SYSTEM\CurrentControlSet\Services\PortProxy\$direction\tcp"
        $key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($path,$false)
        if (!$key) { continue }
        try {
            foreach($name in $key.GetValueNames()) {
                $current=[string]$key.GetValue($name,'',[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                $left=$name.Split('/'); $right=$current.Split('/')
                $values=[ordered]@{Listen=$left[0];Port=$left[1];Remote=$right[0];Other=$right[1];Rule='set'}
                $verified=$false
                try {
                    $valid=Convert-PortPlan $values
                    $verified=$left.Count -eq 2 -and $right.Count -eq 2 -and (Test-Maps $values $valid) -and (Get-PortDirection $valid) -eq $direction
                } catch { $verified=$false }
                [pscustomobject]@{Values=$values;Verified=$verified;Direction=$direction}
            }
        } finally { $key.Dispose() }
    }
}
function Get-PortDirection($F) {
    $left=if($F.Listen.Contains(':')){'v6'}else{'v4'}
    $right=if($F.Remote.Contains(':')){'v6'}else{'v4'}
    $left+'to'+$right
}
function Get-PortState($F) {
    $found=@(Get-PortEntries | Where-Object { $_.Values.Listen -eq $F.Listen -and $_.Values.Port -eq $F.Port })
    if ($found.Count -gt 1 -or ($found.Count -and !$found[0].Verified)) { throw '此端口已有多条规则或非 IP 目标，已停止。' }
    if ($found.Count) { return $found[0].Values }
    Convert-PortPlan @{Listen=$F.Listen;Port=$F.Port;Rule='absent'}
}
function Get-PortView {
    $list=@(foreach ($r in (Get-PortEntries)) {
        $v=$r.Values
        $type=if ($r.Verified) {$r.Direction}else{'只读'}
        New-CenterItem "$($v.Listen) / $($v.Port)  →  $($v.Remote) / $($v.Other)    ·    $type" $v
    })
    @{Items=$list;Info="当前有 $($list.Count) 条 TCP 端口转发。不自动修改防火墙或启动服务。"}
}
function Invoke-PortChange([string]$Verb,$F) {
    if ($Verb -cnotin 'add','set','delete') { throw '未知转发操作。' }
    $values=Convert-PortPlan $F
    if ($values.Rule -ne 'set') { throw '转发原值不全。' }
    $direction=Get-PortDirection $values
    $parts=@('interface','portproxy',$Verb,$direction,"listenaddress=$($values.Listen)","listenport=$($values.Port)",'protocol=tcp')
    if ($Verb -ne 'delete') { $parts+=@("connectaddress=$($values.Remote)","connectport=$($values.Other)") }
    [void](Invoke-AdapterNetsh (Join-Path $env:WINDIR 'System32\netsh.exe') $parts -PortProxy -Changing)
}
function Set-PortPlan($Target,$Previous=$null,[switch]$Recover,$Journal=$null) {
    $current=Get-PortState $Target
    if(!($Recover -and $current.Rule -eq 'absent' -and $Target.Rule -eq 'set' -and $Previous.Rule -eq 'set' -and (Get-PortDirection $Previous) -ne (Get-PortDirection $Target))){
        Assert-ExpectedValue $current $Previous '端口转发'
    }
    if($null -ne $Journal){$Journal.Port=$true}
    if ($Target.Rule -eq 'absent') {
        if ($current.Rule -eq 'set') { Invoke-PortChange 'delete' $current }
    } elseif ($current.Rule -eq 'absent') { Invoke-PortChange 'add' $Target }
    elseif ((Get-PortDirection $current) -eq (Get-PortDirection $Target)) { Invoke-PortChange 'set' $Target }
    else {
        Invoke-PortChange 'delete' $current
        if($Previous -and (Get-PortState $Target).Rule -ne 'absent'){throw '端口规则已变化，停止添加。'}
        Invoke-PortChange 'add' $Target
    }
}
function Convert-SharingPlan($F) {
    $guid=[guid]::Empty
    if (![guid]::TryParseExact([string]$F.Partner,'D',[ref]$guid) -or $guid -eq [guid]::Empty) { throw '请选择接收共享的第二张网卡。' }
    if ($F.Sharing -cnotin 'on','off') { throw '请选择启用或关闭网络共享。' }
    [ordered]@{Partner=$guid.ToString('D');Sharing=$F.Sharing}
}
function Get-SharingContext($Card,[string]$Partner) {
    if ($Partner -eq ([guid]$Card.InterfaceGuid).ToString('D')) { throw '共享出口与接收设备必须不同。' }
    if ((Get-Service -Name SharedAccess -ErrorAction Stop).Status -ne 'Running') { throw '系统 Internet 连接共享服务未运行，请先在 Windows 服务中启动 SharedAccess。' }
    $other=Get-CenterDevice $Partner
    $manager=New-Object -ComObject HNetCfg.HNetShare -ErrorAction Stop
    $list=@(foreach($conn in $manager.EnumEveryConnection) {
        $props=$manager.NetConnectionProps.Invoke($conn)
        $config=$manager.INetSharingConfigurationForINetConnection.Invoke($conn)
        if (!$config -or !$props.Guid) { throw '系统未能返回完整共享状态。' }
        $role=if ($config.SharingEnabled) {[int]$config.SharingConnectionType}else{-1}
        [pscustomobject]@{Id=([guid]$props.Guid).ToString('D');Config=$config;Role=$role}
    })
    $a=@($list|Where-Object Id -eq ([guid]$Card.InterfaceGuid).ToString('D'))
    $b=@($list|Where-Object Id -eq $Partner)
    if ($a.Count -ne 1 -or $b.Count -ne 1) { throw 'Windows 未为这两张网卡提供连接共享。' }
    $enabled=@($list | Where-Object Role -ne -1)
    if ($enabled.Count -and ($enabled.Count -ne 2 -or $a[0].Role -ne 0 -or $b[0].Role -ne 1)) {
        throw 'Windows 已有其他共享配对或状态不完整。不会覆盖第三张网卡。'
    }
    [pscustomobject]@{A=$a[0];B=$b[0];Other=$other;Manager=$manager;Sharing=if ($enabled.Count){'on'}else{'off'}}
}
function Get-SharedAddressStamp($Partner) {
    Assert-CenterDevice $Partner
    $values=[ordered]@{Dhcp=[string](Get-FamilyInterface $Partner 4).Dhcp;Dns=[string](Read-ProtocolOption $Partner Dns4).Data.Stored}
    foreach($store in 'ActiveStore','PersistentStore') {
        $rows=Get-ManualConfig $Partner 4 $store
        $values[$store]=@($rows.Addresses,$rows.Gateways)
    }
    Get-CenterDigest $values
}
function Set-SharingPlan($Card,$Target,$Previous=$null,$Journal=$null) {
    $ctx=Get-SharingContext $Card $Target.Partner
    if($Previous -and $ctx.Sharing -cne $Previous.Sharing){throw '共享状态已改变，请重新预览。'}
    if ($Target.Sharing -eq $ctx.Sharing) { return }
    Assert-CenterDevice $Card
    Assert-CenterDevice $ctx.Other
    if($null -ne $Journal){$Journal.Sharing=$true}
    if ($Target.Sharing -eq 'on') {
        $ctx.A.Config.EnableSharing(0)
        try { $ctx.B.Config.EnableSharing(1) }
        catch { $ctx.A.Config.DisableSharing(); throw }
    } else {
        $ctx.B.Config.DisableSharing()
        try { $ctx.A.Config.DisableSharing() }
        catch { $ctx.B.Config.EnableSharing(1); throw }
    }
}
function Convert-FirewallPlan($F) {
    if ($F.Transport -cnotin 'TCP','UDP' -or $F.Rule -cnotin 'set','absent') { throw '请选择 TCP 或 UDP 及规则操作。' }
    $port=Get-FixedNumber $F.Port 1 65535 '本地端口'
    [ordered]@{Transport=$F.Transport;Port=[string]$port;Rule=$F.Rule}
}
function Get-FirewallName($Card,$F) {
    'WindowsNetworkTool-'+([guid]$Card.InterfaceGuid).ToString('N')+'-'+$F.Transport+'-'+$F.Port
}
function Read-FirewallRule($Card,$F) {
    $name=Get-FirewallName $Card $F
    $rows=@(Get-OptionalNetRows {Get-NetFirewallRule -Name $name -PolicyStore PersistentStore -ErrorAction Stop})
    if (!$rows.Count) { return }
    $rule=$rows[0]
    $port=$rule|Get-NetFirewallPortFilter -ErrorAction Stop
    $ips=$rule|Get-NetFirewallAddressFilter -ErrorAction Stop
    $nic=$rule|Get-NetFirewallInterfaceFilter -ErrorAction Stop
    $app=$rule|Get-NetFirewallApplicationFilter -ErrorAction Stop
    $svc=$rule|Get-NetFirewallServiceFilter -ErrorAction Stop
    $types=$rule|Get-NetFirewallInterfaceTypeFilter -ErrorAction Stop
    $security=$rule|Get-NetFirewallSecurityFilter -ErrorAction Stop
    # A local rule may have been narrowed in wf.msc since it was created.
    # Accept the exact template only. Do not replay arbitrary firewall policy.
    foreach ($filter in $port,$ips,$nic,$app,$svc,$types,$security) {
        if (!$filter -or @($filter).Count -ne 1) { throw '防火墙筛选条件不完整，请在系统中核实。' }
    }
    if (($ips.LocalAddress -join ',') -ne 'Any' -or ($port.RemotePort -join ',') -ne 'Any' -or
        [string]$port.DynamicTarget -notin 'Any','0','None','' -or ($port.IcmpType -join ',') -notin 'Any','' -or
        [string]$app.Program -ne 'Any' -or [string]$app.Package -notin '','Any' -or [string]$svc.Service -ne 'Any' -or
        ($types.InterfaceType -join ',') -ne 'Any' -or $security.Authentication -ne 'NotRequired' -or
        $security.Encryption -ne 'NotRequired' -or [string]$security.OverrideBlockRules -ne 'False' -or
        $security.LocalUser -ne 'Any' -or $security.RemoteUser -ne 'Any' -or $security.RemoteMachine -ne 'Any' -or
        $rule.EdgeTraversalPolicy -ne 'Block' -or [string]$rule.LocalOnlyMapping -eq 'True' -or
        [string]$rule.LooseSourceMapping -eq 'True' -or $rule.Owner -or $rule.PolicyAppId -or $rule.RemoteDynamicKeywordAddresses -or
        ($rule.Platform -join ',') -or $rule.Group -or $rule.LocalUserAuthorizedList -or $rule.RemoteMachineAuthorizedList) {
        throw '此规则带有附加筛选条件，无法原样重建，请使用系统防火墙管理。'
    }
    if ($rows.Count -ne 1 -or $rule.Description -cne 'WindowsNetworkTool/2/LocalSubnet' -or
        $rule.Direction -ne 'Inbound' -or $rule.Profile -ne 'Private' -or $rule.Action -ne 'Allow' -or $rule.Enabled -ne 'True' -or
        [string]$port.Protocol -ne $F.Transport -or ($port.LocalPort -join ',') -ne $F.Port -or
        ($ips.RemoteAddress -join ',') -ne 'LocalSubnet' -or ($nic.InterfaceAlias -join ',') -cne $Card.Name) { throw '同名防火墙规则不符合工具范围，请在系统中核实。' }
    $rule
}
function Set-FirewallPlan($Card,$F,$Previous=$null,$Journal=$null) {
    if ($Card.Name -match '[*?\[\]]') { throw '网卡名称包含通配符，已阻止扩大防火墙范围。' }
    $old=Read-FirewallRule $Card $F
    Assert-CenterDevice $Card
    if($Previous -and ($Previous.Rule -eq 'set') -ne [bool]$old){throw '防火墙规则已改变，请重新预览。'}
    if($null -ne $Journal){$Journal.Firewall=$true}
    if ($F.Rule -eq 'absent') {
        if ($old) { Remove-NetFirewallRule -InputObject $old -Confirm:$false -ErrorAction Stop }
    } elseif (!$old) {
        $fields=@{Name=(Get-FirewallName $Card $F);DisplayName="网络工具 · $($Card.Name) · $($F.Transport) $($F.Port)"
            Description='WindowsNetworkTool/2/LocalSubnet';InterfaceAlias=$Card.Name;Protocol=$F.Transport;LocalPort=[int]$F.Port
            Action='Allow';Direction='Inbound';Profile='Private';RemoteAddress='LocalSubnet';PolicyStore='PersistentStore';Enabled='True'}
        [void](New-NetFirewallRule @fields -ErrorAction Stop)
    }
}

function Get-WifiRecords($Card) {
    if(!('WirelessProfiles' -as [type])){throw '请使用已内嵌无线组件的正式程序。'}
    [WirelessProfiles]::Read([guid]$Card.InterfaceGuid)
}
function Get-WifiKey($Card,$Items,$Row,[string]$Property) {
    # The receipt must still identify the original order, apart from the one editable field.
    $other=@(foreach($i in $Items){
        if($Property -eq 'Order' -and $i.Name -ceq $Row.Name){continue}
        [ordered]@{Name=$i.Name;User=[bool]$i.User;Managed=[bool]$i.Managed;Mode=$(if($Property -eq 'Connection' -and $i.Name -ceq $Row.Name){''}else{$i.Mode})}
    })
    Get-CenterDigest ([ordered]@{Card=[string]$Card.InterfaceGuid;Property=$Property;Selected=$Row.Name
        User=[bool]$Row.User;Mode=$(if($Property -eq 'Order'){$Row.Mode}else{''});Other=$other})
}
function Test-WifiName([string]$Name) {
    $Name.Length -in 1..255 -and $Name -ceq $Name.Trim() -and $Name -notmatch '[\x00-\x1f"\\*?\[\]]'
}
function Get-WifiView($Card) {
    try{$list=@(Get-WifiRecords $Card)}
    catch{return @{Items=@();Info='无法读取无线配置。'+$_.Exception.GetBaseException().Message;Detail='请选择 Wi-Fi 网卡。请核实 WLAN 自动配置服务、Windows 位置权限和组织策略。不会尝试强制连接。'}}
    $current=@($list|Where-Object Current)
    $total=$list.Count
    $items=@(foreach($row in $list){
        $mode=switch($row.Mode){'auto'{'自动连接'} 'manual'{'手动连接'} default{'偏好未核实'}}
        $title="$($row.Position)    $($row.Name)    ·    $mode"+$(if($row.Current){'    ·    当前网络'}else{''})
        $label=if($row.Managed){'组织策略 · 只读'}elseif($row.User){'当前用户'}else{'所有用户'}
        $values=@{}
        $info=$label+' · 仅调整所选网卡的保存偏好，不直接建立连接。'
        if($row.Managed -or !$row.Mode -or !(Test-WifiName $Card.Name) -or !(Test-WifiName $row.Name) -or
            @($list|Where-Object Name -eq $row.Name).Count -ne 1 -or $list.Count -gt 128){
            $info+=' 身份、策略或原值不能完整核对，此记录只读。'
        }else{
            $values=@{Profile=[string]$row.Name;Connection=[string]$row.Mode;Order=[string]$row.Position;
                OrderKey=(Get-WifiKey $Card $list $row Order);ConnectionKey=(Get-WifiKey $Card $list $row Connection)}
        }
        New-CenterItem $title $values $info
    })
    $text=if($current.Count -eq 1){'当前连接 · '+$current[0].Name}else{'当前网络未连接或读取受限'}
    @{Items=$items;Info="$total 份已保存的无线配置。$text。";Detail='序号越小，优先级越高。更改自动连接只影响 Windows，不授权应用执行任何网络方案。'}
}
function Convert-WifiTarget($F) {
    if($F.Property -cnotin 'Order','Connection' -or !(Test-WifiName $F.Profile) -or $F.Signature -cnotmatch '\A[A-F0-9]{64}\z'){throw '请重新读取并选择一份可核实的无线配置。'}
    if($F.Property -ceq 'Order'){[void](Get-FixedNumber $F.Value 1 128 '优先级')}
    elseif($F.Value -cnotin 'auto','manual'){throw '自动连接偏好无效。'}
    [ordered]@{Property=$F.Property;Profile=$F.Profile;Signature=$F.Signature;Value=$F.Value}
}
function Read-WifiState($Card,$F) {
    if(!(Test-WifiName $Card.Name)){throw '此网卡名称不适用。'}
    $list=@(Get-WifiRecords $Card)
    $match=@($list|Where-Object Name -eq $F.Profile)
    if($list.Count -gt 128 -or $match.Count -ne 1 -or $match[0].Name -cne $F.Profile -or $match[0].Managed -or !$match[0].Mode){throw '无线配置受限制或已变化。'}
    $row=$match[0]
    $key=Get-WifiKey $Card $list $row $F.Property
    if($key -cne $F.Signature){throw '无线配置列表、权限或偏好已被其他程序改变，请刷新。'}
    if($F.Property -ceq 'Order'){
        $target=Get-FixedNumber $F.Value 1 $list.Count '优先级'
        $min=[Math]::Min([int]$row.Position,$target);$max=[Math]::Max([int]$row.Position,$target)
        if(@($list|Where-Object {$_.Managed -and $_.Position -ge $min -and $_.Position -le $max}).Count){throw '不能移过组织管理的无线配置。'}
    }
    $value=if($F.Property -ceq 'Order'){[string]$row.Position}else{[string]$row.Mode}
    [ordered]@{Property=$F.Property;Profile=$row.Name;Signature=$key;Value=$value}
}
function Invoke-WifiPreference($Card,$F) {
    [WirelessProfiles]::Change([guid]$Card.InterfaceGuid,[string]$Card.Name,$F.Profile,$F.Property,$F.Value)
}
function Write-WifiState($Card,$Target,$Previous,$Journal) {
    $live=Read-WifiState $Card $Target
    if(!$Previous -or !(Test-Maps $Previous $live)){throw '无线配置在写入前已有变化，已停止。'}
    Assert-CenterDevice $Card
    if($null -ne $Journal){$Journal.Wifi=$true}
    Invoke-WifiPreference $Card $Target
}

function Get-CenterLabel([string]$Kind) {
    $names=@{Wifi='Wi-Fi 连接偏好';AdapterOptions='网卡参数';OldDevice='清理旧网卡实例';Address='IP 地址与 DNS';Recovery='快照组合恢复';Route='静态路由';Routes='路由更改清单';Device='网卡控制';Stack='接口协议';Driver='驱动属性';
        Domain='条件 DNS';DohTemplate='DoH 模板';Dot='DoT 全局策略';Proxy='代理设置';Binding='IPv6 绑定';Doh='加密 DNS';Port='TCP 端口转发';Sharing='连接共享';Firewall='局域网入站规则'}
    if (!$names.ContainsKey($Kind)) { throw '未知配置类型。' }
    return $names[$Kind]
}
function Convert-CenterTarget([string]$Kind,$F,[switch]$Original) {
    switch -CaseSensitive ($Kind) {
        'OldDevice' {
            if ($F.Reference -cnotmatch '\A[A-F0-9]{64}\z') { throw '请选择可核实的旧网卡实例。' }
            [ordered]@{Reference=$F.Reference;Value='移除这个旧实例'}
        }
        'Address' { Convert-AddressPlan $F }
        'Route' { Convert-RoutePlan $F }
        'Recovery' { Convert-RecoveryPlan $F }
        'Routes' { Convert-RouteBatch $F }
        'Device' { Convert-DevicePlan $F }
        'Stack' { Convert-StackPlan $F -Original:$Original }
        'Wifi' {Convert-WifiTarget $F}
        'AdapterOptions' { Convert-InterfaceOption $F }
        'Driver' {
            if (!$F.Property -or !$F.Value) { throw '请从列表中选择驱动属性及有效取值。' }
            [ordered]@{Property=$F.Property;Value=$F.Value}
        }
        'DohTemplate' { Convert-DohTemplate $F }
        'Dot' { Convert-DotPlan $F }
        'Proxy' { Convert-ProxyPlan $F }
        'Binding' { Convert-BindingPlan $F }
        'Doh' { Convert-DohPlan $F }
        'Domain' { Convert-DomainPlan $F }
        'Port' { Convert-PortPlan $F }
        'Sharing' { Convert-SharingPlan $F }
        'Firewall' { Convert-FirewallPlan $F }
        default { throw '只允许操作已知配置项。' }
    }
}
function Read-CenterState([string]$Kind,$Card,$F,[switch]$VerifyStored) {
    switch -CaseSensitive ($Kind) {
        'OldDevice' {
            $old=Find-OldDevice $F
            [ordered]@{Reference=$F.Reference;Value=[string]$old.FriendlyName;Instance=[string]$old.InstanceId}
        }
        'Address' { Read-AddressPlan $Card $F -View @{MergeFamilies=$true} }
        'Route' { Get-RouteState $Card $F }
        'Recovery' { Read-RecoveryPlan $Card $F }
        'Routes' { Read-RouteBatch $Card $F }
        'Device' { Get-DevicePlan $Card $F }
        'Stack' { Read-StackPlan $Card $F -VerifyStored:$VerifyStored }
        'Wifi' {Read-WifiState $Card $F}
        'AdapterOptions' { Read-InterfaceOption $Card $F }
        'Driver' {
            $entry=Get-DriverEntry $Card $F
            [ordered]@{Property=$F.Property;Value=[string]$entry.DisplayValue}
        }
        'DohTemplate' { Read-DohTemplate $F }
        'Dot' { Read-DotPlan }
        'Proxy' { Read-ProxyPlan $F }
        'Binding' { Read-BindingPlan $Card }
        'Doh' { Read-DohPlan $F }
        'Domain' {
            $row=Find-DomainRule $F.Domain
            if ($row) { Convert-DomainPlan @{Domain=$F.Domain;Rule='set';Servers=($row.NameServers -join ',')} }
            else { Convert-DomainPlan @{Domain=$F.Domain;Rule='absent'} }
        }
        'Port' { Get-PortState $F }
        'Sharing' {
            $ctx=Get-SharingContext $Card $F.Partner
            [ordered]@{Partner=$F.Partner;Sharing=$ctx.Sharing}
        }
        'Firewall' {
            $rule=if (Read-FirewallRule $Card $F) {'set'}else{'absent'}
            [ordered]@{Transport=$F.Transport;Port=$F.Port;Rule=$rule}
        }
        default { throw '缺少配置读取方式。' }
    }
}
function Write-CenterState([string]$Kind,$Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null) {
    switch -CaseSensitive ($Kind) {
        'OldDevice' { Remove-OldDevice $Target }
        'Address' { Set-AddressPlan $Card $Target $Previous -Recover:$Recover -Journal $Journal; Assert-AddressReady $Card $Target }
        'Route' { Set-RoutePlan $Card $Target $Previous -Recover:$Recover -Journal $Journal }
        'Recovery' { Set-RecoveryPlan $Card $Target $Previous -Recover:$Recover -Journal $Journal }
        'Routes' { Set-RouteBatch $Card $Target $Previous -Recover:$Recover -Journal $Journal }
        'Device' { Set-DevicePlan $Card $Target $Previous -Journal $Journal }
        'Stack' { Set-StackPlan $Card $Target $Previous -Recover:$Recover -Journal $Journal }
        'Wifi' {Assert-HardwareApproval $Kind $Target;Write-WifiState $Card $Target $Previous $Journal}
        'AdapterOptions' { Write-InterfaceOption $Card $Target $Previous $Journal }
        'Driver' {
            Assert-HardwareApproval $Kind $Target $Card
            $current=Assert-CenterDevice $Card -PassThru
            if((Get-DriverRevision $current) -cne (Get-DriverRevision $Card)){throw '写入前网卡驱动已更换，请重新预览。'}
            $property=Get-DriverEntry $current $Target
            if($Previous -and $property.DisplayValue -cne $Previous.Value){throw '驱动属性已由其他程序修改，请重新预览。'}
            if($null -ne $Journal){$Journal.Driver=$true}
            Set-NetAdapterAdvancedProperty -InputObject $property -DisplayValue $Target.Value -NoRestart -ErrorAction Stop
        }
        'DohTemplate' { Set-DohTemplate $Target $Previous -Journal $Journal }
        'Dot' { Set-DotPlan $Target $Previous -Journal $Journal }
        'Proxy' { Set-ProxyPlan $Target $Previous -Journal $Journal }
        'Binding' { Set-BindingPlan $Card $Target $Previous -Journal $Journal }
        'Doh' { Set-DohPlan $Target $Previous -Journal $Journal }
        'Domain' { Set-DomainPlan $Target $Previous -Journal $Journal }
        'Port' { Set-PortPlan $Target $Previous -Recover:$Recover -Journal $Journal }
        'Sharing' { Set-SharingPlan $Card $Target $Previous -Journal $Journal }
        'Firewall' { Set-FirewallPlan $Card $Target $Previous -Journal $Journal }
        default { throw '没有对应的写入方式。' }
    }
}
function Get-CenterPath([ValidateSet('network-profiles','config-changes','network-snapshots','route-plans','network-groups')][string]$Branch,[string]$Token='') {
    $path=$toolDirectory
    $segments=@($(if($appRecordFolder){$appRecordFolder}else{'logs'}),$Branch)
    if ($Token) {
        if ($Token -cnotmatch '\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z') { throw '记录编号格式无效。' }
        $segments+=$Token
    }
    foreach($piece in $segments) {
        $path=[IO.Path]::Combine($path,$piece)
        if ([IO.Directory]::Exists($path) -and [IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) {
            throw '配置记录目录不能是重解析点。'
        }
    }
    $path
}
function Assert-PrivateRecordPath([string]$Path) {
    if($appRecordFolder -ne 'Data' -or !('ValidationPolicy' -as [type])){return}
    $node=[IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($Path))
    $root=[IO.Path]::GetFullPath($toolDirectory)
    $limit=0
    while($node -and $limit++ -lt 5){
        [ValidationPolicy]::VerifyDirectory($node.FullName)
        if($node.FullName -eq $root){return}
        $node=$node.Parent
    }
    throw '无法确认应用记录的所属目录。'
}
function Protect-CenterRecord([string]$Path,$Data,[string]$EntropyName='') {
    Assert-PrivateRecordPath $Path
    if (!$EntropyName) { $EntropyName=[IO.Path]::GetFileName($Path) }
    if (!('Security.Cryptography.ProtectedData' -as [type])) {Add-Type -AssemblyName System.Security}
    $text=ConvertTo-Json -InputObject $Data -Compress -Depth 14
    $entropy=[Text.Encoding]::UTF8.GetBytes('WindowsNetworkTool/2/'+$EntropyName)
    $cipher=[Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($text),$entropy,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    if ($cipher.Length -gt 524288) { throw '此记录超过可验证的大小上限，请拆分后保存。' }
    if ($Path.Length -ge 260) { throw '记录文件路径过长，无法安全保存。请缩短数据目录路径。' }
    # A newly created file belongs to this call only after CreateNew succeeds.
    $stream=[IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        try { $stream.Write($cipher,0,$cipher.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        if ((Unprotect-CenterRecord $Path -Raw -EntropyName $EntropyName) -cne $text) { throw '备份落盘后无法核实，已停止。' }
    } catch {
        $reason=$_
        try { [IO.File]::Delete($Path) } catch { Write-Verbose '未能清理不完整记录。' }
        throw $reason
    }
}
function Unprotect-CenterRecord([string]$Path,[switch]$Raw,[string]$EntropyName='') {
    if (!('Security.Cryptography.ProtectedData' -as [type])) {Add-Type -AssemblyName System.Security}
    $file=[IO.FileInfo]::new($Path)
    if (!$file.Exists -or $file.Length -lt 1 -or $file.Length -gt 524288 -or $file.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw '记录不存在或不符合安全读取条件。'
    }
    if (!$EntropyName) { $EntropyName=$file.Name }
    $entropy=[Text.Encoding]::UTF8.GetBytes('WindowsNetworkTool/2/'+$EntropyName)
    $plain=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($Path),$entropy,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    $text=[Text.UTF8Encoding]::new($false,$true).GetString($plain)
    if ($Raw) { return $text }
    ConvertFrom-Json -InputObject $text -ErrorAction Stop
}
function Read-CenterRecord($Branch,$Token) {
    if (!$Token) { throw '请选择本机保存的记录。' }
    $folder=Get-CenterPath $Branch $Token
    $file=switch ($Branch) { 'network-profiles' {'profile.dat'} 'network-groups' {'group.dat'} 'network-snapshots' {'snapshot.dat'} 'route-plans' {'route.dat'} 'config-changes' {'before.dat'} default { throw '未知记录类型。' } }
    $record=Unprotect-CenterRecord ([IO.Path]::Combine($folder,$file))
    if ($record.Token -cne $Token -or $record.Version -ne 2 -or $record.Branch -cne $Branch) { throw '记录类型或编号不匹配。' }
    if ($Branch -eq 'config-changes') {
        $receipt=Join-Path $folder 'result.dat'
        $state='待核实'
        $observation=Join-Path $folder 'review.dat'
        $originalState=''
        if([IO.File]::Exists($receipt)) {
            $result=Unprotect-CenterRecord $receipt
            if ($result.Token -cne $Token -or $result.Hash -cne (Get-RepairDigest (Join-Path $folder $file))) { throw '记录不一致。' }
            $state=[string]$result.Outcome
        }
        if([IO.File]::Exists($observation)){
            $reviewed=Unprotect-CenterRecord $observation
            if($state -cne '需手动复查' -or !$record.Reversible -or $record.Kind -eq 'Sharing' -or
                $reviewed.Token -cne $Token -or $reviewed.Hash -cne $result.Hash -or
                $reviewed.ReceiptHash -cne (Get-ChangeReceiptHash $receipt) -or
                $reviewed.Outcome -cnotin '补记·现值符合原值','补记·现值符合目标'){
                throw '补记与原始回执不一致，请核实备份。'
            }
            $originalState=$state
            $state=[string]$reviewed.Outcome
        }
        $record | Add-Member -NotePropertyName Outcome -NotePropertyValue $state
        if($state -ne '待核实' -and $result.PSObject.Properties['Attempted']) {
            $record|Add-Member NoteProperty AttemptedKnown $true
            $record|Add-Member NoteProperty Attempted @($result.Attempted)
        }
        if($state -ne '待核实' -and $result.Members){$record|Add-Member NoteProperty Members @($result.Members)}
        if($state -ne '待核实' -and $result.PartnerObserved) {
            $record|Add-Member NoteProperty PartnerObserved $result.PartnerObserved
            $record|Add-Member NoteProperty PartnerStamp ([string]$result.PartnerStamp)
        }
        $reason=if ($state -ne '待核实') { [string]$result.Reason } else { '未找到写入结果，请先读取现状，核实工作进程是否已结束。' }
        if($originalState){
            $reason='原始结果为“'+$originalState+'”。'+$reason+' 此后由用户核对并补记当前状态，不代表当时已确认或已回滚。'
        }
        $record | Add-Member -NotePropertyName Reason -NotePropertyValue $reason
    }
    return $record
}
function Get-ConfigList([string]$Branch) {
    $dir=Get-CenterPath $Branch
    $items=@(); $unavailable=0
    if ([IO.Directory]::Exists($dir)) {
        $dirs=Get-ChildItem -LiteralPath $dir -Directory -Force -ErrorAction Stop | Where-Object { $_.Name -cmatch '\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z' } | Sort-Object CreationTimeUtc -Descending
        foreach ($d in $dirs) {
            try {
                $record=Read-CenterRecord $Branch $d.Name
                if ($Branch -eq 'network-profiles') {
                    $map=Convert-AddressPlan (Convert-FieldMap $record.Fields)
                    $item=New-CenterItem $record.Label $map ("保存于 "+$record.Time+"   ·   "+$record.Device) $d.Name
                    $item|Add-Member NoteProperty Meta @{Icon=[string]$record.Icon;Tint=[string]$record.Tint;Favorite=[string]$record.Favorite;Hotkey=[string]$record.Hotkey
                        MatchGateway=[string]$record.MatchGateway;MatchNetwork=[string]$record.MatchNetwork;Group=[string]$record.Group;Binding=[string]$record.Binding;Wifi=[string]$record.Wifi;Rank=[string]$record.Rank;Device=[string]$record.Device;Revision=(Get-CenterDigest $record)}
                    $items+=$item
                } else {
                    $state=$record.Outcome
                    $title=$record.Time+'  ·  '+(Get-CenterLabel $record.Kind)+'  ·  '+$record.Label+'  ·  '+$state
                    $detail=$record.Summary+[Environment]::NewLine+'备份编号  '+$d.Name
                    if ($record.Reason) { $detail+=[Environment]::NewLine+'原因  '+$record.Reason }
                    if (!$record.Reversible) { $detail+=[Environment]::NewLine+'此操作没有可恢复的配置值。' }
                    $items+=New-CenterItem $title @{CanUndo=([string](Test-UndoRecord $record))} $detail $d.Name
                }
            } catch { $unavailable++ }
        }
    }
    @{Items=$items;Info="可读 $($items.Count) 份，无法解密或未核实 $unavailable 份。仅本机当前用户可读取。"}
}
function Confirm-CenterReplacement([string]$Path,[string]$Digest) {
    Assert-PrivateRecordPath $Path
    $stream=[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::Read)
    try {
        # Flush the final handle as well as the staged ciphertext. A successful
        # rename alone is not a durability or readback acknowledgement.
        $stream.Flush($true)
        if($stream.Length -gt 524288 -or (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -cne $Digest){
            throw [IO.InvalidDataException]::new('正式记录读回与暂存内容不符。')
        }
    } finally { $stream.Dispose() }
}
function Update-CenterFile([string]$Path,$Record) {
    $file=[IO.FileInfo]::new($Path)
    if (!$file.Exists -or $file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '更新目标不存在或不是普通记录。' }
    # Keep the replacement on the same volume. Both names fit wherever group.dat fits.
    # File.Replace with a null backup is not reliable through the PS 5.1 binder.
    $room=258-$file.DirectoryName.Length
    if($room -lt 9 -or $file.FullName.Length -ge 260){throw '记录目录路径过长，无法安全替换，原记录未修改。'}
    $n=[Math]::Min(16,$room-2)
    $id=[guid]::NewGuid().ToString('N').Substring(0,$n)
    $temp=[IO.Path]::Combine($file.DirectoryName,$id+'.t')
    $backup=[IO.Path]::Combine($file.DirectoryName,$id+'.b')
    if([IO.File]::Exists($backup) -or [IO.Directory]::Exists($backup)){throw '临时备份重名，请重试。'}
    Protect-CenterRecord $temp $Record -EntropyName $file.Name
    try {
        $digest=(Get-FileHash -LiteralPath $temp -Algorithm SHA256 -ErrorAction Stop).Hash
        if(!$digest){throw '暂存记录未能核实，已停止替换。'}
        [IO.File]::Replace($temp,$file.FullName,$backup)
        try { Confirm-CenterReplacement $file.FullName $digest }
        catch { throw [IO.IOException]::new('已替换记录，但未能确认保存结果。请重新打开核对，旧版备份已保留。',$_.Exception) }
    } finally {
        if([IO.File]::Exists($temp)){try{[IO.File]::Delete($temp)}catch{Write-Verbose '未完成的临时记录清理失败。'}}
    }
    # At this point the verified new ciphertext is committed. A cleanup failure cannot undo it.
    try{[IO.File]::Delete($backup)}catch{Write-Verbose '内容已更新，旧版加密副本尚未清理。'}
}
function Save-NetworkProfile($Request) {
    $name=([string]$Request.Label).Trim()
    if ($name -notmatch '\A[^\x00-\x1f]{1,48}\z') { throw '请填写 1 至 48 个字符的方案名。' }
    $fields=Convert-AddressPlan (Convert-FieldMap $Request.Fields)
    $list=Get-ConfigList 'network-profiles'
    if (@($list.Items | Where-Object { $_.Title -eq $name -and $_.Token -cne $Request.Token }).Count) { throw '同名方案已存在，请换一个名称。' }
    $binding=''
    if($Request.Binding) {
        if ($Request.Binding -cne $Request.Id) { throw '绑定的网卡必须是当前选择的网卡。' }
        $card=Get-CenterDevice $Request.Id -IncludeOff
        if ($card.Name -cne $Request.Name -or $card.InterfaceDescription -cne $Request.Model) { throw '绑定目标已改变，请重新选择。' }
        $binding=[string]$Request.Binding
    }
    $group=([string]$Request.Group).Trim()
    if($group -match '[\x00-\x1f]' -or $group.Length -gt 32){throw '方案分类最多 32 个字符，不能含控制字符。'}
    $wifi=[string]$Request.Wifi
    if($wifi -match '[\x00-\x1f]' -or [Text.Encoding]::UTF8.GetByteCount($wifi) -gt 32){throw 'Wi-Fi 名称不能超过 32 字节。'}
    $gw=[string]$Request.MatchGateway
    if($gw){$gw=Get-IpText $gw}
    $network=[string]$Request.MatchNetwork
    if($network){
        $guid=[guid]::Empty
        if(![guid]::TryParse($network,[ref]$guid) -or $guid -eq [guid]::Empty){throw '网络标识应为有效的 Windows 网络 GUID。'}
        $network=$guid.ToString('D')
    }
    if(($gw -or $network) -and !$wifi){throw '额外匹配条件需要同时填写 Wi-Fi 名称。'}
    $icon=[string]$Request.Icon;$tint=[string]$Request.Tint;$favorite=[string]$Request.Favorite
    if($icon -cnotin '','◆','●','▲','■','⌂','✈' -or $tint -cnotin '','Blue','Plum','Amber','Rose' -or $favorite -cnotin '','yes','no'){throw '不支持的方案样式。'}
    $hotkey=[string]$Request.Hotkey
    if($hotkey){
        if($hotkey -cnotmatch '^[1-9]$' -or !$binding){throw '全局快捷键需要绑定到一张明确的网卡。'}
        if(@($list.Items|Where-Object {$_.Token -cne $Request.Token -and $_.Meta.Hotkey -ceq $hotkey}).Count){throw '此快捷键已用于另一方案。'}
        if(@((Get-BundleList -Summary).Items|Where-Object {$_.Meta.Hotkey -ceq $hotkey}).Count){throw '此快捷键已用于组合方案。'}
    }
    $rank=if([string]$Request.Rank) {Get-FixedNumber $Request.Rank 0 9999 '排序号'}else{100}
    if ($Request.Token) {
        $token=[string]$Request.Token
        $old=Read-CenterRecord 'network-profiles' $token
        if (!$Request.Revision -or (Get-CenterDigest $old) -cne $Request.Revision) {throw '方案已经更新，请重新读取。'}
        $dir=Get-CenterPath 'network-profiles' $token
    } else {
        $dir=New-RepairDirectory $toolDirectory 'network-profiles'
        $token=[IO.Path]::GetFileName($dir)
    }
    $data=[ordered]@{Version=2;Branch='network-profiles';Token=$token;Time=(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
        Label=$name;Device=[string]$Request.Name;Binding=$binding;Icon=$icon;Tint=$tint;Favorite=$favorite
        Hotkey=$hotkey;MatchNetwork=$network;MatchGateway=$gw;Group=$group;Wifi=$wifi;Rank=[string]$rank;Fields=$fields}
    $path=Join-Path $dir 'profile.dat'
    if ($Request.Token) { Update-CenterFile $path $data } else { Protect-CenterRecord $path $data }
    @{Info="已保存方案「$name」，没有修改网卡。";Token=$token}
}
function Remove-NetworkProfile($Request) {
    $token=[string]$Request.Token
    $record=Read-CenterRecord 'network-profiles' $token
    if ($Request.Revision -and (Get-CenterDigest $record) -cne $Request.Revision) { throw '方案已经更新，请重读后再删除。' }
    if ($Request.Label -cne $record.Label) { throw '方案名与编号不匹配，请重新选择。' }
    $dir=Get-CenterPath 'network-profiles' $token
    $file=[IO.Path]::Combine($dir,'profile.dat')
    [IO.File]::Delete($file)
    if ([IO.Directory]::GetFileSystemEntries($dir).Length -eq 0) { [IO.Directory]::Delete($dir,$false) }
    @{Info='已删除所选本地方案。网卡配置不变。'}
}
function Get-StackLabel([string]$Key) {
    $names=@{Metric='接口跃点';Mtu='MTU';Dns='DNS 服务器';Forward='接口转发';Host='主机模型'}
    if ($Key -cmatch '^(Metric|Mtu|Dns|Forward|Host)([46])$') { return 'IPv'+$Matches[2]+' · '+$names[$Matches[1]] }
    $Key
}
function Get-StackText([string]$Key,[string]$Value) {
    $words=@{auto='自动';default='系统默认';weak='弱主机';strong='强主机';send='只允许弱发送';receive='只允许弱接收';Enabled='开启';Disabled='关闭';ControlledByDHCP='由 DHCP 控制'}
    if ($words[$Value]) { return $words[$Value] }
    if ($Key.StartsWith('Mtu')) { return $Value+' 字节' }
    $Value
}
function Format-ChangeMap($Map) {
    $labels=@{Mode4='IPv4';Mode6='IPv6';Ip4='IPv4 地址';Ip6='IPv6 地址';Gw4='IPv4 网关';Gw6='IPv6 网关';Dns4='IPv4 DNS';Dns6='IPv6 DNS'
        Binding6='IPv6 绑定';Layer='代理范围';EnvName='变量名称';EnvType='注册表类型';EnvValue='值';Bypass='绕过';Server='服务器';Pac='PAC 地址';UsePac='PAC 脚本';Direct='允许直连';Manual='手动代理';AutoDetect='自动检测'
        Dot='DoT 全局设置';Resolver='解析服务器';Template='HTTPS 模板';Upgrade='自动升级到 DoH';Fallback='允许回退到明文 DNS';Reference='实例指纹';Instance='设备实例';Dest='目标网络';Hop='下一跳';Lifetime='保存方式';Cost='跃点';Property='属性';Value='数值';Partner='接收网卡';Sharing='网络共享'
        Rule='规则';Listen='监听地址';Port='本地端口';Remote='目标地址';Other='目标端口';Domain='域名';Servers='DNS';Control='项目';Network='所在网络';NetworkId='网络标识';Transport='协议'}
    $words=@{auto='自动获取';keep='保持现状';dhcp='DHCP 租约';static='手动';active='仅当前';persistent='永久';absent='无此条目';set='启用规则';on='启用';off='禁用'
        Power='设备状态';Restart='重启网卡';Renew='续租';Rename='网卡名称';Category='网络类型';Private='专用';Public='公用'
        weak='弱主机';strong='强主机';send='弱发送';receive='弱接收';Enabled='开启';Disabled='关闭'}
    $lines=foreach($key in $Map.Keys) {
        $label=if($labels[$key]){$labels[$key]}else{$key}
        $text=[string]$Map[$key]
        if (!$text) { $text='无' }
        elseif ($key -eq 'Property') {
            $text=Get-StackLabel $text
            if($text -eq $Map.Property -and (Get-InterfaceOptionNames).Contains($text)){$text=(Get-InterfaceOptionNames)[$text]}
        }
        elseif ($key -eq 'Value' -and $Map.Property -and $Map.Property -ne 'Suffix' -and (Get-InterfaceOptionNames).Contains($Map.Property)) { $text=Get-StackText $Map.Property $text }
        elseif ($key -eq 'Value' -and $Map.Property -cmatch '^(Metric|Mtu|Dns|Forward|Host)[46]$') { $text=Get-StackText $Map.Property $text }
        elseif ($key -eq 'Mode6' -and $text -eq 'auto') { $text='无手动地址和网关' }
        elseif ($words[$text] -and $key -notin 'Property','Network' -and !($key -eq 'Value' -and ($Map.Control -eq 'Rename' -or $Map.Property -and $Map.Property -notmatch '^(Metric|Mtu|Host|Forward|Dns)[46]$'))) { $text=$words[$text] }
        '  '+$label+'    '+$text
    }
    $lines -join [Environment]::NewLine
}
function Get-ChangeAction($Kind,$F,$Before) {
    # Informational names only. Execution uses typed parameters, never this display text.
    switch ($Kind) {
        'DohTemplate' { if($F.Rule -eq 'absent'){'Remove-DnsClientDohServerAddress'}elseif($Before.Rule -eq 'absent'){'Add-DnsClientDohServerAddress'}else{'Set-DnsClientDohServerAddress'} }
        'Dot' { 'netsh dnsclient set global dot' }
        'Proxy' { switch($F.Layer){'Lan'{'WinINet · 当前用户的局域网设置'} 'Http'{'WinHTTP · 系统默认静态代理'} default{'Windows 环境变量 · '+$F.Layer+' · '+$F.EnvName}} }
        'Binding' { 'Set-NetAdapterBinding · ms_tcpip6' }
        'Doh' { 'Set-DnsClientDohServerAddress · 仅调整现有模板策略' }
        'OldDevice' { 'PnPUtil /remove-device · 仅此实例' }
        'Address' {
            $actions=@(foreach($fnum in 4,6) {
                if ($F.Contains("Mode$fnum")) {
                    if ($fnum -eq 4 -and $F.Mode4 -ne $Before.Mode4) { 'Set-NetIPInterface -Dhcp' }
                    foreach($k in 'Ip','Gw') {
                        $key=$k+$fnum
                        $what=if($k -eq 'Ip'){'NetIPAddress'}else{'NetRoute'}
                        $old=@(Split-AddressList $Before.$key); $new=@(Split-AddressList $F.$key)
                        if (@($old|Where-Object { $_ -notin $new }).Count) { "Remove-$what IPv$fnum" }
                        if (@($new|Where-Object { $_ -notin $old }).Count) { "New-$what IPv$fnum" }
                    }
                }
                if ($F.Contains("Dns$fnum") -and $F."Dns$fnum" -ne $Before."Dns$fnum") { "Set-DnsClientServerAddress IPv$fnum" }
            })
            $actions -join ' / '
        }
        'Recovery' { ((Get-ChangeAction 'Address' $F $Before)+' / '+(Get-ChangeAction 'Routes' $F $Before)).TrimStart(' ','/') }
        'Routes' { '逐项核验，按清单调用 New / Set / Remove-NetRoute，先添加再删除。' }
        'Route' {
            if ($F.Lifetime -eq 'absent') { 'Remove-NetRoute' }
            elseif ($Before.Lifetime -eq 'absent') { 'New-NetRoute' }
            elseif ($Before.Lifetime -eq $F.Lifetime) { 'Set-NetRoute -RouteMetric' }
            else { 'Remove-NetRoute / New-NetRoute · 切换保存方式，按需更新跃点' }
        }
        'Device' {
            switch ($F.Control) {
                'Power' { if($F.Value -eq 'on'){'Enable-NetAdapter'}else{'Disable-NetAdapter'} }
                'Rename' {'Rename-NetAdapter'}
                'Restart' {'Restart-NetAdapter'}
                'Renew' {'Win32_NetworkAdapterConfiguration.RenewDHCPLease'}
                'Category' {'Set-NetConnectionProfile'}
            }
        }
        'Stack' { if($F.Property.StartsWith('Dns')){'Set-DnsClientServerAddress'}else{'Set-NetIPInterface'} }
        'AdapterOptions' { 'Set-DnsClient / Set-NetIPInterface / Set-NetAdapterPowerManagement · 单项核对' }
        'Wifi' { if($F.Property -eq 'Order'){'Windows WLAN · WlanSetProfilePosition'}else{'Windows WLAN · profileparameter · ConnectionMode'} }
        'Driver' { 'Set-NetAdapterAdvancedProperty · NoRestart' }
        'Port' {
            $action=if ($F.Rule -eq 'absent') { 'delete '+(Get-PortDirection $Before) }
            elseif ($Before.Rule -eq 'absent') { 'add '+(Get-PortDirection $F) }
            elseif ((Get-PortDirection $Before) -eq (Get-PortDirection $F)) { 'set '+(Get-PortDirection $F) }
            else { 'delete '+(Get-PortDirection $Before)+' / add '+(Get-PortDirection $F) }
            'netsh interface portproxy '+$action+' · TCP'
        }
        'Domain' {
            if ($F.Rule -eq 'absent') { 'Remove-DnsClientNrptRule' }
            elseif ($Before.Rule -eq 'absent') { 'Add-DnsClientNrptRule' }
            else { 'Set-DnsClientNrptRule' }
        }
        'Sharing' { 'HNetCfg.HNetShare · Internet Connection Sharing' }
        'Firewall' {
            if ($F.Rule -eq 'absent') { 'Remove-NetFirewallRule · 仅此规则' }
            else { 'New-NetFirewallRule · Inbound · Private · LocalSubnet' }
        }
    }
}

function Resolve-CenterPlan($Request,[switch]$AllowSame,$BundleViews=$null,[switch]$CompareOnly) {
    $view=$null
    $kind=[string]$Request.Kind; $id=[string]$Request.Id
    $restore=$Request.Kind -ceq 'History';$follow=$null
    if ($restore) {
        $source=Read-CenterRecord 'config-changes' $Request.Token
        if (!$source.Reversible) { throw '重启、续租和移除旧实例没有可还原的设置。' }
        $selection=Get-RestoreSelection $source $Request
        $kind=$selection.Kind; $id=$source.Id
        $fields=$selection.Before
    } else { $fields=Convert-FieldMap $Request.Fields }
    if ($kind -eq 'Address' -and !$restore -and $Request.Token) {
        $profile=Read-CenterRecord 'network-profiles' $Request.Token
        if ($profile.Binding -and $profile.Binding -cne $id) {throw '方案已绑定另一张网卡。'}
        if ($Request.Revision -and (Get-CenterDigest $profile) -cne $Request.Revision) {throw '方案已经更新，请重新载入。'}
    }
    if ($kind -eq 'Follow') {
        $kind='Routes'
        $trackingCard=Get-CenterDevice $id
        $fields=Get-TrackingTargets $trackingCard $Request
        $original=Read-TrackingRecord $trackingCard $Request
        $follow=[ordered]@{Token=$original.Token;From=$original.Route;To=$fields.R00;Revision=$Request.Revision}
    }
    $title=Get-CenterLabel $kind
    $target=Convert-CenterTarget $kind $fields -Original:$restore
    $card=$null; $partner=$null; $companion=$null; $partnerRestore=$null
    $label='本机全部网络'
    $includeOff=$kind -eq 'Device' -and $target.Control -eq 'Power'
    if ($kind -notin 'Port','Domain','OldDevice','Doh','Proxy','Dot','DohTemplate') {
        if ($null -ne $BundleViews -and !$restore) {
            if (!$BundleViews.ContainsKey($id)) {
                $BundleViews[$id]=@{Card=(Get-CenterDevice $id);MergeFamilies=$true}
            }
            $view=$BundleViews[$id]
            $card=$view.Card
        } else { $card=Get-CenterDevice $id -IncludeOff:$includeOff }
        if ($restore) {
            if ($source.Model -cne [string]$card.InterfaceDescription) { throw '原网卡型号已改变，不能套用该备份。' }
        } elseif ($card.Name -cne $Request.Name -or [string]$card.InterfaceDescription -cne $Request.Model -or
            ($Request.Index -and [int]$Request.Index -ne [int]$card.ifIndex)) { throw '设备身份已改变，未执行。请刷新设备。' }
        $label=$card.Name+' · 接口 '+$card.ifIndex+' · '+$card.InterfaceDescription
    } else { $id='' }
    $partialUndo=$restore -and !$selection.Original -and $kind -in 'Address','Routes','Recovery'
    if($partialUndo){$before=Read-UndoFields $card $target}
    elseif ($view -and $kind -eq 'Route') { $before=Get-RouteState $card $target $view }
    elseif ($view -and $kind -eq 'Routes') { $before=Read-RouteBatch $card $target $view }
    elseif ($view -and $kind -eq 'Address') { $before=Read-AddressPlan $card $target -View $view }
    elseif ($view -and $kind -eq 'Stack') { $before=Read-StackPlan $card $target $view }
    else{$before=Read-CenterState $kind $card $target}
    if($kind -eq 'Proxy' -and !$restore -and $Request.Revision -and (Get-CenterDigest $before) -cne $Request.Revision){throw '原代理设置已变更，请重新读取后再修改。'}
    if($kind -eq 'DohTemplate' -and !$restore){
        if($fields.Intent -ceq 'add' -and $before.Rule -ne 'absent'){throw '该服务器已有模板，请刷新后明确选择修改。'}
        if($fields.Intent -in 'edit','delete' -and ($before.Rule -ne 'set' -or $fields.Original -cne $before.Template)){throw '原模板已变化，请刷新后选择。'}
    }
    $skipped=''
    if ($partialUndo) {
        $valid=Select-UnconflictedParts $before $selection.After $target
        if(!$valid.Keys.Count -and $Request.GroupUndo -and !$valid.Conflicts.Count -and (Test-Maps $before $target)){
            $valid.Keys=@(Get-ChangeUnits $target $target -All)
        }
        if ($valid.Conflicts.Count){ $skipped='保留已由其他程序更改或未能核实的项目 · '+($valid.Conflicts -join '、') }
        if (!$valid.Keys.Count){throw ('没有可安全撤销的项目。当前值已还原或存在冲突。'+$skipped)}
        $part=Select-ChangeUnits $before $target $valid.Keys -Reindex
        $kind=$part.Kind;$before=$part.Before;$target=$part.After
    }
    $risk=if ($kind -in 'Address','Recovery' -and $Request.InspectAddress) { Get-AddressRisk $card $target $before }else{''}
    $dhcp6=if ($kind -in 'Address','Recovery' -and $target.Mode6) { Get-Dhcp6State $card } else { '' }
    if ($kind -eq 'OldDevice') { $label='仅移除 '+$before.Value }
    $reversible=$kind -ne 'OldDevice' -and !($kind -eq 'Device' -and $target.Control -in 'Restart','Renew')
    if ($kind -eq 'Device' -and $target.Control -eq 'Category') {
        if ($restore -and ($fields.Network -cne $before.Network -or !$fields.NetworkId -or $fields.NetworkId -cne $before.NetworkId)) { throw '当前连接的网络与备份不同。' }
        $target['Network']=$before.Network;$target['NetworkId']=$before.NetworkId
    }
    if ($restore -and !$selection.Original -and $kind -notin 'Address','Routes','Recovery' -and
        !(Test-Maps $before $selection.After) -and !(Test-Maps $before $target)) {
        throw '原操作之后配置已发生变化，已停止撤销。需要覆盖现状时请另行预览原值。'
    }
    $unchanged=$reversible -and (Test-Maps $before $target)
    if ($unchanged -and !$AllowSame) { throw '当前配置已经符合目标，无需写入。' }
    if ($reversible) { [void](Convert-CenterTarget $kind $before -Original) }
    if ($kind -eq 'Sharing') {
        $partner=Get-CenterDevice $target.Partner
        $label=$card.Name+'  →  '+$partner.Name
        $companion=Read-AddressPlan $partner @{Mode4='auto';Dns4='auto'}
        if ($restore) {
            if ($source.PartnerModel -cne [string]$partner.InterfaceDescription) { throw '接收网卡与备份不匹配。' }
            # ICS itself may reassign the entire receiving interface. Never toggle it over a conflicting edit.
            if (!$selection.Original) {
                if (!$source.PartnerObserved -or !$source.PartnerStamp) { throw '旧备份缺少共享接收端的写后快照。已保留当前配置。如需覆盖，请明确选择恢复记录原值并重新核对。' }
                $observed=Convert-AddressPlan (Convert-FieldMap $source.PartnerObserved)
                if (!(Test-Maps $observed $companion) -or $source.PartnerStamp -cne (Get-SharedAddressStamp $partner)) {
                    throw '接收端的地址、网关或 DNS 已发生变化。共享切换可能重置整张接收网卡，已保留现状并停止撤销。'
                }
            }
            if ($source.PartnerBefore -and $target.Sharing -eq 'off') {
                $partnerRestore=Convert-AddressPlan (Convert-FieldMap $source.PartnerBefore)
            }
        }
    }
    if (!$view) { Assert-CenterDevice $card -IncludeOff:$includeOff }
    if ($partner) { Assert-CenterDevice $partner }
    if($restore -and $source.Follow -and $kind -eq 'Routes' -and $target.Count -eq 2) {
        try {
            $binding=Read-CenterRecord 'route-plans' $source.Follow.Token
            if($binding.Id -ceq $id -and $binding.Route -ceq $source.Follow.To -and $source.Follow.From -cin $target.Values){
                $follow=[ordered]@{Token=$binding.Token;From=$binding.Route;To=$source.Follow.From;Revision=(Get-CenterDigest $binding)}
            }
        }catch{$skipped+=' 旧跟随记录已不可用，请重新关联。'}
    }
    # Recognition returns no executable plan, display strings or approval stamp.
    if($CompareOnly){return [bool]$unchanged}
    $driverRevision=if($kind -eq 'Driver'){Get-DriverRevision $card}else{''}
    if($kind -eq 'Driver' -and (Test-ReadOnlyDriverProperty $target.Property)){throw 'RSS 队列及处理器分配参数仅供查看。'}
    if($kind -eq 'Driver' -and !$restore -and (Test-OffloadProperty $target.Property)){
        $state=Get-OffloadView $card
        $matches=@($state.Items|Where-Object {$_.Values.Property -ceq $target.Property -and $_.Values.Value -ceq $before.Value})
        if($state.Fields.DriverRevision -cne $driverRevision -or $matches.Count -ne 1 -or $matches[0].Options -cnotcontains $target.Value){
            throw '系统与驱动的卸载参数不一致，或当前值无法可靠恢复。请更新状态后重试。'
        }
    }
    if($kind -eq 'Driver' -and !$restore -and $fields.DriverRevision -and $fields.DriverRevision -cne $driverRevision){throw '驱动已更新，必须重新读取属性。'}
    if($kind -eq 'Driver' -and $restore -and $source.DriverRevision -and $source.DriverRevision -cne $driverRevision){throw '备份后已更换驱动，不能直接恢复旧值。'}
    $stamp=Get-CenterDigest ([ordered]@{Kind=$kind;DriverRevision=$driverRevision;Id=$id;Follow=$follow;Device=(Get-CenterIdentity $card);Other=(Get-CenterIdentity $partner)
        Preflight=$risk;PreserveDhcp6=$dhcp6;Before=(Convert-FieldMap $before);After=(Convert-FieldMap $target);PartnerBefore=$companion;PartnerAfter=$partnerRestore;Source=[string]$Request.Token;Restore=[string]$Request.RestoreMode;Selection=[string]$Request.Selection;Timeout=(Get-DecisionSeconds $Request);Check=[string]$Request.CheckTarget})
    $summary="范围    $label"+[Environment]::NewLine+[Environment]::NewLine+"当前配置"+[Environment]::NewLine+(Format-ChangeMap $before)+[Environment]::NewLine+[Environment]::NewLine+"本次目标"+[Environment]::NewLine+(Format-ChangeMap $target)
    if ($kind -eq 'Recovery') { $summary=Format-RecoveryPlan $label $before $target }
    if ($kind -eq 'Routes') { $summary=Format-RouteChanges $label $before $target }
    if ($kind -eq 'Address') { $summary=(Get-ValueChanges $before $target)+[Environment]::NewLine+[Environment]::NewLine+$summary }
    if ($companion) { $summary+=[Environment]::NewLine+[Environment]::NewLine+'接收端 IPv4 原值'+[Environment]::NewLine+(Format-ChangeMap $companion) }
    if ($partnerRestore) { $summary+=[Environment]::NewLine+'同时恢复接收端 IPv4'+[Environment]::NewLine+(Format-ChangeMap $partnerRestore) }
    $danger=switch ($kind) {
        'OldDevice' { '移除选中的未连接设备实例，不能用备份撤销。不会删除驱动包。' }
        'Sharing' { 'Windows 可能重配接收网卡的 IPv4、DHCP 和网络共享服务，其他共享配对受保护。' }
        'Firewall' { '仅限所选网卡的专用网络。启用后同子网设备可以访问此入站端口。' }
        'Port' { '影响本机 TCP 监听。0.0.0.0 和 :: 可能向多个网络开放服务。不会代改防火墙。' }
        'DohTemplate' { '此项影响使用该 DNS 地址的所有接口。请核实模板所属机构、域名和回退策略。' }
        'Dot' { '调整 Windows 全局 DNS over TLS 策略，不改变服务器地址，不代表所有应用已使用加密解析。' }
        'Proxy' { '修改对应范围的代理会影响使用它的应用。环境变量一般仅对新启动的进程生效。' }
        'Binding' { '切换 IPv6 绑定可能重启接口并短时断网。不要在依赖此连接的远程会话中操作。' }
        'Doh' { '此策略影响本机所有使用该 DNS 地址的接口。禁止回退时，如果服务器不可达，解析可能中断。不会替换网卡的 DNS 地址。' }
        'Domain' { '按域更改本机名称解析，可能影响 VPN 和内网资源。' }
        'Address' { '替换所选协议的手动地址和网关。IPv6 保留路由器通告地址。切换至自动后由系统重新获取租约。' }
        'Recovery' { '同时处理所选地址、DNS 和列出的手动路由。保留清单以外的非默认路由。请在确认前核对出口。' }
        'Routes' { '只改清单中有差异的手动路由。默认路由会影响整机出口，未确认将尝试逐项恢复。' }
        'Route' { '修改下一跳请先添加新路由再删除旧路由。默认路由或较低跃点可能改变整机出口。' }
        'Driver' {
            if(Test-VlanProperty $target.Property){'VLAN ID 必须匹配交换机配置。生效后可能断开本机、VPN 或远程连接。写入驱动设置，不自动重启设备。'}
            else{'写入驱动设置，不自动重启设备。需要时请单独重启网卡。'}
        }
        'Wifi' { '修改 Windows 选择无线网络时使用的偏好。不会替你连接、断开或授权应用自动化。' }
        'AdapterOptions' { '会改变所选接口的 DNS 注册、邻居发现或电源管理。部分设置在设备重启后生效。' }
        'Stack' { '可能改变出口、路由或可达性。原来继承的选项按当前有效值恢复，可能变为显式值。' }
        'Device' {
            if ($target.Control -eq 'Category') { '切换到专用网络可能放宽系统的共享和发现规则。' }
            elseif ($target.Control -eq 'Renew') { '只续租 DHCP 租约，不先释放。服务器可能分配新地址，原租约不能回放。' }
            else { '网卡可能暂时断开。通过远程连接操作时请确保有备用路径。' }
        }
    }
    if ($restore) {
        $title='撤销 · '+(Get-CenterLabel $kind)
        if($follow){$summary+='  同时恢复跟随记录。'}
        if($selection.Original){$title='恢复记录原值 · '+(Get-CenterLabel $kind);$danger='将覆盖记录范围内后续修改和当时跳过的项目。'+$danger}
        if($source.Outcome -ne '已核实'){$danger='此记录未完整核实，请先检查系统现状。'+$danger}
        if($skipped){$summary=$skipped+[Environment]::NewLine+$summary;$danger=$skipped+'。'+$danger}
    }
    if ($risk) { $danger+=' '+$risk }
    if(Test-TunnelCard $card){$danger='隧道候选网卡。临时路由可能由 VPN 或代理管理，修改可能断开连接。'+$danger}
    if($kind -in 'Route','Routes','Recovery','Address','Stack','Device','Binding'){
        $exitWarning=Get-ExitWarning $card $kind $target
        if($exitWarning){$danger=$exitWarning+' '+$danger}
    }
    [pscustomobject]@{Title=$title;DriverRevision=$driverRevision;Kind=$kind;Id=$id;Unchanged=$unchanged;Card=$card;Label=$label;Follow=$follow;Partner=$partner;PartnerBefore=$companion;PartnerAfter=$partnerRestore;Journal=@{};PartnerStamp=''
        Dhcp6=$dhcp6;Before=$before;After=$target;Stamp=$stamp;Summary=$summary;Caution=$danger;Command=(Get-ChangeAction $kind $target $before);Reversible=$reversible}
}
function Get-VerificationCard($Plan,$Expected) {
    if (!$Plan.Card) { return }
    $power=$Plan.Kind -eq 'Device' -and $Expected.Control -eq 'Power'
    $card=Get-CenterDevice $Plan.Id -IncludeOff:$power
    if ($Plan.Kind -eq 'Driver' -and $Plan.DriverRevision -and (Get-DriverRevision $card) -cne $Plan.DriverRevision) { throw '网卡驱动在操作中已发生变化，需要人工复查。' }
    $name=if ($Plan.Kind -eq 'Device' -and $Expected.Control -eq 'Rename') { $Expected.Value } else { $Plan.Card.Name }
    if ($card.InterfaceDescription -cne $Plan.Card.InterfaceDescription -or $card.Name -cne $name -or
        (!$power -and $Plan.After.Control -ne 'Restart' -and [int]$card.ifIndex -ne [int]$Plan.Card.ifIndex)) { throw '操作中设备身份发生变化。' }
    $card
}
function Assert-ChangeResult($Plan,$Expected) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $limit=if ($Plan.Kind -in 'Device','Sharing','Address','Recovery') {9000}else{2800}
    do {
        try {
            if ($Plan.Kind -eq 'OldDevice') {
                $present=if ('NetworkPnp' -as [type]) { [NetworkPnp]::Contains([string]$Plan.Before.Instance) }
                else { @(Get-NetworkNodes | Where-Object { $_.InstanceId -eq $Plan.Before.Instance }).Count -gt 0 }
                if ($present) { throw '旧网卡实例仍然存在，未确认移除。' }
                return
            }
            $card=Get-VerificationCard $Plan $Expected
            $result=Read-CenterState $Plan.Kind $card $Expected -VerifyStored
            if ($Plan.Dhcp6 -and (Get-Dhcp6State $card) -cne $Plan.Dhcp6) { throw 'DHCPv6 与原始快照不同。' }
            if (!$Plan.Reversible) {
                if ($Plan.After.Control -eq 'Renew') {
                    $leases=@(Get-FamilyRows $card 4 'ip' 'ActiveStore' | Where-Object { $_.PrefixOrigin -eq 'Dhcp' -and $_.AddressState -eq 'Preferred' })
                    if (!$leases.Count) { throw '未能核实已取得的 DHCP 地址。' }
                }
                return
            }
            if (!(Test-Maps $Expected $result)) { throw ('读回结果与目标不符 · '+(Get-DifferenceNames $Expected $result)) }
            if ($Plan.Partner) {
                Assert-CenterDevice $Plan.Partner
                if ($Plan.PartnerStamp -and $Plan.PartnerStamp -cne (Get-SharedAddressStamp $Plan.Partner)) {
                    throw '共享接收端的 IPv4 或 DNS 已发生变化，不能核实保留结果。'
                }
            }
            return
        } catch {
            if ($timer.ElapsedMilliseconds -ge $limit) { throw }
            Start-Sleep -Milliseconds 280
        }
    } while ($true)
}
function Test-PartialStack($Card,$Plan) {
    # Some providers update ActiveStore and PersistentStore separately. A
    # mismatch is recoverable only while applying, and only if the two stores
    # contain exactly the two values the user reviewed, in either order.
    $key=$Plan.Before.Property
    if ($key -in 'Metric4','Forward4') {
        $stores=Get-AdapterStores $Card (Join-Path $env:WINDIR 'System32\netsh.exe')
        if (!$stores.Saved) { return $false }
        $values=@(foreach ($item in $stores.Active,$stores.Saved) {
            if ($key -eq 'Forward4') { [string]$item.Forwarding }
            elseif ($item.AutomaticMetric -eq 'Enabled') { 'auto' }
            elseif ($item.AutomaticMetric -eq 'Disabled' -and $null -ne $item.InterfaceMetric) { [string]$item.InterfaceMetric }
            else { '' }
        })
    } elseif ($key -in 'Metric6','Forward6','Mtu4','Mtu6') {
        $data=(Read-ProtocolOption $Card $key).Data
        $values=@([string]$data.Current,[string]$data.Stored)
    } elseif ($key -in 'Host4','Host6') {
        $family=[int][string]$key[-1]
        $active=Get-FamilyInterface $Card $family
        $saved=@(Get-ProtocolRows $Card "IPv$family" PersistentStore)
        if ($saved.Count -ne 1) { return $false }
        $values=@(foreach($row in $active,$saved[0]) { Get-HostMode $row })
    } else { return $false }
    return ($values.Count -eq 2 -and $values -ccontains $Plan.Before.Value -and $values -ccontains $Plan.After.Value)
}
function Restore-CenterPlan($Plan,[switch]$Verified) {
    # A writer that stopped at its last precondition owns no state, even
    # when a different program applied exactly the same value.
    if($null -ne $Plan.Journal -and !$Plan.Journal.Count){return}
    $card=$Plan.Card
    if ($card) {
        $power=$Plan.Kind -eq 'Device' -and $Plan.After.Control -eq 'Power'
        $card=Get-CenterDevice $Plan.Id -IncludeOff:$power
        if ($card.InterfaceDescription -cne $Plan.Card.InterfaceDescription -or
            (!$power -and [int]$card.ifIndex -ne [int]$Plan.Card.ifIndex) -or
            ($card.Name -cne $Plan.Card.Name -and !($Plan.Kind -eq 'Device' -and $Plan.After.Control -eq 'Rename' -and $card.Name -ceq $Plan.After.Value))) {
            throw '网卡已改变，自动还原不能确认目标。'
        }
    }
    if ($Plan.Partner) {
        Assert-CenterDevice $Plan.Partner
        if ($Verified -and $Plan.PartnerStamp -and $Plan.PartnerStamp -cne (Get-SharedAddressStamp $Plan.Partner)) {
            throw '共享接收端的 IPv4 或 DNS 已由其他程序改变，已停止自动覆盖。'
        }
        $Plan.PartnerStamp=''
    }
    if($Plan.Kind -in 'Address','Recovery','Routes' -and $null -ne $Plan.Journal){
        if(Restore-IndependentParts $Plan $card -Verified:$Verified){return}
    }
    # A partly written address set or route can span both policy stores and may
    # not pass normal consistency checks. Their writers validate each row in scope.
    if ($Verified -or $Plan.Kind -notin 'Address','Route','Routes','Recovery') {
        $partial=$false
        try {
            if ($Plan.Kind -eq 'Address') { $live=Read-AddressPlan $card $Plan.After $Plan }
            elseif ($Plan.Kind -eq 'Recovery') { $live=Read-RecoveryPlan $card $Plan.After $Plan }
            else { $live=Read-CenterState $Plan.Kind $card $Plan.After }
        }
        catch {
            if ($Verified -or $Plan.Kind -ne 'Stack' -or !(Test-PartialStack $card $Plan)) { throw }
            $partial=$true
        }
        if (!$partial -and (Test-Maps $Plan.Before $live)) {
            if (!$Plan.PartnerBefore) {
                if ($Plan.Dhcp6 -and (Get-Dhcp6State $card) -cne $Plan.Dhcp6) { throw 'DHCPv6 已被其他程序改变，请核对。' }
                return
            }
        } elseif (!$partial -and !(Test-Maps $Plan.After $live)) {
            # Changing between TCP address families requires delete then add.
            if ($Verified -or $Plan.Kind -ne 'Port' -or $live.Rule -ne 'absent') { throw ('检测到第三方更改，已停止自动覆盖 · '+(Get-DifferenceNames $Plan.After $live)) }
        }
    }
    if ($Plan.Dhcp6 -and $Verified -and (Get-Dhcp6State $card) -cne $Plan.Dhcp6) { throw 'DHCPv6 已被其他程序改变，已停止自动覆盖。' }
    try { [void](Write-CenterState $Plan.Kind $card $Plan.Before $Plan.After -Recover -Journal $Plan.Journal) }
    finally { if ($Plan.Dhcp6) { Restore-Dhcp6State $card $Plan.Dhcp6 } }
    if ($Plan.PartnerBefore) {
        if ($Plan.Before.Sharing -eq 'off') {
            Set-AddressPlan $Plan.Partner $Plan.PartnerBefore
            Assert-AddressReady $Plan.Partner $Plan.PartnerBefore
        }
        # While ICS owns the subnet do not override its choice. Only report a full rollback on an exact match.
        $received=Read-AddressPlan $Plan.Partner $Plan.PartnerBefore
        if (!(Test-Maps $Plan.PartnerBefore $received)) { throw ('共享配对已恢复，但接收端 IPv4 或 DNS 不一致。请核对接收端快照。差异 · '+(Get-DifferenceNames $Plan.PartnerBefore $received)) }
    }
    Assert-ChangeResult $Plan $Plan.Before
}
function Get-LinkHint($Plan) {
    '配置已读回。正在对比 DNS、网关和系统出口，保留前请核实业务连接。'
}
function Wait-CenterDecision([string]$Hint,[int]$Seconds=30) {
    # The write worker owns the deadline and the original state. A closed UI,
    # broken pipe, an unknown response or a timeout cannot confirm a change.
    try {
        $signal=ConvertTo-Json -Compress -InputObject @{Hint=$Hint;Seconds=$Seconds}
        [Console]::Out.WriteLine('@WAIT '+$signal)
        [Console]::Out.Flush()
        $reader=[IO.StreamReader]::new([Console]::OpenStandardInput(),[Text.Encoding]::ASCII)
        try {
            $pending=$reader.ReadLineAsync()
            if (!$pending.Wait(1000*$Seconds)) { return $false }
            return ($pending.Result -ceq 'KEEP')
        } finally {
            # A blocked anonymous pipe must never hold up the rollback on timeout.
            if ($null -ne $pending -and $pending.IsCompleted) { $reader.Dispose() }
        }
    } catch { return $false }
}
function New-ChangeBackup($Plan,[string]$Group='',[int]$GroupCount=0) {
    $dir=New-RepairDirectory $toolDirectory 'config-changes'
    $token=[IO.Path]::GetFileName($dir)
    $file=Join-Path $dir 'before.dat'
    $record=[ordered]@{Version=2;Token=$token;Branch='config-changes';Time=(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
        Id=$plan.Id;Kind=$plan.Kind;DriverRevision=$plan.DriverRevision;Label=$plan.Label;Model=[string]$plan.Card.InterfaceDescription;Reversible=$plan.Reversible
        PartnerModel=[string]$plan.Partner.InterfaceDescription;PartnerBefore=$plan.PartnerBefore
        Dhcp6=$plan.Dhcp6;Follow=$plan.Follow;Before=$plan.Before;After=$plan.After;Summary=$plan.Summary;Stamp=$plan.Stamp}
    if($Plan.RuleInfo){
        $record['RuleKey']=$Plan.RuleInfo.Key
        $record['RuleRun']=$Plan.RuleInfo.Run
        $record['FirstApproval']=[bool]$Plan.RuleInfo.First
        $record['SourceProfile']=$Plan.RuleInfo.Profile
        $record['SourceRevision']=$Plan.RuleInfo.Revision
        $record['RuleStamp']=$Plan.RuleInfo.Stamp
        $record['RuleMembers']=$Plan.RuleInfo.Members
    }
    if($Group){
        $record['Group']=$Group -replace ' / [0-9]+$',''
        $record['Step']=[int]($Group -split ' / ')[-1]
        $record['GroupCount']=$GroupCount
        $heading=$record.Group.Substring(0,11)+' / '+$record.Step
        $record.Label=$heading+' · '+$record.Label
        $record.Summary=$heading+[Environment]::NewLine+$record.Summary
    }
    Protect-CenterRecord $file $record
    $receipt=[ordered]@{Token=$token;Hash=(Get-RepairDigest $file);Outcome='写入前停止';Reason='';Attempted=@()}
    [pscustomobject]@{Dir=$dir;Token=$token;File=$file;Record=$record;Receipt=$receipt;Plan=$Plan;Attempted=$false;Verified=$false}
}
function Complete-ChangeBackup($Backup) {
    $plan=$Backup.Plan;$record=$Backup.Record;$receipt=$Backup.Receipt;$dir=$Backup.Dir;$token=$Backup.Token
    $receipt.Attempted=@($plan.Journal.Keys|Sort-Object)
    try { Protect-CenterRecord (Join-Path $dir 'result.dat') $receipt }
    catch { throw "无法写入结果记录，状态为 $($receipt.Outcome)。请检查备份 $token 及当前配置。$($_.Exception.Message)" }
    try { Protect-CenterRecord (Join-Path $dir 'title.dat') (Get-ShortRecord $record $receipt.Outcome) }
    catch { Write-Verbose '简短索引写入失败，将从原始记录读取。' }
}
# Only reload persisted, revision-bound profiles. Worker never accepts user-supplied rule steps.
function Test-RuleNetwork([string]$Text,[switch]$Address) {
    $parts=$Text.Split('/')
    if($Address -and $parts.Length -ne 1 -or !$Address -and $parts.Length -ne 2){return $false}
    $ip=[ipaddress]::Any
    if(![ipaddress]::TryParse($parts[0],[ref]$ip) -or $ip.ToString() -cne $parts[0]){return $false}
    $b=$ip.GetAddressBytes()
    if($b.Length -eq 16){return ($b[0] -band 254) -eq 252 -and $ip.ScopeId -eq 0 -and ($Address -or [int]$parts[1] -ge 7)}
    $bits=if($Address){32}else{[int]$parts[1]}
    return ($b[0] -eq 10 -and $bits -ge 8) -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31 -and $bits -ge 12) -or
        ($b[0] -eq 192 -and $b[1] -eq 168 -and $bits -ge 16)
}
function Assert-RuleProxyPolicy {
    foreach($hive in 'HKCU:','HKLM:'){
        foreach($suffix in 'Internet Settings','Internet Explorer\Control Panel'){
            $path="$hive\SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\$suffix"
            if($suffix -like 'Internet Explorer*'){$path="$hive\SOFTWARE\Policies\Microsoft\$suffix"}
            if(!(Test-Path -LiteralPath $path -ErrorAction Stop)){continue}
            $v=Get-ItemProperty -LiteralPath $path -ErrorAction Stop
            if(($null -ne $v.ProxySettingsPerUser -and $v.ProxySettingsPerUser -eq 0) -or $v.Proxy -or
               $v.AutoConfig -or $v.ConnectionSettings -or $v.ProxyServer -or $v.AutoConfigURL -or $null -ne $v.ProxyEnable){
                throw '代理由系统或组织策略控制，不能自动切换。'
            }
        }
    }
}
function Assert-RuleProxy($F,[switch]$Original) {
    if($F.Layer -cne 'Lan' -or $F.Direct -cne 'on' -or $F.AutoDetect -cne 'off' -or $F.UsePac -cne 'off' -or $F.Pac){
        throw '仅支持当前用户的固定代理。请先手动核对并关闭自动检测和自动脚本。'
    }
    if($Original){return}
    if($F.Manual -cne 'on' -or $F.Server -cnotmatch '\A([0-9.]+):([1-9][0-9]{0,4})\z' -or
       [int]$Matches[2] -gt 65535 -or !(Test-RuleNetwork $Matches[1] -Address) -or !$F.Bypass -or
       $F.Bypass -cnotmatch '\A[0-9A-Za-z.-]+(;[0-9A-Za-z.-]+)*\z'){
        throw '自动执行要求单个内网 IPv4 代理端点和明确的直连域名列表，其他设置请手动操作。'
    }
}
function Get-RuleSteps($Request) {
    if($Request.Kind -cnotin 'RuleApply','RulePlan','RuleReceipt','RuleRollback' -or
       $Request.RuleKey -cnotmatch '\A[A-F0-9]{64}\z' -or !$Request.Id -or !$Request.Index -or !$Request.Name -or !$Request.Model -or
       !$Request.Revision -or $Request.Seconds -ne 60 -or $Request.Steps -or $Request.RecordGood -or $Request.RestoreMode -or $Request.Selection){
        throw '规则类型、目标或确认时限无效。'
    }
    if($Request.RuleSource -ceq 'Profile'){
        $source=Read-CenterRecord 'network-profiles' $Request.Token
        if($source.Binding -cne $Request.Id -or $Request.Revision -cne (Get-CenterDigest $source)){throw '方案关联或修订已变，请重新试算和授权。'}
        $map=Convert-AddressPlan (Convert-FieldMap $source.Fields)
        if(!(Test-Maps $map $Request.Fields)){throw '单卡 DNS 方案值不一致，请重新试算。'}
        $steps=@([pscustomobject]@{Mode='Preview';Kind='Address';Id=$Request.Id;Name=$Request.Name;Model=$Request.Model
            Index=$Request.Index;Fields=$map;InspectAddress=$true})
    }elseif($Request.RuleSource -ceq 'Bundle'){
        $source=Read-CenterRecord 'network-groups' $Request.Token
        if($Request.Revision -cne (Get-CenterDigest $source) -or (Convert-FieldMap $Request.Fields).Count){throw '组合方案修订或内容已变，请重新试算。'}
        $steps=@(Convert-BundleSteps $source)
    }else{throw '自动执行需要绑定已保存的方案。'}
    $order=@('Address','Route','Proxy');$last=-1
    foreach($s in $steps){
        $n=[array]::IndexOf($order,$s.Kind)
        if($n -le $last){throw '自动执行限 DNS、单条内网临时路由、当前用户代理，依此顺序各最多一步。'}
        $last=$n
        if($s.Kind -cne 'Proxy' -and ($s.Id -cne $Request.Id -or $s.Index -cne $Request.Index -or
            $s.Name -cne $Request.Name -or $s.Model -cne $Request.Model)){throw '组合方案关联的网卡或设备已变化。'}
        $f=$s.Fields
        switch($s.Kind){
            'Address' {
                if(!$f.Count -or @($f.Keys|Where-Object {$_ -cnotin 'Dns4','Dns6'}).Count){throw '单卡自动执行只接受 DNS 设置，IP 地址请保留现状。'}
            }
            'Route' {
                if($f.Lifetime -cne 'active' -or !(Test-RuleNetwork $f.Dest) -or !(Test-RuleNetwork $f.Hop -Address)){
                    throw '只接受通过明确内网下一跳的单条非默认内网临时路由。'
                }
            }
            'Proxy' {
                Assert-RuleProxyPolicy
                Assert-RuleProxy $f
                if($Request.CheckTarget -notin $f.Bypass.Split(';') -or !$Request.RuleVia -or $Request.RuleVia -in $f.Bypass.Split(';')){
                    throw '直连业务域名必须在绕过列表内，另填一个明确经过代理的域名。'
                }
            }
        }
    }
    if(!$steps.Length -or ($Request.RuleVia -and $last -ne 2)){throw '业务检查方式与目标步骤不一致。'}
    $steps
}
function Get-RuleConditions($Request,$Plans) {
    $current=@($Plans|ForEach-Object {Convert-FieldMap $_.Before})
    $base=$current
    if($Request.RuleBase){$base=[object[]](ConvertFrom-Json -InputObject $Request.RuleBase -ErrorAction Stop)}
    if($base.Length -ne $Plans.Count){throw '原值清单与方案步骤不一致。'}
    $proxy='';$route='';$hop=''
    for($i=0;$i -lt $Plans.Count;$i++){
        $p=$Plans[$i]
        if(!$p.Unchanged -and !(Test-Maps $p.Before $base[$i])){throw "第 $($i+1) 步的当前配置已超出授权原值，保留外部修改。"}
        if($p.Kind -eq 'Route'){
            if($p.Before.Lifetime -cnotin 'absent','active'){throw '已有持久路由，不能交给自动执行。'}
            $route=$p.After.Dest;$hop=$p.After.Hop
        }
        if($p.Kind -eq 'Proxy'){
            Assert-RuleProxy $p.Before -Original
            $proxy=$p.After.Server
        }
    }
    $origin=if($Request.RuleBase){[string]$Request.RuleBase}else{ConvertTo-Json -InputObject $current -Depth 3 -Compress}
    @{RuleBase=$origin;RuleScope=($Plans.Kind -join '+');RuleProxy=$proxy;RuleRoute=$route;RuleHop=$hop}
}

function Assert-RuleProof($Request,[switch]$Current,[switch]$Latest) {
    $steps=@(Get-RuleSteps $Request)
    $proof=if($Latest){$Request.RuleLatest}else{$Request.RuleProof}
    $anchor=Read-CenterRecord 'config-changes' $proof
    $rollback=$Current -and $Request.Kind -ceq 'RuleRollback'
    $expected=if($rollback){'已回滚'}else{'已核实'}
    $first=if($Current){!$Request.RuleLatest}else{!$Latest}
    $tokens=@($anchor.Members)
    $indices=@()
    if($anchor.Group -cnotmatch '\A组合 [a-f0-9]{32}\z' -or $anchor.RuleRun -cnotmatch '\A[a-f0-9]{32}\z' -or
        $anchor.RuleStamp -cnotmatch '\A[A-F0-9]{64}\z' -or !$tokens.Length -or $tokens.Length -gt $steps.Length -or
        $anchor.GroupCount -ne $tokens.Length -or $tokens[0] -cne $proof){throw '组合回执的清单不完整，请复核。'}
    if($Current -and ($anchor.RuleStamp -cne $Request.Stamp -or $anchor.RuleRun -cne $Request.RuleRun)){
        throw '本次回执与预览或事务不符。'
    }
    $origins=[object[]](ConvertFrom-Json -InputObject $Request.RuleBase -ErrorAction Stop)
    $previous=0
    foreach($token in $tokens){
        $r=if(!$previous){$anchor}else{Read-CenterRecord 'config-changes' $token}
        $i=[int]$r.Step
        if($i -le $previous -or $i -gt $steps.Length){throw '组合回执步骤与方案不一致。'}
        $s=$steps[$i-1]
        if($r.Group -cne $anchor.Group -or $r.GroupCount -ne $tokens.Length -or ($r.Members -join ',') -cne ($tokens -join ',') -or
           $r.Outcome -cne $expected -or !$r.Reversible -or !$r.AttemptedKnown -or !$r.Attempted.Count -or
           $r.RuleKey -cne $Request.RuleKey -or $r.RuleStamp -cne $anchor.RuleStamp -or $r.RuleRun -cne $anchor.RuleRun -or
           $r.Kind -cne $s.Kind -or $r.Id -cne $s.Id -or $r.Model -cne $s.Model -or
           $r.SourceProfile -cne $Request.Token -or $r.SourceRevision -cne $Request.Revision -or
           !(Test-Maps $r.Before $origins[$i-1]) -or !(Test-Maps $r.After $s.Fields)){
            throw '授权所依赖的原始回执与规则不一致，请人工复查。'
        }
        if($r.FirstApproval -isnot [bool] -or $first -ne $r.FirstApproval){throw '首次人工确认与自动保留回执不一致。'}
        $indices+=$i
        $previous=$i
    }
    if(($indices -join ',') -cne $anchor.RuleMembers){throw '已修改步骤与备份清单不一致。'}
    if($Current){
        $now=Resolve-BundlePlan $Request -Rule
        if($rollback){
            if($now.Stamp -cne $anchor.RuleStamp){throw '回滚后与原始预览不一致，请复查。'}
        }elseif($now.Changed.Count){throw '保留后再次读回不一致，请复查。'}
    }
}
function Assert-RuleHistory($Request) {
    if(([bool]$Request.RuleProof) -ne ([bool]$Request.RuleLatest)){throw '缺少规则回执，请重新复核。'}
    if($Request.RuleProof){
        Assert-RuleProof $Request
        if($Request.RuleLatest -cne $Request.RuleProof){Assert-RuleProof $Request -Latest}
    }
}
function Assert-RuleApproval($Request) {
    if($Request.Kind -cne 'RuleApply' -or $Request.RuleRun -cnotmatch '\A[a-f0-9]{32}\z' -or
        !$Request.RuleBase -or !(('RuleAccess' -as [type])) -or ![ValidationPolicy]::RuleExecution){
        throw '自动写入需先完成隔离验收并单独授权。'
    }
    [void](Get-RuleSteps $Request)
    try{
        [RuleAccess]::Verify([string]$Request.RuleKey,[string]$Request.Id,[string]$Request.Token,
            [string]$Request.Revision,[string]$Request.Stamp,[string]$Request.RuleRun,[string]$Request.RuleProof,
            [string]$Request.RuleLatest,[string]$Request.Index,[string]$Request.RuleSource,[string]$Request.RuleBase,
            [string]$Request.CheckTarget,[string]$Request.RuleVia,[string]$Request.Name,[string]$Request.Model)
    }catch{throw $_.Exception.GetBaseException().Message}
}
function Get-RuleOptions {
    $singles=Get-ConfigList 'network-profiles'
    $groups=Get-BundleList
    $notEligible=0
    $items=@(foreach($item in $singles.Items){
        if($item.Meta.Binding -and $item.Values.Count -and !@($item.Values.Keys|Where-Object {$_ -cnotin 'Dns4','Dns6'}).Count){$item}
    })
    foreach($g in $groups.Items){
        $parts=[object[]](ConvertFrom-Json -InputObject $g.Meta.Steps -ErrorAction Stop)
        $kinds=$parts.Kind -join '+'
        $ids=@($parts|Where-Object Id|ForEach-Object Id|Select-Object -Unique)
        if($kinds -cnotin 'Address','Route','Proxy','Address+Route','Address+Proxy','Route+Proxy','Address+Route+Proxy' -or $ids.Count -gt 1){
            $notEligible++;continue
        }
        $g.Meta['Binding']=[string]$ids[0]
        $g.Meta['ProxyStep']=if($parts.Kind -contains 'Proxy'){'yes'}else{'no'}
        [void]$g.Meta.Remove('Steps')
        $g.Title='组合 · '+$g.Title
        $items+=$g
    }
    @{Items=$items;Info="已载入可供试算的方案。$notEligible 个组合因步骤或绑定不合要求未列入。"}
}
function Get-RuleRead($Request){
    $s=Get-ReviewTotals -Verify
    if($s.Review){throw "还有 $($s.Review) 份结果待复核，已暂停自动执行。请查看备份与还原。"}
    if($Request.Kind -ceq 'RuleReview'){return @{Info='记录均已核对。';Status='已核实'}}
    if($Request.Kind -cin 'RuleReceipt','RuleRollback'){
        Assert-RuleProof $Request -Current
        return @{Info='原始回执和当前值均已核对。';Status='已核实';Token=$Request.RuleProof;Stamp=$Request.Stamp}
    }
    Assert-RuleHistory $Request
    $plan=Resolve-BundlePlan $Request -Rule
    $status=if($plan.Changed.Count){'有差异'}else{'已符合'}
    @{Info="需要修改 $($plan.Changed.Count) / $($plan.Plans.Count) 步。";Status=$status;Detail=$plan.Summary
      Stamp=$plan.Stamp;Reversible=$true;Fields=$plan.Conditions;Command='依次核实，整组保留或撤销。'}
}

function Invoke-CenterTransaction($Request) {
    if ($Request.Stamp -cnotmatch '\A[A-F0-9]{64}\z') { throw '缺少配置预览，未执行。' }
    $plan=Resolve-CenterPlan $Request
    if($plan.Kind -in 'Wifi','Driver'){Assert-HardwareApproval $plan.Kind $plan.After $plan.Card}
    if ($plan.Stamp -cne $Request.Stamp) { throw '设备、操作范围或原值已变化，请重新预览。' }
    if($Request.RuleKey){throw '规则只可使用完整方案执行入口。'}
    $initialNote=''
    if($Request.RecordGood -and $plan.Card -and $plan.Kind -in 'Address','Stack','Route','Routes','Recovery') {
        try { [void](Write-DeviceSnapshot $plan.Card Initial) }
        catch { $initialNote=' 初始全卡快照无法另存，已备份本次涉及的原值。' }
    }
    $entry=New-ChangeBackup $plan
    $token=$entry.Token;$file=$entry.File;$receipt=$entry.Receipt
    $attempted=$false; $verified=$false; $rollbackStarted=$false
    try {
        $fresh=Resolve-CenterPlan $Request
        if ($fresh.Stamp -cne $plan.Stamp -or (Get-RepairDigest $file) -cne $receipt.Hash) { throw '备份后目标或原值变化，未写入。' }
        Limit-WriteScope $plan
        Limit-WriteScope $fresh
        $attempted=$true
        if ($fresh.Partner -and !(Test-Maps $fresh.PartnerBefore (Read-AddressPlan $fresh.Partner $fresh.PartnerBefore))) { throw '共享接收端已变化，请重新预览。' }
        [void](Write-CenterState $fresh.Kind $fresh.Card $fresh.After $fresh.Before -Journal $plan.Journal)
        if($plan.Reversible -and !$plan.Journal.Count){throw '写入前目标已变化，请重新预览。'}
        if ($fresh.PartnerAfter) {
            Assert-CenterDevice $fresh.Partner
            Set-AddressPlan $fresh.Partner $fresh.PartnerAfter
            Assert-AddressReady $fresh.Partner $fresh.PartnerAfter
            if (!(Test-Maps $fresh.PartnerAfter (Read-AddressPlan $fresh.Partner $fresh.PartnerAfter))) { throw '共享接收端没有恢复到原配置。' }
        }
        Assert-ChangeResult $plan $plan.After
        if ($plan.Partner) {
            $plan.PartnerStamp=Get-SharedAddressStamp $plan.Partner
            $receipt['PartnerObserved']=Read-AddressPlan $plan.Partner $plan.PartnerBefore
            $receipt['PartnerStamp']=$plan.PartnerStamp
            if ($plan.PartnerStamp -cne (Get-SharedAddressStamp $plan.Partner)) { throw '共享接收端在核对时发生变化，请复查。' }
        }
        $verified=$true
        if ($plan.Reversible -and !(Wait-CenterDecision (Get-LinkHint $plan) (Get-DecisionSeconds $Request))) {
            $rollbackStarted=$true
            Restore-CenterPlan $plan -Verified
            $receipt.Outcome='已回滚'
        } else {
            if ($plan.Reversible) { Assert-ChangeResult $plan $plan.After }
            $receipt.Outcome='已核实'
            if($plan.Follow) {
                try { Update-TrackedRoute $plan }
                catch { $initialNote+=' 路由已生效，跟随记录未更新，请重新关联。'+$_.Exception.Message }
            }
        }
    } catch {
        $reason=$_.Exception.Message
        if($plan.Reversible -and !$plan.Journal.Count){$attempted=$false}
        if ($attempted -and $plan.Reversible -and !$rollbackStarted) {
            try {
                Restore-CenterPlan $plan -Verified:$verified
                $receipt.Outcome='异常已回滚'
            } catch {
                $reason+=' 还原未核实 · '+$_.Exception.Message
                $receipt.Outcome='需手动复查'
            }
        } elseif ($attempted) { $receipt.Outcome='需手动复查' }
        $receipt.Reason=$reason
        throw ($receipt.Outcome+' · '+$reason+'  备份编号 '+$token)
    } finally {
        try {Complete-ChangeBackup $entry}
        catch {
            if($receipt.Outcome -ne '已核实'){throw}
            $receipt.Outcome='配置已生效，结果记录保存失败'
            $initialNote+=' 请勿重复应用，在备份与还原中复核回执。'
        }
    }
    @{Info=($plan.Title+' · '+$receipt.Outcome+'。记录编号 '+$token+$initialNote);Status=$receipt.Outcome;Updated=$true;Token=$token;Detail=$plan.Summary;DeviceId=$plan.Id;ActionKind=$plan.Kind}
}

function Get-OldDeviceList {
    $devices=@(Get-NetworkNodes)
    $live=@($devices|Where-Object Present | ForEach-Object { [string]$_.InstanceId })
    if (!$live.Count) { throw '无法核实在场设备列表。' }
    # Never remove a disabled, present, software-enumerated or root device.
    foreach($d in $devices) {
        if ($d.InstanceId -in $live -or [int]$d.ConfigManagerErrorCode -ne 45 -or
            $d.InstanceId -notmatch '\A(?:USB|PCI)\\[a-z0-9_&.{}#+\\-]+\z' -or !$d.FriendlyName) { continue }
        $d
    }
}
function Get-OldDeviceView {
    $items=@(foreach($row in (Get-OldDeviceList)) {
        $key=Get-CenterDigest ([string]$row.InstanceId)
        New-CenterItem ($row.FriendlyName+'    ·    '+$key.Substring(0,8)) @{Reference=$key} ('未连接的旧实例   '+$row.InstanceId)
    })
    @{Items=$items;Info="核实到 $($items.Count) 个已拔除的 USB / PCI 网卡实例。不会卸载驱动包。"}
}
function Find-OldDevice($F) {
    if ($F.Reference -cnotmatch '\A[A-F0-9]{64}\z') { throw '请选择旧设备。' }
    if ([int](Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name CurrentBuildNumber) -lt 19041) { throw '此 Windows 版本不支持移除旧实例。' }
    $found=@(Get-OldDeviceList | Where-Object { (Get-CenterDigest ([string]$_.InstanceId)) -ceq $F.Reference })
    if ($found.Count -ne 1) { throw '此设备已接入、已清理或不是可确认的旧实例。' }
    $found[0]
}
function Remove-OldDevice($Target) {
    $old=Find-OldDevice $Target
    $exe=Join-Path $env:WINDIR 'System32\pnputil.exe'
    $message=& $exe /remove-device ([string]$old.InstanceId) 2>&1
    if ($LASTEXITCODE -ne 0) { throw "系统未确认移除，PnPUtil 退出码 $LASTEXITCODE。请在设备管理器复查。" }
}
function Get-DefaultChoices($AllRoutes=$null) {
    if($null -eq $AllRoutes){$AllRoutes=@(Get-OptionalNetRows {Get-NetRoute -PolicyStore ActiveStore -ErrorAction Stop})}
    $active=@($AllRoutes|Where-Object {$_.DestinationPrefix -in '0.0.0.0/0','::/0','0.0.0.0/1','128.0.0.0/1','::/1','8000::/1'})
    $lines=[Collections.Generic.List[string]]::new()
    $counts=@()
    foreach($family in '0.0.0.0/0','::/0'){
        $name=if($family -eq '::/0'){'IPv6'}else{'IPv4'}
        $rows=@($active|Where-Object DestinationPrefix -eq $family|Sort-Object @{Expression={
            if ($null -eq $_.RouteMetric -or $null -eq $_.InterfaceMetric){[long]::MaxValue}else{[long]$_.RouteMetric+[long]$_.InterfaceMetric}
        }})
        $counts+=$rows.Count
        $competition=if($rows.Count -gt 1){' · 存在多个候选'}else{''}
        $lines.Add("$name    $($rows.Count) 条默认路由$competition")
        foreach($r in $rows){
            $cost=if($null -ne $r.RouteMetric -and $null -ne $r.InterfaceMetric){[string]([long]$r.RouteMetric+[long]$r.InterfaceMetric)+"（路由 $($r.RouteMetric) + 接口 $($r.InterfaceMetric)）"}else{'未核实'}
            $lines.Add("    $($r.InterfaceAlias) → $($r.NextHop)    总跃点 $cost")
        }
    }
    foreach($r in $active) {
        if($r.DestinationPrefix.EndsWith('/1')){ $lines.Add("更具体的分流    $($r.DestinationPrefix) → $($r.InterfaceAlias)") }
    }
    $lines.Add('同一目标先比较前缀长度，再比较总跃点。使用「查询出口」核对特定目标的实际选路。')
    @{Info='已按协议比较本机活动默认路由。';Detail=($lines -join [Environment]::NewLine);Fields=@{IPv4=[string]$counts[0];IPv6=[string]$counts[1]}}
}
function Get-CenterDiagnostics($Card,[bool]$External,$Cards=$null) {
    # This provider is deliberately local-only. Explicit probes are bounded and
    # cancellable in the UI process and never run in the elevated write worker.
    $all=[Collections.Generic.List[string]]::new()
    $marks=[Collections.Generic.List[string]]::new()
    $issues=[Collections.Generic.List[string]]::new()
    $repairs=[Collections.Generic.List[string]]::new()
    $metadata=@{}
    $structured=[Collections.Generic.List[object]]::new()
    function Write-Step([string]$Step,[string]$Message,[string]$State='信息',[string]$Repair='') {
        if ($State -eq '需检查') { $issues.Add($Step);if($Repair){$repairs.Add($Repair)} }
        $all.Add("[$State]  $Step    $Message")
        $marks.Add("$Step    $State")
        $structured.Add((New-CenterItem $Step @{State=$State;Message=$Message;Repair=$Repair}))
    }
    $idx=[int]$Card.ifIndex
    $driver=if($Card.DriverVersion){[string]$Card.DriverVersion}else{'版本未知'}
    $physical=if($Card.HardwareInterface){'物理'}else{'虚拟或未知'}
    $hasAddressData=$false; $addresses=@()
    $hint=if($Card.Status -eq 'Up'){'已连接'}elseif($Card.Status -eq 'Disabled'){'网卡已禁用，请检查设备状态。'}else{'链路未连接，请检查网线、无线连接或虚拟网卡状态。'}
    Write-Step '链路与驱动' "$hint · $physical · $($Card.LinkSpeed) · 驱动 $driver" $(if($Card.Status -eq 'Up'){'已连接'}else{'需检查'}) Device
    try {
        $addresses=@(Get-OptionalNetRows {Get-NetIPAddress -InterfaceIndex $idx -PolicyStore ActiveStore -ErrorAction Stop})
        $hasAddressData=$true
        $ready=@($addresses|Where-Object { $_.AddressState -eq 'Preferred' -and $_.IPAddress -notmatch '^(169\.254\.|fe[89ab][0-9a-f]:|127\.|::1$)' })
        $bad=@($addresses|Where-Object {$_.AddressState -in 'Duplicate','Invalid'})
        $apipa=@($addresses|Where-Object { $_.IPAddress -match '^169\.254\.' })
        $pending=@($addresses|Where-Object AddressState -eq 'Tentative')
        $report="可用地址 $($ready.Count) 个，正在检测 $($pending.Count) 个。"
        if ($bad.Count) { $report+=" $($bad.Count) 个地址冲突或无效，请核对静态地址。" }
        if ($apipa.Count) { $report+=' 检出 169.254 自动私有地址，检查 DHCP 租约。' }
        if (!$ready.Count) { $report+=' 未取得非链路本地地址。' }
        Write-Step '地址与冲突' $report $(if($bad.Count -or $apipa.Count -or !$ready.Count){'需检查'}else{'正常'}) Address
    }catch{Write-Step '地址与冲突' '无法读取地址状态。' '未核实'}
    try {
        $prefixes=@(foreach($ip in ($addresses | Where-Object {$_.IPAddress -and $_.IPAddress -notmatch '^(fe[89ab][0-9a-f]:|127\.|::1$)'} | Select-Object -First 12)){
            if ($null -eq $ip.PrefixLength) {continue}
            $source=switch([string]$ip.PrefixOrigin){'Manual'{'固定'} 'Dhcp'{'DHCP'} 'RouterAdvertisement'{'路由通告'} default{'其他'}}
            $line="$source $($ip.IPAddress)/$($ip.PrefixLength)"
            if ($ip.IPAddress -notmatch ':') {
                $length=Get-PrefixLength ([string]$ip.PrefixLength) 4 0
                $line+=" · 子网掩码 "+(Get-NetworkPrefix '255.255.255.255' $length)
            }
            $line
        })
        if($prefixes.Count){Write-Step '地址与前缀' ($prefixes -join [Environment]::NewLine)}
        else{Write-Step '地址与前缀' '未取得可核对的前缀。' '未核实'}
    }catch{Write-Step '地址与前缀' '未能核对前缀长度或掩码。' '未核实'}
    try {
        $dhcp=(Get-FamilyInterface $Card 4).Dhcp
        $leases=@($addresses | Where-Object { $_.PrefixOrigin -eq 'Dhcp' -and $_.AddressState -eq 'Preferred' -and $_.IPAddress -notmatch ':' })
        if ($dhcp -eq 'Enabled') {
            if (!$hasAddressData){ Write-Step 'DHCP' 'IPv4 自动获取已启用，无法核实租约。' '未核实' }
            elseif ($leases.Count){Write-Step 'DHCP' '已取得 IPv4 租约。' '正常'}
            else {Write-Step 'DHCP' '已启用但没有可用租约，检查 DHCP 服务或尝试续租。' '需检查' Device}
        }elseif ($dhcp -eq 'Disabled'){Write-Step 'DHCP' '未启用 IPv4 自动分配。'}
        else{Write-Step 'DHCP' '无法确认 IPv4 自动分配状态。' '未核实'}
    }catch{Write-Step 'DHCP' '没有可用的 IPv4 接口或状态未知。' '未核实'}
    try {
        $table=@(Get-OptionalNetRows {Get-NetRoute -PolicyStore ActiveStore -ErrorAction Stop})
        $routes=@($table|Where-Object { $_.DestinationPrefix -in '0.0.0.0/0','::/0' })
        $selected=@($routes|Where-Object InterfaceIndex -eq $idx |Sort-Object @{Expression={[long]$_.RouteMetric+[long]$_.InterfaceMetric}})
        $metadata.Gateways=@($selected|Where-Object { $_.NextHop -and $_.NextHop -notin '0.0.0.0','::' } | Select-Object -ExpandProperty NextHop -Unique -First 3) -join ','
        $note=if ($selected.Count) {"本卡 $($selected.Count) 条默认路由。"}else{'本卡没有默认路由，仅连接内网时可能正常。'}
        $ranking=Get-DefaultChoices $table
        Write-Step '路由与网关' ($note+[Environment]::NewLine+$ranking.Detail) $(if(!$selected.Count){'需检查'}else{'信息'}) Route
        try {
            $actual=Get-RouteChoice $Card '1.1.1.1'
            Write-Step '示例出口' ('只查询选路，不发包。'+[Environment]::NewLine+$actual.Detail)
        } catch { Write-Step '示例出口' '未找到到示例 IPv4 目标的唯一出口，IPv6 或内网仍可能可用。' '未核实' }
    }catch{Write-Step '路由与网关' '路由状态无法核实。' '未核实'}
    try {
        $dns=@(Get-OptionalNetRows {Get-DnsClientServerAddress -InterfaceIndex $idx -ErrorAction Stop} | ForEach-Object { $_.ServerAddresses } |
            Where-Object { $_ -and $_ -notmatch '^fec0:0:0:ffff::' } | Select-Object -Unique)
        $metadata.Dns=($dns|Select-Object -First 4) -join ','
        Write-Step 'DNS 配置' "本卡 $($dns.Count) 个可用的服务器地址。" $(if($dns.Count){'已配置'}else{'需检查'}) Stack
    }catch{Write-Step 'DNS 配置' '无法读取本卡 DNS。' '未核实'}
    try {
        $proxy=Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction Stop
        $envCount=@(Get-ChildItem Env: | Where-Object Name -match '^(http|https|all|no)_proxy$').Count
        $enabled=if($proxy.ProxyEnable){'开'}else{'关'}
        $pac=if($proxy.AutoConfigURL){'有'}else{'无'}
        Write-Step '系统代理' "用户代理 $enabled · PAC $pac · 环境变量 $envCount 项。"
        if($proxy.ProxyEnable){
            $ports=@(Get-ProxyEndpoints ([string]$proxy.ProxyServer))
            if($ports.Count){
                $listeners=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
                $missing=@($ports|Where-Object {!(Test-LocalProxyListener $_.Server $_.Port $listeners)}).Count
                if ($missing){Write-Step '本机代理' "$missing 个本地端口没有监听，请检查代理软件。可在主窗口检查代理。" '需检查' Proxy}
                else{Write-Step '本机代理' '本地代理端口有程序监听，未检查实际转发。' '有监听'}
            }
        }
    }catch{Write-Step '系统代理' '无法读取代理或监听状态。' '未核实'}
    try {
        if($null -eq $Cards){$Cards=@(Get-PresentAdapters)}
        $tunnels=@($Cards | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceGuid -and (Test-TunnelCard $_) })
        $outlets=@($tunnels|Where-Object { $_.ifIndex -in $routes.InterfaceIndex })
        Write-Step 'VPN / 隧道' "按名称识别到 $($tunnels.Count) 个在线候选，其中 $($outlets.Count) 个有默认路由。分流仍须结合应用规则判断。"
    }catch{Write-Step 'VPN / 隧道' '无法枚举候选接口。' '未核实'}
    if (!$External){ Write-Step '互联网' '未发送测试请求。选择联网测试可验证网关、DNS 与网页认证。' '未测试' }
    $summary=if ($issues.Count) { '优先核对'+$issues[0]+'。共 '+$issues.Count+' 项需检查。' } else { '已完成本机检查，未核实的项目需另行确认。' }
    $metadata.Audit=$marks -join [Environment]::NewLine
    $metadata.Repair=$repairs -join ','
    $metadata.Issues=[string]$issues.Count
    @{Info=$summary;Detail=($all -join ([Environment]::NewLine+[Environment]::NewLine));Fields=$metadata;Items=$structured.ToArray()}
}

function Read-CenterPage($Request) {
    if($Request.Kind -cin 'RulePlan','RuleReceipt','RuleRollback','RuleReview'){return Get-RuleRead $Request}
    switch -CaseSensitive ($Request.Kind) {
        'RuleOptions' {return Get-RuleOptions}
        'Profiles' {
            $list=Get-ConfigList 'network-profiles'
            if ($Request.Id -and $list.Items.Count -and $Request.Fields.SkipRecognition -cne 'yes') {
                try {
                    $card=Get-ViewDevice $Request
                    if ($card.Name -cne $Request.Name -or $card.InterfaceDescription -cne $Request.Model) { throw '请刷新网卡。' }
                    $list.Fields=(Get-PageAddress $card $Request).Fields
                    Assert-ViewDevice $card $Request
                } catch { $list.Fields=@{}; $list.Info+=' 暂时无法识别当前配置。' }
            }
            return $list
        }
        'History' {
            if ($null -ne $Request.Fields.Page) {return Get-RecordPage $Request}
            return Get-ConfigList 'config-changes'
        }
        'ReviewChange' {return Get-ChangeReview $Request}
        'SnapshotSurvey' {return Get-SnapshotSurvey $Request}
        'HistoryDetail' {return Get-RecordDetail $Request}
        'SnapshotDetail' {return Get-SnapshotDetail $Request}
        'Overview' {
            $list=Get-ConfigList 'network-profiles'
            $list.Items=@($list.Items)+@((Get-BundleList -Summary).Items)
            $totals=Get-ReviewTotals
            $list.Fields=@{Pending=[string]$totals.Missing;Review=[string]$totals.Review;Follow=(Get-FollowAlerts)}
            if($Request.Fields.BackupReminder -ceq 'yes'){$list.Fields.Recent=Get-RecentSnapshotIds}
            return $list
        }
        'Disabled' { return Get-OfflineDevices }
        'OldDevice' { return Get-OldDeviceView }
        'Doh' { return Get-DohView }
        'Bundle' {return Get-BundleList}
        'BundleMatch' {return Get-BundleMatch $Request.Token $Request.Revision}
        'ProxyHistory' {
            $entries=@(foreach($folder in (Get-RecordFolders 'config-changes')){
                try{
                    $r=Get-RecordIndex 'config-changes' $folder.Name
                    if($r.Kind -ceq 'Proxy' -and (Test-UndoRecord $r)){
                        $source=Read-CenterRecord 'config-changes' $folder.Name
                        if($source.Kind -cne 'Proxy'){continue}
                        $scope=switch($source.Before.Layer){'Lan'{'Windows 用户'} 'Http'{'WinHTTP'} 'User'{'用户变量'} 'Machine'{'系统变量'}}
                        New-CenterItem ($r.Time+' · '+$scope+' '+$source.Before.EnvName+' · '+$r.Outcome) @{} '' $r.Token
                    }
                }catch{Write-Verbose 'Proxy record unavailable.'}
            })
            return @{Items=$entries;Info="找到 $($entries.Count) 份可核实的代理备份。预览时请核对当前值与记录原值。"}
        }
        'Proxy' {return Get-ProxyView}
        'Dot' { return Get-DotView }
        'DnsCache' {return Get-CacheView $Request}
        'EffectiveDns' {
            $hostName=(Convert-DomainPlan @{Rule='absent';Domain=$Request.Fields.Domain}).Domain
            if($hostName.StartsWith('.')){throw '请填写完整的目标域名。'}
            $candidate=$false
            try{$entries=@(Get-DnsClientNrptPolicy -Effective -Namespace $hostName -ErrorAction Stop)}
            catch{
                # With an empty effective table Windows may return ERROR_OBJECT_NOT_FOUND
                # for the scoped query. Access and provider errors are not empty tables.
                if($_.FullyQualifiedErrorId -notmatch '\AWIN32 4312(?:,|$)'){throw}
                $entries=@()
            }
            if(!$entries.Count){
                $entries=@(Get-DnsClientNrptPolicy -Effective -ErrorAction Stop)
                $candidate=($entries.Count -gt 0)
            }
            $rules=@(foreach($r in $entries){
                $names=@(foreach($name in $r.Namespace){
                    $ns=([string]$name).Trim()
                    if(!$ns){continue}
                    if(!$candidate -or $ns -eq '.' -or $ns -eq $hostName -or
                        ($ns.StartsWith('.') -and ($hostName.EndsWith($ns,[StringComparison]::OrdinalIgnoreCase) -or $hostName -eq $ns.Substring(1)))){$ns}
                })
                if(!$names.Count){continue}
                $servers=($r.NameServers -join ',')
                if(!$servers){$servers='未指定独立 DNS'}
                ($names -join ',')+' → '+$servers
            })
            $policy=if($candidate -and $rules.Count){'候选条目，实际匹配未核实 · '+($rules -join ' / ')}
                elseif($candidate -or ($entries.Count -and !$rules.Count)){'存在有效策略，但未核实此域名的匹配项'}
                elseif($rules.Count){$rules -join ' / '}else{'当前有效 NRPT 表为空'}
            return @{Info=$policy;Detail=$policy}
        }
        'Domain' { return Get-DomainView }
        'Port' { return Get-PortView }
    }
    $pageRead=@{}
    $card=Get-ViewDevice $Request -ReadView $pageRead
    if ($card.Name -cne $Request.Name -or $card.InterfaceDescription -cne $Request.Model -or
        ($Request.Index -and [int]$Request.Index -ne [int]$card.ifIndex)) { throw '当前设备已变化，请返回主窗口按 F5。' }
    $result=switch -CaseSensitive ($Request.Kind) {
        'Address' {
            $data=Get-PageAddress $card $Request
            if ($Request.Fields.Capture -ceq 'yes') {
                [void](Convert-AddressPlan $data.Fields)
                $data.Detail=($card.Name+' · 接口 '+$card.ifIndex)+[Environment]::NewLine+[Environment]::NewLine+(Format-ChangeMap $data.Fields)
            }
            $data
        }
        'Route' { Get-PageRoutes $card $Request }
        'Gateways' { Get-DefaultChoices }
        'Snapshots' { Get-SnapshotList $Request.Id }
        'Tracking' { Get-TrackingList $card }
        'RouteLookup' { Get-RouteChoice $card $Request.Fields.Address }
        'Driver' { Get-DriverView $card }
        'Offload' { Get-OffloadView $card }
        'Wifi' {Get-WifiView $card}
        'AdapterOptions' { Get-InterfaceOptions $card }
        'Device' {
            $power=Get-DeviceStatus $card
            $text=if ($power -eq 'on'){'启用'}else{'禁用'}
            $category='无可更改的网络位置'
            if ($power -eq 'on') {
                try { $category=if((Read-NetworkCategory $card).NetworkCategory -eq 'Private'){'专用网络'}else{'公用网络'} }
                catch { $category='当前没有唯一可更改的网络位置' }
            }
            @{Fields=@{Control='Power';Value=$power};Info="网卡已$text · $category。重命名只改连接名称。"}
        }
        'Stack' {
            $snapshot=@{MergeFamilies=$true}
            $probe=Start-PageRead $card persistent
            $list=@(foreach($key in 'Dns4','Dns6','Mtu4','Mtu6','Metric4','Metric6','Forward4','Forward6','Host4','Host6') {
                if($probe -and $key -eq 'Metric4'){
                    $saved=Receive-PageRead $probe
                    if($saved){$snapshot.SavedPresent=$saved.Present}
                }
                $caption=Get-StackLabel $key
                try {
                    $item=Read-StackPlan $card @{Property=$key} $snapshot
                    New-CenterItem ($caption+'    ·    '+(Get-StackText $key $item.Value)) $item
                } catch {
                    $problem=if ($_.FullyQualifiedErrorId -like 'CmdletizationQuery_NotFound*') {'此协议没有可用接口。'}else{$_.Exception.Message}
                    New-CenterItem "$caption    ·    不可用" @{} $problem
                }
            })
            @{Items=$list;Info='先选择协议和属性。自动 DNS 或自动跃点填写 auto，转发与主机模型从选项中选择。'}
        }
        'Sharing' {
            $other=Get-CenterDevice $Request.Fields.Partner
            $state=Get-SharingContext $card $Request.Fields.Partner
            @{Fields=@{Partner=$Request.Fields.Partner;Sharing=$state.Sharing};Info=($card.Name+' → '+$other.Name+'  ·  '+$(if($state.Sharing -eq 'on'){'已共享'}else{'未共享'}))}
        }
        'Firewall' {
            $items=@()
            $prefix='WindowsNetworkTool-'+([guid]$card.InterfaceGuid).ToString('N')+'-'
            $rules=@(Get-OptionalNetRows { Get-NetFirewallRule -PolicyStore PersistentStore -Name ($prefix+'*') -ErrorAction Stop })
            foreach($row in $rules) {
                if ($row.Name.Substring($prefix.Length) -cmatch '^(TCP|UDP)-([0-9]+)$') {
                    $items+=New-CenterItem $row.DisplayName @{Transport=$Matches[1];Port=$Matches[2];Rule='set'}
                }
            }
            @{Items=$items;Info="当前网卡有 $($items.Count) 条本工具的专用网络入站规则。"}
        }
        'Diagnose' { Get-CenterDiagnostics $card ($Request.Fields.External -ceq 'yes') $pageRead.Cards }
        default { throw '未知读取项目。' }
    }
    Assert-ViewDevice $card $Request
    return $result
}
function Get-PreviewRows($Plan) {
    # Only collapse technical details where the table represents the full set of changes.
    if($Plan.Kind -notin 'Address','Stack','AdapterOptions','Binding','Driver','Route','Domain','Wifi'){return}
    $before=$Plan.Before;$after=$Plan.After
    if($Plan.Kind -eq 'Wifi'){
        $names=@{manual='手动连接';auto='自动连接'}
        $name=if($after.Property -eq 'Order'){'优先级'}else{'连接偏好'}
        $old=if($after.Property -eq 'Order'){'第 '+$before.Value+' 位'}else{$names[$before.Value]}
        $new=if($after.Property -eq 'Order'){'第 '+$after.Value+' 位'}else{$names[$after.Value]}
        New-CenterItem ($after.Profile+' · '+$name) @{Original=$old;Target=$new;Key=$after.Property}
        return
    }
    $names=if($Plan.Kind -eq 'Address'){@('Mode4','Ip4','Gw4','Dns4','Mode6','Ip6','Gw6','Dns6')}else{@($after.Keys)}
    foreach($k in $names) {
        if(!$after.Contains($k) -and !$before.Contains($k)){continue}
        $from=[string]$before[$k];$to=[string]$after[$k]
        if($from -ceq $to){continue}
        $a=[ordered]@{};$b=[ordered]@{};$a[$k]=$from;$b[$k]=$to
        $start=((Format-ChangeMap $a).Trim() -split '    ',2)
        $end=((Format-ChangeMap $b).Trim() -split '    ',2)
        $name=$end[0];$x=$start[-1];$y=$end[-1]
        if($k -in 'Mode4','Mode6'){$name+=' 分配'}
        if($k -eq 'Value' -and $after.Property){
            $name=Get-StackLabel $after.Property
            if((Get-InterfaceOptionNames).Contains($after.Property)){$name=(Get-InterfaceOptionNames)[$after.Property]}
            if($Plan.Kind -eq 'Driver'){$name=[string]$after.Property;$x=$from;$y=$to}
            elseif($Plan.Kind -eq 'Stack' -or (Get-InterfaceOptionNames).Contains($after.Property)){
                $x=Get-StackText $after.Property $from;$y=Get-StackText $after.Property $to
            }
        }
        if($k -match '^(Ip|Gw)[46]$'){
            if(!$from -and $before['Mode'+$k[-1]] -eq 'auto'){$x='随自动配置'}
            if(!$to -and $after['Mode'+$k[-1]] -eq 'auto'){$y='随自动配置'}
        }
        if($Plan.Kind -eq 'Route'){$name=$after.Dest+' → '+$after.Hop+' · '+$name}
        if($Plan.Kind -eq 'Domain'){$name=$after.Domain+' · '+$name}
        if($k -in 'Domain','Servers'){
            $x=if($from){$from}else{'无'};$y=if($to){$to}else{'无'}
        }
        New-CenterItem $name @{Original=$x;Target=$y;Key=$k}
    }
}
function Invoke-CenterRequest($Request,[switch]$WriteWorker) {
    if(($Request.RuleKey -or $Request.RuleRun -or $Request.RuleProof -or $Request.RuleLatest -or $Request.RuleBase) -and
       $Request.Kind -cnotin 'RulePlan','RuleReceipt','RuleRollback','RuleApply'){throw '规则不能用于其他手动操作。'}
    switch -CaseSensitive ($Request.Mode) {
        'Read' { return Read-CenterPage $Request }
        'Preview' {
            if($Request.Kind -ceq 'Retention'){return Get-SnapshotCleanup $Request}
            if($Request.Kind -ceq 'DnsCache'){return Invoke-CacheAction $Request}
            if($Request.Kind -cin 'Bundle','GroupUndo'){return Get-BundlePreview $Request}
            $plan=Resolve-CenterPlan $Request
            return @{Title=$plan.Title;Info=$plan.Caution;Detail=$plan.Summary;Command=$plan.Command;Stamp=$plan.Stamp;Reversible=$plan.Reversible;Items=@(Get-PreviewRows $plan);Fields=$(if($review=Get-HardwareReview $plan -Pending){@{HardwareReview=$review}}else{@{}})}
        }
    }
    if (!$WriteWorker -or $Request.Mode -cnotin 'Apply','Save','Delete','Pin') { throw '此通道只允许读取与预览。' }
    if ($Request.Mode -ceq 'Save' -and $Request.Kind -ceq 'InitialSet') {return Save-InitialSet}
    $mutex=[Threading.Mutex]::new($false,'Global\WindowsNetworkReset-7A801BAE-1F68-4E5A-84EE-3122175A81C1')
    $owned=$false
    try {
        try { $owned=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
        if (!$owned) { throw '另一个网络操作正在执行，请稍后重试。' }
        if($Request.Mode -ceq 'Save' -and $Request.Kind -ceq 'Reindex'){return Repair-CenterIndexes}
        if($Request.Mode -ceq 'Save' -and $Request.Kind -ceq 'Reconcile'){return Complete-MissingReceipt $Request}
        if($Request.Mode -ceq 'Save' -and $Request.Kind -ceq 'AllSnapshots'){return Save-ManualSnapshots $Request}
        if($Request.Kind -ceq 'Bundle' -and $Request.Mode -cin 'Save','Delete'){return Save-BundleRecord $Request}
        if ($Request.Mode -eq 'Save' -and $Request.Kind -eq 'Profiles') { return Save-NetworkProfile $Request }
        if ($Request.Mode -eq 'Delete' -and $Request.Kind -eq 'Profiles') { return Remove-NetworkProfile $Request }
        if ($Request.Mode -eq 'Pin' -and $Request.Kind -eq 'Snapshots') { return Set-SnapshotPin $Request }
        if ($Request.Mode -in 'Save','Delete' -and $Request.Kind -in 'Snapshots','Tracking','Initial') {
            $card=Get-CenterDevice $Request.Id
            if($card.Name -cne $Request.Name -or $card.InterfaceDescription -cne $Request.Model -or
                ($Request.Index -and [int]$Request.Index -ne $card.ifIndex)){throw '目标网卡发生变化，请刷新。'}
            if($Request.Kind -eq 'Tracking'){return Write-TrackingPlan $card $Request}
            if($Request.Mode -ne 'Save'){throw '不支持删除快照。'}
            if ($Request.Kind -eq 'Initial') {
                $initial=Write-DeviceSnapshot $card Initial
                if($initial){return $initial}
                return @{Info='初始快照已存在。'}
            }
            return Write-DeviceSnapshot $card Manual $Request.Label $Request.Fields.Note
        }
        if ($Request.Mode -ne 'Apply') { throw '不支持的写入请求。' }
        if($Request.Kind -ceq 'Retention'){return Get-SnapshotCleanup $Request}
        $user=[Security.Principal.WindowsIdentity]::GetCurrent()
        if (!([Security.Principal.WindowsPrincipal]::new($user)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw '修改配置需要管理员权限。' }
        if($Request.Kind -ceq 'DnsCache'){return Invoke-CacheAction $Request}
        if($Request.Kind -cin 'Bundle','GroupUndo','RuleApply'){return Invoke-BundleTransaction $Request}
        $reply=Invoke-CenterTransaction $Request
        if ($reply.Status -eq '已核实' -and $Request.RecordGood -and $reply.DeviceId -and $reply.ActionKind -in 'Address','Route','Routes','Recovery','Stack') {
            try {
                $snapshot=Write-DeviceSnapshot (Get-CenterDevice $reply.DeviceId) Good
                $reply.Info+=' 已留存可用快照。'
            } catch { $reply.Info+=' 配置已保留，但快照未能另存 · '+$_.Exception.Message }
        }
        return $reply
    } finally { if ($owned) { $mutex.ReleaseMutex() }; $mutex.Dispose() }
}
function Start-CenterWorker([bool]$WriteWorker,[switch]$Prepare) {
    $ProgressPreference='SilentlyContinue'
    $WarningPreference='SilentlyContinue'
    $script:CenterReadSession=!$WriteWorker
    $modules=@('Get-NetAdapter','Get-NetIPInterface','Get-DnsClientServerAddress','Helper')
    $nextModule=0
    # Console.In is synchronized and its ReadLineAsync blocks. An ordinary
    # stream reader allows an incoming request to take priority between modules.
    # The one-shot write worker retains its separate decision pipe protocol.
    if (!$WriteWorker) { $reader=[IO.StreamReader]::new([Console]::OpenStandardInput(),[Text.Encoding]::ASCII) }
    do {
        if ($WriteWorker) { $line=[Console]::In.ReadLine() }
        elseif ($Prepare -and $nextModule -lt $modules.Count) {
            $pending=$reader.ReadLineAsync()
            while ($nextModule -lt $modules.Count -and !$pending.Wait(60)) {
                $name=$modules[$nextModule++]
                if($name -eq 'Helper'){$warm=Start-PageRead $null warm;continue}
                try { [void](Get-Command -Name $name -ErrorAction Stop) }
                catch { Write-Verbose "Module not available for $name. Explicit reads will report the error." }
            }
            $line=$pending.GetAwaiter().GetResult()
        } else { $line=$reader.ReadLine() }
        if ($null -eq $line) { break }
        try {
            if (!$line -or $line.Length -gt 262144) { throw '请求超出大小限制。' }
            $json=[Text.UTF8Encoding]::new($false,$true).GetString([Convert]::FromBase64String($line))
            $request=ConvertFrom-Json -InputObject $json -ErrorAction Stop
            if($warm -and ($warm.Handle.IsCompleted -or $request.Kind -in 'Address','Profiles','Stack')){
                [void](Receive-PageRead $warm);$warm=$null
            }
            if($request.Kind -ne 'Route' -or $request.Mode -ne 'Read'){$script:LastDisplay=$null}
            if($request.Kind -ne 'DnsCache' -or $request.Mode -ne 'Read'){$script:CacheView=$null}
            $result=Invoke-CenterRequest $request -WriteWorker:$WriteWorker
            if ($request.Kind -ceq 'Profiles') { $Prepare=$true }
            if ($result -isnot [Collections.IDictionary]) { throw '网络结果不完整，未核实成功。' }
            $output=ConvertTo-Json -Compress -Depth 12 -InputObject $result
        } catch { $output=ConvertTo-Json -Compress -InputObject @{Error=$_.Exception.Message} }
        [Console]::Out.WriteLine('@RESULT '+$output)
        [Console]::Out.Flush()
    } while(!$WriteWorker)
    if($warm){[void](Receive-PageRead $warm)}
    if($script:CenterHelper){$script:CenterHelper.Dispose();$script:CenterHelper=$null}
}

function Get-ValueChanges($Before,$After) {
    $lines=@(foreach ($key in $After.Keys) {
        if ($Before[$key] -cne $After[$key]) {
            $a=[ordered]@{}; $b=[ordered]@{}
            $a[$key]=$Before[$key]; $b[$key]=$After[$key]
            (Format-ChangeMap $a).Trim()+'  →  '+((Format-ChangeMap $b).Trim() -split '    ',2)[-1]
        }
    })
    '更改 '+$lines.Count+' 项'+[Environment]::NewLine+($lines -join [Environment]::NewLine)
}
function Format-RouteChanges($Label,$Before,$After) {
    $modes=@{active='临时';persistent='永久';absent='无'}
    $lines=@(foreach ($key in $After.Keys) {
        $old=Convert-RouteEntry $Before[$key]; $new=Convert-RouteEntry $After[$key]
        $action=if ($Before[$key] -ceq $After[$key]) { '跳过' } elseif($new.Lifetime -eq 'absent'){'删除'}elseif($old.Lifetime -eq 'absent'){'新增'}else{'更新'}
        "[$action] $($new.Dest)  →  $($new.Hop)     $($modes[$old.Lifetime]) $($old.Cost)  →  $($modes[$new.Lifetime]) $($new.Cost)"
    })
    "范围    $Label"+[Environment]::NewLine+[Environment]::NewLine+($lines -join [Environment]::NewLine)
}

function Get-RecordFolders([string]$Branch) {
    $root=Get-CenterPath $Branch
    if (![IO.Directory]::Exists($root)) { return }
    Get-ChildItem -LiteralPath $root -Directory -Force -ErrorAction Stop |
        Where-Object { $_.Name -cmatch '\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z' -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
        Sort-Object CreationTimeUtc -Descending
}
function Get-ShortRecord($R,[string]$Status) {
    [ordered]@{Version=2;Token=$R.Token;Time=$R.Time;Branch=$R.Branch;Kind=$R.Kind;Label=$R.Label;Id=$R.Id;Model=[string]$R.Model
        Group=[string]$R.Group;GroupCount=[int]$R.GroupCount;Step=[int]$R.Step;Reversible=[bool]$R.Reversible;Outcome=$Status;Pinned=[bool]$R.Pinned;Device=$R.Device}
}
function Set-CenterIndex([string]$Directory,$Record,[string]$Outcome) {
    $path=[IO.Path]::Combine($Directory,'title.dat')
    $summary=Get-ShortRecord $Record $Outcome
    if([IO.File]::Exists($path)){Update-CenterFile $path $summary}
    else{Protect-CenterRecord $path $summary}
}
# Only an explicit local write can recreate an index. Re-read the primary file and the
# matching receipt, never infer success from an old title or create a missing receipt.
function Repair-CenterIndexes {
    $rebuilt=0;$unavailable=0
    foreach($branch in 'network-snapshots','config-changes'){
        foreach($folder in (Get-RecordFolders $branch)){
            try {
                $record=Read-CenterRecord $branch $folder.Name
                $status=if($branch -eq 'network-snapshots'){'已保存'}else{$record.Outcome}
                if(!$status -or $status -ceq '待核实'){$unavailable++;continue}
                Set-CenterIndex $folder.FullName $record $status
                $rebuilt++
            }catch{$unavailable++}
        }
    }
    @{Info="已重建 $rebuilt 份摘要，跳过 $unavailable 份。原始快照、备份和回执保留不变。"
      Fields=@{Rebuilt=[string]$rebuilt;Skipped=[string]$unavailable}}
}
function Get-RecordIndex($Branch,[string]$Token) {
    $dir=Get-CenterPath $Branch $Token
    $path=Join-Path $dir 'title.dat'
    if([IO.File]::Exists($path)) {
        try{
            $r=Unprotect-CenterRecord $path
            if($r.Token -cne $Token -or $r.Branch -cne $Branch -or $r.Version -ne 2){throw '记录索引与目录不匹配。'}
            if($Branch -eq 'network-snapshots'){
                $data=[IO.FileInfo]::new([IO.Path]::Combine($dir,'snapshot.dat'))
                if($data.Exists -and $data.Length -gt 0 -and !($data.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                    ([IO.File]::GetLastWriteTimeUtc($path) -gt $data.LastWriteTimeUtc)){return $r}
                throw '快照摘要过期，重新读取。'
            }
            if($Branch -ne 'config-changes'){return $r}
            $result=[IO.FileInfo]::new((Join-Path $dir 'result.dat'))
            $before=[IO.FileInfo]::new((Join-Path $dir 'before.dat'))
            $cache=[IO.FileInfo]::new($path)
            # A later observation never replaces the original receipt. Consult the pair together.
            if($r.Outcome -notlike '补记*' -and ![IO.File]::Exists([IO.Path]::Combine($dir,'review.dat')) -and
                $before.Exists -and $result.Exists -and $result.Length -gt 0 -and $before.Length -gt 0 -and
                !(($result.Attributes -bor $before.Attributes) -band [IO.FileAttributes]::ReparsePoint) -and
                $cache.LastWriteTimeUtc -gt $result.LastWriteTimeUtc -and $cache.LastWriteTimeUtc -gt $before.LastWriteTimeUtc){return $r}
        }catch{Write-Verbose '索引不可用，核对原记录。'}
    }
    # An index is only a display hint. Older archives and interrupted saves need the real receipt.
    $r=Read-CenterRecord $Branch $Token
    [pscustomobject](Get-ShortRecord $r $r.Outcome)
}
function Get-RecordDetail($Request) {
    $record=Read-CenterRecord 'config-changes' $Request.Token
    $detail=$record.Time+'    '+$record.Outcome+[Environment]::NewLine+$record.Summary
    if ($record.Reason) { $detail+=[Environment]::NewLine+'原因    '+$record.Reason }
    if (!$record.Reversible) { $detail+=[Environment]::NewLine+'此操作没有可恢复的配置值。' }
    if ($record.Dhcp6) { $detail+=[Environment]::NewLine+'DHCPv6 保护    '+$record.Dhcp6 }
    $detail+=[Environment]::NewLine+'记录编号    '+$record.Token
    @{Detail=$detail;Items=@(Get-HistoryOptions $record);Info=$record.Outcome+' · '+(Get-CenterLabel $record.Kind);Token=$record.Token}
}
function Get-GroupHistory($Request) {
    $anchor=Read-CenterRecord 'config-changes' $Request.Fields.GroupToken
    if($anchor.Group -cnotmatch '\A组合 [0-9a-f]{32}\z' -or $anchor.GroupCount -lt 1 -or $anchor.GroupCount -gt 24){throw '缺少可核实的组合编号。'}
    $members=@{};$issues=0
    foreach($d in (Get-RecordFolders 'config-changes')){
        try{
            $index=Get-RecordIndex 'config-changes' $d.Name
            if($index.Group -cne $anchor.Group){continue}
            $r=Read-CenterRecord 'config-changes' $d.Name
            $step=[int]$r.Step
            if($r.Group -cne $anchor.Group -or $r.GroupCount -ne $anchor.GroupCount -or $step -lt 1 -or $step -gt 24 -or $members.ContainsKey($step)){throw '记录的步骤编号无效。'}
            $title='第 '+$step+' 步  ·  '+(Get-CenterLabel $r.Kind)+'  ·  '+($r.Label -replace '^组合 [0-9a-f]{8} / [0-9]+ · ','')+'  ·  '+$r.Outcome
            $members[$step]=New-CenterItem $title @{CanUndo=[string](Test-UndoRecord $r);Kind=[string]$r.Kind;Group=[string]$r.Group;Step=[string]$step;Outcome=[string]$r.Outcome;GroupCount=[string]$r.GroupCount} '' $r.Token
        }catch{$issues++}
    }
    $items=@(foreach($step in ($members.Keys|Sort-Object)){$members[$step]})
    if(!$items.Count){throw '未找到可核实的组合成员。'}
    $first=Get-RecordDetail @{Token=$items[0].Token}
    $items[0].Detail=$first.Detail;$items[0]|Add-Member NoteProperty Parts @($first.Items)
    $info=$anchor.Group.Substring(0,11)+" · 已核对 $($items.Count) / $($anchor.GroupCount) 步"
    if($issues -or $items.Count -ne $anchor.GroupCount){$info+=' · 存在未核实的记录，请逐项核对。'}
    @{Items=$items;Fields=@{Page='0';Pages='1';GroupToken=$anchor.Token};Info=$info}
}
function Get-RecordPage($Request) {
    if($Request.Fields.GroupToken){return Get-GroupHistory $Request}
    $folders=@(Get-RecordFolders 'config-changes')
    if($Request.Fields.Pending -eq 'yes'){
        $folders=@($folders|Where-Object { (Get-ReviewState $_) -ne 'complete' })
    }
    $pages=[math]::Max(1,[int]([math]::Ceiling($folders.Count/20.0)))
    $index=[math]::Min(($pages-1),(Get-FixedNumber $Request.Fields.Page 0 999999 '页码'))
    $items=@(); $failed=0
    foreach ($d in ($folders|Select-Object -Skip ($index*20) -First 20)) {
        try {
            $r=Get-RecordIndex 'config-changes' $d.Name
            $title=$r.Time+'  ·  '+(Get-CenterLabel $r.Kind)+'  ·  '+$r.Label+'  ·  '+$r.Outcome
            if($r.Group -cmatch '\A组合 [0-9a-f]{32}\z'){
                $title='第 '+$r.Step+' 步  ·  '+(Get-CenterLabel $r.Kind)+'  ·  '+($r.Label -replace '^组合 [0-9a-f]{8} / [0-9]+ · ','')+'  ·  '+$r.Outcome
            }
            $items+=New-CenterItem $title @{CanUndo=[string](Test-UndoRecord $r);Time=[string]$r.Time;Kind=[string]$r.Kind;Group=[string]$r.Group;Step=[string]$r.Step;Outcome=[string]$r.Outcome;GroupCount=[string]$r.GroupCount} '' $d.Name
        } catch {
            $failed++
            $items+=New-CenterItem ('待核实 · '+$d.Name) @{CanUndo='False';Damaged='yes'} ('未能读取记录。'+$_.Exception.Message) $d.Name
        }
    }
    if ($items.Count -and !$items[0].Values.Damaged) {
        try { $first=Get-RecordDetail @{Token=$items[0].Token};$items[0].Detail=$first.Detail; $items[0]|Add-Member NoteProperty Parts @($first.Items) }
        catch { $items[0].Detail='记录核对失败 · '+$_.Exception.Message; $items[0].Values.CanUndo='False';$items[0].Values.Damaged='yes';$failed++ }
    }
    $note=if ($failed){ " · $failed 份未能核实" }else{''}
    @{Items=$items;Fields=@{Page=[string]$index;Pages=[string]$pages};Info="第 $($index+1) / $pages 页 · 共 $($folders.Count) 份记录$note"}
}
function Get-ReviewState($Folder,[switch]$Verify) {
    if(![IO.File]::Exists([IO.Path]::Combine($Folder.FullName,'result.dat'))){return 'missing'}
    try{
        if($Verify){Assert-PrivateRecordPath ([IO.Path]::Combine($Folder.FullName,'before.dat'))}
        $item=if($Verify){Read-CenterRecord 'config-changes' $Folder.Name}else{Get-RecordIndex 'config-changes' $Folder.Name}
        if($item.Outcome -cnotin '已核实','已回滚','写入前停止','异常已回滚','补记·现值符合原值','补记·现值符合目标'){return 'review'}
        return 'complete'
    }catch{return 'review'}
}
function Get-ReviewTotals([switch]$Verify) {
    $missing=0;$review=0
    if($Verify){
        $root=Get-CenterPath 'config-changes'
        try{
            [void][IO.File]::GetAttributes($root)
            foreach($folder in [IO.Directory]::EnumerateDirectories($root)){
                if([IO.Path]::GetFileName($folder) -cmatch '\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z' -and
                    [IO.File]::GetAttributes($folder) -band [IO.FileAttributes]::ReparsePoint){throw '历史记录含重解析点，需手动复核。'}
            }
        }catch [IO.DirectoryNotFoundException],[IO.FileNotFoundException]{}
    }
    foreach($d in (Get-RecordFolders 'config-changes')) {
        $state=Get-ReviewState $d -Verify:$Verify
        if($state -eq 'missing'){$missing++}
        if($state -ne 'complete'){$review++}
    }
    @{Missing=$missing;Review=$review}
}
function Get-SnapshotList([string]$Id) {
    $items=@();$failed=0;$bytes=[long]0
    foreach($d in (Get-RecordFolders 'network-snapshots')){
        try {
            $item=Get-RecordIndex 'network-snapshots' $d.Name
            if ($item.Id -ne $Id) {continue}
            $name=if ($item.Pinned){'★  '+$item.Label}else{$item.Label}
            $length=[long]0
            foreach($file in $d.EnumerateFiles('*.dat')){
                if($file.Name -cin 'snapshot.dat','title.dat' -and !($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){$length+=$file.Length}
            }
            $bytes+=$length
            $row=New-CenterItem ($name+'   ·   '+$item.Time) @{Type=$item.Kind;Pinned=[string][bool]$item.Pinned;Stamp=$item.Time;Bytes=[string]$length;Model=[string]$item.Model} $item.Device $d.Name
            $items+=$row
        } catch { $failed++ }
    }
    @{Items=$items;Fields=@{Bytes=[string]$bytes};Info="本卡 $($items.Count) 份快照 · $([math]::Round($bytes/1KB,1)) KiB · $failed 份记录未能核实。星标快照始终保留。"}
}
function Get-RecentSnapshotIds {
    # Compute on explicit opt-in only. A short title is never evidence of an intact backup.
    $since=(Get-Date).AddDays(-7).ToString('yyyy-MM-dd HH:mm:ss',[Globalization.CultureInfo]::InvariantCulture)
    $covered=@{}
    foreach($d in (Get-RecordFolders 'network-snapshots')){
        try{
            $index=Get-RecordIndex 'network-snapshots' $d.Name
            if(!$index.Id -or $covered[$index.Id] -or $index.Time -clt $since){continue}
            $full=Read-CenterRecord 'network-snapshots' $d.Name
            if($full.Id -cne $index.Id -or $full.Time -clt $since -or $full.Kind -notin 'Initial','Good','Manual'){continue}
            [void](Convert-AddressPlan (Convert-FieldMap $full.Fields))
            $covered[$full.Id]=$true
        }catch{Write-Verbose '未核实的记录不计入最近备份。'}
    }
    $covered.Keys -join ','
}
function Get-InitialSnapshotModels([string]$Id='') {
    # A surviving short index cannot prove that the actual snapshot is usable.
    $saved=@{}
    foreach($d in (Get-RecordFolders 'network-snapshots')){
        try {
            $index=Get-RecordIndex 'network-snapshots' $d.Name
            if($index.Kind -ne 'Initial' -or ($Id -and $index.Id -ne $Id)){continue}
            $full=Read-CenterRecord 'network-snapshots' $d.Name
            if($full.Kind -ne 'Initial' -or $full.Id -cne $index.Id -or !$full.Model){continue}
            [void](Convert-AddressPlan (Convert-FieldMap $full.Fields))
            $saved[$full.Id]=[string]$full.Model
        }catch{Write-Verbose 'An incomplete snapshot is preserved, but cannot satisfy initial capture.'}
    }
    $saved
}
function Write-DeviceSnapshot($Card,[ValidateSet('Initial','Manual','Good')][string]$Kind,[string]$Label='',[string]$Note='') {
    if($Note.Length -gt 160 -or $Note -match '[\x00-\x1f]'){throw '快照备注最多 160 字，不能含控制字符。'}
    $id=([guid]$Card.InterfaceGuid).ToString('D')
    if ($Kind -eq 'Initial') {
        if((Get-InitialSnapshotModels $id)[$id] -ceq $Card.InterfaceDescription){return}
        $Label='初始配置'
    } elseif($Kind -eq 'Good') { $Label='已确认可用' }
    if($Label -notmatch '\A[^\x00-\x1f]{1,48}\z'){throw '请填写 1 至 48 字的快照名称。'}
    Assert-CenterDevice $Card
    $view=@{}
    $address=Get-AddressSummary $Card $view
    if ($address.NotApplicable) {
        if ($Kind -eq 'Initial') { return @{Skipped=$true;Info='IPv4 和 IPv6 均未启用，初始快照不适用。'} }
        throw 'IPv4 和 IPv6 均未启用，此网卡没有可保存的配置。'
    }
    $fields=Convert-AddressPlan $address.Fields
    $table=Get-RouteView $Card $view
    $routes=@(foreach($row in $table.Items){
        if(!$row.Values.Count) {continue}
        # Read back through the same parser used for recovery before persisting.
        Get-RouteLine (Convert-RoutePlan $row.Values)
    })
    $readonly=$table.Items.Count-$routes.Count
    if($readonly){$address.Info+=" $readonly 条只读路由不纳入恢复。"}
    if ($routes.Count -gt 2048) { throw '手动路由太多，未保存不完整的快照。' }
    $dhcp6=if ($fields.Mode6) {Get-Dhcp6State $Card}else{''}
    Assert-CenterDevice $Card
    $dir=New-RepairDirectory $toolDirectory 'network-snapshots'
    $token=[IO.Path]::GetFileName($dir)
    $data=[ordered]@{Version=2;Token=$token;Branch='network-snapshots';Kind=$Kind;Time=(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
        Id=$id;Device=[string]$Card.Name;Model=[string]$Card.InterfaceDescription;Label=$Label;Fields=$fields;Routes=$routes
        Notes=($address.Info+$(if($Note){" 备注 · $Note"}));Dhcp6=$dhcp6;Pinned=($Kind -eq 'Initial')}
    Protect-CenterRecord (Join-Path $dir 'snapshot.dat') $data
    Protect-CenterRecord (Join-Path $dir 'title.dat') (Get-ShortRecord $data '已保存')
    @{Token=$token;Info="已保存「$Label」和 $($routes.Count) 条可恢复手动路由。$($address.Info)"}
}
function Get-CardSnapshot($Request) {
    $record=Read-CenterRecord 'network-snapshots' $Request.Token
    if ($record.Id -cne $Request.Id -or $record.Model -cne $Request.Model) { throw '快照与当前网卡不匹配。' }
    $record
}
function Get-SnapshotDetail($Request) {
    $r=Get-CardSnapshot $Request
    $map=Convert-AddressPlan (Convert-FieldMap $r.Fields)
    $detail=$r.Label+'   ·   '+$r.Time+'   ·   '+$r.Device+[Environment]::NewLine+(Format-ChangeMap $map)
    if($r.Dhcp6){$detail+=[Environment]::NewLine+'DHCPv6    '+$r.Dhcp6+'（应用时保留当前策略）'}
    $detail+=[Environment]::NewLine+$r.Notes
    $live=@{}; $same=0
    if ($Request.Fields.ChangedOnly -ceq 'yes' -and $r.Routes.Count) {
        $card=Get-ViewDevice $Request
        if ($card.Name -cne $Request.Name -or $card.InterfaceDescription -cne $r.Model -or
            ($Request.Index -and [int]$Request.Index -ne $card.ifIndex)) {throw '当前设备已变化，请刷新。'}
        foreach($row in (Get-RouteView $card).Items){
            if($row.Values.Count){ $live[(Get-RouteLine $row.Values)]=$true }
        }
    }
    $tunnel=Test-TunnelCard @{Name=$r.Device+' '+$Request.Name;InterfaceDescription=$r.Model}
    $items=@(foreach($line in $r.Routes) {
        $v=Convert-RouteEntry $line
        $guarded=$v.Lifetime -eq 'active' -and $tunnel
        $mark=if($guarded){' · 隧道临时路由，需单选确认'}elseif($v.Lifetime -eq 'active'){' · 当前'}else{' · 永久'}
        $item=New-CenterItem ($v.Dest+' → '+$v.Hop+'   ·   '+$v.Cost+$mark) $v
        $flags=@{}
        if($guarded){$flags.Protected='yes'}
        if ($live.ContainsKey($line)) {
            $same++
            $flags.Unchanged='yes'
        }
        if($flags.Count){Add-Member -InputObject $item -NotePropertyName Meta -NotePropertyValue $flags}
        $item
    })
    if($same){ $detail+=[Environment]::NewLine+"快速恢复已跳过 $same 条没有变化的手动路由。下方列出全部记录。" }
    if($items.Count){ $detail+=[Environment]::NewLine+'手动路由    '+$items.Count+' 条'+[Environment]::NewLine+(($items.Title) -join [Environment]::NewLine) }
    @{Fields=$map;Items=$items;Token=$r.Token;Detail=$detail;Info='快照仅限原网卡。选择恢复范围后仍须确认。'}
}
function Set-SnapshotPin($Request) {
    $r=Get-CardSnapshot $Request
    if ($r.Kind -eq 'Initial') {throw '初始快照始终保留。'}
    $r.Pinned=!$r.Pinned
    $dir=Get-CenterPath 'network-snapshots' $Request.Token
    Update-CenterFile (Join-Path $dir 'snapshot.dat') $r
    $message=if($r.Pinned){'已固定此快照。'}else{'已取消固定，仍保留原快照。'}
    try {Set-CenterIndex $dir $r '已保存'}catch{$message+=' 摘要未更新，将从快照原件核对。'}
    @{Token=$r.Token;Info=$message}
}


function Get-DhcpGateway($Card) {
    if ((Get-FamilyInterface $Card 4).Dhcp -ne 'Enabled') {throw '只能跟随使用 DHCP 的 IPv4 接口。'}
    $routes=@(Get-FamilyRows $Card 4 route ActiveStore | Where-Object {
        $_.DestinationPrefix -eq '0.0.0.0/0' -and $_.NextHop -ne '0.0.0.0' -and
        ($_.Protocol -eq 'Dhcp' -or ($_.Protocol -eq 'NetMgmt' -and $_.ValidLifetime -is [timespan] -and $_.ValidLifetime.TotalSeconds -lt [uint32]::MaxValue))
    } | Select-Object -ExpandProperty NextHop -Unique)
    if ($routes.Count -ne 1) {throw '未找到唯一的 DHCP 默认网关，请先确认租约。'}
    Get-IpText $routes[0] 4
}
function Read-TrackingRecord($Card,$Request) {
    $r=Read-CenterRecord 'route-plans' $Request.Token
    if($r.Id -cne ([guid]$Card.InterfaceGuid).ToString('D') -or $r.Model -cne $Card.InterfaceDescription -or
        (Get-CenterDigest $r) -cne $Request.Revision) {throw '跟随方案或网卡已经改变。'}
    $r
}
function Get-TrackingList($Card) {
    $items=@();$bad=0;$view=@{MergeFamilies=$true}
    try { $gateway=Get-DhcpGateway $Card; $note='当前 DHCP 网关   '+$gateway }
    catch { $gateway=''; $note=$_.Exception.Message }
    foreach ($d in (Get-RecordFolders 'route-plans')) {
        try {
            $r=Read-CenterRecord 'route-plans' $d.Name
            if ($r.Id -ne ([guid]$Card.InterfaceGuid).ToString('D')) {continue}
            $v=Convert-RouteEntry $r.Route
            $status=Get-TrackingStatus $Card $r $v $gateway $view
            $row=New-CenterItem ($status+'   ·   '+$v.Dest+'   →   '+$v.Hop+'   ·   '+$v.Cost) $v $note $d.Name
            $row|Add-Member NoteProperty Meta @{Revision=(Get-CenterDigest $r);Status=$status}
            $items+=$row
        }catch{$bad++}
    }
    @{Items=$items;Info="$note · $($items.Count) 个方案，$bad 份未核实。同步前会重新读取网关和原路由。"}
}
function Write-TrackingPlan($Card,$Request) {
    if ($Request.Mode -eq 'Delete') {
        $r=Read-TrackingRecord $Card $Request
        $dir=Get-CenterPath 'route-plans' $r.Token
        [IO.File]::Delete((Join-Path $dir 'route.dat'))
        if (![IO.Directory]::GetFileSystemEntries($dir).Length) { [IO.Directory]::Delete($dir,$false) }
        return @{Info='已停止跟随，不更改现有路由。'}
    }
    $route=Convert-RoutePlan (Convert-FieldMap $Request.Fields)
    if ($route.Lifetime -ne 'persistent' -or $route.Dest.Contains(':') -or $route.Dest -eq '0.0.0.0/0' -or $route.Hop -eq '0.0.0.0') {
        throw '请选中现有 IPv4 永久手动路由，不含默认和直连路由。'
    }
    if (!(Test-Maps $route (Get-RouteState $Card $route))) {throw '选中路由已改变，请刷新后重新选择。'}
    if ((Get-DhcpGateway $Card) -ne $route.Hop) {throw '请先确认此路由正使用本卡的 DHCP 网关。'}
    if (@((Get-TrackingList $Card).Items | Where-Object { $_.Values.Dest -eq $route.Dest }).Count){throw '此网卡已为该网段保存跟随方案。'}
    $dir=New-RepairDirectory $toolDirectory 'route-plans'
    $r=[ordered]@{Token=[IO.Path]::GetFileName($dir);Branch='route-plans';Version=2;Model=[string]$Card.InterfaceDescription
        Id=([guid]$Card.InterfaceGuid).ToString('D');Route=Get-RouteLine $route}
    Protect-CenterRecord (Join-Path $dir 'route.dat') $r
    @{Info='已跟随本卡 DHCP 网关。网关变化后在跟随列表中预览同步，未修改路由。'}
}
function Get-TrackingTargets($Card,$Request) {
    $r=Read-TrackingRecord $Card $Request
    $route=Convert-RouteEntry $r.Route
    $hop=Get-DhcpGateway $Card
    if (!(Test-Maps $route (Get-RouteState $Card $route))) {throw '原路由已由外部程序更改，已停止同步。'}
    if ($hop -eq $route.Hop) { throw '当前网关与记录一致，无需同步。' }
    $next=Convert-RoutePlan @{Dest=$route.Dest;Hop=$hop;Lifetime='persistent';Cost=$route.Cost}
    if ((Get-RouteState $Card $next).Lifetime -ne 'absent'){throw '目标下一跳已存在同网段路由，请手动核对。'}
    $route.Lifetime='absent';$route.Cost=''
    [ordered]@{R00=Get-RouteLine $next;R01=Get-RouteLine $route}
}


function Save-InitialSet {
    # Startup may save local snapshots only. No request fields or user-supplied
    # commands are evaluated. Release the change lock after each interface.
    $cards=@(Get-PresentAdapters | Where-Object { $_.Status -eq 'Up' -and $_.ifIndex -gt 0 })
    $seen=@{}; $saved=0; $failed=0; $skipped=0
    $models=Get-InitialSnapshotModels
    $mutex=[Threading.Mutex]::new($false,'Global\WindowsNetworkReset-7A801BAE-1F68-4E5A-84EE-3122175A81C1')
    try {
        foreach($card in $cards){
            $id=([guid]$card.InterfaceGuid).ToString('D')
            if ($models.ContainsKey($id) -and $models[$id] -ceq $card.InterfaceDescription) { $seen[$id]=$true;continue }
            $owned=$false
            try {
                try { $owned=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
                if (!$owned) { $failed++;continue }
                $result=Write-DeviceSnapshot $card Initial
                if($result.Skipped){$skipped++}elseif($result.Token){ $saved++; $seen[$id]=$true }else{$seen[$id]=$true}
            } catch { $failed++ }
            finally { if ($owned){ $mutex.ReleaseMutex() } }
        }
    } finally { $mutex.Dispose() }
    @{Info="新增 $saved 份初始快照，$skipped 张网卡未启用 IP，$failed 项未能核实。";Fields=@{Saved=[string]$saved;Failed=[string]$failed;Skipped=[string]$skipped;Confirmed=($seen.Keys -join ',')}}
}
function Get-FollowAlerts {
    $changes=@{}
    foreach($folder in (Get-RecordFolders 'route-plans')){
        try {
            $record=Read-CenterRecord 'route-plans' $folder.Name
            $id=[string]$record.Id
            if(!$changes.ContainsKey($id)){
                $card=Get-CenterDevice $id
                $hop=try{Get-DhcpGateway $card}catch{''}
                $changes[$id]=@{Card=$card;Hop=$hop;Pending=$false;View=@{MergeFamilies=$true}}
            }
            $info=$changes[$id]
            if(!$info.Pending){
                $status=Get-TrackingStatus $info.Card $record (Convert-RouteEntry $record.Route) $info.Hop $info.View
                if($status -notin '已匹配','等待租约'){$info.Pending=$true}
            }
        }catch{Write-Verbose 'No live adapter for this follow record.'}
    }
    @($changes.Keys|Where-Object { $changes[$_].Pending }) -join ','
}

# Only manage Windows' existing approved mappings. A pasted URL is never
# registered. The address and exact template must still match just before write.
function Convert-DohPlan($F) {
    $ip=Get-IpText $F.Resolver
    $template=[string]$F.Template
    $uri=$null
    if ($template.Length -gt 512 -or $template -match '[\x00-\x20]' -or
        ![uri]::TryCreate($template,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -ne 'https' -or
        !$uri.Host -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $uri.IsLoopback) {
        throw '请使用无凭据、无查询参数的 HTTPS 解析模板。'
    }
    if ($F.Upgrade -cnotin 'on','off' -or $F.Fallback -cnotin 'on','off') { throw '请选择自动升级和明文回退设置。' }
    [ordered]@{Resolver=$ip;Template=$template;Upgrade=$F.Upgrade;Fallback=$F.Fallback}
}
function Get-DohEntry($Row) {
    if($Row.AutoUpgrade -isnot [bool] -or $Row.AllowFallbackToUdp -isnot [bool]) {throw '系统未返回完整的加密 DNS 策略。'}
    Convert-DohPlan @{Resolver=$Row.ServerAddress;Template=$Row.DohTemplate
        Upgrade=if($Row.AutoUpgrade){'on'}else{'off'};Fallback=if($Row.AllowFallbackToUdp){'on'}else{'off'}}
}
function Read-DohPlan($F) {
    $rows=@(Get-DnsClientDohServerAddress -ServerAddress $F.Resolver -ErrorAction Stop)
    if($rows.Count -ne 1){throw '所选加密 DNS 模板不存在或不唯一。'}
    $current=Get-DohEntry $rows[0]
    if ($current.Resolver -cne $F.Resolver -or $current.Template -cne $F.Template) {throw '系统模板已经变化，请重新读取。'}
    $current
}
function Get-DohView {
    if(!(Get-Command Get-DnsClientDohServerAddress -ErrorAction SilentlyContinue) -or
       !(Get-Command Set-DnsClientDohServerAddress -ErrorAction SilentlyContinue)) {
        return @{Items=@();Info='当前系统没有提供加密 DNS 管理接口。普通 DNS 仍可使用。'}
    }
    $items=@();$skip=0
    foreach($r in (Get-DnsClientDohServerAddress -ErrorAction Stop)){
        try {
            $v=Get-DohEntry $r
            $policy=if($v.Upgrade -eq 'off'){'不自动升级'}elseif($v.Fallback -eq 'off'){'仅加密'}else{'加密优先，允许明文回退'}
            $items+=New-CenterItem ($v.Resolver+'    ·    '+$policy) $v $v.Template
        } catch { $skip++ }
    }
    @{Items=$items;Info="可管理 $($items.Count) 个系统已有的 HTTPS 解析模板，另有 $skip 项未能完整核实。"}
}
function Set-DohPlan($Target,$Previous,$Journal=$null) {
    $current=Read-DohPlan $Target
    if (!$Previous -or !(Test-Maps $Previous $current)) { throw '系统加密 DNS 策略已改变，已停止写入。' }
    if($null -ne $Journal){$Journal.Doh=$true}
    Set-DnsClientDohServerAddress -ServerAddress $current.Resolver -DohTemplate $current.Template -AutoUpgrade ($Target.Upgrade -ceq 'on') -AllowFallbackToUdp ($Target.Fallback -ceq 'on') -ErrorAction Stop
}

function Get-AddressRisk($Card,$Target,$Before) {
    $check=@()
    foreach($f in 4,6){
        if($Target."Mode$f" -ne 'static'){continue}
        $prior=@(Split-AddressList $Before."Ip$f" | ForEach-Object { $_.Split('/')[0] })
        foreach($entry in (Split-AddressList $Target."Ip$f")){
            $ip=$entry.Split('/')[0]
            if($ip -notin $prior){$check+=$ip}
        }
    }
    if(!$check.Count){return ''}
    $idx=[int]$Card.ifIndex
    $others=@(Get-OptionalNetRows {Get-NetIPAddress -PolicyStore ActiveStore -ErrorAction Stop} |
        Where-Object { $_.IPAddress -in $check -and ($_.InterfaceIndex -ne $idx -or $_.AddressState -in 'Duplicate','Invalid') })
    if($others.Count){throw ('预检发现本机已占用或无效的地址 · '+($others.IPAddress -join '，'))}
    try{
        $neighbors=@(Get-OptionalNetRows {Get-NetNeighbor -InterfaceIndex $idx -ErrorAction Stop} |Where-Object {
            $_.IPAddress -in $check -and $_.LinkLayerAddress -and $_.LinkLayerAddress -notmatch '^(00[:-]){5}00$' -and $_.State -in 'Reachable','Permanent','Delay','Probe','Stale'
        })
    }catch{return '本机未见重复地址，邻居缓存未核实。写入后仍须检查冲突。'}
    $occupied=@($neighbors|Where-Object {$_.State -in 'Reachable','Permanent'})
    if($occupied.Count){throw ('预检发现邻居表中已占用的地址 · '+($occupied.IPAddress -join '，')+'。请先确认设备归属。')}
    if($neighbors.Count){return '邻居缓存有同地址历史记录，可能冲突，请先确认地址可用。'}
    '本机与邻居缓存未见重复地址，无法排除离线设备或缓存外冲突。'
}
function Get-DifferenceNames($Expected,$Actual) {
    $names=@{Mode4='IPv4 分配方式';Mode6='IPv6 分配方式';Ip4='IPv4 地址';Ip6='IPv6 地址';Gw4='IPv4 网关';Gw6='IPv6 网关'
        Dns4='IPv4 DNS';Dns6='IPv6 DNS';Cost='路由跃点';Lifetime='路由保存方式';Sharing='网络共享';Upgrade='自动加密';Fallback='明文回退'}
    $a=Convert-FieldMap $Expected; $b=Convert-FieldMap $Actual
    $diff=@(foreach($key in (@($a.Keys)+@($b.Keys)|Select-Object -Unique)) {
        if(!$a.Contains($key) -or !$b.Contains($key) -or $a[$key] -cne $b[$key]) {
            if($names[$key]){$names[$key]}elseif($key -eq 'Value' -and $a.Property){$a.Property}
            elseif($key -cmatch '^R([0-9]{2})$'){'路由第 '+(1+[int]$Matches[1])+' 项'}else{$key}
        }
    })
    $diff -join '、'
}

# Address/DNS and explicit static routes can share one verified transaction.
# Default routes already covered by an address family must never be written twice.
function Get-PartFields($Map,[bool]$Routes) {
    $part=[ordered]@{}
    foreach ($key in $Map.Keys) {
        if (($key -cmatch '^R[0-9]{2}$') -eq $Routes) { $part[$key]=$Map[$key] }
    }
    $part
}
function Convert-RecoveryPlan($F) {
    $out=Convert-AddressPlan (Get-PartFields $F $false)
    $routes=Convert-RouteBatch (Get-PartFields $F $true)
    foreach($key in $routes.Keys){
        if(($out.Mode4 -and $routes[$key].StartsWith('0.0.0.0/0|')) -or ($out.Mode6 -and $routes[$key].StartsWith('::/0|'))){
            throw '网关已由地址配置恢复，请勿再次选择对应的默认路由。'
        }
        $out[$key]=$routes[$key]
    }
    $out
}
function Read-RecoveryPlan($Card,$Scope,$Recoverable=$null) {
    $view=@{MergeFamilies=$true}
    $data=Read-AddressPlan $Card $Scope $Recoverable -View $view
    $routes=Read-RouteBatch $Card (Get-PartFields $Scope $true) $view
    foreach ($key in $routes.Keys) {$data[$key]=$routes[$key]}
    $data
}
function Set-RecoveryPlan($Card,$Target,$Previous,[switch]$Recover,$Journal) {
    $errors=@()
    $address=Get-PartFields $Target $false
    $old=Get-PartFields $Previous $false
    if(!(Test-Maps $address $old)){
        try {
            Set-AddressPlan $Card $address $old -Recover:$Recover -Journal $Journal
            Assert-AddressReady $Card $address
        }catch{if(!$Recover){throw};$errors+='地址与 DNS · '+$_.Exception.Message}
    }
    try {
        Set-RouteBatch $Card (Get-PartFields $Target $true) (Get-PartFields $Previous $true) -Recover:$Recover -Journal $Journal
    }catch{if(!$Recover){throw};$errors+='手动路由 · '+$_.Exception.Message}
    if($errors.Count){throw ($errors -join ' / ')}
}
function Format-RecoveryPlan($Label,$Before,$After) {
    $address=Get-ValueChanges (Get-PartFields $Before $false) (Get-PartFields $After $false)
    $routes=Format-RouteChanges $Label (Get-PartFields $Before $true) (Get-PartFields $After $true)
    $address+[Environment]::NewLine+[Environment]::NewLine+$routes
}

# A mask, its addresses and their default gateways form a single restore unit.
# DNS and each individual route have independent ownership and conflict checks.
function Get-ChangeUnits($Before,$After,[switch]$All) {
    foreach($f in 4,6) {
        if($Before.Contains("Mode$f") -and ($All -or $Before."Mode$f" -cne $After."Mode$f" -or
            $Before."Ip$f" -cne $After."Ip$f" -or $Before."Gw$f" -cne $After."Gw$f")) { "Mode$f" }
        if($Before.Contains("Dns$f") -and ($All -or $Before."Dns$f" -cne $After."Dns$f")) { "Dns$f" }
    }
    foreach($k in $Before.Keys) {
        if($k -cmatch '^R[0-9]{2}$' -and ($All -or $Before[$k] -cne $After[$k])) { $k }
    }
}
function Select-ChangeUnits($Before,$After,[string[]]$Units,[switch]$Reindex) {
    $b=[ordered]@{};$a=[ordered]@{};$address=0;$route=0
    foreach($unit in $Units) {
        $keys=@($unit)
        if($unit -cmatch '^Mode([46])$') { $keys+=@(('Ip'+$Matches[1]),('Gw'+$Matches[1])) }
        foreach($key in $keys) {
            $dest=$key
            if($key -cmatch '^R[0-9]{2}$') {
                if($Reindex){$dest='R'+$route.ToString('00')}
                $route++
            }else{$address++}
            $b[$dest]=$Before[$key];$a[$dest]=$After[$key]
        }
    }
    $kind=if(!$route){'Address'}elseif(!$address){'Routes'}else{'Recovery'}
    [pscustomobject]@{Kind=$kind;Before=$b;After=$a}
}
function Test-UndoRecord($Record) {
    $Record.Reversible -and $Record.Outcome -in '已核实','需手动复查','待核实','补记·现值符合目标'
}
function Get-RestoreSelection($Record,$Request) {
    if(!(Test-UndoRecord $Record)){throw '该操作没有生效、已回滚或不可撤销，仅供查看。'}
    $before=Convert-FieldMap $Record.Before
    $after=Convert-FieldMap $Record.After
    $all=$Request.RestoreMode -ceq 'original'
    if($Record.Kind -notin 'Address','Routes','Recovery'){
        return [pscustomobject]@{Kind=$Record.Kind;Before=$before;After=$after;Original=$all}
    }
    $units=@(Get-ChangeUnits $before $after -All:$all)
    if(!$all -and $Record.AttemptedKnown){$units=@($units|Where-Object {$_ -cin $Record.Attempted})}
    if($Request.Selection) {
        $selected=@($Request.Selection.Split(',')|Select-Object -Unique)
        if(@($selected|Where-Object {$_ -cnotin $units}).Count){throw '所选范围已变化，请重新选择记录。'}
        $units=@($units|Where-Object {$_ -cin $selected})
    }
    if(!$units.Count){throw '此记录中没有可撤销的修改。'}
    $selection=Select-ChangeUnits $before $after $units -Reindex
    $selection|Add-Member NoteProperty Original $all
    $selection
}
function Limit-WriteScope($Plan) {
    if($Plan.Kind -notin 'Address','Recovery','Routes'){return}
    $keys=@(Get-ChangeUnits $Plan.Before $Plan.After)
    if(!$keys.Count){throw '没有需要更改的设置。'}
    $pair=Select-ChangeUnits $Plan.Before $Plan.After $keys
    $Plan.Before=$pair.Before;$Plan.After=$pair.After;$Plan.Kind=$pair.Kind
    if(!$Plan.After.Mode6){$Plan.Dhcp6=''}
}
function Read-UndoFields($Card,$Target) {
    # A single externally managed row must not hide the status of independent
    # rows. Share reads only within this preview or validation pass.
    $view=@{MergeFamilies=$true};$fields=[ordered]@{}
    foreach($key in (Get-ChangeUnits $Target $Target -All)){
        $part=(Select-ChangeUnits $Target $Target @($key)).Before
        try{
            $live=if($key -cmatch '^R[0-9]{2}$'){Read-RouteBatch $Card $part $view}
                  else{Read-AddressPlan $Card $part -View $view}
            foreach($name in $live.Keys){$fields[$name]=$live[$name]}
        }catch{Write-Verbose "No reliable current value for $key. Excluding from undo."}
    }
    $fields
}
function Select-UnconflictedParts($Current,$Expected,$Desired) {
    $keep=@();$conflicts=@()
    foreach($key in (Get-ChangeUnits $Desired $Expected -All)) {
        $pair=Select-ChangeUnits $Desired $Expected @($key)
        if(!$Current.Contains($key)){
            $conflicts+=Get-DifferenceNames $pair.After @{}
            continue
        }
        $found=(Select-ChangeUnits $Current $Current @($key)).Before
        if(Test-Maps $found $pair.Before){continue}
        if(Test-Maps $found $pair.After){$keep+=$key}
        else{$conflicts+=(Get-DifferenceNames $pair.After $found)}
    }
    [pscustomobject]@{Keys=$keep;Conflicts=$conflicts}
}
function Get-HistoryOptions($Record) {
    if(!(Test-UndoRecord $Record) -or $Record.Kind -notin 'Address','Recovery','Routes'){return}
    $before=Convert-FieldMap $Record.Before;$after=Convert-FieldMap $Record.After
    foreach($k in (Get-ChangeUnits $before $after)){
        if($Record.AttemptedKnown -and $k -cnotin $Record.Attempted){continue}
        $text=switch($k){
            'Mode4'{'IPv4 地址及网关'} 'Mode6'{'IPv6 地址及网关'}
            'Dns4'{'IPv4 DNS'} 'Dns6'{'IPv6 DNS'}
            default { $v=Convert-RouteEntry $before[$k];$v.Dest+' → '+$v.Hop }
        }
        New-CenterItem $text @{Part=$k}
    }
}
function Restore-IndependentParts($Plan,$Card,[switch]$Verified) {
    # Use the fast whole-operation check normally. A conflicting or unreadable
    # part falls back to per-unit checks; no stale page data can authorize a write.
    $units=@(Get-ChangeUnits $Plan.Before $Plan.After)
    $failures=@()
    if($Verified) {
        try {
            if($Plan.Kind -eq 'Address'){$now=Read-AddressPlan $Card $Plan.After $Plan}
            elseif($Plan.Kind -eq 'Recovery'){$now=Read-RecoveryPlan $Card $Plan.After $Plan}
            else{$now=Read-CenterState $Plan.Kind $Card $Plan.After}
            if((Test-Maps $now $Plan.After) -and (!$Plan.Dhcp6 -or (Get-Dhcp6State $Card) -ceq $Plan.Dhcp6)){return $false}
        } catch { Write-Verbose 'An independent restore check is needed.' }
    }
    $sequence=@($units|Where-Object {$_ -notmatch '^R' -or $Plan.Before[$_].Split('|')[2] -ne 'absent'})
    $sequence+=@($units|Where-Object {$_ -match '^R' -and $Plan.Before[$_].Split('|')[2] -eq 'absent'})
    foreach($unit in $sequence){
        if(!$Verified -and !$Plan.Journal.ContainsKey($unit)){continue}
        $pair=Select-ChangeUnits $Plan.Before $Plan.After @($unit)
        $part=$Plan.PSObject.Copy()
        $part.Kind=$pair.Kind;$part.Before=$pair.Before;$part.After=$pair.After
        if($unit -ne 'Mode6'){$part.Dhcp6=''}
        try {
            Assert-CenterDevice $Card
            if($Verified){
                if($part.Dhcp6 -and (Get-Dhcp6State $Card) -cne $part.Dhcp6){throw 'DHCPv6 已由外部更改。'}
                $now=if($part.Kind -eq 'Address'){Read-AddressPlan $Card $part.After $part}else{Read-RouteBatch $Card $part.After}
                if(Test-Maps $now $part.Before){continue}
                if(!(Test-Maps $now $part.After)){throw '已由其他程序更改，保留现状。'}
            }
            try{ [void](Write-CenterState $part.Kind $Card $part.Before $part.After -Recover -Journal $Plan.Journal) }
            finally{ if($part.Dhcp6){Restore-Dhcp6State $Card $part.Dhcp6} }
            Assert-ChangeResult $part $part.Before
        }catch{$failures+=($unit+' · '+$_.Exception.Message)}
    }
    if($failures.Count){throw ('可独立恢复的项目已处理，以下项目需复查 · '+($failures -join ' / '))}
    return $true
}

function Get-DecisionSeconds($Request) {
    if(!$Request.Seconds){ return 30 }
    if([string]$Request.Seconds -cnotin '15','30','60','120'){throw '请选择 15、30、60 或 120 秒。'}
    [int]$Request.Seconds
}

function Test-PlainDomainRule($Row) {
    if(!$Row -or !$Row.Name -or !$Row.NameServers -or @($Row.Namespace).Count -ne 1 -or
       $Row.Comment -cne 'WindowsNetworkTool/2/NRPT' -or $Row.DisplayName -or
       [string]$Row.NameEncoding -notin '','Disable','0' -or
       [string]$Row.DirectAccessProxyType -notin '','NoProxy','UseDefault','0') {return $false}
    foreach($k in 'DnsSecEnabled','DnsSecValidationRequired','DnsSecQueryIPsecRequired','DirectAccessEnabled',
        'DirectAccessQueryIPsecRequired','DAEnable','DnsSec','DA','DnsSecIPsecRequired','DAIPsecRequired'){
        if([string]$Row.$k -notin '','0','False','Disabled'){return $false}
    }
    foreach($k in 'DirectAccessDnsServers','DirectAccessProxyName','IPsecCARestriction','IPsecTrustAuthority','GpoName',
        'DirectAccessQueryIPsecEncryption','DnsSecQueryIPsecEncryption','DANameServers','DAProxyServerName'){
        if(($Row.$k -join ',') -notin '','None','0'){return $false}
    }
    return $true
}
function Assert-ExpectedValue($Live,$Previous,[string]$Label) {
    if($Previous -and !(Test-Maps $Live $Previous)) {throw "$Label 已由其他程序改变，停止覆盖，请重新预览。"}
}
function Get-ConnectedNetworkId($Card,$Profile) {
    if(!('NetworkIdentity' -as [type])){throw '无法读取网络唯一标识，请使用正式版重新核实。'}
    $network=[NetworkIdentity]::Get([guid]$Card.InterfaceGuid,[string]$Profile.Name)
    if($network -eq [guid]::Empty){throw '无法确认唯一网络标识，不更改公用或专用状态。'}
    $network.ToString('D')
}

function Test-TunnelCard($Card) {
    return $null -ne $Card -and (($Card.Name+' '+$Card.InterfaceDescription) -match '(?:^|[^a-z])(?:tun|tap)(?![a-z])|tunnel|WireGuard|VPN|Wintun|Clash|sing-box|AnyConnect|OpenVPN|Tailscale|ZeroTier')
}
function Get-TrackingStatus($Card,$Record,$Route,$Gateway,$View) {
    if($Record.Model -cne $Card.InterfaceDescription){return '需要重新关联'}
    try {
        $live=Get-RouteState $Card $Route $View
        if($live.Lifetime -eq 'absent'){return '路由已丢失'}
        if(!(Test-Maps $Route $live)){return '路由已被外部修改'}
        if(!$Gateway){return '等待租约'}
        if($Gateway -ne $Route.Hop){return '待同步'}
        return '已匹配'
    }catch{return '需要重新关联'}
}
function Update-TrackedRoute($Plan) {
    $link=$Plan.Follow
    if(!$link){return}
    $r=Read-CenterRecord 'route-plans' $link.Token
    if($r.Route -cne $link.From -or $r.Id -cne $Plan.Id -or $r.Model -cne $Plan.Card.InterfaceDescription -or
        (Get-CenterDigest $r) -cne $link.Revision){throw '跟随方案已变化，未覆盖。'}
    $expected=Convert-RouteEntry $link.To
    $old=Convert-RouteEntry $link.From
    if(!(Test-Maps $expected (Get-RouteState $Plan.Card $expected)) -or
       (Get-RouteState $Plan.Card $old).Lifetime -ne 'absent'){throw '跟随路由已变化。'}
    $r.Route=$link.To
    Update-CenterFile (Join-Path (Get-CenterPath 'route-plans' $r.Token) 'route.dat') $r
}

function Get-ExitWarning($Card,$Kind,$Target) {
    $changesDefault=($Kind -in 'Route','Routes','Recovery' -and
        @($Target.Values|Where-Object {$_ -match '^(0\.0\.0\.0/0|::/0|0\.0\.0\.0/1|128\.0\.0\.0/1|::/1|8000::/1)(\||$)'}).Count) -or
        ($Kind -eq 'Stack' -and $Target.Property -match '^Metric') -or ($Kind -eq 'Device' -and $Target.Control -in 'Power','Restart') -or
        ($Kind -in 'Address','Recovery' -and ($Target.Mode4 -or $Target.Mode6))
    if($changesDefault){return '可能改变默认出口、分流或远程连接，请先确认备用路径。'}
    return ''
}

# Only a read-only center session owns a single, lazily initialized helper.
# It runs a fixed read operation, never a script supplied by a request.
function Start-PageRead($Card,[ValidateSet('warm','routes','persistent')]$Job) {
    if(!$script:CenterReadSession){return}
    try {
        if(!$script:CenterHelper){
            $script:CenterHelper=[RunspaceFactory]::CreateRunspace()
            $script:CenterHelper.Open()
            $script:PageDefinitions=@(foreach($n in 'Get-OptionalNetRows','Get-FamilyRows','Select-SavedConfigurations','Test-SavedEntry','Invoke-AdapterNetsh'){
                (Get-Command $n -CommandType Function).ScriptBlock.Ast.Extent.Text
            }) -join [Environment]::NewLine
        }
        $code={
            param($Definitions,$Card,$Job)
            $ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
            if(!$global:PageLoaded){
                . ([scriptblock]::Create($Definitions))
                $global:PageLoaded=$true
            }
            $view=@{}
            switch($Job) {
                'warm' { [void](Get-Command Get-NetRoute) }
                'routes' {
                    [void](Get-FamilyRows $Card 4 route ActiveStore $view)
                    [void](Get-FamilyRows $Card 4 route PersistentStore $view)
                }
                'persistent' { $view.Present=Test-SavedEntry (Join-Path $env:WINDIR 'System32\netsh.exe') ([int]$Card.ifIndex) }
            }
            $view
        }
        $ps=[PowerShell]::Create();$ps.Runspace=$script:CenterHelper
        [void]$ps.AddScript($code.ToString(),$false).AddArgument($script:PageDefinitions).AddArgument($Card).AddArgument($Job)
        $handle=$ps.BeginInvoke()
        return @{Pipeline=$ps;Handle=$handle}
    } catch {
        if($ps){$ps.Dispose()}
        Write-Verbose 'The read-only helper could not be started. Use synchronous reads.'
    }
}
function Receive-PageRead($Task) {
    if(!$Task){return}
    try{
        $data=$Task.Pipeline.EndInvoke($Task.Handle)
        if(!$Task.Pipeline.HadErrors -and $data.Count -eq 1){return $data[0]}
    }catch{Write-Verbose 'Retrying the read on the main worker.'}
    finally{$Task.Pipeline.Dispose()}
}
function Get-PageAddress($Card,$Request) {
    if($script:CenterReadSession -and $Card.FastIdentity -and ('NetworkAddressDisplay' -as [type]) -and $Request.Fields.Capture -ne 'yes'){
        try{
            $screen=[NetworkAddressDisplay]::Read([guid]$Card.InterfaceGuid,[int]$Card.ifIndex,[string]$Card.Name)
            $screen.DisplayOnly=$true
            $result=Get-AddressSummary $Card $screen
            # Partial route data is sufficient for default gateways only.
            # Never share this view with the route editor, preview or write path.
            # An observed mismatch between stores, or a managed interface with no static
            # address, is a definitive keep result. Unknown states still use the full provider.
            if(($result.Fields.Mode4 -ne 'keep' -or $screen.KnownKeep4) -and $result.Fields.Dns4 -ne 'keep' -and
               ($screen.Absent6 -or (($result.Fields.Mode6 -ne 'keep' -or $screen.KnownKeep6) -and $result.Fields.Dns6 -ne 'keep'))){
                $result['Reader']='DisplayView'
                return $result
            }
        }catch{Write-Verbose 'The fast address view is unavailable. Using the complete provider.'}
    }
    $snapshot=@{MergeFamilies=$true}
    $job=Start-PageRead $Card routes
    if($job){
        try{
            [void](Get-ProtocolRows $Card IPv4 ActiveStore $snapshot)
            [void](Get-FamilyRows $Card 4 ip ActiveStore $snapshot)
            [void](Get-FamilyRows $Card 4 ip PersistentStore $snapshot)
            $snapshot.DnsRows=@(Get-DnsClientServerAddress -InterfaceIndex ([int]$Card.ifIndex) -ErrorAction Stop)
        }catch{Write-Verbose 'Partial reads will fall back to the per-family provider.'}
        finally{
            $r=Receive-PageRead $job
            if($r){foreach($k in $r.Keys){$snapshot[$k]=$r[$k]}}
        }
    }
    $data=Get-AddressSummary $Card $snapshot
    if($script:CenterReadSession -and $Request.DisplayGeneration -and $Request.Fields.Capture -ne 'yes'){
        $script:LastDisplay=@{Id=$Request.Id;Index=$Request.Index;Name=$Request.Name;Model=$Request.Model
            Epoch=$Request.DisplayGeneration;Age=[Diagnostics.Stopwatch]::StartNew();View=$snapshot}
    }
    $data
}
function Get-PageRoutes($Card,$Request) {
    $prev=$script:LastDisplay;$script:LastDisplay=$null
    $view=@{}
    $shared=$prev -and $Request.OnVisit -and $prev.Epoch -ceq $Request.DisplayGeneration -and $prev.Age.ElapsedMilliseconds -lt 1800 -and
       $prev.Id -ceq $Request.Id -and $prev.Index -eq $Request.Index -and $prev.Model -ceq $Request.Model -and $prev.Name -ceq $Request.Name
    if($shared){$view=$prev.View}
    if($script:CenterReadSession -and ('NetworkRouteDisplay' -as [type])){
        try{
            $groups=@{4=[Collections.Generic.List[object]]::new();6=[Collections.Generic.List[object]]::new()}
            foreach($row in [NetworkRouteDisplay]::Read([guid]$Card.InterfaceGuid,[int]$Card.ifIndex)){
                $groups[$row.Family].Add($row)
            }
            $view[([string]$Card.InterfaceGuid+'|route|ActiveStore')]=$groups
        }catch{Write-Verbose 'Using the full route provider for an unrecognized route.'}
    }
    $data=Get-RouteView $Card $view
    if($shared){$data.Info='复用了两秒内的路由信息，按 F5 可更新。'+$data.Info}
    $data
}

function Get-SnapshotCleanup($Request) {
    $days=Get-FixedNumber $Request.Fields.Days 0 36500 '保留天数'
    $size=Get-FixedNumber $Request.Fields.Limit 0 102400 '容量上限'
    if(!$days -and !$size){throw '请至少设置一项保留限制，填 0 表示不限。'}
    $cut=(Get-Date).AddDays(-$days)
    $list=Get-SnapshotList $Request.Id
    $total=[long]$list.Fields.Bytes
    $items=@()
    foreach($row in ($list.Items|Sort-Object {$_.Values.Stamp})){
        if($row.Values.Pinned -eq 'True' -or $row.Values.Type -ne 'Good'){continue}
        $date=[datetime]::ParseExact($row.Values.Stamp,'yyyy-MM-dd HH:mm:ss',[cultureinfo]::InvariantCulture)
        if(!($days -and $date -lt $cut) -and !($size -and $total -gt $size*1MB)){continue}
        $card=Get-CardSnapshot @{Token=$row.Token;Id=$Request.Id;Model=$Request.Model}
        if($card.Pinned -or $card.Kind -cne 'Good' -or $card.Time -cne $row.Values.Stamp){throw '快照标签已变化，请刷新后再试。'}
        $dir=Get-CenterPath 'network-snapshots' $row.Token
        if(@([IO.Directory]::GetFileSystemEntries($dir)|Where-Object {[IO.Path]::GetFileName($_) -cnotin 'title.dat','snapshot.dat'}).Count){throw '快照目录有其他内容，已停止清理。'}
        $items+=[ordered]@{Token=$row.Token;Title=$row.Title;Digest=(Get-CenterDigest $card)}
        $total-=[long]$row.Values.Bytes
    }
    if(!$items.Count){throw '没有符合条件的可清理快照。初始、手动和已固定的快照都保留。'}
    $stamp=Get-CenterDigest ([ordered]@{Id=$Request.Id;Days=$days;Limit=$size;Items=$items})
    if($Request.Mode -ceq 'Preview'){
        return @{Title='清理旧的可用快照';Info='只清理本卡未固定的自动可用快照，无法撤销。保留初始、手动、固定及未能核实的记录。'
            Detail="以下 $($items.Count) 份快照将被永久移除。预计保留约 $([math]::Round($total/1KB,1)) KiB。`r`n"+($items.Title -join [Environment]::NewLine)
            Command='仅处理列出的快照，不修改网络。';Stamp=$stamp;Reversible=$false}
    }
    if($Request.Mode -cne 'Apply' -or $Request.Stamp -cne $stamp){throw '快照已变化，请重新核对清理列表。'}
    $done=0
    try {
        foreach($item in $items){
            $dir=Get-CenterPath 'network-snapshots' $item.Token
            $r=Read-CenterRecord 'network-snapshots' $item.Token
            if($r.Pinned -or $r.Kind -cne 'Good' -or (Get-CenterDigest $r) -cne $item.Digest){throw '内容发生变化。'}
            [IO.File]::Delete([IO.Path]::Combine($dir,'title.dat'))
            [IO.File]::Delete([IO.Path]::Combine($dir,'snapshot.dat'))
            $done++
            [IO.Directory]::Delete($dir,$false)
        }
    }catch{throw "已清理 $done 份，后续清理停止。请刷新列表。$($_.Exception.Message)"}
    @{Status='已核实';Info="已清理 $done 份自动可用快照。";Updated=$true;Detail='初始、手动与固定记录均未清理。'}
}

function Get-CacheView($Request=$null) {
    $batch=$Request.Fields.Paging -ceq 'yes'
    if($batch -and $Request.Token){
        if(!$script:CacheView -or $script:CacheView.Token -cne $Request.Token -or
            [string]$script:CacheView.Next -cne $Request.Fields.Offset -or $script:CacheView.Age.ElapsedMilliseconds -gt 60000){throw '缓存读取已过期，请重新读取。'}
        $start=$script:CacheView.Next;$entries=$script:CacheView.Rows
    }else{
        $script:CacheView=$null
        if(!(Get-Command Get-DnsClientCache -ErrorAction SilentlyContinue)){throw '系统没有提供 DNS 缓存接口。'}
        $entries=@(Get-DnsClientCache -ErrorAction Stop)
        $start=0
        if($batch){$script:CacheView=@{Token=[guid]::NewGuid().ToString('N');Next=0;Rows=$entries;Age=[Diagnostics.Stopwatch]::StartNew()}}
    }
    $total=[math]::Min(12000,$entries.Count)
    $end=if(!$batch){$total}elseif(!$start){[math]::Min(256,$total)}else{[math]::Min(($start+1024),$total)}
    $items=@(for($i=$start;$i -lt $end;$i++){
        $e=$entries[$i];$name=if($e.Name){$e.Name}else{$e.Entry}
        $data=([string]$e.Data -replace '[\p{Cc}\p{Cf}]',' ')
        if($data.Length -gt 300){$data=$data.Substring(0,300)+'…'}
        New-CenterItem ("$name    $($e.Type)    $data    TTL $($e.TimeToLive) 秒") @{}
    })
    $token=''
    if($end -lt $total){$script:CacheView.Next=$end;$token=$script:CacheView.Token}else{$script:CacheView=$null}
    @{Info="读取到 $($entries.Count) 条，已加载 $end / $total 条，不写入日志。";Items=$items;Token=$token;Fields=@{Next=[string]$end;Total=[string]$total}}
}
function Invoke-CacheAction($Request) {
    if(!(Get-Command Clear-DnsClientCache -ErrorAction SilentlyContinue)){throw '系统没有提供缓存清理接口。'}
    $stamp=Get-CenterDigest 'Clear-DnsClientCache/2.2/local'
    if($Request.Mode -ceq 'Preview'){
        return @{Title='清空 DNS 缓存';Info='会清空整机的缓存，无法恢复。';Detail='包括未显示的记录，应用下次使用时会重新解析。不会修改 DNS 服务器。';Command='Clear-DnsClientCache';Reversible=$false;Stamp=$stamp}
    }
    if($Request.Mode -cne 'Apply' -or $Request.Stamp -cne $stamp){throw '请先预览清空缓存的范围。'}
    Clear-DnsClientCache -ErrorAction Stop
    @{Status='已核实';Updated=$true;Info='清空 DNS 缓存命令已成功执行。';Detail='应用可能立即写入新的记录，重新读取可查看当前缓存。'}
}

function Convert-DohTemplate($F) {
    $ip=Get-IpText $F.Resolver
    if($F.Rule -ceq 'absent'){return [ordered]@{Rule='absent';Resolver=$ip;Template='';Upgrade='';Fallback=''}}
    if($F.Rule -cne 'set'){throw '请选择模板操作。'}
    $plan=Convert-DohPlan $F
    $plan['Rule']='set';$plan
}
function Read-DohTemplate($F) {
    foreach($verb in 'Get','Add','Set','Remove'){
        if(!(Get-Command ($verb+'-DnsClientDohServerAddress') -ErrorAction SilentlyContinue)){throw '当前系统缺少完整的 DoH 模板管理接口。'}
    }
    $rows=@(Get-DnsClientDohServerAddress -ErrorAction Stop|Where-Object {([ipaddress]$_.ServerAddress).ToString() -ceq $F.Resolver})
    if(!$rows.Count){return Convert-DohTemplate @{Rule='absent';Resolver=$F.Resolver}}
    if($rows.Count -ne 1 -or $rows[0].DotHost -or $rows[0].DdrEnabled){throw '此模板有关联的加密设置或无法唯一识别，仅供查看。'}
    $plan=Get-DohEntry $rows[0];$plan['Rule']='set';$plan
}
function Set-DohTemplate($Target,$Previous,$Journal=$null) {
    $actual=Read-DohTemplate $Target
    if(!$Previous -or !(Test-Maps $actual $Previous)){throw '系统模板已改变，请重新预览。'}
    if($null -ne $Journal){$Journal.DohTemplate=$true}
    if($Target.Rule -eq 'absent'){
        Remove-DnsClientDohServerAddress -ServerAddress $Target.Resolver -Confirm:$false -ErrorAction Stop
    }else{
        $p=@{ServerAddress=$Target.Resolver;DohTemplate=$Target.Template;AutoUpgrade=($Target.Upgrade -ceq 'on');AllowFallbackToUdp=($Target.Fallback -ceq 'on');ErrorAction='Stop'}
        if($actual.Rule -eq 'absent'){Add-DnsClientDohServerAddress @p}
        else{Set-DnsClientDohServerAddress @p}
    }
}
function Convert-DotPlan($F) {
    if($F.Dot -cnotin 'yes','no'){throw '请明确启用或关闭 DoT。'}
    [ordered]@{Dot=$F.Dot}
}
function Invoke-DotCommand([ValidateSet('read','yes','no')]$Option) {
    $netsh=[IO.Path]::Combine([Environment]::SystemDirectory,'netsh.exe')
    $cmd=if($Option -eq 'read'){'dnsclient show global'}else{'dnsclient set global dot='+$Option}
    $info=[Diagnostics.ProcessStartInfo]::new($netsh,$cmd)
    $info.UseShellExecute=$false;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true;$info.CreateNoWindow=$true
    $info.StandardOutputEncoding=[Console]::OutputEncoding
    $p=[Diagnostics.Process]::Start($info)
    try{
        $output=$p.StandardOutput.ReadToEndAsync();$errors=$p.StandardError.ReadToEndAsync()
        if(!$p.WaitForExit(5000)){try{$p.Kill()}catch{};throw '读取或设置 DoT 超时，请核对系统现状。'}
        if($p.ExitCode -ne 0 -or $errors.Result.Trim()){throw '系统未提供此 DoT 接口，或策略不允许操作。'}
        $output.Result
    }finally{$p.Dispose()}
}
function Read-DotPlan {
    $output=Invoke-DotCommand read
    $m=[regex]::Matches($output,'(?im)^[ \t]*[^:\r\n：]*(?:\bDoT\b|DNS\s+over\s+TLS|通过\s*TLS\s*的\s*DNS)[^:：\r\n]*[:：][ \t]*(yes|no|enabled|disabled|已启用|已禁用|启用|禁用|是|否)[ \t]*\r?$')
    if($m.Count -ne 1){throw '无法唯一识别系统 DoT 状态，此版本仅可使用可识别的 DNS 接口。'}
    $v=if($m[0].Groups[1].Value -in 'yes','enabled','已启用','启用','是'){'yes'}else{'no'}
    Convert-DotPlan @{Dot=$v}
}
function Set-DotPlan($Target,$Previous,$Journal=$null) {
    $actual=Read-DotPlan
    if(!$Previous -or !(Test-Maps $actual $Previous)){throw 'DoT 策略已改变，请重新预览。'}
    if($null -ne $Journal){$Journal.Dot=$true}
    [void](Invoke-DotCommand $Target.Dot)
}
function Get-DotView {
    try{
        $p=Read-DotPlan
        $state=if($p.Dot -eq 'yes'){'启用'}else{'关闭'}
        @{Info="当前系统全局 DoT 为$state。";Fields=$p}
    }catch{@{Info='DoT 不可管理 · '+$_.Exception.Message;Fields=@{Dot='unknown'}}}
}

function Test-ProxyEndpoint([string]$Value,[switch]$Url) {
    if(!$Value -or $Value -match '[@\\\s?#\p{Cc}]'){throw '代理服务器格式无效或包含敏感字段。'}
    $address=$Value
    if($Url){$address=$Value -replace '^(https?|socks[45]h?)://','' -replace '/$',''}
    if($address -notmatch '^(?<host>\[[a-fA-F0-9:.]+\]|[A-Za-z0-9_.-]+):(?<port>[0-9]{1,5})$' -or
        [int]$Matches.port -lt 1 -or [int]$Matches.port -gt 65535){throw '代理地址应为无凭据的主机名或 IP 加端口。'}
    $server=$Matches.host
    if ($server.StartsWith('[')) {
        $ip=$null
        if (![ipaddress]::TryParse($server.Trim('[',']'),[ref]$ip) -or $ip.AddressFamily -ne 'InterNetworkV6') { throw '代理 IPv6 地址格式无效。' }
    } elseif ($server -match '^[0-9.]+$' -and [uri]::CheckHostName($server) -ne 'IPv4') { throw '代理 IPv4 地址格式无效。' }
    elseif ($server -match '^[0-9.]+$' -and ([ipaddress]$server).ToString() -cne $server) { throw '请填写完整的十进制 IPv4 地址。' }
}
function Convert-ProxyPlan($F) {
    if($F.Layer -cnotin 'User','Machine','Lan','Http'){throw '请选择代理作用范围。'}
    foreach($v in @($F.EnvValue,$F.Server,$F.Bypass,$F.Pac)){
        if(!$v){continue}
        if($v.Length -gt 2000 -or $v.Trim() -cne $v -or $v -match '[@\p{Cc}\p{Cf}]|(?:password|token|secret|api[_-]?key)\s*='){
            throw '检测到敏感或不支持的代理字段，不显示明文，也不能覆盖。'
        }
    }
    if($F.Layer -in 'User','Machine'){
        if($F.EnvName -cnotin 'HTTP_PROXY','HTTPS_PROXY','ALL_PROXY','NO_PROXY'){throw '请选择受支持的代理环境变量。'}
        if($F.EnvType -cnotin 'String','ExpandString','Absent'){throw '环境变量类型不受支持。'}
        $value=if($F.EnvType -eq 'Absent'){''}else{[string]$F.EnvValue}
        if($value){
            if($F.EnvName -ne 'NO_PROXY'){ Test-ProxyEndpoint $value -Url }
            elseif($value -notmatch '\A[0-9A-Za-z*,.<>\[\]:_\- /]+\z'){throw 'NO_PROXY 只接受主机、IP 与绕过列表。'}
        }
        return [ordered]@{Layer=$F.Layer;EnvName=$F.EnvName;EnvType=$F.EnvType;EnvValue=$value}
    }
    if($F.Manual -cnotin 'on','off'){throw '请选择是否使用手动代理。'}
    $server=[string]$F.Server;$bypass=[string]$F.Bypass
    if($F.Layer -eq 'Http' -and $F.Manual -eq 'off'){$server='';$bypass=''}
    if(!$server -and $F.Manual -eq 'on'){throw '开启代理时需要指定服务器和端口。'}
    if($server) {
        foreach($part in $server.TrimEnd(';').Split(';')){
            Test-ProxyEndpoint ($part -replace '^(http|https|ftp|socks)=','')
        }
    }
    if($bypass -and $bypass -notmatch '\A[0-9a-z*,.<>;\[\]:_\- /]+\z'){throw '不支持此绕过列表，已阻止写入。'}
    $map=[ordered]@{Layer=$F.Layer;Manual=$F.Manual;Server=$server;Bypass=$bypass}
    if($F.Layer -eq 'Lan'){
        if($F.AutoDetect -cnotin 'on','off' -or $F.UsePac -cnotin 'on','off'){throw '请选择自动检测和 PAC 设置。'}
        $uri=$null;$pac=[string]$F.Pac
        if($F.UsePac -eq 'on' -and !$pac){throw '请填写 PAC 地址。'}
        if($pac -and (![uri]::TryCreate($pac,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -notin 'http','https' -or !$uri.Host -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $pac -match '[\\\s]')){
            throw 'PAC 仅支持无凭据、无查询参数的 HTTP 或 HTTPS URL。'
        }
        $map['AutoDetect']=$F.AutoDetect;$map['UsePac']=$F.UsePac;$map['Pac']=$pac
        $map['Direct']=if($F.Direct -ceq 'off' -and ($F.Manual -eq 'on' -or $F.AutoDetect -eq 'on' -or $F.UsePac -eq 'on')){'off'}else{'on'}
    }
    $map
}
function Get-EnvironmentHive([string]$Layer,[switch]$Write) {
    if($Layer -eq 'User'){
        if($Write){return [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')}
        return [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment',$false)
    }
    if($Layer -ne 'Machine'){throw '未知环境变量范围。'}
    [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager\Environment',[bool]$Write)
}
function Read-ProxyPlan($F) {
    if($F.Layer -eq 'Lan'){
        $raw=[SystemProxy]::ReadLan()
        $flags=[int]$raw[0]
        if($flags -lt 1 -or $flags -gt 15){throw '系统代理状态不完整，仅供查看。'}
        return Convert-ProxyPlan @{Layer='Lan';Direct=if($flags -band 1){'on'}else{'off'};Manual=if($flags -band 2){'on'}else{'off'}
            AutoDetect=if($flags -band 8){'on'}else{'off'};UsePac=if($flags -band 4){'on'}else{'off'};Server=$raw[1];Bypass=$raw[2];Pac=$raw[3]}
    }
    if($F.Layer -eq 'Http'){
        $raw=[SystemProxy]::ReadHttp()
        if($raw[0] -notin '1','3' -or ($raw[0] -eq '1' -and ($raw[1] -or $raw[2]))){throw '系统 WinHTTP 默认策略无法完整还原。'}
        return Convert-ProxyPlan @{Layer='Http';Manual=if($raw[0] -eq '3'){'on'}else{'off'};Server=$raw[1];Bypass=$raw[2]}
    }
    $key=Get-EnvironmentHive $F.Layer
    try{
        $kind='Absent';$value=''
        if($key -and $key.GetValueNames() -contains $F.EnvName){
            $kind=[string]$key.GetValueKind($F.EnvName)
            $value=$key.GetValue($F.EnvName,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if($null -eq $value -or $value -isnot [string]){throw '环境变量类型不支持。'}
        }
        Convert-ProxyPlan @{Layer=$F.Layer;EnvName=$F.EnvName;EnvType=$kind;EnvValue=$value}
    }finally{if($key){$key.Dispose()}}
}
function Set-ProxyPlan($Target,$Previous,$Journal=$null) {
    $t=Convert-ProxyPlan $Target
    if(!$Previous -or !(Test-Maps $Previous (Read-ProxyPlan $t))){throw '代理设置已由其他程序更改，已停止写入。'}
    switch($t.Layer){
        'Lan' {
            $flags=[int]($t.Direct -eq 'on')+2*[int]($t.Manual -eq 'on')+4*[int]($t.UsePac -eq 'on')+8*[int]($t.AutoDetect -eq 'on')
            if($null -ne $Journal){$Journal.Proxy=$true}
            [SystemProxy]::WriteLan($flags,$t.Server,$t.Bypass,$t.Pac)
        }
        'Http'{ if($null -ne $Journal){$Journal.Proxy=$true};[SystemProxy]::WriteHttp(($t.Manual -eq 'on'),$t.Server,$t.Bypass) }
        default {
            $key=Get-EnvironmentHive $t.Layer -Write
            try{
                if(!$key){throw '无法取得环境变量写入权限。'}
                if($null -ne $Journal){$Journal.Proxy=$true}
                if($t.EnvType -eq 'Absent'){$key.DeleteValue($t.EnvName,$true)}
                else{$key.SetValue($t.EnvName,$t.EnvValue,[Microsoft.Win32.RegistryValueKind]$t.EnvType)}
            }finally{if($key){$key.Dispose()}}
            [SystemProxy]::EnvironmentChanged()
        }
    }
}

function Get-LocalProxyHints {
    # Never invoke git, npm, pip, a shell or a script from a user's PATH.
    $homePath=[Environment]::GetFolderPath('UserProfile')
    $paths=[ordered]@{
        Git=@("$homePath\.gitconfig","$homePath\.config\git\config","$env:ProgramFiles\Git\etc\gitconfig")
        npm=@("$homePath\.npmrc","$env:APPDATA\npm\etc\npmrc")
        pip=@("$homePath\pip\pip.ini","$env:APPDATA\pip\pip.ini","$env:ProgramData\pip\pip.ini")
    }
    foreach($program in $paths.Keys){
        $hits=0;$skips=0
        foreach($file in $paths[$program]){
            if($file -notmatch '^[A-Za-z]:\\'){continue}
            try{
                $item=[IO.FileInfo]::new($file)
                if([IO.DriveInfo]::new($item.FullName.Substring(0,3)).DriveType -ne 'Fixed'){continue}
                if(!$item.Exists){continue}
                if($item.Length -gt 1048576 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){$skips++;continue}
                foreach($line in [IO.File]::ReadLines($file)){
                    if($line -match '^\s*(?:(?:http|https|all)[._-]?)?proxy\s*[=:]\s*\S'){$hits++;break}
                }
            }catch{$skips++}
        }
function Get-ProxyEndpoints([string]$Text) {
    foreach($m in [regex]::Matches($Text,'(?i)(?:^|//|=|;|\s)(127(?:\.\d+){3}|localhost|\[[a-f0-9:.]+\]):(\d{1,5})\b')){
        $server=$m.Groups[1].Value;$port=[int]$m.Groups[2].Value
        $ip=$null
        if($port -lt 1 -or $port -gt 65535){continue}
        if($server -ieq 'localhost' -or ([ipaddress]::TryParse($server.Trim('[',']'),[ref]$ip) -and [ipaddress]::IsLoopback($ip))){
            [pscustomobject]@{Server=$server;Port=$port}
        }
    }
}
        $mark=if($hits){'检出独立代理配置，请在应用内核实。'}elseif($skips){'有文件无法核实。'}else{'在常见配置文件中未检出代理。'}
        "$program    $mark"
    }
}
function Test-LocalProxyListener([string]$Server,[int]$Port,$Endpoints) {
    $hosts=if($Server -ieq 'localhost'){'127.0.0.1','::1'}else{([ipaddress]$Server.Trim('[',']')).ToString()}
    foreach($addr in $hosts){
        $any=if($addr.Contains(':')){'::'}else{'0.0.0.0'}
        foreach($entry in $Endpoints){
            if ($entry.Port -eq $Port -and $entry.Address.ToString() -in $addr,$any) {return $true}
        }
    }
    return $false
}
function Get-ProxyView {
    $rows=@();$notes=@();$ports=@()
    foreach($layer in 'Lan','Http','User','Machine'){
        $keys=if($layer -in 'User','Machine'){'HTTP_PROXY','HTTPS_PROXY','ALL_PROXY','NO_PROXY'}else{'-'}
        foreach($key in $keys){
            $label=switch($layer){'Lan'{'Windows 用户代理 / PAC'} 'Http'{'WinHTTP 默认静态代理'} 'User'{'用户 · '+$key} 'Machine'{'系统 · '+$key}}
            try {
                $v=Read-ProxyPlan @{Layer=$layer;EnvName=$key}
                $mark=if($v.Layer -in 'User','Machine'){if($v.EnvType -eq 'Absent'){'未设置'}else{'已设置'}}else{
                    @(
                        if($v.Manual -eq 'on'){'手动'}else{'未启用手动'}
                        if($v.AutoDetect -eq 'on'){'自动检测'}
                        if($v.UsePac -eq 'on'){'PAC'}
                    ) -join ' · '
                }
                $row=New-CenterItem ($label+'    '+$mark) $v (Format-ChangeMap $v)
                $row|Add-Member NoteProperty Meta @{Revision=(Get-CenterDigest $v)}
                $rows+=$row
                $values=@()
                if($v.Manual -eq 'on'){$values+=$v.Server}
                if($v.UsePac -eq 'on'){$values+=$v.Pac}
                if($v.EnvValue -and $key -ne 'NO_PROXY'){$values+=$v.EnvValue}
                foreach($s in $values){
                    $ports+=@(Get-ProxyEndpoints $s)
                }
            } catch { $rows+=New-CenterItem ($label+'    只读 · 未核实') @{} '存在敏感值、非标准格式或系统未提供接口。此项不显示原值，也不能写入。' }
        }
    }
    if($ports.Count){
        try{
            $open=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
            $missing=@($ports|Where-Object {!(Test-LocalProxyListener $_.Server $_.Port $open)}|ForEach-Object {$_.Server+':'+$_.Port}|Sort-Object -Unique)
            if($missing.Count){$notes+='可能的残留代理 · 本机 TCP 地址 '+($missing -join '、')+' 未找到同地址族的监听。'}
            else{$notes+='本地代理端口有监听，不代表能够转发。'}
        }catch{$notes+='未核实本机端口监听。'}
    }else{$notes+='已识别的代理中未发现启用的显式本机端口。'}
    $notes+=@(Get-LocalProxyHints)
    $notes+='只读检查常见路径，不展开应用的 include、项目和虚拟环境覆盖规则。'
    @{Items=$rows;Detail=($notes -join [Environment]::NewLine);Info='选择一项进行修改。敏感值和无法识别的设置已隐藏。'}
}

function Convert-BindingPlan($F) {
    if($F.Binding6 -cnotin 'on','off'){throw '请选择 IPv6 绑定状态。'}
    [ordered]@{Binding6=$F.Binding6}
}
function Get-BindingRow($Card) {
    $b=Find-IPBinding $Card @(Get-DeviceBindings $Card -TargetOnly) ms_tcpip6
    if($b.Enabled -isnot [bool]){throw '无法确认 IPv6 绑定，请核对设备。'}
    $b
}
function Read-BindingPlan($Card) {
    [ordered]@{Binding6=if((Get-BindingRow $Card).Enabled){'on'}else{'off'}}
}
function Set-BindingPlan($Card,$Target,$Previous,$Journal=$null) {
    Assert-CenterDevice $Card
    $binding=Get-BindingRow $Card
    if(!$Previous -or ($Previous.Binding6 -eq 'on') -ne $binding.Enabled){throw 'IPv6 绑定已变化。'}
    $enable=$Target.Binding6 -ceq 'on'
    if($null -ne $Journal){$Journal.Binding=$true}
    Set-IPv6Binding $binding $enable
    [void](Wait-IPv6Binding $Card $enable)
}
function Convert-BundleSteps($Request) {
    $inputSteps=@($Request.Steps)
    if(!$inputSteps.Count -or $inputSteps.Count -gt 24){throw '一次组合允许 1 至 24 个步骤。'}
    $seen=@{};$v6=@{};$binding=@{};$gateways=@{};$defaultRoutes=@{};$stepNo=0;$addresses=@{}
    foreach($item in $inputSteps){
        $stepNo++
        if($item.Kind -cnotin 'Address','Stack','Route','Routes','Proxy','Binding','Driver','Domain'){throw "第 $stepNo 步不支持放入组合。"}
        $kind=[string]$item.Kind
        $id='';$idx='';$name='';$model=''
        if($kind -notin 'Proxy','Domain'){
            $id=([guid]$item.Id).ToString('D')
            $idx=[string]$item.Index;$name=[string]$item.Name;$model=[string]$item.Model
            if(!$name -or !$model -or $idx -notmatch '^[1-9][0-9]*$'){throw "第 $stepNo 步网卡信息不完整。"}
        }
        $f=Convert-CenterTarget $kind (Convert-FieldMap $item.Fields)
        $parts=@()
        switch($kind){
            'Address'{
                foreach($family in 4,6){
                    if($f."Mode$family"){$gateways["$id-$family"]=$true;$parts+="Mode$family"}
                    foreach($hostEntry in (Split-AddressList $f."Ip$family")){
                        $ip=$hostEntry.Split('/')[0]
                        if ($addresses.ContainsKey($ip)){ throw "第 $stepNo 步与第 $($addresses[$ip]) 步重复设置静态 IP $ip。请核对网卡和地址。" }
                        $addresses[$ip]=$stepNo
                    }
                    if($f."Dns$family"){$parts+="Dns$family"}
                }
            }
            'Stack' {
                if($f.Property -cnotmatch '^(Metric|Mtu|Dns|Host|Forward)[46]$'){throw '组合不支持此协议项。'}
                $parts+=$f.Property
            }
            'Binding'{$parts+='Binding';$binding[$id]=$true}
            'Driver'{
                if(!(Test-VlanProperty $f.Property)){throw '组合仅接受由驱动支持的 VLAN 属性。'}
                $parts+='Vlan'
            }
            'Domain'{$parts+=('Domain-'+$f.Domain)}
            'Proxy'{$parts+=('Proxy-'+$f.Layer+'-'+$f.EnvName)}
        }
        if($kind -in 'Route','Routes'){
            $lines=if($kind -eq 'Route'){@(Get-RouteLine $f)}else{$f.Values}
            foreach($line in $lines){
                $r=Convert-RouteEntry $line
                $family=if($r.Dest.Contains(':')){6}else{4}
                if($family -eq 6){$v6[$id]=$true}
                if($r.Dest.EndsWith('/0')){$defaultRoutes["$id-$family"]=$true}
                $parts+=('Route-'+$r.Dest+'-'+$r.Hop)
            }
        }
        foreach($part in $parts){
            $key=$id+'-'+$part
            if($seen[$key]){throw "第 $stepNo 步与第 $($seen[$key]) 步重复设置同一项目。"}
            if($part -match '^(Mode|Dns|Mtu|Metric|Forward|Host)6$'){$v6[$id]=$true}
            $seen[$key]=$stepNo
        }
        [pscustomobject][ordered]@{Mode='Preview';Kind=$kind;Id=$id;Name=$name;Index=$idx;Model=$model;Fields=$f;InspectAddress=$true}
    }
    foreach($key in $gateways.Keys){if($defaultRoutes[$key]){throw '同一网卡的默认路由和地址网关不能由两个步骤同时管理。'}}
    foreach($key in $binding.Keys){if($v6[$key]){throw '变更 IPv6 绑定时不能同时改写本卡 IPv6 参数，请分开核实。'}}
}
function Get-BundleList([switch]$Summary) {
    $items=@();$skipped=0
    foreach($folder in (Get-RecordFolders 'network-groups')){
        try{
            $record=Read-CenterRecord 'network-groups' $folder.Name
            $steps=@(Convert-BundleSteps $record)
            $row=New-CenterItem $record.Label @{} ("$($steps.Count) 个步骤 · "+$record.Time) $record.Token
            $meta=@{Kind='Bundle';Group=[string]$record.Group;Favorite=[string]$record.Favorite;Hotkey=[string]$record.Hotkey;Revision=(Get-CenterDigest $record)}
            if(!$Summary){$meta.Steps=ConvertTo-Json -InputObject $steps -Depth 8 -Compress}
            $row|Add-Member NoteProperty Meta $meta
            $items+=$row
        }catch{$skipped++}
    }
    @{Info="本机保存了 $($items.Count) 个组合。$skipped 份记录未能核实。";Items=$items}
}
function Save-BundleRecord($Request) {
    $name=([string]$Request.Label).Trim()
    if($name -notmatch '\A[^\x00-\x1f]{1,48}\z'){throw '请填写 1 至 48 字的组合名称。'}
    if($Request.Token){
        $old=Read-CenterRecord 'network-groups' $Request.Token
        if(!$Request.Revision -or (Get-CenterDigest $old) -cne $Request.Revision){throw '组合方案已变化，请重新载入。'}
        $dir=Get-CenterPath 'network-groups' $Request.Token
        if($Request.Mode -ceq 'Delete'){
            if($old.Label -cne $name){throw '组合名称与编号不同。'}
            [IO.File]::Delete([IO.Path]::Combine($dir,'group.dat'));[IO.Directory]::Delete($dir,$false)
            return @{Info='已移除本地组合，未修改网络。'}
        }
    }
    if($Request.Mode -cne 'Save'){throw '组合操作无效。'}
    $steps=@(Convert-BundleSteps $Request)
    $list=(Get-BundleList -Summary).Items
    if(@($list|Where-Object {$_.Title -eq $name -and $_.Token -cne $Request.Token}).Count){throw '同名组合已存在。'}
    $group=([string]$Request.Group).Trim();$favorite=[string]$Request.Favorite;$key=[string]$Request.Hotkey
    if($group -match '[\x00-\x1f]' -or $group.Length -gt 32 -or $favorite -cnotin '','yes','no'){throw '请核对组合分类和收藏标记。'}
    if($key){
        if($key -cnotmatch '\A[1-9]\z'){throw '组合快捷键必须是数字 1 至 9。'}
        if(@($list|Where-Object {$_.Token -cne $Request.Token -and $_.Meta.Hotkey -ceq $key}).Count -or
            @((Get-ConfigList 'network-profiles').Items|Where-Object {$_.Meta.Hotkey -ceq $key}).Count){throw '此快捷键已用于其他方案。'}
    }
    if(!$Request.Token){$dir=New-RepairDirectory $toolDirectory 'network-groups'}
    $token=[IO.Path]::GetFileName($dir)
    $data=[ordered]@{Version=2;Branch='network-groups';Token=$token;Label=$name;Time=(Get-Date -Format 'yyyy-MM-dd HH:mm:ss');Steps=$steps;Group=$group;Favorite=$favorite;Hotkey=$key}
    $path=Join-Path $dir 'group.dat'
    if($Request.Token){Update-CenterFile $path $data}else{Protect-CenterRecord $path $data}
    @{Token=$token;Stamp=(Get-CenterDigest $data);Info='已加密保存组合，未改动当前配置。'}
}
function Resolve-BundlePlan($Request,[switch]$Rule) {
    $undo=$Request.Kind -ceq 'GroupUndo'
    $steps=if($Rule){@(Get-RuleSteps $Request)}elseif($undo){@(Get-UndoGroupSteps $Request)}else{@(Convert-BundleSteps $Request)}
    $steps=@($steps)
    if(!$Rule -and !$undo -and $Request.Token){
        $record=Read-CenterRecord 'network-groups' $Request.Token
        if($Request.Revision -cne (Get-CenterDigest $record)){throw '组合方案已更新，请重新载入。'}
    }
    # Scope is exactly one preview. Each adapter gets its own provider and route indexes.
    # The apply loop always re-resolves each step without these caches.
    $bundleViews=@{}
    $plans=@();$summaries=@();$warnings=@();$i=0
    foreach($s in $steps){
        $i++
        try{$p=Resolve-CenterPlan $s -AllowSame -BundleViews $bundleViews}
        catch{throw "第 $i 步 · $($_.Exception.Message)"}
        if(!$p.Reversible){throw '不可回滚的步骤不能放入组合。'}
        $plans+=$p
        $prefix="第 $i 步 · "+$p.Title+' · '+$p.Label
        if($p.Unchanged){$summaries+=$prefix+'    已符合，跳过'}
        else{
            $summaries+=($prefix+[Environment]::NewLine+$p.Summary+[Environment]::NewLine+$p.Caution)
            if($p.Caution){$warnings+=$p.Caution}
        }
    }
    foreach ($view in $bundleViews.Values) { Assert-CenterDevice $view.Card }
    $changed=@($plans|Where-Object {!$_.Unchanged})
    $conditions=if($Rule){Get-RuleConditions $Request $plans}else{@{}}
    if(!$Rule -and !$changed.Count){throw '所有步骤均已符合目标，不需要写入。'}
    $stamp=Get-CenterDigest ([ordered]@{Steps=@($plans.Stamp);Seconds=(Get-DecisionSeconds $Request);Check=[string]$Request.CheckTarget;Token=[string]$Request.Token})
    $impact=if($changed.Count){Get-BundleImpact $changed}
    if($impact){$summaries=@($impact)+$summaries}
    [pscustomobject]@{Conditions=$conditions;Steps=$steps;Plans=$plans;Changed=$changed;Stamp=$stamp;Summary=($summaries -join ([Environment]::NewLine+[Environment]::NewLine))}
}
function Get-BundlePreview($Request){
    $plan=Resolve-BundlePlan $Request
    $title=if($Request.Kind -ceq 'GroupUndo'){'整组撤销 · 按原步骤逆序'}else{'组合方案'}
    $fields=@{}
    foreach($p in $plan.Changed){
        $pending=Get-HardwareReview $p -Pending
        if($pending){$fields.HardwareReview=$pending;break}
    }
    @{Title=$title;Info="将执行 $($plan.Changed.Count) / $($plan.Plans.Count) 步。先逐项备份，再依次写入。失败或超时按相反顺序尝试恢复，外部冲突会保留。"
        Command='同一写入锁 · 一次确认 · 逐步复查';Stamp=$plan.Stamp;Reversible=$true;Detail=$plan.Summary;Fields=$fields}
}

function Invoke-BundleTransaction($Request) {
    $auto=$Request.Kind -ceq 'RuleApply'
    if($auto){
        Assert-RuleApproval $Request
        if((Get-ReviewTotals -Verify).Review){throw '存在未核实操作，停止自动执行。'}
        Assert-RuleHistory $Request
    }elseif($Request.RuleKey){throw '手动组合不能使用自动执行权限。'}
    $group=Resolve-BundlePlan $Request -Rule:$auto
    if($auto){
        if(!$group.Changed.Count){throw '方案已符合，不重复写入。'}
        $numbers=@(for($j=0;$j -lt $group.Plans.Count;$j++){if(!$group.Plans[$j].Unchanged){$j+1}})
    }
    if(!$Request.Stamp -or $Request.Stamp -cne $group.Stamp){throw '组合内容、网卡或原值已改变，请重新预览。'}
    foreach($change in $group.Changed){
        if($change.Kind -in 'Wifi','Driver'){Assert-HardwareApproval $change.Kind $change.After $change.Card}
    }
    $id='组合 '+[guid]::NewGuid().ToString('N')
    $entries=@();$kept=$false;$failed='';$warning=@();$rollbackErrors=@();$closeErrors=@()
    $cards=@($group.Changed|Where-Object {$_.Card}|Group-Object Id|ForEach-Object {$_.Group[0].Card})
    try{
        if($Request.RecordGood){
            foreach($card in $cards){
                try{[void](Write-DeviceSnapshot $card Initial)}catch{$warning+='部分初始快照未能另存，已单独备份本次涉及的原值。'}
            }
        }
        for($i=0;$i -lt $group.Plans.Count;$i++){
            $plan=$group.Plans[$i]
            if($plan.Unchanged){continue}
            if($auto){
                $plan|Add-Member NoteProperty RuleInfo @{Key=$Request.RuleKey;Run=$Request.RuleRun;First=(!$Request.RuleProof)
                    Profile=$Request.Token;Revision=$Request.Revision;Stamp=$group.Stamp;Members=($numbers -join ',')}
            }
            $e=New-ChangeBackup $plan ($id+' / '+($i+1)) $group.Changed.Count
            $e|Add-Member NoteProperty Step $group.Steps[$i]
            $entries+=$e
        }
        if($auto){
            $members=@($entries|ForEach-Object Token)
            foreach($entry in $entries){$entry.Receipt['Members']=$members}
        }
        # No mutation until every affected step has a verified, persistent backup.
        foreach($e in $entries){
            $p=$e.Plan
            $fresh=Resolve-CenterPlan $e.Step -AllowSame
            if($fresh.Stamp -cne $p.Stamp -or $e.Receipt.Hash -cne (Get-RepairDigest $e.File)){throw '组合执行中原值或备份已改变。'}
            Limit-WriteScope $p
            if($auto){Assert-RuleApproval $Request}
            [void](Write-CenterState $p.Kind $p.Card $p.After $p.Before -Journal $p.Journal)
            $e.Attempted=$p.Journal.Count -gt 0
            if(!$e.Attempted){throw '写入前组合目标已变化，请重新预览。'}
            Assert-ChangeResult $p $p.After
            $e.Verified=$true
        }
        foreach($p in $group.Plans){if($auto -or $p.Unchanged){Assert-ChangeResult $p $p.After}}
        if($auto){Assert-RuleApproval $Request}
        if(Wait-CenterDecision '已读回组合的各项结果。请检查业务连接与出口。' (Get-DecisionSeconds $Request)){
            foreach($p in $group.Plans){Assert-ChangeResult $p $p.After}
            if($auto){Assert-RuleApproval $Request;Assert-RuleHistory $Request}
            foreach($e in $entries){$e.Receipt.Outcome='已核实'}
            $kept=$true
        }
    }catch{$failed=$_.Exception.Message}
    finally{
        if(!$kept){
            for($i=$entries.Count-1;$i -ge 0;$i--){
                $e=$entries[$i]
                $e.Receipt.Reason=$failed
                $e.Attempted=$e.Plan.Journal.Count -gt 0
                if(!$e.Attempted){continue}
                try{
                    Restore-CenterPlan $e.Plan -Verified:$e.Verified
                    $e.Receipt.Outcome=if($failed){'异常已回滚'}else{'已回滚'}
                }catch{
                    $msg=$e.Token+' · '+$_.Exception.Message
                    $rollbackErrors+=$msg;$e.Receipt.Reason+=' '+$msg;$e.Receipt.Outcome='需手动复查'
                }
            }
        }
        foreach($e in $entries){
            try{Complete-ChangeBackup $e}catch{$closeErrors+=$e.Token}
        }
    }
    $status=if($kept){'已核实'}else{'已回滚'}
    if ($kept -and $closeErrors.Count) {
        $status='配置已生效，结果记录保存失败'
        $warning+='已读回并确认保留，请勿重复应用。请在备份与还原中复核回执 · '+($closeErrors -join '、')
    } elseif($failed -or $rollbackErrors.Count -or $closeErrors.Count){
        if($rollbackErrors.Count){$status='需手动复查';$failed+=' 还原未核实 · '+($rollbackErrors -join '；')}
        elseif(!@($entries|Where-Object Attempted).Count){$status='写入前停止'}
        if($closeErrors.Count){$failed+=' 完成回执无法保存 · '+($closeErrors -join '、')}
        throw "$id · $status · $failed"
    }
    if($kept -and $Request.RecordGood){
        foreach($card in $cards){
            try{[void](Write-DeviceSnapshot (Get-CenterDevice $card.InterfaceGuid) Good)}catch{$warning+='部分可用快照未能另存。'}
        }
    }
    @{Status=$status;Token=[string]$entries[0].Token;Info=("$id · $status。"+(($warning|Select-Object -Unique) -join ' '));Updated=$true;Detail=($group.Summary+[Environment]::NewLine+'备份编号    '+($entries.Token -join '、'))}
}

function Get-InterfaceOptionNames {
    [ordered]@{
        Suffix='连接专用 DNS 后缀';RegisterThisConnectionsAddress='将本连接地址注册到 DNS';UseSuffixWhenRegistering='注册时使用连接后缀'
        RouterDiscovery='IPv6 路由器发现';Neighbor4='IPv4 邻居不可达检测';Neighbor6='IPv6 邻居不可达检测'
        WakeOnMagicPacket='魔术包唤醒';WakeOnPattern='匹配模式唤醒';SelectiveSuspend='选择性挂起'
        DeviceSleepOnDisconnect='断开连接时休眠';ArpOffload='ARP 卸载';NSOffload='邻居请求卸载'
    }
}
function Convert-InterfaceOption($F) {
    $name=[string]$F.Property;$value=[string]$F.Value
    if($name -cnotin (Get-InterfaceOptionNames).Keys){throw '请选择受支持的接口属性。'}
    if($name -eq 'Suffix'){
        if($value.Length -gt 253 -or ($value -and $value -cnotmatch '\A[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*\z')){throw '后缀应为有效 DNS 名称，留空表示恢复自动获取。'}
        $value=$value.ToLowerInvariant()
    } elseif($name -eq 'RouterDiscovery'){
        if($value -cnotin 'Enabled','Disabled','ControlledByDHCP'){throw '路由发现设置无效。'}
    } elseif($value -cnotin 'Enabled','Disabled'){throw '此项不支持更改或无法还原。'}
    [ordered]@{Property=$name;Value=$value}
}
function Read-InterfaceOption($Card,$F,$View=@{}) {
    $k=$F.Property
    if($k -in 'Suffix','RegisterThisConnectionsAddress','UseSuffixWhenRegistering'){
        if($View.DnsError){throw $View.DnsError}
        if(!$View.Dns){
            try{
                $d=@(Get-DnsClient -InterfaceIndex $Card.ifIndex -ErrorAction Stop)
                if($d.Count -ne 1 -or $d[0].InterfaceAlias -cne $Card.Name){throw '无法核实 DNS 客户端接口。'}
                $View.Dns=$d[0]
            }catch{$View.DnsError=$_.Exception.Message;throw}
        }
        if($k -eq 'Suffix'){
            $path='HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\'+([guid]$Card.InterfaceGuid).ToString('B')
            $value=[string](Get-ItemProperty -LiteralPath $path -ErrorAction Stop).Domain
            if($value -and $value -ne $View.Dns.ConnectionSpecificSuffix){throw '当前 DNS 后缀和持久设置不一致。'}
        }else{
            $raw=$View.Dns.$k
            if($raw -isnot [bool]){throw '无法核实 DNS 注册选项。'}
            $value=if($raw){'Enabled'}else{'Disabled'}
        }
    }elseif($k -in 'RouterDiscovery','Neighbor4','Neighbor6'){
        $family=if($k -eq 'Neighbor4'){4}else{6}
        $property=if($k -eq 'RouterDiscovery'){'RouterDiscovery'}else{'NeighborUnreachabilityDetection'}
        $value=[string](Get-FamilyInterface $Card $family $View).$property
        $stored=@(Get-ProtocolRows $Card "IPv$family" PersistentStore $View)
        if(!$value -or $stored.Count -ne 1 -or $value -cne [string]$stored[0].$property){
            $activeText=if($value){Get-StackText $k $value}else{'未返回'}
            $savedText=if($stored.Count -eq 1 -and $stored[0].$property){Get-StackText $k $stored[0].$property}else{'未返回唯一值'}
            throw "活动配置 $activeText，持久配置 $savedText。未核实两者一致，仅供查看。"
        }
    } else {
        # One missing provider must not cause six failing CIM calls on a single page.
        if($View.PowerError){throw $View.PowerError}
        if(!$View.Power){
            try{
                $p=@(Get-OptionalNetRows {Get-NetAdapterPowerManagement -Name ([Management.Automation.WildcardPattern]::Escape($Card.Name)) -IncludeHidden -ErrorAction Stop} | Where-Object Name -ceq $Card.Name)
                if($p.Count -ne 1){throw '此网卡不提供可核实的电源参数。'}
                $View.Power=$p[0]
            }catch{$View.PowerError=$_.Exception.Message;throw}
        }
        $value=[string]$View.Power.$k
    }
    Convert-InterfaceOption @{Property=$k;Value=$value}
}
function Write-InterfaceOption($Card,$Target,$Previous,$Journal) {
    $target=Convert-InterfaceOption $Target
    $view=@{}
    $current=Read-InterfaceOption $Card $target $view
    Assert-ExpectedValue $current $Previous '网卡选项'
    Assert-CenterDevice $Card
    $k=$target.Property;$v=$target.Value
    $argsMap=@{ErrorAction='Stop'}
    if($k -eq 'Suffix'){
        if($v){$argsMap.ConnectionSpecificSuffix=$v}else{$argsMap.ResetConnectionSpecificSuffix=$true}
    }elseif($view.Dns){$argsMap[$k]=($v -eq 'Enabled')}
    elseif($view.Power){$argsMap[$k]=$v}
    else{
        $argsMap.InterfaceIndex=[int]$Card.ifIndex
        $argsMap.AddressFamily=if($k -eq 'Neighbor4'){'IPv4'}else{'IPv6'}
        $key=if($k -eq 'RouterDiscovery'){'RouterDiscovery'}else{'NeighborUnreachabilityDetection'}
        $argsMap[$key]=$v
    }
    if($null -ne $Journal){$Journal.AdapterOptions=$true}
    if($view.Dns){Set-DnsClient -InputObject $view.Dns @argsMap}
    elseif($view.Power){Set-NetAdapterPowerManagement -InputObject $view.Power -NoRestart @argsMap}
    else{Set-NetIPInterface @argsMap}
}
function Get-InterfaceOptions($Card) {
    $view=@{MergeFamilies=$true};$names=Get-InterfaceOptionNames
    $items=@(foreach($k in $names.Keys){
        try{
            $v=Read-InterfaceOption $Card @{Property=$k} $view
            $options=if($k -eq 'Suffix'){@()}elseif($k -eq 'RouterDiscovery'){'Enabled','Disabled','ControlledByDHCP'}else{'Enabled','Disabled'}
            $text=if(!$v.Value){'自动'}elseif($k -eq 'Suffix'){$v.Value}else{Get-StackText $k $v.Value}
            New-CenterItem ($names[$k]+'    ·    '+$text) $v ('当前值    '+$text) '' @($options)
        }catch{New-CenterItem ($names[$k]+'    ·    只读') @{} ($names[$k]+'    ·    '+$_.Exception.Message)}
    })
    $detail=@()
    if($view.Dns){$detail+='当前 DNS 后缀    '+[string]$view.Dns.ConnectionSpecificSuffix}
    try {
        $c=Get-CimInstance -ClassName Win32_NetworkAdapterConfiguration -Filter ('InterfaceIndex='+[int]$Card.ifIndex) -ErrorAction Stop |
            Where-Object { $_.SettingID -and [guid]$_.SettingID -eq [guid]$Card.InterfaceGuid }
        if($c.DHCPEnabled){$detail+='DHCP 租约    '+$c.DHCPLeaseObtained+'  →  '+$c.DHCPLeaseExpires}
        else{$detail+='未检测到可读取的 DHCP 租约。'}
    }catch{$detail+='DHCP 租约未能核实。'}
    try {
        $ipv6=Get-FamilyInterface $Card 6 $view
        $detail+='IPv6 路由发现    '+$ipv6.RouterDiscovery+'    托管地址配置    '+$ipv6.ManagedAddressConfiguration+'    其他有状态配置    '+$ipv6.OtherStatefulConfiguration
    }catch{$detail+='IPv6 自动配置状态不可用。'}
    $detail+='RSS、RSC、LSO、校验和卸载、链路速率及双工模式请在驱动属性中查看实际可用值。'
    @{Items=$items;Info='仅开放能核对原值的选项，电源设置不自动重启网卡。';Detail=($detail -join [Environment]::NewLine)}
}

function Get-BundleMatch([string]$Token='', [string]$Revision='') {
    # Use a single inventory per adapter for this read. Neither the preview nor the write can reuse it.
    $views=@{};$lines=@();$matched=@();$verified=0;$skipped=0
    $folders=if($Token){@{Name=$Token}}else{Get-RecordFolders 'network-groups'}
    foreach($folder in $folders){
        try{
            $stored=Read-CenterRecord 'network-groups' $folder.Name
            if($Token -and (!$Revision -or $Revision -cne (Get-CenterDigest $stored))){throw '所选组合已有变化，请重新读取。'}
            $steps=@(Convert-BundleSteps $stored)
        }catch{if($Token){throw};$skipped++;continue}
        $verified++;$same=0;$i=0
        try{
            foreach($step in $steps){
                $i++;$step.Index='';$step.InspectAddress=$false
                if(Resolve-CenterPlan $step -AllowSame -BundleViews $views -CompareOnly){$same++}
            }
            $text=$stored.Label+" · $same / $($steps.Count) 步符合"
            if($same -eq $steps.Count){$matched+=$stored.Label;$text='✓ '+$text}
            $lines+=$text
        }catch{$lines+=$stored.Label+" · 第 $i 步无法核实 · "+$_.Exception.Message}
    }
    foreach($view in $views.Values){Assert-CenterDevice $view.Card}
    $hint=if($matched.Count){'当前符合 · '+($matched -join '、')}else{'未发现完全匹配的组合。'}
    if($Token){return @{Info=$lines[0];Detail=$lines[0];Token=$Token;Stamp=$Revision}}
    $caption="本机保存了 $verified 个组合。$skipped 份记录未能核实。"
    @{Info=$hint;Detail=(@($caption)+$lines -join [Environment]::NewLine)}
}
function Get-BundleImpact($Plans) {
    $cards=@{};$defaults=@{};$prefixes=@{};$lengths=@{};$effects=@();$notes=@()
    foreach($p in $Plans){
        $name=if($p.Card){[string]$p.Card.Name}else{'本机'}
        $cards[$name]=$true
        if($p.Kind -eq 'Address'){
            foreach($f in '4','6'){
                if(!$p.After."Mode$f"){continue}
                $gw=[string]$p.After."Gw$f"
                if($gw){$defaults["$name IPv$f"]=$gw}
                elseif($p.After."Mode$f" -eq 'auto'){$effects+="$name IPv$f · 重新获取地址或删除手动网关"}
                elseif($p.Before."Gw$f"){$effects+="$name IPv$f · 移除手动网关"}
            }
        }elseif($p.Kind -eq 'Stack' -and $p.After.Property -match '^Metric'){
            $effects+=$name+' · 接口跃点 '+$p.Before.Value+' → '+$p.After.Value
        }elseif($p.Kind -in 'Route','Routes'){
            $entries=if($p.Kind -eq 'Route'){Get-RouteLine $p.After}else{$p.After.Values}
            foreach($line in $entries){
                $a=$line.Split('|');$dest=$a[0];$bits=[int]$dest.Split('/')[1]
                $family=if($dest.Contains(':')){6}else{4}
                if($a[2] -eq 'absent'){
                    if($bits -lt 2){$effects+="$name · 删除 $dest 路由"}
                    continue
                }
                if(!$bits){$defaults["$name IPv$family · $($a[1])"]=$a[1]}
                if($bits -eq 1){$effects+="$name · $dest 优先于同族默认路由"}
                if($prefixes.ContainsKey($dest)){$notes+="$dest 有多条路径，请核对跃点和下一跳。"}
                $prefixes[$dest]=$name;$lengths[$bits]=$true
            }
        }elseif($p.Kind -eq 'Domain'){$effects+='本机名称解析会改变 · '+$p.After.Domain}
        elseif($p.Kind -eq 'Proxy'){$effects+='代理配置会影响使用该代理的应用。'}
        elseif($p.Kind -in 'Driver','Binding'){$effects+="$name · 设备链路或协议可用性可能改变"}
    }
    foreach($key in $defaults.Keys){$effects+=$key+' · 目标网关 '+$defaults[$key]}
    foreach($family in 'IPv4','IPv6'){
        if(@($defaults.Keys|Where-Object {$_ -match $family}).Count -gt 1){$notes+="多个 $family 默认出口，请核对接口和路由跃点。"}
    }
    foreach($dest in $prefixes.Keys){
        $parts=$dest.Split('/')
        foreach($n in $lengths.Keys){
            if($n -ge [int]$parts[1]){continue}
            $base=(Get-NetworkPrefix $parts[0] $n)+'/'+$n
            if($prefixes.ContainsKey($base)){$notes+="$dest 覆盖 $base 中的部分目标。";break}
        }
        if($notes.Count -ge 12){break}
    }
    $text=@('影响范围 · '+(($cards.Keys|Sort-Object) -join '、'))
    if($effects.Count){$text+='出口影响预估 · 实际选路仍取决于系统的活动路由。';$text+=$effects}
    if($notes.Count){$text+=@($notes|Select-Object -Unique -First 12)}
    $text -join [Environment]::NewLine
}

function Get-UndoGroupSteps($Request) {
    # Rebuild the selection from protected local receipts. Never accept client-supplied undo steps.
    $anchor=Read-CenterRecord 'config-changes' $Request.Token
    if($anchor.Group -cnotmatch '\A组合 [0-9a-f]{32}\z' -or $anchor.GroupCount -lt 1 -or $anchor.GroupCount -gt 24){throw '本记录没有可核实的组合清单，请单独预览。'}
    $members=@{};$found=$false
    foreach($d in (Get-RecordFolders 'config-changes')){
        try{$index=Get-RecordIndex 'config-changes' $d.Name}catch{continue}
        if($index.Group -cne $anchor.Group){continue}
        $r=Read-CenterRecord 'config-changes' $d.Name
        if($r.Group -cne $anchor.Group -or $r.GroupCount -ne $anchor.GroupCount -or
            $r.Step -lt 1 -or $r.Step -gt 24 -or $members.ContainsKey([int]$r.Step) -or
            $r.Outcome -cne '已核实' -or !$r.Reversible -or $r.Kind -cnotin 'Address','Route','Routes','Stack','Binding','Proxy','Driver','Domain'){
            throw '组合包含重复、不完整、未确认生效或不可还原的步骤，请逐项核实。'
        }
        if($r.Token -ceq $Request.Token){$found=$true}
        $members[[int]$r.Step]=$r.Token
    }
    if(!$found -or $members.Count -ne $anchor.GroupCount){throw '组合成员缺失或索引不一致。请逐项核实。'}
    foreach($step in ($members.Keys|Sort-Object -Descending)){
        [pscustomobject]@{Mode='Preview';Kind='History';Token=$members[$step];RestoreMode='changes';GroupUndo=$true;InspectAddress=$true}
    }
}
function Get-ComparisonRows($Before,$After,$Current,[string]$Scope='') {
    $names=@{Mode4='IPv4 分配';Mode6='IPv6 分配';Ip4='IPv4 地址';Ip6='IPv6 地址';Dns4='IPv4 DNS';Dns6='IPv6 DNS';Gw4='IPv4 网关';Gw6='IPv6 网关'
        Value='数值';Property='属性';Binding6='IPv6 绑定';Lifetime='保存方式';Hop='下一跳';Dest='目标网段';Cost='跃点';Sharing='共享';Server='代理服务器';Manual='手动代理';Pac='PAC'}
    foreach($k in (@($Before.Keys)+@($After.Keys)+@($Current.Keys)|Sort-Object -Unique)){
        $previous=[string]$Before[$k];$target=[string]$After[$k];$now=[string]$Current[$k]
        $label=if($names[$k]){$names[$k]}else{$k}
        $state=if(!$Current.Contains($k)){'未能读取'}
            elseif(!$After.Contains($k)){'无写后值'}
            elseif($now -ceq $target -and $now -ceq $previous){'未变化'}
            elseif($now -ceq $target){'符合记录目标'}
            elseif($now -ceq $previous){'已是原值'}
            else{'其他变化'}
        New-CenterItem ($Scope+$label) @{Original=$previous;Target=$target;Current=$now;State=$state}
    }
}
function Get-ChangeReceiptHash([string]$Path) {
    $file=[IO.FileInfo]::new($Path)
    if(!$file.Exists){return ''}
    if($file.Length -lt 1 -or $file.Length -gt 524288 -or $file.Attributes -band [IO.FileAttributes]::ReparsePoint){
        throw '无法安全核对当前回执。'
    }
    Get-RepairDigest $Path
}
function Get-ChangeReview($Request) {
    $file=Join-Path (Get-CenterPath 'config-changes' $Request.Token) 'before.dat'
    $beforeFile=[IO.FileInfo]::new($file)
    if(!$beforeFile.Exists -or $beforeFile.Length -gt 524288 -or $beforeFile.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '缺少可复核的原值。'}
    $initialHash=Get-RepairDigest $file
    $receipt=[IO.Path]::Combine($beforeFile.DirectoryName,'result.dat')
    $receiptHash=Get-ChangeReceiptHash $receipt
    $record=Read-CenterRecord 'config-changes' $Request.Token
    if(!$record.Reversible){throw '此操作没有可比较或恢复的原值。'}
    $before=Convert-FieldMap $record.Before;$after=Convert-FieldMap $record.After
    $card=$null
    $off=$record.Kind -eq 'Device' -and $after.Control -eq 'Power'
    if($record.Id){
        $card=Get-CenterDevice $record.Id -IncludeOff:$off
        if($card.InterfaceDescription -cne $record.Model){throw '原设备型号已改变，不能复核。'}
    }
    $live=Convert-FieldMap (Read-CenterState $record.Kind $card $after -VerifyStored)
    $rows=@(Get-ComparisonRows $before $after $live)
    if($record.Kind -eq 'Sharing' -and $record.PartnerBefore){
        $partner=Get-CenterDevice $after.Partner
        if($record.PartnerModel -cne $partner.InterfaceDescription){throw '接收网卡已改变。'}
        $values=Read-AddressPlan $partner @{Mode4='auto';Dns4='auto'}
        $rows+=@(Get-ComparisonRows (Convert-FieldMap $record.PartnerBefore) (Convert-FieldMap $record.PartnerObserved) $values '接收端 · ')
        Assert-CenterDevice $partner
    }
    if($card){Assert-CenterDevice $card -IncludeOff:$off}
    $decision=''
    $unresolved=$record.Outcome -cin '待核实','需手动复查'
    if($unresolved -and $record.Kind -ne 'Sharing'){
        if(Test-Maps $before $live){$decision='补记·现值符合原值'}
        elseif(Test-Maps $after $live){$decision='补记·现值符合目标'}
    }
    $hash=Get-RepairDigest $file
    if($hash -cne $initialHash){throw '复核期间原始记录有变化，请重新读取。'}
    $nowHash=Get-ChangeReceiptHash $receipt
    if($receiptHash -cne $nowHash){throw '复核期间回执已变化，请重新读取。'}
    $stamp=Get-CenterDigest ([ordered]@{Token=$record.Token;Hash=$hash;ReceiptHash=$receiptHash;Decision=$decision;Live=$live})
    $info='原值、目标和当前值已核对。现值只能说明当前状态，不能证明改动来源。'
    if($unresolved -and !$decision){$info+=' 存在差异或缺少接收端证据，不允许补记。'}
    @{Token=$record.Token;Items=$rows;Stamp=$stamp;Fields=@{Decision=$decision;Hash=$hash;ReceiptHash=$receiptHash};Info=$info;Detail=$record.Summary}
}
function Complete-MissingReceipt($Request) {
    $check=Get-ChangeReview $Request
    if(!$check.Fields.Decision -or !$Request.Revision -or $check.Stamp -cne $Request.Revision){throw '记录或现值已变化，未补记。请重新核对。'}
    $dir=Get-CenterPath 'config-changes' $Request.Token
    $outcome=$check.Fields.Decision
    $receipt=[ordered]@{Token=$Request.Token;Hash=$check.Fields.Hash;Outcome=$outcome;Reason='用户复核时的观测结果，不代表原操作已确认或已回滚。';ReviewedAt=(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')}
    # CreateNew is deliberate. Never replace an earlier receipt or manufacture an attempted set.
    if($check.Fields.ReceiptHash){
        $receipt['ReceiptHash']=$check.Fields.ReceiptHash
        if((Get-ChangeReceiptHash (Join-Path $dir 'result.dat')) -cne $check.Fields.ReceiptHash){throw '回执已变化，请重新核对。'}
        Protect-CenterRecord (Join-Path $dir 'review.dat') $receipt
    }else{
        Protect-CenterRecord (Join-Path $dir 'result.dat') $receipt
    }
    $verified=Read-CenterRecord 'config-changes' $Request.Token
    if($verified.Outcome -cne $outcome){throw '复核回执未能读回。'}
    try{Set-CenterIndex $dir $verified $outcome}catch{Write-Verbose '索引未能更新，将读取原始记录。'}
    @{Info=$outcome+'。仅追加复核回执，未修改网络。';Token=$Request.Token}
}
function Get-SnapshotTargets($Request){
    $steps=@($Request.Steps)
    if(!$steps.Count -or $steps.Count -gt 256){throw '请刷新后选择 1 至 256 张网卡。'}
    $ids=@{}
    foreach($s in $steps){
        $id=([guid]$s.Id).ToString('D')
        if($ids[$id] -or !$s.Name -or !$s.Model -or $s.Index -notmatch '^[1-9][0-9]*$'){throw '网卡重复或设备信息不全，请刷新。'}
        $ids[$id]=$true
    }
    $steps
}
function Save-ManualSnapshots($Request){
    $results=@();$saved=0
    foreach($s in (Get-SnapshotTargets $Request)){
        try{
            $card=Get-CenterDevice $s.Id
            if($card.Name -cne $s.Name -or $card.InterfaceDescription -cne $s.Model -or [int]$s.Index -ne [int]$card.ifIndex){throw '目标设备已变化，请刷新。'}
            $entry=Write-DeviceSnapshot $card Manual $Request.Label $Request.Fields.Note
            $results+=$s.Name+' · '+$entry.Info;$saved++
        }catch{$results+=$s.Name+' · 未保存 · '+$_.Exception.Message}
    }
    @{Info="本次已保存 $saved / $($results.Count) 张网卡，未修改网络。";Detail=($results -join [Environment]::NewLine)}
}
function Get-SnapshotSurvey($Request) {
    $steps=@(Get-SnapshotTargets $Request)
    $index=@{};$failed=0;$total=[long]0
    foreach($folder in (Get-RecordFolders 'network-snapshots')){
        try{
            $item=Get-RecordIndex 'network-snapshots' $folder.Name
            if(!$index.ContainsKey($item.Id)){$index[$item.Id]=$item}
            foreach($f in $folder.EnumerateFiles('*.dat')){
                if(!($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){$total+=$f.Length}
            }
        }catch{$failed++}
    }
    $rows=@();$lines=@()
    foreach($s in $steps){
        try{
            $card=Get-CenterDevice $s.Id
            if($card.Name -cne $s.Name -or $card.InterfaceDescription -cne $s.Model -or [int]$s.Index -ne [int]$card.ifIndex){throw '目标设备已变化，请刷新。'}
            $ref=$index[$s.Id]
            if(!$ref){throw '没有可用快照'}
            $old=Get-CardSnapshot @{Id=$s.Id;Model=$s.Model;Token=$ref.Token}
            $view=@{};$new=Get-AddressSummary $card $view
            $before=Convert-FieldMap $old.Fields
            $current=Convert-FieldMap $new.Fields
            $liveRoutes=@(foreach($row in (Get-RouteView $card $view).Items){if($row.Values.Count){Get-RouteLine $row.Values}})
            Assert-CenterDevice $card
            $delta=@(Get-ComparisonRows $before $before $current ($s.Name+' · ')|Where-Object {$_.Values.State -ne '未变化'})
            $all=@{};$oldRoutes=@{};foreach($r in $old.Routes){$oldRoutes[$r]=$true}
            foreach($r in $liveRoutes){$all[$r]=$true}
            $added=@($all.Keys|Where-Object {!$oldRoutes[$_]});$missing=@($oldRoutes.Keys|Where-Object {!$all[$_]})
            foreach($r in $added){$delta+=New-CenterItem ($s.Name+' · 路由') @{Original='';Current=$r;State='新增'}}
            foreach($r in $missing){$delta+=New-CenterItem ($s.Name+' · 路由') @{Original=$r;Current='';State='缺少'}}
            $rows+=$delta
            $lines+=$s.Name+' · '+$old.Label+' · '+$old.Time+" · $($delta.Count) 项不同"
        }catch{$lines+=$s.Name+' · 跳过 · '+$_.Exception.Message}
    }
    @{Items=$rows;Detail=($lines -join [Environment]::NewLine);Info="按各卡最近快照比较 · $($rows.Count) 处不同 · 快照共 $([math]::Round($total/1KB,1)) KiB · $failed 份索引异常。"}
}
