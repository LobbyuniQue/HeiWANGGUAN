#requires -Version 5.1
# Exercises only this process's own temporary loopback listeners and synthetic questions.
# No DNS configuration change, machine-wide trust settings or external traffic.
[CmdletBinding()]
param([switch]$Development,[string]$LegacyFile)
$ErrorActionPreference='Stop'
$wnt=& (Join-Path (Split-Path -Parent $PSScriptRoot) 'Product.ps1')
$project=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if($LegacyFile -and $Development){throw 'Choose current build or a legacy EXE.'}
if($LegacyFile){
    if((Get-FileHash -LiteralPath $LegacyFile).Hash -cne '54FBD5590945F86B7998F9D30202937739105C0CAB164C851FDF7F5928B0078C'){throw 'Unexpected reference EXE.'}
    $assembly=[Reflection.Assembly]::LoadFrom($LegacyFile)
    if($assembly.GetName().Version.ToString() -ne '3.0.0.0'){throw 'Wrong reference version.'}
}else{
    $assembly=[Reflection.Assembly]::LoadFrom((Join-Path $project '开发\build\HeiWANGGUAN.exe'))
    if($assembly.GetName().Version.ToString() -ne $wnt.FileVersion -or (Get-Item -LiteralPath $assembly.Location).VersionInfo.ProductVersion -ne $wnt.Version){throw 'Build this release first.'}
}
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$dns=$assembly.GetType('DnsPacket',$true)
$quality=$assembly.GetType('QualityMeasure',$true)
$query=$dns.GetMethod('Query',$flags)
$exchange=$dns.GetMethod('Exchange',$flags)
$none=[Threading.CancellationToken]::None
function Read-ExactBytes($Stream,[int]$Length){
    $bytes=[byte[]]::new($Length);$pos=0
    while($pos -lt $length){
        $n=$Stream.Read($bytes,$pos,$length-$pos)
        if(!$n){throw 'Unexpected end of loopback stream.'}
        $pos+=$n
    }
    return ,$bytes
}
function Assert-Question([byte[]]$Expected,[byte[]]$Actual,[Net.IPEndPoint]$Peer){
    if(![ipaddress]::IsLoopback($Peer.Address) -or [Convert]::ToBase64String($Expected) -cne [Convert]::ToBase64String($Actual)){
        throw 'Unexpected local peer or query. Sending no response.'
    }
}
$server=[ipaddress]::Loopback
if(![ipaddress]::IsLoopback($server)){throw 'Local test only.'}
# The UI uses port 53. This fixture never needs to occupy a system DNS port.
$ep=[Net.IPEndPoint]::new($server,0)
$udp=[Net.Sockets.UdpClient]::new($server.AddressFamily)
$tcp=[Net.Sockets.TcpListener]::new($ep)
try{
    $tcp.ExclusiveAddressUse=$true;$tcp.Start(1)
    $ep=$tcp.LocalEndpoint
    $udp.ExclusiveAddressUse=$true;$udp.Client.ReceiveTimeout=3000
    $udp.Client.Bind($ep)
    foreach($case in 'UDP','TCP','Cancel','Timeout'){
        $ct=[Threading.CancellationTokenSource]::new()
        try{
            $type=if($case -eq 'UDP'){'A'}else{'AAAA'}
            $q=$query.Invoke($null,@('resolver.example.invalid',$type))
            $job=$exchange.Invoke($null,@($ep,$q,$ct.Token))
            $remote=[Net.IPEndPoint]::new([ipaddress]::Loopback,0)
            try{$got=$udp.Receive([ref]$remote)}
            catch{
                if($job.IsCompleted){[void]$job.GetAwaiter().GetResult()}
                throw
            }
            Assert-Question $q $got $remote
            if($case -eq 'Cancel' -or $case -eq 'Timeout'){
                $timer=[Diagnostics.Stopwatch]::StartNew()
                if($case -eq 'Cancel'){$ct.Cancel()}
                $caught=$null
                try{[void]$job.GetAwaiter().GetResult()}catch{$caught=$_.Exception.GetBaseException()}
                if(($case -eq 'Cancel' -and $caught -isnot [OperationCanceledException]) -or
                   ($case -eq 'Timeout' -and $caught -isnot [TimeoutException])){throw "Expected $case, got $caught"}
                "$case observed at $($timer.ElapsedMilliseconds) ms after receipt."
                continue
            }
            $got[2]=129;$got[3]=128;$got[7]=1
            if($case -eq 'UDP'){
                $reply=[byte[]]($got+@(192,12,0,1,0,1,0,0,0,60,0,4,192,0,2,123))
                [void]$udp.Send($reply,$reply.Length,$remote)
                if($job.GetAwaiter().GetResult() -cne '192.0.2.123'){throw 'UDP A mismatch.'}
                'IPv4 loopback UDP A passed.'
            }else{
                $got[2]=131;$got[7]=0
                [void]$udp.Send($got,$got.Length,$remote)
                if(!$tcp.Server.Poll(3000000,[Net.Sockets.SelectMode]::SelectRead)){throw 'No retry after TC flag.'}
                $client=$tcp.AcceptTcpClient()
                try{
                    $stream=$client.GetStream();$stream.ReadTimeout=2000;$stream.WriteTimeout=2000
                    $header=Read-ExactBytes $stream 2
                    if(($header[0]*256+$header[1]) -ne $q.Length){throw 'Query size mismatch.'}
                    $body=Read-ExactBytes $stream $q.Length
                    Assert-Question $q $body $client.Client.RemoteEndPoint
                    $body[2]=129;$body[3]=128;$body[7]=1
                    $answer=[ipaddress]'2001:db8::123'
                    $reply=[byte[]]($body+@(192,12,0,28,0,1,0,0,0,60,0,16)+$answer.GetAddressBytes())
                    $stream.WriteByte(0);$stream.WriteByte($reply.Length)
                    $stream.Write($reply,0,12);$stream.Write($reply,12,$reply.Length-12)
                    if($job.GetAwaiter().GetResult() -cne $answer.ToString()){throw 'TCP AAAA mismatch.'}
                    'Truncated UDP query retried over TCP, split AAAA response passed.'
                }finally{$client.Close()}
            }
        }finally{$ct.Cancel();$ct.Dispose()}
    }
}finally{$udp.Close();$tcp.Stop()}

# Only inspect the caller's own temporary loopback endpoints. Never print endpoint or process data.
$owner=$assembly.GetType('LocalEndpoint',$true)
$read=$owner.GetMethod('Read',$flags)
foreach($loop in [ipaddress]::Loopback,[ipaddress]::IPv6Loopback){
    $ep=[Net.IPEndPoint]::new($loop,0)
    $listener=[Net.Sockets.TcpListener]::new($ep)
    $datagram=[Net.Sockets.UdpClient]::new($loop.AddressFamily)
    $sender=[Net.Sockets.TcpClient]::new($loop.AddressFamily)
    $peer=$null
    try{
        $listener.ExclusiveAddressUse=$true;$listener.Start(1)
        $ep=$listener.LocalEndpoint
        $datagram.ExclusiveAddressUse=$true;$datagram.Client.Bind($ep)
        $states=@('Listen','Established','UDP')
        try{$sender.Connect($ep)}
        catch{
            $failure=$_.Exception.GetBaseException()
            if($loop -ne [ipaddress]::IPv6Loopback -or $failure -isnot [Net.Sockets.SocketException] -or $failure.SocketErrorCode -ne 'AccessDenied'){throw}
            Write-Warning 'OS denied a local ::1 TCP connect. IPv6 Established is UNVERIFIED. Checking bound TCP listener and UDP socket only.'
            $states=@('Listen','UDP')
        }
        if($sender.Connected){$peer=$listener.AcceptTcpClient()}
        $own=@($read.Invoke($null,@($false,$none,$false))|Where-Object {$_.Pid -eq $PID -and $_.Port -eq $ep.Port -and $_.Local -ceq $loop.ToString()})
        foreach($state in $states){
            $exact=@($own|Where-Object State -ceq $state)
            if($exact.Count -ne 1 -or $exact[0].Program -ine [IO.Path]::GetFileName([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName)){
                throw "Missing owner or incorrect connection state for $($loop.AddressFamily) $state"
            }
            if($state -ceq 'Established' -and $exact[0].Remote -cne $sender.Client.LocalEndPoint.ToString()){throw 'Wrong peer endianness.'}
        }
        $subset=@($read.Invoke($null,@($false,$none,$true))|Where-Object {$_.Pid -eq $PID -and $_.Port -eq $ep.Port -and $_.Local -ceq $loop.ToString()})
        if($subset.Count -ne 1 -or $subset[0].State -cne 'Listen'){throw 'Listener-only owner filter leaked another endpoint.'}
        "Confirmed local $($loop.AddressFamily) $($states -join ', '), program and owner PID."
    }finally{
        if($peer){$peer.Close()}
        $sender.Close();$datagram.Close();$listener.Stop()
    }
}
# Ensure a denied/unreachable first candidate cannot block the next address family.
$local=[Net.Sockets.TcpListener]::new([ipaddress]::Loopback,0)
$block=[Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetworkV6,[Net.Sockets.SocketType]::Stream,[Net.Sockets.ProtocolType]::Tcp)
try{
    $local.ExclusiveAddressUse=$true;$local.Start(1)
    $block.DualMode=$false;$block.ExclusiveAddressUse=$true
    $block.Bind([Net.IPEndPoint]::new([ipaddress]::IPv6Loopback,$local.LocalEndpoint.Port))
    $choices=[ipaddress[]]@([ipaddress]::IPv6Loopback,[ipaddress]::Loopback)
    $attempt=$dns.GetMethod('ConnectResolver',$flags).Invoke($null,@($choices,$local.LocalEndpoint.Port,[Diagnostics.Stopwatch]::StartNew(),4400,$none))
    $socket=$attempt.GetAwaiter().GetResult()
    try{
        if(!$local.Server.Poll(1000000,[Net.Sockets.SelectMode]::SelectRead)){throw 'Family retry did not reach the local listener.'}
        $peer=$local.AcceptTcpClient()
        try{
            if($socket.Client.AddressFamily -ne 'InterNetwork' -or $socket.Client.RemoteEndPoint.ToString() -ne $local.LocalEndpoint.ToString()){
                throw 'Wrong fallback peer.'
            }
        }finally{$peer.Close()}
    }finally{$socket.Close()}
    'DoT TCP candidate fallback from unavailable ::1 to owned IPv4 listener passed.'
    $question=$query.Invoke($null,@('resolver.example.invalid','AAAA'))
    $secure=$dns.GetMethod('SendQuery',$flags).Invoke($null,@($local.LocalEndpoint,'DoT','resolver.example.invalid',$question,$none))
    if(!$local.Server.Poll(2000000,[Net.Sockets.SelectMode]::SelectRead)){throw 'No TLS connection.'}
    $peer=$local.AcceptTcpClient()
    try{
        $stream=$peer.GetStream();$stream.ReadTimeout=2200
        $header=Read-ExactBytes $stream 5
        if($header[0] -ne 22 -or $header[1] -ne 3){throw 'DoT did not start with a TLS handshake.'}
        $hello=Read-ExactBytes $stream ($header[3]*256+$header[4])
        if($hello[0] -ne 1 -or ![Text.Encoding]::ASCII.GetString($hello).Contains('resolver.example.invalid')){throw 'DoT server name missing from ClientHello.'}
    }finally{$peer.Close()}
    $failure=$null
    try{[void]$secure.GetAwaiter().GetResult()}catch{$failure=$_.Exception.GetBaseException()}
    if(!$failure -or $local.Server.Poll(150000,[Net.Sockets.SelectMode]::SelectRead)){throw 'Unexpected DoT success or retry after broken TLS handshake.'}
    'DoT sent a TLS ClientHello with the expected server name. Incomplete TLS was rejected without a plaintext retry.'
}finally{$block.Close();$local.Stop()}
# Verify DoH wire format against a local HTTP fixture. TLS trust is never overridden here.
$http=[Net.Sockets.TcpListener]::new([ipaddress]::Loopback,0)
$http.ExclusiveAddressUse=$true;$http.Start(1)
try{
    $url='http://127.0.0.1:'+$http.LocalEndpoint.Port+'/dns-query'
    $request=[Net.WebRequest]::CreateHttp($url)
    $request.Proxy=$null;$request.ServicePoint.Expect100Continue=$false
    $q=$query.Invoke($null,@('resolver.example.invalid','A'))
    $job=$dns.GetMethod('PostMessage',$flags).Invoke($null,@($request,$q,$none))
    if(!$http.Server.Poll(4000000,[Net.Sockets.SelectMode]::SelectRead)){throw 'Missing local HTTP request'}
    $connection=$http.AcceptTcpClient()
    try{
        $pipe=$connection.GetStream();$pipe.ReadTimeout=2500
        $crlf=[string][char]13+[char]10
        $head=''
        while(!$head.EndsWith($crlf+$crlf)){
            $b=$pipe.ReadByte()
            if($b -lt 0 -or $head.Length -gt 8192){throw 'Invalid HTTP header'}
            $head+=[char]$b
        }
        if($head -notmatch '^POST /dns-query HTTP/' -or $head -notmatch 'Content-Type: application/dns-message' -or
            $head -notmatch 'Accept: application/dns-message' -or $head -match 'Authorization:|Cookie:'){throw 'Unexpected DoH POST headers'}
        Assert-Question $q (Read-ExactBytes $pipe $q.Length) $connection.Client.RemoteEndPoint
        $data=[byte[]]($q+@(192,12,0,1,0,1,0,0,0,60,0,4,192,0,2,100))
        $data[2]=129;$data[3]=128;$data[7]=1
        $status=[Text.Encoding]::ASCII.GetBytes(('HTTP/1.1 200 OK','Content-Type: application/dns-message',('Content-Length: '+$data.Length),'Connection: close','','') -join $crlf)
        $pipe.Write($status,0,$status.Length);$pipe.Write($data,0,$data.Length)
        $payload=$job.GetAwaiter().GetResult()
        if([Convert]::ToBase64String($payload) -cne [Convert]::ToBase64String($data)){throw 'Unexpected DoH message body.'}
        'DoH POST and wire-format body verified over a local HTTP fixture only.'
    }finally{$connection.Close()}
}finally{$http.Stop();$request.Abort()}

foreach($ip in [ipaddress]::Loopback,[ipaddress]::IPv6Loopback){
    $ping=[Net.NetworkInformation.Ping]::new()
    $available=$false
    try{$available=$ping.Send($ip,1000).Status -eq 'Success'}
    catch [Net.NetworkInformation.PingException] {$available=$false}
    finally{$ping.Dispose()}
    $probe=$quality.GetMethod('Packets',$flags).Invoke($null,@($ip,4,$none))
    $status=$probe.GetAwaiter().GetResult()
    if(!$available){
        if(!$status.Contains('丢包 4/4')){throw 'Inconsistent loopback status.'}
        "$($ip.AddressFamily) echo unavailable in system baseline and application. No success claimed."
        continue
    }
    if(!$status.Contains('丢包 0/4')){throw 'Local echo not verified.'}
    "Loopback $($ip.AddressFamily) 4/4 echoes OK."
}
$df=$quality.GetMethod('ProbeMtu',$flags).Invoke($null,@([ipaddress]::Loopback,$none))
if(!$df.GetAwaiter().GetResult().Contains('1500')){throw 'Local DF test not confirmed.'}
'IPv4 loopback DF 1500 passed. No external traffic.'
