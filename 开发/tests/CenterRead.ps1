#requires -Version 5.1
[CmdletBinding()]
param([switch]$More)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$project=Split-Path -Parent $dev
. (Join-Path $project '网卡操作.ps1') -Action Library
. (Join-Path $dev 'src\NetworkCenter.ps1')
# These reads use system providers but must never depend on a developer's old program-side logs.
$toolDirectory=Join-Path $dev ('test-results\read-only-'+[guid]::NewGuid().ToString('N'))
$appRecordFolder='Data'
$cardList=@(Get-PresentAdapters|Where-Object { $_.Status -eq 'Up' -and $_.HardwareInterface -and !$_.Virtual -and !$_.Hidden })
if (!$cardList.Count) { throw 'No connected physical adapter.' }
$first=$cardList[0]
$target=Get-CenterDevice ([guid]$first.InterfaceGuid).ToString('D')
$info=Get-AddressSummary $target
$info.Fields.Keys | ForEach-Object {
    $key=$_
    $view=if ($key.StartsWith('Mode') -or $info.Fields[$key] -in 'auto','keep','') { $info.Fields[$key] } else { 'configured' }
    "$key $view"
}
if ($info.Info -match '未载入') { Write-Output 'At least one family is unavailable. Verify independently.' }
if($info.Fields.Mode4 -eq 'keep' -or $info.Fields.Dns4 -eq 'keep') { throw 'Address read missing.' }
$read=Get-RouteView $target
"Read $($read.Items.Count) route rows."
$routes=0
foreach($sample in ($read.Items|Where-Object {$_.Detail -match 'NetMgmt' -and $_.Title -notmatch '只读'}|Select-Object -First 2)){
    $item=Convert-RoutePlan $sample.Values
    $state=Get-RouteState $target $item
    if (!(Test-Maps $item $state)) { throw 'Unexpected route data.' }
    $routes++
}
"Compared $routes manual routes."
Assert-CenterDevice $target
if ($More) { Write-Output 'Reading other pages.' }
if ($More) {
    $failed=0
    $buildPath=Join-Path $dev 'build\HeiWANGGUAN.exe'
    if (Test-Path -LiteralPath $buildPath) { [void][Reflection.Assembly]::LoadFrom($buildPath) }
    $request=[pscustomobject]@{Id=([guid]$target.InterfaceGuid).ToString('D');Name=[string]$target.Name;Model=[string]$target.InterfaceDescription
        Index=[int]$target.ifIndex;InspectAddress=$true;Mode='Read';Kind='Address';Fields=@{};Token=''}
    foreach($page in 'Address','Route','Device','Stack','Driver','Domain','Port','Firewall','OldDevice','Disabled','Diagnose','Gateways','Snapshots','Tracking','Overview','Doh','Dot','Proxy','DnsCache','Bundle','AdapterOptions','BundleMatch','ProxyHistory','Offload','Wifi','EffectiveDns') {
        $request.Kind=$page
        $request.Fields=if($page -eq 'EffectiveDns'){@{Domain='service.lab.example'}}else{@{}}
        try {
            $sw=[Diagnostics.Stopwatch]::StartNew()
            $r=Invoke-CenterRequest $request
            if($r -isnot [Collections.IDictionary] -or !$r.Info) {throw 'Result missing.'}
            "$page OK $(@($r.Items|Where-Object {$_}).Count) rows $($sw.ElapsedMilliseconds) ms"
            if ($page -eq 'Diagnose' -and ($r.Detail -notmatch '未发送测试' -or $r.Fields.Audit -notmatch 'DHCP' -or $r.Fields.Audit -match '([0-9]{1,3}\.){3}|https?://')){throw 'Incomplete diagnostic or unsafe redaction'}
            if ($page -eq 'Wifi' -and !$r.Items.Count) { 'Wireless profile capability not established. No hardware success inferred.' }
            if ($page -eq 'Offload' -and $r.Items.Count -ne 6) {throw 'Offload scope missing.'}
            if ($page -eq 'Proxy' -and $r.Items.Count -ne 10) {throw 'Proxy scope count mismatch.'}
            if ($page -eq 'Stack') { "Available: "+(($r.Items|Where-Object { $_.Values.Property }|ForEach-Object { $_.Values.Property }) -join ',') }
            if ($page -eq 'AdapterOptions') {
                if($r.Items.Count -ne 12){throw 'Capability list incomplete.'}
                $offered=@($r.Items | Where-Object {$_.Values.Property})
                "Read/write capability names: "+($offered.Values.Property -join ',')
                $opt=$offered | Where-Object {$_.Values.Property -eq 'RegisterThisConnectionsAddress'} | Select-Object -First 1
            }
            if ($page -eq 'Doh' -and $r.Items.Count) { $doh=$r.Items[0].Values }
            if ($page -eq 'Driver') { $driver=$r.Items|Where-Object {$_.Values.Count -and $_.Options.Count -gt 1}|Select-Object -First 1 }
        } catch { $failed++; "$page ERROR: $($_.FullyQualifiedErrorId.Split(',')[0].Substring(0,[Math]::Min(54,$_.FullyQualifiedErrorId.Split(',')[0].Length))) at $($_.InvocationInfo.ScriptLineNumber)" }
    }
    $request.Kind='RouteLookup'
    $request.Fields=@{Address='127.0.0.1'}
    $choice=Invoke-CenterRequest $request
    if (!$choice.Detail.Contains('127.0.0.1') -or !$choice.Detail.Contains('匹配网段')) { throw 'Route lookup failed.' }
    'RouteLookup OK (local loopback)'
    $request.Mode='Preview'
    $plans=[ordered]@{
        Device=@{Control='Rename';Value='Demo-Only-Name'}
        Address=@{Mode4='static';Ip4='192.0.2.12/24,192.0.2.30/24';Gw4='192.0.2.1@8';Dns4='192.0.2.53'}
        Stack=@{Property='Metric4';Value='131'}
        Route=@{Hop='192.0.2.1';Cost='9';Lifetime='active';Dest='198.51.100.0/24'}
        Routes=@{R00='198.51.100.0/24|192.0.2.1|active|9';R01='203.0.113.0/24|192.0.2.1|persistent|10'}
        Port=@{Rule='set';Listen='127.0.0.1';Port='31029';Remote='127.0.0.1';Other='31028'}
        Domain=@{Rule='set';Domain='.lab.example';Servers='192.0.2.53'}
        Firewall=@{Transport='TCP';Port='32411';Rule='set'}
    }
    if ($driver) { $plans['Driver']=@{Property=$driver.Values.Property;Value=($driver.Options|Where-Object {$_ -ne $driver.Values.Value}|Select-Object -First 1)} }
    if ($doh) { $doh.Upgrade=if($doh.Upgrade -eq 'off'){'on'}else{'off'}; $plans['Doh']=$doh }
    if ($opt) {
        $value=if($opt.Values.Value -ceq 'Enabled'){'Disabled'}else{'Enabled'}
        $plans['AdapterOptions']=@{Property=$opt.Values.Property;Value=$value}
    }
    foreach ($page in $plans.Keys) {
        $request.Kind=$page; $request.Fields=$plans[$page]
        try {
            $a=Invoke-CenterRequest $request
            $b=Invoke-CenterRequest $request
            if ($a.Stamp -cnotmatch '^[0-9A-F]{64}$' -or $a.Stamp -cne $b.Stamp -or !$a.Detail -or !$a.Command) { throw 'unstable or incomplete preview' }
            "Preview $page OK"
        } catch { $failed++; "Preview $page ERROR: $($_.FullyQualifiedErrorId.Split(',')[0].Substring(0,[Math]::Min(54,$_.FullyQualifiedErrorId.Split(',')[0].Length))) at $($_.InvocationInfo.ScriptLineNumber)" }
    }
    $after=Get-AddressSummary $target
    if (!(Test-Maps $info.Fields $after.Fields)) { throw 'Address config changed.' }
    if ($failed) { throw "Failed $failed reads or previews." }
    "Read only. No configuration write worker."
}
