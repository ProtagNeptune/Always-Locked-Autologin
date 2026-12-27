# QEMU test guide

Use one offline, disposable Windows guest. The setup changes guest sign-in, creates a local user and adds two services. Keep a separate clean base disk and work on a writable copy.

## Build the media

Use 64-bit Windows, PowerShell 7, Python 3.10 or later, the .NET Framework 4.x compiler and Zig 0.13.0 with its standard library. Run the following from the repository root. Set `$Zig` to the compiler executable. Set `$Image` to a new file ending in `.img` outside the checkout.

```powershell
.\scripts\lab.ps1 build --zig $Zig --output $Image
```

The build uses `pythonw.exe` from `PATH` and produces a 16 MiB FAT16 image. The build directory is temporary. Keep the image private. It contains credentials for the disposable account. The build does not download tools, Windows or T3 Code.

To run the local checks, use a test runner with standard output captured. These tests use synthetic data.

```powershell
.\scripts\lab.ps1 test
```

## Prepare the guest

1. Use Windows 11 Home x64 build 26300.10251. Set the computer name to `HomeLab`. Set up a local administrator named `LabUser`. Leave automatic sign-in off.
2. Use a Q35 machine with UEFI, a disk that identifies as QEMU and a serial port for the guest log. Set the SMBIOS serial with `-smbios type=1,serial=QemuLabEB922571`. Use `-nic none`. Do not share host folders or devices.
3. Attach the generated image as a read-only USB drive. For an app test, attach a second read-only drive containing `T3CODE.ZIP`. Use trusted application files from a clean installation you have permission to use. The archive must contain `program/T3 Code (Beta).exe`, its dependencies under `program/` and a matching Start menu shortcut named `menu.lnk`. Exclude user profiles and account data. Skip that drive to run the startup probes alone.
4. Sign in as `LabUser`. From an elevated Windows PowerShell prompt **inside the guest**, open the generated drive. Run the generated copy of `prep.ps1`. The source template has a checksum placeholder. The build fills it with the hash of the test DLL.
5. Check the serial log for `SETUP READY` and wait for Windows to power off. Detach both drives. Keep the same writable disk, firmware variables and virtual hardware for every test.

## Run the sequence

Record COM1 to a new file for each QEMU launch. A single file can contain several Windows boots. Wait for the lock and both startup probes before typing the password. For app tests, also wait for `T3-WINDOW state=0`. Use the disposable account password from the private media when a test requires manual unlock.

| Test | Action in the guest | Evidence |
| --- | --- | --- |
| Full shutdown | Power on after setup or after `shutdown /s /t 0` | One automatic sign-in followed by a lock |
| Restart | Run `shutdown /r /t 0` | New sign-in on the same disk |
| Unexpected reset | Issue QEMU's `system_reset` while the app runs | New boot and an unexpected shutdown event |
| Manual lock | Unlock and press Windows+L | The password prompt stays up |
| Sign-out | Unlock and run `shutdown /l` | No automatic sign-in until the next boot |
| Fast Startup | If supported, run `shutdown /s /hybrid /t 0` and power on | Check the actual boot type and whether automatic sign-in runs |

[Microsoft describes the shutdown options](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown). A request for a hybrid shutdown does not establish that Fast Startup ran.

## Check the log

Set `$Log` to the path of a captured serial log. Set `$Count` to the number of boots it should contain.

```powershell
.\scripts\lab.ps1 verify --boots $Count --require-app $Log
```

Omit `--require-app` for the two startup probes alone. The checker returns a non-zero status if evidence is missing. It checks events up to the first unlock or sign-out. Verify the password prompt and manual lock separately. Serial writes can arrive late or go missing. A log without a fresh monitor start counts as an error. For a hybrid resume, inspect the account field and the guest boot event. Keep raw logs, images and screenshots outside Git.

After testing, stop the guest and discard the writable disk, firmware copy and private test media.
