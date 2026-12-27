#requires -Version 5.1
[CmdletBinding()]
param([switch]$Compare,[string]$ComparisonArchive)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$build=Join-Path $dev ('test-results\运行明细\原生读取\'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($build)
$exe=Join-Path $build 'NativeChecks.exe'
& $compiler /nologo /target:exe /debug /platform:x64 /langversion:5 /codepage:65001 /utf8output /reference:System.Management.dll /reference:System.Web.Extensions.dll ('/out:'+$exe) (Join-Path $dev 'src\NetworkModel.cs') (Join-Path $dev 'src\NativeInventory.cs') (Join-Path $dev 'src\NativeBindings.cs') (Join-Path $PSScriptRoot 'NativeChecks.cs')
if ($LASTEXITCODE) { throw 'Native check compilation failed.' }
if ($Compare) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=$ComparisonArchive
    if ((Get-FileHash -LiteralPath $zip).Hash -cne '010602EB7B7CAAE2976F14C9E26CC9B7B7517C13814CD24ABFD9D2834FD9C68F') { throw 'Wrong baseline release.' }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$build)
    & $exe (Join-Path $build 'Windows网络工具.exe')
} else { & $exe }
if ($LASTEXITCODE) { throw 'Native checks failed.' }
