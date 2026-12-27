# Stand-ins for command output. These contain no machine-specific data.
function New-SampleScopes {
    $values=@{WinHttpSettings=@{Present=$false;Binary=$null};DefaultConnectionSettings=@{Present=$true;Binary='AAAAAAAAAAAAAAAAAAAAAA=='}}
    return @{User=$values;Machine=$values}
}
function Get-SampleText([string]$Name) {
    $nl=[Environment]::NewLine
    switch ($Name) {
        'ipconfig-before.txt' { return (@('Windows IP Configuration','    Name . . . : TEST','    Routing . . . : No') -join $nl) }
        'ipv4-before.txt' { return (@('pushd interface ipv4','set interface interface=7 metric=4','popd') -join $nl) }
        'ipv6-before.txt' { return (@('pushd interface ipv6','reset','popd','pushd interface isatap','popd','pushd interface 6to4','reset','popd') -join $nl) }
        'winhttp-before.txt' { return (@('pushd winhttp','reset proxy','popd') -join $nl) }
        'winhttp-advanced-before.txt' { return '{"ProxyIsEnabled":false,"AutoConfigIsEnabled":false,"AutoDetect":false,"PerUserProxySettings":true}' }
    }
}
