#requires -Version 5.1
# Separate CLR per sample, identical input state and fresh application-relative paths.
[CmdletBinding()]param(
    [ValidateSet('Immediate','Idle','Resources')][string]$Scenario='Immediate',
    [ValidateRange(1,30)][int]$Rounds=1,
    [ValidateSet('Original','Prior','Balanced','Fast','Eco')][string[]]$Modes=@('Balanced','Fast','Eco'),
    [string]$ArchiveV3,[string]$ApplicationV4,
    [ValidatePattern('^[A-Za-z0-9-]+$')][string]$Label='pilot'
)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$app=Join-Path $dev 'build\HeiWANGGUAN.exe'
if(!$Modes.Count -or @($Modes|Sort-Object -Unique).Count -ne $Modes.Count){throw 'Each mode can run only once per round.'}
if('Original' -in $Modes -and (!$ArchiveV3 -or (Get-FileHash -LiteralPath $ArchiveV3).Hash -cne '1F3C87ADAA4E9BEE5E01D76D298B40E3834330F249B1B350CD86FC089B5E9C14')){throw 'Supply the archived 3.0 reference package.'}
if('Prior' -in $Modes -and (!$ApplicationV4 -or (Get-FileHash -LiteralPath $ApplicationV4).Hash -cne 'A68D66D65AA90F7EA628586C52D65B5236414D491ACBA50484AE55A046BF4A02')){throw 'Supply the 4.0 reference application.'}
$root=Join-Path $dev ('test-results\app-bench-'+[guid]::NewGuid().ToString('N').Substring(0,8))
[void][IO.Directory]::CreateDirectory($root)
$csv=Join-Path $dev "test-results\timing-$Scenario-$Label.csv"
if(Test-Path -LiteralPath $csv){throw 'Choose a fresh sample label. Do not overwrite measurements.'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$before=Join-Path $root 'Original';$prior=Join-Path $root 'Prior';$after=Join-Path $root 'App'
if('Original' -in $Modes){
    [IO.Compression.ZipFile]::ExtractToDirectory($ArchiveV3,$before)
    if((Get-FileHash -LiteralPath (Join-Path $before 'Windows网络工具.exe')).Hash -cne '54FBD5590945F86B7998F9D30202937739105C0CAB164C851FDF7F5928B0078C'){throw 'Unrecognized baseline exe'}
}
if('Prior' -in $Modes){
    [void][IO.Directory]::CreateDirectory($prior)
    [IO.File]::Copy($ApplicationV4,(Join-Path $prior 'Windows网络工具.exe'))
    if((Get-FileHash -LiteralPath (Join-Path $prior 'Windows网络工具.exe')).Hash -cne 'A68D66D65AA90F7EA628586C52D65B5236414D491ACBA50484AE55A046BF4A02'){throw 'Reference file changed'}
}
[void][IO.Directory]::CreateDirectory($after)
Copy-Item -LiteralPath $app -Destination $after
$candidate=(Get-FileHash -LiteralPath (Join-Path $after 'HeiWANGGUAN.exe')).Hash
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf=Join-Path $fx 'WPF'
$exe=Join-Path $root 'AppTiming.exe'
$refs=@('/reference:System.Core.dll','/reference:System.Xaml.dll',
    ('/reference:'+(Join-Path $wpf 'WindowsBase.dll')),('/reference:'+(Join-Path $wpf 'PresentationCore.dll')),('/reference:'+(Join-Path $wpf 'PresentationFramework.dll')))
& (Join-Path $fx 'csc.exe') /nologo /target:exe /platform:x64 /langversion:5 /codepage:65001 /utf8output @refs ('/out:'+$exe) (Join-Path $PSScriptRoot 'AppTiming.cs')
if($LASTEXITCODE){throw 'Failed to compile benchmark'}
$sample=[guid]::NewGuid().ToString('N')
$seen=$null;$first=$null
for($i=0;$i -lt $Rounds;$i++){
    $jobs=@()
    for($j=0;$j -lt $Modes.Count;$j++){
        $mode=$Modes[(($i+$j)%$Modes.Count)]
        $out=Join-Path $root "$mode-$i.txt"
        $file=if($mode -ceq 'Original'){Join-Path $before 'Windows网络工具.exe'}
            elseif($mode -ceq 'Prior'){Join-Path $prior 'Windows网络工具.exe'}
            else{Join-Path $after 'HeiWANGGUAN.exe'}
        $proc=Start-Process -FilePath $exe -ArgumentList @('"'+$file+'"',$mode,$sample,$Scenario) -WindowStyle Hidden -RedirectStandardOutput $out -RedirectStandardError ($out+'.err') -PassThru
        [void]$proc.Handle
        $jobs+=@{Mode=$mode;File=$out;Process=$proc;Position=$j+1}
        if($Scenario -ne 'Immediate'){
            if($j -lt $Modes.Count-1){Start-Sleep -Seconds 5}
        }else{$proc.WaitForExit()}
    }
    foreach($job in $jobs){
        $proc=$job.Process
        $proc.WaitForExit()
        $line=Get-Content -LiteralPath $job.File -Raw -Encoding utf8
        if($proc.ExitCode -ne 0 -or !$line -or $line -match '^FAIL'){throw "Failure $i $($job.Mode) exit=$($proc.ExitCode) · $line"}
        $fields=[ordered]@{Batch=[int][math]::Floor($i/10)+1;Round=$i+1;Order=$job.Position;Mode=$job.Mode;Scenario=$Scenario;Candidate=$candidate}
        foreach($entry in $line.Trim().Split(',')){
            $pair=$entry.Split('=')
            if($pair.Count -ne 2){throw 'Unexpected output'}
            $fields[$pair[0]]=$pair[1]
        }
        if($null -eq $seen){$seen=$fields.Device;$first=$fields['Values']}
        if(!$first -or !$seen -or $seen -cne $fields.Device -or $first -cne $fields['Values']){throw "Device or values changed in round $i"}
        [pscustomobject]$fields|Export-Csv -LiteralPath $csv -NoTypeInformation -Encoding UTF8 -Append
        "$($i+1) $($job.Mode) · ready $($fields.ReadyMs) ms · first $($fields.TotalMs) ms · after idle $($fields.AfterIdleTotalMs) ms · idle worker $($fields.IdleWorkerMiB) MiB"
        $proc.Dispose()
    }
}
"Complete · $Scenario · $($Modes.Count*$Rounds) checked · timing-$Scenario-$Label.csv"
