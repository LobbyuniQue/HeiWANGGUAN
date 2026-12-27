#requires -Version 5.1
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$wnt=& (Join-Path $dev 'Product.ps1')
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $framework 'csc.exe'
$test=Join-Path $dev ('test-results\setup\'+[guid]::NewGuid().ToString('N').Substring(0,10))
$dest=Join-Path $test '中文 解压'
[void][IO.Directory]::CreateDirectory($dest)
$refs=@('/reference:System.Xaml.dll',('/reference:'+(Join-Path $framework 'WPF\WindowsBase.dll')),('/reference:'+(Join-Path $framework 'WPF\PresentationCore.dll')),('/reference:'+(Join-Path $framework 'WPF\PresentationFramework.dll')))
$exe=Join-Path $test 'SetupProbe.exe'
& $csc /nologo /platform:x64 /langversion:5 /codepage:65001 /utf8output @refs ('/win32manifest:'+(Join-Path $dev 'src\网络工具.manifest')) ('/out:'+$exe) (Join-Path $PSScriptRoot 'SetupProbe.cs')
if($LASTEXITCODE){throw 'Setup probe compilation failed.'}
& $exe $wnt.BundlePath (Join-Path $dev 'build\HeiWANGGUAN.exe') $dest
if($LASTEXITCODE){throw 'Extraction or setup preview failed.'}
Write-Output ("Only synthetic test files in setup run "+(Split-Path -Leaf $test))
