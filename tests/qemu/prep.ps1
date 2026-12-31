# SPDX-License-Identifier: GPL-2.0-or-later
# Inside the isolated, disposable QEMU guest only. This changes guest sign-in.
# Build the media first. Running the template directly must fail before setup.
$ErrorActionPreference='Stop'
if ($env:COMPUTERNAME -ne 'HomeLab' -or $env:USERNAME -ne 'LabUser'){exit 2}
if (-not ((Get-CimInstance Win32_DiskDrive).Model -match 'QEMU')){exit 3}
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){exit 4}
function Say([string]$msg) {
    $port=New-Object System.IO.Ports.SerialPort 'COM1',9600
    try{$port.Open();$port.WriteLine("$(Get-Date -Format s) SETUP $msg")}catch{}finally{$port.Dispose()}
}
try{
    if((Get-CimInstance Win32_ComputerSystemProduct).IdentifyingNumber -ne 'QemuLabEB922571'){throw 'wrong test VM serial'}
    $expected='__LAB_DLL_SHA256__'
    if((Get-FileHash "$PSScriptRoot\LabView.dll").Hash -ne $expected){throw 'LabView checksum'}
    $v=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    if($v.EditionID -ne 'Core' -or $v.CurrentBuild -ne '26300' -or $v.UBR -ne 10251){throw 'build'}
    $p=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    $auto=(Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -ErrorAction SilentlyContinue).AutoAdminLogon
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $opt=(Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\UserARSO\$sid" -ErrorAction SilentlyContinue).OptOut
    $fast=(Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -ErrorAction SilentlyContinue).HiberbootEnabled
    Say "Home $($v.CurrentBuild).$($v.UBR) ARSO-disable=[$($p.DisableAutomaticRestartSignOn)] mode=[$($p.AutomaticRestartSignOnConfig)] userOptOut=[$opt] AutoAdminLogon=[$auto] HiberbootEnabled=[$fast]"
    if($auto -eq '1' -or (Get-Service HomeLabSessionLock -ErrorAction SilentlyContinue) -or (Get-ScheduledTask -ErrorAction SilentlyContinue|Where-Object TaskName -eq 'HomeLabLock')){throw 'not clean'}
    $dir='C:\Program Files\ArsoLab'
    New-Item -ItemType Directory -Path $dir|Out-Null
    foreach($name in 'Watch.exe','Entry.exe','Helper.exe','Check.exe','Gauge.exe'){Copy-Item -LiteralPath "$PSScriptRoot\$name" -Destination $dir}
    [IO.File]::WriteAllText("$dir\case.1","EveryBoot")
    New-Item -ItemType Directory -Path "$dir\Store" | Out-Null
    New-Service -Name BenchWatch -BinaryPathName '"C:\Program Files\ArsoLab\Watch.exe" watch' -StartupType Manual | Out-Null
    [void][Reflection.Assembly]::LoadFrom("$dir\Watch.exe")
    Say 'INPUT Use a fresh 18-digit test password for LabSeat. Never use a real credential.'
    $password=Read-Host 'Disposable LabSeat password (18 random digits)' -AsSecureString
    try {
        if($password.Length -ne 18){throw 'Wrong test password length'}
        $id=New-LocalUser -Name LabSeat -Password $password -PasswordNeverExpires
        $sid=$id.SID.Value
        [IO.File]::WriteAllBytes("$dir\TestSid",[Text.Encoding]::Unicode.GetBytes($sid))
        [LabVault]::Enrol($password)
    } finally {
        $password.Dispose()
    }
    Stop-Service -Name BenchWatch
    Set-Service -Name BenchWatch -StartupType Automatic
    Say 'VAULT SYSTEM DPAPI round trip confirmed'
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $id -ErrorAction SilentlyContinue
    # Optional media supplied by the tester. No application or profile is bundled.
    $zip=@('D:\T3CODE.ZIP','E:\T3CODE.ZIP','F:\T3CODE.ZIP')|Where-Object {Test-Path -LiteralPath $_}|Select-Object -First 1
    if($zip){
        Say 'Extracting T3'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip,"$dir\package")
        $target="$dir\package\program\T3 Code (Beta).exe"
        if(!(Test-Path $target)){throw 'T3'}
        $prog=[Environment]::GetFolderPath('CommonPrograms')
        $menu="$prog\T3 Code (Beta).lnk"
        Copy-Item "$dir\package\menu.lnk" $menu
        $obj=(New-Object -ComObject WScript.Shell).CreateShortcut($menu)
        $obj.TargetPath=$target;$obj.WorkingDirectory=(Split-Path $target);$obj.IconLocation="$target,0";$obj.Arguments="";$obj.Save()
        $app=(New-Object -ComObject Shell.Application).NameSpace($prog).ParseName('T3 Code (Beta).lnk').ExtendedProperty("System.AppUserModel.ID")
        Say "T3 prepared id=[$app] version=$((Get-Item -LiteralPath $target).VersionInfo.ProductVersion)"
        Copy-Item -LiteralPath $menu -Destination "$dir\direct.lnk"
        $defaultStartup="$env:SystemDrive\Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"
        [IO.Directory]::CreateDirectory($defaultStartup)|Out-Null
        Copy-Item -LiteralPath $menu -Destination "$defaultStartup\T3 Code.lnk"
    }else{Say 'No app media. Testing the two startup probes only.'}
    $policy='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    New-Item -Path 'HKLM:\SOFTWARE\HomeRecoveryLab' | Out-Null
    $current=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $lab='HKLM:\SOFTWARE\HomeRecoveryLab'
    New-ItemProperty $lab CurrentBuild -Value $current.CurrentBuild -PropertyType String | Out-Null
    New-ItemProperty $lab UBR -Value $current.UBR -PropertyType DWord | Out-Null
    New-ItemProperty $lab UpdateMode -Value 0 -PropertyType DWord | Out-Null
    New-ItemProperty $lab SignInMode -Value 0 -PropertyType DWord | Out-Null
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $entryHash=[Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes("$dir\Entry.exe"))) }
    finally { $sha.Dispose() }
    New-ItemProperty $lab EntryHash -Value $entryHash -PropertyType String | Out-Null
    foreach($name in 'RunLogonScriptSync','DisableAutomaticRestartSignOn'){New-ItemProperty -LiteralPath $policy -Name $name -PropertyType DWord -Value 1 -Force | Out-Null}
    $startup=[Environment]::GetFolderPath('CommonStartup')
    if(Test-Path "$startup\test.cmd"){Move-Item "$startup\test.cmd" "$dir\prior.txt"}
    $sc=(New-Object -ComObject WScript.Shell).CreateShortcut("$startup\Trace.lnk")
    $sc.TargetPath="$dir\Check.exe";$sc.Arguments="startup";$sc.Save()
    New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'AppProbe' -PropertyType String -Value '"C:\Program Files\ArsoLab\Check.exe" run' -Force | Out-Null
    $source="$env:SystemRoot\System32\Repl\Imports\Scripts"
    foreach($dest in $source,"$env:SystemRoot\System32\Repl\Import\Scripts"){
      New-Item -Path $dest -ItemType Directory -Force | Out-Null
      Set-Content -LiteralPath "$dest\observe.cmd" -Encoding ASCII -Value @('@echo off','start "" /wait "C:\Program Files\ArsoLab\Entry.exe"')
    }
    $u=Start-Process -FilePath "$env:SystemRoot\system32\net.exe" -WindowStyle Hidden -ArgumentList 'user LabSeat /scriptpath:observe.cmd' -PassThru -Wait
    if($u.ExitCode){throw 'script'}
    New-Service -Name BenchGauge -BinaryPathName '"C:\Program Files\ArsoLab\Gauge.exe"' -StartupType Automatic | Out-Null
    $cfg=New-Object System.Diagnostics.Eventing.Reader.EventLogConfiguration('Microsoft-Windows-LSA/Operational')
    if(!$cfg.IsEnabled){$cfg.IsEnabled=$true;$cfg.SaveChanges()};$cfg.Dispose()
    $cls='{9A4F6C37-4699-4D70-8215-6F5097CD3F2A}'
    $module="$dir\LabView.dll"
    Copy-Item -LiteralPath "$PSScriptRoot\LabView.dll" -Destination $module
    if((Get-FileHash $module).Hash -ne $expected){throw 'LabView checksum'}
    $com="HKLM:\SOFTWARE\Classes\CLSID\$cls\InprocServer32"
    $provider="HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$cls"
    if((Test-Path -LiteralPath $com) -or (Test-Path -LiteralPath $provider)){throw 'duplicate'}
    New-Item -Path $com -Force | Out-Null
    Set-Item -LiteralPath $com -Value $module
    New-ItemProperty -LiteralPath $com -Name ThreadingModel -Value Apartment -PropertyType String | Out-Null
    New-Item -Path $provider -Value 'QEMU HomeLab once-per-boot test' | Out-Null
    [IO.File]::WriteAllText("$dir\armed","test")
    Say 'READY Guest only. Standard account, script, service, once-per-boot provider. Full shutdown.'
    Start-Sleep 2
    Start-Process -FilePath "$env:SystemRoot\System32\shutdown.exe" -WindowStyle Hidden -ArgumentList '/s /t 2'
}catch{Say "FAILED line=$($_.InvocationInfo.ScriptLineNumber) type=$($_.Exception.GetType().Name)";throw 'Guest setup stopped'}
