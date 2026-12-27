#requires -Version 5.1
[CmdletBinding()]
param([switch]$Baseline,[string]$ArchiveV3)
# Only synthetic encrypted files in a dedicated directory. No adapter is read or modified.
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$project=Split-Path -Parent $dev
$area=Join-Path $dev ('test-results\paths\'+[guid]::NewGuid().ToString('N').Substring(0,10))
[void][IO.Directory]::CreateDirectory($area)
if($Baseline) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($ArchiveV3)
    try{
        $buffer=[IO.MemoryStream]::new()
        $zip.GetEntry('Windows网络工具.exe').Open().CopyTo($buffer)
        $bytes=$buffer.ToArray()
        $sha=[Security.Cryptography.SHA256]::Create()
        if([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -cne '54FBD5590945F86B7998F9D30202937739105C0CAB164C851FDF7F5928B0078C'){throw 'Baseline mismatch'}
        $asm=[Reflection.Assembly]::Load($bytes)
        $ps=[IO.StreamReader]::new($asm.GetManifestResourceStream('NetworkCenter.ps1'))
        . ([ScriptBlock]::Create($ps.ReadToEnd()))
        $ps.Dispose()
    }finally{$zip.Dispose()}
}else{
    . (Join-Path $project '网卡操作.ps1') -Action Library
    . (Join-Path $dev 'src\NetworkCenter.ps1')
}
$failedLegacy=0
foreach($length in 200,257,259,260,261,272) {
    $seed=Join-Path $area ('中文 空格'+$length)
    $n=$length-37-$seed.Length-1
    if($n -lt 1){throw 'Fixture path is already too long.'}
    $dir=Join-Path $seed ('x'*$n)
    [void][IO.Directory]::CreateDirectory($dir)
    $path=Join-Path $dir 'group.dat'
    Protect-CenterRecord $path @{Label='实验室有线';Version=2}
    $old=(Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
    $status='updated'
    try{Update-CenterFile $path @{Label='新方案';Version=2}}
    catch{
        if(!$Baseline){throw}
        if((Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ne $old){throw 'Broken original'}
        if($length -eq 261){$failedLegacy++}
        $status='original intact / '+$_.Exception.GetBaseException().GetType().Name
    }
    $loaded=Unprotect-CenterRecord $path
    $expected=if($status -eq 'updated'){'新方案'}else{'实验室有线'}
    if($loaded.Label -cne $expected){throw 'Record differs after reopen'}
    Write-Output "Legacy temp=$length backup=$($length+4) data=$($path.Length) $status"
}
if($Baseline){Write-Output "Reproduced 261 failure: $failedLegacy";return}

# Faults injected only into in-memory copies of the production functions. No volume is filled.
# Guard each injection point so a refactor cannot silently turn a negative test into a success.
function Get-InjectedFunction([string]$Name,[string]$At,[string]$Instead) {
    $code=(Get-Item -LiteralPath ('Function:\'+$Name)).Definition
    if([regex]::Matches($code,[regex]::Escape($At)).Count -ne 1){throw "Missing single injection point in $Name"}
    [scriptblock]::Create($code.Replace($At,$Instead))
}
$area=Join-Path $area 'interrupted'
[void][IO.Directory]::CreateDirectory($area)
$file=Join-Path $area 'group.dat'
Protect-CenterRecord $file @{Label='original';Version=2}
$base=(Get-FileHash -LiteralPath $file).Hash
$write=@{Label='replacement';Version=2}
# Exercise a real sharing violation, independently of the synthetic faults below.
$lock=[IO.File]::Open($file,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try{
    $blocked=$false
    try{Update-CenterFile $file $write}
    catch{if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw};$blocked=$true}
}finally{$lock.Dispose()}
if(!$blocked -or (Get-FileHash -LiteralPath $file).Hash -cne $base -or
    (Unprotect-CenterRecord $file).Label -cne 'original' -or [IO.Directory]::GetFiles($area).Count -ne 1){
    throw 'A locked record was replaced or a transient file survived.'
}
'Sharing violation: original verified, no pending file'
$commit='[IO.File]::Replace($temp,$file.FullName,$backup)'
foreach($fault in 'deny','full','stopped','unverified'){
    $caught=$false
    try{
        & {
            if($fault -eq 'deny'){
                $scriptForTest=Get-InjectedFunction 'Update-CenterFile' 'Protect-CenterRecord $temp $Record -EntropyName $file.Name' 'throw [UnauthorizedAccessException]::new("injected deny")'
                & $scriptForTest $file $write
            }elseif($fault -eq 'stopped'){
                $scriptForTest=Get-InjectedFunction 'Update-CenterFile' $commit 'throw [IO.IOException]::new("injected stopped")'
                & $scriptForTest $file $write
            }else{
                if($fault -eq 'full'){
                    $stub=Get-InjectedFunction 'Protect-CenterRecord' '$stream.Write($cipher,0,$cipher.Length)' '$stream.Write($cipher,0,3);throw [IO.IOException]::new("injected full")'
                }else{
                    $stub=Get-InjectedFunction 'Protect-CenterRecord' 'if ((Unprotect-CenterRecord $Path -Raw -EntropyName $EntropyName) -cne $text)' 'if ($true)'
                }
                function Protect-CenterRecord($Path,$Data,$EntropyName) { & $stub $Path $Data -EntropyName $EntropyName }
                Update-CenterFile $file $write
            }
        }
    }catch{
        $caught=$_.Exception.Message -like "*injected $fault*" -or ($fault -eq 'unverified' -and $_.Exception.Message -like '*无法核实*')
        if(!$caught){throw}
    }
    if(!$caught -or (Get-FileHash -LiteralPath $file).Hash -cne $base -or (Unprotect-CenterRecord $file).Label -cne 'original' -or
        [IO.Directory]::GetFiles($area).Count -ne 1){throw "Unsafe pre-commit failure: $fault"}
    "Injected $fault before commit: original verified"
}
$failVerify=Get-InjectedFunction 'Update-CenterFile' 'Confirm-CenterReplacement $file.FullName $digest' 'throw [IO.IOException]::new("injected final verify")'
$info=Join-Path $area 'verify'
[void][IO.Directory]::CreateDirectory($info)
$sample=Join-Path $info 'group.dat'
Protect-CenterRecord $sample @{Label='before-replace'}
$initial=(Get-FileHash -LiteralPath $sample).Hash
$reported=$false
try{& $failVerify $sample $write}catch{$reported=$_.Exception.Message -like '*未能确认保存结果*'}
$backupFiles=[IO.Directory]::GetFiles($info,'*.b')
if(!$reported -or $backupFiles.Count -ne 1 -or (Get-FileHash -LiteralPath $backupFiles[0]).Hash -ne $initial -or
    (Unprotect-CenterRecord $sample).Label -cne 'replacement'){throw 'Uncertain replacement was acknowledged or lost the prior ciphertext'}
'Injected final verification failure: no success acknowledgement, prior ciphertext retained'
$failCleanup=Get-InjectedFunction 'Update-CenterFile' '[IO.File]::Delete($backup)' 'throw [IO.IOException]::new("injected cleanup")'
& $failCleanup $file $write
$other=[IO.Directory]::GetFiles($area,'*.b')
if((Unprotect-CenterRecord $file).Label -cne 'replacement' -or $other.Count -ne 1 -or
   (Get-FileHash -LiteralPath $other[0]).Hash -cne $base){throw 'Wrong active record on failed backup cleanup'}
Update-CenterFile $file @{Label='reopened'}
if((Unprotect-CenterRecord $file).Label -cne 'reopened'){throw 'Interrupted cleanup blocked next save'}
"Injected post-commit cleanup failure: verified old backup and new record"
