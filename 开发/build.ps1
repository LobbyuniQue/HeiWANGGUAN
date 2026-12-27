#requires -Version 5.1
[CmdletBinding()]
param([switch]$NoPackage,[switch]$IsolatedValidation)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '需要 Windows x64 自带的 .NET Framework 4.x C# 编译器。' }
$normal = 'HeiWANGGUAN.exe'
$demo = 'HeiWANGGUAN.Demo.exe'
$project=Split-Path -Parent $PSScriptRoot
$src=Join-Path $PSScriptRoot 'src'
$release=Join-Path $project '发布包'
$common = @('/nologo','/target:winexe','/platform:x64','/langversion:5','/optimize+','/codepage:65001','/utf8output',
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Management.dll','/reference:System.Core.dll','/reference:System.Security.dll','/reference:System.Xaml.dll','/reference:System.Web.Extensions.dll',
    ('/reference:'+(Join-Path $framework 'WPF\WindowsBase.dll')),
    ('/reference:'+(Join-Path $framework 'WPF\PresentationCore.dll')),
    ('/reference:'+(Join-Path $framework 'WPF\PresentationFramework.dll')),
    ('/resource:'+(Join-Path $project 'LICENSE')+',LICENSE'),
    ('/resource:'+(Join-Path $project '使用说明.md')+',Guide.md'),
    ('/resource:'+(Join-Path $src 'CenterWindow.xaml')+',CenterWindow.xaml'),
    ('/resource:'+(Join-Path $src 'NetworkWindow.xaml')+',NetworkWindow.xaml'),
    ('/win32icon:'+(Join-Path $src 'app.ico')))
$sources=@(
    (Join-Path $src 'Overview.cs'),
    (Join-Path $src 'ProductInfo.cs'),
    (Join-Path $src 'ConnectionCheck.cs'),
    (Join-Path $src '网络工具.cs'),
    (Join-Path $src 'NetworkModel.cs'),
    (Join-Path $src 'AdminSession.cs'),
    (Join-Path $src 'CenterModel.cs'),
    (Join-Path $src 'CenterForm.cs'),
    (Join-Path $src 'ResultTables.cs'),
    (Join-Path $src 'WorkspaceShell.cs'),
    (Join-Path $src 'StyleSettings.cs'),
    (Join-Path $src 'AppStorage.cs'),
    (Join-Path $src 'AppOptions.cs'),
    (Join-Path $src 'RuleEngine.cs'),
    (Join-Path $src 'RulePanel.cs'),
    (Join-Path $src 'EditingState.cs'),
    (Join-Path $src 'PortViewer.cs'),
    (Join-Path $src 'Timeline.cs'),
    (Join-Path $src 'PlanManager.cs'),
    (Join-Path $src 'AdvancedTools.cs'),
    (Join-Path $src 'QuickPanel.cs'),
    (Join-Path $src 'Workspaces.cs'),
    (Join-Path $src 'ProxyTools.cs'),
    (Join-Path $src 'DnsTools.cs'),
    (Join-Path $src 'QualityChecks.cs'),
    (Join-Path $src 'PathTools.cs'),
    (Join-Path $src 'CenterTools.cs'),
    (Join-Path $src 'RouteEditor.cs'),
    (Join-Path $src 'RecoveryView.cs'),
    (Join-Path $src 'NetworkInsights.cs'),
    (Join-Path $src 'LinkMonitor.cs'),
    (Join-Path $src 'DesktopServices.cs'),
    (Join-Path $src '网卡管理.cs'),
    (Join-Path $src '系统重置页.cs'))
$build = Join-Path $PSScriptRoot 'build'
[void][IO.Directory]::CreateDirectory($build)
$symbols='/define:WNT_APPLICATION'
if($IsolatedValidation){
    if(!$NoPackage){throw '隔离硬件验收构建不能生成发布包。请同时指定 -NoPackage。'}
    $build=Join-Path $build 'isolated'
    [void][IO.Directory]::CreateDirectory($build)
    $symbols='/define:WNT_APPLICATION;WNT_ISOLATED_WRITES'
    $normal='HeiWANGGUAN.Lab.exe'
}
$identity=Join-Path $build 'Version.g.cs'
$wnt=& (Join-Path $PSScriptRoot 'Product.ps1') -Emit $identity
$sources+=$identity
$normalOut = Join-Path $build $normal
$demoOut = Join-Path $build $demo
$fontScript=Join-Path $PSScriptRoot 'fonts\Resource.ps1'
$appFont=@(& $fontScript -Output $normalOut)
$demoFont=@(& $fontScript -Output $demoOut)
# Compile exact runtime script digests into the production assembly, never a writable sidecar.
$pair=Join-Path $build 'ReleaseContent.g.cs'
$psHash=(Get-FileHash -LiteralPath (Join-Path $project '网卡操作.ps1') -Algorithm SHA256).Hash
$batHash=(Get-FileHash -LiteralPath (Join-Path $project '重置Windows网络.bat') -Algorithm SHA256).Hash
$configHash=(Get-FileHash -LiteralPath (Join-Path $src 'NetworkCenter.ps1') -Algorithm SHA256).Hash
$source='internal static class ReleaseContent { internal const string Adapter="'+$psHash+'", Batch="'+$batHash+'", Center="'+$configHash+'"; }'
[IO.File]::WriteAllText($pair,$source,[Text.UTF8Encoding]::new($true))
$payloads=@(('/resource:'+(Join-Path $src 'NetworkCenter.ps1')+',NetworkCenter.ps1'),('/resource:'+(Join-Path $project '网卡操作.ps1')+',Adapter.ps1'),('/resource:'+(Join-Path $project '重置Windows网络.bat')+',Reset.bat'))
& $compiler @common $symbols @payloads ('/win32manifest:'+(Join-Path $build '网络工具.manifest')) ('/out:'+$normalOut) @appFont @sources (Join-Path $src 'UpgradeData.cs') (Join-Path $src 'NetworkBackend.cs') (Join-Path $src 'NativeInventory.cs') (Join-Path $src 'NativeBindings.cs') (Join-Path $src 'CenterTransport.cs') (Join-Path $src 'WirelessProfiles.cs') (Join-Path $src 'AddressDisplay.cs') (Join-Path $src 'RuntimeSupport.cs') $pair
if($LASTEXITCODE -ne 0){throw '主程序编译失败。'}
# The preview uses asInvoker. The real backend is deliberately absent from this source list.
& $compiler @common /define:NETWORK_DEMO ('/win32manifest:'+(Join-Path $build 'demo.manifest')) ('/out:'+$demoOut) @demoFont @sources (Join-Path $src 'SampleBackend.cs') (Join-Path $src 'SampleCenter.cs')
if($LASTEXITCODE -ne 0){throw '演示版编译失败。'}
if ($configHash -cne (Get-FileHash -LiteralPath (Join-Path $src 'NetworkCenter.ps1')).Hash -or
    $psHash -cne (Get-FileHash -LiteralPath (Join-Path $project '网卡操作.ps1')).Hash -or
    $batHash -cne (Get-FileHash -LiteralPath (Join-Path $project '重置Windows网络.bat')).Hash) { throw '编译期间脚本已发生变化，请重新构建。' }
Write-Output $demoOut
Write-Output $normalOut
if(!$NoPackage) {
    & (Join-Path $PSScriptRoot 'setup\build.ps1')
    if($wnt.SourceTag -ne ('v'+$wnt.Version)){return}
    [void][IO.Directory]::CreateDirectory($release)
    $name=$wnt.BundleName
    Copy-Item -LiteralPath (Join-Path $build $name) -Destination (Join-Path $release $name)
    Write-Output (Join-Path $release $name)
}
