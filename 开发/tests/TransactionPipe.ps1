#requires -Version 5.1
[CmdletBinding()]
param([switch]$FullTimeout)
# Run production transaction logic against a text file. Only the explicitly
# listed functions are bundled. No network writer or reset script is included.
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$root=Split-Path -Parent $dev
$folder=Join-Path $dev ('test-results\运行明细\倒计时回放\fixture-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($folder)
function Select-FunctionText($File,[string[]]$Names) {
    $errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($File,[ref]$null,[ref]$errors)
    if ($errors.Count) {throw 'Source parse error.'}
    $functions=$ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]},$false)
    foreach($name in $Names) {
        $match=@($functions|Where-Object Name -CEQ $name)
        if ($match.Count -ne 1) {throw "Not found: $name"}
        $match[0].Extent.Text
    }
}
$adapter=Select-FunctionText (Join-Path $root '网卡操作.ps1') @('New-RepairDirectory','Get-RepairDigest')
$center=Select-FunctionText (Join-Path $dev 'src\NetworkCenter.ps1') @('Start-CenterWorker','Wait-CenterDecision','Invoke-CenterTransaction','Restore-CenterPlan',
    'Resolve-CenterPlan','Assert-ChangeResult','Get-VerificationCard','Get-CenterIdentity','Get-CenterLabel','Get-CenterDigest','Test-Maps','Convert-FieldMap',
    'Convert-CenterTarget','Convert-PortPlan','Get-PortDirection','Get-IpText','Get-FixedNumber','Get-CenterPath','Read-CenterRecord','Unprotect-CenterRecord',
    'Test-OffloadProperty','Test-ReadOnlyDriverProperty','Test-HardwareWritesEnabled','Assert-HardwareApproval','Get-HardwareReview','Assert-PrivateRecordPath','Assert-RuleApproval','Protect-CenterRecord','Format-ChangeMap','Get-ChangeAction','Test-TunnelCard','Get-DecisionSeconds','New-ChangeBackup','Complete-ChangeBackup',
    'Get-ShortRecord','Limit-WriteScope','Get-DifferenceNames')
$adapterSource=Join-Path $folder 'fixture-adapter.ps1'
$centerSource=Join-Path $folder 'fixture-center.ps1'
$utf8=[Text.UTF8Encoding]::new($true)
$adapterHeader='param([ValidateSet("Library")][string]$Action);$toolDirectory=[IO.Path]::GetDirectoryName($env:NR_SCRIPT_FILE)'
[IO.File]::WriteAllText($adapterSource,(@($adapterHeader)+$adapter -join [Environment]::NewLine),$utf8)
$store=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'TransactionStore.ps1'))
[IO.File]::WriteAllText($centerSource,(@($center)+$store -join [Environment]::NewLine),$utf8)
$definitions='internal static class ReleaseContent { internal const string Adapter="'+(Get-FileHash $adapterSource).Hash+'", Center="'+(Get-FileHash $centerSource).Hash+'", Batch=""; }'
$pair=Join-Path $folder 'FixtureContent.cs'
[IO.File]::WriteAllText($pair,$definitions,$utf8)
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $folder 'TransactionPipe.exe'
$fixtureSources=@('NetworkModel.cs','NetworkBackend.cs','NativeInventory.cs','NativeBindings.cs','CenterModel.cs','CenterTransport.cs','系统重置页.cs')|ForEach-Object {Join-Path (Join-Path $dev 'src') $_}
& $compiler /nologo /target:exe /platform:x64 /langversion:5 /codepage:65001 /utf8output /reference:System.Web.Extensions.dll /reference:System.Management.dll ('/out:'+$exe) ('/resource:'+$adapterSource+',Adapter.ps1') ('/resource:'+$centerSource+',NetworkCenter.ps1') @fixtureSources $pair (Join-Path $PSScriptRoot 'TransactionPipe.cs')
if ($LASTEXITCODE) { throw 'Fixture compile failed' }
if ($FullTimeout) { & $exe timeout } else { & $exe }
if ($LASTEXITCODE) { throw 'Transaction pipe fixture failed' }
$toolDirectory=$folder
foreach ($func in $adapter+$center) { . ([scriptblock]::Create($func)) }
$records=@(Get-ChildItem -Directory -LiteralPath (Join-Path $folder 'logs\config-changes')|ForEach-Object {Read-CenterRecord 'config-changes' $_.Name})
if (@($records|Where-Object Outcome -eq '已核实').Count -ne 1 -or @($records|Where-Object Outcome -eq '已回滚').Count -ne (2+[int][bool]$FullTimeout) -or
    @($records|Where-Object {$_.Before.Rule -ne 'absent' -or $_.After.Rule -ne 'set'}).Count) { throw 'Receipt validation failed.' }
"Verified $($records.Count) encrypted transaction receipts. Only local text fixtures."
