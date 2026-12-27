#requires -Version 5.1
# Only random HKCU test keys in an uncommitted transaction. No HKLM
# handle, no production Open-NsiKey, no netsh, no network configuration.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'BackupFixtures.ps1')
$ProgressPreference='SilentlyContinue'
$dev=Split-Path -Parent $PSScriptRoot
$batch=Join-Path (Split-Path -Parent $dev) '重置Windows网络.bat'
$payload=([IO.File]::ReadAllText($batch) -split '(?m)^#<NETWORK_RESET_PS>\r?\n',2)[1]
$t=$null; $e=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($payload,[ref]$t,[ref]$e)
if ($e.Count) { throw 'Batch syntax error' }
$defs=$ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]},$false)
foreach ($name in 'Get-NsiKeyPath','Get-NsiRules','Test-NsiGrant','Write-NsiDacl','Read-NsiDescriptor','Set-NsiDescriptor',
    'Save-NsiPlan','Restore-NsiPermission','Invoke-WithNsiPermission','Get-BackupNames',
    'Get-BackupDigest','Test-BackupIntegrity','Write-CapturedBackup','Test-NativeIssue','Test-NativeProof','ConvertFrom-AdvancedProxy','Assert-WinHttpScopes','Assert-BackupContent',
    'Complete-ResetBackup','Set-ResetStageCount','Write-Status','Initialize-NativeApi',
    'Write-ResetStage','Invoke-Step','Invoke-CheckedNative','Invoke-TracedNative','Convert-NativeLine',
    'Get-TcpIpSubsteps','Get-VerifiedIPv4Digest','Test-CompletedIPv4Output','Get-IPv4CompletionNote',
    'Save-RunResult','Test-IncompleteTrace','Format-TcpIpFindings') {
    $def=@($defs|Where-Object Name -CEQ $name)
    if ($def.Count -ne 1 -or $def[0].Extent.Text -match 'LocalMachine|Invoke-NetworkReset|Start-Process|\.OpenSubKey\(') {
        throw "Unexpected test dependency $name"
    }
    . ([scriptblock]::Create($def[0].Extent.Text))
}
Initialize-NativeApi
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Linq;
using System.Security.AccessControl;

public sealed class IsolatedNsiFixture : IDisposable {
    [DllImport("ktmw32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateTransaction(IntPtr a,IntPtr b,uint c,uint d,uint e,uint timeout,string description);
    [DllImport("ktmw32.dll",SetLastError=true)] static extern bool RollbackTransaction(IntPtr tx);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegCreateKeyTransactedW(IntPtr key,string subkey,int reserved,string cls,int options,int rights,IntPtr sa,out SafeRegistryHandle result,out int disposition,IntPtr tx,IntPtr extra);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegOpenKeyTransactedW(IntPtr key,string subkey,int options,int rights,out SafeRegistryHandle result,IntPtr tx,IntPtr extra);
    private static readonly IntPtr User=new IntPtr(unchecked((int)0x80000001));
    private readonly string path=@"Software\WindowsNetworkTool-Isolation-"+Guid.NewGuid().ToString("N");
    private IntPtr tx;
    public IsolatedNsiFixture() {
        tx=CreateTransaction(IntPtr.Zero,IntPtr.Zero,0,0,0,30000,"WindowsNetworkTool private ACL test");
        if(tx==IntPtr.Zero || tx==new IntPtr(-1))throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes {
        public int size;
        public IntPtr descriptor;
        public int inherit;
    }
    readonly System.Collections.Generic.List<string> names = new System.Collections.Generic.List<string>();
    public RegistryKey Create(byte[] initial) { return CreateAt(path,initial); }
    RegistryKey CreateAt(string name,byte[] initial) {
        SafeRegistryHandle key;
        int disposition;
        int err;
        var pin=GCHandle.Alloc(initial,GCHandleType.Pinned);
        var sa=new SecurityAttributes{size=Marshal.SizeOf(typeof(SecurityAttributes)),descriptor=pin.AddrOfPinnedObject()};
        var native=Marshal.AllocHGlobal(sa.size);
        try{
            Marshal.StructureToPtr(sa,native,false);
            err=RegCreateKeyTransactedW(User,name,0,null,0,0x60000,native,out key,out disposition,tx,IntPtr.Zero);
        }finally{Marshal.FreeHGlobal(native);pin.Free();}
        if(err!=0) throw new Win32Exception(err);
        if(disposition!=1) {key.Dispose();throw new InvalidOperationException("Fixture is not new.");}
        names.Add(name);
        return RegistryKey.FromHandle(key);
    }
    public RegistryKey Open(bool forWrite) {
        SafeRegistryHandle key;
        int err=RegOpenKeyTransactedW(User,path,0,forWrite?0x60000:0x20000,out key,tx,IntPtr.Zero);
        if(err!=0) throw new Win32Exception(err);
        return RegistryKey.FromHandle(key);
    }
    [DllImport("advapi32.dll",ExactSpelling=true)]
    static extern int RegSetKeySecurity(SafeRegistryHandle key, uint fields,byte[] descriptor);
    public static void SetAccess(RegistryKey key,byte[] descriptor) {
        int error=RegSetKeySecurity(key.Handle,4,descriptor);
        if(error!=0) throw new Win32Exception(error);
    }
    // A new key in a transaction can check subsequent opens against the
    // creation DACL even after RegGetKeySecurity observes the changed DACL.
    // Apply that exact descriptor to a fresh probe within this transaction
    // and ask the OS for the desired access. Nothing is committed.
    public int CheckAccess() {
        byte[] security;
        using (var current=Open(false))
            security=current.GetAccessControl().GetSecurityDescriptorBinaryForm();
        string probe=path+"-access-"+names.Count;
        var creation=(byte[])security.Clone();
        var descriptor=new RawSecurityDescriptor(security,0);
        if((descriptor.ControlFlags & ControlFlags.DiscretionaryAclAutoInherited)!=0) {
            // Request AI on creation. The registry consumes AR when applying it.
            descriptor.SetFlags(descriptor.ControlFlags | ControlFlags.DiscretionaryAclAutoInheritRequired);
            descriptor.GetBinaryForm(creation,0);
        }
        using(var key=CreateAt(probe,creation)) {
            var atCreation = new RawSecurityDescriptor(key.GetAccessControl().GetSecurityDescriptorBinaryForm(),0);
            if(!atCreation.Owner.Equals(descriptor.Owner) || !atCreation.Group.Equals(descriptor.Group)
               || !atCreation.DiscretionaryAcl.Cast<GenericAce>().SequenceEqual(descriptor.DiscretionaryAcl.Cast<GenericAce>()))
                throw new InvalidOperationException("Access probe owner, group or entries differ.");
            SetAccess(key,creation);
            var copy=key.GetAccessControl().GetSecurityDescriptorBinaryForm();
            if(!System.Linq.Enumerable.SequenceEqual(security,copy))
                throw new InvalidOperationException("Probe differs "+(int)descriptor.ControlFlags+" / "+(int)new RawSecurityDescriptor(copy,0).ControlFlags);
        }
        SafeRegistryHandle k;
        int result=RegOpenKeyTransactedW(User,probe,0,0x3001f,out k,tx,IntPtr.Zero);
        if(k!=null)k.Dispose();
        return result;
    }
    public void Dispose() {
        if(tx==IntPtr.Zero) return;
        try {
            if(!RollbackTransaction(tx)) throw new Win32Exception(Marshal.GetLastWin32Error());
        } finally { CloseHandle(tx); tx=IntPtr.Zero; }
        foreach(string name in names)
        using(RegistryKey leftover=Registry.CurrentUser.OpenSubKey(name,false)) {
            if(leftover!=null) throw new InvalidOperationException("Unexpected committed fixture.");
        }
    }
}
'@
function Get-TcpIpAuditEvidence { return @{Status='NO_MATCH';Note='fixture only'} }
function Invoke-TcpIpTraceWindow([scriptblock]$Action) { & $Action }
function Open-NsiKey([switch]$ForChange) {
    return $script:fixture.Open([bool]$ForChange)
}
function Set-FixtureInitial([bool]$AutoInherited) {
    $key=$null
    try {
        $base=if($AutoInherited){'D:PARAI(A;OICI;CCDCLCSWRPRC;;;WD)'}else{'D:P(A;OICI;CCDCLCSWRPRC;;;WD)'}
        $acl=[Security.AccessControl.RawSecurityDescriptor]::new($base)
        $bytes=[byte[]]::new($acl.BinaryLength)
        $acl.GetBinaryForm($bytes,0)
        $key=$script:fixture.Create($bytes)
        [IsolatedNsiFixture]::SetAccess($key,$bytes)
    } finally { if($key){$key.Dispose()} }
}
function Start-FixtureRun {
    $script:SelectedMode='deep'
    $script:CurrentSid='TEST'
    $script:ProxyVariables=@('HTTP_PROXY')
    $script:AdvancedBackupReady=$false
    $script:AdvancedProxySupported=$false
    $script:VerifiedBackup=$null
    $script:NsiResult=$null
    $script:NsiOriginal=$null
    $script:RunDirectory=Join-Path (Join-Path $dev 'test-results\运行明细\权限与重置') ('registry-'+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($RunDirectory)
    $script:LogFile=Join-Path $RunDirectory 'reset.log'
    foreach ($name in (Get-BackupNames 'deep' $false)) {
        $data=Get-SampleText $name
        if ($name -eq 'proxy-before.json') {
            $scope=@{HTTP_PROXY=$null}
            $data=@{UserSid='TEST';Mode='deep';WindowsDefaultUserProxy=@{Flags=1};WinHttpScopes=New-SampleScopes
                ProxyEnvironment=@{User=$scope;Machine=$scope;Process=$scope}}|ConvertTo-Json -Depth 6
        }
        Write-CapturedBackup $name ([pscustomobject]@{Code=0;Text=$data})
    }
    Save-NsiPlan 6>$null
    Complete-ResetBackup 6>$null
    if (!$script:VerifiedBackup.Nsi26) { throw 'Expected protected admin-owned test descriptor was not recognized' }
}

foreach ($auto in $false,$true) {
    $script:fixture=[IsolatedNsiFixture]::new()
    try {
        Set-FixtureInitial $auto
        $expected=if($auto){'O:BAD:PAI(A;OICI;CCDCLCSWRPRC;;;WD)'}else{'O:BAD:P(A;OICI;CCDCLCSWRPRC;;;WD)'}
        if ((Read-NsiDescriptor) -cne $expected) { throw 'Fixture requires an administrator token with Administrators as default owner.' }
        $denied=$fixture.CheckAccess()
        if ($denied -ne 5) { throw "Fixture should deny DELETE before the change (Win32 $denied)" }
        foreach ($failure in $false,$true) {
            Start-FixtureRun
            $script:called=0
            $script:access=$null
            $errorSeen=$null
            try {
                Invoke-WithNsiPermission {
                    $script:called++
                    $script:access=$script:fixture.CheckAccess()
                    if ($script:access -ne 0) { throw 'Required access was not granted' }
                    if ((Read-NsiDescriptor) -cne ($expected+'(A;;SD;;;BA)')) { throw 'Unexpected temporary descriptor' }
                    if ($failure) {throw 'fixture error'}
                } 6>$null
            } catch { $errorSeen=$_.Exception.Message }
            if ($failure -and $errorSeen -cne 'fixture error') { throw "Original failure lost. $errorSeen" }
            if (!$failure -and $errorSeen) { throw $errorSeen }
            if ($called -ne 1 -or $null -eq $access -or $access -ne 0) {throw 'Action did not run exactly once with the required access'}
            if (!$NsiResult.Verified -or $NsiResult.Status -ne 'RESTORED' -or
                (Read-NsiDescriptor) -cne $expected -or $fixture.CheckAccess() -ne 5) { throw 'ACL did not round-trip' }
            "Registry ACL round-trip OK. AI=$auto, command failure=$failure, fresh identical ACL opens 5 -> 0 -> 5, callbacks=$called"
        }
        # Run the production dispatch / PID / status path with a harmless echo
        # child. The controlled stand-in cannot invoke any network command.
        Start-FixtureRun
        $script:Steps=New-Object 'System.Collections.Generic.List[object]'
        $script:TraceRequested=$false
        $script:TraceEvidence=$null
        $echo=Join-Path ([Environment]::SystemDirectory) 'cmd.exe'
        $ipLog=Join-Path $RunDirectory 'tcpip-reset.log'
        $status=Invoke-Step '重置 TCP/IP 协议栈' {
            Invoke-CheckedNative $echo @('/d','/v:off','/c','echo','Resetting Interface, OK!') -TcpIpLogPath $ipLog
        } 6>&1 | Out-String -Width 2048
        Save-RunResult
        $summary=[IO.File]::ReadAllText((Join-Path $RunDirectory 'result.json')) | ConvertFrom-Json
        $command=$summary.Steps[0].Command
        # A single echo row is intentionally incomplete, even with exit 0.
        if ($summary.Outcome -ne 'WITH_ERRORS' -or $summary.Steps.Count -ne 1 -or $summary.Steps[0].Status -ne 'UNVERIFIED' -or
            !$status.Contains('[未核实]') -or $summary.FailedSteps -ne 1 -or
            !$command.ProcessId -or $command.ExitCode -ne 0 -or $command.Substeps.Total -ne 1 -or
            !$status.Contains('[IPv4] Resetting Interface, OK!') -or !$summary.NsiPermission.Verified -or
            (Read-NsiDescriptor) -cne $expected -or $fixture.CheckAccess() -ne 5) { throw "Echo path failed. $status" }
        "Receipt and live progress OK. AI=$auto, one incomplete echo rejected, access restored."
    } finally {
        $fixture.Dispose()
        'Transaction rolled back. Test and probe keys verified absent.'
    }
}
