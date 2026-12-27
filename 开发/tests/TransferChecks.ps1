#requires -Version 5.1
# Real current-user encryption in a synthetic private profile. No host installation or adapter access.
[CmdletBinding()]param([switch]$LongHome)
$ErrorActionPreference='Stop'
trap { Write-Host $_.ScriptStackTrace; break }
Add-Type -AssemblyName System.Security
$dev=Split-Path -Parent $PSScriptRoot
$area=Join-Path $dev ('test-results\transfer\'+[guid]::NewGuid().ToString('N').Substring(0,9))
[void][IO.Directory]::CreateDirectory($area)
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $dev 'build\HeiWANGGUAN.exe')))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$storage=$asm.GetType('AppStorage',$true)
$boot=$asm.GetType('LegacyImport',$true)
$root=$storage.GetField('home',$flags)
$transfer=$boot.GetMethod('Transfer',$flags)
$withLock=$boot.GetMethod('WithWriterLock',$flags)
$ready=$boot.GetMethod('NeedsTransfer',$flags)
$read=$storage.GetMethod('Load',$flags)
$save=$storage.GetMethod('Save',$flags)
$ensure=$storage.GetMethod('Ensure',$flags)
$none=[Threading.CancellationToken]::None
$token='20260101-120000-bbbbbbbb'
$device='11111111-1111-4111-8111-111111111111'
$account=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$checks=0
function Assert-Transfer([bool]$Ok,[string]$Name){
    if(!$Ok){throw "Transfer check failed: $Name"}
    $script:checks++
}
function New-LocationFixture([string]$Name,[int]$Length=0){
    $where=Join-Path $area $Name
    if($Length -gt 0){
        $n=$Length-$where.Length-5
        if($n -lt 1){throw 'Use a shorter checkout.'}
        $where=Join-Path $where ('长'*$n)
    }
    [void][IO.Directory]::CreateDirectory($where)
    $script:old=Join-Path $where 'WNT'
    $script:oldData=Join-Path $old 'Data'
    $script:current=Join-Path $where 'HWG'
    $script:data=Join-Path $current 'Data'
    $root.SetValue($null,$current)
    Assert-Transfer (!$ready.Invoke($null,@())) 'no import in fresh profile'
    $root.SetValue($null,$old)
    $ensure.Invoke($null,@($oldData.PSObject.BaseObject))
    $root.SetValue($null,$current)
    Assert-Transfer ($ready.Invoke($null,@())) 'old private profile identified'
}
function Write-Previous([string]$Name,[string]$Value,[string]$Entropy){
    $bytes=[Text.Encoding]::UTF8.GetBytes($Value)
    $private=[Security.Cryptography.ProtectedData]::Protect($bytes,[Text.Encoding]::UTF8.GetBytes($Entropy),'CurrentUser')
    [IO.File]::WriteAllBytes($Name,$private)
}
function Add-Records {
    $root.SetValue($null,$old)
    try{
        foreach($b in 'network-groups','network-profiles','network-snapshots','route-plans','config-changes','adapter-repairs','reset'){
            $name=@{'network-groups'='group.dat';'network-profiles'='profile.dat';'network-snapshots'='snapshot.dat';'route-plans'='route.dat';'config-changes'='before.dat'}[$b]
            $entry=if($b -eq 'reset'){Join-Path $oldData $token}else{Join-Path $oldData ($b+'\'+$token)}
            $ensure.Invoke($null,@($entry.PSObject.BaseObject))
            if($b -eq 'adapter-repairs'){
                $adapter=@{FormatVersion=3;InterfaceGuid=$device;Action='SetMetric';CapturedUtc='2026-01-01T12:00:00Z'}
                [IO.File]::WriteAllText((Join-Path $entry 'adapter-before.json'),($adapter|ConvertTo-Json))
            }elseif($b -eq 'reset'){
                [IO.File]::WriteAllText((Join-Path $entry 'reset.log'),'pending')
            }else{
                $row=@{Token=$token;Branch=$b;Version=2;Label='测试';Kind='Address'}
                Write-Previous (Join-Path $entry $name) ($row|ConvertTo-Json) ('WindowsNetworkTool/2/'+$name)
                [IO.File]::WriteAllText((Join-Path $entry 'title.dat'),'disposable')
            }
        }
    }finally{$root.SetValue($null,$current)}
}
function Add-LegacySettings([string]$Owner){
    Write-Previous "$oldData\pref-Performance.bin" 'Fast' 'WNT/pref-Performance'
    Write-Previous "$oldData\pref-Pins.bin" ("Paths"+[char]0+"Device") 'WNT/pref-Pins'
    $rules=foreach($num in 1,2){
        $r=@{Id=[guid]::NewGuid().ToString('N');Device=$device;Network='22222222-2222-4222-8222-222222222222';Name='模拟';Model='Synthetic';Label='测试规则';
            Host='service.example.test';Ranges='192.0.2.0/24';Profile=$token;Trigger='Network';Revision='A'*64;Values=@{Dns4='192.0.2.53'};
            Grant='B'*64;Proof=$token;Latest=$token;Origin='old-base';Scope='Address';Paused=$false}
        if($num -eq 2){$r.Pending='a'*32;$r.Stamp='C'*64}
        $r
    }
    $book=@{Owner=$Owner;Version=1;Paused=$false;Rules=@($rules)}
    Write-Previous "$oldData\rules.bin" ($book|ConvertTo-Json -Depth 5) 'WNT/rules'
    [IO.File]::WriteAllText("$oldData\rules-lab.bin",'never import')
}
function Get-SourceState {
    @(Get-ChildItem -LiteralPath $oldData -Recurse -File|Sort-Object FullName|ForEach-Object {$_.Name+':'+(Get-FileHash -LiteralPath $_.FullName).Hash}) -join ','
}
function Expect-Blocked([Threading.CancellationToken]$Stop,[string]$Name,[type]$Expected=[IO.InvalidDataException]){
    $threw=$false
    try{[void]$transfer.Invoke($null,@($false,$Stop.PSObject.BaseObject))}catch{$cause=$_.Exception.InnerException;if($cause -is [Reflection.TargetInvocationException]){$cause=$cause.InnerException};if($cause -isnot $Expected -and $_.Exception.GetBaseException() -isnot $Expected){throw};$threw=$true}
    Assert-Transfer ($threw -and !(Test-Path -LiteralPath $data)) $Name
}
$target=if($LongHome){178}else{0}
New-LocationFixture '原资料' $target
if($LongHome){Assert-Transfer ($current.Length -eq 178) 'exact longest supported root'}
Add-Records
Add-LegacySettings $account
$before=Get-SourceState
$cancel=[Threading.CancellationTokenSource]::new()
$cancel.Cancel()
Expect-Blocked $cancel.Token 'cancel before publication' ([OperationCanceledException])
$cancel.Dispose()
$ensure.Invoke($null,@("$current\M0000000"))
[IO.File]::WriteAllText("$current\M0000000\message.txt",'old stage')
$result=$withLock.Invoke($null,@($false,$none.PSObject.BaseObject))
Assert-Transfer $result.Item2 'pending records and paused rules require review'
$summary=$result.Item1
Assert-Transfer ($summary.Contains('7 份记录') -and $summary.Contains('4 项待人工复核') -and $summary.Contains('2 条规则')) 'counts include interrupted records'
Assert-Transfer ((Get-SourceState) -ceq $before) 'old data byte for byte'
Assert-Transfer ($read.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance')) -ceq 'Fast') 'reencrypted setting'
Assert-Transfer ($read.Invoke($null,@($data.PSObject.BaseObject,'pref-Pins')) -ceq ("Paths"+[char]0+"Device")) 'preference order'
Assert-Transfer ((Get-FileHash -LiteralPath "$oldData\pref-Performance.bin").Hash -cne (Get-FileHash -LiteralPath "$data\pref-Performance.bin").Hash) 'ciphertext changed'
$copied=$read.Invoke($null,@($data.PSObject.BaseObject,'rules'))|ConvertFrom-Json
Assert-Transfer ($copied.Paused -and $copied.Rules.Count -eq 2 -and !@($copied.Rules|Where-Object {!$_.Paused -or $_.Grant -or $_.Proof -or $_.Latest}).Count) 'all permissions revoked'
Assert-Transfer ($copied.Rules[1].Pending -ceq ('a'*32) -and $copied.Rules[1].Stamp -ceq ('C'*64) -and !$copied.Rules[0].Origin) 'recovery token preserved, stale origin cleared'
Assert-Transfer (!(Test-Path -LiteralPath "$data\rules-lab.bin") -and !(Test-Path -LiteralPath "$data\network-profiles\$token\title.dat")) 'no lab or cache'
Assert-Transfer ((Get-FileHash -LiteralPath "$data\config-changes\$token\before.dat").Hash -ceq (Get-FileHash -LiteralPath "$oldData\config-changes\$token\before.dat").Hash) 'unchanged record hashes'
Assert-Transfer ($read.Invoke($null,@($data.PSObject.BaseObject,'transfer')) -ceq $summary -and !$ready.Invoke($null,@())) 'atomic marker'
Assert-Transfer ([IO.File]::ReadAllText("$current\M0000000\message.txt") -ceq 'old stage') 'existing stage retained'
$save.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance','Eco'))
Assert-Transfer ($transfer.Invoke($null,@($false,$none.PSObject.BaseObject)) -ceq '' -and $read.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance')) -ceq 'Eco') 'retry keeps new settings'
New-LocationFixture '身份不符' $target
Add-LegacySettings 'S-1-0-0'
Expect-Blocked $none 'foreign ownership'
Assert-Transfer (@(Get-ChildItem -LiteralPath $current -Directory).Count -eq 0) 'new temporary data rolled back'
New-LocationFixture '密文损坏' $target
Add-Records
[IO.File]::WriteAllBytes("$oldData\network-groups\$token\group.dat",[byte[]]@(1,2,3))
Expect-Blocked $none 'tampering refuses whole profile'
$blank=$withLock.Invoke($null,@($true,$none.PSObject.BaseObject))
Assert-Transfer ($blank.Item2 -and $blank.Item1.Contains('独立资料') -and !(Test-Path -LiteralPath "$data\network-profiles")) 'explicit separate profile'
$getList=$asm.GetType('StudioSettings',$true).GetMethod('GetList',$flags)
Assert-Transfer (($read.Invoke($null,@($data.PSObject.BaseObject,'independent')) -ceq '1') -and
   ($getList.Invoke($null,@('Performance',$false))).Length -eq 0) 'separate profile suppresses legacy settings'
$save.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance','Eco'))
$list=$getList.Invoke($null,@('Performance',$false))
Assert-Transfer ($list.Length -eq 1 -and $list[0] -ceq 'Eco') 'independent settings remain editable'
New-LocationFixture '仅偏好' $target
Add-LegacySettings $account
[IO.File]::Move("$oldData\rules.bin","$oldData\ignored.old")
$result=$withLock.Invoke($null,@($false,$none.PSObject.BaseObject))
Assert-Transfer (!$result.Item2 -and $result.Item1 -and ($read.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance')) -ceq 'Fast')) 'preference only migration auto-opens'
New-LocationFixture '原有新资料' $target
$save.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance','Balanced'))
Add-LegacySettings $account
Assert-Transfer ($transfer.Invoke($null,@($false,$none.PSObject.BaseObject)) -ceq '' -and $read.Invoke($null,@($data.PSObject.BaseObject,'pref-Performance')) -ceq 'Balanced') 'do not merge existing destination'
if($LongHome){
    New-LocationFixture '路径超限' 178
    $excess=Join-Path (Split-Path -Parent $current) 'HWG1'
    $root.SetValue($null,$excess)
    Expect-Blocked $none '179 refused before creating target' ([IO.PathTooLongException])
}
"Transfer checked $checks assertions. Current-user encryption, consent reset, pending receipts, interruption and independent data."
