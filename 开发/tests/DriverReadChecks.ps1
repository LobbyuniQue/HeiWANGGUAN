#requires -Version 5.1
# Only use the identity of a connected interface. Never read its stored profile or change the system.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\src\NetworkCenter.ps1')
$live=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object {
    $_.OperationalStatus -eq 'Up' -and $_.Supports([Net.NetworkInformation.NetworkInterfaceComponent]::IPv4) -and
    $_.Id -match '^\{?[0-9A-F-]{36}\}?$' -and $_.GetIPProperties().GetIPv4Properties().Index -gt 0
} | Select-Object -First 1
if(!$live){throw 'An active interface is required for the read-path regression check.'}
$test=[pscustomobject]@{
    InterfaceGuid=[guid]$live.Id;Name=$live.Name;InterfaceDescription=$live.Description
    ifIndex=$live.GetIPProperties().GetIPv4Properties().Index;Status='Up'
    PnPDeviceID='SAMPLE';DriverVersion='1.2.3.4';DriverFileName='test.sys';DriverDate='2024-01-01'
}
function Get-NetAdapter { $test }
$q=@{Id=$test.InterfaceGuid.ToString('D');Name=$test.Name;Model=$test.InterfaceDescription;Index=[string]$test.ifIndex;Kind='Address'}
if(!(Get-ViewDevice $q).FastIdentity){throw 'Precondition failed. This adapter must support the IP Helper fast path.'}
foreach($kind in 'Driver','Offload'){
    $q.Kind=$kind
    if(!(Get-ViewDevice $q -IdentityOnly).FastIdentity){throw "${kind}: identity-only verification must not repeat the entire driver query."}
    $q.Index=[string]($test.ifIndex+1)
    if((Get-ViewDevice $q -IdentityOnly).FastIdentity){throw 'Stale index took a fast path.'}
    $q.Index=[string]$test.ifIndex
    $q.Model='Different adapter'
    if((Get-ViewDevice $q -IdentityOnly).FastIdentity){throw 'Stale model took a fast path.'}
    $q.Model=$test.InterfaceDescription
    $read=Get-ViewDevice $q
    $preview=Get-CenterDevice $q.Id
    if($read.FastIdentity -or (Get-DriverRevision $read) -cne (Get-DriverRevision $preview)){
        throw "$kind identity incomplete: preview would reject an unchanged driver."
    }
    $r=Get-DriverRevision $read
    $test.DriverVersion+='1'
    if($r -ceq (Get-DriverRevision (Get-CenterDevice $q.Id))){throw 'A changed driver must invalidate the old revision.'}
}
$q.Kind='Driver'
$q.Model='Different adapter'
$blocked=$false
try{[void](Read-CenterPage $q)}catch{if($_.Exception.Message -like '*当前设备已变化*'){$blocked=$true}else{throw}}
if(!$blocked){throw 'Stale driver target accepted.'}
'Driver and offload readers match preview. Changes detected. Identity-only fast path, stale model and stale index checked.'
