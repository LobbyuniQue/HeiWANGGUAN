#requires -Version 5.1
# Each disposable worker exits without running finally. Only mock adapters, DNS,
# WinINet and routes are in scope. Backups and CurrentUser DPAPI are real.
[CmdletBinding()]param(
    [ValidateSet('Before1','After1','Before2','After2','Before3','After3','Receipt1')][string]$Moment,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Run
)
$ErrorActionPreference='Stop'
if($MyInvocation.InvocationName -eq '.'){throw 'Run this test from its own process.'}
. (Join-Path $PSScriptRoot 'RuleBundleChecks.ps1') -DoublesOnly
$base=Join-Path $dev 'test-results\interruption'
if($Moment){
    if(!$Run){throw 'Missing test identity'}
    $toolDirectory=Join-Path $base $Run
    if(!(Test-Path -LiteralPath $toolDirectory -PathType Container) -or
       (Get-Item -LiteralPath $toolDirectory).Attributes -band [IO.FileAttributes]::ReparsePoint -or
       @(Get-ChildItem -LiteralPath $toolDirectory -Force).Length){throw 'Requires a fresh test case directory.'}
    Reset-Simulation
    $fixture.Answer=$true
    $plan=New-RuleExample $all
    $state=@{Step=0}
    function Stop-TestChild([string]$where){
        if($where -cne $Moment){return}
        # Preserve the synthetic system state for a second process, not a recovery receipt.
        @{Dns=$fixture.Dns;Route=$fixture.Route;Lan=$fixture.Lan;Calls=$fixture.Calls;Request=$fixture.Run} |
            Export-Clixml -LiteralPath (Join-Path $toolDirectory 'synthetic.xml') -Depth 10
        [Environment]::Exit(73)
    }
    $writer=(Get-Command Write-CenterState -CommandType Function).ScriptBlock
    $complete=(Get-Command Complete-ChangeBackup -CommandType Function).ScriptBlock
    function Write-CenterState([string]$Kind,$Card,$Target,$Previous=$null,[switch]$Recover,$Journal=$null){
        if($Recover){throw 'Unexpected rollback before process cut'}
        $state.Step++
        Stop-TestChild ("Before"+$state.Step)
        & $writer @PSBoundParameters
        Stop-TestChild ("After"+$state.Step)
    }
    function Complete-ChangeBackup($Backup){
        & $complete $Backup
        Stop-TestChild 'Receipt1'
    }
    [void](Start-Example $plan)
    throw 'The selected boundary was not reached.'
}
$power=Join-Path $PSHOME 'powershell.exe'
if(!(Test-Path -LiteralPath $power)){throw 'Use Windows PowerShell 5.1 for this check.'}
foreach($cut in 'Before1','After1','Before2','After2','Before3','After3','Receipt1'){
    $key=[guid]::NewGuid().ToString('N')
    $toolDirectory=Join-Path $base $key
    [void][IO.Directory]::CreateDirectory($toolDirectory)
    $arguments=@('-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-File',('"'+$PSCommandPath+'"'),'-Moment',$cut,'-Run',$key)
    $process=Start-Process -FilePath $power -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden -RedirectStandardError (Join-Path $base ($key+'.err'))
    try{
        if($process.ExitCode -ne 73){throw "Child at $cut returned $($process.ExitCode). Check $key.err"}
    }finally{$process.Dispose()}
    $after=Import-Clixml -LiteralPath (Join-Path $toolDirectory 'synthetic.xml')
    Reset-Simulation
    foreach($kind in 'Dns','Route','Lan'){$fixture[$kind]=$after[$kind]}
    $expected=if($cut -eq 'Receipt1'){3}else{[int]$cut.Substring($cut.Length-1)-[int]$cut.StartsWith('Before')}
    Confirm-Fixture ($after.Calls.Count -eq $expected) "$cut reached the exact intended boundary"
    $q=$after.Request
    $totals=Get-ReviewTotals -Verify
    $expectedMissing=if($cut -eq 'Receipt1'){2}else{3}
    Confirm-Fixture ($totals.Missing -eq $expectedMissing -and $totals.Review -eq $expectedMissing) "$cut pending review is durable"
    Confirm-Blocked {Invoke-BundleTransaction (As-Request $q)} '未核实'
    Confirm-Fixture (!$fixture.Calls.Length) "$cut not retried"
    $records=@(Get-RecordFolders 'config-changes' | ForEach-Object {Read-CenterRecord 'config-changes' $_.Name} | Sort-Object Step)
    Confirm-Fixture ($records.Count -eq 3 -and ($records.Kind -join ',') -ceq 'Address,Route,Proxy') "$cut all original settings were backed up"
    foreach($record in $records){
        if($cut -eq 'Receipt1' -and $record.Step -eq 1){
            Confirm-Fixture ($record.Outcome -ceq '已核实') 'only one complete receipt before cut'
            continue
        }
        Confirm-Fixture ($record.Outcome -ceq '待核实' -and !$record.AttemptedKnown) "$cut no fabricated success"
        $request=@{Token=$record.Token}
        $check=Get-ChangeReview $request
        $want=if($record.Step -le $expected){'补记·现值符合目标'}else{'补记·现值符合原值'}
        Confirm-Fixture ($check.Fields.Decision -ceq $want) "$cut live comparison for $($record.Kind)"
        $request.Revision=$check.Stamp
        [void](Complete-MissingReceipt $request)
        Confirm-Fixture ((Read-CenterRecord 'config-changes' $record.Token).Outcome -ceq $want) "$cut observation read back"
    }
    $q.RuleProof=$records[0].Token;$q.Kind='RuleReceipt';$q.Mode='Read'
    Confirm-Blocked {Read-Example $q} '回执'
    Confirm-Blocked {Get-UndoGroupSteps @{Token=$q.RuleProof}} '未确认'
    Confirm-Fixture (!$fixture.Calls.Length -and !(Get-ReviewTotals -Verify).Review) "$cut observations never replace authorization evidence"
    "PASS $cut · $expected simulated writes, $expectedMissing incomplete receipts"
}
"Passed $count process-interruption checks. No actual network change."
