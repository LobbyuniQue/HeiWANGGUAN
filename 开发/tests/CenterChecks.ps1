#requires -Version 5.1
[CmdletBinding()]
param()
# All write tests are isolated. No real networking provider is used.
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$root=Split-Path -Parent $dev
. (Join-Path $root '网卡操作.ps1') -Action Library
. (Join-Path $dev 'src\NetworkCenter.ps1')
$toolDirectory=Join-Path $dev ('test-results\运行明细\配置逻辑\fixture-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($toolDirectory)
$script:checks=0
function Confirm-Behavior([bool]$Ok,[string]$Why) {
    if (!$Ok) { throw "Failed: $Why" }
    $script:checks++
}
function Confirm-Refusal([scriptblock]$Test,[string]$Why) {
    $failure=$null
    try { [void](& $Test) } catch { $failure=$_.Exception.Message }
    Confirm-Behavior ($failure -and $failure -match $Why) "Expected $Why. Got: $failure"
}
function New-DemoDevice($id,$name,$index) {
    [pscustomobject]@{InterfaceGuid=[guid]$id;Name=$name;ifIndex=$index;InterfaceDescription="Test device $index";InterfaceAdminStatus=1;Status='Up'}
}
$device=New-DemoDevice '11111111-1111-1111-1111-111111111111' '以太网' 14
$other=New-DemoDevice '22222222-2222-2222-2222-222222222222' 'USB 网卡' 21
function Get-NetAdapter { $device; $other }
function Get-Service { throw 'No system service in this fixture.' }
function Invoke-AdapterNetsh { throw 'No command execution in this fixture.' }
function Get-NetworkNodes { throw 'No system PnP in this fixture.' }
function Get-LinkHint { '模拟状态' }
function Make-Request([string]$Type,$Values) {
    [pscustomobject]@{Mode='Preview';Kind=$Type;Id=$device.InterfaceGuid.ToString('D');Name=$device.Name;Index='14';Model=$device.InterfaceDescription
        Token='';Label='';Stamp='';Fields=$Values}
}
function Confirm-Inputs {
    Confirm-Behavior ((Get-PrefixLength '255.255.254.0' 4) -eq 23) 'dotted mask'
    foreach($prefix in 0..32) {
        $ones='1'*$prefix+'0'*(32-$prefix)
        $mask=(0..3|ForEach-Object { [Convert]::ToInt32($ones.Substring($_*8,8),2) }) -join '.'
        Confirm-Behavior ((Get-PrefixLength $mask 4 0) -eq $prefix) "mask $prefix"
    }
    foreach($test in '255.255.254.1','255.256.0.0','012.0.0.0','-1','33','255.0.255.0','test','') {
        Confirm-Refusal { Get-PrefixLength $test 4 } '掩码|整数'
    }
    $multi=Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.3/255.255.255.0，192.0.2.8/24';Gw4='192.0.2.1@9';Mode6='static';Ip6='2001:db8::30/64';Gw6='fe80::1';Dns6='2001:db8::53';Dns4='auto'}
    Confirm-Behavior ($multi.Ip4 -eq '192.0.2.3/24,192.0.2.8/24' -and $multi.Gw6 -eq 'fe80::1@0') 'multi-IP and gateway'
    Confirm-Behavior (Test-Maps $multi (Convert-AddressPlan $multi)) 'canonical roundtrip'
    Confirm-Behavior ((Convert-AddressPlan @{Mode4='keep';Ip4='junk';Dns6='auto'}).Count -eq 1) 'keep family'
    Confirm-Behavior ((Convert-AddressPlan @{Mode4='auto';Ip4='bad';Gw4='bad'}).Ip4 -eq '') 'automatic clears manual only'
    Confirm-Behavior ((Convert-AddressPlan @{Mode6='static';Ip6='2001:db8::1/128'}).Ip6 -eq '2001:db8::1/128') 'v6 host'
    Confirm-Behavior ((Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.0/31'}).Ip4 -eq '192.0.2.0/31') 'point to point'
    foreach($bad in '0.0.0.0/24','127.0.0.1/32','192.0.2.255/24','192.0.2.0/24','224.0.0.1/24','1.2.3/32','192.0.2.4/24;192.0.2.4/20','010.0.0.1/8','::1/64','192.0.2.5','192.0.2.8/0') {
        Confirm-Refusal { Convert-AddressPlan @{Mode4='static';Ip4=$bad} } '地址|网络|协议|掩码|前缀'
    }
    foreach($bad in '::1/128','fe80::1/64','ff01::1/64','::ffff:192.0.2.1/120','::/64','2001:db8::1/129') {
        Confirm-Refusal { Convert-AddressPlan @{Mode6='static';Ip6=$bad} } '地址|网络|协议|前缀'
    }
    Confirm-Refusal { Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.3/24';Gw4='192.0.3.1'} } '网段'
    Confirm-Refusal { Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.3/24';Gw4='192.0.2.3'} } '必须'
    foreach($hop in '192.0.2.0','192.0.2.255') {
        Confirm-Refusal { Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.3/24';Gw4=$hop} } '网关'
    }
    Confirm-Behavior ((Convert-AddressPlan @{Mode4='static';Ip4='192.0.2.0/31';Gw4='192.0.2.1'}).Gw4 -ceq '192.0.2.1@0') 'point-to-point gateway'
    Confirm-Behavior (!(Test-StaticRoute @{Protocol='NetMgmt'})) 'unknown lifetime must be read-only'
    Confirm-Behavior ((Get-StackLabel 'Host6') -ceq 'IPv6 · 主机模型') 'localized stack label'
    Confirm-Behavior ((Format-ChangeMap @{Property='Metric4';Value='auto'}) -match 'IPv4 · 接口跃点') 'localized review'
    Confirm-Behavior ((Get-ChangeAction Address @{Dns4='auto'} @{Dns4='192.0.2.53'}) -ceq 'Set-DnsClientServerAddress IPv4') 'preview only DNS when applicable'
    Confirm-Refusal { Convert-AddressPlan @{Mode4='keep'} } '至少'
    Confirm-Refusal { Convert-AddressPlan @{Dns6='192.0.2.3'} } '协议'
    Confirm-Refusal { Convert-DnsList '1.1.1.1;1.1.1.1' 4 } '重复'
    Confirm-Refusal { Convert-DnsList '192.0.2.1,192.0.2.2,192.0.2.3,192.0.2.4,192.0.2.5' 4 } '4'
    foreach($case in @(
        @{Dest='0.0.0.0/0';Hop='192.0.2.1';Cost='0';Lifetime='persistent'},
        @{Dest='::/0';Hop='fe80::1';Cost='65535';Lifetime='active'},
        @{Dest='2001:db8::/48';Hop='::';Cost='0';Lifetime='active'},
        @{Dest='192.0.2.16/28';Hop='0.0.0.0';Cost='';Lifetime='absent'})) {
        Confirm-Behavior (Test-Maps (Convert-RoutePlan $case) $case) 'route identity'
    }
    Confirm-Refusal { Convert-RoutePlan @{Dest='192.0.2.5/24';Hop='192.0.2.1';Cost='0';Lifetime='active'} } '起始'
    Confirm-Refusal { Convert-RoutePlan @{Dest='::/0';Hop='192.0.2.1';Cost='0';Lifetime='active'} } '协议'
    Confirm-Behavior (!(Test-StaticRoute @{Protocol='NetMgmt';ValidLifetime=[timespan]::FromDays(8)})) 'lease appears as NetMgmt'
    Confirm-Behavior (!(Test-StaticRoute @{Protocol='Dhcp'})) 'DHCP is read only'
    Confirm-Behavior (!(Test-StaticRoute @{Protocol='Local'})) 'loopback route is read only'
    Confirm-Behavior (!(Test-StaticRoute @{Protocol='NetMgmt';Publish='Yes'})) 'published route'
    foreach($invalid in '.','*.example.com','..lab.example','-lab.example','example','10.0.0.1','lab.example;something') {
        Confirm-Refusal { Convert-DomainPlan @{Rule='set';Domain=$invalid;Servers='192.0.2.53'} } '域名'
    }
    Confirm-Behavior ((Convert-DomainPlan @{Rule='set';Domain='.LaB.Example.';Servers='192.0.2.53,2001:db8::53'}).Domain -ceq '.lab.example') 'suffix normalization'
    foreach($bad in '0','65536','-1','22&bad','80 test','1/20','1.5') { Confirm-Refusal {Convert-PortPlan @{Rule='absent';Listen='127.0.0.1';Port=$bad}} '整数' }
    foreach($local in '127.0.0.1','::1') { foreach($remote in '192.0.2.1','2001:db8::1') {
        $v=Convert-PortPlan @{Rule='set';Listen=$local;Port='80';Other='9000';Remote=$remote}
        Confirm-Behavior ((Get-PortDirection $v) -eq ('v'+$(if($local.Contains(':')){6}else{4})+'tov'+$(if($remote.Contains(':')){6}else{4}))) 'TCP translation'
    }}
    Confirm-Refusal { Convert-PortPlan @{Listen='127.0.0.1';Port='443';Remote='127.0.0.1';Other='443';Rule='set'} } '自身'
    Confirm-Refusal { Convert-PortPlan @{Listen='127.0.0.1';Port='443';Remote='example.com&x';Other='80';Rule='set'} } '地址'
    Confirm-Refusal { Convert-SharingPlan @{Partner='abc';Sharing='on'} } '第二'
    Confirm-Refusal { Get-SharingContext $device $device.InterfaceGuid.ToString('D') } '不同'
    Confirm-Refusal { Convert-FirewallPlan @{Transport='Any';Port='22';Rule='set'} } 'TCP'
    foreach($bad in '*','a\foo','../bad','[ ]','a|b','') {Confirm-Refusal {Convert-DevicePlan @{Control='Rename';Value=$bad}} '名称'}
    foreach($key in 'Metric4','Metric6','Mtu4','Mtu6') {Confirm-Refusal {Convert-StackPlan @{Property=$key;Value='0'}} '跃点|MTU'}
    Confirm-Behavior ((Convert-StackPlan @{Property='Metric6';Value='0'} -Original).Value -ceq '0') 'exact zero from verified backup only'
    Confirm-Refusal {Convert-StackPlan @{Property='Host4';Value='value'}} '强主机'
    Confirm-Refusal {Convert-StackPlan @{Property='Command';Value='x'}} '未知'
    Confirm-Refusal {Get-CenterPath 'config-changes' '../abc'} '编号'
    Confirm-Refusal {Invoke-CenterRequest ([pscustomobject]@{Mode='Apply'})} '通道'
    Confirm-Refusal {Resolve-CenterPlan (Make-Request 'Invalid' @{})} '未知'
    Confirm-Behavior (!(Test-Path -LiteralPath (Join-Path $toolDirectory 'logs'))) 'pure validation creates no files'
}
function Confirm-Profiles {
    $request=Make-Request 'Profiles' @{Mode4='static';Ip4='192.0.2.9/24';Gw4='192.0.2.1@15';Dns4='192.0.2.53';Mode6='keep'}
    $request.Label='宿舍 Wi-Fi'
    $saved=Save-NetworkProfile $request
    $list=Get-ConfigList 'network-profiles'
    Confirm-Behavior ($list.Items.Count -eq 1 -and $list.Items[0].Values.Ip4 -eq '192.0.2.9/24') 'DPAPI profile save reload'
    $folder=Get-CenterPath 'network-profiles' $saved.Token
    $file=Join-Path $folder 'profile.dat'
    $bytes=[IO.File]::ReadAllBytes($file)
    Confirm-Behavior (![Text.Encoding]::UTF8.GetString($bytes).Contains('192.0.2.9')) 'no plaintext address'
    Confirm-Refusal {Save-NetworkProfile $request} '同名'
    $request.Token=$saved.Token; $request.Label='其他'
    Confirm-Refusal {Remove-NetworkProfile $request} '不匹配'
    $bytes[50]=$bytes[50] -bxor 4
    [IO.File]::WriteAllBytes($file,$bytes)
    Confirm-Behavior ((Get-ConfigList 'network-profiles').Items.Count -eq 0) 'damaged ciphertext'
    $bytes[50]=$bytes[50] -bxor 4
    [IO.File]::WriteAllBytes($file,$bytes)
    $request.Label='宿舍 Wi-Fi'
    [void](Remove-NetworkProfile $request)
    Confirm-Behavior (!(Test-Path -LiteralPath $folder)) 'deleted exactly one fixture profile'
}
function Confirm-Transactions {
    $script:life='active'
    $script:writes=0
    $script:choice='keep'
    $script:failOnce=$false
    function Read-CenterState($Kind,$Card,$F) {
        [ordered]@{Dest='192.0.2.0/24';Hop='192.0.2.1';Lifetime=$script:life;Cost='10'}
    }
    function Write-CenterState($Kind,$Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null) {
        if(!$Recover -and $null -ne $Journal){$Journal[$Kind]=$true}
        $script:writes++
        $script:life=$Target.Lifetime
        if ($script:failOnce) { $script:failOnce=$false; throw '模拟写入后异常' }
    }
    function Wait-CenterDecision {
        if($script:choice -eq 'external') { $script:life='absent'; return $false }
        return ($script:choice -eq 'keep')
    }
    $request=Make-Request 'Route' @{Dest='192.0.2.0/24';Hop='192.0.2.1';Cost='10';Lifetime='persistent'}
    $preview=Invoke-CenterRequest $request
    Confirm-Behavior ($preview.Reversible -and $preview.Stamp.Length -eq 64 -and $script:writes -eq 0) 'read preview'
    $request.Stamp=$preview.Stamp
    $request.Fields.Cost='11'
    Confirm-Refusal { Invoke-CenterTransaction $request } '原值已变化'
    $request.Fields.Cost='10'
    $device.ifIndex=20
    Confirm-Refusal { Invoke-CenterTransaction $request } '身份'
    $device.ifIndex=14
    Confirm-Behavior ($script:writes -eq 0) 'device mismatch rejects all writes'
    $result=Invoke-CenterTransaction $request
    Confirm-Behavior ($result.Status -eq '已核实' -and $script:writes -eq 1 -and $script:life -eq 'persistent') 'keep'
    $previous=Read-CenterRecord 'config-changes' $result.Token
    Confirm-Behavior ($previous.Before.Lifetime -eq 'active' -and $previous.After.Lifetime -eq 'persistent') 'original saved before write'
    $undo=Make-Request 'History' @{}
    $undo.Token=$result.Token
    $undo.Stamp=(Invoke-CenterRequest $undo).Stamp
    [void](Invoke-CenterTransaction $undo)
    Confirm-Behavior ($script:life -eq 'active' -and $script:writes -eq 2) 'restore via encrypted backup'
    $script:choice='revert'
    $reverted=Invoke-CenterTransaction $request
    Confirm-Behavior ($reverted.Status -eq '已回滚' -and $script:writes -eq 4 -and $script:life -eq 'active') 'decline restores before image'
    $script:failOnce=$true
    Confirm-Refusal { Invoke-CenterTransaction $request } '异常已回滚'
    Confirm-Behavior ($script:writes -eq 6 -and $script:life -eq 'active') 'write exception compensated'
    $script:choice='external'
    Confirm-Refusal { Invoke-CenterTransaction $request } '第三方'
    Confirm-Behavior ($script:writes -eq 7 -and $script:life -eq 'absent') 'external change wins'
    $list=Get-ConfigList 'config-changes'
    Confirm-Behavior ($list.Items.Count -eq 5) 'all receipts visible'
    $dir=Get-CenterPath 'config-changes' $undo.Token
    $sealed=Join-Path $dir 'result.dat'
    $receipt=[IO.File]::ReadAllBytes($sealed)
    [IO.File]::WriteAllBytes($sealed,[byte[]]@(0,1,2))
    Confirm-Refusal { Resolve-CenterPlan $undo } '.'
    [IO.File]::WriteAllBytes($sealed,$receipt)
    $file=Join-Path $dir 'before.dat'
    [IO.File]::WriteAllBytes($file,[byte[]]@(0,1,2))
    Confirm-Refusal { Invoke-CenterTransaction $undo } '.'
    Confirm-Behavior ($script:writes -eq 7 -and (Get-ConfigList 'config-changes').Items.Count -eq 4) 'damaged backup rejected'
}
Confirm-Inputs
Confirm-Profiles
Confirm-Transactions
"Passed $script:checks center validation, profile, snapshot and rollback checks. No real network operations."
