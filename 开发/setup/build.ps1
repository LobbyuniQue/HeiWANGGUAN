#requires -Version 5.1
[CmdletBinding()]
param([switch]$DatabaseOnly)
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$build=Join-Path $dev 'build'
$work=Join-Path $build 'setup'
$src=Join-Path $dev 'src'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf=Join-Path (Split-Path -Parent $compiler) 'WPF'
[void][IO.Directory]::CreateDirectory($work)
$identity=Join-Path $work 'Version.g.cs'
$wnt=& (Join-Path $dev 'Product.ps1') -Emit $identity
$inputApp=Join-Path $build 'HeiWANGGUAN.exe'
$assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($inputApp))
& (Join-Path $dev 'ReleasePolicy.ps1') $assembly $wnt
if((Get-Item -LiteralPath $inputApp).VersionInfo.ProductVersion -cne $wnt.Version){throw 'Unexpected application version.'}
$file=Join-Path $work 'ToolFile'
$cab=Join-Path $work 'wnt.cab'
$db=Join-Path $work 'Application.msi'
$package=Join-Path $work 'PackageBuilder.exe'
$code=$wnt.ProductCode
$upgrade=$wnt.UpgradeCode
$version=$wnt.Version
Copy-Item -LiteralPath $inputApp -Destination $file
& $compiler /nologo /target:exe /langversion:5 /platform:x64 /codepage:65001 /utf8output ('/out:'+$package) (Join-Path $PSScriptRoot 'Package.cs') (Join-Path $PSScriptRoot 'LegacyInstall.cs')
if($LASTEXITCODE){throw 'Unable to compile package builder.'}
Push-Location -LiteralPath $work
try{
    & (Join-Path $env:WINDIR 'System32\makecab.exe') /D CompressionType=MSZIP ToolFile wnt.cab | Out-Null
    if($LASTEXITCODE){throw 'Cabinet creation failed.'}
}finally{Pop-Location}
& $package $file $cab $code $version $upgrade
if($LASTEXITCODE){throw 'MSI authoring failed.'}
if($DatabaseOnly){return}
$payloadSource=Join-Path $work 'Payload.g.cs'
$packageHash=(Get-FileHash -Algorithm SHA256 -LiteralPath $db).Hash
$appHash=(Get-FileHash -Algorithm SHA256 -LiteralPath $inputApp).Hash
$info='internal static class Payload {internal const string ApplicationHash="'+$appHash+'", PackageHash="'+$packageHash+'", Product="'+$code+'";}'
[IO.File]::WriteAllText($payloadSource,$info,[Text.UTF8Encoding]::new($true))
$path=Join-Path $build $wnt.BundleName
$arguments=@('/nologo','/target:winexe','/platform:x64','/langversion:5','/optimize+','/codepage:65001','/utf8output',
    '/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:System.Xaml.dll','/reference:System.Security.dll',
    ('/reference:'+(Join-Path $wpf 'WindowsBase.dll')),('/reference:'+(Join-Path $wpf 'PresentationCore.dll')),
    ('/reference:'+(Join-Path $wpf 'PresentationFramework.dll')),
    ('/resource:'+(Join-Path (Split-Path -Parent $dev) 'LICENSE')+',LICENSE'),
    ('/resource:'+$db+',Application.msi'),('/resource:'+(Join-Path $PSScriptRoot 'Setup.xaml')+',Setup.xaml'),
    ('/win32manifest:'+(Join-Path $work '网络工具.manifest')),('/win32icon:'+(Join-Path $src 'app.ico')),('/out:'+$path))
$fonts=@(& (Join-Path $dev 'fonts\Resource.ps1') -Output $path -Face SetupHan)
& $compiler @arguments @fonts $identity $payloadSource (Join-Path $PSScriptRoot 'Setup.cs') (Join-Path $src 'RuntimeSupport.cs') `
    (Join-Path $PSScriptRoot 'LegacyInstall.cs') (Join-Path $PSScriptRoot 'CheckInstall.cs') (Join-Path $src 'ProductInfo.cs')
if($LASTEXITCODE){throw 'Unable to compile the offline installer.'}
Write-Output $path
