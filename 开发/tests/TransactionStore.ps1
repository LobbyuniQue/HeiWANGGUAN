$stateFile=[IO.Path]::Combine($toolDirectory,'simulated-state.txt')
function Assert-CenterDevice($Card,[switch]$IncludeOff) {if($Card) { throw 'Fixture has no network adapter.' }}
function Get-LinkHint { '模拟连接' }
function Read-CenterState($Kind,$Card,$Fields) {
    if($Card -or $Kind -ne 'Port') { throw 'Only the local text fixture is available.' }
    $rule=[IO.File]::ReadAllText($stateFile)
    Convert-PortPlan @{Listen='127.0.0.1';Port='31017';Remote='192.0.2.1';Other='80';Rule=$rule}
}
function Write-CenterState($Kind,$Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null) {
    if(!$Recover -and $null -ne $Journal){$Journal[$Kind]=$true}
    if($Card -or $Kind -ne 'Port' -or $Target.Rule -notin 'set','absent') { throw 'Invalid simulation.' }
    [IO.File]::WriteAllText($stateFile,$Target.Rule)
}
function Invoke-CenterRequest($Request,[switch]$WriteWorker) {
    if($Request.Kind -ne 'Port') { throw 'Local fixture only.' }
    if($Request.Mode -eq 'Preview' -and !$WriteWorker) {
        $p=Resolve-CenterPlan $Request
        return @{Info=$p.Caution;Command=$p.Command;Detail=$p.Summary;Stamp=$p.Stamp;Reversible=$p.Reversible}
    }
    if ($WriteWorker -and $Request.Mode -ceq 'Apply') {return Invoke-CenterTransaction $Request}
    throw 'Unknown test request'
}
