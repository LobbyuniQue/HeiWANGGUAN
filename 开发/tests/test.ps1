param([string]$Screenshots,[switch]$PortableDemo,[switch]$ReadStates,[switch]$Displays)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $framework 'csc.exe'
$build=Join-Path $root 'test-results\运行明细\界面'
[void][IO.Directory]::CreateDirectory($build)
$tester=Join-Path $build 'NetworkChecks.exe'
$opt=@('/nologo','/target:exe','/platform:x64','/langversion:5','/optimize+','/codepage:65001','/utf8output',
    '/main:NetworkChecks','/define:NETWORK_DEMO','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Security.dll','/reference:System.Xaml.dll','/reference:System.Web.Extensions.dll','/reference:System.Core.dll',
    ('/reference:'+(Join-Path $framework 'WPF\WindowsBase.dll')),
    ('/reference:'+(Join-Path $framework 'WPF\PresentationCore.dll')),
    ('/reference:'+(Join-Path $framework 'WPF\PresentationFramework.dll')),
    ('/resource:'+(Join-Path (Split-Path -Parent $root) 'LICENSE')+',LICENSE'),
    ('/resource:'+(Join-Path (Split-Path -Parent $root) '使用说明.md')+',Guide.md'),
    ('/resource:'+(Join-Path $root 'src\CenterWindow.xaml')+',CenterWindow.xaml'),
    ('/resource:'+(Join-Path $root 'src\NetworkWindow.xaml')+',NetworkWindow.xaml'),
    ('/win32manifest:'+(Join-Path $root 'src\demo.manifest')),('/out:'+$tester))
$files=@('ProductInfo.cs','Overview.cs','ConnectionCheck.cs','网络工具.cs','NetworkModel.cs','AdminSession.cs','CenterModel.cs','CenterForm.cs','ResultTables.cs','WorkspaceShell.cs','StyleSettings.cs','AppStorage.cs','AppOptions.cs','RuleEngine.cs','RulePanel.cs','EditingState.cs','PortViewer.cs','Timeline.cs','PlanManager.cs','AdvancedTools.cs','QuickPanel.cs','Workspaces.cs','ProxyTools.cs','DnsTools.cs','QualityChecks.cs','PathTools.cs','CenterTools.cs','RouteEditor.cs','RecoveryView.cs','NetworkInsights.cs','LinkMonitor.cs','DesktopServices.cs','SampleCenter.cs','网卡管理.cs','系统重置页.cs','SampleBackend.cs','tests\NetworkChecks.cs','tests\OverviewChecks.cs','tests\UpgradeChecks.cs','tests\StudioChecks.cs','tests\ApplicationChecks.cs','tests\RuleChecks.cs') | ForEach-Object { if($_ -like 'tests\*'){Join-Path $root $_}else{Join-Path (Join-Path $root 'src') $_} }
$identity=Join-Path $build 'Version.g.cs'
$wnt=& (Join-Path $root 'Product.ps1') -Emit $identity
$fonts=@(& (Join-Path $root 'fonts\Resource.ps1') -Output $tester)
& $csc @opt @fonts @files $identity
if($LASTEXITCODE -ne 0){throw 'Test compilation failed'}
if($Displays){
    if($ReadStates -or $PortableDemo){throw 'Run display checks separately.'}
    & $tester $build '--displays'
}elseif($ReadStates){
    if($PortableDemo){throw 'Use -ReadStates separately to run just the mock worker matrix.'}
    if(!$Screenshots){$Screenshots=Join-Path $build 'read-states'}
    & $tester $Screenshots '--read-states'
}elseif($PortableDemo){
    if(!$Screenshots){$Screenshots=Join-Path $build 'shots'}
    & $tester $Screenshots (Join-Path $root 'build\HeiWANGGUAN.Demo.exe')
} elseif($Screenshots){ & $tester $Screenshots }else{ & $tester }
if($LASTEXITCODE -ne 0){throw 'Network checks failed'}
