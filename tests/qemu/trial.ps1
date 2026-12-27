# Test fixture only. Run in elevated Windows PowerShell inside the disposable guest.
param([ValidateSet('full','stale','watch','remove','recover','safe','verify','update','resume',
                    'admin','stress','revision','major','continue','unknown','auto','damage','interrupt',
                    'safechange')][string]$Case='full')
$ErrorActionPreference='Stop'
if ($env:COMPUTERNAME -ne 'HomeLab' -or $env:USERNAME -ne 'LabUser' -or
    -not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator) -or
    (Get-CimInstance Win32_ComputerSystemProduct).IdentifyingNumber -ne 'QemuLabEB922571' -or
    -not ((Get-CimInstance Win32_DiskDrive).Model -match 'QEMU')) { throw 'Wrong guest' }
Add-Type -AssemblyName System.Windows.Forms
$assembly=[Reflection.Assembly]::LoadFrom("$PSScriptRoot\Manager.exe")
$assembly.GetType('GuestSetup').GetMethod('CheckGuest',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,$null)
$dir='C:\Program Files\ArsoLab'
$probe='C:\Program Files\HomeLabProbes'
$startup=[Environment]::GetFolderPath('CommonStartup')
$policy='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$cls='{9A4F6C37-4699-4D70-8215-6F5097CD3F2A}'
$testName='TestDesk'
$config='HKLM:\SOFTWARE\HomeRecoveryLab'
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
    [ordered]@{
        sync=$p.RunLogonScriptSync
        arso=$p.DisableAutomaticRestartSignOn
        service=[bool](Get-Service BenchWatch -ErrorAction SilentlyContinue)
        share=[bool](Get-SmbShare NETLOGON -ErrorAction SilentlyContinue)
        provider=(Test-Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$cls")
        com=(Test-Path "HKLM:\SOFTWARE\Classes\CLSID\$cls")
        keys=(Test-Path 'HKLM:\SOFTWARE\HomeRecoveryLab')
        directory=(Test-Path $dir)
        sid=(Get-LocalUser $testName).SID.Value
        script=([ADSI]"WinNT://HomeLab/$testName,user").LoginScript.Value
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
function Change-TestPassword {
    $secret=New-TestPassword
    $secure=ConvertTo-SecureString $secret -AsPlainText -Force
    try { Set-LocalUser -Name $testName -Password $secure } finally { $secure.Dispose() }
    return $secret
}
function Check-Enabled {
    Require ((Get-Service BenchWatch).Status -eq 'Running' -and (Test-Path "$dir\armed") -and
             (Test-Path "$dir\Store\seat.bin")) 'Expected active installation'
}
function Remove-Manager {
    Press remove
    Press secondary
    Require (Test-Path $dir) 'Cancel removed installation'
    Press remove
    Press primary
    Require (!(Test-Path $dir) -and !(Get-Service BenchWatch -ErrorAction SilentlyContinue)) 'Uninstall failed'
}
function Install-Probes {
    New-Item -ItemType Directory -Path $probe | Out-Null
    foreach ($file in 'Gauge.exe','Check.exe') { Copy-Item -LiteralPath "$PSScriptRoot\$file" -Destination $probe }
    New-Service -Name BenchGauge -BinaryPathName ('"'+$probe+'\Gauge.exe"') -StartupType Automatic | Out-Null
    $link=(New-Object -ComObject WScript.Shell).CreateShortcut("$startup\HomeLabTest.lnk")
    $link.TargetPath="$probe\Check.exe";$link.Arguments='startup';$link.Save()
    New-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'HomeLabProbe' -PropertyType String -Value ('"'+$probe+'\Check.exe" run') | Out-Null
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
    if ($Case -eq 'verify') {
        Require ((Snapshot) -eq [IO.File]::ReadAllText("$probe\baseline.json")) 'Removal differs from baseline'
        Require (!(Get-ChildItem "$env:ProgramFiles\ArsoLab-*.old" -Force)) 'Retired file still present after reboot'
        Report 'PASS normal boot after removal restored baseline with no retired files'
        return
    }
    if ($Case -notin 'remove','recover','resume') {
        Require (!(Test-Path $dir) -and !(Test-Path $probe) -and !(Get-LocalUser $testName -EA SilentlyContinue)) 'Need fresh guest'
        $password=New-TestPassword
        $secure=ConvertTo-SecureString $password -AsPlainText -Force
        try { $user=New-LocalUser -Name $testName -Password $secure -PasswordNeverExpires } finally { $secure.Dispose() }
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user -ErrorAction SilentlyContinue
        if ($Case -eq 'admin') {
            Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $user
            Report 'TestDesk added to Administrators'
        }
        Install-Probes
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
    $form=[Activator]::CreateInstance($assembly.GetType('Manager'),$true)
    $form.Show()
    $form.Activate()
    Pump 2500
    $ui=$form.Controls
    Report "opened $($ui['status'].Text)"
    if ($Case -eq 'remove') {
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
        Press primary $password
        Check-Enabled
        Require (!(Get-SmbShare NETLOGON -EA SilentlyContinue)) 'Unexpected network share'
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
    Start-Process -FilePath "$env:SystemRoot\System32\shutdown.exe" -WindowStyle Hidden -ArgumentList '/s /t 2'
} catch {
    Report "FAIL line=$($_.InvocationInfo.ScriptLineNumber) type=$($_.Exception.GetType().Name)"
    throw
} finally {
    $password=$null
    if ($form) { $form.Dispose() }
}
