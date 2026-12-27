#requires -Version 5.1
# Test runtime has no compiled native provider, no UAC and no real configuration writes.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
if('RuleAccess' -as [type]){throw 'unexpected production worker'}
function Get-AddressRisk {''}
$fixture.Dns=@{Dns4='auto';Dns6='auto'};$fixture.Answer=$false;$fixture.Calls=@()
$target=@{Dns4='192.0.2.53';Dns6='2001:db8::53'}
$id=$nic.InterfaceGuid.ToString('D')
$save=@{Label='实验室有线';Fields=$target;Binding=$id;Id=$id;Name=$nic.Name;Model=$nic.InterfaceDescription}
$origin=Save-NetworkProfile $save
$profile=Read-CenterRecord 'network-profiles' $origin.Token
$q=@{Mode='Read';Kind='RulePlan';RuleSource='Profile';RuleBase='';RuleKey=('A'*64);Seconds=60;Id=$id;Name=$nic.Name;Model=$nic.InterfaceDescription;Index=[string]$nic.ifIndex
    Fields=$target;Token=$origin.Token;Revision=(Get-CenterDigest $profile);CheckTarget='service.lab.example';RuleProof='';RuleRun='';Stamp=''}
function Read-RuleTest($request) {Invoke-CenterRequest ($request|ConvertTo-Json -Depth 8|ConvertFrom-Json)}
$plan=Read-RuleTest $q
Confirm-Fixture ($plan.Status -eq '有差异' -and $plan.Reversible -and !$fixture.Calls.Count) 'dry preview without mutations'
$q.RuleBase=$plan.Fields.RuleBase
Confirm-Fixture ($plan.Fields.RuleScope -ceq 'Address' -and $q.RuleBase) 'bound step order and origin'
$req=$q.Clone();$req.Kind='RuleApply';$req.Mode='Apply';$req.Stamp=$plan.Stamp;$req.RuleRun=[guid]::NewGuid().ToString('N')
Confirm-Blocked {Invoke-BundleTransaction $req} '隔离'
Confirm-Fixture (!$fixture.Calls.Count) 'unverified runtime blocks execution even on a good preview'
$m=$q.Clone();$m.Id=$partnerNic.InterfaceGuid.ToString('D')
Confirm-Blocked {Read-RuleTest $m} '关联'
$m=$q.Clone();$m.Revision='A'*64
Confirm-Blocked {Read-RuleTest $m} '修订'
$m=$q.Clone();$m.Fields=@{Mode4='auto';Dns4='192.0.2.53'}
Confirm-Blocked {Read-RuleTest $m} '单卡'
$m=$q.Clone();$m.Fields=@{Dns4='192.0.2.5'}
Confirm-Blocked {Read-RuleTest $m} '单卡'
# From here only the OS access check is replaced. The encrypted transaction, readback
# and restoration all run in the real worker library with in-memory network providers.
function Assert-RuleApproval($Request) {
    [void](Get-RuleSteps $Request)
    if($fixture.Revoked){throw '模拟授权撤回'}
}
$decline=Invoke-BundleTransaction $req
Confirm-Fixture ($decline.Status -eq '已回滚' -and $fixture.Dns.Dns4 -eq 'auto' -and $fixture.Dns.Dns6 -eq 'auto') 'decline restored'
$rolled=$req.Clone();$rolled.Kind='RuleRollback';$rolled.Mode='Read';$rolled.RuleProof=$decline.Token
Confirm-Fixture ((Read-RuleTest $rolled).Status -eq '已核实') 'rollback requires the same receipt, run, stamp and restored state'
$m=$rolled.Clone();$m.RuleRun=[guid]::NewGuid().ToString('N')
Confirm-Blocked {Read-RuleTest $m} '不符'
$fixture.Dns.Dns4='192.0.2.7'
Confirm-Blocked {Read-RuleTest $rolled} '授权原值'
$fixture.Dns.Dns4='auto'
$m=$q.Clone();$m.RuleProof=$decline.Token
Confirm-Blocked {Read-RuleTest $m} '回执'
$fixture.Answer=$true
$req.RuleRun=[guid]::NewGuid().ToString('N')
$kept=Invoke-BundleTransaction $req
Confirm-Fixture ($kept.Status -eq '已核实' -and (Test-Maps $fixture.Dns $target)) 'manual keep after successful validation'
$proof=$req.Clone();$proof.Kind='RuleReceipt';$proof.Mode='Read';$proof.RuleProof=$kept.Token
$ok=Read-RuleTest $proof
Confirm-Fixture ($ok.Token -eq $kept.Token -and $ok.Stamp -eq $plan.Stamp) 'committed matching receipt'
$m=$proof.Clone();$m.RuleRun=[guid]::NewGuid().ToString('N')
Confirm-Blocked {Read-RuleTest $m} '不符'
$q.RuleProof=$kept.Token;$q.RuleLatest=$kept.Token
Confirm-Fixture ((Read-RuleTest $q).Status -eq '已符合') 'same configuration no change'
$m=$q.Clone();$m.RuleKey='B'*64
Confirm-Blocked {Read-RuleTest $m} '回执'
$fixture.Dns.Dns4='192.0.2.7'
Confirm-Blocked {Read-RuleTest $proof} '授权原值'
Confirm-Blocked {Read-RuleTest $q} '授权原值'
Confirm-Fixture ($fixture.Dns.Dns4 -eq '192.0.2.7') 'does not overwrite a third value'
$fixture.Dns.Dns4='auto';$fixture.Dns.Dns6='auto'
$req.RuleRun=[guid]::NewGuid().ToString('N')
$req.RuleProof=$kept.Token;$req.RuleLatest=$kept.Token
$req.Stamp=(Read-RuleTest $q).Stamp
&{
    function Wait-CenterDecision {$fixture.Revoked=$true;return $true}
    Confirm-Blocked {Invoke-BundleTransaction $req} '已回滚'
}
Confirm-Fixture ($fixture.Dns.Dns4 -eq 'auto' -and $fixture.Dns.Dns6 -eq 'auto') 'authorization revoked before keep'
$fixture.Revoked=$false
$req.RuleRun=[guid]::NewGuid().ToString('N')
$again=Invoke-BundleTransaction $req
Confirm-Fixture ($again.Status -eq '已核实' -and (Test-Maps $fixture.Dns $target)) 'second verified execution'
$q.RuleLatest=$again.Token
Confirm-Fixture ((Read-RuleTest $q).Status -eq '已符合') 'first and latest receipt'
$m=$q.Clone();$m.RuleProof=$again.Token
Confirm-Blocked {Read-RuleTest $m} '人工确认'
$file=Join-Path (Get-CenterPath 'config-changes' $again.Token) 'result.dat'
$dir=[IO.DirectoryInfo](Get-CenterPath 'config-changes' $decline.Token)
$attrs=$dir.Attributes
$declinePath=[IO.Path]::Combine($dir.FullName,'result.dat')
try{
    $dir.Attributes=$attrs -bor [IO.FileAttributes]::Hidden
    [IO.File]::Move($declinePath,($declinePath+'.m'))
    try{
        Confirm-Blocked {Read-RuleTest $q} '待复核'
        Confirm-Fixture ((Get-ReviewTotals).Missing -eq 1) 'tray also includes a hidden record without receipt'
    }finally{[IO.File]::Move(($declinePath+'.m'),$declinePath)}
}finally{$dir.Attributes=$attrs}
$orig=[IO.File]::ReadAllBytes($file)
[IO.File]::Move($file,($file+'.m'))
try{Confirm-Blocked {Read-RuleTest $q} '待复核'}finally{[IO.File]::Move(($file+'.m'),$file)}
[IO.File]::WriteAllBytes($file,[byte[]](0,1,2,3))
try{Confirm-Blocked {Read-RuleTest $q} '待复核'}finally{[IO.File]::WriteAllBytes($file,$orig)}
Confirm-Fixture ((Read-RuleTest @{Mode='Read';Kind='RuleReview'}).Status -eq '已核实') 'full record review'
$save.Fields=@{Dns4='192.0.2.54'};$save.Token=$q.Token;$save.Revision=$q.Revision
[void](Save-NetworkProfile $save)
Confirm-Blocked {Read-RuleTest $q} '修订'
"Simulated rule transactions: $count checks passed. Original encrypted profile, backup, rollback, changed authorization, repair and receipt."
