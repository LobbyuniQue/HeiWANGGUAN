#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
function Assert-LabMocks([string[]]$Names) {
    foreach ($name in $Names) {
        $c=Get-Command $name -CommandType Function -ErrorAction Stop
        if ($c.ScriptBlock.File -cne $PSCommandPath) { throw "Provider guard: $name is not a test double" }
    }
}
function Reset-LabNetwork {
    $fixture.Answer=$true;$fixture.Dhcp4='Enabled';$fixture.Dhcp6='Enabled'
    $fixture.Dns=@{Dns4='auto';Dns6='auto'}
    $fixture.Ip=@{ActiveStore=@();PersistentStore=@()}
    $fixture.Route=@{ActiveStore=@();PersistentStore=@()}
    $fixture.Calls=@()
}
function New-LabUndo($Token,$Mode='changes',$Selection=''){
    $r=[pscustomobject]@{Mode='Preview';Kind='History';Token=$Token;Stamp='';RestoreMode=$Mode;Selection=$Selection;Fields=@{}}
    $r.Stamp=(Resolve-CenterPlan $r).Stamp
    $r
}
function Get-NetIPAddress {return}
function Get-NetNeighbor {return}
function Get-PresentAdapters {$nic}
Reset-LabNetwork
$req=New-TestRequest Address @{Mode4='auto';Dns4='192.0.2.53';Mode6='auto';Dns6='auto'}
$ret=Invoke-CenterTransaction $req
$rec=Read-CenterRecord config-changes $ret.Token
Confirm-Fixture ($rec.AttemptedKnown -and $rec.Attempted.Count -eq 1 -and $rec.Attempted[0] -eq 'Dns4') 'durable change journal'
$foreign=Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.88/24';Gw4='192.0.2.1@25';Dns6='2001:db8::53'}
Set-AddressPlan $nic $foreign
$undo=New-LabUndo $ret.Token
Confirm-Fixture ((Resolve-CenterPlan $undo).After.Count -eq 1) 'only changed DNS selected'
$wide=New-LabUndo $ret.Token original
Confirm-Fixture ((Resolve-CenterPlan $wide).After.Mode4 -eq 'auto' -and $wide.Stamp -cne $undo.Stamp) 'separate explicit full preview'
[void](Invoke-CenterTransaction $undo)
Confirm-Fixture ($fixture.Dns.Dns4 -eq 'auto' -and (Test-Maps $foreign (Read-AddressPlan $nic $foreign))) 'preserved unrelated settings'
Reset-LabNetwork
$routes=[ordered]@{R00='198.51.100.0/24|192.0.2.1|persistent|9';R01='203.0.113.0/24|192.0.2.1|absent|'}
$ext=Convert-RouteEntry '203.0.113.0/24|192.0.2.1|persistent|23'
$req=New-TestRequest Routes $routes
$ret=Invoke-CenterTransaction $req
Set-RoutePlan $nic $ext
$undo=New-LabUndo $ret.Token
[void](Invoke-CenterTransaction $undo)
Confirm-Fixture ((Test-Maps $ext (Get-RouteState $nic $ext)) -and $fixture.Route.ActiveStore.Count -eq 1) 'history skips a foreign route'
Reset-LabNetwork
& {
    function Wait-CenterDecision {Set-RoutePlan $nic $ext;return $false}
    $back=Invoke-CenterTransaction (New-TestRequest Routes $routes)
    Confirm-Fixture ($back.Status -eq '已回滚' -and $fixture.Route.ActiveStore.Count -eq 1 -and (Test-Maps $ext (Get-RouteState $nic $ext))) 'skipped foreign route does not block timeout'
    Confirm-Blocked {New-LabUndo $back.Token} '已回滚'
}
Reset-LabNetwork
& {
    function Wait-CenterDecision {$fixture.Dns.Dns6='2001:db8::98';return $false}
    $r=New-TestRequest Address @{Mode4='static';Ip4='192.0.2.23/24';Gw4='192.0.2.1@6';Dns6='auto'}
    $back=Invoke-CenterTransaction $r
    Confirm-Fixture ($back.Status -eq '已回滚' -and $fixture.Dhcp4 -eq 'Enabled' -and $fixture.Dns.Dns6 -eq '2001:db8::98') 'foreign change to untouched field'
    $r=New-TestRequest Address @{Dns4='192.0.2.53';Dns6='2001:db8::53'}
    function Wait-CenterDecision {$fixture.Dns.Dns6='2001:db8::99';return $false}
    Confirm-Blocked {Invoke-CenterTransaction $r} '需手动复查'
    Confirm-Fixture ($fixture.Dns.Dns4 -eq 'auto' -and $fixture.Dns.Dns6 -eq '2001:db8::99') 'nonconflicting half recovered'
}
Reset-LabNetwork
$record=Invoke-CenterTransaction (New-TestRequest Address @{Dns4='192.0.2.53';Dns6='2001:db8::53'})
Confirm-Fixture ((Resolve-CenterPlan (New-LabUndo $record.Token changes Dns6)).After.Count -eq 1) 'pick a subset'
$fixture.Dns.Dns6='2001:db8::54'
$part=New-LabUndo $record.Token
Confirm-Fixture ((Resolve-CenterPlan $part).After.Count -eq 1 -and (Resolve-CenterPlan $part).Summary -match '保留已由') 'later conflict marked and isolated'
Confirm-Blocked {New-LabUndo $record.Token changes Mode4} '范围'
[void](Invoke-CenterTransaction $part)
Confirm-Fixture ($fixture.Dns.Dns4 -eq 'auto' -and $fixture.Dns.Dns6 -eq '2001:db8::54') 'subset actual'
Reset-LabNetwork
$gw=[pscustomobject]@{DestinationPrefix='0.0.0.0/0';NextHop='192.0.2.1';RouteMetric=3;InterfaceMetric=12;AddressFamily='IPv4';Protocol='Dhcp'}
$fixture.Route.ActiveStore+=$gw
$orig=Convert-RouteEntry $routes.R00
Set-RoutePlan $nic $orig
$track=New-TestRequest Route @{Dest='198.51.100.0/24';Hop='192.0.2.1';Cost='20';Lifetime='persistent'}
$track.Mode='Save';$track.Kind='Tracking';$track.Fields=$orig
[void](Write-TrackingPlan $nic $track)
function Get-LabFollow { (Get-TrackingList $nic).Items[0] }
Confirm-Fixture ((Get-LabFollow).Meta.Status -eq '已匹配') 'matched'
Set-RoutePlan $nic (Convert-RouteEntry '198.51.100.0/24|192.0.2.1|persistent|23')
Confirm-Fixture ((Get-LabFollow).Meta.Status -eq '路由已被外部修改') 'cost changed'
Set-RoutePlan $nic (Convert-RouteEntry '198.51.100.0/24|192.0.2.1|absent|')
Confirm-Fixture ((Get-LabFollow).Meta.Status -eq '路由已丢失' -and (Get-FollowAlerts)) 'absent alert'
Set-RoutePlan $nic $orig
$gw.NextHop='192.0.2.2'
$track.Kind='Follow';$track.Mode='Preview';$track.Token=(Get-LabFollow).Token
$track|Add-Member NoteProperty Revision (Get-LabFollow).Meta.Revision
$track.Stamp=(Resolve-CenterPlan $track).Stamp
$record=Invoke-CenterTransaction $track
Confirm-Fixture ((Get-LabFollow).Meta.Status -eq '已匹配') 'follow saved'
[void](Invoke-CenterTransaction (New-LabUndo $record.Token))
Confirm-Fixture ((Get-LabFollow).Meta.Status -eq '待同步' -and (Get-LabFollow).Values.Hop -eq $orig.Hop -and (Get-FollowAlerts)) 'undo rewinds the binding'
"Passed $script:count scope, history and tracking checks."

Reset-LabNetwork
& {
    function Get-AddressRisk {''}
    $first=New-TestRequest Address @{Dns4='192.0.2.53'}
    $next=New-TestRequest Routes @{R00='198.51.100.0/24|192.0.2.1|persistent|9'}
    $b=[pscustomobject]@{Mode='Preview';Kind='Bundle';Fields=@{};Steps=@($first,$next);Seconds=60;Stamp='';Token='';Label='实验组合';Revision=''}
    $b.Stamp=(Get-BundlePreview $b).Stamp
    $b.Seconds=15
    Confirm-Blocked {Invoke-BundleTransaction $b} '重新预览'
    $b.Seconds=60
    $fixture.Answer=$false
    $back=Invoke-BundleTransaction $b
    Confirm-Fixture ($back.Status -eq '已回滚' -and !$fixture.Route.ActiveStore.Count -and $fixture.Dns.Dns4 -eq 'auto') 'group decline restores routes and DNS'
    $fixture.Answer=$true
    $kept=Invoke-BundleTransaction $b
    Confirm-Fixture ($kept.Status -eq '已核实' -and $fixture.Route.ActiveStore.Count -eq 1 -and $fixture.Dns.Dns4 -eq '192.0.2.53') 'group commit'
    Confirm-Blocked {Get-BundlePreview $b} '不需要写入'
    $b.Mode='Save'
    $saved=Save-BundleRecord $b
    $list=Get-BundleList
    Confirm-Fixture ($saved.Stamp -ceq $list.Items[0].Meta.Revision) 'acknowledge the same persisted group revision'
    Confirm-Fixture ($list.Items.Count -eq 1 -and $list.Items[0].Token -ceq $saved.Token -and @((ConvertFrom-Json $list.Items[0].Meta.Steps)).Count -eq 2) 'encrypted group roundtrip'
    $b.Steps=@($first,$first)
    Confirm-Blocked {Convert-BundleSteps $b} '重复'
    $b.Steps=@($first,$next)
    $b.Token=$saved.Token;$b.Mode='Delete';$b.Revision='invalid'
    Confirm-Blocked {Save-BundleRecord $b} '变化'
    $b.Revision=$list.Items[0].Meta.Revision
    [void](Save-BundleRecord $b)
    Confirm-Fixture (!(Get-BundleList).Items.Count) 'confirmed group removal in fixture'
}
Reset-LabNetwork
"Passed $script:count including multi-step restore and encrypted storage."

& {
    $state=@{50114=$true;50115=$true;Sequence=@();Fail=$false}
    function Get-BindingRow($Card){[pscustomobject]@{Idx=$Card.ifIndex;Enabled=$state[$Card.ifIndex]}}
    function Set-IPv6Binding($Binding,$Enabled){
        $state.Sequence+=@($Binding.Idx)
        $state[$Binding.Idx]=$Enabled
        if(!$Enabled -and $state.Fail -and $Binding.Idx -eq 50115){throw '第二张模拟卡写入后失败'}
    }
    function Wait-IPv6Binding($Adapter,$Enabled){
        Confirm-Fixture ($state[$Adapter.ifIndex] -eq $Enabled) 'binding verified'
    }
    Assert-LabMocks @('Set-IPv6Binding','Get-BindingRow','Wait-IPv6Binding')
    $steps=@(foreach($card in $nic,$partnerNic){@{Kind='Binding';Id=$card.InterfaceGuid;Name=$card.Name;Index=$card.ifIndex;Model=$card.InterfaceDescription;Fields=@{Binding6='off'}}})
    $g=@{Kind='Bundle';Mode='Preview';Steps=$steps;Fields=@{}}
    $g.Stamp=(Get-BundlePreview $g).Stamp
    $state.Fail=$true
    Confirm-Blocked {Invoke-BundleTransaction $g} '第二张模拟卡'
    Confirm-Fixture (($state.Sequence -join ',') -ceq '50114,50115,50115,50114' -and $state[50114] -and $state[50115]) 'partial failure reverse actual write order'
    $state.Fail=$false;$state.Sequence=@()
    function Wait-CenterDecision {return $false}
    $result=Invoke-BundleTransaction $g
    Confirm-Fixture ($result.Status -eq '已回滚' -and ($state.Sequence -join ',') -ceq '50114,50115,50115,50114') 'multi-NIC deadline reversal'
    $state.Sequence=@()
    function Get-BindingRow($Card) {
        if($Card.ifIndex -eq 50115 -and (Get-PSCallStack)[1].Command -eq 'Set-BindingPlan'){$state[50115]=$false}
        [pscustomobject]@{Idx=$Card.ifIndex;Enabled=$state[$Card.ifIndex]}
    }
    Confirm-Blocked {Invoke-BundleTransaction $g} 'IPv6 绑定已变化'
    Confirm-Fixture (($state.Sequence -join ',') -eq '50114,50114' -and $state[50114] -and !$state[50115]) 'do not undo an identical foreign write to step two'
    $state[50115]=$false
    $g.Stamp=(Get-BundlePreview $g).Stamp;$state.Sequence=@()
    [void](Invoke-BundleTransaction $g)
    Confirm-Fixture (($state.Sequence -join ',') -eq '50114,50114' -and !$state[50115]) 'skip already matching adapter'
}
& {
    $mock=@{Calls=0}
    function Remove-DnsClientNrptRule {$mock.Calls++}
    function Set-DnsClientNrptRule {$mock.Calls++}
    function Add-DnsClientNrptRule {$mock.Calls++}
    function Invoke-PortChange {$mock.Calls++}
    function Set-NetConnectionProfile {$mock.Calls++}
    function Set-NetAdapterAdvancedProperty {$mock.Calls++}
    function Get-DriverEntry { @{DisplayValue='外部设置'} }
    function Get-PortState { @{Listen='127.0.0.1';Port='8000';Remote='192.0.2.2';Other='8888';Rule='set'} }
    function Read-NetworkCategory { @{Name='同一名称';NetworkCategory='Public'} }
    function Get-ConnectedNetworkId {'33333333-3333-3333-3333-333333333333'}
    function Get-DnsClientNrptRule {$mock.Domain}
    Assert-LabMocks @('Remove-DnsClientNrptRule','Set-DnsClientNrptRule','Add-DnsClientNrptRule','Set-NetConnectionProfile','Set-NetAdapterAdvancedProperty','Invoke-PortChange')
    $domain=@{Name='r1';Namespace=@('.example.org');NameServers=@('192.0.2.21');Comment='WindowsNetworkTool/2/NRPT'}
    foreach($k in 'NameEncoding','DirectAccessEnabled','DnsSecEnabled','DisplayName','IPsecCARestriction'){
        $row=$domain.Clone();$row[$k]=if($k -eq 'NameEncoding'){'Utf8WithoutMapping'}else{'True'}
        $mock.Domain=[pscustomobject]$row
        Confirm-Fixture (!(Test-PlainDomainRule $mock.Domain)) ("no lossy rollback "+$k)
        Confirm-Blocked {Find-DomainRule '.example.org'} '仅支持|规则|属性|不属于'
    }
    $mock.Domain=[pscustomobject]$domain
    Confirm-Blocked {Set-DomainPlan @{Rule='absent';Domain='.example.org'} @{Domain='.example.org';Servers='192.0.2.10';Rule='set'}} '改变|修改|变化'
    Confirm-Blocked {Set-PortPlan @{Rule='absent'} @{Listen='127.0.0.1';Port='8000';Remote='192.0.2.1';Other='8888';Rule='set'}} '改变|修改|变化'
    Confirm-Fixture (!(Test-HardwareWritesEnabled $nic 'test')) 'synthetic driver is not allowlisted'
    function Test-HardwareWritesEnabled($Card,$Keyword){
        $Card.InterfaceGuid -eq $nic.InterfaceGuid -and $Keyword -ceq 'test'
    }
    Confirm-Blocked {Write-CenterState Driver $nic @{Property='test';Value='新设置'} @{Property='test';Value='原设置'}} '修改'
    Confirm-Blocked {Set-DevicePlan $nic @{Control='Category';Network='同一名称';NetworkId='44444444-4444-4444-4444-444444444444';Value='Private'} @{Value='Public'}} '网络已切换'
    Confirm-Fixture ($mock.Calls -eq 0) 'all final-write races and advanced NRPT fields block writes'
}
"Passed $script:count including two adapters, NRPT rules, same-name networks, last instant races."

& {
    $plain=Convert-ProxyPlan @{Layer='Lan';Server='http=127.0.0.1:8888;https=proxy.example.org:7890';Bypass='<local>;*.example.org';Manual='on';UsePac='off';AutoDetect='on'}
    Confirm-Fixture ($plain.Direct -eq 'on' -and $plain.Server.Contains('7890')) 'manual Windows proxy maps'
    $user=@{Layer='User';EnvName='HTTPS_PROXY';EnvType='String';EnvValue='https://proxy.example.org:8080'}
    $e=Convert-ProxyPlan $user
    Confirm-Fixture ($e.EnvName -ceq 'HTTPS_PROXY' -and $e.Layer -ceq 'User') 'separate environment key'
    $user.EnvValue='http://name:password@proxy.example.org:3128'
    Confirm-Blocked {Convert-ProxyPlan $user} '敏感'
    $user.EnvName='PATH';$user.EnvValue='test'
    Confirm-Blocked {Convert-ProxyPlan $user} '环境变量'
    $plain.UsePac='on';$plain.Pac='https://pac.example.org/code?token=test'
    Confirm-Blocked {Convert-ProxyPlan $plain} '敏感|PAC'
    $proxyStore=@{Layer='Http';Manual='off';Server='';Bypass=''}
    function Read-ProxyPlan($F) {Convert-ProxyPlan $proxyStore}
    function Set-ProxyPlan($Target,$Previous,$Journal=$null) {
        if($null -ne $Journal){$Journal.Proxy=$true}
        Confirm-Fixture (Test-Maps $Previous $proxyStore) 'proxy compare before write'
        $proxyStore.Clear()
        foreach($k in $Target.Keys){$proxyStore[$k]=$Target[$k]}
    }
    Assert-LabMocks @('Set-ProxyPlan','Read-ProxyPlan')
    $req=New-TestRequest Proxy @{Layer='Http';Manual='on';Server='127.0.0.1:3128';Bypass='<local>'}
    $fixture.Answer=$false;$test=Invoke-CenterTransaction $req
    Confirm-Fixture ($test.Status -eq '已回滚' -and $proxyStore.Manual -eq 'off') 'proxy revert'
    $fixture.Answer=$true;$test=Invoke-CenterTransaction $req
    $undo=New-LabUndo $test.Token;[void](Invoke-CenterTransaction $undo)
    Confirm-Fixture ($proxyStore.Manual -eq 'off') 'proxy history restore'
}
& {
    $mock=@{Dot='enabled';Rows=@{}}
    function Invoke-DotCommand($Option) {
        if($Option -eq 'read'){return ('DoT settings : '+$mock.Dot)}
        $mock.Dot=if($Option -eq 'yes'){'enabled'}else{'disabled'}
    }
    function Get-DnsClientDohServerAddress {foreach($v in $mock.Rows.Values){$v}}
    function Add-DnsClientDohServerAddress($ServerAddress,$DohTemplate,$AutoUpgrade,$AllowFallbackToUdp){
        $mock.Rows[$ServerAddress]=[pscustomobject]@{ServerAddress=$ServerAddress;DohTemplate=$DohTemplate;AutoUpgrade=$AutoUpgrade;AllowFallbackToUdp=$AllowFallbackToUdp}
    }
    function Set-DnsClientDohServerAddress($ServerAddress,$DohTemplate,$AutoUpgrade,$AllowFallbackToUdp){
        Add-DnsClientDohServerAddress $ServerAddress $DohTemplate $AutoUpgrade $AllowFallbackToUdp
    }
    function Remove-DnsClientDohServerAddress($ServerAddress,[switch]$Confirm){$mock.Rows.Remove($ServerAddress)}
    Assert-LabMocks @('Invoke-DotCommand','Get-DnsClientDohServerAddress','Add-DnsClientDohServerAddress','Set-DnsClientDohServerAddress','Remove-DnsClientDohServerAddress')
    $req=New-TestRequest Dot @{Dot='no'}
    $fixture.Answer=$false
    $r=Invoke-CenterTransaction $req
    Confirm-Fixture ($r.Status -eq '已回滚' -and $mock.Dot -eq 'enabled') 'DoT verified rollback'
    $mock.Dot='unsupported'
    Confirm-Blocked {Read-DotPlan} '无法唯一识别'
    $t=@{Rule='set';Resolver='192.0.2.51';Template='https://resolver.example.org/dns-query';Upgrade='on';Fallback='off';Intent='add'}
    $req=New-TestRequest DohTemplate $t
    $r=Invoke-CenterTransaction $req
    Confirm-Fixture (!$mock.Rows.Count -and $r.Status -eq '已回滚') 'DoH add declined'
    $fixture.Answer=$true;$r=Invoke-CenterTransaction $req
    Confirm-Blocked {Resolve-CenterPlan $req} '已有模板'
    $t.Original=$t.Template;$t.Intent='edit';$t.Template='https://alt.example.org/dns-query'
    $r=Invoke-CenterTransaction (New-TestRequest DohTemplate $t)
    Confirm-Fixture ($mock.Rows[$t.Resolver].DohTemplate -ceq $t.Template) 'DoH template edited'
    $t.Original=$t.Template;$t.Intent='delete';$t.Rule='absent'
    $r=Invoke-CenterTransaction (New-TestRequest DohTemplate $t)
    Confirm-Fixture (!$mock.Rows.Count) 'DoH deleted'
    [void](Invoke-CenterTransaction (New-LabUndo $r.Token))
    Confirm-Fixture ($mock.Rows[$t.Resolver].DohTemplate -ceq $t.Template -and !$mock.Rows[$t.Resolver].AllowFallbackToUdp) 'restore exact DoH policy and URL'
}
"Passed $script:count checks including proxy, environment and encrypted DNS."

& {
    function Read-ProxyPlan($F){Convert-ProxyPlan @{Layer='Http';Manual='on';Server='127.0.0.1:7891';Bypass=''}}
    Assert-LabMocks @('Read-ProxyPlan')
    if('SystemProxy' -as [type]){throw 'This race fixture must never be able to change WinHTTP.'}
    Confirm-Blocked {Set-ProxyPlan @{Layer='Http';Manual='off';Server='';Bypass=''} @{Layer='Http';Manual='on';Server='127.0.0.1:7890';Bypass=''}} '更改'
}
& {
    $id=$nic.InterfaceGuid.ToString('D')
    $req=@{Id=$id;Name=$nic.Name;Model=$nic.InterfaceDescription;Label='收藏';Fields=@{Dns4='192.0.2.53'};Binding=$id;Rank='7'
        Wifi='模拟无线网络';MatchNetwork='33333333-3333-3333-3333-333333333333';MatchGateway='192.0.2.1'
        Hotkey='7';Icon='◆';Tint='Plum';Favorite='yes';Group='测试'}
    $result=Save-NetworkProfile $req
    $list=@((Get-ConfigList 'network-profiles').Items|Where-Object Token -ceq $result.Token)
    $meta=$list[0].Meta
    Confirm-Fixture ($list.Count -eq 1 -and $meta.Tint -ceq 'Plum' -and $meta.Favorite -ceq 'yes' -and $meta.Hotkey -ceq '7' -and $meta.Icon -ceq '◆') 'profile styles and shortcut'
    Confirm-Fixture ($meta.MatchNetwork -ceq $req.MatchNetwork -and $meta.MatchGateway -ceq $req.MatchGateway -and $meta.Binding -ceq $id) 'Wi-Fi matching details'
    $req.Label='重复键'
    Confirm-Blocked {Save-NetworkProfile $req} '快捷键已用于'
    $req.Binding=''
    Confirm-Blocked {Save-NetworkProfile $req} '快捷键需要绑定'
    $req.MatchNetwork='name'
    Confirm-Blocked {Save-NetworkProfile $req} 'GUID'
    $req.MatchNetwork=''; $req.Wifi=''
    Confirm-Blocked {Save-NetworkProfile $req} 'Wi-Fi'
}
& {
    $id=$nic.InterfaceGuid.ToString('D')
    $branch='network-snapshots'
    $root=[IO.Path]::GetFullPath((Join-Path $dev 'test-results\运行明细\配置写入\fixture-'))
    if(!$toolDirectory.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){throw 'Snapshot fixture root required.'}
    function New-RetentionFixture($name,$kind,$pinned,$stamp,$padding=0){
        $dir=New-RepairDirectory $toolDirectory $branch
        $token=[IO.Path]::GetFileName($dir)
        $record=[ordered]@{Version=2;Token=$token;Branch=$branch;Kind=$kind;Time=$stamp;Id=$id;Device=$nic.Name;Model=$nic.InterfaceDescription
            Label=$name;Fields=@{Dns4='auto'};Routes=@();Notes=('X' * $padding);Dhcp6='';Pinned=$pinned}
        Protect-CenterRecord (Join-Path $dir 'snapshot.dat') $record
        Protect-CenterRecord (Join-Path $dir 'title.dat') (Get-ShortRecord $record '已保存')
        $token
    }
    $old='2020-01-01 00:00:00'
    [void](New-RetentionFixture '初始' Initial $true $old)
    [void](New-RetentionFixture '手动' Manual $false $old)
    [void](New-RetentionFixture '保留' Good $true $old)
    $candidate=New-RetentionFixture '过期' Good $false $old
    $req=@{Kind='Retention';Id=$id;Model=$nic.InterfaceDescription;Token=$candidate;Mode='Preview';Fields=@{Days='30';Limit='0'}}
    $preview=Get-SnapshotCleanup $req
    Confirm-Fixture ($preview.Detail.Contains('过期') -and $preview.Detail -match '1 份' -and (Get-SnapshotList $id).Items.Count -eq 4) 'retention preview is read only'
    $req.Stamp=$preview.Stamp;$req.Mode='Apply'
    [void](Set-SnapshotPin $req)
    Confirm-Blocked {Get-SnapshotCleanup $req} '没有符合'
    [void](Set-SnapshotPin $req)
    [void](New-RetentionFixture '另一份过期' Good $false $old)
    Confirm-Blocked {Get-SnapshotCleanup $req} '已变化'
    $req.Mode='Preview';$req.Stamp=(Get-SnapshotCleanup $req).Stamp;$req.Mode='Apply'
    [void](Get-SnapshotCleanup $req)
    Confirm-Fixture ((Get-SnapshotList $id).Items.Count -eq 3) 'pinned, initial and manual retained'
    foreach($i in 1..3){[void](New-RetentionFixture "容量 $i" Good $false ("2026-01-0$i 00:00:00") 390000)}
    $req.Mode='Preview';$req.Fields=@{Days='0';Limit='1'}
    $preview=Get-SnapshotCleanup $req
    Confirm-Fixture ($preview.Detail.Contains('容量 1') -and !$preview.Detail.Contains('容量 2') -and !$preview.Detail.Contains('容量 3')) 'oldest first for capacity'
    $req.Mode='Apply';$req.Stamp=$preview.Stamp
    [void](Get-SnapshotCleanup $req)
    $list=Get-SnapshotList $id
    Confirm-Fixture ($list.Items.Count -eq 5 -and [long]$list.Fields.Bytes -lt 1MB) 'capacity after retention'
}
"Passed $script:count checks including retention, Wi-Fi filters, duplicate keys, proxy race."

& {
    $id=$nic.InterfaceGuid.ToString('D')
    $toolDirectory=Join-Path $dev ('test-results\运行明细\配置写入\fixture-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($toolDirectory)
    $d=New-RepairDirectory $toolDirectory 'network-snapshots'
    $token=[IO.Path]::GetFileName($d)
    $index=[ordered]@{Version=2;Branch='network-snapshots';Token=$token;Kind='Initial';Id=$id;Pinned=$true;Time='2020-01-01 00:00:00';Label='残缺初始'}
    Protect-CenterRecord (Join-Path $d 'title.dat') $index
    Confirm-Fixture (!(Get-InitialSnapshotModels).Count) 'title alone is not a valid snapshot'
    Reset-LabNetwork
    $run=Save-InitialSet
    Confirm-Fixture ($run.Fields.Saved -eq '1' -and $run.Fields.Confirmed -ceq $id) 'retry with only old index present'
    $run=Save-InitialSet
    Confirm-Fixture ($run.Fields.Saved -eq '0' -and $run.Fields.Confirmed -ceq $id) 'existing snapshot verified'
    Confirm-Fixture ([IO.File]::Exists((Join-Path $d 'title.dat'))) 'unreadable old content preserved'
    Confirm-Fixture (!(Test-TunnelCard @{Name='Fortune';InterfaceDescription='Ethernet Adapter'})) 'avoid substring false positive'
    $route=Convert-RouteEntry '192.0.2.0/24|192.0.2.1|active|3'
    Set-RoutePlan $nic $route
    $snap=Write-DeviceSnapshot $nic Manual '路由'
    $detail=Get-SnapshotDetail @{Id=$id;Token=$snap.Token;Name='TUN 2';Model=$nic.InterfaceDescription;Fields=@{}}
    Confirm-Fixture ($detail.Items.Count -eq 1 -and $detail.Items[0].Meta.Protected -ceq 'yes') 'protect temporary routes even if adapter name has changed'
}
"Passed $script:count checks including incomplete snapshot detection and VPN route safeguards."

& {
    Reset-LabNetwork
    $scope=[ordered]@{R00='198.51.100.0/24|192.0.2.1|active|9';R01='203.0.113.0/24|192.0.2.1|persistent|10'}
    $record=Invoke-CenterTransaction (New-TestRequest Routes $scope)
    $foreign=$fixture.Route.ActiveStore|Where-Object DestinationPrefix -eq '198.51.100.0/24'
    $foreign.Protocol='Dhcp'
    $safe=New-LabUndo $record.Token
    $preview=Resolve-CenterPlan $safe
    Confirm-Fixture ($preview.After.Count -eq 1 -and $preview.After.R00.StartsWith('203.0.113.0/24|') -and $preview.Summary.Contains('未能核实')) 'mixed ownership history'
    [void](Invoke-CenterTransaction $safe)
    Confirm-Fixture ($fixture.Route.ActiveStore.Count -eq 1 -and $fixture.Route.ActiveStore[0].Protocol -eq 'Dhcp' -and !$fixture.Route.PersistentStore.Count) 'only independently verified batch row undone'
    Reset-LabNetwork
    $entry=Convert-RouteEntry $scope.R00
    $plan=Resolve-CenterPlan (New-TestRequest Route $entry)
    Set-RoutePlan $nic $entry
    Confirm-Blocked {Write-CenterState 'Route' $nic $plan.After $plan.Before -Journal $plan.Journal} '已变化'
    Restore-CenterPlan $plan
    Confirm-Fixture (!$plan.Journal.Count -and (Test-Maps $entry (Get-RouteState $nic $entry))) 'a late identical third-party route was never ours'
    Reset-LabNetwork
    $plan=Resolve-CenterPlan (New-TestRequest Address @{Dns4='192.0.2.53'})
    $fixture.Dns.Dns4='192.0.2.53'
    Confirm-Blocked {Write-CenterState Address $nic $plan.After $plan.Before -Journal $plan.Journal} '已在写入前改变'
    Restore-CenterPlan $plan
    Confirm-Fixture (!$plan.Journal.Count -and $fixture.Dns.Dns4 -eq '192.0.2.53') 'a late identical third-party DNS value was never ours'
}
"Passed $script:count checks including external handover and same-value writes."

& {
    Reset-LabNetwork
    $target=Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.87/24';Gw4='192.0.2.1@4'}
    $plan=Resolve-CenterPlan (New-TestRequest Address $target)
    Set-AddressPlan $nic $target
    Confirm-Blocked {Write-CenterState Address $nic $plan.After $plan.Before -Journal $plan.Journal} '改变'
    Restore-CenterPlan $plan
    Confirm-Fixture (!$plan.Journal.Count -and (Test-Maps $target (Read-AddressPlan $nic $target))) 'preserve identical foreign address and gateway'
    Reset-LabNetwork
    $mock=@{Calls=0;Value='原值'}
    function Get-DriverEntry {
        if((Get-PSCallStack)[1].Command -eq 'Write-CenterState'){$mock.Value='目标'}
        [pscustomobject]@{DisplayValue=$mock.Value}
    }
    function Set-NetAdapterAdvancedProperty {$mock.Calls++}
    Assert-LabMocks @('Set-NetAdapterAdvancedProperty','Get-DriverEntry')
    Confirm-Fixture (!(Test-HardwareWritesEnabled $nic 'test')) 'synthetic driver is not allowlisted'
    function Test-HardwareWritesEnabled($Card,$Keyword){
        $Card.InterfaceGuid -eq $nic.InterfaceGuid -and $Keyword -ceq 'test'
    }
    $r=New-TestRequest Driver @{Property='test';Value='目标'}
    Confirm-Blocked {Invoke-CenterTransaction $r} '写入前停止.*驱动属性'
    Confirm-Fixture (!$mock.Calls -and $mock.Value -ceq '目标') 'driver precondition conflict does not trigger an inverse write'
}
Confirm-Fixture (!(Test-HardwareWritesEnabled $nic 'test')) 'driver approval stays local to the mock scope'
"Passed $script:count checks including already-applied address, binding and driver races."

& {
    Reset-LabNetwork
    $eligible=@{}
    foreach($i in 79..0) {
        $row=[pscustomobject]@{
            DestinationPrefix="192.0.2.$i/32";NextHop='192.0.2.254';Protocol='NetMgmt';Publish='No'
            ValidLifetime=$unlimited;PreferredLifetime=$unlimited;RouteMetric=($i+1);InterfaceMetric=7;AddressFamily='IPv4'
        }
        $prior=$row.PSObject.Copy()
        switch($i%12){
            0 {$eligible[$row.DestinationPrefix]='active'}
            1 {$fixture.Route.PersistentStore+=$prior;$eligible[$row.DestinationPrefix]='persistent'}
            2 {$row.Publish='Yes'}
            3 {$row.Publish=$null}
            4 {$row.ValidLifetime=[timespan]::Zero}
            5 {$row.Protocol='Dhcp'}
            6 {$row.PreferredLifetime=[timespan]::FromDays(1)}
            7 {$fixture.Route.ActiveStore+=$row.PSObject.Copy()}
            8 {$prior.RouteMetric++;$fixture.Route.PersistentStore+=$prior}
            9 {$prior.Publish='Age';$fixture.Route.PersistentStore+=$prior}
            10 {$fixture.Route.PersistentStore+=@($prior,$prior.PSObject.Copy())}
            11 {$fixture.Route.PersistentStore+=$prior}
        }
        if($i%12 -ne 11){$fixture.Route.ActiveStore+=$row}
    }
    $list=Get-RouteView $nic
    $edits=@($list.Items|Where-Object {$_.Values.Count})
    Confirm-Fixture ($edits.Count -eq $eligible.Count -and $list.Items.Count -eq 87) 'shuffled routes, duplicates, expired and inactive rows'
    foreach($v in $edits){
        Confirm-Fixture ($eligible[$v.Values.Dest] -ceq $v.Values.Lifetime) 'sort preserves independent per-store flags'
        Confirm-Fixture (Test-Maps $v.Values (Get-RouteState $nic $v.Values)) 'display matches individual verification'
        $eligible.Remove($v.Values.Dest)
    }
    Confirm-Fixture (!$eligible.Count) 'all verified editable rows returned exactly once'
    Reset-LabNetwork
}
"Passed $script:count checks including mixed route policies and shuffled sort order."

& {
    Reset-LabNetwork
    $v=[pscustomobject]@{Name=$nic.Name;DisplayName='VLAN ID';RegistryKeyword='RegVlanID';DisplayValue='20';RegistryValue=@('20')
        DefaultDisplayValue='0';DefaultRegistryValue=@('0');NumericParameterBaseValue=10;NumericParameterMinValue=0
        NumericParameterMaxValue=4095;NumericParameterStepValue=2;ValidDisplayValues=@()}
    $mode=@{Calls=0}
    function Get-NetAdapterAdvancedProperty($Name,[switch]$IncludeHidden) { $v }
    function Set-NetAdapterAdvancedProperty($InputObject,$DisplayValue,[switch]$NoRestart){
        Confirm-Fixture ($InputObject -eq $v -and $NoRestart) 'VLAN scope and no restart'
        $mode.Calls++
        $InputObject.DisplayValue=$DisplayValue;$InputObject.RegistryValue=@($DisplayValue)
    }
    Assert-LabMocks @('Get-NetAdapterAdvancedProperty','Set-NetAdapterAdvancedProperty')
    Confirm-Fixture (!(Test-HardwareWritesEnabled $nic 'RegVlanID')) 'synthetic driver is not allowlisted'
    function Test-HardwareWritesEnabled($Card,$Keyword){
        $Card.InterfaceGuid -eq $nic.InterfaceGuid -and $Keyword -ceq 'RegVlanID'
    }
    $one=(Get-DriverView $nic).Items[0]
    Confirm-Fixture ($one.Meta.Editor -ceq 'Vlan' -and $one.Values.Value -ceq '20') 'numeric VLAN value'
    foreach($bad in '23','002','+20','-1','4095','4096','50000','12.5'){
        Confirm-Blocked {Get-DriverEntry $nic @{Property='RegVlanID';Value=$bad}} 'VLAN'
    }
    $fixture.Answer=$false
    $request=New-TestRequest Driver @{Property='RegVlanID';Value='4094'}
    $outcome=Invoke-CenterTransaction $request
    Confirm-Fixture ($outcome.Status -eq '已回滚' -and $v.DisplayValue -ceq '20' -and $mode.Calls -eq 2) 'restore numeric VLAN on refusal'
    $fixture.Answer=$true
    $outcome=Invoke-CenterTransaction (New-TestRequest Driver @{Property='RegVlanID';Value='0'})
    Confirm-Fixture ($outcome.Status -eq '已核实' -and $v.DisplayValue -ceq '0') 'driver supports zero'
    [void](Invoke-CenterTransaction (New-LabUndo $outcome.Token))
    Confirm-Fixture ($v.DisplayValue -ceq '20' -and $mode.Calls -eq 4) 'numeric VLAN history'
    $v.NumericParameterStepValue=0
    Confirm-Fixture (!(Get-DriverView $nic).Items[0].Values.Count) 'invalid driver step'
    $v.NumericParameterStepValue=1;$v.RegistryValue=@('21')
    Confirm-Blocked {Invoke-CenterTransaction $request} 'VLAN'
    $v.RegistryValue=$null;$v.DisplayValue=''
    Confirm-Fixture (!(Get-DriverView $nic).Items[0].Values.Count) 'missing driver value cannot fall back to factory default'
    Confirm-Blocked {Write-CenterState 'Driver' $nic @{Property='RegVlanID';Value='200'}} 'VLAN'
    Confirm-Fixture ($mode.Calls -eq 4) 'read-only driver cases never write'
}
"Passed $script:count checks including driver VLAN bounds, current values and rollback."
