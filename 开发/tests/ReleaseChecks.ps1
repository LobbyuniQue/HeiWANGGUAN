#requires -Version 5.1
# Check the standalone package. -Window loads the production form off-screen for read-only tests.
[CmdletBinding()]
param([switch]$Candidate,[switch]$Inventory,[switch]$Launch,[switch]$Window,[switch]$CenterTiming,[switch]$Snapshots)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$wnt=& (Join-Path $dev 'Product.ps1')
$project=Split-Path -Parent $dev
$version=$wnt.Version
$product=$version
$package=$wnt.BundlePath
$expected=@('HeiWANGGUAN.exe')
$destination=Join-Path (Join-Path $dev 'test-results\运行明细\打包核对') ('release-'+[guid]::NewGuid().ToString('N'))
$destination=Join-Path $destination '中文 解压核对'
[void][IO.Directory]::CreateDirectory($destination)
if($Candidate){
    Copy-Item -LiteralPath (Join-Path $dev 'build\HeiWANGGUAN.exe') -Destination $destination
}else{
    $process=Start-Process -FilePath $package -ArgumentList ('/extract "'+$destination+'"') -Wait -PassThru -WindowStyle Hidden
    if($process.ExitCode -ne 0){throw "Extraction failed: $($process.ExitCode)"}
    if((Get-FileHash -LiteralPath (Join-Path $destination $expected[0])).Hash -cne (Get-FileHash -LiteralPath (Join-Path $dev 'build\HeiWANGGUAN.exe')).Hash){throw 'Installed file differs from build.'}
}
$program=Join-Path $destination $expected[0]
$bytes=[IO.File]::ReadAllBytes($program)
$app=[Reflection.Assembly]::Load($bytes)
if ($app.GetName().Version.ToString() -cne ($version+'.0') -or (Get-Item -LiteralPath $program).VersionInfo.FileVersion -cne $wnt.FileVersion -or
    (Get-Item -LiteralPath $program).VersionInfo.ProductVersion -cne $product) { throw 'Wrong executable version.' }
& (Join-Path $dev 'ReleasePolicy.ps1') $app $wnt
$manifest=[Text.Encoding]::ASCII.GetString($bytes)
if (!$manifest.Contains('level="asInvoker"') -or $manifest.Contains('level="requireAdministrator"') -or !$manifest.Contains('PerMonitorV2') -or !$app.GetType('AdminDraft')) { throw 'Missing on-demand UAC or DPI manifest.' }
$pair=$app.GetType('ReleaseContent',$true)
foreach ($entry in @{'Adapter'='网卡操作.ps1'; 'Batch'='重置Windows网络.bat'; 'Center'='开发\src\NetworkCenter.ps1'}.GetEnumerator()) {
    $compiled=$pair.GetField($entry.Key,[Reflection.BindingFlags]'Static,NonPublic').GetRawConstantValue()
    $resourceName=if ($entry.Key -eq 'Adapter') { 'Adapter.ps1' } elseif ($entry.Key -eq 'Center') { 'NetworkCenter.ps1' } else { 'Reset.bat' }
    $resource=$app.GetManifestResourceStream($resourceName)
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $digest=[BitConverter]::ToString($sha.ComputeHash($resource)).Replace('-','') }
    finally { $resource.Dispose(); $sha.Dispose() }
    if ($digest -cne $compiled -or $compiled -cne (Get-FileHash -LiteralPath (Join-Path $project $entry.Value) -Algorithm SHA256).Hash) {
        throw "Embedded resource, compiled digest and source must agree: $($entry.Value)"
    }
}
# Resolve the same resource names as WPF and rebuild the layouts from source in a fresh folder.
$layouts=& (Join-Path $dev 'Views.ps1')
$packed=$app.GetManifestResourceStream($app.GetName().Name+'.g.resources')
if(!$packed){throw 'Missing WPF resources.'}
$reader=[Resources.ResourceReader]::new($packed)
try{
    $streams=@{}
    $cursor=$reader.GetEnumerator()
    while($cursor.MoveNext()){$streams[$cursor.Key]=$cursor.Value}
    foreach($name in 'NetworkWindow','CenterWindow','AppHan'){
        if($name -eq 'AppHan'){
            $key='fonts/han.ttf'
            $reference=Join-Path $dev 'fonts\AppHan.ttf'
        }else{
            $key=$name.ToLowerInvariant()+'.baml'
            $reference=Join-Path $layouts ($name+'.baml')
        }
        $resource=$streams[$key]
        if(!$resource -or !$resource.CanRead){throw "Missing resource $key"}
        $sha=[Security.Cryptography.SHA256]::Create()
        try{$digest=[BitConverter]::ToString($sha.ComputeHash($resource)).Replace('-','')}
        finally{$sha.Dispose()}
        if($digest -cne (Get-FileHash -LiteralPath $reference).Hash){throw "Stale WPF resource $key"}
    }
}finally{$reader.Dispose();$packed.Dispose()}
$files=@{'Guide.md'='使用说明.md';'LICENSE'='LICENSE';'OFL.txt'='开发\fonts\OFL.txt'}
foreach($key in $files.Keys){
    $stream=$app.GetManifestResourceStream($key)
    if(!$stream){throw "Missing resource $key"}
    $sha=[Security.Cryptography.SHA256]::Create()
    try{$digest=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}
    finally{$stream.Dispose();$sha.Dispose()}
    if($digest -cne (Get-FileHash -LiteralPath (Join-Path $project $files[$key])).Hash){throw "Stale resource $key"}
}
$source=$app.GetType('ProductInfo',$true).GetField('Source',[Reflection.BindingFlags]'Static,NonPublic').GetRawConstantValue()
$tag=$app.GetType('ReleaseIdentity',$true).GetField('SourceTag',[Reflection.BindingFlags]'Static,Public').GetRawConstantValue()
if($tag -cne $wnt.SourceTag -or $source -cne ('https://github.com/LobbyuniQue/HeiWANGGUAN/tree/'+$tag)){
    throw 'Source address does not match this build.'
}
$strict=[Text.UTF8Encoding]::new($false,$true)
foreach ($name in '网卡操作.ps1','开发\src\NetworkCenter.ps1','重置Windows网络.bat','使用说明.md') {
    $raw=$strict.GetString([IO.File]::ReadAllBytes((Join-Path $project $name)))
    if ($name.EndsWith('.bat') -and (!$raw.StartsWith('@echo off') -or $raw -match '(?<!\r)\n')) { throw 'Batch must be CRLF without BOM.' }
    if ($name.EndsWith('.ps1') -and $raw[0] -ne [char]0xfeff) { throw 'Windows PowerShell script must retain UTF-8 BOM.' }
    if ($name.EndsWith('.md') -and !$raw.Contains('网管 · HeiWANGGUAN '+$product)) { throw 'Wrong guide version.' }
}
function Read-Release([ValidateSet('/last','/lastdeep','/lastadapters','/history','/check','/inventory','/options')][string]$Mode,[guid]$AdapterId=[guid]::Empty) {
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.WorkingDirectory=$destination
    $info.FileName=$program
    if(($AdapterId -ne [guid]::Empty) -ne ($Mode -eq '/options')){throw 'Expected an adapter id only for the options query.'}
    $info.Arguments=if($Mode -eq '/options'){$Mode+' '+$AdapterId.ToString('D')}else{$Mode}
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.StandardOutputEncoding=[Text.Encoding]::UTF8
    $info.StandardErrorEncoding=[Text.Encoding]::UTF8
    $proc=[Diagnostics.Process]::Start($info)
    try {
        $proc.StandardInput.Close()
        $o=$proc.StandardOutput.ReadToEndAsync()
        $e=$proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(120000)) { try { $proc.Kill() } catch {}; throw "Read-only mode $Mode timed out" }
        if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($o,$e),10000)) { throw "Read-only streams timed out in $Mode" }
        if($proc.ExitCode -ne 0 -or $e.Result.Length -gt 0) { throw "Read-only mode $Mode failed, code $($proc.ExitCode)." }
        if($o.Result.Contains([char]0xfffd)) { throw "Invalid UTF-8 in $Mode output." }
        return $o.Result
    } finally { $proc.Dispose() }
}
if ($Launch) {
    # Only the separate reflection host below asserts an empty store. A real launch may have history.
    $dataDir=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'HWG'
    $wasEmpty=!(Test-Path -LiteralPath $dataDir)
    if($wasEmpty){
    if (!(Read-Release '/last').Contains('尚无重置记录')) { throw 'Unexpected history.' }
    if (!(Read-Release '/lastdeep').Contains('尚无深度重置记录')) { throw 'Unexpected deep history.' }
    if (!(Read-Release '/lastadapters').Contains('尚无网卡重装记录')) { throw 'Unexpected reinstall history.' }
    if (!(Read-Release '/history').Contains('尚无重置记录')) { throw 'Unexpected record list.' }
    }else{
        foreach($mode in '/last','/lastdeep','/lastadapters','/history'){
            if([string]::IsNullOrWhiteSpace((Read-Release $mode))){throw "Empty CLI result: $mode"}
        }
    }
    $state=Read-Release '/check'
    if ($state -notmatch '"Mode"\s*:\s*"CHECK_ONLY"' -or $state -notmatch '"ChangesApplied"\s*:\s*false') {
        throw 'Proxy check was not read-only.'
    }
    if ($Inventory) {
        $data=Read-Release '/inventory'
        $items=@(($data|ConvertFrom-Json -ErrorAction Stop))
        if (!$items.Count -or $items[0].PSObject.Properties.Name -notcontains 'Guid') { throw 'No interface result available.' }
        $card=$items | Where-Object {$_.HasIPv4 -eq $true -and $_.Status -eq 'Up'} | Select-Object -First 1
        if($card){
            $opt=Read-Release '/options' ([guid]$card.Guid)
            foreach($key in 'Dns4','Dns6','Mtu4','Mtu6','Metric6','Forward6'){
                if(!$opt.Contains('"'+$key+'"')){throw "CLI missing $key"}
            }
            Write-Output 'Real /options CLI returned all six fields.'
        }else{Write-Output 'SKIP /options: no active IPv4 device.'}
        Write-Output 'Read-only network inventory succeeded. Identifiers and addresses withheld.'
    }
}
if($Launch -and $wasEmpty -and (Test-Path -LiteralPath $dataDir)){throw 'CLI created user data.'}
if (@(Get-ChildItem -Force -LiteralPath $destination).Count -ne $expected.Count) { throw 'Query created extra files.' }
# Windows PowerShell and pwsh both verify the actual .NET Framework assembly through this small read-only host.
$probe=Join-Path (Split-Path -Parent $destination) ('probe-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($probe)

$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$hostExe=Join-Path $probe 'ReleaseProbe.exe'
& $csc /nologo /target:exe /platform:x64 /langversion:5 /codepage:65001 /utf8output /reference:System.Core.dll /reference:System.Web.Extensions.dll ('/out:'+$hostExe) (Join-Path $PSScriptRoot 'ReleaseProbe.cs')
if ($LASTEXITCODE) { throw 'Read-only release host compile failed.' }
if ($Inventory) { & $hostExe $destination inventory } else { & $hostExe $destination }
if ($LASTEXITCODE) { throw 'Read-only production backend checks failed.' }
if ($Window) {
    $wpf=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'
    $hostWindow=Join-Path $probe 'ReleaseWindow.exe'
    $refs=@('/reference:System.Core.dll','/reference:System.Xaml.dll',
        ('/reference:'+(Join-Path $wpf 'WindowsBase.dll')),('/reference:'+(Join-Path $wpf 'PresentationCore.dll')),('/reference:'+(Join-Path $wpf 'PresentationFramework.dll')))
    & $csc /nologo /target:exe /platform:x64 /langversion:5 /codepage:65001 /utf8output @refs ('/out:'+$hostWindow) (Join-Path $PSScriptRoot 'ReleaseWindow.cs')
    if ($LASTEXITCODE) { throw 'Window fixture compile failed.' }
    & $hostWindow $destination
    if ($LASTEXITCODE) { throw 'Production read-only window test failed.' }
    & $hostWindow $destination eco
    if ($LASTEXITCODE) { throw 'Eco startup and workbench regression.' }
}
if ($CenterTiming) {
    & $hostExe $destination center-timing | Tee-Object -FilePath (Join-Path $dev 'test-results\应用预览-首次读取对比.txt')
    if ($LASTEXITCODE) {throw 'Center read timings failed.'}
}
if($Snapshots){
    $test=Join-Path (Split-Path -Parent $destination) '本机加密快照 只读验证'
    [void][IO.Directory]::CreateDirectory($test)
    [IO.File]::Copy($program,(Join-Path $test $expected[0]))
    & $hostExe $test snapshots
    if($LASTEXITCODE){ throw 'Isolated initial snapshot verification failed.' }
}
$legacy=Join-Path (Split-Path -Parent $destination) '旧记录 回放'
[void][IO.Directory]::CreateDirectory($legacy)
[IO.File]::Copy($program,(Join-Path $legacy $expected[0]))
& $hostExe $legacy legacy | ForEach-Object { if($_ -and $_.Contains($legacy)){'[Synthetic record path withheld]'}else{$_} }
if ($LASTEXITCODE) { throw 'Standalone legacy history checks failed.' }
$profiles=Join-Path (Split-Path -Parent $destination) '方案读写 仅示例数据'
[void][IO.Directory]::CreateDirectory($profiles)
[IO.File]::Copy($program,(Join-Path $profiles $expected[0]))
& $hostExe $profiles profiles
if ($LASTEXITCODE) { throw 'Standalone local profile checks failed.' }
Write-Output "Release $product verified. One EXE, production backend, manifest, compiled WPF resources and font, UTF-8, all three embedded SHA-256 digests, history and proxy."
if ($Launch) { Write-Output 'Launched packaged EXE with read-only arguments. No extra deployment files.' }
Write-Output ('EXE SHA-256 '+(Get-FileHash -LiteralPath $program -Algorithm SHA256).Hash)
if(!$Candidate){Write-Output ('Offline package SHA-256 '+(Get-FileHash -LiteralPath $package).Hash)}
