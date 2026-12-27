#requires -Version 5.1
[CmdletBinding()]
param([switch]$FullTimeout)
$ErrorActionPreference='Stop'
$source=Join-Path (Split-Path -Parent $PSScriptRoot) 'src\NetworkCenter.ps1'
# Only load the production function declarations; there are no network calls.
$command='[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $s=[IO.File]::ReadAllText($env:TEST_SOURCE); . ([scriptblock]::Create($s)); if([Console]::In.ReadLine() -cne ''demo''){exit 4}; $confirm=Wait-CenterDecision ''only a test'' ([int]$env:TEST_TIME); if ($confirm) {[Console]::WriteLine(''KEPT'')}else{[Console]::WriteLine(''RESTORED'')}'
foreach ($test in 'KEEP','REVERT','UNKNOWN','EOF','TIMEOUT') {
    $seconds=if ($test -eq 'TIMEOUT' -and !$FullTimeout) {1}else{30}
    $info=[Diagnostics.ProcessStartInfo]::new((Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'),('-NoProfile -NonInteractive -Command "'+$command+'"'))
    $info.WorkingDirectory=$PSScriptRoot
    $info.EnvironmentVariables['TEST_SOURCE']=$source
    $info.EnvironmentVariables['TEST_TIME']=[string]$seconds
    $info.CreateNoWindow=$true; $info.UseShellExecute=$false
    $info.RedirectStandardInput=$true; $info.RedirectStandardOutput=$true; $info.RedirectStandardError=$true
    $info.StandardOutputEncoding=[Text.Encoding]::UTF8
    $proc=[Diagnostics.Process]::Start($info)
    try {
        $err=$proc.StandardError.ReadToEndAsync()
        $proc.StandardInput.WriteLine('demo')
        $first=$proc.StandardOutput.ReadLineAsync()
        if (!$first.Wait(8000) -or $first.Result -notlike '@WAIT *') { throw "no pending prompt $test" }
        $clock=[Diagnostics.Stopwatch]::StartNew()
        if ($test -eq 'EOF') { $proc.StandardInput.Close() }
        elseif ($test -ne 'TIMEOUT') { $proc.StandardInput.WriteLine($test) }
        $next=$proc.StandardOutput.ReadLineAsync()
        $limit=if ($test -eq 'TIMEOUT') { $seconds*1000+3500 }else{5000}
        if (!$next.Wait($limit)) { throw "no response $test" }
        $dt=$clock.ElapsedMilliseconds
        $wanted=if($test -eq 'KEEP'){'KEPT'}else{'RESTORED'}
        if($next.Result -cne $wanted) { throw "wrong result $test" }
        if ($test -eq 'TIMEOUT' -and $dt -lt $seconds*1000-150) { throw 'Deadline was cut short.' }
        if (!$proc.WaitForExit(3000) -or $proc.ExitCode -ne 0 -or $err.Result.Trim()) { throw "worker did not finish $test" }
        "$test $wanted $dt ms"
    } finally {
        if (!$proc.HasExited) { $proc.Kill() }
        $proc.Dispose()
    }
}
