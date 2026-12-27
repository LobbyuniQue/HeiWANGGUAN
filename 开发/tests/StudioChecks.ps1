#requires -Version 5.1
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
# ProviderChecks guards every modifying address and route provider and creates a unique test store.
function Get-AddressRisk {''}
function Get-NetNeighbor {}
function Get-NetIPAddress {}
function Get-PresentAdapters {$nic}
function Reset-StudioFixture {
    $fixture.Dhcp4='Enabled';$fixture.Dhcp6='Enabled';$fixture.Answer=$true
    $fixture.Dns=@{Dns4='auto';Dns6='auto'};$fixture.Ip=@{ActiveStore=@();PersistentStore=@()}
    $fixture.Route=@{ActiveStore=@();PersistentStore=@()};$fixture.Calls=@()
}
function Assert-StudioDouble([string]$Name) {
    if((Get-Command $Name -CommandType Function).ScriptBlock.File -cne $PSCommandPath){throw "Missing test double $Name"}
}
Reset-StudioFixture
& {
    function Set-NetIPInterface($InterfaceIndex,$AddressFamily,$AutomaticMetric,$InterfaceMetric){
        if($InterfaceIndex -ne 50114){throw 'unexpected target'}
        $fixture.Metric=if($AutomaticMetric -eq 'Enabled'){'auto'}else{[string]$InterfaceMetric}
    }
    function Get-AdapterStores {
        $row=@{AutomaticMetric=$(if($fixture.Metric -eq 'auto'){'Enabled'}else{'Disabled'});InterfaceMetric=$fixture.Metric}
        @{Active=$row;Saved=$row}
    }
    function Read-ProtocolOption {@{Data=@{Current=$fixture.Metric;Stored=$fixture.Metric}}}
    function Wait-CenterDecision {$fixture.Prompt=$true;return $false}
    Assert-StudioDouble Set-NetIPInterface
    foreach($family in 4,6){
        foreach($value in 'AUTO','Auto','auto','15'){
            $fixture.Metric='35';$fixture.Prompt=$false
            $r=New-TestRequest Stack @{Property="Metric$family";Value=$value}
            $ack=Invoke-CenterTransaction $r
            Confirm-Fixture ($ack.Status -ceq '已回滚' -and $fixture.Prompt -and $fixture.Metric -eq '35') "metric $family $value rollback"
        }
    }
}
& {
    function Get-SharingContext($Card,$Partner) {
        $fixture.Ics.Sharing=if ($fixture.Ics.A.Config.Enabled) {'on'}else{'off'}
        $fixture.Ics
    }
    Assert-StudioDouble Get-SharingContext
    $fixture.Ics=@{Other=$partnerNic;Sharing='off'}
    foreach ($part in 'A','B'){
        $obj=[pscustomobject]@{Enabled=$false}
        $obj|Add-Member ScriptMethod DisableSharing {$this.Enabled=$false}
        $obj|Add-Member ScriptMethod EnableSharing {param([int]$Role) $this.Enabled=$true}
        $fixture.Ics[$part]=@{Config=$obj}
    }
    function Get-FamilyRows($Card,[int]$Family) {
        if($Card.ifIndex -ne 50115 -or $Family -ne 4){throw 'unexpected device'}
        if($args[0] -eq 'ip' -and $fixture.PartnerIp){
            [pscustomobject]@{IPAddress=$fixture.PartnerIp;PrefixLength=24;AddressFamily='IPv4';PrefixOrigin='Manual';AddressState='Preferred';SkipAsSource=$false;Type='Unicast'}
        }
    }
    $fixture.Dns.Dns4='192.0.2.53'
    $req=New-TestRequest Sharing @{Partner=$partnerNic.InterfaceGuid.ToString('D');Sharing='on'}
    $ack=Invoke-CenterTransaction $req
    $r=Read-CenterRecord 'config-changes' $ack.Token
    Confirm-Fixture ($r.PartnerObserved.Dns4 -eq '192.0.2.53' -and $r.PartnerStamp.Length -eq 64) 'encrypted ICS receiver post-state'
    $undo=@{Kind='History';Token=$ack.Token;RestoreMode='changes'}
    [void](Resolve-CenterPlan $undo)
    $fixture.Dns.Dns4='192.0.2.99'
    Confirm-Blocked {Resolve-CenterPlan $undo} '接收端'
    Confirm-Fixture ($fixture.Ics.A.Config.Enabled -and $fixture.Dns.Dns4 -eq '192.0.2.99') 'no ICS toggle over a subsequent DNS edit'
    $undo.RestoreMode='original'
    Confirm-Fixture ((Resolve-CenterPlan $undo).PartnerAfter.Dns4 -eq '192.0.2.53') 'explicit original preview separate'
}
Reset-StudioFixture
$first=New-TestRequest Address @{Dns4='192.0.2.53'}
$next=New-TestRequest Routes @{R00='198.51.100.0/24|192.0.2.1|persistent|9'}
$b=@{Mode='Preview';Kind='Bundle';Fields=@{};Steps=@($first,$next);Seconds=60;Stamp='';Token='';Label='实验室';Revision='';Favorite='yes';Hotkey='3';Group='实验'}
$saved=Save-BundleRecord ($b+@{Tag='test'}|ForEach-Object {$_.Mode='Save';$_})
$row=(Get-BundleList).Items[0]
Confirm-Fixture ($row.Meta.Hotkey -eq '3' -and $row.Meta.Group -eq '实验' -and $row.Meta.Favorite -eq 'yes') 'group metadata retained'
Confirm-Fixture ((Get-BundleList -Summary).Items[0].Meta.Steps -eq $null) 'overview omits private steps'
$duplicate=$b.Clone();$duplicate.Mode='Save';$duplicate.Label='冲突'
Confirm-Blocked {Save-BundleRecord $duplicate} '快捷键'
Confirm-Fixture ((Get-BundleMatch).Detail -match '0 / 2') 'initial match'
& {
    $other=$b.Clone();$other.Mode='Save';$other.Hotkey='';$other.Label='另一份同卡组合'
    [void](Save-BundleRecord $other)
    $counts=@{Inventory=0;Records=0}
    $readRecord=(Get-Command Read-CenterRecord -CommandType Function).ScriptBlock
    function Read-CenterRecord($Branch,$Token){
        if($Branch -eq 'network-groups'){$counts.Records++}
        & $readRecord $Branch $Token
    }
    function Get-NetAdapter { $counts.Inventory++;$nic;$partnerNic }
    $report=Get-BundleMatch
    Confirm-Fixture (([regex]::Matches($report.Detail,'0 / 2')).Count -eq 2 -and $counts.Inventory -eq 2 -and $counts.Records -eq 2) 'two groups, read each file once and one inventory plus independent device recheck'
    $fixture.Dns.Dns4='192.0.2.53'
    Confirm-Fixture (([regex]::Matches((Get-BundleMatch).Detail,'1 / 2')).Count -eq 2 -and $counts.Inventory -eq 4) 'recognition views expire after a single read'
    $fixture.Dns.Dns4='auto'
    function Get-NetAdapter { $counts.Inventory++;if($counts.Inventory -eq 5){$nic};$partnerNic }
    Confirm-Blocked {Get-BundleMatch} '不在场|更换'
}
$b.Stamp=(Get-BundlePreview $b).Stamp
$ok=Invoke-BundleTransaction $b
Confirm-Fixture ($ok.Status -ceq '已核实' -and (Get-BundleMatch).Detail -match '2 / 2') 'automatic group recognition'
$page=Get-RecordPage @{Fields=@{Page='0'}}
$pick=@($page.Items|Where-Object {$_.Values.Group})[0]
Confirm-Fixture ($pick.Values.GroupCount -eq '2' -and $pick.Values.Group.Length -eq 35) 'durable group membership'
$expanded=Get-RecordPage @{Fields=@{Page='0';GroupToken=$pick.Token}}
Confirm-Fixture ($expanded.Items.Count -eq 2 -and $expanded.Items[0].Values.Step -eq '1' -and $expanded.Items[1].Values.Step -eq '2' -and $expanded.Items[0].Detail) 'complete group indexed in execution order'
$undo=@{Kind='GroupUndo';Mode='Preview';Token=$pick.Token;Steps=@($first)}
$members=@(Get-UndoGroupSteps $undo)
Confirm-Fixture ($members.Count -eq 2 -and (Read-CenterRecord config-changes $members[0].Token).Step -eq 2) 'server-side descending order'
$undo.Stamp=(Get-BundlePreview $undo).Stamp
$fixture.Dns.Dns4='192.0.2.99'
Confirm-Blocked {Invoke-BundleTransaction $undo} '冲突|撤销'
Confirm-Fixture ($fixture.Dns.Dns4 -eq '192.0.2.99' -and $fixture.Route.ActiveStore.Count -eq 1) 'group preflight before writes'
$change=Get-ChangeReview @{Token=$members[1].Token}
Confirm-Fixture ($change.Items[0].Values.State -ceq '其他变化' -and $change.Items[0].Values.Original -eq 'auto') 'changed by another app'
$fixture.Dns.Dns4='192.0.2.53'
$ack=Invoke-BundleTransaction $undo
Confirm-Fixture ($ack.Status -eq '已核实' -and $fixture.Dns.Dns4 -eq 'auto' -and !$fixture.Route.ActiveStore.Count) 'whole group reverse restore'
Reset-StudioFixture
& {
    function Complete-ChangeBackup {throw '模拟回执保存失败'}
    $b.Stamp=(Get-BundlePreview $b).Stamp
    $warn=Invoke-BundleTransaction $b
    Confirm-Fixture ($warn.Status -ceq '配置已生效，结果记录保存失败' -and $warn.Updated -and $fixture.Dns.Dns4 -eq '192.0.2.53') 'successful commit, receipt unavailable'
}
$pending=(Get-RecordPage @{Fields=@{Page='0';Pending='yes'}}).Items
Confirm-Fixture ($pending.Count -eq 2) 'missing receipts found'
$token=@($pending|Where-Object {$_.Values.Kind -eq 'Address'})[0].Token
$check=Get-ChangeReview @{Token=$token}
Confirm-Fixture ($check.Fields.Decision -eq '补记·现值符合目标') 'receipt repair observation'
$repair=@{Mode='Save';Kind='Reconcile';Token=$token;Revision=$check.Stamp}
Confirm-Blocked {Invoke-CenterRequest $repair} '只允许'
$fixture.Dns.Dns4='192.0.2.77'
Confirm-Blocked {Complete-MissingReceipt $repair} '变化'
$fixture.Dns.Dns4='192.0.2.53'
$testDir=Get-CenterPath 'config-changes' $token
Protect-CenterRecord (Join-Path $testDir 'title.dat') (Get-ShortRecord (Read-CenterRecord 'config-changes' $token) '已核实')
Confirm-Fixture ((Get-RecordIndex 'config-changes' $token).Outcome -eq '待核实') 'missing receipt overrides stale index'
[void](Complete-MissingReceipt $repair)
Confirm-Blocked {Complete-MissingReceipt $repair} '变化'
Confirm-Fixture ((Read-CenterRecord config-changes $token).Outcome -ceq '补记·现值符合目标') 'repair never fabricates original success'
Confirm-Fixture ((Get-RecordIndex 'config-changes' $token).Outcome -ceq '补记·现值符合目标') 'repair updates stale index'
Confirm-Blocked {Get-UndoGroupSteps @{Token=$token}} '未确认'
foreach($family in 4,6){
    $hostIp=if($family -eq 4){'192.0.2.19'}else{'2001:db8::19'}
    $prefix=if($family -eq 4){24}else{64}
    $steps=@(foreach($card in $nic,$partnerNic){
        $fields=@{};$fields["Mode$family"]='static';$fields["Ip$family"]="$hostIp/$prefix"
        @{Kind='Address';Id=$card.InterfaceGuid;Index=$card.ifIndex;Name=$card.Name;Model=$card.InterfaceDescription;Fields=$fields}
        $prefix++
    })
    Confirm-Blocked {Convert-BundleSteps @{Steps=$steps}} '重复设置静态'
}
foreach($bad in '[abc]:80','127.1:80','1:8000','user@127.0.0.1:80','[::1]:0'){
    Confirm-Blocked {Test-ProxyEndpoint $bad} '代理|IPv4'
}
$listener=[Net.IPEndPoint]::new([ipaddress]'127.0.0.1',8123)
Confirm-Fixture (Test-LocalProxyListener '127.0.0.1' 8123 @($listener)) 'exact IPv4 listener'
Confirm-Fixture (!(Test-LocalProxyListener '::1' 8123 @($listener))) 'wrong family excluded'
Confirm-Fixture (!(Test-LocalProxyListener '127.0.0.2' 8123 @($listener))) 'wrong IP excluded'
$wild=[Net.IPEndPoint]::new([ipaddress]'::',8123)
Confirm-Fixture (Test-LocalProxyListener '::1' 8123 @($wild)) 'IPv6 wildcard'
Confirm-Fixture (!(Test-LocalProxyListener '127.0.0.1' 8123 @($wild))) 'no assumed dual mode'
Reset-StudioFixture
$request=@{Steps=@($first);Label='测试备份';Fields=@{Note='模拟快照备注'}}
$set=Save-ManualSnapshots $request
Confirm-Fixture ($set.Info -match '1 / 1') ('manual snapshot set '+$set.Detail)
$survey=Get-SnapshotSurvey $request
Confirm-Fixture ($survey.Items.Count -eq 0 -and $survey.Detail -match '0 项不同') ('no false snapshot changes '+$survey.Detail)
$fixture.Dns.Dns4='192.0.2.90'
$survey=Get-SnapshotSurvey $request
Confirm-Fixture ($survey.Items.Count -eq 1 -and $survey.Items[0].Values.Current -eq '192.0.2.90') 'multi-card survey field'
Confirm-Fixture ((Get-RecentSnapshotIds) -match [regex]::Escape(([guid]$nic.InterfaceGuid).ToString('D'))) 'verified backup reminder ignores inactive cards'
& {
    $stats=@{Queries=0}
    function Get-DnsClientCache {
        $stats.Queries++
        foreach($i in 0..2399){[pscustomobject]@{Entry="demo-$i.example";Type='A';TimeToLive=60;Data='192.0.2.8'}}
    }
    Assert-StudioDouble Get-DnsClientCache
    $req=@{Mode='Read';Kind='DnsCache';Fields=@{Paging='yes'}}
    $r=Get-CacheView $req
    Confirm-Fixture ($r.Items.Count -eq 256 -and $r.Fields.Total -eq '2400' -and $r.Token) 'first partial DNS reply'
    $req.Token=$r.Token
    $req.Fields.Offset='255'
    Confirm-Blocked {Get-CacheView $req} '过期'
    $next=256
    foreach($size in 1024,1024,96){
        $req.Fields.Offset=[string]$next
        $r=Get-CacheView $req
        Confirm-Fixture ($r.Items.Count -eq $size -and $r.Items[0].Title.StartsWith("demo-$next.example")) 'no repeated or missing cache row'
        $next+=$size
    }
    Confirm-Fixture ($stats.Queries -eq 1 -and !$r.Token -and !$script:CacheView -and $next -eq 2400) 'single read, release unfiltered data'
    Confirm-Blocked {Get-CacheView $req} '过期'
}
& {
    $test=@{Domain='';DNS=$false;Wake='Disabled';Neighbor='Enabled';Router='Enabled';Writes=0}
    function Get-DnsClient {[pscustomobject]@{InterfaceAlias=$nic.Name;ConnectionSpecificSuffix=$test.Domain;RegisterThisConnectionsAddress=$test.DNS;UseSuffixWhenRegistering=$false}}
    function Get-ItemProperty {[pscustomobject]@{Domain=$test.Domain}}
    function Get-CimInstance {[pscustomobject]@{SettingID=$nic.InterfaceGuid;DHCPEnabled=$true;DHCPLeaseObtained='9:00';DHCPLeaseExpires='15:00'}}
    function Get-NetAdapterPowerManagement {[pscustomobject]@{Name=$nic.Name;WakeOnMagicPacket=$test.Wake;ArpOffload='Unsupported'}}
    function Get-FamilyInterface($Card,$Family,$View){Get-ProtocolRows $Card $Family ActiveStore $View}
    function Get-ProtocolRows($Card,$Family,$Store) {
        [pscustomobject]@{InterfaceAlias=$Card.Name;InterfaceIndex=$Card.ifIndex;RouterDiscovery=$test.Router;NeighborUnreachabilityDetection=$test.Neighbor}
    }
    function Set-DnsClient($InputObject,$ConnectionSpecificSuffix,[switch]$ResetConnectionSpecificSuffix,$RegisterThisConnectionsAddress) {
        $test.Writes++
        if($ResetConnectionSpecificSuffix){$test.Domain=''}
        elseif($ConnectionSpecificSuffix){$test.Domain=$ConnectionSpecificSuffix}
        elseif($null -ne $RegisterThisConnectionsAddress){$test.DNS=$RegisterThisConnectionsAddress}
        else{throw 'missing DNS setter'}
    }
    function Set-NetAdapterPowerManagement($InputObject,[switch]$NoRestart,$WakeOnMagicPacket) {
        if(!$NoRestart -or $InputObject.Name -cne $nic.Name){throw 'restart must be suppressed'}
        $test.Writes++;$test.Wake=$WakeOnMagicPacket
    }
    function Set-NetIPInterface($InterfaceIndex,$AddressFamily,$RouterDiscovery,$NeighborUnreachabilityDetection) {
        if($InterfaceIndex -ne $nic.ifIndex -or $AddressFamily -notin 'IPv4','IPv6'){throw 'wrong interface'}
        $test.Writes++
        if($RouterDiscovery){if($AddressFamily -ne 'IPv6'){throw 'illegal family'};$test.Router=$RouterDiscovery}else{$test.Neighbor=$NeighborUnreachabilityDetection}
    }
    foreach($name in 'Get-DnsClient','Get-ItemProperty','Get-CimInstance','Get-NetAdapterPowerManagement','Get-ProtocolRows',
        'Set-DnsClient','Set-NetAdapterPowerManagement','Set-NetIPInterface'){Assert-StudioDouble $name}
    $items=Get-InterfaceOptions $nic
    Confirm-Fixture ($items.Items.Count -eq (Get-InterfaceOptionNames).Count -and $items.Detail.Contains('DHCP 租约') -and @($items.Items|Where-Object {$_.Values.Property -eq 'ArpOffload'}).Count -eq 0) 'capability gated controls'
    foreach($pair in @(@('Suffix','lab.example'),@('RegisterThisConnectionsAddress','Enabled'),@('WakeOnMagicPacket','Enabled'),
        @('Neighbor4','Disabled'),@('Neighbor6','Disabled'),@('RouterDiscovery','ControlledByDHCP'))){
        $target=@{Property=$pair[0];Value=$pair[1]};$journal=@{}
        $old=Read-InterfaceOption $nic $target
        Write-InterfaceOption $nic $target $old $journal
        Confirm-Fixture ($journal.AdapterOptions -and (Read-InterfaceOption $nic $target).Value -ceq $target.Value) ('verified setter '+$pair[0])
        Confirm-Blocked {Write-InterfaceOption $nic $target $old $journal} '变化|改变|不符|不一致'
        Write-InterfaceOption $nic $old $target @{}
        Confirm-Fixture ((Read-InterfaceOption $nic $old).Value -ceq $old.Value) ('reversed setter '+$pair[0])
    }
    Confirm-Fixture ($test.Writes -eq 12) 'no stale write after external changes'
    foreach($bad in 'aa..zz','hello/','-lab.example','a:b','a..','a b'){
        Confirm-Blocked {Convert-InterfaceOption @{Property='Suffix';Value=$bad}} '后缀'
    }
    function Get-FamilyInterface { [pscustomobject]@{NeighborUnreachabilityDetection='Disabled'} }
    Confirm-Blocked {Read-InterfaceOption $nic @{Property='Neighbor4'}} '一致'
    $calls=@{Power=0;Dns=0}
    function Get-NetAdapterPowerManagement {$calls.Power++;throw '无法读取电源功能'}
    function Get-DnsClient {$calls.Dns++;throw '无法读取客户端'}
    $failed=Get-InterfaceOptions $nic
    Confirm-Fixture ($calls.Power -eq 1 -and $calls.Dns -eq 1 -and @($failed.Items | Where-Object {$_.Detail -like '*无法读取电源功能*' -and !$_.Values.Count}).Count -eq 6) 'unsupported providers are read once per view and stay read-only'
    [void](Get-InterfaceOptions $nic)
    Confirm-Fixture ($calls.Power -eq 2 -and $calls.Dns -eq 2) 'refresh retries failed provider capabilities'
}
"Passed $script:count studio checks, provider doubles and isolated DPAPI store."
