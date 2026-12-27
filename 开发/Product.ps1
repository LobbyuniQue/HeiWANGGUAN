#requires -Version 5.1
[CmdletBinding()]
param([string]$Emit)
$ErrorActionPreference='Stop'
# Major upgrades retain the family GUID but always use a new product GUID.
$version='0.2.0'
$label='1.0 Beta'
$tag='v1.0.0-beta.1'
$enableRules=$true
$code='{3FB49E41-7B44-4254-9C56-61AC7057CF05}'
$upgrade='{12851A42-2012-474E-A5F6-0D5BB615036A}'
$fileVersion=$version+'.0'
if($version -notmatch '^\d{1,3}\.\d{1,3}\.\d{1,5}$' -or ([version]$version).Major -gt 255 -or
   ([version]$version).Minor -gt 255 -or ([version]$version).Build -gt 65534){throw 'Unsupported MSI version.'}
if($Emit) {
    $text=@"
[assembly: System.Reflection.AssemblyVersion("$fileVersion")]
[assembly: System.Reflection.AssemblyFileVersion("$fileVersion")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version")]
internal static class ReleaseIdentity {
    public const string Version="$version";
    public const string Label="$label";
    public const string SourceTag="$tag";
    public const bool RuleExecution=$($enableRules.ToString().ToLowerInvariant());
    public const string UpgradeCode="$upgrade";
}
"@
    [IO.File]::WriteAllText($Emit,$text,[Text.UTF8Encoding]::new($true))
    foreach($name in '网络工具.manifest','demo.manifest'){
        $template=[IO.File]::ReadAllText((Join-Path "$PSScriptRoot\src" $name))
        [xml]$manifest=$template
        $manifest.assembly.assemblyIdentity.version=$fileVersion
        $manifest.Save((Join-Path (Split-Path -Parent $Emit) $name))
    }
}
[pscustomobject]@{
    SourceTag=$tag
    Version=$version
    FileVersion=$fileVersion
    ProductCode=$code
    UpgradeCode=$upgrade
    RuleExecution=$enableRules
    BundleName=('HeiWANGGUAN-'+$version+'.exe')
    BundlePath=Join-Path $(if($tag -eq ('v'+$version)){Join-Path (Split-Path -Parent $PSScriptRoot) '发布包'}else{Join-Path $PSScriptRoot 'build'}) ('HeiWANGGUAN-'+$version+'.exe')
}
