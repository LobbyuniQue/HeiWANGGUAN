#requires -Version 5.1
# In-memory simulation. Reuse all provider guards. The metadata store is also
# simulated here, since the real encrypted store has its own integration tests.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
function New-RepairDirectory { 'C:\unit-test\20000101-000000-abcd1234' }
function Protect-CenterRecord($Path,$Data) { $fixture[[IO.Path]::GetFileName($Path)]=$Data }
function Get-RepairDigest { return ('B'*64) }

$totalFaults=0

function New-SimulatedNetwork {
 $script:fixture=@{Ip=@{ActiveStore=@();PersistentStore=@()};Route=@{ActiveStore=@();PersistentStore=@()};Dns=@{Dns4='auto';Dns6='auto'};FailDad=$false;Answer=$true;Calls=@();Ports=@();Domain=$null;Rule=$null;Dhcp4='Enabled';Dhcp6='Enabled';FaultAt=0 }
}
function Add-Call([string]$Text){
 $fixture.Calls+=$Text
 if($fixture.FaultAt -eq $fixture.Calls.Count){throw ('simulated failure after provider '+$Text)}
}
$original=@{Mode4='static';Ip4='192.0.2.5/24';Gw4='192.0.2.1@22';Dns4='192.0.2.53';Mode6='static';Ip6='2001:db8::22/64';Gw6='fe80::1@11';Dns6='2001:db8::53'}
$second=@{Mode4='static';Ip4='198.51.100.7/24,198.51.100.8/24';Gw4='198.51.100.1@14';Dns4='198.51.100.53';Mode6='static';Ip6='2001:db8:1::21/64,2001:db8:1::22/64';Gw6='fe80::2@6';Dns6='2001:db8:1::53'}
$auto=@{Mode4='auto';Mode6='auto';Dns4='auto';Dns6='auto'}
foreach ($mode in 'auto->static','static->static','static->auto'){
 $target=if($mode -eq 'static->auto'){$auto}else{$second}
 $bad=@();$falseRestored=0;$ok=0;$manual=0
 foreach($j in 0..64) {
   if($j -gt 0 -and $j -gt $limit) {break}
   New-SimulatedNetwork
   if ($mode -ne 'auto->static'){[void](Invoke-CenterTransaction (New-TestRequest Address $original))}
   $before=Read-AddressPlan $nic $target
   $before6=$fixture.Dhcp6
   $fixture.Calls=@();$fixture.FaultAt=$j
   $r=New-TestRequest Address $target
   try{$ret=Invoke-CenterTransaction $r; if($j){throw 'missing simulated failure'}}catch{if(!$j -or $_.Exception.Message -eq 'missing simulated failure'){throw}}
   if($j -eq 0) {$limit=$fixture.Calls.Count;continue}
   $same=$false
   try{$after=Read-AddressPlan $nic $target;$same=(Test-Maps $before $after) -and $fixture.Dhcp6 -eq $before6}catch{}
   $outcome=$fixture['result.dat'].Outcome
   if($same -and $outcome -eq '异常已回滚'){$ok++}
   else {
     $bad+=("$j "+$fixture.Calls[$j-1]+' -> '+$outcome+' same='+$same+' dhcp6='+$fixture.Dhcp6)
     if(!$same -and $outcome -eq '异常已回滚'){$falseRestored++}
     if($outcome -eq '需手动复查'){$manual++}
   }
 }
 [pscustomobject]@{mode=$mode;failpoints=$limit;passed=$ok;falseRestored=$falseRestored;manual=$manual;detail=$bad}|ConvertTo-Json -Compress

 if($bad.Count){throw "Incomplete compensation in $mode"}
 $totalFaults+=$ok
}
if($totalFaults -lt 38){throw 'Not all provider failure points were exercised'}
New-SimulatedNetwork
& {
 function Wait-CenterDecision { $fixture.Ip.ActiveStore[0].AddressState='Duplicate';return $false }
 $late=Invoke-CenterTransaction (New-TestRequest Address $original)
 Confirm-Fixture ($late.Status -eq '已回滚' -and $fixture.Dhcp6 -eq 'Enabled' -and $fixture.Dhcp4 -eq 'Enabled' -and !$fixture.Ip.ActiveStore.Count -and !$fixture.Ip.PersistentStore.Count -and !$fixture.Route.ActiveStore.Count -and $fixture.Dns.Dns4 -eq 'auto') 'late duplicate restores only previewed addresses'
}
New-SimulatedNetwork
& {

foreach($kind in 'Address','Stack') {
 $fixture.Dns.Dns4='192.0.2.51';$fixture.Calls=@();$fixture.Answer=$true
 $fixture.injected=$false
 function Read-ProtocolOption($Card,$Key) {
   if(!$fixture.injected -and ((Get-PSCallStack)[1].FunctionName -eq 'Write-DnsValue')) {
      $fixture.Dns[$Key]='192.0.2.52';$fixture.injected=$true; Add-Call 'external DNS changed just before write'
   }
   [pscustomobject]@{Data=@{Stored=$fixture.Dns[$Key]};DnsRow=@{Key=$Key;Index=$Card.ifIndex}}
 }
 $fields=if($kind -eq 'Stack'){@{Property='Dns4';Value='192.0.2.53'}}else{@{Dns4='192.0.2.53'}}
 $req=New-TestRequest $kind $fields
 Confirm-Blocked { Invoke-CenterTransaction $req } '其他程序'
 Confirm-Fixture ($fixture.injected -and $fixture.Dns.Dns4 -eq '192.0.2.52' -and $fixture.Calls.Count -eq 1) 'concurrent DNS change preserved'
}
}
New-SimulatedNetwork
& {
$fixture.Dhcp4='Disabled'
foreach($s in 'ActiveStore','PersistentStore'){
 $fixture.Ip[$s]=@([pscustomobject]@{IPAddress='192.0.2.8';PrefixLength=24;AddressFamily='IPv4';PrefixOrigin='Manual';AddressState='Preferred';SkipAsSource=$false;Type='Unicast';ValidLifetime=[timespan]::FromHours(1);PreferredLifetime=[timespan]::FromMinutes(10)})
}
$addr=@{Mode4='static';Ip4='192.0.2.20/24';Gw4=''}
Confirm-Blocked { New-TestRequest Address $addr } "有效期"
$fixture.Answer=$false
$original=$fixture.Ip.ActiveStore[0]

}
"Passed $totalFaults simulated mid-write faults, delayed DAD, finite-lifetime and both DNS race tests."


New-SimulatedNetwork
& {
    $fields=@{Transport='TCP';Port='43210';Rule='absent'}
    $id=Get-FirewallName $nic $fields
    $fixture.fw=[pscustomobject]@{Name=$id;Description='WindowsNetworkTool/2/LocalSubnet';Direction='Inbound';Profile='Private';Enabled='True';Action='Allow';EdgeTraversalPolicy='Block'}
    $fixture.local='Any';$fixture.remotePort='Any';$fixture.program='Any'
    function Get-NetFirewallRule { $fixture.fw }
    function Get-NetFirewallPortFilter {process { @{Protocol='TCP';LocalPort='43210';RemotePort=$fixture.remotePort;DynamicTarget='Any';IcmpType='Any'} } }
    function Get-NetFirewallAddressFilter {process { @{LocalAddress=$fixture.local;RemoteAddress='LocalSubnet'} } }
    function Get-NetFirewallInterfaceFilter {process { @{InterfaceAlias=$nic.Name} } }
    function Get-NetFirewallApplicationFilter {process { @{Program=$fixture.program} } }
    function Get-NetFirewallServiceFilter {process { @{Service='Any'} } }
    function Get-NetFirewallInterfaceTypeFilter {process { @{InterfaceType='Any'} } }
    function Get-NetFirewallSecurityFilter {process { @{LocalUser='Any';RemoteMachine='Any';RemoteUser='Any';Authentication='NotRequired';Encryption='NotRequired';OverrideBlockRules=$false} } }
    function Remove-NetFirewallRule { throw 'unexpected delete' }
    Confirm-Fixture ([bool](New-TestRequest Firewall $fields).Stamp) 'canonical template can be managed'
    foreach($field in 'program','local','remotePort') {
        $fixture[$field]='specific'
        Confirm-Blocked { New-TestRequest Firewall $fields } '筛选条件'
        $fixture[$field]='Any'
    }
}
New-SimulatedNetwork
& {
    function Get-SharingContext($Card,$Partner) {
        $fixture.Ics.Sharing=if ($fixture.Ics.A.Config.Enabled) {'on'}else{'off'}
        $fixture.Ics
    }
    $fixture.Ics=@{Other=$partnerNic;Sharing='on'}
    foreach ($part in 'A','B'){
        $obj=[pscustomobject]@{Enabled=$true;Role=0}
        $obj|Add-Member ScriptMethod DisableSharing {$this.Enabled=$false}
        $obj|Add-Member ScriptMethod EnableSharing {param([int]$Role) $this.Enabled=$true}
        $fixture.Ics[$part]=@{Config=$obj}
    }
function Get-FamilyRows($Card,[int]$Family,[string]$Type,[string]$Store) {
 if($Card.ifIndex -ne 50115 -or $Family -ne 4){throw 'unexpected network object'}
 if($Type -eq 'ip' -and $fixture.PartnerIp) {
  [pscustomobject]@{IPAddress=$fixture.PartnerIp;PrefixLength=24;AddressFamily='IPv4';PrefixOrigin='Manual';AddressState='Preferred';SkipAsSource=$false;Type='Unicast'}
 }
}
$fixture.PartnerIp='192.0.2.1';$fixture.Dns.Dns4='192.0.2.53';$fixture.Dhcp4='Disabled'
$fixture.Ics.B.Config |Add-Member -Force -MemberType ScriptMethod -Name 'DisableSharing' -Value {
 $this.Enabled=$false; $this.Role=-1; $fixture.Dhcp4='Enabled';$fixture.Dns.Dns4='auto';$fixture.PartnerIp=''
}
$fixture.Ics.B.Config |Add-Member -Force -MemberType ScriptMethod -Name 'EnableSharing' -Value {
 param([int]$Role)
 $this.Enabled=$true; $this.Role=$Role;$fixture.Dhcp4='Disabled';$fixture.PartnerIp='198.51.100.1';$fixture.Dns.Dns4='auto'
}
$fixture.Answer=$false
$req=New-TestRequest 'Sharing' @{Partner=$partnerNic.InterfaceGuid.ToString('D');Sharing='off'}

    Confirm-Blocked { Invoke-CenterTransaction $req } '需手动复查.*接收端'
    Confirm-Fixture ($fixture['result.dat'].Outcome -eq '需手动复查') 'mismatched ICS partner is never reported restored'
}
'Passed firewall ownership and two-sided ICS rollback checks.'
