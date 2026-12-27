#requires -Version 5.1
# Read-only lifecycle probe for a disposable Windows test machine. No MSI action,
# shortcut invocation, registry change or user-data access. Can run without the source tree.
[CmdletBinding()]param(
    [Parameter(Mandatory)][ValidateSet('Absent','Installed')][string]$Expected,
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$PackageSHA256,
    [string]$PortableFile
)
$ErrorActionPreference='Stop'
if(![Environment]::Is64BitProcess){throw 'Use x64 Windows PowerShell.'}
$bytes=[IO.File]::ReadAllBytes((Get-Item -LiteralPath $Package -ErrorAction Stop).FullName)
$hash=[Security.Cryptography.SHA256]::Create()
try{$digest=[BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-','')}finally{$hash.Dispose()}
if($digest -ine $PackageSHA256){throw 'Unexpected offline package. No product inspection performed.'}
$setup=[Reflection.Assembly]::Load($bytes)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$payload=$setup.GetType('Payload',$true)
$product=$payload.GetField('Product',$flags).GetRawConstantValue()
$appHash=$payload.GetField('ApplicationHash',$flags).GetRawConstantValue()
$bootstrap=$setup.GetType('PackageContent',$true)
$state=$bootstrap.GetMethod('MsiQueryProductState',$flags).Invoke($null,@([string]$product))
$exe=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'HeiWANGGUAN\HeiWANGGUAN.exe'
$menu=Join-Path ([Environment]::GetFolderPath('CommonPrograms')) '网管.lnk'
$key='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\'+$product
$registered=Test-Path -LiteralPath $key
function Assert-AppFile([string]$Name){
    $app=Get-Item -LiteralPath $Name -Force -ErrorAction Stop
    if($app.PSIsContainer -or ($app.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $app.VersionInfo.ProductVersion -cne (Get-Item -LiteralPath $Package).VersionInfo.ProductVersion -or
        (Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256).Hash -cne $appHash){throw 'Application version or content mismatch.'}
}
if($Expected -eq 'Absent'){
    if($state -ne -1 -or $registered -or (Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $menu)){
        throw 'Unexpected product registration, program or common shortcut.'
    }
}else{
    if($state -ne 5 -or !$registered){throw 'Application is not fully installed.'}
    $registration=Get-ItemProperty -LiteralPath $key -ErrorAction Stop
    if($registration.DisplayName -cne '网管 · HeiWANGGUAN' -or $registration.WindowsInstaller -ne 1 -or
        !$registration.UninstallString){throw 'Uninstall registration is incomplete.'}
    Assert-AppFile $exe
    if(!(Test-Path -LiteralPath $menu -PathType Leaf)){throw 'Missing common start menu shortcut.'}
    $installer=New-Object -ComObject WindowsInstaller.Installer
    $record=$db=$view=$row=$second=$null
    try{
        $record=$installer.ShortcutTarget($menu)
        if(!$record -or $record.StringData(1) -ine $product -or $record.StringData(2) -cne 'Application' -or
            $installer.FeatureState($product,'Application') -ne 3){throw 'The shortcut does not resolve to the installed feature.'}
        # Installer.ShortcutTarget permits an empty component GUID. Resolve the exact published
        # feature using the installed, cached MSI and require one local, versioned key path.
        $cache=$installer.ProductInfo($product,'LocalPackage')
        if(!$cache -or !(Test-Path -LiteralPath $cache -PathType Leaf)){throw 'No registered MSI cache.'}
        $db=$installer.OpenDatabase($cache,0)
        $sql='SELECT %Component%.%ComponentId%, %Component%.%KeyPath% FROM %Component%, %FeatureComponents% WHERE %FeatureComponents%.%Feature_% = ''Application'' AND %FeatureComponents%.%Component_% = %Component%.%Component%'
        $view=$db.OpenView($sql.Replace('%',[string][char]96))
        try{
            [void]$view.Execute()
            $row=$view.Fetch()
            $second=$view.Fetch()
            if(!$row -or $second -or $row.StringData(2) -cne 'ToolFile'){throw 'Expected one application key file.'}
            $id=$row.StringData(1)
        }finally{[void]$view.Close()}
        if(!$id -or ($record.StringData(3) -and $record.StringData(3) -ine $id) -or
            $installer.ComponentPath($product,$id) -ine $exe){throw 'Shortcut does not refer to the installed component.'}
    }finally{
        # A live cached MSI handle forces a spurious reboot on repair with REINSTALLMODE=v.
        foreach($obj in $second,$row,$view,$db,$record,$installer){
            if($null -ne $obj -and [Runtime.InteropServices.Marshal]::IsComObject($obj)){
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($obj)
            }
        }
    }
}
if($PortableFile){
    if((Get-Item -LiteralPath $PortableFile).FullName -ieq $exe){throw 'Choose the separate portable copy.'}
    Assert-AppFile $PortableFile
}
[pscustomobject]@{Expected=$Expected;ProductState=$state;UninstallEntry=$registered;
    PortableCompared=[bool]$PortableFile;ApplicationSHA256=$appHash;PackageSHA256=$digest}
