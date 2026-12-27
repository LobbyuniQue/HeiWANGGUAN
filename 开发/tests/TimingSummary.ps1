#requires -Version 5.1
# Recompute from the published timing columns or from an AppTiming run.
[CmdletBinding()]param(
    [string]$Directory,
    [ValidatePattern('^[a-zA-Z0-9-]+$')][string]$Label,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$Expected
)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
if(!$Directory){$Directory=Join-Path $dev $(if($Label){'test-results'}else{'docs\计时'})}
$culture=[Globalization.CultureInfo]::InvariantCulture
$modes='Original','Prior','Balanced','Fast','Eco'
$results=@{}
function Read-Metric($set,[string]$column){
    $values=@(foreach($item in $set){
        $raw=[string]$item.$column
        if(!$raw -and $column -ceq 'WorkerCpuMs'){continue}
        if($raw -cnotmatch '^[0-9]+(?:[.][0-9]+)?$'){throw "Not a timing value: $column"}
        [double]::Parse($raw,$culture)
    })
    if(!$values.Count){return}
    [array]::Sort($values)
    $n=$values.Count
    [pscustomobject]@{N=$n;Median=($values[[int][math]::Floor(($n-1)/2)]+$values[[int][math]::Floor($n/2)])/2
        P95=$values[[int][math]::Ceiling(.95*$n)-1];Max=$values[-1]}
}
foreach($scenario in 'Immediate','Idle','Resources'){
    $file=if($Label){"timing-$scenario-$Label.csv"}else{"$scenario.csv"}
    $data=@(Import-Csv -LiteralPath (Join-Path $Directory $file) -Encoding UTF8)
    $n=if($scenario -ceq 'Resources'){3}else{30}
    if($data.Length -ne $modes.Count*$n){throw "Missing or extra rows in $file"}
    if(!$Expected){$Expected=$data[0].Candidate}
    if($Expected -cnotmatch '^[a-fA-F0-9]{64}$'){throw 'Missing candidate identity'}
    foreach($key in 'Device','Values','AdapterCount'){
        if($key -cne 'AdapterCount' -and !$Label){continue}
        if(!$data[0].$key -or @($data|Where-Object {$_.$key -cne $data[0].$key}).Count){throw "Inconsistent $key in $file"}
    }
    $used=@{}
    foreach($s in $data){
        if($s.Scenario -cne $scenario -or $s.Candidate -ine $Expected){throw "Unexpected build or scenario in $file"}
        if($s.Round -cnotmatch '^[1-9][0-9]?$' -or [int]$s.Round -gt $n -or $s.Order -cnotmatch '^[1-5]$'){throw "Invalid sample in $file"}
        if([int]$s.AdapterCount -lt 1 -or [int]$s.Batch -ne [math]::Ceiling([int]$s.Round/10)){throw "Invalid inventory or batch in $file"}
        if($scenario -cne 'Immediate'){
            $seconds=[double]::Parse($s.AsleepSec,$culture)
            # The WPF interval can round to the nearest timer tick.
            $target=if($scenario -ceq 'Idle'){120}else{300}
            if($seconds -lt $target-0.05){throw "Incomplete wait in $file"}
        }
        $row="$($s.Round)-$($s.Order)"
        $mode=$modes[(([int]$s.Round+[int]$s.Order-2)%$modes.Count)]
        if($used[$row] -or $s.Mode -cne $mode){throw "Duplicate or unexpected sample $row in $file"}
        $used[$row]=$true
    }
    $stats=@{}
    foreach($mode in $modes){
        $rows=@($data|Where-Object {$_.Mode -ceq $mode})
        $stats[$mode]=@{}
        foreach($field in $data[0].PSObject.Properties.Name -cmatch '(Ms|MiB|Sec|Ticks|Calls)$'){
            $metric=Read-Metric $rows $field
            if(!$metric){continue}
            $stats[$mode][$field]=$metric
            if($field -cin 'ReadyMs','HomeMs','EnterDeskMs','SelectMs','OpenFeedbackMs','OpenMs','FeedbackMs','TotalMs','AfterIdleOpenFeedbackMs','AfterIdleFeedbackMs','AfterIdleTotalMs','ReshowMs','IdlePrivateMiB','IdleWorkerMiB','AppCpuMs','WorkerCpuMs'){
                [pscustomobject]@{Scenario=$scenario;Mode=$mode;Metric=$field;Samples=$metric.N;Median=$metric.Median;P95=$metric.P95;Maximum=$metric.Max}
            }
        }
    }
    $results[$scenario]=$stats
}
function Require-Metric([object]$Series,[int]$Count,[string]$What){
    if(!$Series -or $Series.N -ne $Count){throw "Missing $What"}
    $Series
}
$first=$results.Immediate
$idle=$results.Idle
$res=$results.Resources
foreach($mode in $modes){
    foreach($field in 'ReadyMs','TotalMs','SelectMs','OpenFeedbackMs','FeedbackMs','OpenMs'){
        $m=Require-Metric $first[$mode][$field] 30 "$mode $field"
        if($mode -cnotin 'Original','Prior' -and $field -cin 'SelectMs','OpenFeedbackMs','FeedbackMs' -and $m.P95 -gt 100){throw "$mode $field exceeds 100 ms at P95"}
    }
    foreach($field in 'ReshowMs','AfterIdleOpenFeedbackMs','AfterIdleFeedbackMs','AfterIdleTotalMs'){
        $m=Require-Metric $idle[$mode][$field] 30 "$mode $field"
        if($mode -cnotin 'Original','Prior' -and $field -cne 'AfterIdleTotalMs' -and $m.P95 -gt 100){throw "$mode $field exceeds 100 ms at P95"}
    }
    foreach($field in 'EnterWorkerMiB','After12WorkerMiB','After97WorkerMiB','IdleWorkerMiB','IdlePrivateMiB','AppCpuMs'){
        [void](Require-Metric $res[$mode][$field] 3 "$mode $field")
    }
}
foreach($mode in 'Balanced','Eco','Fast'){
    $switch=Require-Metric $first[$mode].EnterDeskMs 30 "$mode EnterDeskMs"
    if($switch.P95 -gt 100){throw "$mode workbench switch exceeded 100 ms at P95"}
}
if($first.Balanced.ReadyMs.Median -gt 1.05*$first.Original.ReadyMs.Median){throw 'Adapter list regression'}
if($first.Balanced.TotalMs.Median -gt .85*$first.Original.TotalMs.Median){throw 'First read improved by less than 15 percent'}
if($idle.Fast.AfterIdleTotalMs.Median -gt .8*$idle.Original.AfterIdleTotalMs.Median){throw 'After-idle first read improved by less than 20 percent'}
if($res.Eco.EnterWorkerMiB.Max -gt 0 -or $res.Eco.After12WorkerMiB.Max -gt 0 -or $res.Balanced.After97WorkerMiB.Max -gt 0){throw 'Unexpected idle worker'}
Write-Verbose "Checked 315 observations for $Expected" -Verbose
