# SPDX-License-Identifier: GPL-2.0-or-later
# Test fixture only. Run in elevated Windows PowerShell inside the disposable guest.
param([ValidateSet('full','stale','watch','remove','recover','safe','verify','update','resume',
                    'admin','stress','revision','major','continue','unknown','auto','damage','interrupt',
                    'once','spent','broken','safechange','damagedsafe','solo','profile','personal',
                    'ownerprep','owner','ownerremove','ownersafe','ownerverify',
                    'ownerplan','ownermenu','ownerreset','ownercrash','ownerplain','ownerpolicy','ownerlockcheck',
                    'ownerlockreset','ownerlockrecover',
                    'owneralways','owneroff','ownerpower','ownerhybrid','ownerend','ownerchange','ownerrecover',
                    'ownerlogoff','ownerlogon','ownerlogcold','ownerlogend',
                    'ownerupgrade','ownerrevision','ownermajor','ownerarsopause')][string]$Case='full',
      [switch]$Restart, [switch]$UpgradeNotice, [switch]$PauseTrial, [switch]$EventLogDependency,
      [switch]$TraceWinlogon)
if ($TraceWinlogon -and $Case -ne 'ownercrash') { throw 'Use ownercrash for the Winlogon diagnostic' }
if ($EventLogDependency -and $Case -ne 'ownercrash') { throw 'Use ownercrash for the Event Log comparison' }
if ($UpgradeNotice -and $Case -ne 'ownerarsopause') { throw 'Use ownerarsopause for the notice upgrade' }
if ($PauseTrial -and $Case -notin 'ownerplan','ownerremove') { throw 'Use ownerplan or ownerremove for a paused trial' }
$ErrorActionPreference='Stop'
$renamed=$Case -like 'owner*' -and $Case -ne 'ownerprep'
$expectedMachine=if ($renamed) { 'DeskTrial' } else { 'HomeLab' }
$expectedAdmin=if ($renamed) { 'DeskOwner' } else { 'LabUser' }
if ($env:COMPUTERNAME -ne $expectedMachine -or $env:USERNAME -ne $expectedAdmin -or
    -not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator) -or
    (Get-CimInstance Win32_ComputerSystemProduct).IdentifyingNumber -ne 'QemuLabEB922571' -or
    -not ((Get-CimInstance Win32_DiskDrive).Model -match 'QEMU')) { throw 'Wrong guest' }
Add-Type -AssemblyName System.Windows.Forms
$assembly=[Reflection.Assembly]::LoadFrom("$PSScriptRoot\Manager.exe")
$assembly.GetType('GuestSetup').GetMethod('CheckGuest',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,$null)
$dir='C:\Program Files\ArsoLab'
$data=Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Always Locked Autologin'
$legacyVault="$dir\Store\seat.bin"
$vault=if ($renamed) { "$data\seat.bin" } else { $legacyVault }
$probe='C:\Program Files\HomeLabProbes'
$startup=[Environment]::GetFolderPath('CommonStartup')
$policy='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$cls='{9A4F6C37-4699-4D70-8215-6F5097CD3F2A}'
$testName=if ($renamed) { $expectedAdmin } else { 'TestDesk' }
$config='HKLM:\SOFTWARE\HomeRecoveryLab'
$enrolling=$Case -in 'owner','ownerplan','ownermenu','ownerreset','ownerplain','ownerpolicy','owneralways',
                     'ownerlogoff','ownerlogon','ownerarsopause','ownercrash','ownerlockcheck','ownerlockreset'
$historyLog='Microsoft-Windows-LSA/Operational'
$preference='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\UserARSO\' +
            [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
function Read-OptOut {
    (Get-ItemProperty -LiteralPath $preference -ErrorAction SilentlyContinue).OptOut
}
function Report([string]$message) {
    $port=[IO.Ports.SerialPort]::new('COM1',9600)
    try {
        for ($i=0;$i -lt 12;$i++) {
            try { $port.Open();$port.WriteLine("$(Get-Date -Format s) QA $message");break }
            catch { Start-Sleep -Milliseconds 120 } finally { $port.Close() }
        }
    } finally { $port.Dispose() }
    Write-Host $message
}
function Require([bool]$ok,[string]$reason) { if (!$ok) { throw $reason } }
function Snapshot {
    $p=Get-ItemProperty $policy
    $root=[Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry64')
    $key=$root.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon')
    try {
        $name='ForceAutoLockOnLogon'
        $request=if ($key.GetValueNames() -contains $name) {
            [ordered]@{kind=$key.GetValueKind($name).ToString();value=$key.GetValue($name,$null,'DoNotExpandEnvironmentNames')}
        }
    } finally { if ($key) { $key.Dispose() }; $root.Dispose() }
    [ordered]@{
        windowsLock=$request
        lsa=(Get-WinEvent -ListLog $historyLog).IsEnabled
        sync=$p.RunLogonScriptSync
        arso=$p.DisableAutomaticRestartSignOn
        service=[bool](Get-Service BenchWatch -ErrorAction SilentlyContinue)
        share=[bool](Get-SmbShare NETLOGON -ErrorAction SilentlyContinue)
        provider=(Test-Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$cls")
        com=(Test-Path "HKLM:\SOFTWARE\Classes\CLSID\$cls")
        keys=(Test-Path 'HKLM:\SOFTWARE\HomeRecoveryLab')
        directory=(Test-Path $dir)
        sid=(Get-LocalUser $testName).SID.Value
        script=([ADSI]"WinNT://$env:COMPUTERNAME/$testName,user").LoginScript.Value
        folders=@('Repl','Repl\Import','Repl\Imports','Repl\Import\Scripts','Repl\Imports\Scripts') |
            Where-Object { Test-Path "$env:SystemRoot\System32\$_" }
        startup=@(Get-ChildItem -LiteralPath $startup -File -Force |
            ForEach-Object { $_.Name + (Get-FileHash -LiteralPath $_.FullName).Hash })
    } | ConvertTo-Json -Compress
}
function Pump([int]$ms) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 }
    while ($timer.ElapsedMilliseconds -lt $ms)
}
function Press([string]$button,[string]$value='') {
    $controls=$form.Controls
    if ($value) { $controls['password'].Text=$value }
    Require ($controls[$button].Enabled -and $controls[$button].Visible) "Unavailable $button"
    $controls[$button].PerformClick()
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do { Pump 120 } while (!$form.Enabled -and $timer.Elapsed.TotalSeconds -lt 100)
    Require ($form.Enabled -and !$form.IsDisposed) "Timeout $button"
    Require (!$controls['password'].TextLength) 'Password was retained'
    Report "$button $($controls['status'].Text) / $($controls['feedback'].Text)"
}
function New-TestPassword { 'Qe!' + [guid]::NewGuid().ToString('N') + '9' + [char]0xE9 }
function Test-LockPolicyConflict([bool]$installed) {
    # Use a zero of the wrong type. Never turn off workstation locking.
    $path='Software\Microsoft\Windows\CurrentVersion\Policies\System'
    $name='DisableLockWorkstation'
    $key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($path)
    try {
        Require ($key.GetValueNames() -notcontains $name) 'Need an unconfigured account lock policy'
        $key.SetValue($name,'0',[Microsoft.Win32.RegistryValueKind]::String)
        try {
            if ($installed) {
                # The service must act without any further manager interaction.
                $deadline=[Diagnostics.Stopwatch]::StartNew()
                while (!(Test-Path "$dir\paused") -and $deadline.Elapsed.TotalSeconds -lt 15) { Pump 200 }
                Require ((Test-Path "$dir\paused") -and !(Test-Path "$dir\armed") -and
                         (Test-Path $vault) -and (Read-OptOut) -eq 0) 'Service did not pause fallback'
                Report 'PASS service paused fallback before Save changes'
            }
            # The manager opened before the change. Submit must check again.
            if ($installed) { Press primary } else { Press secondary (New-TestPassword) }
            Require ($ui['status'].Text -eq 'Check Windows lock settings' -and
                     $ui['feedback'].Text -like 'Cannot check whether Windows*' -and
                     !$ui['password'].Visible -and !$ui['primary'].Visible -and !$ui['secondary'].Visible -and
                     $ui['remove'].Visible -eq $installed -and $ui['disable'].Visible -eq $installed) 'Lock policy controls'
            if ($installed) {
                Require ((Test-Path "$dir\paused") -and !(Test-Path "$dir\armed")) 'Save rearmed fallback'
                Require ($ui['help'].Text -like '*Choose Disable*') 'Missing recovery guidance'
                $key.DeleteValue($name)
                Pump 1800
                Require ((Test-Path "$dir\paused") -and !(Test-Path "$dir\armed")) 'Policy removal rearmed fallback'
                if ($Case -eq 'ownerlockreset') {
                    $key.Flush()
                    Require ($key.GetValueNames() -notcontains $name) 'Policy still present'
                    Report 'PASS policy removed while fallback stayed paused'
                    return
                }
                $key.SetValue($name,'0',[Microsoft.Win32.RegistryValueKind]::String)
                Press disable
                Require (!(Test-Path $vault) -and !(Test-Path "$dir\armed") -and
                         !(Test-Path "$dir\paused") -and (Read-OptOut) -eq 1) 'Disable failed'
                Remove-Manager
            } else {
                Require ($originalOptOut -eq (Read-OptOut) -and !(Test-Path $data)) 'Unexpected enrollment'
            }
            Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Lock check changed settings'
            Require ($key.GetValueKind($name) -eq 'String' -and $key.GetValue($name) -eq '0') 'Lock policy changed'
            Report "PASS lock policy refusal installed=$installed"
        } finally { $key.DeleteValue($name,$false) }
    } finally { $key.Dispose() }
}
function Read-TestPassword {
    Report 'Waiting for masked disposable account password'
    $inputSecret=Read-Host 'Disposable test password' -AsSecureString
    try { $value=[Net.NetworkCredential]::new('', $inputSecret).Password }
    finally { $inputSecret.Dispose() }
    Require ($value -match '^[0-9]{18}$') 'Expected a disposable 18 digit password'
    return $value
}
function Change-TestPassword {
    $secret=New-TestPassword
    $secure=ConvertTo-SecureString $secret -AsPlainText -Force
    try { Set-LocalUser -Name $testName -Password $secure } finally { $secure.Dispose() }
    return $secret
}
function Check-Enabled([string]$path=$vault) {
    Require ((Get-Service BenchWatch).Status -eq 'Running' -and (Test-Path "$dir\armed") -and
             (Test-Path $path)) 'Expected active installation'
    if ($renamed -and $path -eq $vault) {
        $acl=Get-Acl -LiteralPath $data
        $allowed=@($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
            ForEach-Object { $_.IdentityReference.Value } | Sort-Object)
        Require ($acl.AreAccessRulesProtected -and ($allowed -join ',') -eq 'S-1-5-18,S-1-5-32-544' -and
                 !(Test-Path $legacyVault) -and !(Test-Path "$vault.new")) 'Unexpected ProgramData storage'
    }
}
function Remove-Manager {
    $logging=(Get-WinEvent -ListLog $historyLog).IsEnabled
    Press remove
    Press secondary
    Require (Test-Path $dir) 'Cancel removed installation'
    Require ((Get-WinEvent -ListLog $historyLog).IsEnabled -eq $logging) 'Cancel changed the log'
    Press remove
    Press primary
    Require (!(Test-Path $dir) -and !(Get-Service BenchWatch -ErrorAction SilentlyContinue)) 'Uninstall failed'
    if ($renamed) { Require (!(Test-Path $data)) 'Password folder left after uninstall' }
}
function Install-Probes {
    New-Item -ItemType Directory -Path $probe | Out-Null
    foreach ($file in 'Gauge.exe','Check.exe') { Copy-Item -LiteralPath "$PSScriptRoot\$file" -Destination $probe }
    New-Service -Name BenchGauge -BinaryPathName ('"'+$probe+'\Gauge.exe"') -StartupType Automatic | Out-Null
    $link=(New-Object -ComObject WScript.Shell).CreateShortcut("$startup\HomeLabTest.lnk")
    $link.TargetPath="$probe\Check.exe";$link.Arguments='startup';$link.Save()
    New-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'HomeLabProbe' -PropertyType String -Value ('"'+$probe+'\Check.exe" run') | Out-Null
}
function Enable-WinlogonTrace {
    # This direct channel is confined to the disposable test disk. Verify the
    # guest manifest before assigning meanings to build-specific event IDs.
    $name='Microsoft-Windows-Winlogon/Diagnostic'
    $events=(Get-WinEvent -ListProvider Microsoft-Windows-Winlogon).Events
    foreach ($event in $events) {
        if ($event.Id -notin (6105..6115)) { continue }
        $task=if ($event.Id -le 6107) { 'Unlock' } elseif ($event.Id -le 6112) { 'Logon' } else { 'Lock' }
        $opcode=if ($event.Id -in 6105,6108,6113) { 'win:Start' } else { 'win:Stop' }
        Require ($event.LogLink.LogName -eq $name -and $event.Task.Name -eq $task -and
                 $event.Opcode.Name -eq $opcode) 'Unexpected Winlogon event definition'
    }
    Require (@($events | Where-Object { $_.Id -in (6105..6115) } |
               Select-Object -ExpandProperty Id -Unique).Count -eq 11) 'Incomplete Winlogon manifest'
    $log=Get-WinEvent -ListLog $name -Force
    Require (!$log.IsEnabled -and $log.LogMode -eq 'Retain') 'Expected a fresh guest with diagnostics off and retention on'
    $enable=Start-Process -FilePath "$env:SystemRoot\System32\wevtutil.exe" -WindowStyle Hidden -Wait -PassThru `
        -ArgumentList 'sl',$name,'/e:true','/q:true'
    if ($enable.ExitCode) { Report "Winlogon channel enable error=$($enable.ExitCode)" }
    Require ($enable.ExitCode -eq 0) 'Could not enable Winlogon diagnostics'
    $log=Get-WinEvent -ListLog $name -Force
    Require ($log.IsEnabled -and $log.LogMode -eq 'Retain') 'Winlogon diagnostics unavailable'
    New-Item -ItemType File -Path "$probe\trace-winlogon" | Out-Null
    Report 'PASS guest Winlogon diagnostics enabled'
}
function Install-PersonalShortcut {
    # Create new shell links inside the guest. The app ID comes from the
    # Start menu entry. No host profile or shortcut is part of the image.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
public static class PersonalApp {
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int SHParseDisplayName(string name, IntPtr ctx, out IntPtr list, uint flags, IntPtr attrs);
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class Link {}
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink {
        void GetPath(); void GetIDList(); void SetIDList(IntPtr list);
    }
    [StructLayout(LayoutKind.Sequential)] struct Key { public Guid fmt; public int id; }
    [StructLayout(LayoutKind.Explicit, Size=24)] struct Value {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr text;
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Store {
        void GetCount(); void GetAt(); void GetValue(); void SetValue(ref Key key, ref Value value); void Commit();
    }
    public static void Register(string path, string id) {
        object file = new Link();
        ((IPersistFile)file).Load(path,2);
        var k = new Key {fmt=new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"),id=5};
        var v = new Value {vt=31,text=Marshal.StringToCoTaskMemUni(id)};
        try {
            ((Store)file).SetValue(ref k, ref v);
            ((Store)file).Commit();
            ((IPersistFile)file).Save(path,true);
        } finally { Marshal.FreeCoTaskMem(v.text); }
    }
    public static void Shortcut(string path,string id) {
        IntPtr list;
        Marshal.ThrowExceptionForHR(SHParseDisplayName(@"shell:AppsFolder\"+id,IntPtr.Zero,out list,0,IntPtr.Zero));
        try {
            object file = new Link();
            ((IShellLink)file).SetIDList(list);
            ((IPersistFile)file).Save(path,true);
        } finally { Marshal.FreeCoTaskMem(list); }
    }
}
'@
    $targetSid=(Get-LocalUser -Name $testName).SID.Value
    $profileDir=(Get-CimInstance Win32_UserProfile -Filter "SID='$targetSid' AND Loaded=FALSE").LocalPath
    Require ($profileDir -like "$env:SystemDrive\Users\TestDesk*") 'Wrong profile'
    $apps=Join-Path $profileDir 'AppData\Local\Programs'
    $folder=Join-Path $profileDir 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup'
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $disc=Get-Item 'D:\T3CODE.ZIP','E:\T3CODE.ZIP' -ErrorAction SilentlyContinue | Select-Object -First 1
    Require ($null -ne $disc) 'Missing application disc'
    Report 'Extracting application files to the disposable profile'
    [IO.Compression.ZipFile]::ExtractToDirectory($disc.FullName,$apps)
    $app=Get-Item "$apps\program\T3 Code (Beta).exe"
    $menu=Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'T3 Code (Beta).lnk'
    $id='com.t3tools.t3code'
    $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut($menu)
    $shortcut.TargetPath=$app.FullName
    $shortcut.WorkingDirectory=$app.DirectoryName
    $shortcut.Save()
    [PersonalApp]::Register($menu,$id)
    $personal=Join-Path $folder 'T3 Code.lnk'
    for ($i=0;$i -lt 12;$i++) {
        try { [PersonalApp]::Shortcut($personal,$id);break }
        catch { if($i -eq 11){throw};Start-Sleep -Seconds 2 }
    }
    $bytes=[IO.File]::ReadAllBytes($personal)
    Require (([guid]::new([byte[]]$bytes[82..97])) -eq '4234d49b-0245-4df3-b780-3893943456e1' -and
        !(Test-Path "$startup\T3 Code.lnk")) 'Expected an AppsFolder shortcut in personal Startup'
    Report "T3 Code $($app.VersionInfo.ProductVersion) personal Startup AppsFolder link created"
}
function Test-RemovalRecovery {
    # Break only files created by the manager in this disposable installation.
    Stop-Service BenchWatch
    Remove-Item -LiteralPath "$dir\Helper.exe","$dir\TestSid"
    # The vault ACL denies in-place writes even from the elevated test
    # account. Delete the disposable copy and substitute junk, as in setup.
    [IO.File]::Delete("$dir\Store\seat.bin")
    [IO.File]::WriteAllBytes("$dir\Store\seat.bin",[byte[]](17,42))
    $null=$form.GetType().GetMethod('RefreshState',[Reflection.BindingFlags]'Instance,NonPublic').Invoke($form,$null)
    Require ($ui['status'].Text -eq 'Removal needed') 'Missing components not recognized'
    if ($Case -in 'interrupt','stress') {
        # A sharing violation interrupts restoration after disarming and
        # removing the provider. Retry from a new manager instance.
        $held=[IO.File]::Open("$dir\RunLogonScriptSync",'Open','Read','None')
        try {
            Press remove
            Press primary
            Require ((Test-Path "$dir\journal") -and !(Test-Path "$dir\installed") -and
                     !(Test-Path "$dir\armed") -and !(Test-Path "$dir\Store\seat.bin") -and
                     !(Test-Path "HKLM:\SOFTWARE\Classes\CLSID\$cls")) 'Unexpected removal checkpoint'
            Report 'PASS interrupted removal disarmed and retained journal'
        } finally { $held.Dispose() }
        $form.Dispose()
        $script:form=[Activator]::CreateInstance($assembly.GetType('Manager'),$true)
        $form.Show()
    }
    Remove-Manager
    Require ((Snapshot) -eq $before) 'Recovery differs from baseline'
    Report 'PASS restored baseline despite missing helper, missing SID and corrupt vault'
}
function Invoke-GuestBootEditor([string]$arguments) {
    $start=[Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\bcdedit.exe",$arguments)
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true
    $child=[Diagnostics.Process]::Start($start)
    try {
        $output=$child.StandardOutput.ReadToEnd()
        $child.WaitForExit()
        Require ($child.ExitCode -eq 0) 'Could not prepare the disposable guest boot entry'
        return $output
    } finally { $child.Dispose() }
}
function Prepare-SafeBoot {
    # Keep the original loader untouched. Select a temporary copy once.
    $copy=Invoke-GuestBootEditor '/copy {current} /d "HomeLab removal test"'
    $id=[regex]::Match($copy,'\{[0-9a-fA-F-]{36}\}').Value
    Require ($id.Length -eq 38) 'No copied boot entry'
    $null=Invoke-GuestBootEditor "/set $id safeboot minimal"
    $null=Invoke-GuestBootEditor "/displayorder $id /remove"
    $null=Invoke-GuestBootEditor "/bootsequence $id"
}
try {
    Report "start $Case"
    if ($Case -eq 'ownerprep') {
        Require ($null -ne $assembly.GetType('OwnerTrial') -and !(Test-Path $dir) -and
                 !(Test-Path $probe)) 'Need fresh guest and current-account media'
        Rename-Computer -NewName DeskTrial -Force
        Rename-LocalUser -Name LabUser -NewName DeskOwner
        Report 'PASS ownerprep'
        Stop-Computer -Force
        return
    }
    if ($Case -in 'verify','ownerverify') {
        if ($Case -eq 'ownerverify') { Require ((Read-OptOut) -eq 1) 'Safe Mode removal left ARSO on' }
        Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Removal differs from baseline'
        Require (!(Get-ChildItem "$env:ProgramFiles\ArsoLab-*.old" -Force)) 'Retired file still present after reboot'
        Report 'PASS normal boot after removal restored baseline with no retired files'
        return
    }
    if ($Case -like 'owner*') {
        Require ($null -ne $assembly.GetType('OwnerTrial')) 'Use the current-account test drive'
        if ($enrolling -or ($Case -eq 'ownerupgrade' -and !(Test-Path $dir))) {
            Require (!(Test-Path $dir) -and !(Test-Path $probe)) 'Need fresh guest'
            if ($Case -in 'ownerlogoff','ownerlogon') {
                $enabled=$Case -eq 'ownerlogon'
                $log=Get-WinEvent -ListLog $historyLog
                try {
                    $log.IsEnabled=$enabled
                    $log.SaveChanges()
                } finally { $log.Dispose() }
                Require ((Get-WinEvent -ListLog $historyLog).IsEnabled -eq $enabled) 'Wrong initial log state'
                Report "LSA initial enabled=$enabled"
            }
            if ($Case -eq 'ownerpolicy') {
                New-ItemProperty $policy DisableAutomaticRestartSignOn -PropertyType DWord -Value 1 -Force | Out-Null
            }
            if ($Case -in 'ownermenu','ownerplan') {
                if (!(Test-Path $preference)) { New-Item $preference -Force | Out-Null }
                New-ItemProperty $preference OptOut -PropertyType DWord -Value ([int]($Case -eq 'ownermenu')) -Force | Out-Null
            }
            $originalOptOut=Read-OptOut
            Report "ARSO initial opt-out=[$originalOptOut]"
            Install-Probes
            [IO.File]::WriteAllText("$probe\baseline.json",(Snapshot))
            Copy-Item -LiteralPath "$PSScriptRoot\Manager.exe" -Destination "$env:SystemDrive\Manager.exe"
        }
    } elseif ($Case -eq 'personal') {
        Require (!(Test-Path $dir) -and (Test-Path "$probe\Gauge.exe") -and (Get-Service BenchGauge) -and
                 (Get-LocalUser $testName).Enabled) 'Prepare the profile fixture first'
        Install-PersonalShortcut
        New-Item "$probe\personal" -ItemType File | Out-Null
        $before=Snapshot
        [IO.File]::WriteAllText("$probe\baseline.json",$before)
        $password=Read-TestPassword
    } elseif ($Case -notin 'remove','recover','resume','spent','damagedsafe') {
        Require (!(Test-Path $dir) -and !(Test-Path $probe) -and !(Get-LocalUser $testName -EA SilentlyContinue)) 'Need fresh guest'
        $password=New-TestPassword
        if ($Case -in 'profile','solo') { $password=Read-TestPassword }
        $secure=ConvertTo-SecureString $password -AsPlainText -Force
        try { $user=New-LocalUser -Name $testName -Password $secure -PasswordNeverExpires } finally { $secure.Dispose() }
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user -ErrorAction SilentlyContinue
        if ($Case -in 'admin','profile') {
            Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $user
            Report 'TestDesk added to Administrators'
        }
        if ($Case -ne 'solo') { Install-Probes }
        else { New-Item -ItemType Directory -Path $probe | Out-Null }
        if ($Case -in 'once','profile') {
            New-ItemProperty $policy DisableAutomaticRestartSignOn -PropertyType DWord -Value 0 -Force | Out-Null
            Report 'Windows automatic restart sign-on allowed before setup'
        }
        if ($Case -eq 'profile') {
            Report 'PASS profile preparation. Sign in as TestDesk, set a disposable PIN and sign out.'
            return
        }
        if ($Case -eq 'admin' -and (Test-Path 'E:\T3CODE.ZIP')) {
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::ExtractToDirectory('E:\T3CODE.ZIP',$probe)
            $app=Get-Item "$probe\program\T3 Code (Beta).exe"
            $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut("$startup\T3 Code.lnk")
            $shortcut.TargetPath=$app.FullName
            $shortcut.WorkingDirectory=$app.DirectoryName
            $shortcut.Save()
            Report "T3 Code $($app.VersionInfo.ProductVersion) installed in guest"
        }
        $before=Snapshot
        [IO.File]::WriteAllText("$probe\baseline.json",$before)
        Report 'Existing account and Startup probes ready'
    }
    [Windows.Forms.Application]::EnableVisualStyles()
    if ($Case -eq 'ownerupgrade') {
        # Separate copy of the preceding Windows EXE, never linked into the product.
        $previous=[Reflection.Assembly]::LoadFile("$PSScriptRoot\Prior.exe")
        $form=[Activator]::CreateInstance($previous.GetType('Manager'),$true)
        $form.Show()
        $form.Activate()
        Pump 2000
        Require (!$form.Controls['updates'].Visible) 'Expected previous Windows build'
        if (!(Test-Path $dir)) {
            Require ($form.Controls['primary'].Text -eq 'Enable every boot') 'Cannot install previous version'
            Report 'PASS prior controls ready'
            $wait=[Diagnostics.Stopwatch]::StartNew()
            while ($form.Visible -and !(Test-Path "$dir\armed") -and $wait.Elapsed.TotalMinutes -lt 5) { Pump 500 }
            Pump 1500
        }
        Check-Enabled $legacyVault
        Require ($form.Controls['status'].Text -eq 'Enabled on every boot') 'Previous installation failed'
        $form.Dispose()
        Report 'PASS previous every-boot installation'
    }
    $initial=if ($UpgradeNotice) { [Reflection.Assembly]::LoadFile("$PSScriptRoot\Prior.exe") } else { $assembly }
    $form=[Activator]::CreateInstance($initial.GetType('Manager'),$true)
    $form.Show()
    $form.Activate()
    Pump 2500
    $ui=$form.Controls
    Report "opened $($ui['status'].Text)"
    if ($Case -in 'ownerupgrade','ownerrevision','ownermajor') {
        Require ($ui['updates'].Visible -and $ui['updates'].Items.Count -eq 4 -and
                 $ui['password'].Visible -and $ui['password'].UseSystemPasswordChar -and
                 $ui['disable'].Visible -and $ui['remove'].Visible -and
                 $ui['secondary'].Visible -and $ui['primary'].Visible -and
                 !$ui['account'].Enabled -and $ui['account'].Text -eq $testName) 'Missing settings'
        $settings=Get-ItemProperty $config
        $os=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        if ($Case -eq 'ownermajor') {
            Require ($ui['status'].Text -eq 'Automatic sign-in paused' -and
                     $ui['updates'].SelectedIndex -eq 1 -and $settings.CurrentBuild -ne $os.CurrentBuild -and
                     (Test-Path "$dir\paused") -and !(Test-Path "$dir\armed")) 'Expected major build pause'
            Report 'PASS major build paused'
            Pump 8000
            Press disable
            Require ($ui['status'].Text -eq 'Disabled' -and !(Test-Path $vault) -and
                     (Read-OptOut) -eq 1 -and (Get-Service BenchWatch).Status -eq 'Stopped') 'Disable failed'
            $password=Change-TestPassword
            Press secondary $password
            Require ($ui['status'].Text -eq 'One-boot trial ready' -and
                     $ui['updates'].SelectedIndex -eq 1 -and (Read-OptOut) -eq 0) 'Could not start trial'
            Press primary $password
            Check-Enabled
            Require ($ui['primary'].Text -eq 'Save changes') 'Could not enable every boot'
            $old=(Get-Item $vault).LastWriteTimeUtc
            $password=Change-TestPassword
            Press primary $password
            Check-Enabled
            Require ((Get-Item $vault).LastWriteTimeUtc -gt $old) 'Password was not replaced'
            Report 'PASS disable, trial, every boot and password replacement'
            $ui['updates'].SelectedIndex=3
            Press primary
            Require ((Get-ItemProperty $config).UpdateMode -eq 3) 'Uninstall choice not saved'
            # Simulate a revision change at service startup without editing Windows.
            Stop-Service BenchWatch
            Set-ItemProperty $config UBR ([int]$os.UBR - 1)
            Start-Service BenchWatch
            Pump 14000
            Require (!(Test-Path $dir) -and !(Test-Path $data) -and (Read-OptOut) -eq 1 -and
                     (Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Automatic removal failed'
            Report 'PASS automatic removal restored settings'
            $form.Dispose()
            New-Item -ItemType Directory -Path $data | Out-Null
            [IO.File]::WriteAllText($vault,'unrelated')
            $form=[Activator]::CreateInstance($assembly.GetType('Manager'),$true)
            $form.Show()
            Pump 1500
            Require ($form.Controls['status'].Text -eq 'Setup unavailable' -and
                     !$form.Controls['primary'].Visible -and [IO.File]::ReadAllText($vault) -eq 'unrelated' -and
                     !(Test-Path $dir)) 'Setup took over an existing directory'
            $form.Dispose()
            [IO.File]::Delete($vault)
            [IO.Directory]::Delete($data)
            Report 'PASS existing ProgramData directory left alone'
            $form=[Activator]::CreateInstance($assembly.GetType('Manager'),$true)
            $form.Show()
            Pump 1500
            $form.Controls['updates'].SelectedIndex=1
            Press primary $password
            Check-Enabled
            Require ((Get-ItemProperty $config).UpdateMode -eq 1) 'Fresh installation lost preference'
            Remove-Manager
            Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Uninstall changed settings'
            Report 'PASS fresh ProgramData setup and manual uninstall'
        } else {
            $beforeVault=if ($Case -eq 'ownerupgrade') { $legacyVault } else { $vault }
            Check-Enabled $beforeVault
            $action=if ($Case -eq 'ownerupgrade') { 'Update app' } else { 'Save changes' }
            Require ($ui['primary'].Text -eq $action -and
                     $ui['status'].Text -eq 'Enabled on every boot') 'Missing active controls'
            # Only SYSTEM can read the contents. Check metadata and exercise
            # the saved password on the following cold boot.
            $old=(Get-Item $beforeVault).LastWriteTimeUtc
            if ($Case -eq 'ownerupgrade') {
                Require ($ui['updates'].SelectedIndex -eq 0) 'Expected original policy'
                $ui['updates'].SelectedIndex=1
                Press primary (New-TestPassword)
                Require ($ui['feedback'].Text -like 'Windows rejected*' -and
                         (Get-ItemProperty $config).UpdateMode -eq 0 -and
                         (Get-Item $legacyVault).LastWriteTimeUtc -eq $old -and
                         !(Test-Path $data)) 'Wrong password changed installation'
                $choices=@(1)
            } else {
                Require ($settings.UpdateMode -eq 1 -and $settings.UBR -ne $os.UBR -and
                         $settings.CurrentBuild -eq $os.CurrentBuild -and
                         $settings.RecurringBoot[2] -eq '0') 'Unexpected revision result'
                Report 'PASS revision kept sign-in enabled'
                $choices=@(2,0,1)
            }
            foreach ($choice in $choices) {
                $ui['updates'].SelectedIndex=$choice
                Press primary
                Check-Enabled
                Require ($ui['primary'].Text -eq 'Save changes' -and
                         $ui['updates'].SelectedIndex -eq $choice -and (Get-ItemProperty $config).UpdateMode -eq $choice -and
                         (Get-Item $vault).LastWriteTimeUtc -eq $old -and (Read-OptOut) -eq 0) 'Save changed password or preference'
            }
            Report 'PASS saved major build preference without password'
            Pump 11000
            if ($Case -eq 'ownerupgrade') {
                Set-ItemProperty $config UBR ([int]$os.UBR - 1)
            } else {
                Set-ItemProperty $config CurrentBuild ([string]([int]$os.CurrentBuild - 1))
            }
        }
    } elseif ($enrolling) {
        Require ($ui['account'].Text -eq $testName -and !$ui['account'].Enabled -and
                 $ui['account'].Items.Count -eq 1 -and $ui['password'].UseSystemPasswordChar -and
                 $ui['updates'].Visible -and $ui['updates'].SelectedIndex -eq 0 -and
                 $ui['primary'].Visible -and $ui['primary'].Text -eq 'Enable every boot' -and
                 $ui['secondary'].Visible -and $ui['secondary'].Text -eq 'Test on next boot') 'Setup controls'
        $original=[IO.File]::ReadAllText("$probe\baseline.json") | ConvertFrom-Json
        Require ((Get-WinEvent -ListLog $historyLog).IsEnabled -eq $original.lsa) 'Opening setup changed the log'
        if (!$original.lsa) { Require ($ui['help'].Text -like '*LSA event log*') 'Missing log notice' }
        if ($Case -in 'ownerlockcheck','ownerlockreset') {
            Test-LockPolicyConflict $false
            $form.Dispose()
            $form=[Activator]::CreateInstance($assembly.GetType('Manager'),$true)
            $form.Show()
            $form.Activate()
            Pump 1500
            $ui=$form.Controls
        }
        $every=$Case -in 'owneralways','ownerlogoff','ownerarsopause','ownercrash','ownerlockcheck','ownerlockreset'
        if ($every) { Press primary (New-TestPassword) } else { Press secondary (New-TestPassword) }
        Require ($ui['feedback'].Text -like 'Windows rejected*' -and
                 $originalOptOut -eq (Read-OptOut) -and
                 (Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Wrong password changed settings'
        Report 'PASS wrong password left the original settings intact'
        if ($Case -eq 'ownerarsopause' -or $PauseTrial) { $ui['updates'].SelectedIndex=1 }
        if ($TraceWinlogon) { Enable-WinlogonTrace }
        Report 'PASS owner controls. Enter the disposable guest password in the manager.'
        $wait=[Diagnostics.Stopwatch]::StartNew()
        while ($form.Visible -and !(Test-Path "$dir\armed") -and $wait.Elapsed.TotalMinutes -lt 5) { Pump 500 }
        Pump 1200
        Check-Enabled
        $title=if ($every) { 'Enabled on every boot' } else { 'One-boot trial ready' }
        Require ($ui['status'].Text -eq $title -and $ui['password'].Visible -and
                 !$ui['password'].TextLength -and $ui['remove'].Visible -and $ui['primary'].Visible -and
                 $ui['disable'].Visible -and (Get-ItemProperty $config).SignInMode -eq [int](!$every) -and
                 [IO.File]::ReadAllText("$dir\TestSid",[Text.Encoding]::Unicode) -eq
                 [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) 'Unexpected trial state'
        if (!$every) {
            $scheduled=Get-ItemProperty $config
            $origin=Get-WinEvent -FilterHashtable @{LogName='System';ProviderName='Microsoft-Windows-Kernel-Boot';Id=27} -MaxEvents 1
            Require ($scheduled.TrialBoot -eq $origin.RecordId -and
                     $scheduled.TrialBootUtc -eq $origin.TimeCreated.ToUniversalTime().Ticks) 'Trial boot identity mismatch'
        }
        Require ((Get-WinEvent -ListLog $historyLog).IsEnabled -and
                 (Test-Path "$dir\restore-lsa-off") -eq (!$original.lsa)) 'Unexpected LSA log or undo record'
        Report "PASS LSA log on after setup, originally enabled=$($original.lsa)"
        Require ($original.arso -eq (Get-ItemProperty $policy).DisableAutomaticRestartSignOn -and
                 (Read-OptOut) -eq 0) 'Account ARSO not enabled or policy changed'
        Report 'PASS account ARSO on, machine policy unchanged'
        $last=Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-LSA/Operational';Id=320} -MaxEvents 1 -ErrorAction SilentlyContinue
        Report "ARSO baseline=$([long]$last.RecordId) policy=[$($original.arso)]"
        if ($Case -in 'ownerlockcheck','ownerlockreset') { Test-LockPolicyConflict $true }
        if ($UpgradeNotice) {
            $saved=(Get-Item $vault).LastWriteTimeUtc
            $prior=(Get-ItemProperty $config).EntryHash
            $form.Dispose()
            $form=[Activator]::CreateInstance($assembly.GetType('Manager'),$true)
            $form.Show()
            $form.Activate()
            Pump 2000
            $ui=$form.Controls
            Require ($ui['primary'].Text -eq 'Update app' -and !$ui['password'].TextLength -and
                     $ui['updates'].SelectedIndex -eq 1) 'Expected major build setting in the new installer'
            Press primary
            Check-Enabled
            Require ($ui['primary'].Text -eq 'Save changes' -and
                     $ui['feedback'].Text -like 'App updated*') 'Missing upgrade confirmation'
            foreach ($module in 'Watch.exe','Entry.exe','Helper.exe','LabView.dll','Notice.exe') {
                $resource=$assembly.GetManifestResourceStream($module)
                $hash=[Security.Cryptography.SHA256]::Create()
                try {
                    $expected=[Convert]::ToBase64String($hash.ComputeHash($resource))
                    $actual=[Convert]::ToBase64String($hash.ComputeHash([IO.File]::ReadAllBytes("$dir\$module")))
                    Require ($actual -eq $expected) "Upgrade did not refresh $module"
                } finally { $resource.Dispose(); $hash.Dispose() }
            }
            $entry=[Convert]::ToBase64String([Security.Cryptography.SHA256]::Create().ComputeHash(
                [IO.File]::ReadAllBytes("$dir\Entry.exe")))
            Require ((Get-ItemProperty $config).EntryHash -eq $entry -and $prior -ne $entry -and
                     (Get-Item $vault).LastWriteTimeUtc -eq $saved -and (Read-OptOut) -eq 0) 'Notice upgrade failed'
            Report 'PASS desktop notice upgrade kept password timestamp and ARSO preference'
        }
        if ($Case -eq 'ownerarsopause' -or $PauseTrial) {
            Require ((Get-ItemProperty $config).UpdateMode -eq 1) 'Expected major build setting'
            $os=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
            Set-ItemProperty $config CurrentBuild ([string]([int]$os.CurrentBuild - 1))
            Report 'PASS simulated major build change before prepared restart'
        }
        if ($Case -in 'ownerplan','owneralways','ownerlogoff','ownerlogon','ownerarsopause') {
            Report "PASS $Case ready"
            $Restart=$true
        }
        if ($Case -in 'ownerreset','ownercrash','ownerlockreset') {
            if ($every) {
                $settings=Get-ItemProperty $config
                $boot=$settings.RecurringBoot
                Require ($null -eq $settings.TrialBoot -and $null -eq $settings.TrialBootUtc -and
                         $boot.Count -eq 4 -and [long]$boot[0] -gt 0 -and $boot[2] -eq '-1' -and
                         [long]$boot[3] -gt 0) 'Missing initial recurring boot decision'
                Report "Recurring baseline=$($boot[0]) ticks=$($boot[3])"
            }
            # Gauge starts on the next boot. Record the last crash here so
            # a crash already in the base image cannot stand in for our reset.
            $query=[System.Diagnostics.Eventing.Reader.EventLogQuery]::new(
                'System',[System.Diagnostics.Eventing.Reader.PathType]::LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41]]")
            $query.ReverseDirection=$true
            $reader=[System.Diagnostics.Eventing.Reader.EventLogReader]::new($query)
            try {
                $previous=$reader.ReadEvent()
                if ($null -eq $previous) { Report 'Boot event=41 absent' }
                else {
                    try { Report "Boot event=41 record=$($previous.RecordId) when=$($previous.TimeCreated.ToString('s'))" }
                    finally { $previous.Dispose() }
                }
            } finally { $reader.Dispose() }
            # Compare service order on a fresh disposable copy without changing the installer.
            if ($EventLogDependency) {
                $watch = Get-Service -Name BenchWatch -ErrorAction Stop
                Require (@($watch.ServicesDependedOn).Count -eq 0) 'Unexpected dependency on fresh installation'
                $svc = Get-CimInstance Win32_Service -Filter "Name='BenchWatch'" -ErrorAction Stop
                Require ($svc.StartMode -eq 'Auto' -and $svc.State -eq 'Running') 'Expected running automatic service'
                $result = Invoke-CimMethod -InputObject $svc -MethodName Change -Arguments @{ ServiceDependencies = [string[]]@('EventLog') } -ErrorAction Stop
                Require ($result.ReturnValue -eq 0) 'Could not set EventLog dependency'
                $deps = @((Get-Service -Name BenchWatch -ErrorAction Stop).ServicesDependedOn)
                Require ($deps.Count -eq 1 -and $deps[0].Name -eq 'EventLog') 'Could not confirm EventLog dependency'
                $k = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\BenchWatch')
                try {
                    Require ((@($k.GetValue('DependOnService')) -join ',') -eq 'EventLog') 'Unexpected saved dependency'
                    $k.Flush()
                } finally { $k.Dispose() }
                Report 'PASS guest EventLog dependency confirmed'
            }
            Report "PASS $Case ready"
            Pump 120000
            throw 'Reset did not occur'
        }
        if ($Case -eq 'ownermenu') {
            Report 'PASS ownermenu ready'
            return
        }
    } elseif ($Case -eq 'ownerlockrecover') {
        $userPolicy=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Policies\System')
        if ($userPolicy) {
            try { Require ($userPolicy.GetValueNames() -notcontains 'DisableLockWorkstation') 'Policy still present' }
            finally { $userPolicy.Dispose() }
        }
        Require ($ui['status'].Text -eq 'Automatic sign-in paused' -and
                 $ui['help'].Text -like 'Check your Windows lock settings*' -and
                 $ui['disable'].Visible -and $ui['remove'].Visible -and $ui['primary'].Visible -and
                 (Test-Path "$dir\paused") -and !(Test-Path "$dir\armed") -and
                 (Get-ItemProperty $config).SignInMode -eq 0 -and
                 (Test-Path $vault) -and (Read-OptOut) -eq 0) 'Missing policy pause after reset'
        Report 'PASS fallback stayed paused after reset with policy absent'
        Press disable
        Require (!(Test-Path $vault) -and !(Test-Path "$dir\paused") -and
                 !(Test-Path "$dir\armed") -and (Read-OptOut) -eq 1) 'Disable failed after reset'
        Remove-Manager
        Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Baseline not restored'
        Report 'PASS paused removal restored baseline after reset'
    } elseif ($Case -in 'ownerlogcold','ownerlogend') {
        Check-Enabled
        $decision=(Get-ItemProperty $config).RecurringBoot[2]
        Require ($ui['status'].Text -eq 'Enabled on every boot' -and (Read-OptOut) -eq 0 -and
                 (Get-WinEvent -ListLog $historyLog).IsEnabled) 'Expected recurring setup and active logging'
        if ($Case -eq 'ownerlogcold') {
            Require ($decision -eq '320') 'Expected a Windows restart'
            Report 'PASS Windows prepared sign-in with the newly enabled log'
        } else {
            Require ($decision -eq '0') 'Expected a fallback boot'
            Remove-Manager
            Require ((Read-OptOut) -eq 1 -and !(Get-WinEvent -ListLog $historyLog).IsEnabled -and
                     (Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Log or settings not restored'
            Report 'PASS fallback and removal restored disabled log'
        }
    } elseif ($Case -eq 'ownerrecover') {
        Require ((Test-Path "$dir\rejected") -and !(Test-Path "$dir\armed") -and
                 (Read-OptOut) -eq 1) 'Expected rejected password and manual recovery'
        Remove-Manager
        Require ((Read-OptOut) -eq 1 -and (Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Removal failed'
        Report 'PASS every removed and account ARSO off'
    } elseif ($Case -in 'owneroff','ownerpower','ownerhybrid','ownerend','ownerchange') {
        Check-Enabled
        $settings=Get-ItemProperty $config
        $boot=$settings.RecurringBoot
        Require ($ui['status'].Text -eq 'Enabled on every boot' -and $ui['remove'].Visible -and
                 $ui['password'].Visible -and !$ui['password'].TextLength -and $ui['disable'].Visible -and
                 $settings.SignInMode -eq 0 -and $null -eq $settings.TrialBoot -and
                 $null -eq $settings.TrialBootUtc -and
                 $boot.Count -eq 4 -and [long]$boot[3] -gt 0) 'Recurring state missing'
        if ($Case -eq 'owneroff') {
            Require ($boot[2] -eq '320') 'Windows did not prepare sign-in'
            # Turn off the account switch in Settings in the guest before this step.
            $Restart=$true
        } else {
            Require ($boot[2] -eq '0') 'Unexpected handoff after opting out'
        }
        Require ((Read-OptOut) -eq 1) 'Expected the Windows account switch to stay off'
        $latest=Get-WinEvent -FilterHashtable @{LogName='System';ProviderName='Microsoft-Windows-Kernel-Boot';Id=27} -MaxEvents 1
        Require ($latest.RecordId -eq [long]$boot[0] -and
                 $latest.TimeCreated.ToUniversalTime().Ticks -eq [long]$boot[3]) 'Service used stale boot evidence'
        Report "verified boot=$($latest.RecordId) type=$($latest.Properties[0].Value)"
        Report "every decision=$($boot[2]) boot=$($boot[0]) opt-out=1 armed"
        if ($Case -eq 'ownerchange') {
            Require ($latest.Properties[0].Value -eq 1) 'Expected Fast Startup before password change'
            Report 'Enter a different disposable password for manual recovery'
            $secure=ConvertTo-SecureString (Read-TestPassword) -AsPlainText -Force
            try { Set-LocalUser -Name $testName -Password $secure } finally { $secure.Dispose() }
            Report 'PASS changed guest password outside the app'
        } elseif ($Case -eq 'ownerend') {
            Remove-Manager
            Require ((Read-OptOut) -eq 1 -and (Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Removal failed'
            Report 'PASS every removed and account ARSO off'
        }
    } elseif ($Case -in 'ownerremove','ownersafe') {
        $status=if ($PauseTrial) { 'Automatic sign-in paused' } else { 'Trial ended' }
        Require ($ui['status'].Text -eq $status -and $ui['remove'].Visible -and
                 $ui['password'].Visible -and !$ui['password'].TextLength -and $ui['primary'].Visible -and
                 !(Test-Path "$dir\armed") -and !(Test-Path $vault) -and
                 (Get-ItemProperty $config).SignInMode -eq 2) 'Expected a spent trial'
        Report 'PASS spent trial disarmed and password absent'
        if ($PauseTrial) {
            Require ((Test-Path "$dir\paused") -and (Get-ItemProperty $config).ArsoEvent -eq 320) 'Expected an ARSO pause'
            Report 'PASS update warning retained after ARSO ended the trial'
        } elseif ((Get-ItemProperty $config).ArsoEvent -eq 320) {
            Require ($ui['help'].Text -like 'Windows prepared automatic sign-in*') 'Missing Windows restart status'
            Report 'PASS Windows prepared sign-in and the service skipped the app password'
        }
        if ($Case -eq 'ownerremove') {
            Remove-Manager
            Require ((Read-OptOut) -eq 1) 'Uninstall left ARSO on'
            Report 'PASS account ARSO off after removal'
            Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Baseline not restored'
        } else {
            Stop-Service BenchWatch
            Get-Process -Name Helper -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq "$dir\Helper.exe" } | Wait-Process -Timeout 105
            Remove-Item -LiteralPath "$dir\Helper.exe","$dir\TestSid"
            Require (!(Test-Path "$dir\Helper.exe") -and !(Test-Path "$dir\TestSid")) 'Damage fixture incomplete'
            Prepare-SafeBoot
        }
    } elseif ($Case -eq 'spent') {
        Require ($ui['status'].Text -eq 'Trial ended' -and !(Test-Path "$dir\armed") -and
                 !(Test-Path "$dir\Store\seat.bin") -and (Get-ItemProperty $config).SignInMode -eq 2) 'Trial did not expire'
        Remove-Manager
        Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json") -and
                 (Get-ItemProperty $policy).DisableAutomaticRestartSignOn -eq 0) 'Policy not restored'
        Report 'PASS trial spent, password absent and original restart sign-on policy restored'
    } elseif ($Case -eq 'damagedsafe') {
        Require (!(Test-Path "$env:SystemRoot\System32\Repl\Imports\Scripts\observe.cmd")) 'No script damage'
        Stop-Service BenchWatch
        Remove-Item -LiteralPath "$dir\Helper.exe","$dir\TestSid"
        Copy-Item -LiteralPath "$PSScriptRoot\Manager.exe" -Destination "$env:SystemDrive\Manager.exe"
        Prepare-SafeBoot
    } elseif ($Case -eq 'remove') {
        Remove-Manager
        Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Removal differs from baseline'
        Report "Retired files pending restart=$(@(Get-ChildItem "$env:ProgramFiles\ArsoLab-*.old" -Force).Count)"
    } elseif ($Case -eq 'resume') {
        Require ($ui['primary'].Text -eq 'Re-enable' -and !(Test-Path "$dir\armed")) 'Not paused for update'
        $password=Change-TestPassword
        Press primary $password
        Check-Enabled
    } elseif ($Case -eq 'recover') {
        Require ($ui['status'].Text -eq 'Paused' -and !(Test-Path "$dir\armed")) 'Not paused'
        $password=Change-TestPassword
        Press primary $password
        Check-Enabled
    } else {
        Require ($ui['account'].Text -eq $testName -and $ui['password'].UseSystemPasswordChar) 'Account or password field'
        Require ($ui['updates'].SelectedIndex -eq 0) 'Unsafe default'
        if ($Case -in 'major','revision') { $ui['updates'].SelectedIndex=1 }
        if ($Case -eq 'continue') { $ui['updates'].SelectedIndex=2 }
        if ($Case -eq 'auto') { $ui['updates'].SelectedIndex=3 }
        if ($Case -in 'full','safe') {
            Press primary
            Press primary (New-TestPassword)
            Require ((Snapshot) -eq $before) 'Invalid password changed settings'
            # A file blocks creation of the second script tree after the policy changes.
            $repl="$env:SystemRoot\System32\Repl"
            $created=!(Test-Path $repl)
            if ($created) { New-Item -ItemType Directory -Path $repl | Out-Null }
            $block=New-Item -ItemType File -Path "$repl\Import"
            try {
                $conflict=Snapshot
                Press primary $password
                Require ((Snapshot) -eq $conflict) 'Rollback incomplete'
                Require ($ui['feedback'].Text -like 'Setup failed and was rolled back.*') 'Unexpected rollback cause'
            } finally {
                Remove-Item -LiteralPath $block.FullName
                if ($created) { [IO.Directory]::Delete($repl) }
            }
            Require ((Snapshot) -eq $before) 'Rollback changed baseline'
            Report 'PASS partial setup rolled back'
        }
        if ($Case -eq 'once') {
            Require ($ui['secondary'].Text -eq 'Test on next boot') 'Trial unavailable'
            Press secondary $password
            Require ($ui['status'].Text -eq 'One-boot trial ready' -and
                (Get-ItemProperty $config).SignInMode -eq 1) 'Trial did not arm'
            $refresh=$form.GetType().GetMethod('RefreshState',[Reflection.BindingFlags]'Instance,NonPublic')
            $scriptFile="$env:SystemRoot\System32\Repl\Imports\Scripts\observe.cmd"
            $savedScript=[IO.File]::ReadAllBytes($scriptFile)
            try {
                [IO.File]::WriteAllText($scriptFile,'rem Damaged lab script')
                $refresh.Invoke($form,$null)
                Require ($ui['status'].Text -eq 'Removal needed' -and !$ui['primary'].Enabled) 'Damage not detected'
                Report 'PASS damaged backup prevents enabling and offers removal'
            } finally { [IO.File]::WriteAllBytes($scriptFile,$savedScript) }
            $refresh.Invoke($form,$null)
            Require ($ui['status'].Text -eq 'One-boot trial ready') 'Trial lost after restoration'
        } else { Press primary $password }
        Check-Enabled
        Require (!(Get-SmbShare NETLOGON -EA SilentlyContinue)) 'Unexpected network share'
        Require ((Get-ItemProperty $policy).DisableAutomaticRestartSignOn -eq 1) 'Competing sign-in policy'
        if ($Case -eq 'broken') {
            Remove-Item -LiteralPath "$env:SystemRoot\System32\Repl\Imports\Scripts\observe.cmd"
        }
        $settings=Get-ItemProperty $config
        Report "Enabled on $($settings.CurrentBuild).$($settings.UBR) mode=$($settings.UpdateMode) NETLOGON absent"
        if ($Case -in 'damage','interrupt','stress') {
            Test-RemovalRecovery
            $ui=$form.Controls
            Press primary $password
            Check-Enabled
            if ($Case -eq 'stress') {
                New-Item "$probe\stress" -ItemType File | Out-Null
            }
        }
        if ($Case -eq 'update') {
            $form.Close()
            $patch=Get-Item 'D:\update.ps1','E:\update.ps1' -ErrorAction SilentlyContinue | Select-Object -First 1
            Require ($null -ne $patch) 'Attach the offline HomeLab update disc'
            New-Item 'C:\Lab' -ItemType Directory -Force | Out-Null
            & $patch.FullName
            return
        }
        # Model other transitions by editing only our saved comparison data.
        if ($Case -in 'auto','revision','safechange') { Set-ItemProperty $config UBR ($settings.UBR - 1) }
        if ($Case -in 'major','continue') { Set-ItemProperty $config CurrentBuild '26200' }
        if ($Case -eq 'unknown') { Remove-ItemProperty $config UBR }
        if ($Case -in 'full','safe') {
            $saved=(Get-Item "$dir\Store\seat.bin").LastWriteTimeUtc
            Press primary (New-TestPassword)
            Check-Enabled
            Require ((Get-Item "$dir\Store\seat.bin").LastWriteTimeUtc -eq $saved) 'Wrong update replaced vault'
            $password=Change-TestPassword
            Press primary $password
            Check-Enabled
            Require ((Get-Item "$dir\Store\seat.bin").LastWriteTimeUtc -gt $saved) 'Vault unchanged'
            Press secondary
            Require (!(Test-Path "$dir\armed") -and !(Test-Path "$dir\Store\seat.bin") -and
                     (Get-Service BenchWatch).Status -eq 'Stopped') 'Disable failed'
            Press primary $password
            Check-Enabled
            Remove-Manager
            Require ((Snapshot) -eq $before) 'Uninstall differs from baseline'
            Report 'PASS uninstall restored baseline'
            Press primary $password
            Check-Enabled
        }
        if ($Case -eq 'stale') { $null=Change-TestPassword }
        if ($Case -eq 'watch') { Set-Service BenchWatch -StartupType Manual }
        if ($Case -in 'safe','safechange') {
            [IO.File]::WriteAllText("$probe\baseline.json",$before)
            Copy-Item -LiteralPath "$PSScriptRoot\Manager.exe" -Destination "$env:SystemDrive\Manager.exe"
            Prepare-SafeBoot
        }
    }
    Report "PASS $Case"
    Pump 6500
    $form.Close()
    $shutdown=if ($Case -eq 'ownerplain') { '/r /t 0' }
              elseif ($Case -eq 'ownerhybrid') { '/s /hybrid /t 2' }
              elseif ($Restart -or $Case -eq 'ownerpolicy') { '/g /t 2' } else { '/s /t 2' }
    Start-Process -FilePath "$env:SystemRoot\System32\shutdown.exe" -WindowStyle Hidden -ArgumentList $shutdown
} catch {
    $cause=$_.Exception.GetBaseException()
    Report "FAIL line=$($_.InvocationInfo.ScriptLineNumber) type=$($cause.GetType().Name) hr=$($cause.HResult)"
    throw
} finally {
    $password=$null
    if ($form) { $form.Dispose() }
}
