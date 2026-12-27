#requires -Version 5.1
[CmdletBinding()]
param([switch]$AddressFixtureOnly)
# Simulate the Windows provider boundary. Every command that could change
# a device is shadowed by a local function, also checked before the tests run.
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
. (Join-Path (Split-Path -Parent $dev) '网卡操作.ps1') -Action Library
. (Join-Path $dev 'src\NetworkCenter.ps1')
$toolDirectory=Join-Path $dev ('test-results\运行明细\配置写入\fixture-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($toolDirectory)
$script:count=0
function Confirm-Fixture([bool]$Ok,[string]$Why) {
    if (!$Ok) { throw "Failed: $Why" }
    $script:count++
}
function Confirm-Blocked([scriptblock]$Block,[string]$Reason) {
    $errorText=''
    try { [void](& $Block) } catch { $errorText=$_.Exception.Message }
    Confirm-Fixture ($errorText -match $Reason) "Expected $Reason. Got $errorText"
}
$nic=[pscustomobject]@{InterfaceGuid=[guid]'11111111-1111-1111-1111-111111111111';ifIndex=50114;InterfaceDescription='Test board';Name='模拟网卡';InterfaceAdminStatus=1;Status='Up'}
$partnerNic=[pscustomobject]@{InterfaceGuid=[guid]'22222222-2222-2222-2222-222222222222';ifIndex=50115;InterfaceDescription='Test board 2';Name='模拟网卡 2';InterfaceAdminStatus=1;Status='Up'}
$fixture=@{Ip=@{ActiveStore=@();PersistentStore=@()};Route=@{ActiveStore=@();PersistentStore=@()}
    Dns=@{Dns4='auto';Dns6='auto'};FailDad=$false;Answer=$true;Calls=@();Ports=@();Domain=$null;Rule=$null}
$unlimited=[timespan]::FromSeconds([uint32]::MaxValue)
function Add-Call([string]$Text) { $fixture.Calls+=$Text }
function Get-NetAdapter { $nic; $partnerNic }
function Get-LinkHint { '模拟连接' }
function Wait-CenterDecision { return $fixture.Answer }
function Get-FamilyRows($Card,[int]$Family,[string]$Type,[string]$Store) {
    Confirm-Fixture ($Card.ifIndex -eq 50114) 'only fixture adapter may be read'
    $fixture[$Type][$Store] | Where-Object { $_.AddressFamily -ceq "IPv$Family" }
}
function Get-FamilyInterface($Card,[int]$Family) {
    [pscustomobject]@{InterfaceIndex=$Card.ifIndex;Dhcp=$fixture["Dhcp$Family"]}
}
function Read-ProtocolOption($Card,$Key) {
    [pscustomobject]@{Data=@{Stored=$fixture.Dns[$Key]};DnsRow=@{Key=$Key;Index=$Card.ifIndex}}
}
function Set-DnsClientServerAddress($InputObject,[string[]]$ServerAddresses,[switch]$ResetServerAddresses) {
    Confirm-Fixture ($InputObject.Index -eq 50114 -and $InputObject.Key -in 'Dns4','Dns6') 'specific family DNS object'
    $fixture.Dns[$InputObject.Key]=if ($ResetServerAddresses) {'auto'}else{$ServerAddresses -join ','}
    Add-Call "DNS $($InputObject.Key)"
}
function Set-NetIPInterface($InterfaceIndex,$AddressFamily,$Dhcp,$AutomaticMetric,$InterfaceMetric,$WeakHostSend,$WeakHostReceive,$Forwarding,$NlMtuBytes) {
    Confirm-Fixture ($InterfaceIndex -eq 50114 -and $AddressFamily -in 'IPv4','IPv6') 'interface identity'
    if ($Dhcp) { $fixture["Dhcp"+$AddressFamily[-1]]=$Dhcp }
    $fixture.Stack=$PSBoundParameters
    Add-Call "IPInterface $AddressFamily $Dhcp"
}
function Get-PolicyTargets([string]$Store) {
    if ($Store) { $Store } else { 'ActiveStore'; 'PersistentStore' }
}
function New-NetIPAddress($InterfaceIndex,$AddressFamily,$IPAddress,$PrefixLength,$PolicyStore) {
    Confirm-Fixture ($InterfaceIndex -eq 50114) 'new address scoped'
    foreach ($s in (Get-PolicyTargets $PolicyStore)) {
        if (@($fixture.Ip[$s]|Where-Object IPAddress -eq $IPAddress).Count) { throw 'duplicate create' }
        $state=if ($fixture.FailDad -and $s -eq 'ActiveStore' -and $IPAddress -eq '192.0.2.99') { 'Duplicate' } else { 'Preferred' }
        $fixture.Ip[$s]+=[pscustomobject]@{IPAddress=$IPAddress;PrefixLength=$PrefixLength;AddressFamily=$AddressFamily;PrefixOrigin='Manual';AddressState=$state;Type='Unicast';SkipAsSource=$false}
    }
    if ($AddressFamily -eq 'IPv6') { $fixture.Dhcp6='Disabled' }
    Add-Call "AddAddress $IPAddress"
}
function Remove-NetIPAddress($InterfaceIndex,$AddressFamily,$IPAddress,$PrefixLength,$PrefixOrigin,$PolicyStore,$Confirm) {
    Confirm-Fixture ($InterfaceIndex -eq 50114 -and $PolicyStore -and $PrefixOrigin -eq 'Manual' -and $Confirm -eq $false) 'exact address removal'
    $list=@($fixture.Ip[$PolicyStore]); $fixture.Ip[$PolicyStore]=@($list | Where-Object {
        $_.IPAddress -ne $IPAddress -or $_.PrefixLength -ne $PrefixLength -or $_.PrefixOrigin -ne $PrefixOrigin -or $_.AddressFamily -ne $AddressFamily
    })
    Confirm-Fixture ($list.Count -eq 1+$fixture.Ip[$PolicyStore].Count) 'one matching address removed'
    Add-Call "RemoveAddress $IPAddress $PolicyStore"
}
function New-NetRoute($InterfaceIndex,$DestinationPrefix,$NextHop,$RouteMetric,$AddressFamily,$PolicyStore,$Protocol='NetMgmt') {
    Confirm-Fixture ($InterfaceIndex -eq 50114 -and $Protocol -eq 'NetMgmt') 'new route scoped'
    foreach ($s in (Get-PolicyTargets $PolicyStore)) {
        $fixture.Route[$s]+=[pscustomobject]@{NextHop=$NextHop;DestinationPrefix=$DestinationPrefix;RouteMetric=$RouteMetric;AddressFamily=$AddressFamily
            ValidLifetime=$unlimited;PreferredLifetime=$unlimited;Protocol='NetMgmt';Publish='No'}
    }
    Add-Call "AddRoute $NextHop $PolicyStore"
}
function Remove-NetRoute($InterfaceIndex,$AddressFamily,$DestinationPrefix,$NextHop,$Protocol,$PolicyStore,$Confirm) {
    Confirm-Fixture ($InterfaceIndex -eq 50114 -and $PolicyStore -and $Protocol -eq 'NetMgmt' -and $Confirm -eq $false) 'exact route removal'
    $list=@($fixture.Route[$PolicyStore]); $fixture.Route[$PolicyStore]=@($list | Where-Object {
        $_.DestinationPrefix -ne $DestinationPrefix -or $_.NextHop -ne $NextHop -or $_.Protocol -ne $Protocol -or $_.AddressFamily -ne $AddressFamily
    })
    Confirm-Fixture ($list.Count -eq 1+$fixture.Route[$PolicyStore].Count) 'one matching route removed'
    Add-Call "RemoveRoute $NextHop $PolicyStore"
}
function Set-NetRoute($InterfaceIndex,$AddressFamily,$DestinationPrefix,$NextHop,$Protocol,$PolicyStore,$RouteMetric,$Confirm) {
    $list=@($fixture.Route[$PolicyStore] | Where-Object { $_.DestinationPrefix -eq $DestinationPrefix -and $_.NextHop -eq $NextHop -and $_.Protocol -eq $Protocol -and $_.AddressFamily -eq $AddressFamily })
    Confirm-Fixture ($InterfaceIndex -eq 50114 -and $list.Count -eq 1 -and $Confirm -eq $false) 'one matching route edited'
    $list[0].RouteMetric=$RouteMetric
    Add-Call "UpdateRoute $NextHop $PolicyStore"
}
function New-TestRequest($Kind,$Fields) {
    $req=[pscustomobject]@{Mode='Preview';Kind=$Kind;Id=$nic.InterfaceGuid.ToString('D');Name=$nic.Name;Model=$nic.InterfaceDescription;Index=$nic.ifIndex;Fields=$Fields;Token='';Stamp=''}
    $req.Stamp=(Invoke-CenterRequest $req).Stamp
    $req
}
function Test-AddressWrites {
    $fixture.Dhcp4='Enabled'; $fixture.Dhcp6='Enabled'
    $fixture.Ip.ActiveStore=@(
        [pscustomobject]@{PrefixOrigin='Dhcp';AddressFamily='IPv4';IPAddress='198.51.100.33'},
        [pscustomobject]@{PrefixOrigin='RouterAdvertisement';AddressFamily='IPv6';IPAddress='2001:db8:8::40'})
    $fixture.Route.ActiveStore=@(
        [pscustomobject]@{Protocol='NetMgmt';AddressFamily='IPv4';DestinationPrefix='0.0.0.0/0';NextHop='198.51.100.1';ValidLifetime=[timespan]::FromDays(2);PreferredLifetime=$unlimited},
        [pscustomobject]@{Protocol='RouterAdvertisement';AddressFamily='IPv6';DestinationPrefix='::/0';NextHop='fe80::2'})
    $fields=@{Mode4='static';Ip4='192.0.2.5/24,192.0.2.6/255.255.255.0';Gw4='192.0.2.1@22,192.0.2.2@45';Dns4='192.0.2.53,192.0.2.54'
        Mode6='static';Ip6='2001:db8::22/64';Gw6='fe80::1@11';Dns6='2001:db8::53'}
    $req=New-TestRequest 'Address' $fields
    $original=Read-AddressPlan $nic $fields
    $result=Invoke-CenterTransaction $req
    $normalized=Convert-AddressPlan $fields
    Confirm-Fixture ($result.Status -eq '已核实' -and (Test-Maps (Read-AddressPlan $nic $fields) $normalized)) 'both families and both stores'
    Confirm-Fixture ($fixture.Dhcp6 -eq 'Enabled' -and $fixture.Dhcp4 -eq 'Disabled') 'preserve v6 DHCP mode'
    Confirm-Fixture ($fixture.Ip.ActiveStore.Count -eq 5 -and $fixture.Route.ActiveStore.Count -eq 5) 'leases and SLAAC not removed'
    $history=[pscustomobject]@{Mode='Preview';Kind='History';Token=$result.Token;Stamp=''}
    $history.Stamp=(Resolve-CenterPlan $history).Stamp
    [void](Invoke-CenterTransaction $history)
    Confirm-Fixture (Test-Maps (Read-AddressPlan $nic $fields) $original) 'restore DHCP and DNS from encrypted record'
    Confirm-Fixture ($fixture.Ip.ActiveStore.Count -eq 2 -and $fixture.Route.ActiveStore.Count -eq 2 -and !$fixture.Route.PersistentStore.Count) 'automatic routes preserved'
    $fixture.Answer=$false
    $temp=Invoke-CenterTransaction $req
    Confirm-Fixture ($temp.Status -eq '已回滚' -and (Test-Maps (Read-AddressPlan $nic $fields) $original)) 'full dual-stack rollback'
    $fixture.Answer=$true; $fixture.FailDad=$true
    $bad=@{Mode4='static';Ip4='192.0.2.99/24';Gw4='192.0.2.1@8';Dns4='192.0.2.53'}
    Confirm-Blocked { Invoke-CenterTransaction (New-TestRequest 'Address' $bad) } '异常已回滚.*冲突'
    Confirm-Fixture (Test-Maps (Read-AddressPlan $nic $fields) $original) 'DAD failure can remove its own duplicate and restore DHCP'
    $fixture.FailDad=$false
    $unrelated=[pscustomobject]@{PrefixOrigin='Manual';AddressFamily='IPv4';IPAddress='203.0.113.4';PrefixLength=24;AddressState='Preferred'}
    $fixture.Ip.ActiveStore+=$unrelated
    Confirm-Blocked { Set-AddressPlan $nic $original (Convert-AddressPlan $bad) -Recover } '预览以外'
    Confirm-Fixture ($unrelated -in $fixture.Ip.ActiveStore) 'do not remove unexpected third-party entry'
    $fixture.Ip.ActiveStore=@($fixture.Ip.ActiveStore|Where-Object { $_ -ne $unrelated })
}
function Test-RouteWrites {
    foreach ($v in 4,6) {
        $fields=if($v -eq 4){@{Dest='203.0.113.0/24';Hop='192.0.2.1';Cost='1';Lifetime='active'}}else{@{Dest='2001:db8::/32';Hop='fe80::1';Cost='1';Lifetime='active'}}
        $before=Get-RouteState $nic $fields
        foreach ($step in 'active','persistent','persistent','active','absent') {
            $fields.Lifetime=$step
            $fields.Cost=[string]([int]$fields.Cost+1)
            $target=Convert-RoutePlan $fields
            Set-RoutePlan $nic $target $before
            $actual=Get-RouteState $nic $fields
            Confirm-Fixture (Test-Maps $actual $target) "IPv$v $step transition"
            $before=$actual
        }
    }
    Confirm-Blocked { Get-RouteState $nic @{Dest='0.0.0.0/0';Hop='198.51.100.1'} } '不可覆盖'
    Confirm-Fixture ($fixture.Route.ActiveStore.Count -eq 2 -and !$fixture.Route.PersistentStore.Count) 'only two original automatic routes remain'
}

function Assert-Mocks([string[]]$Names) {
    foreach ($name in $Names) {
        $c=Get-Command $name -CommandType Function -ErrorAction Stop
        if ($c.ScriptBlock.File -cne $PSCommandPath) { throw "Provider guard: $name is not a test double" }
    }
}
Assert-Mocks @('Get-NetAdapter','Get-FamilyRows','Get-FamilyInterface','Set-NetIPInterface','Set-DnsClientServerAddress','New-NetIPAddress','Remove-NetIPAddress','Remove-NetRoute','New-NetRoute','Set-NetRoute','Get-LinkHint','Wait-CenterDecision')
if ($AddressFixtureOnly) { return }
Test-AddressWrites
Test-RouteWrites
"Passed $script:count address and route provider checks. No real network calls."
function Disable-NetAdapter($InputObject,$Confirm) {
    Confirm-Fixture ($InputObject -eq $nic -and $Confirm -eq $false) 'disable uses exact device'
    $nic.InterfaceAdminStatus=2; $nic.Status='Disabled'
}
function Enable-NetAdapter($InputObject,$Confirm) {
    Confirm-Fixture ($InputObject -eq $nic -and $Confirm -eq $false) 'enable uses exact device'
    $nic.InterfaceAdminStatus=1; $nic.Status='Up'
}
function Restart-NetAdapter($InputObject,$Confirm) {
    Confirm-Fixture ($InputObject -eq $nic -and $Confirm -eq $false) 'restart uses exact device'
    Add-Call 'Restart'
}
function Rename-NetAdapter($InputObject,$NewName,$Confirm) {
    Confirm-Fixture ($InputObject -eq $nic -and $Confirm -eq $false) 'rename uses exact device'
    $nic.Name=$NewName
}
function Get-CimInstance($ClassName,$Filter) {
    Confirm-Fixture ($ClassName -ceq 'Win32_NetworkAdapterConfiguration' -and $Filter -ceq 'InterfaceIndex = 50114') 'renew lease filter'
    [pscustomobject]@{SettingID=$nic.InterfaceGuid;DHCPEnabled=$true;IPEnabled=$true}
}
function Invoke-CimMethod($InputObject,$MethodName) {
    Confirm-Fixture ($InputObject.SettingID -eq $nic.InterfaceGuid -and $MethodName -ceq 'RenewDHCPLease') 'renew lease without release'
    [pscustomobject]@{ReturnValue=0}
}
function Read-NetworkCategory { $fixture.Category }
function Get-ConnectedNetworkId { 'test-network-1' }
function Set-NetConnectionProfile($InputObject,$NetworkCategory,$Confirm) {
    Confirm-Fixture ($InputObject -eq $fixture.Category -and !$Confirm) 'network profile bound by object'
    $fixture.Category.NetworkCategory=$NetworkCategory
}
function Get-NetAdapterAdvancedProperty($Name,[switch]$IncludeHidden) {
    Confirm-Fixture ($IncludeHidden -and $Name -eq $nic.Name) 'query exact driver property list'
    $fixture.Driver
}
function Set-NetAdapterAdvancedProperty($InputObject,$DisplayValue,[switch]$NoRestart) {
    Confirm-Fixture ($InputObject -eq $fixture.Driver -and $NoRestart) 'driver must not restart'
    $fixture.Driver.DisplayValue=$DisplayValue
}
function Get-DnsClientNrptRule { if ($fixture.Domain) { $fixture.Domain } }
function Add-DnsClientNrptRule($Namespace,$NameServers,$Comment) {
    Confirm-Fixture ($Comment -ceq 'WindowsNetworkTool/2/NRPT' -and $NameServers.Count -eq 2) 'label new NRPT rules'
    $fixture.Domain=[pscustomobject]@{Name='rule1';Namespace=$Namespace;NameServers=$NameServers;Comment=$Comment}
}
function Set-DnsClientNrptRule($Name,$NameServers) {
    Confirm-Fixture ($Name -ceq $fixture.Domain.Name) 'exact NRPT update'
    $fixture.Domain.NameServers=$NameServers
}
function Remove-DnsClientNrptRule($Name,[switch]$Force) {
    Confirm-Fixture ($Force -and $Name -ceq $fixture.Domain.Name) 'exact NRPT remove'
    $fixture.Domain=$null
}
function Get-PortEntries { $fixture.Ports }
function Invoke-AdapterNetsh($Netsh,[string[]]$Arguments,[switch]$PortProxy,[switch]$Changing) {
    Confirm-Fixture ($PortProxy -and $Changing -and $Netsh -eq (Join-Path $env:WINDIR 'System32\netsh.exe')) 'restricted port command'
    $cmd=$Arguments -join ' '
    Confirm-Fixture ($cmd -cmatch '^interface portproxy (?:add|set|delete) v[46]tov[46] listenaddress=[a-f0-9.:]+ listenport=[0-9]{1,5} protocol=tcp(?: connectaddress=[a-f0-9.:]+ connectport=[0-9]{1,5})?$') 'fixed command arguments'
    Add-Call $cmd
}
function Read-FirewallRule { if ($fixture.Rule) { $fixture.Rule } }
function New-NetFirewallRule($Name,$Description,$InterfaceAlias,$Protocol,$LocalPort,$Action,$Direction,$Profile,$RemoteAddress,$PolicyStore,$Enabled) {
    Confirm-Fixture ($Name -ceq ('WindowsNetworkTool-'+$nic.InterfaceGuid.ToString('N')+'-UDP-10000') -and $Description -ceq 'WindowsNetworkTool/2/LocalSubnet') 'firewall rule ownership'
    Confirm-Fixture ($InterfaceAlias -ceq $nic.Name -and $Protocol -ceq 'UDP' -and $LocalPort -eq 10000 -and $Action -ceq 'Allow' -and $Direction -ceq 'Inbound' -and $Profile -ceq 'Private' -and $RemoteAddress -ceq 'LocalSubnet' -and $PolicyStore -ceq 'PersistentStore' -and $Enabled -eq 'True') 'restricted inbound firewall scope'
    $fixture.Rule=[pscustomobject]@{Name=$Name}
}
function Remove-NetFirewallRule($InputObject,$Confirm) {
    Confirm-Fixture ($InputObject -eq $fixture.Rule -and !$Confirm) 'remove exact owned firewall rule'
    $fixture.Rule=$null
}
function Get-SharingContext($Card,$Partner) {
    Confirm-Fixture ($Card -eq $nic -and $Partner -eq $partnerNic.InterfaceGuid.ToString('D')) 'selected sharing pair'
    $fixture.Ics.Sharing=if ($fixture.Ics.A.Config.Enabled) {'on'}else{'off'}
    $fixture.Ics
}
function Test-PartialStackRecovery {
    $plan=[pscustomobject]@{Card=$nic;Id=$nic.InterfaceGuid.ToString('D');Kind='Stack';Reversible=$true
        Before=@{Property='Mtu4';Value='1500'};After=@{Property='Mtu4';Value='1380'}}
    function Read-ProtocolOption { @{Data=$fixture.Split} }
    function Set-NetIPInterface($InterfaceIndex,$AddressFamily,$NlMtuBytes) {
        Confirm-Fixture ($InterfaceIndex -eq $nic.ifIndex -and $AddressFamily -eq 'IPv4' -and $NlMtuBytes -eq 1500) 'partial MTU recovery exact parameters'
        $fixture.Split=@{Current='1500';Stored='1500'}; $fixture.RecoveryCount++
    }
    $fixture.RecoveryCount=0
    foreach ($pair in @(@{Current='1380';Stored='1500'},@{Current='1500';Stored='1380'})) {
        $fixture.Split=$pair
        Restore-CenterPlan $plan
        Confirm-Fixture ($fixture.Split.Current -eq '1500' -and $fixture.Split.Stored -eq '1500') 'restore only reviewed pair'
    }
    $fixture.Split=@{Current='1380';Stored='1450'}
    Confirm-Blocked {Restore-CenterPlan $plan} '配置不同'
    $fixture.Split=@{Current='1380';Stored='1500'}
    Confirm-Blocked {Restore-CenterPlan $plan -Verified} '配置不同'
    Confirm-Fixture ($fixture.RecoveryCount -eq 2) 'third-party and countdown changes not overwritten'
    function Get-AdapterStores { @{Active=@{AutomaticMetric='Enabled';InterfaceMetric=20};Saved=@{AutomaticMetric='Disabled';InterfaceMetric=0}} }
    $plan.Before=@{Property='Metric4';Value='0'}; $plan.After=@{Property='Metric4';Value='auto'}
    Confirm-Fixture (Test-PartialStack $nic $plan) 'zero-to-auto split'
    $plan.Before.Value='5'
    Confirm-Fixture (!(Test-PartialStack $nic $plan)) 'unrelated manual metric'
    function Get-FamilyInterface { @{WeakHostSend='Enabled';WeakHostReceive='Disabled'} }
    function Get-ProtocolRows { @{WeakHostSend='Disabled';WeakHostReceive='Disabled'} }
    $plan.Before=@{Property='Host6';Value='strong'}; $plan.After=@{Property='Host6';Value='send'}
    Confirm-Fixture (Test-PartialStack $nic $plan) 'host mode split'
}
function Test-ExtraGuards {
    # Use a local scope so these doubles cannot affect unrelated assertions.
    function Get-FamilyRows { return }
    $sig=Get-SharedAddressStamp $partnerNic
    $plan=[pscustomobject]@{Partner=$partnerNic;PartnerStamp=$sig;Card=$nic;Id=$nic.InterfaceGuid.ToString('D')
        Kind='Sharing';After=@{Sharing='on'};Before=@{Sharing='off'}}
    $fixture.Dns.Dns4='192.0.2.100'
    Confirm-Blocked {Restore-CenterPlan $plan -Verified} '接收端.*改变'
    $fixture.Dns.Dns4='auto'
    Confirm-Fixture ((Get-SharedAddressStamp $partnerNic) -ceq $sig) 'sharing partner restored to prior DNS fingerprint'
    function Get-AdapterStores { @{Active=@{AutomaticMetric='Disabled';InterfaceMetric=10;Forwarding='Enabled'};Saved=$null} }
    Confirm-Blocked {Read-StackPlan $nic @{Property='Metric4'} -VerifyStored} '持久跃点'
    Confirm-Blocked {Read-StackPlan $nic @{Property='Forward4'} -VerifyStored} '持久转发'
    function Get-NetworkNodes {
        @{InstanceId='USB\VID_DEMO\01';Present=$true;ConfigManagerErrorCode=22;FriendlyName='disabled'}
        @{InstanceId='USB\VID_DEMO\02';Present=$false;ConfigManagerErrorCode=45;FriendlyName='absent'}
        @{InstanceId='ROOT\NET\03';Present=$false;ConfigManagerErrorCode=45;FriendlyName='software'}
        @{InstanceId='PCI\VEN_0000\04';Present=$true;ConfigManagerErrorCode=0;FriendlyName='online'}
    }
    $old=Get-OldDeviceView
    Confirm-Fixture ($old.Items.Count -eq 1 -and $old.Items[0].Title.StartsWith('absent')) 'exclude disabled, present and software nodes'
}
function Test-OtherProviders {
    foreach($key in 'Metric4','Metric6') {
        Set-StackPlan $nic @{Property=$key;Value='0'}
        Confirm-Fixture ($fixture.Stack.ContainsKey('InterfaceMetric') -and $fixture.Stack.InterfaceMetric -eq 0 -and $fixture.Stack.AutomaticMetric -ceq 'Disabled') 'manual zero preserved'
        Set-StackPlan $nic @{Property=$key;Value='auto'}
        Confirm-Fixture (!$fixture.Stack.ContainsKey('InterfaceMetric') -and $fixture.Stack.AutomaticMetric -ceq 'Enabled') 'automatic metric has no fixed value'
    }
    foreach($key in 'Host4','Host6') {
        foreach($mode in 'strong','send','receive','weak') {
            Set-StackPlan $nic @{Property=$key;Value=$mode}
            Confirm-Fixture ((($fixture.Stack.WeakHostSend -eq 'Enabled') -eq ($mode -in 'send','weak')) -and (($fixture.Stack.WeakHostReceive -eq 'Enabled') -eq ($mode -in 'receive','weak'))) 'host flags'
        }
    }
    Set-StackPlan $nic @{Property='Mtu4';Value='1480'}
    Confirm-Fixture ($fixture.Stack.NlMtuBytes -eq 1480 -and $fixture.Stack.AddressFamily -eq 'IPv4') 'v4 MTU'
    Set-StackPlan $nic @{Property='Forward6';Value='Disabled'}
    Confirm-Fixture ($fixture.Stack.Forwarding -ceq 'Disabled' -and $fixture.Stack.AddressFamily -eq 'IPv6') 'v6 forwarding'
    foreach ($state in 'off','on') {
        Set-DevicePlan $nic @{Control='Power';Value=$state}
        Confirm-Fixture ((Get-DeviceStatus $nic) -eq $state) 'power state'
    }
    Set-DevicePlan $nic @{Control='Restart'}
    Set-DevicePlan $nic @{Control='Renew'}
    $fixture.Dhcp4='Disabled'
    Confirm-Blocked { Set-DevicePlan $nic @{Control='Renew'} } '放弃续租'
    $fixture.Dhcp4='Enabled'
    $old=$nic.Name
    Set-DevicePlan $nic @{Control='Rename';Value='改名模拟'}
    Confirm-Fixture ($nic.Name -ceq '改名模拟') 'rename'
    Set-DevicePlan $nic @{Control='Rename';Value=$old}
    $fixture.Category=[pscustomobject]@{Name='模拟网络';NetworkCategory='Public'}
    Set-DevicePlan $nic @{Control='Category';Value='Private';Network='模拟网络';NetworkId='test-network-1'}
    Confirm-Fixture ($fixture.Category.NetworkCategory -ceq 'Private') 'profile category'
    Confirm-Blocked { Set-DevicePlan $nic @{Control='Category';Value='Private';Network='另一个网络'} } '已切换'
    $fixture.Driver=[pscustomobject]@{Name=$nic.Name;DisplayName='测试驱动';RegistryKeyword='*Test';DisplayValue='关';ValidDisplayValues=@('开','关')}
    Confirm-Blocked {Write-CenterState 'Driver' $nic @{Property='*Test';Value='开'}} '仅开放预览'
    Confirm-Fixture ($fixture.Driver.DisplayValue -ceq '关') 'unapproved driver not touched'
    &{
        # Approve only this synthetic device and its one mock property in the provider test.
        function Test-HardwareWritesEnabled($Card,$Keyword){
            $Card.InterfaceGuid -eq $nic.InterfaceGuid -and $Keyword -ceq '*Test'
        }
        Write-CenterState 'Driver' $nic @{Property='*Test';Value='开'}
        Confirm-Fixture ($fixture.Driver.DisplayValue -ceq '开') 'allowed driver change'
        Confirm-Blocked { Write-CenterState 'Driver' $nic @{Property='*Test';Value='其他'} } '可选列表'
    }
    Confirm-Blocked {Write-CenterState 'Driver' $nic @{Property='*Test';Value='关'}} '仅开放预览'
    $domain=Convert-DomainPlan @{Domain='.demo.example';Rule='set';Servers='192.0.2.53,2001:db8::53'}
    Set-DomainPlan $domain
    Confirm-Fixture (Test-Maps (Read-CenterState Domain $null $domain) $domain) 'NRPT create readback'
    $domain.Servers='192.0.2.54'
    Set-DomainPlan $domain
    Confirm-Fixture (Test-Maps (Read-CenterState Domain $null $domain) $domain) 'NRPT update'
    $fixture.Domain.Comment='other'
    Confirm-Blocked { Set-DomainPlan $domain } '其他程序'
    $fixture.Domain.Comment='WindowsNetworkTool/2/NRPT'
    $domain.Rule='absent'
    Set-DomainPlan $domain
    Confirm-Fixture (!$fixture.Domain) 'removed one owned rule'
    $v4=Convert-PortPlan @{Listen='127.0.0.1';Port='3000';Remote='192.0.2.9';Other='80';Rule='set'}
    $v6=Convert-PortPlan @{Listen='127.0.0.1';Port='3000';Remote='2001:db8::9';Other='80';Rule='set'}
    Set-PortPlan $v4
    Confirm-Fixture ($fixture.Calls[-1] -clike '*add v4tov4 *') 'add v4'
    $fixture.Ports=@([pscustomobject]@{Values=$v4;Verified=$true})
    Set-PortPlan $v4
    Confirm-Fixture ($fixture.Calls[-1] -clike '*set v4tov4 *') 'same family'
    Set-PortPlan $v6
    Confirm-Fixture ($fixture.Calls[-2] -clike '*delete v4tov4 *' -and $fixture.Calls[-1] -clike '*add v4tov6 *') 'replace across address families'
    $fixture.Ports[0].Verified=$false
    Confirm-Blocked { Set-PortPlan $v6 } '已停止'
    $fw=Convert-FirewallPlan @{Transport='UDP';Port='10000';Rule='set'}
    Set-FirewallPlan $nic $fw
    $fw.Rule='absent'
    Set-FirewallPlan $nic $fw
    Confirm-Fixture (!$fixture.Rule) 'firewall removal'
    $fixture.Ics=@{Other=$partnerNic;Sharing='off'}
    foreach($part in 'A','B') {
        $obj=[pscustomobject]@{Enabled=$false;Role=-1;Fail=$false}
        $obj | Add-Member -MemberType ScriptMethod -Name EnableSharing -Value { param([int]$Role)
            if ($this.Fail) {throw '模拟接收端失败'}
            $this.Enabled=$true; $this.Role=$Role
        }
        $obj | Add-Member -MemberType ScriptMethod -Name DisableSharing -Value { $this.Enabled=$false; $this.Role=-1 }
        $fixture.Ics[$part]=@{Config=$obj}
    }
    $pair=@{Partner=$partnerNic.InterfaceGuid.ToString('D');Sharing='on'}
    Set-SharingPlan $nic $pair
    Confirm-Fixture ($fixture.Ics.A.Config.Role -eq 0 -and $fixture.Ics.B.Config.Role -eq 1) 'public and private in right order'
    $pair.Sharing='off'
    Set-SharingPlan $nic $pair
    Confirm-Fixture (!$fixture.Ics.A.Config.Enabled -and !$fixture.Ics.B.Config.Enabled) 'both sharing endpoints off'
    $pair.Sharing='on'; $fixture.Ics.B.Config.Fail=$true
    Confirm-Blocked { Set-SharingPlan $nic $pair } '模拟接收端失败'
    Confirm-Fixture (!$fixture.Ics.A.Config.Enabled -and !$fixture.Ics.B.Config.Enabled) 'compensate first endpoint on failure'
}
Assert-Mocks @('Disable-NetAdapter','Enable-NetAdapter','Restart-NetAdapter','Rename-NetAdapter','Get-CimInstance','Invoke-CimMethod','Set-NetConnectionProfile',
    'Set-NetAdapterAdvancedProperty','Get-NetAdapterAdvancedProperty','Get-DnsClientNrptRule','Add-DnsClientNrptRule','Set-DnsClientNrptRule','Remove-DnsClientNrptRule',
    'Invoke-AdapterNetsh','Get-PortEntries','New-NetFirewallRule','Remove-NetFirewallRule','Get-SharingContext')
Test-OtherProviders
Test-PartialStackRecovery
Test-ExtraGuards
"Passed $script:count total simulated provider assertions. No real network calls."
