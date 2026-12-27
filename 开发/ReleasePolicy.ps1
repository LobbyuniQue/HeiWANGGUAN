#requires -Version 5.1
# Used both before packing and after extracting a release.
param([Parameter(Mandatory)][Reflection.Assembly]$Assembly,[Parameter(Mandatory)]$Product)
$ErrorActionPreference='Stop'
if(!$Assembly.GetType('NetworkBackend') -or !$Assembly.GetType('CenterTransport') -or
   !$Assembly.GetType('NativeInventory') -or $Assembly.GetType('SampleBackend') -or
   $Assembly.GetType('SampleCenter')){throw 'Production network providers are required.'}
$policy=$Assembly.GetType('ValidationPolicy',$true)
if($policy.GetProperty('IsolatedBuild').GetValue($null) -ne $false -or
   $policy.GetProperty('WirelessWrites').GetValue($null) -ne $false -or
   $policy.GetProperty('RuleExecution').GetValue($null) -ne $Product.RuleExecution){
    throw 'The release feature policy does not match this version.'
}
if($policy.GetMethod('SupportsDriver').Invoke($null,@('unknown','other','none','0','*RSS')) -ne $false){
    throw 'An untested driver was granted write access.'
}

# Verify the compiled capability list, including mismatches. No device is changed.
$match=$policy.GetMethod('ApprovedDriver',[Reflection.BindingFlags]'Static,NonPublic')
if(!$match){throw 'Driver validation is absent.'}
$intel='PCI\VEN_8086&DEV_10D3&SUBSYS_07D015AD&REV_00\SAMPLE'
$vmx='PCI\VEN_15AD&DEV_07B0&SUBSYS_07B015AD&REV_01\SAMPLE'
$accepted=0
foreach($os in 19044,26300){
    foreach($card in $intel,$vmx){
        $isIntel=$card -ceq $intel
        $maker=if($isIntel){'Microsoft'}else{'Broadcom Inc.'}
        $driver=if(!$isIntel){'vmxnet3.sys'}elseif($os -eq 19044){'e1i65x64.sys'}else{'e1i68x64.sys'}
        $release=if(!$isIntel){'1.9.21.0'}elseif($os -eq 19044){'12.17.10.8'}else{'12.19.1.32'}
        foreach($property in '*RSS','*RscIPv4','*RscIPv6','*LsoV1IPv4','*LsoV2IPv4','*LsoV2IPv6','*NumRSSQueues','*RSS '){
            $ok=($property -cin '*RSS','*LsoV2IPv4','*LsoV2IPv6') -or
                (!$isIntel -and ($property -cin '*RscIPv4','*RscIPv6','*LsoV1IPv4'))
            $given=[object[]]@($os,$card,$maker,$driver,$release,$property)
            if($match.Invoke($null,$given) -ne $ok){throw "Unexpected driver support: $os / $driver / $property"}
            if(!$ok){continue}
            $accepted++
            foreach($k in 0..4){
                $bad=$given.Clone()
                if($k -eq 0){$bad[0]=$os+1}
                elseif($k -eq 1){$bad[1]=$card.Replace('15AD','0000')}
                else{$bad[$k]=$bad[$k]+'!'}
                if($match.Invoke($null,$bad)){throw "Unexpected hardware approval with changed field $k"}
            }
        }
    }
}
if($accepted -ne 18){throw 'Incorrect number of tested offload combinations.'}
$drivers=@(
  @("AdaptiveIFS", "*FlowControl", "MasterSlave", "*InterruptModeration", "ITR", "*IPChecksumOffloadIPv4", "*JumboPacket", "LogLinkStateEvent", "*PriorityVLANTag", "*SpeedDuplex", "*TCPChecksumOffloadIPv4", "*TCPChecksumOffloadIPv6", "*UDPChecksumOffloadIPv4", "*UDPChecksumOffloadIPv6", "WaitAutoNegComplete"),
  @("CoalSchemeMode", "*InterruptModeration", "*IPChecksumOffloadIPv4", "OffloadIpOptions", "OffloadVlanEncap", "OffloadTcpOptions", "*PriorityVLANTag", "*SpeedDuplex", "*TCPChecksumOffloadIPv4", "*TCPChecksumOffloadIPv6", "*UDPChecksumOffloadIPv4", "*UDPChecksumOffloadIPv6", "*WakeOnMagicPacket", "*WakeOnPattern", "EnableWakeOnLan")
)
foreach($os in 19044,26300){
    $vmxOptions=if($os -eq 26300){$drivers[1]+'*NdisPoll'}else{$drivers[1]}
    $intelFile=if($os -eq 19044){'e1i65x64.sys'}else{'e1i68x64.sys'}
    $intelVersion=if($os -eq 19044){'12.17.10.8'}else{'12.19.1.32'}
    foreach($field in @($drivers[0]+$drivers[1]+'*NdisPoll'+'UnlistedDriverOption'+'VlanId'+'*RssBaseProcNumber')){
        if($match.Invoke($null,@($os,$intel,'Microsoft',$intelFile,$intelVersion,$field)) -ne ($field -cin $drivers[0]) -or
           $match.Invoke($null,@($os,$vmx,'Broadcom Inc.','vmxnet3.sys','1.9.21.0',$field)) -ne ($field -cin $vmxOptions)){
            throw "Incorrect advanced-property policy: $os / $field"
        }
    }
}
