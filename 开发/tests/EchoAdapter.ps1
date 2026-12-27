param([string]$Action,[string]$AdapterGuid,[string]$AdapterGuids,[string]$Metric,[string]$BackupId,[string]$Setting)
$ErrorActionPreference='Stop'
if ($Action -eq 'Check' -and $AdapterGuid -eq '10000000-0000-0000-0000-000000000001') {
    $p=Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList '-NoProfile -NonInteractive -Command Start-Sleep -Seconds 15' -WindowStyle Hidden -PassThru
    [IO.File]::WriteAllText((Join-Path ([IO.Path]::GetDirectoryName($env:NR_SCRIPT_FILE)) 'waiting.pid'),[string]$p.Id)
    $p.WaitForExit(17000) | Out-Null
}
if ($Action -eq 'Check' -and $AdapterGuid -eq '10000000-0000-0000-0000-000000000002') { exit 7 }
Write-Output ('回显 '+$Action+' '+$AdapterGuid+$AdapterGuids+' '+$Metric+$BackupId+$Setting)
