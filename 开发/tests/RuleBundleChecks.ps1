#requires -Version 5.1
# Real encrypted records and transaction worker with in-memory network and authority providers.
[CmdletBinding()]param([switch]$DoublesOnly)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
if(('RuleAccess' -as [type]) -or ('SystemProxy' -as [type])){throw 'Native network providers must not be loaded.'}
function Get-AddressRisk {''}
function Assert-RuleProxyPolicy {if($fixture.Policy){throw '策略控制'}}
function Read-ProxyPlan($F) {Convert-FieldMap $fixture.Lan}
function Set-ProxyPlan($Target,$Previous,$Journal=$null) {
    if(!(Test-Maps $Previous $fixture.Lan)){throw '代理已改变'}
    $journal.Proxy=$true
    $fixture.Lan=Convert-FieldMap $Target
    Add-Call "Proxy $($Target.Manual)"
    if($fixture.FailProxy -and $Target.Manual -eq 'on'){throw '代理部分生效'}
}
function Assert-RuleApproval($Request) {
    [void](Get-RuleSteps $Request)
    if($fixture.Revoked){throw '暂停执行'}
}
function Wait-CenterDecision {
    if($fixture.Change){$fixture.Lan.Server='10.1.2.33:18128'}
    if($fixture.Pause){$fixture.Revoked=$true}
    return $fixture.Answer
}
Assert-Mocks @('Set-DnsClientServerAddress','Get-NetAdapter','New-NetRoute','Set-NetRoute','Remove-NetRoute')
foreach($name in 'Set-ProxyPlan','Read-ProxyPlan','Wait-CenterDecision','Assert-RuleApproval','Assert-RuleProxyPolicy'){
    if((Get-Command $name -CommandType Function -ErrorAction Stop).ScriptBlock.File -cne $PSCommandPath){
        throw "Unexpected native provider: $name"
    }
}
$id=$nic.InterfaceGuid.ToString('D')
$identity=@{Id=$id;Name=$nic.Name;Model=$nic.InterfaceDescription;Index=[string]$nic.ifIndex}
$address=$identity.Clone();$address.Kind='Address';$address.Fields=@{Dns4='10.1.2.11'}
$route=$identity.Clone();$route.Kind='Route';$route.Fields=@{Dest='10.1.3.0/24';Hop='10.1.2.11';Cost='11';Lifetime='active'}
$proxy=@{Kind='Proxy';Fields=@{Layer='Lan';Server='10.1.2.11:18128';Bypass='service.lab.example';Direct='on'
    Manual='on';UsePac='off';Pac='';AutoDetect='off'}}
$direct=Convert-ProxyPlan @{Layer='Lan';Server='';Bypass='';Direct='on';Manual='off';UsePac='off';Pac='';AutoDetect='off'}
$all=@($address,$route,$proxy)
function Reset-Simulation {
    $fixture.Lan=Convert-FieldMap $direct
    $fixture.Dns=@{Dns4='auto';Dns6='auto'}
    $fixture.Route=@{ActiveStore=@();PersistentStore=@()}
    $fixture.Calls=@();$fixture.Answer=$false;$fixture.Change=$false;$fixture.Pause=$false
    $fixture.Revoked=$false;$fixture.FailProxy=$false;$fixture.Policy=$false
}
function As-Request($item){ConvertFrom-Json -InputObject (ConvertTo-Json -InputObject $item -Compress -Depth 12)}
function New-RuleExample($steps){
    $bundle=Save-BundleRecord (As-Request @{Label=[guid]::NewGuid().ToString('N');Kind='Bundle';Mode='Save';Steps=@($steps)})
    $q=$identity.Clone()
    $q.Mode='Read';$q.Kind='RulePlan';$q.Seconds=60;$q.Token=$bundle.Token;$q.Revision=$bundle.Stamp
    $q.RuleSource='Bundle';$q.RuleBase='';$q.Fields=@{};$q.RuleKey='A'*64
    $q.CheckTarget='service.lab.example'
    $q.RuleVia=if(@($steps|Where-Object Kind -eq 'Proxy').Count){'other.lab.example'}else{''}
    return $q
}
function Read-Example($q){Invoke-CenterRequest (As-Request $q)}
function Start-Example($q){
    $plan=Read-Example $q
    if(!$q.RuleBase){$q.RuleBase=$plan.Fields.RuleBase}
    $req=$q.Clone();$req.Mode='Apply';$req.Kind='RuleApply'
    $req.Stamp=$plan.Stamp;$req.RuleRun=[guid]::NewGuid().ToString('N')
    $fixture.Run=$req
    Invoke-BundleTransaction (As-Request $req)
}
function Confirm-Example($result,[bool]$Keep){
    $p=$fixture.Run.Clone();$p.Mode='Read';$p.RuleProof=$result.Token
    $p.Kind=if($Keep){'RuleReceipt'}else{'RuleRollback'}
    $expected=if($Keep){'已核实'}else{'已回滚'}
    Confirm-Fixture ($result.Status -ceq $expected -and (Read-Example $p).Status -ceq '已核实') "verified $expected"
}
function Confirm-Restored {
    Confirm-Fixture ($fixture.Dns.Dns4 -eq 'auto' -and !$fixture.Route.ActiveStore.Count -and
        !$fixture.Route.PersistentStore.Count -and (Test-Maps $direct $fixture.Lan)) 'all settings restored'
}
if($DoublesOnly){return}
foreach($mask in 1..7){
    Reset-Simulation
    $steps=@(foreach($i in 0..2){if($mask -band (1 -shl $i)){$all[$i]}})
    $q=New-RuleExample $steps
    $plan=Read-Example $q
    Confirm-Fixture ($plan.Fields.RuleScope -ceq ($steps.Kind -join '+') -and !$fixture.Calls.Count) 'preview matches exact scope'
    $declined=Start-Example $q
    Confirm-Example $declined $false
    Confirm-Restored
    Confirm-Fixture ($fixture.Calls.Length -eq 2*$steps.Count) 'each attempted step undone once'
    if($mask -eq 7){
        $sequence=($fixture.Calls|ForEach-Object {$_.Split(' ')[0]}) -join ','
        Confirm-Fixture ($sequence -ceq 'DNS,AddRoute,Proxy,Proxy,RemoveRoute,DNS') "reverse order $sequence"
    }
    $fixture.Answer=$true
    $first=Start-Example $q
    Confirm-Example $first $true
    $q.RuleProof=$first.Token;$q.RuleLatest=$first.Token
    $countBefore=$fixture.Calls.Length
    Confirm-Fixture ((Read-Example $q).Status -ceq '已符合' -and $countBefore -eq $fixture.Calls.Length) 'matching steps skipped'
    Reset-Simulation
    if($mask -eq 7){$fixture.Dns.Dns4=$address.Fields.Dns4}
    $fixture.Answer=$true
    $again=Start-Example $q
    Confirm-Example $again $true
    if($mask -eq 7){Confirm-Fixture ($fixture.Calls.Length -eq 2 -and !($fixture.Calls -match '^DNS')) 'matching DNS was not rewritten'}
    $q.RuleLatest=$again.Token
    Confirm-Fixture ((Read-Example $q).Status -ceq '已符合') 'verified both first and latest'
}
$offers=Read-Example @{Mode='Read';Kind='RuleOptions'}
Confirm-Fixture (@($offers.Items|Where-Object {$_.Meta.ProxyStep -eq 'yes'}).Count -eq 4) 'three individual operations and four combinations available'
Reset-Simulation
$fixture.Dns.Dns4='10.1.2.55'
Confirm-Blocked {Read-Example $q} '授权原值'
Confirm-Fixture (!$fixture.Calls.Count -and $fixture.Dns.Dns4 -eq '10.1.2.55') 'external value retained'
Reset-Simulation
$fixture.Lan.AutoDetect='on'
Confirm-Blocked {Read-Example (New-RuleExample $all)} '自动检测'
$fixture.Lan.AutoDetect='off';$fixture.Policy=$true
Confirm-Blocked {Read-Example (New-RuleExample $all)} '策略'
$fixture.Policy=$false
$bad=New-RuleExample @($proxy,$address)
Confirm-Blocked {Read-Example $bad} '顺序'
$bad=$q.Clone();$bad.Steps=@($address)
Confirm-Blocked {Read-Example $bad} '规则类型'
$bad=$q.Clone();$bad.RuleVia=$bad.CheckTarget
Confirm-Blocked {Read-Example $bad} '代理的域名'
foreach($target in '0.0.0.0/0','10.0.0.0/7','192.0.2.0/24'){
    $r=As-Request $route;$r.Fields.Dest=$target
    Confirm-Blocked {Read-Example (New-RuleExample @($r))} '临时路由'
}
$r=As-Request $route;$r.Fields.Lifetime='persistent'
Confirm-Blocked {Read-Example (New-RuleExample @($r))} '临时路由'
$bad=$q.Clone();$bad.Id=$partnerNic.InterfaceGuid.ToString('D')
Confirm-Blocked {Read-Example $bad} '关联'
Confirm-Fixture (!$fixture.Calls.Count) 'no mutations on scope failures'
$fixture.FailProxy=$true
Confirm-Blocked {Start-Example $q} '代理部分生效'
Confirm-Restored
Reset-Simulation
$fixture.Pause=$true;$fixture.Answer=$true
Confirm-Blocked {Start-Example $q} '暂停执行'
Confirm-Restored
Reset-Simulation
$fixture.Change=$true
Confirm-Blocked {Start-Example $q} '需手动复查'
Confirm-Fixture ($fixture.Dns.Dns4 -eq 'auto' -and !$fixture.Route.ActiveStore.Count -and $fixture.Lan.Server -eq '10.1.2.33:18128') 'external change preserved while independent steps restored'
Confirm-Blocked {Read-Example $q} '待复核'
$rows=(Get-RecordPage @{Fields=@{Page='0';Pending='yes'}}).Items
Confirm-Fixture ($rows.Count -eq 1 -and $rows[0].Values.Outcome -ceq '需手动复查') 'conflicted step remains visible for manual review'
$token=$rows[0].Token
$folder=Get-CenterPath 'config-changes' $token
$prior=Join-Path $folder 'result.dat'
$observer=Join-Path $folder 'review.dat'
$original=(Get-FileHash -LiteralPath $prior).Hash
$diff=Get-ChangeReview @{Token=$token}
Confirm-Fixture (!$diff.Fields.Decision) 'cannot close review while third-party settings remain'
$fixture.Lan=Convert-FieldMap $direct
$check=Get-ChangeReview @{Token=$token}
Confirm-Fixture ($check.Fields.Decision -ceq '补记·现值符合原值') 'explicit observation allowed after user reconciles conflict'
$save=@{Kind='Reconcile';Mode='Save';Token=$token;Revision=$check.Stamp}
$fixture.Lan=Convert-FieldMap $proxy.Fields
Confirm-Blocked {Complete-MissingReceipt $save} '变化'
$fixture.Lan=Convert-FieldMap $direct
[void](Complete-MissingReceipt $save)
Confirm-Fixture ((Get-FileHash -LiteralPath $prior).Hash -ceq $original -and (Test-Path -LiteralPath $observer)) 'preserves the original outcome and creates independent evidence'
Confirm-Fixture ((Read-CenterRecord 'config-changes' $token).Outcome -ceq '补记·现值符合原值' -and (Get-ReviewTotals -Verify).Review -eq 0) 'new observation clears review but not recorded as a rollback'
Confirm-Blocked {Complete-MissingReceipt $save} '变化'
Confirm-Blocked {Get-UndoGroupSteps @{Token=$token}} '未确认'
Confirm-Fixture ((Read-Example $q).Status -eq '有差异') 'automation inspection permitted again only after manual review'
[IO.File]::Move($observer,$observer+'.original')
try{
    Confirm-Fixture ((Get-ReviewTotals).Review -eq 1 -and (Get-ReviewTotals -Verify).Review -eq 1) 'missing observation cannot be hidden by an index'
    $fake=Unprotect-CenterRecord ($observer+'.original') -EntropyName 'review.dat';$fake.ReceiptHash='F'*64
    Protect-CenterRecord $observer $fake
    Confirm-Fixture ((Get-ReviewTotals).Review -eq 1 -and (Get-ReviewTotals -Verify).Review -eq 1) 'mismatched evidence is never accepted'
    Confirm-Blocked {Read-Example $q} '待复核'
}finally{
    if([IO.File]::Exists($observer)){[IO.File]::Move($observer,$observer+'.invalid')}
    [IO.File]::Move($observer+'.original',$observer)
}
Confirm-Fixture ((Get-ReviewTotals -Verify).Review -eq 0 -and (Get-FileHash -LiteralPath $prior).Hash -ceq $original) 'reload after restoring the authentic observation'
"Passed $count simulated rule bundle checks. Seven step selections, authority, rollback, conflict and receipt chain."
