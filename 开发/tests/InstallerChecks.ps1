#requires -Version 5.1
# Safe Windows Installer session, ignore machine state. Never call INSTALL, ExecuteAction,
# InstallInitialize, InstallFinalize or any product/registry/shortcut registration action.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$dev=Split-Path -Parent $PSScriptRoot
$wnt=& (Join-Path $dev 'Product.ps1')
$root=Split-Path -Parent $dev
$bundle=$wnt.BundlePath
$work=Join-Path $dev ('test-results\setup\inspect-'+[guid]::NewGuid().ToString('N').Substring(0,8))
[void][IO.Directory]::CreateDirectory($work)
$msi=Join-Path $work 'Application.msi'
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($bundle))
if((Get-Item -LiteralPath $bundle).VersionInfo.ProductVersion -cne $wnt.Version){throw 'Unexpected bundle version.'}
$manifest=[Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($bundle))
if(!$manifest.Contains('level="asInvoker"') -or !$manifest.Contains('PerMonitorV2') -or $manifest.Contains('level="requireAdministrator"')){
    throw 'Unexpected bootstrapper privileges or DPI settings'
}
$payload=$asm.GetType('Payload',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$writer=$asm.GetType('PackageContent',$true).GetMethod('WriteInstaller',$flags)
[void]$writer.Invoke($null,[object[]]@([string]$msi))
if((Get-FileHash -LiteralPath $msi).Hash -cne $payload.GetField('PackageHash',$flags).GetRawConstantValue()){
    throw 'MSI digest mismatch'
}
$application=Get-Item -LiteralPath (Join-Path $dev 'build\HeiWANGGUAN.exe')
if((Get-FileHash -LiteralPath $application.FullName).Hash -cne $payload.GetField('ApplicationHash',$flags).GetRawConstantValue()){
    throw 'Application digest mismatch'
}
$expectedResources=@('LICENSE','Application.msi','Setup.xaml','OFL.txt',($asm.GetName().Name+'.g.resources'))
if(Compare-Object $asm.GetManifestResourceNames() $expectedResources -CaseSensitive){throw 'Unexpected setup resources.'}
$engine=New-Object -ComObject WindowsInstaller.Installer
$engine.UILevel=2
$db=$engine.OpenDatabase($msi,0)
function Read-InstallerTable([string]$Name,[string[]]$Columns){
    if($Name -notmatch '^\w+$' -or @($Columns|Where-Object {$_ -notmatch '^\w+$'}).Count){throw 'table name'}
    $quote=[char]96
    $query='SELECT '+(@(foreach($column in $Columns){"$quote$column$quote"}) -join ',')+" FROM $quote$Name$quote"
    $view=$db.OpenView($query)
    try{
        [void]$view.Execute()
        while($row=$view.Fetch()){
            $data=@{}
            for($i=0;$i -lt $Columns.Count;$i++){$data[$Columns[$i]]=$row.StringData($i+1)}
            [pscustomobject]$data
        }
    }finally{[void]$view.Close()}
}
$props=@{}
Read-InstallerTable Property Property,Value|ForEach-Object {if(!$_.Property){throw ('Unexpected row '+$_.GetType().FullName+' columns '+($_.PSObject.Properties.Name -join ','))};$props[$_.Property]=$_.Value}
if($props.ProductVersion -cne $wnt.Version -or $props.ProductCode -cne $wnt.ProductCode -or
    $props.UpgradeCode -cne $wnt.UpgradeCode -or $props.ProductCode -cne $payload.GetField('Product',$flags).GetRawConstantValue() -or $props.ProductName -cne '网管 · HeiWANGGUAN' -or
    $props.ALLUSERS -ne '1' -or $props.MSIRESTARTMANAGERCONTROL -cne 'DisableShutdown'){throw 'Unsafe product settings'}
$tables=@(Read-InstallerTable _Tables Name|ForEach-Object Name)
if(@('CustomAction','Registry','ServiceInstall','ServiceControl','RemoveFile'|Where-Object {$_ -in $tables}).Count){throw 'Not a file-only install'}
$seq=@{};Read-InstallerTable InstallExecuteSequence Action,Sequence | ForEach-Object {$seq[$_.Action]=[int]$_.Sequence}
$previous=0
foreach($key in 'FindRelatedProducts','LaunchConditions','CostInitialize','FileCost','CostFinalize','InstallValidate','InstallInitialize','RemoveExistingProducts','ProcessComponents','UnpublishFeatures','RemoveShortcuts','RemoveFiles','InstallFiles','CreateShortcuts','RegisterProduct','PublishFeatures','PublishProduct','InstallFinalize'){
    if($seq[$key] -le $previous){throw "Incorrect $key ordering"}
    $previous=$seq[$key]
}
$component=@(Read-InstallerTable Component Component,KeyPath,Attributes,Directory_,ComponentId)
$app=@(Read-InstallerTable File File,Component_,FileName,FileSize,Version)
$shortcuts=@(Read-InstallerTable Shortcut Shortcut,Component_,Target,Directory_,Name,WkDir)
$upgrade=@(Read-InstallerTable Upgrade UpgradeCode,VersionMin,VersionMax,Attributes,ActionProperty)
if($component.Count -ne 1 -or $component[0].ComponentId -ne '{8401CF33-E830-4AB6-9950-9AE88D1A5CDA}' -or $component[0].Attributes -ne '256' -or $component[0].Directory_ -ne 'INSTALLDIR' -or
    $app.Count -ne 1 -or $app[0].Component_ -ne $component[0].Component -or $app[0].File -ne $component[0].KeyPath -or
    $app[0].FileName -cne 'HEIWAN.EXE|HeiWANGGUAN.exe' -or $app[0].FileSize -ne [string]$application.Length -or $app[0].Version -ne $application.VersionInfo.FileVersion){
    throw 'Versioned x64 key path mismatch'
}
if($shortcuts.Count -ne 1 -or $shortcuts[0].Component_ -ne $component[0].Component -or $shortcuts[0].Target -ne 'Application' -or
    $shortcuts[0].Directory_ -ne 'ProgramMenuFolder' -or $shortcuts[0].WkDir -ne 'INSTALLDIR' -or $shortcuts[0].Name -cne 'HWG|网管'){throw 'Invalid start menu shortcut'}
$family='{D40510EB-12AB-4427-8852-D5A02A783FFC}'
$conditions=@(Read-InstallerTable LaunchCondition Condition | ForEach-Object Condition)
if($upgrade.Count -ne 5 -or
    @($upgrade|Where-Object {$_.UpgradeCode -eq $props.UpgradeCode -and $_.Attributes -eq 258 -and $_.VersionMin -eq $props.ProductVersion -and $_.ActionProperty -eq 'NEWERHWG'}).Count -ne 1 -or
    @($upgrade|Where-Object {$_.UpgradeCode -eq $props.UpgradeCode -and $_.Attributes -eq 0 -and $_.VersionMax -eq $props.ProductVersion -and $_.ActionProperty -eq 'OLDERHWG'}).Count -ne 1 -or
    @($upgrade|Where-Object {$_.UpgradeCode -eq $family -and $_.Attributes -eq 768 -and $_.VersionMin -eq '3.0.0' -and $_.VersionMax -eq '4.0.0' -and $_.ActionProperty -eq 'OLDLEGACY'}).Count -ne 1 -or
    @($upgrade|Where-Object {$_.UpgradeCode -eq $family -and $_.Attributes -eq 2 -and $_.VersionMin -eq '4.0.0' -and $_.ActionProperty -eq 'HIGHLEGACY'}).Count -ne 1 -or
    @($upgrade|Where-Object {$_.UpgradeCode -eq $family -and $_.Attributes -eq 2 -and $_.VersionMax -eq '3.0.0' -and $_.ActionProperty -eq 'LOWLEGACY'}).Count -ne 1 -or
    'Installed OR ((NOT OLDLEGACY AND NOT APPROVEDLEGACY) OR (OLDLEGACY AND OLDLEGACY = APPROVEDLEGACY))' -cnotin $conditions -or
    'Installed OR NOT NEWERHWG' -cnotin $conditions -or 'Installed OR (NOT LOWLEGACY AND NOT HIGHLEGACY)' -cnotin $conditions -or
    $props.SecureCustomProperties -cne 'OLDERHWG;NEWERHWG;OLDLEGACY;LOWLEGACY;HIGHLEGACY;APPROVEDLEGACY'){throw 'Invalid upgrade range or missing consent checks'}
$summary=$db.SummaryInformation(0)
if($summary.Property(7) -ne 'x64;2052' -or $summary.Property(15) -ne 2){throw 'Expected a compressed x64 cabinet.'}
'Verified x64 MSI, single embedded cabinet payload, component, upgrade ranges, menu, no custom actions, protected running programs and uninstall order.'
$session=$engine.OpenPackage($msi,1)
foreach($name in 'CostInitialize','FileCost','CostFinalize'){
    if($session.DoAction($name) -ne 1){throw "Unable to cost $name in safe mode"}
}
$dir=$session.TargetPath('INSTALLDIR').TrimEnd('\')
$expected=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'HeiWANGGUAN'
if($dir -ine $expected -or $session.FeatureRequestState('Application') -ne 3){throw 'Safe session resolved an incorrect installation path or feature.'}
'Costing passed in a read-only Windows Installer session. Application feature resolves to ProgramFiles64Folder\HeiWANGGUAN. No installation performed.'
