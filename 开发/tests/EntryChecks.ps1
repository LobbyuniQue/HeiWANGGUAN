#requires -Version 5.1
# Never install, launch, change settings or open real user records. All hosts have their own CLR.
[CmdletBinding()]param([Parameter(Mandatory)][string]$ArchiveV3)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$wnt=& (Join-Path $dev 'Product.ps1')
$pkg=Join-Path (Split-Path -Parent $dev) '发布包'
$bundle=$wnt.BundlePath
$root=Join-Path $dev ('test-results\entry-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$portable=Join-Path $root '免安装'
$cabinet=Join-Path $root 'program files\HeiWANGGUAN'
$moved=Join-Path $root '移动后 目录'
$stage=Join-Path $root 'msi'
$old=Join-Path $root '旧版数据'
$length=261-37-('\logs\network-groups\20000101-000000-aaaaaaaa').Length
if($length-$old.Length -le 2){throw 'Use a shorter test checkout'}
$old=Join-Path $old ('x'*($length-$old.Length-1))
foreach($folder in $old,$portable,$cabinet,$moved,$stage){[void][IO.Directory]::CreateDirectory($folder)}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$base=$ArchiveV3
if((Get-FileHash -LiteralPath $base).Hash -cne '1F3C87ADAA4E9BEE5E01D76D298B40E3834330F249B1B350CD86FC089B5E9C14'){throw 'Wrong 3.0 archive'}
[IO.Compression.ZipFile]::ExtractToDirectory($base,$old)
$name='HeiWANGGUAN.exe'
$oldHash='54FBD5590945F86B7998F9D30202937739105C0CAB164C851FDF7F5928B0078C'
$appHash=(Get-FileHash -LiteralPath (Join-Path $dev "build\$name")).Hash
$extract=Start-Process -FilePath $bundle -ArgumentList ('/extract "'+$portable+'"') -WindowStyle Hidden -Wait -PassThru
if($extract.ExitCode -ne 0){throw 'Application extraction failed'}
# Obtain the MSI's actual single cabinet entry. There is no install call or machine registration.
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($bundle))
$reader=$asm.GetType('PackageContent',$true).GetMethod('Expand',[Reflection.BindingFlags]'NonPublic,Static')
[void]$reader.Invoke($null,@($stage.ToString()))
[IO.File]::Copy((Join-Path $stage 'ToolFile'),(Join-Path $cabinet $name))
if((Get-FileHash -LiteralPath (Join-Path $cabinet $name)).Hash -cne $appHash -or (Get-FileHash -LiteralPath (Join-Path $portable $name)).Hash -cne $appHash){throw 'Payloads differ'}
$hostExe=Join-Path $root 'EntryProbe.exe'
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /platform:x64 /target:exe /langversion:5 /codepage:65001 /utf8output /reference:System.Core.dll /reference:System.Web.Extensions.dll ('/out:'+$hostExe) (Join-Path $PSScriptRoot 'EntryProbe.cs')
if($LASTEXITCODE){throw 'Entry probe compilation failed'}
foreach($phase in 'old','portable','cabinet','moved'){
    $target=switch($phase){old{$old} portable{$portable} cabinet{$cabinet} moved{$moved}}
    if($phase -eq 'moved'){[IO.File]::Copy((Join-Path $portable $name),(Join-Path $moved $name))}
    $digest=if($phase -eq 'old'){$oldHash}else{$appHash}
    $binary=if($phase -eq 'old'){'Windows网络工具.exe'}else{$name}
    & $hostExe $root (Join-Path $target $binary) $digest $phase
    if($LASTEXITCODE){throw "Entry continuity failed at $phase"}
}
"Same payload and private record store verified across four independent hosts. No installation performed."
