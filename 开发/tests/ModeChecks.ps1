#requires -Version 5.1
# Two private copies, one transient instance handle. No visible UI, tray, hotkeys or network writes.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
trap {Write-Host $_.ScriptStackTrace;break}
$dev=Split-Path -Parent $PSScriptRoot
$run=Join-Path $dev ('test-results\idle-policy-'+[guid]::NewGuid().ToString('N').Substring(0,8))
[void][IO.Directory]::CreateDirectory($run)
$exe=Join-Path $run 'HeiWANGGUAN.exe'
Copy-Item -LiteralPath (Join-Path $dev 'build\HeiWANGGUAN.exe') -Destination $exe
$asm=[Reflection.Assembly]::LoadFrom($exe)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$private=[Reflection.BindingFlags]'NonPublic,Instance'
$homeField=$asm.GetType('AppStorage',$true).GetField('home',$flags)
$testHome=(Join-Path $run 'HWG').ToString()
$homeField.SetValue($null,$testHome)
if($homeField.GetValue($null) -cne $testHome -or [IO.Directory]::Exists($testHome)){throw 'Storage isolation failed'}
$other=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
$get=$asm.GetType('NetworkTool',$true).GetMethod('EnterDesktop',$flags)
$second=$other.GetType('NetworkTool',$true).GetMethod('EnterDesktop',$flags)
$owner=$get.Invoke($null,$null)
if($null -eq $owner){throw 'Another preview instance exists. No desktop test was run.'}
try{
    $held=$second.Invoke($null,$null)
    if($held){$held.Dispose();throw 'A duplicate tray was allowed'}
    $mutex=[Threading.Mutex]::OpenExisting('Global\WNT-Desktop-'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
    $mutex.Dispose()
}finally{$owner.Dispose()}
$held=$second.Invoke($null,$null)
if(!$held){throw 'Cannot reopen after release'}
$held.Dispose()
'Second program refused while first handle exists. Subsequent startup allowed.'
$policy=$asm.GetType('PerformanceMode',$true)
$apiType=$asm.GetType('CenterTransport',$true)
$api=[Activator]::CreateInstance($apiType,$true)
$requestType=$asm.GetType('CenterRequest',$true)
function Set-TestMode([string]$Mode){
    $api.Configure([Enum]::Parse($policy,$Mode))
}
function Get-TestWorker{
    $worker=$apiType.GetField('cached',$private).GetValue($api)
    if($null -ne $worker){$worker.GetType().GetField('Process',$private).GetValue($worker)}
}
function Invoke-EmptyRead {
    $request=[Activator]::CreateInstance($requestType,$true)
    $request.Kind='Profiles';$request.Mode='Read';$request.Fields['SkipRecognition']='yes'
    $reply=$api.Send($request,$null)
    if(!$reply.Info -or $reply.Items.Length -ne 0){throw 'Unexpected profile read'}
}
function Wait-TestWorker([int]$Budget){
    $elapsed=[Diagnostics.Stopwatch]::StartNew()
    do{
        $worker=Get-TestWorker
        if($worker -and !$worker.HasExited){return $worker.Id}
        Start-Sleep -Milliseconds 25
    }while($elapsed.ElapsedMilliseconds -lt $Budget)
    throw 'No read process'
}
function Assert-Exited([Diagnostics.Process]$Process){
    try{
        if(!$Process.WaitForExit(5000)){throw 'Idle query process remained after close'}
    }finally{$Process.Dispose()}
}
try{
    if($apiType.GetField('mode',$private).GetValue($api).ToString() -cne 'Balanced'){throw 'Default was not Balanced'}
    Set-TestMode Eco
    $api.Prepare()
    Start-Sleep -Milliseconds 700
    if(Get-TestWorker){throw 'Eco preheated a process'}
    Invoke-EmptyRead
    $number=Wait-TestWorker 1000
    Set-TestMode Fast
    for($i=0;$i -lt 8;$i++){Set-TestMode Eco;Set-TestMode Balanced;Set-TestMode Fast;$api.Prepare()}
    Start-Sleep -Milliseconds 6750
    Invoke-EmptyRead
    if((Wait-TestWorker 1000) -ne $number){throw 'A stale timer retired the fast session'}
    'Eco did not prewarm, explicit reads shared a process. Eight mode changes retained a single active worker.'
    $borrowed=[Diagnostics.Process]::GetProcessById($number)
    [void]$borrowed.Handle
    Set-TestMode Eco
    $elapsed=[Diagnostics.Stopwatch]::StartNew()
    while((Get-TestWorker) -and $elapsed.ElapsedMilliseconds -lt 10500){Start-Sleep -Milliseconds 25}
    if((Get-TestWorker) -or $elapsed.ElapsedMilliseconds -lt 5500){throw 'Eco idle retirement failed'}
    Assert-Exited $borrowed
    "Eco released worker at $($elapsed.ElapsedMilliseconds) ms"
    Set-TestMode Balanced
    $api.Prepare()
    $active=Wait-TestWorker 4000
    Invoke-EmptyRead
    if((Wait-TestWorker 1000) -ne $active){throw 'Prewarm unavailable after returning to Balanced'}
    $borrowed=[Diagnostics.Process]::GetProcessById($active)
    [void]$borrowed.Handle
}finally{$api.Dispose()}
Assert-Exited $borrowed
if([IO.Directory]::Exists($testHome) -or [IO.Directory]::GetFileSystemEntries($run).Length -ne 1){throw 'Read created records'}
'Balanced reused warm process, shutdown released worker. No user records created.'
