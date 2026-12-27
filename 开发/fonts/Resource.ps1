#requires -Version 5.1
[CmdletBinding()]param(
    [Parameter(Mandatory)][string]$Output,
    [ValidateSet('AppHan','SetupHan')][string]$Face='AppHan'
)
$ErrorActionPreference='Stop'
# Pack URI lookup uses the assembly short name, including when renamed on disk.
$short=[IO.Path]::GetFileNameWithoutExtension($Output)
$compiled=Join-Path (Split-Path -Parent $Output) ($Face+'.g.resources')
$writer=[Resources.ResourceWriter]::new($compiled)
$font=[IO.File]::OpenRead((Join-Path $PSScriptRoot ($Face+'.ttf')))
try{
    $writer.AddResource('fonts/han.ttf',$font,$false)
    $writer.Generate()
}finally{$writer.Dispose();$font.Dispose()}
'/resource:'+$compiled+','+$short+'.g.resources'
'/resource:'+(Join-Path $PSScriptRoot 'OFL.txt')+',OFL.txt'
Join-Path $PSScriptRoot 'OfflineFont.cs'
