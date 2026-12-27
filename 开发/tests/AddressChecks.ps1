#requires -Version 5.1
# Read-only. Never print the card ID or any configured DNS / interface address.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
[void][Reflection.Assembly]::LoadFrom((Join-Path $dev 'build\HeiWANGGUAN.exe'))
. (Join-Path (Split-Path -Parent $dev) '网卡操作.ps1') -Action Library
. (Join-Path $dev 'src\NetworkCenter.ps1')
$script:CenterReadSession=$true
$cards=@(Get-NetAdapter -IncludeHidden -ErrorAction Stop|Where-Object {$_.Status -eq 'Up' -and $_.ifIndex -gt 0})
$hit=0;$n=0
try{
    foreach($c in $cards){
        $q=@{Mode='Read';Kind='Address';Index=[int]$c.ifIndex;Id=([guid]$c.InterfaceGuid).ToString('D');Name=$c.Name;Model=$c.InterfaceDescription;Fields=@{}}
        $n++
        $baseline=Get-AddressSummary $c
        $failure='';$screen=$null
        try{$screen=[NetworkAddressDisplay]::Read([guid]$c.InterfaceGuid,[int]$c.ifIndex,[string]$c.Name)}
        catch{$base=$_.Exception.GetBaseException();$failure=$base.GetType().Name+' '+$base.TargetSite.Name}
        if($null -ne $screen){
            $display=Get-AddressSummary $c $screen
            $active=$screen[$q.Id+'|ip|ActiveStore'][4].Count
            $saved=$screen[$q.Id+'|ip|PersistentStore'][4].Count
            $note=if($display.Info -match '没有可管理'){'managed'}elseif($display.Info -match '活动和持久'){'mixed'}elseif($display.Info -match '有限'){'lifetime'}elseif($display.Info -match '未载入'){'other'}else{'complete'}
            "  provider=$note manual4=$active/$saved same=$((Test-Maps $display.Fields $baseline.Fields) -and $display.Info -ceq $baseline.Info)"
        }
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $actual=Invoke-CenterRequest $q
        $timer.Stop()
        if(!(Test-Maps $actual.Fields $baseline.Fields) -or $actual.Info -cne $baseline.Info){throw "Address output mismatch on row $n"}
        if($actual.Reader -ceq 'DisplayView'){$hit++}
        $flags=$baseline.Fields.Mode4+'/'+$baseline.Fields.Mode6
        $sums=@(Get-NetIPInterface -InterfaceIndex ([int]$c.ifIndex) -PolicyStore ActiveStore -ErrorAction SilentlyContinue|ForEach-Object {[string]$_.AddressFamily+'-'+$_.Dhcp})
        $flags+=' · '+($sums -join ',')+' · '+[string]($baseline.Info -match '未启用')
        "row $n $flags · $($actual.Reader) · $($timer.ElapsedMilliseconds) ms · $failure"
    }
}finally{if($script:CenterHelper){$script:CenterHelper.Dispose()}}
if(!$n){throw 'No connected cards'}
"Address read-only parity $n/$n (fast $hit, full $($n-$hit))."
