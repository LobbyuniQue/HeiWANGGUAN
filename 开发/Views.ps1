#requires -Version 5.1
# Compile a clean copy to avoid reusing stale output after a checkout or a restored timestamp.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$engine=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
if(!(Test-Path -LiteralPath $engine -PathType Leaf)){throw '需要 .NET Framework 自带的 MSBuild 和 WPF 编译工具。'}
$id=[guid]::NewGuid().ToString('N')
$dest=Join-Path $PSScriptRoot "build\layouts\$id"
$diagnostics=& $engine (Join-Path $PSScriptRoot 'src\Views.proj') /nologo /nr:false /verbosity:minimal "/p:LayoutId=$id"
if($LASTEXITCODE -ne 0){throw ("WPF markup compilation failed."+[Environment]::NewLine+($diagnostics -join [Environment]::NewLine))}
foreach($name in 'NetworkWindow','CenterWindow'){
    if(!(Test-Path -LiteralPath (Join-Path $dest "$name.baml") -PathType Leaf)){throw "Missing compiled window $name"}
}
$dest
