#requires -Version 5.1
# All providers below use in-memory devices. The WLAN assembly must not be loaded by this test.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
if('WirelessProfiles' -as [type]){throw 'Unexpected native provider loaded'}
function Get-PresentAdapters {$nic;$partnerNic}
function Get-AddressRisk {''}
function Get-NetNeighbor {}
function Get-NetIPAddress {}
function Get-WifiRecords($Card) {
    if($fixture.Denied){throw '位置权限被拒绝'}
    $items=$fixture.Wifi[[string]$Card.InterfaceGuid]
    for($i=0;$i -lt $items.Count;$i++){
        $items[$i].Position=$i+1
        [pscustomobject]$items[$i]
    }
}
function Invoke-WifiPreference($Card,$F) {
    Confirm-Fixture ($Card.InterfaceGuid -eq $nic.InterfaceGuid) 'no writes to the identically named profile on other card'
    $rows=$fixture.Wifi[[string]$Card.InterfaceGuid]
    $row=@($rows|Where-Object Name -ceq $F.Profile)[0]
    if($row.Managed){throw 'policy'}
    if($F.Property -ceq 'Order'){
        [void]$rows.Remove($row);$rows.Insert(([int]$F.Value-1),$row)
    }else{$row.Mode=$F.Value}
    $fixture.Writes++
}
function Initialize-WifiFixture {
    $fixture.Wifi=@{};$fixture.Writes=0;$fixture.Denied=$false
    foreach($card in $nic,$partnerNic){
        $fixture.Wifi[[string]$card.InterfaceGuid]=[Collections.ArrayList]@(
            @{Name='组织';Position=1;Managed=$true;Mode='auto';Current=$false},
            @{Name='研发实验室';Position=2;Managed=$false;Mode='auto';Current=$true},
            @{Name='访客';Position=3;Managed=$false;Mode='manual';Current=$false})
    }
}
function Get-WifiTest($Property,$Value){
    $row=(Get-WifiView $nic).Items[1]
    New-TestRequest Wifi @{Property=$Property;Profile=$row.Values.Profile;Signature=$row.Values[$Property+'Key'];Value=$Value}
}
foreach($name in 'Get-WifiRecords','Invoke-WifiPreference'){
    if((Get-Command $name -CommandType Function).ScriptBlock.File -ne $PSCommandPath){throw 'missing fixture'}
}
Initialize-WifiFixture
$view=Get-WifiView $nic
Confirm-Fixture ($view.Items.Count -eq 3 -and !$view.Items[0].Values.Count -and $view.Items[1].Title -match '当前网络') 'ordered, managed and current'
Confirm-Blocked {Get-WifiTest Order '1'} '组织'
Confirm-Blocked {Get-WifiTest Order '4'} '优先级'
Confirm-Blocked {Get-WifiTest Connection 'true'} '自动连接'
$fixture.Answer=$false
$blocked=Get-WifiTest Order '3'
Confirm-Fixture (!(Test-HardwareWritesEnabled)) 'a missing capability type never grants a write'
Confirm-Blocked {Invoke-CenterTransaction $blocked} '仅开放预览'
Confirm-Blocked {Write-CenterState 'Wifi' $nic $blocked.Fields} '仅开放预览'
Confirm-Blocked {Write-CenterState 'Driver' $nic @{Property='*RSS';Value='Enabled'}} '仅开放预览'
Confirm-Fixture ($fixture.Writes -eq 0) 'closed dispatch does not reach even a simulated provider'
# The provider functions above are now known to be in-memory mocks.
function Test-HardwareWritesEnabled {return [bool]$fixture.AllowHardware}
$fixture.AllowHardware=$true
foreach($case in @(@('Order','3'),@('Connection','manual'))){
    $req=Get-WifiTest $case[0] $case[1]
    $preview=Invoke-CenterRequest $req
    Confirm-Fixture ($preview.Items.Count -eq 1 -and $preview.Items[0].Title -match '研发实验室') 'readable structured diff'
    $reply=Invoke-CenterTransaction $req
    Confirm-Fixture ($reply.Status -eq '已回滚') 'decline restores preference'
    $restored=(Get-WifiView $nic).Items[1].Values
    Confirm-Fixture ($restored.Profile -eq '研发实验室' -and $restored.Connection -eq 'auto') 'restored exact order and mode'
}
Confirm-Fixture ($fixture.Writes -eq 4) 'only two attempts plus two restorations'
$fixture.Answer=$true
$req=Get-WifiTest Order '3'
$ok=Invoke-CenterTransaction $req
Confirm-Fixture ($ok.Status -eq '已核实' -and (Get-WifiView $nic).Items[2].Values.Profile -eq '研发实验室') 'confirmed move'
$undo=@{Kind='History';Token=$ok.Token;RestoreMode='changes';Mode='Preview'}
$undo.Stamp=(Resolve-CenterPlan $undo).Stamp
$fixture.AllowHardware=$false
Confirm-Blocked {Invoke-CenterTransaction $undo} '仅开放预览'
Confirm-Fixture ($fixture.Writes -eq 5) 'history also blocked without hardware approval'
$fixture.AllowHardware=$true
[void](Invoke-CenterTransaction $undo)
Confirm-Fixture ((Get-WifiView $nic).Items[1].Values.Profile -ceq '研发实验室') 'order restored from encrypted history'
$req=Get-WifiTest Connection 'manual'
$fixture.Wifi[[string]$nic.InterfaceGuid][2].Mode='auto'
Confirm-Blocked {Invoke-CenterTransaction $req} '改变'
$fixture.Wifi[[string]$nic.InterfaceGuid][2].Name='研发实验室'
Confirm-Fixture (!(Get-WifiView $nic).Items[1].Values.Count) 'ambiguous duplicate not editable'
$fixture.Denied=$true
Confirm-Fixture ((Get-WifiView $nic).Info -match '权限' -and !(Get-WifiView $nic).Items.Count) 'permission denied leaves no editable rows'
Initialize-WifiFixture
&{
    function Wait-CenterDecision {$fixture.Wifi[[string]$nic.InterfaceGuid][2].Mode='auto';return $false}
    $q=Get-WifiTest Connection 'manual'
    Confirm-Blocked {Invoke-CenterTransaction $q} '复查|改变'
    Confirm-Fixture ($fixture.Writes -eq 1 -and (Get-ReviewTotals -Verify).Review -ge 1) 'external edit protected, review required'
}
function Get-NetAdapterRss {[pscustomobject]@{Name=$nic.Name;Enabled=$true;NumberOfReceiveQueues=4}}
function Get-NetAdapterRsc {[pscustomobject]@{Name=$nic.Name;IPv4Enabled=$true;IPv6Enabled=$false;IPv4OperationalState=$false;IPv4FailureReason='NDISCompatibility';IPv6OperationalState=$false}}
function Get-NetAdapterLso {throw 'absent'}
function Get-NetAdapterAdvancedProperty {
    [pscustomobject]@{Name=$nic.Name;RegistryKeyword='*RSS';DisplayName='Receive Side Scaling';DisplayValue=$fixture.Rss
        ValidDisplayValues=@('Enabled','Disabled');RegistryValue=@($(if($fixture.Rss -eq 'Enabled'){'1'}else{'0'}))}
}
function Set-NetAdapterAdvancedProperty($InputObject,$DisplayValue,[switch]$NoRestart){
    Confirm-Fixture ($NoRestart -and $InputObject.Name -ceq $nic.Name -and $InputObject.RegistryKeyword -ceq '*RSS') 'exact RSS property, no restart'
    $fixture.Rss=$DisplayValue
}
foreach($name in 'Get-NetAdapterRss','Get-NetAdapterRsc','Get-NetAdapterLso','Get-NetAdapterAdvancedProperty','Set-NetAdapterAdvancedProperty'){
    if((Get-Command $name -CommandType Function).ScriptBlock.File -ne $PSCommandPath){throw 'missing driver fixture'}
}
$fixture.Rss='Enabled'
&{
    function Get-NetAdapterAdvancedProperty {
        foreach($name in '*RSSProfile','*NumRssQueues','*RssBaseProcNumber','*RssMaxProcGroup','*RssMaxProcNumber','*RssBaseProcGroup','*NumaNodeId','*MaxRssProcessors'){
            [pscustomobject]@{Name=$nic.Name;RegistryKeyword=$name;DisplayName=$name;DisplayValue='2';ValidDisplayValues=@('2','4');RegistryValue=@('2')}
        }
    }
    $rows=(Get-DriverView $nic).Items
    Confirm-Fixture ($rows.Count -eq 8 -and !@($rows|Where-Object {$_.Values.Count -or $_.Title -notmatch '只读'}).Count) 'RSS allocation controls read-only even in generic editor'
    Confirm-Blocked {New-TestRequest Driver @{Property='*NumRssQueues';Value='4'}} '仅供查看'
    Confirm-Blocked {Write-CenterState 'Driver' $nic @{Property='*RSSProfile';Value='4'}} '仅供查看'
}
$nic|Add-Member NoteProperty DriverVersion '1'
$list=Get-OffloadView $nic
Confirm-Fixture ($list.Items.Count -eq 6 -and $list.Items[0].Values.Property -ceq '*RSS' -and $list.Items[0].Title -match '4 队列') 'RSS capability and queue count'
Confirm-Fixture ($list.Items[1].Title -match '未生效' -and $list.Items[1].Detail -match 'NDISCompatibility') 'RSC real state'
Confirm-Fixture ($list.Items[3].Title -match '不可用' -and !$list.Items[3].Values.Count) 'LSO unsupported immutable'
$driver=@{Property='*RSS';Value='Disabled';DriverRevision=$list.Fields.DriverRevision}
$fixture.Answer=$false
$req=New-TestRequest Driver $driver
$reverted=Invoke-CenterTransaction $req
Confirm-Fixture ($reverted.Status -eq '已回滚' -and $fixture.Rss -eq 'Enabled') 'RSS decline restored'
$nic.DriverVersion='2'
Confirm-Blocked {Invoke-CenterTransaction $req} '驱动'
$fixture.Rss='Disabled'
Confirm-Fixture (!(Get-OffloadView $nic).Items[0].Values.Count) 'provider mismatch is read-only'
Confirm-Blocked {New-TestRequest Driver @{Property='*RSS';Value='Enabled'}} '不一致'
Confirm-Fixture ((Get-HardwareReview @{Kind='Driver';After=@{Property='*RSS'}}) -eq 'Offload') 'generic driver page follows hardware guard'
&{
    function Get-NetAdapterRss {throw 'unavailable'}
    function Get-NetAdapterRsc {throw 'not supported'}
    $info=Get-OffloadView $nic
    Confirm-Fixture ($info.Items.Count -eq 6 -and @($info.Items|Where-Object {$_.Values.Count}).Count -eq 0) 'drivers without verified capabilities'
}
Write-Output "Hardware mocks: $count assertions. Simulated two WLAN adapters, profiles, policy, permissions, restore, conflicts, RSS/RSC/LSO and driver change."

&{
    function Get-DnsClientNrptPolicy($Namespace,[switch]$Effective){
        Confirm-Fixture ($Namespace -ceq 'db.lab.example' -and $Effective) 'specific effective DNS policy'
        [pscustomobject]@{Namespace='.lab.example';NameServers=@('192.0.2.53')}
    }
    function Get-DnsClientNrptRule {if($fixture.Domain){$fixture.Domain}}
    function Add-DnsClientNrptRule($Namespace,$NameServers,$Comment){
        $fixture.Domain=[pscustomobject]@{Name='demo';Namespace=$Namespace;NameServers=$NameServers;Comment=$Comment}
    }
    function Set-DnsClientNrptRule($Name,$NameServers){$fixture.Domain.NameServers=$NameServers}
    function Remove-DnsClientNrptRule($Name,[switch]$Force){
        Confirm-Fixture ($Force -and $Name -ceq 'demo') 'remove only simulated rule'
        $fixture.Domain=$null
    }
    foreach($name in 'Get-DnsClientNrptRule','Get-DnsClientNrptPolicy','Add-DnsClientNrptRule','Set-DnsClientNrptRule','Remove-DnsClientNrptRule'){
        if((Get-Command $name -CommandType Function).ScriptBlock.File -ne $PSCommandPath){throw 'missing NRPT mock'}
    }
    $policy=Read-CenterPage @{Kind='EffectiveDns';Fields=@{Domain='db.lab.example'}}
    Confirm-Fixture ($policy.Info -match '192.0.2.53') 'effective NRPT displayed'
    &{
        function Get-DnsClientNrptPolicy {
            [CmdletBinding()]param([string]$Namespace,[switch]$Effective)
            if(!$Effective){throw 'expected effective table'}
            if($Namespace){
                $code=if($fixture.Denied){'WIN32 5'}else{'WIN32 4312'}
                $PSCmdlet.ThrowTerminatingError([Management.Automation.ErrorRecord]::new(
                    [InvalidOperationException]::new($code),$code,[Management.Automation.ErrorCategory]::NotSpecified,$null))
            }
            if($fixture.Unreadable){throw '未获准读取整表'}
            if($fixture.NonEmpty){
                [pscustomobject]@{Namespace=@('.other.example','.lab.example');NameServers=@('192.0.2.53')}
                [pscustomobject]@{Namespace='.elsewhere.example';NameServers=@('192.0.2.52')}
            }
        }
        $ask=@{Kind='EffectiveDns';Fields=@{Domain='db.lab.example'}}
        $policy=Read-CenterPage $ask
        Confirm-Fixture ($policy.Info -match '表为空') '4312 verified against full empty table'
        $fixture.NonEmpty=$true
        $policy=Read-CenterPage $ask
        Confirm-Fixture ($policy.Info -match '候选.*未核实.*lab.example.*192.0.2.53' -and $policy.Info -notmatch 'other|elsewhere|192.0.2.52') 'candidate suffix is never presented as confirmed or alongside unrelated policies'
        $ask.Fields.Domain='notlab.example'
        Confirm-Fixture ((Read-CenterPage $ask).Info -match '存在有效策略，但未核实') 'suffix requires label boundary'
        $fixture.Unreadable=$true
        Confirm-Blocked {Read-CenterPage $ask} '未获准'
        $fixture.Denied=$true
        Confirm-Blocked {Read-CenterPage $ask} 'WIN32 5'
    }
    $fixture.Answer=$false;$fixture.Domain=$null
    $first=New-TestRequest Routes @{R00='198.51.100.0/24|192.0.2.1|persistent|9'}
    $second=New-TestRequest Domain @{Domain='.lab.example';Rule='set';Servers='192.0.2.53'}
    $b=@{Mode='Preview';Kind='Bundle';Fields=@{};Steps=@($first,$second);Seconds=60;Stamp='';Token=''}
    $dRows=@(Get-PreviewRows (Resolve-CenterPlan $second))
    Confirm-Fixture ($dRows.Count -gt 0 -and !@($dRows|Where-Object {$_.Title -notmatch 'lab.example'}).Count) 'domain scope never hidden'
    $route=New-TestRequest Route @{Dest='198.51.100.0/24';Hop='192.0.2.1';Lifetime='persistent';Cost='9'}
    $routeRows=@(Get-PreviewRows (Resolve-CenterPlan $route))
    Confirm-Fixture ($routeRows.Count -gt 0 -and $routeRows[0].Title -match '198.51.100.0/24 → 192.0.2.1') 'gateway visible in route change'
    $preview=Get-BundlePreview $b
    Confirm-Fixture ($preview.Detail -match 'lab.example' -and $preview.Detail -match '198.51.100.0') 'two scopes in preview'
    $b.Stamp=$preview.Stamp
    $rollback=Invoke-BundleTransaction $b
    Confirm-Fixture ($rollback.Status -eq '已回滚' -and !$fixture.Domain -and !$fixture.Route.ActiveStore.Count) 'reverse recovery of NRPT + route'
    $fixture.Answer=$true
    $b.Stamp=(Get-BundlePreview $b).Stamp
    $saved=Invoke-BundleTransaction $b
    Confirm-Fixture ($saved.Status -eq '已核实' -and $fixture.Domain -and $fixture.Route.ActiveStore.Count -eq 1) 'committed mixed bundle'
    $group=@{Mode='Preview';Kind='GroupUndo';Token=$saved.Token;Fields=@{};Seconds=60}
    $group.Stamp=(Get-BundlePreview $group).Stamp
    [void](Invoke-BundleTransaction $group)
    Confirm-Fixture (!$fixture.Domain -and !$fixture.Route.ActiveStore.Count) 'encrypted whole-group undo'
    $b.Steps=@($second,$second)
    Confirm-Blocked {Convert-BundleSteps $b} '重复'
    $fixture.Domain=[pscustomobject]@{Name='external';Namespace='.lab.example';NameServers='192.0.2.7';Comment='external'}
    $b.Steps=@($first,$second)
    Confirm-Blocked {Get-BundlePreview $b} '其他程序'
    Confirm-Fixture ($fixture.Domain.Name -eq 'external' -and !$fixture.Route.ActiveStore.Count) 'protect external NRPT owner'
}
Write-Output "Driver, WLAN and DNS split checks: $count total simulated assertions."
