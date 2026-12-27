#requires -Version 5.1
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$directory=Join-Path (Join-Path $root 'test-results\运行明细\进程通信') ('echo-only-'+[guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $directory){throw 'Test directory already exists.'}
[void][IO.Directory]::CreateDirectory($directory)
$exe=Join-Path $directory 'EchoTests.exe'
$sources=@('NetworkModel.cs','NetworkBackend.cs','NativeInventory.cs','NativeBindings.cs','系统重置页.cs','tests\TransportChecks.cs') | ForEach-Object { if($_ -like 'tests\*'){Join-Path $root $_}else{Join-Path (Join-Path $root 'src') $_} }
$fixtures=@(('/resource:'+(Join-Path $PSScriptRoot 'EchoAdapter.ps1')+',Adapter.ps1'),('/resource:'+(Join-Path $PSScriptRoot 'EchoReset.ps1')+',Reset.bat'))
& $compiler @fixtures /nologo /target:exe /langversion:5 /codepage:65001 /utf8output /reference:System.Web.Extensions.dll /reference:System.Management.dll ('/out:'+$exe) @sources
if($LASTEXITCODE -ne 0){throw 'Echo fixture compilation failed.'}
& $exe
if($LASTEXITCODE -ne 0){throw 'Transport checks failed.'}
