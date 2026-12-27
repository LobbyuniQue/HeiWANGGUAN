#requires -Version 5.1
# All Windows network providers referenced by mutations are sample providers.
# File operations use a new private test directory created by ProviderChecks.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
$fixture.Dhcp4='Enabled';$fixture.Dhcp6='Enabled'
$uid=$nic.InterfaceGuid.ToString('D')
function New-FixtureRequest($mode,$kind,$fields=@{}) {
    [pscustomobject]@{Mode=$mode;Kind=$kind;Id=$nic.InterfaceGuid.ToString('D');Name=$nic.Name;Model=$nic.InterfaceDescription
        Index=$nic.ifIndex;Fields=$fields;Token='';Label='';Stamp='';Revision='';Wifi='';Rank='';Binding='';Group='';RecordGood=$false}
}
function Get-PresentAdapters { $nic }
function Get-ViewDevice($Request){ Get-CenterDevice $Request.Id }
function Get-NetIPAddress { $fixture.Locals }
function Get-NetNeighbor { $fixture.Neighbors }
function Get-DnsClientDohServerAddress { $fixture.Doh }
function Set-DnsClientDohServerAddress($ServerAddress,$DohTemplate,$AutoUpgrade,$AllowFallbackToUdp){
    Confirm-Fixture ($ServerAddress -eq $fixture.Doh.ServerAddress -and $DohTemplate -ceq $fixture.Doh.DohTemplate) 'only the original known resolver is changed'
    $fixture.Doh.AutoUpgrade=$AutoUpgrade;$fixture.Doh.AllowFallbackToUdp=$AllowFallbackToUdp
}
foreach($name in 'Get-NetIPAddress','Get-NetNeighbor','Get-DnsClientDohServerAddress','Set-DnsClientDohServerAddress','Get-PresentAdapters'){
    if((Get-Command $name -CommandType Function).ScriptBlock.File -cne $PSCommandPath){throw "Missing double $name"}
}
function Test-Scheme {
    $req=New-FixtureRequest Save Profiles @{Mode4='auto';Dns6='2001:db8::53'}
    $req.Label='测试·一';$req.Binding=$uid;$req.Wifi="图书馆";$req.Rank='3';$req.Group='校园'
    $saved=Invoke-CenterRequest $req -WriteWorker
    $profile=(Read-CenterPage (New-FixtureRequest Read Profiles)).Items[0]
    Confirm-Fixture ($profile.Meta.Wifi -ceq '图书馆' -and $profile.Meta.Group -ceq '校园' -and $profile.Meta.Binding -ceq $uid -and $profile.Meta.Rank -ceq '3') 'profile metadata'
    $req.Token=$saved.Token;$req.Revision=$profile.Meta.Revision
    $req.Label='测试·二';$req.Group='办公';$req.Rank='9'
    $edited=Invoke-CenterRequest $req -WriteWorker
    $list=(Get-ConfigList 'network-profiles').Items
    Confirm-Fixture ($edited.Token -ceq $saved.Token -and $list.Count -eq 1 -and $list[0].Title -ceq '测试·二' -and $list[0].Meta.Group -ceq '办公') 'encrypted atomic update in place'
    Confirm-Blocked { Save-NetworkProfile $req } '已经更新'
    Confirm-Blocked { Remove-NetworkProfile $req } '已经更新'
    $req.Kind='Address';$req.Mode='Preview'
    Confirm-Blocked { Resolve-CenterPlan $req } '已经更新'
    $req.Id=$partnerNic.InterfaceGuid.ToString('D')
    Confirm-Blocked { Resolve-CenterPlan $req } '绑定另一张网卡'
    $req.Id=$uid;$req.Revision=$list[0].Meta.Revision
    $req.Wifi='传'*11
    Confirm-Blocked { Save-NetworkProfile $req } '32'
    $req.Wifi='';$req.Group='a'*33
    Confirm-Blocked { Save-NetworkProfile $req } '分类'
    $req.Group='';$req.Rank='-1'
    Confirm-Blocked { Save-NetworkProfile $req } '排序号'
    $req.Rank='1'
    $req.Binding=$partnerNic.InterfaceGuid.ToString('D')
    Confirm-Blocked { Save-NetworkProfile $req } '绑定'
    $raw=[IO.File]::ReadAllBytes((Join-Path (Get-CenterPath network-profiles $req.Token) 'profile.dat'))
    Confirm-Fixture (![Text.Encoding]::UTF8.GetString($raw).Contains('图书馆')) 'no plaintext SSID'
    $legacy=New-FixtureRequest Save Profiles @{Mode4='auto'}
    $legacy.Label='旧版'
    $dir=New-RepairDirectory $toolDirectory 'network-profiles'
    $id=[IO.Path]::GetFileName($dir)
    Protect-CenterRecord (Join-Path $dir profile.dat) ([ordered]@{Version=2;Branch='network-profiles';Token=$id;Label=$legacy.Label;Fields=$legacy.Fields;Device=$nic.Name;Time='2026-10-01 00:00:00'})
    $items=(Get-ConfigList network-profiles).Items
    Confirm-Fixture ($items.Count -eq 2 -and @($items|Where-Object {$_.Title -eq '旧版' -and !$_.Meta.Binding}).Count -eq 1) '2.0 profile needs no migration'
}
function Test-BatchRoutes {
    $batch=[ordered]@{R00='198.51.100.0/24|192.0.2.1|persistent|9';R01='203.0.113.0/24|192.0.2.1|active|10';R02='2001:db8::/48|fe80::1|persistent|0'}
    $req=New-TestRequest Routes $batch
    $plan=Resolve-CenterPlan $req
    Confirm-Fixture ($plan.Summary -match '新增' -and $plan.Reversible -and $plan.Kind -eq 'Routes') 'dual family batch preview'
    $result=Invoke-CenterTransaction $req
    Confirm-Fixture ($result.Status -eq '已核实' -and (Test-Maps (Read-RouteBatch $nic $batch) $batch)) 'three additions are read back'
    $second=[ordered]@{R00='198.51.100.0/24|192.0.2.1|absent|';R01='203.0.113.0/24|192.0.2.1|persistent|11';R02=$batch.R02;R03='192.0.2.128/25|192.0.2.1|active|1'}
    $req=New-TestRequest Routes $second
    $plan=Resolve-CenterPlan $req
    foreach($key in '删除','新增','更新','跳过'){Confirm-Fixture $plan.Summary.Contains($key) "batch preview $key"}
    $fixture.Answer=$false
    $result=Invoke-CenterTransaction $req
    Confirm-Fixture ($result.Status -eq '已回滚' -and (Test-Maps (Read-RouteBatch $nic $batch) $batch)) 'batch cancellation exact restore'
    $fixture.Answer=$true
    $before=Read-RouteBatch $nic $second
    & {
        function Add-Call([string]$Text) {
            $fixture.Calls+=$Text
            if($fixture.ThrowAt -gt 0 -and $fixture.Calls.Count -eq $fixture.ThrowAt) {
                $fixture.ThrowAt=0
                throw '批量路由模拟中断'
            }
        }
        foreach($n in 1,2,3) {
            $fixture.Calls=@();$fixture.ThrowAt=$n
            Confirm-Blocked { Invoke-CenterTransaction $req } '异常已回滚.*批量路由模拟中断'
            Confirm-Fixture ($fixture.ThrowAt -eq 0 -and (Test-Maps (Read-RouteBatch $nic $second) $before)) "partial route batch failure restored at $n"
        }
    }
    $journal=@{}
    $goal=Convert-RouteBatch $second
    $foreign=Convert-RouteEntry $second.R03
    Set-RoutePlan $nic $foreign (Convert-RouteEntry $before.R03)
    Confirm-Blocked {Set-RouteBatch $nic $goal $before -Journal $journal} '已变化'
    Set-RouteBatch $nic $before $goal -Recover -Journal $journal
    Confirm-Fixture (!$journal.ContainsKey('R03') -and (Test-Maps (Get-RouteState $nic $foreign) $foreign)) 'unattempted foreign route retained'
    Set-RoutePlan $nic (Convert-RouteEntry $before.R03) $foreign
    Confirm-Blocked { Convert-RouteBatch @{R01=$batch.R01} } '按顺序'
    Confirm-Blocked { Convert-RouteBatch @{R00=$batch.R00;R01=$batch.R00} } '只能出现一次'
    $large=@{};0..40|ForEach-Object {$large["R$_"]=$batch.R00}
    Confirm-Blocked {Convert-RouteBatch $large} '40'
    $extra=[pscustomobject]@{DestinationPrefix='203.0.112.0/24';NextHop='192.0.2.1';RouteMetric=11;AddressFamily='IPv4';ValidLifetime=$unlimited;PreferredLifetime=$unlimited;Protocol='NetMgmt';Publish='No'}
    $fixture.Route.PersistentStore+=$extra
    $read=Get-RouteView $nic
    Confirm-Fixture (@($read.Items|Where-Object {$_.Title.Contains('仅持久') -and !$_.Values.Count}).Count -eq 1) 'saved-only row cannot supply edit payload'
    $fixture.Route.PersistentStore=@($fixture.Route.PersistentStore|Where-Object {$_.DestinationPrefix -ne $extra.DestinationPrefix})
    $fixture.Route.ActiveStore+=[pscustomobject]@{DestinationPrefix='0.0.0.0/0';NextHop='192.0.2.1';RouteMetric=3;InterfaceMetric=12;AddressFamily='IPv4';Protocol='Dhcp'}
    $track=New-FixtureRequest Save Tracking (Convert-RouteEntry $batch.R00)
    [void](Invoke-CenterRequest $track -WriteWorker)
    Confirm-Blocked {Write-TrackingPlan $nic $track} '已为该网段'
    $lease=$fixture.Route.ActiveStore | Where-Object Protocol -eq Dhcp
    $lease.NextHop='192.0.2.2'
    $plans=Get-TrackingList $nic
    Confirm-Fixture ($plans.Items.Count -eq 1 -and $plans.Items[0].Meta.Status -eq '待同步' -and (Get-FollowAlerts) -eq $uid) 'DHCP follow alert'
    $req=New-FixtureRequest Preview Follow
    $req.Token=$plans.Items[0].Token;$req.Revision=$plans.Items[0].Meta.Revision
    $req.Stamp=(Invoke-CenterRequest $req).Stamp
    $lease.NextHop='192.0.2.3'
    Confirm-Blocked {Invoke-CenterTransaction $req} '重新预览'
    $lease.NextHop='192.0.2.2'
    $fixture.Answer=$false;$fixture.Calls=@()
    $result=Invoke-CenterTransaction $req
    Confirm-Fixture ($result.Status -eq '已回滚' -and $fixture.Calls[0] -match 'AddRoute 192.0.2.2' -and (Test-Maps (Read-RouteBatch $nic $batch) $batch)) 'follow route added before removal and rolled back'
    $fixture.Answer=$true
    $req.Mode='Delete';$req.Kind='Tracking'
    $req.Revision='stale'
    Confirm-Blocked {Write-TrackingPlan $nic $req} '已经改变'
    $req.Revision=$plans.Items[0].Meta.Revision;[void](Write-TrackingPlan $nic $req)
    Confirm-Fixture (!(Get-TrackingList $nic).Items.Count) 'removed only tracking not route'
}
Test-Scheme
Test-BatchRoutes
"Passed $script:count profile and route assertions."

function Test-SnapshotHistory {
    $initial=New-FixtureRequest Save InitialSet
    & {
        function Get-FamilyInterface {
            [CmdletBinding()] param($Card,$Family,$View)
            $err=[Management.Automation.ErrorRecord]::new([Exception]::new('no IP'),'CmdletizationQuery_NotFound_Family',[Management.Automation.ErrorCategory]::ObjectNotFound,$null)
            $PSCmdlet.ThrowTerminatingError($err)
        }
        $test=Invoke-CenterRequest $initial -WriteWorker
        Confirm-Fixture ($test.Fields.Saved -eq '0' -and $test.Fields.Failed -eq '0' -and $test.Fields.Skipped -eq '1' -and !$test.Fields.Confirmed) 'no enabled IP protocol is not a failed backup'
    }
    & {
        function Get-AddressSummary {throw 'provider not readable'}
        $test=Invoke-CenterRequest $initial -WriteWorker
        Confirm-Fixture ($test.Fields.Saved -eq '0' -and $test.Fields.Failed -eq '1' -and $test.Fields.Skipped -eq '0' -and !$test.Fields.Confirmed) 'genuine provider failures are reported'
    }
    $run=Invoke-CenterRequest $initial -WriteWorker
    Confirm-Fixture ($run.Fields.Saved -eq '1' -and $run.Fields.Failed -eq '0' -and $run.Fields.Confirmed -ceq $uid) 'first baseline capture'
    $run=Invoke-CenterRequest $initial -WriteWorker
    Confirm-Fixture ($run.Fields.Saved -eq '0' -and $run.Fields.Confirmed -ceq $uid) 'do not duplicate baseline'
    $base=(Get-SnapshotList $uid).Items[0]
    Confirm-Fixture ($base.Values.Type -eq 'Initial' -and $base.Values.Pinned -eq 'True') 'initial pinned'
    $pin=New-FixtureRequest Pin Snapshots
    $pin.Token=$base.Token
    Confirm-Blocked {Invoke-CenterRequest $pin -WriteWorker} '始终保留'
    $fixture.Dns.Dns4='192.0.2.53'
    $manual=New-FixtureRequest Save Snapshots;$manual.Label='项目开始前'
    $previous=$fixture.Route.ActiveStore
    foreach($dest in '240.0.0.0/5','255.255.255.254/31','224.0.0.0/4','ff00::/8') {
        $v6=$dest.Contains(':')
        $fixture.Route.ActiveStore+=[pscustomobject]@{DestinationPrefix=$dest;NextHop=if($v6){'::'}else{'0.0.0.0'};RouteMetric=11;AddressFamily=if($v6){'IPv6'}else{'IPv4'};ValidLifetime=$unlimited;PreferredLifetime=$unlimited;Protocol='NetMgmt';Publish='No'}
    }
    $snap=Invoke-CenterRequest $manual -WriteWorker
    Confirm-Fixture ($snap.Info -match '只读路由') 'read-only routes disclosed in snapshot'
    $fixture.Route.ActiveStore=$previous
    $pin.Token=$snap.Token
    [void](Invoke-CenterRequest $pin -WriteWorker)
    $read=New-FixtureRequest Read SnapshotDetail
    $read.Token=$snap.Token
    $content=Read-CenterPage $read
    Confirm-Fixture ($content.Items.Count -eq 3 -and $content.Fields.Dns4 -eq '192.0.2.53') 'return exactly controllable IP and three manual routes'
    Confirm-Fixture ($content.Detail -match 'DHCPv6') 'snapshot records DHCPv6 state'
    $read.Fields.ChangedOnly='yes'
    $check=Get-SnapshotDetail $read
    Confirm-Fixture (@($check.Items|Where-Object {$_.Meta.Unchanged -eq 'yes'}).Count -eq 3) 'unchanged routes excluded only in quick preview'
    $oldActive=$fixture.Route.ActiveStore
    $fixture.Route.ActiveStore=@($oldActive|Where-Object {$_.DestinationPrefix -ne '203.0.113.0/24'})
    $check=Get-SnapshotDetail $read
    Confirm-Fixture (@($check.Items|Where-Object {!$_.Meta.Unchanged}).Count -eq 1) 'quick preview includes missing routes'
    $fixture.Route.ActiveStore=$oldActive
    $r=Read-CenterRecord network-snapshots $read.Token
    Confirm-Fixture ($r.Pinned -and $r.Model -eq $nic.InterfaceDescription) 'pin persisted with model'
    $read.Id=$partnerNic.InterfaceGuid.ToString('D')
    Confirm-Blocked {Get-SnapshotDetail $read} '不匹配'
    [void](Write-DeviceSnapshot $nic Good)
    $list=Read-CenterPage (New-FixtureRequest Read Snapshots)
    Confirm-Fixture ($list.Items.Count -eq 3 -and @($list.Items|Where-Object {$_.Values.Type -eq 'Good'}).Count -eq 1) 'three snapshot types'
    $t='1999-12-27 11:00:00'
    for($i=0;$i -lt 25;$i++) {
        $folder=New-RepairDirectory $toolDirectory 'config-changes'
        $token=[IO.Path]::GetFileName($folder)
        $record=[ordered]@{Version=2;Token=$token;Time=$t;Branch='config-changes';Kind='Address';Id=$uid;Label='fixture';Model=$nic.InterfaceDescription;Reversible=$true;Before=@{Dns4='auto'};After=@{Dns4='192.0.2.52'};Summary="模拟变更 $i"}
        $path=Join-Path $folder 'before.dat'
        Protect-CenterRecord $path $record
        if($i -eq 17){$incomplete=$token;continue}
        $receipt=@{Token=$token;Hash=(Get-RepairDigest $path);Outcome='需手动复查';Reason="IPv4 DNS 未通过 $i"}
        Protect-CenterRecord (Join-Path $folder 'result.dat') $receipt
        if($i -gt 4){Protect-CenterRecord (Join-Path $folder 'title.dat') (Get-ShortRecord $record $receipt.Outcome)}
        if($i -eq 4){$old=$token}
    }
    $ready=Read-CenterPage (New-FixtureRequest Read Overview)
    Confirm-Fixture ($ready.Fields.Pending -eq '1') 'detect single missing outcome'
    $all=@();$page=0
    do{
        $req=New-FixtureRequest Read History @{Page=[string]$page}
        $rsp=Read-CenterPage $req
        Confirm-Fixture ($rsp.Fields.Pages -eq '2' -and $rsp.Items.Count -le 20 -and $rsp.Items[0].Detail -and @($rsp.Items|Where-Object {$_.Detail}).Count -eq 1) "lazy history page $page loads first detail"
        $all+=$rsp.Items;$page++
    }while($page -lt [int]$rsp.Fields.Pages)
    $dirs=@(Get-RecordFolders config-changes)
    Confirm-Fixture ($all.Count -eq $dirs.Count -and ($all.Token|Select-Object -Unique).Count -eq $dirs.Count) 'no skips or duplication'
    $req=New-FixtureRequest Read HistoryDetail
    $req.Token=$old
    $legacy=Read-CenterPage $req
    Confirm-Fixture ($legacy.Detail.Contains('IPv4 DNS 未通过 4') -and ![IO.File]::Exists((Join-Path (Get-CenterPath config-changes $old) 'title.dat'))) 'legacy reason is visible without rewriting'
    $req.Token=$incomplete
    Confirm-Fixture ((Read-CenterPage $req).Detail -match '未找到写入结果') 'interruption warning'
}
function Test-AddressConflict {
    $fields=Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.33/24'}
    $before=Convert-AddressPlan @{Mode4='auto'}
    $fixture.Locals=@([pscustomobject]@{IPAddress='192.0.2.33';InterfaceIndex=9999;AddressState='Preferred'})
    Confirm-Blocked {Get-AddressRisk $nic $fields $before} '本机已占用'
    $fixture.Locals=@()
    $fixture.Neighbors=@([pscustomobject]@{IPAddress='192.0.2.33';State='Reachable';LinkLayerAddress='00-11-22-33-44-55'})
    Confirm-Blocked {Get-AddressRisk $nic $fields $before} '邻居表'
    $fixture.Neighbors[0].State='Stale'
    Confirm-Fixture ((Get-AddressRisk $nic $fields $before) -match '历史记录') 'stale cache warning'
    $fixture.Neighbors=@()
    Confirm-Fixture ((Get-AddressRisk $nic $fields $before) -match '无法排除') 'negative cache is not proof'
    Confirm-Fixture ((Get-DifferenceNames @{Mode4='static';Dns4='auto'} @{Mode4='static';Dns4='192.0.2.54'}) -ceq 'IPv4 DNS') 'failure names the mismatched setting'
}
function Test-DoH {
    $fixture.Doh=[pscustomobject]@{ServerAddress='192.0.2.53';DohTemplate='https://resolver.example/dns-query';AllowFallbackToUdp=$false;AutoUpgrade=$false}
    $list=Get-DohView
    Confirm-Fixture ($list.Items.Count -eq 1) 'one approved template'
    $target=$list.Items[0].Values
    $target.Upgrade='on'
    $req=New-TestRequest Doh $target
    $fixture.Answer=$false
    $decision=Invoke-CenterTransaction $req
    Confirm-Fixture ($decision.Status -eq '已回滚' -and !$fixture.Doh.AutoUpgrade -and !$fixture.Doh.AllowFallbackToUdp) 'DoH rollback restores both flags'
    $fixture.Answer=$true
    $decision=Invoke-CenterTransaction $req
    Confirm-Fixture ($decision.Status -eq '已核实' -and $fixture.Doh.AutoUpgrade -and !$fixture.Doh.AllowFallbackToUdp) 'DoH protected mode'
    $fixture.Doh.AllowFallbackToUdp=$true
    Confirm-Blocked { Set-DohPlan $target $target } '已改变'
    $target.Template='https://other.example/dns-query'
    Confirm-Blocked {Read-DohPlan $target} '模板'
    foreach($url in 'http://demo.example/dns-query','https://user@example.com/','https://example.com/?x=secret','file:///C:/sample') {
        $target.Template=$url
        Confirm-Blocked { Convert-DohPlan $target } '模板'
    }
}
Test-SnapshotHistory
Test-AddressConflict
Test-DoH
"Passed $script:count total profile, batch route, gateway follow, snapshot, history, preflight and DoH assertions. No Windows network provider was used."

function Test-Combined {
    $original=Read-AddressPlan $nic @{Mode4='auto';Dns4='auto'}
    $data=@{Mode4='static';Ip4='192.0.2.11/24';Gw4='192.0.2.1@10';Dns4='192.0.2.54';R00='203.0.113.0/24|192.0.2.1|active|25';R01='192.0.2.144/28|192.0.2.1|persistent|99'}
    $fixed=Convert-RecoveryPlan $data
    $before=Read-RecoveryPlan $nic $fixed
    $req=New-TestRequest Recovery $data
    $description=Invoke-CenterRequest $req
    Confirm-Fixture ($description.Detail.Contains('新增') -and $description.Detail.Contains('IPv4 DNS') -and $description.Command -match 'NetRoute') 'one preview for IP, DNS and routes'
    $fixture.Answer=$false
    $response=Invoke-CenterTransaction $req
    Confirm-Fixture ($response.Status -eq '已回滚' -and (Test-Maps $before (Read-RecoveryPlan $nic $fixed))) 'combined cancellation rolled back both scopes'
    $fixture.Answer=$true
    $response=Invoke-CenterTransaction $req
    Confirm-Fixture ($response.Status -eq '已核实' -and (Test-Maps $fixed (Read-RecoveryPlan $nic $fixed))) 'both scopes verified'
    $undo=New-FixtureRequest Preview History
    $undo.Token=$response.Token
    $undo.Stamp=(Invoke-CenterRequest $undo).Stamp
    $response=Invoke-CenterTransaction $undo
    Confirm-Fixture ($response.Status -eq '已核实' -and (Test-Maps $before (Read-RecoveryPlan $nic $fixed)) -and (Test-Maps $original (Read-AddressPlan $nic $original))) 'restore a combined transaction through history'
    $data.R01='0.0.0.0/0|192.0.2.1|persistent|1'
    Confirm-Blocked {Convert-RecoveryPlan $data} '勿再次选择'
}
Test-Combined
"Passed $script:count total assertions including combined recovery and undo."

function Test-LocalDiagnosis {
    function Get-NetRoute { throw 'no table in test' }
    function Get-DnsClientServerAddress { [pscustomobject]@{ServerAddresses=@('192.0.2.53')} }
    function Get-ItemProperty { [pscustomobject]@{ProxyEnable=0} }
    $fixture.Locals=@([pscustomobject]@{IPAddress='192.0.2.24';PrefixOrigin='Manual';PrefixLength=27;AddressState='Preferred'},
        [pscustomobject]@{IPAddress='2001:db8::2';PrefixOrigin='Dhcp';PrefixLength=64;AddressState='Preferred'})
    $status=Get-CenterDiagnostics $nic $false
    Confirm-Fixture ($status.Detail.Contains('192.0.2.24/27') -and $status.Detail.Contains('255.255.255.224')) 'show correct IPv4 mask and source'
    Confirm-Fixture ($status.Detail.Contains('没有可用租约') -and !$status.Detail.Contains('已取得 IPv4 租约')) 'IPv6 lease cannot satisfy the IPv4 lease check'
    Confirm-Fixture ($status.Fields.Audit -notmatch '192\.0\.2|2001:db8|255\.255') 'audit statuses omit addresses and mask'
    function Get-NetIPAddress { throw 'provider test failed' }
    $status=Get-CenterDiagnostics $nic $false
    Confirm-Fixture ($status.Detail.Contains('无法核实租约') -and !$status.Detail.Contains('没有可用租约')) 'failure to read addresses not mistaken for missing DHCP lease'
}
Test-LocalDiagnosis
"Passed $script:count total checks including local diagnostics."
