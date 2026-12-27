#<NETWORK_RESET_PS>
$ErrorActionPreference='Stop'
if ($env:NR_CHILD -or $env:NR_CHECK_GUARD -or $env:NR_WINDOWED -ne '1') { exit 25 }
if ($env:NR_SCRIPT_OPTION) {
    Write-Output ('mode='+$env:NR_SCRIPT_OPTION)
    if ($env:NR_SCRIPT_OPTION -eq '/record-20261219-130405-00000000') { exit 3 }
    exit 0
}
$item=Read-Host 'Item'
$word=''
if ($item -eq '2' -or $item -eq '5') { $word=Read-Host 'Word' }
if ($word -eq 'TRACE') {
    Write-Host '[进度 2/5] 读取中'
    Write-Output '[IPv4] 中文完成'
    $d=[DateTime]::UtcNow.AddSeconds(4)
    while (!(Test-Path -LiteralPath '.\stream.received') -and [DateTime]::UtcNow -lt $d) { Start-Sleep -Milliseconds 25 }
    if (!(Test-Path -LiteralPath '.\stream.received')) { exit 23 }
    [Console]::Error.WriteLine('错误流已读取')
}
Write-Output ('menu='+$item+':'+$word)
exit 0
