#requires -Version 5.1
# Real files, current-user DPAPI and application code. No device changes or real user data.
[CmdletBinding()]param([Parameter(Mandatory)][string]$ArchiveV3,[switch]$LongHome)
$ErrorActionPreference='Stop'
trap { Write-Host $_.ScriptStackTrace;break }
. (Join-Path $PSScriptRoot 'ProviderChecks.ps1') -AddressFixtureOnly
function Get-PresentAdapters {$nic}
function Get-AddressRisk {''}
function Get-NetNeighbor {}
function Get-NetIPAddress {}
$area=Join-Path $dev ('test-results\import\'+[guid]::NewGuid().ToString('N').Substring(0,9))
[void][IO.Directory]::CreateDirectory($area)
$homePath=Join-Path $area 'HWG'
if($LongHome){
    # A synthetic profile at the application's exact path budget. Do not switch Windows users.
    $prefix=Join-Path $area 'Users\中文 长用户名'
    $suffix='\AppData\Local\HWG'
    $fill=178-$prefix.Length-$suffix.Length
    if($fill -lt 1){throw 'Run tests from a shorter project location to reach the 178-character boundary.'}
    $homePath=$prefix+('长'*$fill)+$suffix
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($homePath))
    Confirm-Fixture ($homePath.Length -eq 178) 'synthetic long profile'
}
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $dev 'build\HeiWANGGUAN.exe')))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$store=$asm.GetType('AppStorage',$true)
$store.GetField('home',$flags).SetValue($null,$homePath)
$runImport=$asm.GetType('LegacyImport',$true).GetMethod('Run',$flags)
function Field($obj,$name){$obj.GetType().GetField($name,'NonPublic,Instance').GetValue($obj)}
function Call-Storage($name,[object[]]$argv){$store.GetMethod($name,$flags).Invoke($null,[object[]]@($argv|ForEach-Object {$_.PSObject.BaseObject}))}
Confirm-Fixture ((Call-Storage 'get_Home' @()) -ceq $homePath -and !(Test-Path -LiteralPath $homePath)) 'isolation'
$seed=Join-Path $area '版本 3 中文路径'
$length=261-37-('\logs\network-groups\20000101-000000-aaaaaaaa').Length
$toolDirectory=Join-Path $seed ('x'*($length-$seed.Length-1))
$source=$toolDirectory.ToString()
[void][IO.Directory]::CreateDirectory($source)
$first=New-TestRequest Address @{Dns4='192.0.2.53'}
$next=New-TestRequest Routes @{R00='198.51.100.0/24|192.0.2.1|persistent|9'}
$bundle=@{Mode='Save';Kind='Bundle';Fields=@{};Steps=@($first,$next);Seconds=60;Stamp='';Token='';Label='实验室有线';Revision='';Group='实验';Favorite='yes';Hotkey=''}
& {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($ArchiveV3)
    try{
        $buffer=[IO.MemoryStream]::new()
        $zip.GetEntry('Windows网络工具.exe').Open().CopyTo($buffer)
        $bytes=$buffer.ToArray()
        if([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-','') -cne '54FBD5590945F86B7998F9D30202937739105C0CAB164C851FDF7F5928B0078C'){throw 'Baseline mismatch'}
        $original=[Reflection.Assembly]::Load($bytes)
        $ps=[IO.StreamReader]::new($original.GetManifestResourceStream('NetworkCenter.ps1'))
        . ([ScriptBlock]::Create($ps.ReadToEnd()))
        $ps.Dispose()
        $saved=Save-BundleRecord $bundle
        $bundle.Token=$saved.Token;$bundle.Revision=$saved.Stamp
        $script:legacyPath=Join-Path (Get-CenterPath 'network-groups' $saved.Token) 'group.dat'
        $script:originalHash=(Get-FileHash -LiteralPath $script:legacyPath).Hash
        $bundle.Label='实验室有线 · 修改'
        $failed=$false
        try{[void](Save-BundleRecord $bundle)}catch{$failed=$_.Exception.GetBaseException() -is [IO.IOException]}
        Confirm-Fixture ($failed -and (Split-Path $script:legacyPath).Length+37 -eq 261) '3.0 fails on 261'
    }finally{$zip.Dispose()}
}
$items=@{}
foreach($branch in 'network-profiles','network-snapshots','route-plans','config-changes','adapter-repairs','reset'){
    $dir=if($branch -eq 'reset'){[IO.Directory]::CreateDirectory((Join-Path $source 'logs\20261001-000000-a1a1a1a1')).FullName}else{New-RepairDirectory $source $branch}
    $token=[IO.Path]::GetFileName($dir);$items[$branch]=$token
    $data=@{Version=2;Branch=$branch;Token=$token;Id=$nic.InterfaceGuid.ToString('D');Model=$nic.InterfaceDescription;Device=$nic.Name;Label='原方案';Kind='Good';Time='2020-01-01 00:00:00';Fields=@{Dns4='auto'};Pinned=$false}
    switch($branch){
        'network-profiles'{Protect-CenterRecord (Join-Path $dir 'profile.dat') $data}
        'network-snapshots'{Protect-CenterRecord (Join-Path $dir 'snapshot.dat') $data;Protect-CenterRecord (Join-Path $dir 'title.dat') (Get-ShortRecord $data '已保存')}
        'route-plans'{Protect-CenterRecord (Join-Path $dir 'route.dat') $data}
        'config-changes'{Protect-CenterRecord (Join-Path $dir 'before.dat') $data}
        'adapter-repairs'{
            $row=@{FormatVersion=1;InterfaceGuid=$nic.InterfaceGuid.ToString('D');CapturedUtc='2020-01-01T00:00:00Z';PersistentStore=$null;PersistentEntryPresent=$false;ActiveStore=@{AutomaticMetric='Enabled';Forwarding='Disabled';InterfaceMetric=25}}
            $file=Join-Path $dir 'adapter-before.json'
            [IO.File]::WriteAllText($file,($row|ConvertTo-Json))
            $ack=@{FormatVersion=1;InterfaceGuid=$row.InterfaceGuid;BeforeSha256=(Get-FileHash -LiteralPath $file).Hash;FinishedUtc=$row.CapturedUtc;Outcome='COMPLETED'}
            [IO.File]::WriteAllText((Join-Path $dir 'adapter-result.json'),($ack|ConvertTo-Json))
        }
        'reset'{
            $file=Join-Path $dir 'sample.txt'
            [IO.File]::WriteAllText($file,'example')
            $manifest=@{Version=1;Mode='deep';Files=@(@{Name='sample.txt';Bytes=7;Sha256=(Get-FileHash -LiteralPath $file).Hash})}
            [IO.File]::WriteAllText((Join-Path $dir 'backup-manifest.json'),($manifest|ConvertTo-Json -Depth 5))
        }
    }
}
$preview=$runImport.Invoke($null,@($source,$false))
Confirm-Fixture ((Field $preview 'Candidates') -eq 7 -and !(Test-Path -LiteralPath $homePath)) ('preview '+((Field $preview 'Errors') -join ' '))
$copy=$asm.GetType('LegacyImport',$true).GetMethod('Confirm',$flags).Invoke($null,@($preview))
Confirm-Fixture ((Field $copy 'Saved') -eq 7 -and (Field $copy 'Pending') -eq 2) ('copy '+((Field $copy 'Errors') -join ' '))
$second=$runImport.Invoke($null,@((Join-Path $source 'logs').ToString(),$true))
Confirm-Fixture ((Field $second 'Skipped') -eq 7 -and !(Field $second 'Errors').Count) 'deduplication'
$toolDirectory=$homePath;$appRecordFolder='Data'
$oldMetric=Read-MetricPlan $nic $items['adapter-repairs']
Confirm-Fixture ($oldMetric.Active.Mode -ceq 'AutoMetric' -and $oldMetric.Saved.Inherited) 'v1 metric readable after import'
$unbound=Get-ConfigList 'network-profiles'
Confirm-Fixture ($unbound.Items.Count -eq 1 -and !$unbound.Items[0].Meta.Binding -and $unbound.Items[0].Values.Dns4 -ceq 'auto') 'unbound 2.x profile stays unbound'
$imported=Read-CenterRecord 'network-groups' $bundle.Token
Confirm-Fixture ($imported.Label -ceq '实验室有线' -and (Get-BundleList).Items.Count -eq 1) 'recover old group'
$saved=Save-BundleRecord $bundle
Confirm-Fixture ((Read-CenterRecord 'network-groups' $saved.Token).Label -ceq $bundle.Label -and (Get-FileHash -LiteralPath $legacyPath).Hash -ceq $originalHash) 'candidate group edited + original untouched'
$check=$runImport.Invoke($null,@($source,$false))
Confirm-Fixture ((Field $check 'Errors').Count -eq 1 -and (Field $check 'Skipped') -eq 6) 'edited record not overwritten'
$cache=Call-Storage get_Cache @()
$cacheKey='device-'+('a'*32)
Call-Storage Save @($cache,$cacheKey,'cache')
Call-Storage Save @($cache,'keep','ignored')
Confirm-Fixture ((Call-Storage Load @($cache,$cacheKey)) -eq 'cache' -and (Call-Storage ClearCache @()) -eq 1 -and (Call-Storage Load @($cache,'keep')) -eq 'ignored') 'selective cache cleanup'
Confirm-Fixture ((Read-CenterRecord 'network-profiles' $items['network-profiles']).Label -ceq '原方案' -and (Get-ReviewTotals -Verify).Missing -eq 1) 'no deleted backups'
foreach($f in @(@('network-profiles','profile.dat'),@('route-plans','route.dat'))){
    $r=Read-CenterRecord $f[0] $items[$f[0]];$r.Label='覆盖'
    Update-CenterFile (Join-Path (Get-CenterPath $f[0] $r.Token) $f[1]) $r
    Confirm-Fixture ((Read-CenterRecord $f[0] $r.Token).Label -ceq '覆盖') ('roundtrip '+$f[0])
}
$req=@{Id=$nic.InterfaceGuid.ToString('D');Model=$nic.InterfaceDescription;Token=$items['network-snapshots']}
$title=Join-Path (Get-CenterPath 'network-snapshots' $req.Token) 'title.dat'
[void](Set-SnapshotPin $req)
$lock=[IO.File]::Open($title,'Open','Read','Read')
try{
    $ack=Set-SnapshotPin $req
    Confirm-Fixture ($ack.Info -match '摘要未更新' -and !(Get-RecordIndex 'network-snapshots' $req.Token).Pinned) 'stale index re-read after denial'
}finally{$lock.Dispose()}
Confirm-Fixture (!(Read-CenterRecord 'network-snapshots' $req.Token).Pinned) 'pin state persisted'
$before=Join-Path (Get-CenterPath 'config-changes' $items['config-changes']) 'before.dat'
$receipt=Join-Path (Split-Path $before) 'result.dat'
$frozen=(Get-FileHash -LiteralPath $before).Hash
$rebuilt=Invoke-CenterRequest @{Mode='Save';Kind='Reindex'} -WriteWorker
Confirm-Fixture ($rebuilt.Fields.Rebuilt -eq 1 -and $rebuilt.Fields.Skipped -eq 1 -and !(Unprotect-CenterRecord $title).Pinned -and !(Test-Path -LiteralPath $receipt) -and (Get-FileHash -LiteralPath $before).Hash -ceq $frozen) 'rebuild fixes index and cannot invent a missing receipt'
$ack=@{Token=$items['config-changes'];Hash=(Get-FileHash -LiteralPath $before).Hash;Outcome='需手动复查'}
Protect-CenterRecord $receipt $ack
Confirm-Fixture ((Get-ReviewTotals -Verify).Review -eq 1 -and (Get-ReviewTotals).Missing -eq 0) 'unverified result included'
$ack.Outcome='已核实'
Update-CenterFile $receipt $ack
Confirm-Fixture ((Get-ReviewTotals -Verify).Review -eq 0) 'fully verified receipt'
$reindexed=Invoke-CenterRequest @{Mode='Save';Kind='Reindex'} -WriteWorker
Confirm-Fixture ($reindexed.Fields.Rebuilt -eq 2 -and $reindexed.Fields.Skipped -eq 0) 'rebuild verified receipt'
$ack.Hash='invalid'
Update-CenterFile $receipt $ack
Confirm-Fixture ((Get-ReviewTotals -Verify).Review -eq 1) 'tampered receipt withheld'
$blocked=Join-Path (Get-CenterPath 'network-groups' $saved.Token) 'group.dat'
$old=(Get-FileHash -LiteralPath $blocked).Hash
$lock=[IO.File]::Open($blocked,'Open','Read','Read')
try{
    $caught=$false;try{Update-CenterFile $blocked $bundle}catch{$caught=$true}
    Confirm-Fixture ($caught -and (Get-FileHash -LiteralPath $blocked).Hash -ceq $old) 'locked original unchanged'
}finally{$lock.Dispose()}
$corrupt=& { $appRecordFolder='logs'; New-RepairDirectory $source 'network-profiles' }
[IO.File]::WriteAllText((Join-Path $corrupt 'profile.dat'),'corrupt')
$verify=$runImport.Invoke($null,@($source,$true))
Confirm-Fixture (((Field $verify 'Errors') -join ' ') -match '无法解密') 'cannot decrypt corrupt material'
Confirm-Fixture ((Get-FileHash -LiteralPath $legacyPath).Hash -ceq $originalHash -and !$fixture.Calls.Count) 'original preserved / no adapter writes'
$afterCorruption=Invoke-CenterRequest @{Mode='Save';Kind='Reindex'} -WriteWorker
Confirm-Fixture ($afterCorruption.Fields.Skipped -eq 1 -and (Get-ReviewTotals -Verify).Review -eq 1) 'no reindex of invalid result'
# Fresh old source, with an interrupted repair and a later retry of the import.
$fresh=(Join-Path $area 'retry').ToString()
$older=& { $appRecordFolder='logs'; New-RepairDirectory $fresh 'adapter-repairs' }
$pendingName=[IO.Path]::GetFileName($older)
$prior=Join-Path (Join-Path $source 'logs\adapter-repairs') $items['adapter-repairs']
foreach($name in 'adapter-before.json','adapter-result.json'){
    [IO.File]::Copy((Join-Path $prior $name),(Join-Path $older $name))
}
$unfinished=Join-Path $older 'adapter-result.json'
$info=[IO.File]::ReadAllText($unfinished)|ConvertFrom-Json
foreach($state in 'PARTIAL','UNCONFIRMED','ABORTED'){
    $info.Outcome=$state
    [IO.File]::WriteAllText($unfinished,($info|ConvertTo-Json))
    $preview=$runImport.Invoke($null,@($fresh,$false))
    Confirm-Fixture ((Field $preview 'Pending') -eq 1 -and (Field $preview 'Candidates') -eq 1) ('unfinished '+$state)
}
$info.Outcome='COMPLETED'
[IO.File]::WriteAllText($unfinished,($info|ConvertTo-Json))
$previewed=$asm.GetType('LegacyImport').GetMethod('Confirm',$flags).Invoke($null,@($preview))
Confirm-Fixture ((Field $previewed 'Errors').Count -eq 1 -and (Field $previewed 'Saved') -eq 0) 'different contents after preview cannot be imported'
$again=$runImport.Invoke($null,@($fresh,$false))
$locker=[IO.File]::Open($unfinished,'Open','Read','None')
try{
    $interrupted=$asm.GetType('LegacyImport').GetMethod('Confirm',$flags).Invoke($null,@($again))
    Confirm-Fixture ((Field $interrupted 'Errors').Count -eq 1 -and (Field $interrupted 'Saved') -eq 0) 'inaccessible item not activated'
}finally{$locker.Dispose()}
# Incomplete private staging directories must stay invisible and a fresh retry can succeed.
$parent=Join-Path $homePath 'Data\adapter-repairs'
$stage=Join-Path $parent '.import-dddddddddddd'
[void][IO.Directory]::CreateDirectory($stage)
[IO.File]::WriteAllText((Join-Path $stage 'adapter-before.json'),'partial')
$recovered=$asm.GetType('LegacyImport').GetMethod('Confirm',$flags).Invoke($null,@($again))
Confirm-Fixture ((Field $recovered 'Saved') -eq 1 -and (Read-MetricPlan $nic $pendingName).Active.Mode -ceq 'AutoMetric') 'fresh retry despite old incomplete staging'
$badVersion=& { $appRecordFolder='logs'; New-RepairDirectory $fresh 'network-profiles' }
$badToken=[IO.Path]::GetFileName($badVersion)
$denied=$false
try{Assert-PrivateRecordPath (Join-Path $badVersion 'profile.dat')}catch{$denied=$true}
Confirm-Fixture $denied 'application writer refuses out-of-scope legacy directory'
& {
    $appRecordFolder='logs'
    Protect-CenterRecord (Join-Path $badVersion 'profile.dat') @{Version=99;Token=$badToken;Branch='network-profiles';Fields=@{Dns4='auto'}}
}
$frozen=(Get-FileHash -LiteralPath (Join-Path $badVersion 'profile.dat')).Hash
$future=$runImport.Invoke($null,@($fresh,$true))
Confirm-Fixture ((Field $future 'Errors').Count -eq 1 -and (Field $future 'Skipped') -eq 1 -and
    !(Test-Path -LiteralPath (Get-CenterPath 'network-profiles' $badToken)) -and
    (Get-FileHash -LiteralPath (Join-Path $badVersion 'profile.dat')).Hash -ceq $frozen) 'unknown version refused and source retained'
# Preferences live in the isolated account directory, loads from a second assembly are independent.
$prefs=$asm.GetType('StudioSettings',$true)
$args3=[object[]]::new(3)
$args3[0]='Performance';$args3[1]=[string[]]@('Eco');$args3[2]=$false
[void]$prefs.GetMethod('SetList',$flags).Invoke($null,$args3)
$another=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $dev 'build\HeiWANGGUAN.exe')))
$another.GetType('AppStorage').GetField('home',$flags).SetValue($null,$homePath)
$loaded=$another.GetType('StudioSettings').GetMethod('GetList',$flags).Invoke($null,@('Performance',$false))
Confirm-Fixture ($loaded.Count -eq 1 -and $loaded[0] -ceq 'Eco') 'encrypted preferences shared across two loaded application copies'
$log=Call-Storage get_Logs @()
Call-Storage Save @($log,'maintenance','first')
Call-Storage Save @($log,'maintenance','latest')
Confirm-Fixture ((Call-Storage Load @($log,'maintenance')) -ceq 'latest' -and (Call-Storage ClearCache @()) -eq 0) 'maintenance summary stored separately from cache'
if($LongHome){
    $excess=$prefix+('长'*($fill+1))+$suffix
    $testApp=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $dev 'build\HeiWANGGUAN.exe')))
    $longStore=$testApp.GetType('AppStorage',$true)
    $longStore.GetField('home',$flags).SetValue($null,$excess)
    $blocked=$false
    try{[void]$longStore.GetMethod('Save',$flags).Invoke($null,@([string]($excess+'\Data'),'pref-boundary','must not be written'))}
    catch{$blocked=$_.Exception.GetBaseException() -is [IO.PathTooLongException]}
    Confirm-Fixture ($excess.Length -eq 179 -and $blocked -and ![IO.Directory]::Exists($excess)) 'over-budget root rejected without creating any data'
    Confirm-Fixture ((Get-FileHash -LiteralPath $legacyPath).Hash -ceq $originalHash) 'long profile leaves the original intact'
    'Synthetic home length 178 succeeded, length 179 rejected without creating data.'
}
# Review history belongs with its original encrypted receipt, independently of disposable summaries.
$history=(Join-Path $area 'observations').ToString()
$sample=& { $appRecordFolder='logs'; New-RepairDirectory $history 'config-changes' }
$name=[IO.Path]::GetFileName($sample)
$beforePath=Join-Path $sample 'before.dat'
$receiptPath=Join-Path $sample 'result.dat'
$reviewPath=Join-Path $sample 'review.dat'
& {
    # Only the synthetic 3.x source uses the original logs layout. Import and read back through Data.
    $appRecordFolder='logs'
    Protect-CenterRecord $beforePath @{Version=2;Token=$name;Branch='config-changes';Kind='Address';Reversible=$true;Before=@{Dns4='auto'};After=@{Dns4='192.0.2.53'}}
    $hash=(Get-FileHash -LiteralPath $beforePath).Hash
    Protect-CenterRecord $receiptPath @{Token=$name;Hash=$hash;Outcome='需手动复查';Reason='模拟外部变更'}
    $invalid=@{Token=$name;Hash=$hash;ReceiptHash='A'*64;Outcome='补记·现值符合原值'}
    Protect-CenterRecord $reviewPath $invalid
    $badReview=$runImport.Invoke($null,@($history,$false))
    Confirm-Fixture ((Field $badReview 'Errors').Count -eq 1 -and (Field $badReview 'Candidates') -eq 0) 'observation from a different receipt refused'
    $invalid.ReceiptHash=(Get-FileHash -LiteralPath $receiptPath).Hash
    Update-CenterFile $reviewPath $invalid
}
$acceptedReview=$runImport.Invoke($null,@($history,$true))
Confirm-Fixture ((Field $acceptedReview 'Saved') -eq 1 -and (Field $acceptedReview 'Pending') -eq 0) 'consistent reviewed record imported'
$importedReview=Read-CenterRecord 'config-changes' $name
Confirm-Fixture ($importedReview.Outcome -ceq '补记·现值符合原值' -and $importedReview.Reason.Contains('模拟外部变更') -and
    (Get-FileHash (Join-Path (Get-CenterPath 'config-changes' $name) 'result.dat')).Hash -ceq (Get-FileHash -LiteralPath $receiptPath).Hash) 'earlier unresolved receipt retained with its review'
Confirm-Fixture (!$fixture.Calls.Count) 'migration and cleanup have no network provider mutations'
if($LongHome){
    # Restore the actual imported steps after cleanup. ProviderChecks guards all
    # network mutation commands and restricts the doubles to one synthetic adapter.
    $migrated=@((Get-BundleList).Items|Where-Object {$_.Token -ceq $bundle.Token})
    Confirm-Fixture ($migrated.Count -eq 1 -and $migrated[0].Title -ceq $bundle.Label) 'one edited bundle after cleanup'
    [object[]]$steps=$migrated[0].Meta.Steps|ConvertFrom-Json
    Confirm-Fixture ($steps.Count -eq 2 -and $steps[0].Kind -ceq 'Address' -and $steps[1].Kind -ceq 'Routes' -and
        $steps[0].Id -ceq $nic.InterfaceGuid.ToString('D') -and $steps[1].Id -ceq $steps[0].Id -and
        $steps[0].Fields.Dns4 -ceq '192.0.2.53' -and $steps[1].Fields.R00 -ceq '198.51.100.0/24|192.0.2.1|persistent|9') 'only expected synthetic steps'
    $fixture.Dhcp4='Enabled';$fixture.Dhcp6='Enabled'
    $work=@{Kind='Bundle';Mode='Preview';Steps=$steps;Fields=@{};Seconds=60;Label=$bundle.Label}
    $work.Stamp=(Get-BundlePreview $work).Stamp
    Confirm-Fixture ($work.Stamp -cmatch '^[A-F0-9]{64}$' -and !$fixture.Calls.Count) 'preview from migrated content is nonmutating'
    $result=Invoke-BundleTransaction $work
    Confirm-Fixture ($result.Status -ceq '已核实' -and $fixture.Dns.Dns4 -ceq '192.0.2.53' -and
        $fixture.Route.ActiveStore.Count -eq 1 -and $fixture.Route.PersistentStore.Count -eq 1) 'simulated DNS and route committed'
    $records=Get-RecordPage @{Fields=@{Page='0'}}
    $firstStep=@($records.Items|Where-Object {$_.Values.Group -and $_.Values.GroupCount -eq '2'})[0]
    Confirm-Fixture ($firstStep.Token -and !$result.MissingReceipt) 'real backup and receipt files preserved'
    Call-Storage Save @($cache,$cacheKey,'sample')
    Confirm-Fixture ((Call-Storage ClearCache @()) -eq 1) 'cache cleared between simulated apply and undo'
    $undo=@{Kind='GroupUndo';Mode='Preview';Token=$firstStep.Token}
    $undo.Stamp=(Get-BundlePreview $undo).Stamp
    $ack=Invoke-BundleTransaction $undo
    Confirm-Fixture ($ack.Status -ceq '已核实' -and !$ack.MissingReceipt -and $fixture.Dns.Dns4 -ceq 'auto' -and
        !$fixture.Route.ActiveStore.Count -and !$fixture.Route.PersistentStore.Count -and
        (Get-FileHash -LiteralPath $legacyPath).Hash -ceq $originalHash) 'whole group restored after cache clear, 3.0 original unchanged'
    'Recovered migrated steps after two cache clears, using simulated network providers and actual encrypted files.'
}
Write-Output "Migration checks: $count. 3.0 at 261, legacy formats, reindex, uncertain results, retries, unsupported version, preferences and cache."
