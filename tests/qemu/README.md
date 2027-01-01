# QEMU test guide

Use one offline, disposable Windows guest. Keep a separate clean base disk and work on a writable copy. Each test below needs a fresh copy unless it continues a previous step.

For repeat runs, use the [Quick, Standard or Full suite](Suite.md). The individual procedures below are still available for diagnosis.

## Windows installer

Build the [Windows manager and matching test drive](../../docs/WindowsTrial.md#build). Start from the clean HomeLab guest with its original firmware identifier, serial log and QEMU disk. Attach the drive read-only. Use elevated Windows PowerShell inside the guest for each script command. Keep personal credentials and Microsoft accounts out of the guest.

1. Run `trial.ps1 ownerprep` once. The fixture renames the guest and its administrator, then shuts down. This tests that the Windows EXE works independently of the lab computer and account names. The provisioning script and the probes remain separate from the EXE.
2. Boot the same disk. Sign in with the disposable administrator password and run `trial.ps1 owner`. The test checks for both buttons and a single, fixed account. It tries an incorrect password once and compares the settings with their original values. When prompted, use the disposable administrator password and choose **Test on next boot**. Wait for the test to check setup and shut down. Keep this disk offline and use a separate overlay and firmware copy for each recovery test.
3. **Normal removal.** Start a fresh serial log, boot the first overlay and wait for both `RUN state=0` and `STARTUP state=0`. Reset QEMU and continue recording. Confirm the guest waits for a password. Sign in as the same administrator and run `trial.ps1 ownerremove`. Verify the combined log with `.\scripts\lab.ps1 verify --owner-trial $Log`. The independent probes report the target as `LabSeat` even after a rename. The Windows build does not use a serial port.
4. **Safe Mode.** Boot the second overlay, unlock and run `trial.ps1 ownersafe`. It removes a helper and the main account identifier, then requests one Safe Mode boot. Detach the drive. In Safe Mode, sign in with the administrator password and open the saved `Manager.exe` on the guest system drive. Check that only **Uninstall** is offered. Confirm removal and shut down. Reattach the test drive and start Windows normally. Sign in and run `trial.ps1 ownerverify` to compare with the saved settings.
5. Discard the writable test disks and their firmware copies. The disk saved after setup contains an encrypted disposable password.

### Account lock policy

Run `trial.ps1 ownerlockcheck` on a fresh copy from `ownerprep`. Leave the account's **Remove Lock Computer** policy unconfigured. The fixture temporarily writes a zero of the wrong registry type after the manager opens. It checks that **Test on next boot** refuses the change before password verification and leaves the original settings intact.

After the fixture restores the account setting and reports that the controls are ready, enter the disposable password and choose **Enable every boot**. The fixture repeats the conflict and waits up to 15 seconds for the service to pause fallback before pressing **Save changes**. The saved file and the Windows restart sign-in preference must remain in place.

The fixture checks that saving with a blank password fails. It removes the conflict for 1.8 seconds and checks that fallback stays paused. It restores the conflict, checks **Disable** and **Uninstall**, then restores the account setting. This test never sets the restriction to one. It does not reboot the paused installation.

#### Unexpected reset after a policy pause

1. Use a fresh copy from `ownerprep` with `--observe-sign-in` media. Run `trial.ps1 ownerlockreset`. Follow the same setup steps as for `ownerlockcheck`.
2. The fixture removes the invalid setting and leaves fallback paused. After `PASS ownerlockreset ready`, send one QEMU system reset within 120 seconds. Keep the same disk.
3. Before entering a password, save a copy of the serial log. Check for a fresh unexpected restart, unchanged Windows restart sign-in history, `Gauge paused=1 armed=0` and repeated vacant console readings. Check the password prompt. A submission, signed-in session or startup program before manual entry fails the test.
4. Sign in manually once. Verify the pause notice and wait for both Run and Startup programs in that session. Run `trial.ps1 ownerlockrecover` to check the manager, disable the app and restore the baseline. Discard the writable disk and firmware after shutdown.

This tests the decision to skip fallback. A manual sign-in cannot demonstrate protected automatic recovery.

### Upgrade an existing every-boot installation

For a prepared restart, use a fresh overlay from `ownerprep`. Run `trial.ps1 ownerarsopause`, enter the disposable guest password and choose **Enable every boot**. The fixture selects **Pause on major build changes**, changes only the saved build number and requests a restart with `shutdown /g`.

To test an existing installation, include the Windows EXE from `e853a75` as `Prior.exe` and run `trial.ps1 ownerarsopause -UpgradeNotice`. The fixture installs that release first. It chooses **Update app** in the new manager with the password field empty. It checks the confirmation, **Save changes** button, all five installed files, password file timestamp and ARSO preference before the restart.

Check for a new LSA 320 record and both startup probes running while locked. Check that the lock screen and password prompt are clear. Unlock and check the desktop warning and its 🥸 icon. Press Enter, close the warning with **X**, then lock and unlock again to check for duplicates.

Repeat on a fresh overlay. Choose **Shut down** from the sign-in screen before the first unlock. Power on and check the latest LSA 320 and Kernel-Boot 27 events. Windows may prepare ARSO again. Confirm the warning appears when you reach the desktop. Then shut down fully with `shutdown /s /t 0` and boot again. Check for manual sign-in followed by the same warning on the desktop. Discard the overlays afterwards.

For the upgrade tests, use another overlay from `ownerprep`. Include the previous Windows every-boot EXE from `fa6086a` as `Prior.exe` on a separate copy of the test drive alongside `Manager.exe`. The two installers stay separate. Use the same overlay and read-only drive for all three cases.

1. Run `trial.ps1 ownerupgrade`. In the earlier installer, enter the disposable guest password and choose **Enable every boot**. The fixture opens the new manager. It checks password rejection, then saves **Pause on major build changes** with a blank password field. It checks that the encrypted file moved to ProgramData with the same modification time, that the old copy is gone and that the folder permissions are restricted. It changes the saved revision in the app and shuts down.
2. Power on. Wait for the lock and both startup probes before unlocking. Run `trial.ps1 ownerrevision`. It checks that sign-in stayed active, saves the other pause and continue settings, then selects the major build option again. It changes the saved build number and shuts down.
3. Power on. Confirm the guest waits at manual sign-in with no password submission from the app. Sign in and run `trial.ps1 ownermajor`. It checks the pause and disables the app. It changes the disposable administrator password, tests both sign-in modes and replaces the saved password. It checks automatic removal by restarting the service with a different saved revision. It then checks a conflicting ProgramData folder, a fresh installation and manual removal. Discard the overlay afterwards.

The version tests change the app's comparison values. They leave the Windows version alone.

### Automatic Restart Sign-On

Start each case on a fresh copy of the renamed guest after `ownerprep`. Keep the serial log running from the boot before setup until removal. In the guest run `trial.ps1` with the case name. Enter the disposable password after the test checks rejection. Wait for the ARSO baseline in the log.

| Case | How to restart the guest |
| --- | --- |
| `ownermenu` | The fixture starts with the account opted out of ARSO. After it exits, use **Start → Power → Restart** inside Windows. |
| `ownerplan` | The fixture starts with the account opted in and requests a Windows restart with `shutdown /g`. |
| `ownerreset` | Use the updated test drive to record the crash history. Reset the disposable VM through QEMU within 120 seconds of `PASS ownerreset ready`. |
| `ownerplain` | The fixture uses `shutdown /r` without requesting ARSO. |
| `ownerpolicy` | The fixture disables ARSO in the guest before setup and uses `shutdown /g`. |

Wait for both startup probes before unlocking. For a prepared restart, look for a fresh LSA 320 record, locked Explorer and both probes in the same locked session. Unlock and run `trial.ps1 ownerremove`. Verify `ownermenu` and `ownerplan` logs with `.\scripts\lab.ps1 verify --arso $Log`. The verifier checks the service's decision, password removal and restoration of the saved settings. It checks Explorer samples through the last probe launch because Windows can deliver the manual unlock notification after polling detects the unlock.

For an extra restart after removal, use `trial.ps1 ownerremove -Restart` instead. Keep recording until the third boot reports the LSA record. Leave the guest at the password prompt. The verifier checks for the same record as before removal, an empty console and no startup probes. Setup and removal check the original machine policy and the new account preference separately.

For a boot without preparation, check the log with `.\scripts\lab.ps1 verify --fallback $Log`. It checks for unchanged ARSO evidence, one provider submission, input blocking, lock, input release and startup. To test an older ARSO event, perform a Windows restart with `shutdown /g /t 0` inside the guest before running `ownerreset`. Check that the nonzero baseline record stays the same after the reset. Discard the writable disk and firmware after each case.

### LSA Operational log

Use two fresh overlays from the powered-off `ownerprep` guest. Attach the same test drive to both. The tests check the log before setup, after a wrong password, after setup and during removal.

1. Run `trial.ps1 ownerlogoff`. The guest switches the log off. Enter the disposable password and choose **Enable every boot**. Wait for the planned restart and both locked startup probes.
2. Unlock and run `trial.ps1 ownerlogcold`. It checks that Windows prepared sign-in and shuts the guest down. Power on the same overlay. Wait for both probes again.
3. Unlock and run `trial.ps1 ownerlogend`. It checks the fallback decision, cancels removal once, then confirms removal. The log must be off and the settings must match the initial snapshot.
4. On the second overlay, run `trial.ps1 ownerlogon`. The guest switches the log on. Choose **Test on next boot** with the guest password. After the planned restart, unlock and run `trial.ps1 ownerremove`. The log must stay on.

### Every boot with and without Windows restart sign-in

Use one fresh copy of the renamed guest after `ownerprep`. Keep a continuous serial log from setup through removal. If QEMU starts a new log at power-on, combine both logs in boot order. Wait for the Run and Startup probes to report `state=0` and the LSA record to appear on each boot before proceeding.

1. Run `trial.ps1 owneralways`. After the wrong-password check, enter the disposable password and choose **Enable every boot**. The fixture requests a restart with `shutdown /g`.
2. After Windows handles the restart, unlock and turn off **Use my sign-in info** under **Settings → Accounts → Sign-in options**. Run `trial.ps1 owneroff`. It checks the opt-out and the service decision, then requests the same restart again.
3. After the fallback signs in and locks, reset QEMU while the session is still locked. On the next boot look for a fresh Kernel-Power event 41. Unlock and run `trial.ps1 ownerpower` to check the installation and shut Windows down fully.
4. Power on the same disk. After the probes run, unlock. To include Fast Startup, run `trial.ps1 ownerhybrid` to request a hybrid shutdown, power on, wait for the probes and unlock again. A resumed observer may skip the LSA report. The test requires a type 1 boot and a new request from the provider.
5. Run `trial.ps1 ownerend`. It verifies the boot and opt-out, tests cancellation and removal, compares the settings and shuts Windows down.
6. Run `.\scripts\lab.ps1 verify --every-boot $Log`. The check requires a fresh Windows preparation on the first restart and the same LSA record on the three full fallback boots. Discard the writable disk and firmware.

## Manager exercises

Use the [manager test image and trial script](../../docs/Manager.md#repeat-the-automated-tests). Keep the original HomeLab SMBIOS serial in every test. Use a separate disk overlay and firmware copy per case. The test service and script are separate from the manager.

### Trial and recovery

- Run `trial.ps1 once`. The test allows Windows automatic restart sign-on before installing. It checks the trial button, temporarily changes a backup script and restores it. Keep the installation on a disposable disk. Start a new serial log at the next boot. Wait for the lock and both Startup and Run reports. Reset QEMU and keep recording. After Windows offers manual sign-in, choose the recovery administrator and run `trial.ps1 spent`. Check the combined log with `.\scripts\lab.ps1 verify --trial $Log`. A successful trial deletes the password, so the usual vault access probe cannot verify its permissions.
- For the frozen watchdog test, use `.\scripts\lab.ps1 build --zig $Zig --output $Folder\frozen.img --frozen-watch`. This separate image deliberately stalls the service loop at its first health request. It cannot export a standalone manager. Use `once -Restart` on a fresh guest. Look for `Watch test frozen at request`, a negative health result, no input block and no submission. Reset and verify that Windows offers manual sign-in.
- Run `broken` on another copy. Check for manual sign-in after the watchdog detects the missing file. Sign in as the recovery administrator, run `damagedsafe` and boot the guest in Safe Mode. Open the copy of the manager on the guest system drive and uninstall. Boot normally, sign in as the recovery administrator and run `verify`.
- Use `profile` and supply a temporary password at the masked prompt. Sign in as TestDesk so Windows creates the profile. Configure a disposable local PIN through Windows Settings and sign out. Back in the recovery account, use `personal` with the app disc. The fixture creates an AppsFolder shortcut in the test account's Startup folder. Supply the same temporary password. Wait for the app window behind the lock. Unlock with the PIN and compare the session and app process IDs before and after unlock. Run `--require-app --require-vault` and check for `explorer_app_launches` equal to 1. This count requires the app launch monitor. It excludes Electron child processes.
- For the standalone test, use `-serial none` from the start. Attach only the manager EXE on read-only media. Create a standard local test account with a disposable password. Open the EXE as the recovery administrator, select the test account and choose **Test on next boot**. Shut down and detach the drive. Boot again with no serial port, verify the selected account at the lock screen and unlock it manually. In the installation folder, check `trace.log` for one submission, a lock and input release. This test has no independent monitoring service.
- The `solo` script offers a separate way to test recurring sign-in. It needs the test drive and serial port during setup. Detach both before the next boot and check the same local trace.

### Updates, power and repeated crashes

1. For a real update, install on an older HomeLab build, record the version and preference, then service that guest with a trusted offline Windows update. The optional `update` fixture expects the lab's own read-only disc with `update.ps1`. The repository does not include that disc. After reboot, verify the installed build, the manual sign-in prompt and the absence of both `Input held=1` and `Trial submitted=1`. Check the notice, then run `resume`. Test sign-in and removal on separate copies.
2. For the administrator check, run `admin`. The optional read-only E: drive can supply `T3CODE.ZIP` containing only a clean `program` directory and the application files. The script creates a fresh shortcut in the guest. Keep all personal settings, account data and live sessions out of the VM. Use `--require-app --require-vault` for the boot log. A denial applies to the unelevated app in that session.
3. Use `stress` to prepare a powered-off parent. Start a child. Wait at least 130 seconds after Explorer appears and check the lock, input release, Startup and storage results. Reset QEMU with `system_reset`. Repeat after the same checks. Earlier resets can send Windows into Automatic Repair. Save the initial boot separately. For 15 resets run `scripts/lab.ps1 verify --reset --boots 15` and `scripts/lab.ps1 verify --require-vault --boots 15` with the subsequent log paths. The first checks the lock and shell. The second requires Startup and storage evidence. Sampling cannot rule out every visible frame or prove that physical input was blocked.
4. On another child of the powered-off parent, add `-smbios type=2,product=HomeLabTest-combined`. The test service tries to stop the three helpers and watchdog once it sees a fresh password load and the automatic session marker. That marker can appear just before Windows receives the credentials. Use `HomeLabTest-late` to wait for the target session first. Check the actual counts, backup lock or sign-out, and manual access. Missed triggers are inconclusive.
5. Use `HomeLabTest-sleep` or `HomeLabTest-hibernate` for a single suspend request behind the lock. Wake a suspended VM with QMP `system_wakeup`. For hibernation, power on the same disk with the same firmware. Verify the same locked session, a resume event and no second submission. A rejected request or cold boot does not count.
6. To exercise version comparisons without changing Windows, use `HomeLabTest-` followed by `any`, `revision`, `major`, `continue`, `unknown` or `auto`. The fixture changes only the manager's saved comparison data, then restarts once. Only `revision` and `continue` should sign in on the second boot. Check removal with `verify` after `auto`.

## Build the media for the original script

Use 64-bit Windows, PowerShell 7, Python 3.10 or later, the .NET Framework 4.x compiler and Zig 0.13.0 with its standard library. Run the following from the repository root. Set `$Zig` to the compiler executable. Set `$Image` to a new file ending in `.img` outside the checkout.

```powershell
.\scripts\lab.ps1 build --zig $Zig --output $Image
```

The build uses `pythonw.exe` from `PATH` and produces a 16 MiB FAT16 image. The build directory is temporary. The image contains five executables, the provider DLL and the setup script. The build needs no account password. It does not download tools, Windows or T3 Code.

The build creates test media outside the checkout. It never installs the provider on the build machine.

## Run the local checks

Run the [local tests](../test_lab.py) from the repository root in PowerShell 7 with Python 3.10 or later. Use a test runner that captures standard output.

```powershell
.\scripts\lab.ps1 test
```

The tests check the setup drive contents, the disk image layout and the [log checker](../../scripts/verify_boots.py) with synthetic data. They do not boot Windows.

## Prepare the guest

1. Use Windows 11 Home x64 build 26300.10251. Set the computer name to `HomeLab`. Set up a local administrator named `LabUser`. Leave automatic sign-in off.
2. Use a Q35 machine with UEFI, a disk that identifies as QEMU and a serial port for the guest log. Set the SMBIOS serial with `-smbios type=1,serial=QemuLabEB922571`. Use `-nic none`. Do not share host folders or devices.
3. Attach the generated image as a read-only USB drive. For an app test, attach a second read-only drive containing `T3CODE.ZIP`. Use trusted application files from a clean installation you have permission to use. The archive must contain `program/T3 Code (Beta).exe`, its dependencies under `program/` and a matching Start menu shortcut named `menu.lnk`. Exclude user profiles and account data. Skip that drive to run the startup probes alone.
4. Sign in as `LabUser`. From an elevated Windows PowerShell prompt **inside the guest**, use `Get-Volume` to identify the 16 MiB USB drive. Drive letters can change. Run the generated copy of `prep.ps1` from that drive. The source template has a checksum placeholder. The build fills it with the hash of the test DLL.
5. At the masked prompt, enter a fresh disposable password of 18 random digits. Keep it available for manual unlocks during the run. Never use a real password or put it in a command, script, log or disk image.
6. Check the serial log for `SETUP VAULT SYSTEM DPAPI round trip confirmed` and then `SETUP READY`. If setup fails, discard the writable copy and start again from the clean base. Wait for Windows to power off and detach both drives. Keep the same writable disk, firmware variables and virtual hardware for the tests.

## Run the sequence

Record COM1 to a new file for each QEMU launch. A single file can contain several Windows boots. Wait for the lock, both startup probes and the `VAULT` result before typing the password. For app tests, also wait for `T3-WINDOW state=0`. Use the password you entered during setup for manual unlocks.

| Test | Action in the guest | Evidence |
| --- | --- | --- |
| Full shutdown | Power on after setup or after `shutdown /s /t 0` | One automatic sign-in followed by a lock |
| Restart | Run `shutdown /r /t 0` | New sign-in on the same disk |
| Unexpected reset | Issue QEMU's `system_reset` while the app runs | New boot and an unexpected shutdown event |
| Menu shutdown | With Fast Startup on, sign out, select Shut down on the sign-in screen and power on | New type 1 boot event, one automatic sign-in and a lock |
| Hybrid shutdown | From the signed-in desktop, run `shutdown /s /hybrid /t 0` and power on | Another type 1 event and a fresh input block |
| PIN unlock | In the guest, set up a separate disposable Windows Hello PIN under Settings → Accounts → Sign-in options. Repeat the hybrid shutdown and reset tests. Wait for the startup probes before using the PIN. | The provider loads the protected password. Windows offers PIN unlock and reports an unlock in the same session after PIN entry. |

[Microsoft describes the shutdown options](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown). A request for a hybrid shutdown does not establish that Fast Startup ran.

## Safety checks after sign-in

The prototype should attempt automatic sign-in once per boot. Neither action below restarts Windows. Check that the prototype respects your choice to lock the session or sign out.

| Action in the guest | Expected result |
| --- | --- |
| Unlock Windows and press `Windows + L` | Your apps keep running. Windows waits for you to unlock the desktop. |
| Unlock Windows and select **Sign out** or run `shutdown /l` | Your session ends. Windows stays at the sign-in screen. |

In the [QEMU tests](../../docs/TestResults.md#manual-lock-sign-out-and-fast-startup), neither action triggered another automatic sign-in.

## Check the log

Set `$Log` to the path of a captured serial log. Set `$Count` to the number of boots it should contain.

```powershell
.\scripts\lab.ps1 verify --boots $Count --require-vault --require-app $Log
```

For a log from one Fast Startup test, require evidence of a hybrid boot. A full boot cannot pass this check.

```powershell
.\scripts\lab.ps1 verify --boots 1 --require-hybrid --require-vault --require-app $Log
```

Omit `--require-app` for the two startup probes alone. The checker returns a non-zero status if evidence is missing. It checks for a new monitor start or a new type 1 boot event. It matches the Fast Startup record and session to the watchdog report. It also checks that the same helper reported an input block before submission and a release after it detected the lock.

The checker looks for app startup before the first unlock or sign-out. With `--require-vault`, the provider that submitted the password must report `vault_ready=1`. The standard account must report `read=denied write=denied sample=denied` in the same session. The sample is a separate test byte. See [security limits](../../docs/Security.md). Omit this flag only for older builds.

Verify the password prompt and manual lock separately. Serial writes can arrive late or go missing. Keep raw logs, images and screenshots outside Git.

## Test recovery after a password change

Use a separate writable copy. Sign in as the guest administrator and change the disposable local account password. Leave the stored copy unchanged. Restart the guest and check for one submission, a rejection (`Trial status=3221225581`) and a successful marker removal (`Trial cancel_error=0`).

The same input helper should report `held=1`, `cancelled=1` and `released=1` without a timeout. Dismiss the error before the 30-second limit and sign in manually with the new password. Check for `Entry route=manual` and Explorer. Restart and check that the provider skips automatic sign-in. Discard this copy. To test password updates, start with a separate [manager installation](../../docs/Manager.md).

On a separate copy with a valid password, check that the helper waits for the lock and never reports cancellation. Use the usual log checker for this successful boot.

## Test recovery with no stored password

Run this last on the disposable guest. Save the successful boot logs first. Sign out of `LabSeat`, sign in as the guest administrator and rename the prototype’s `Store` folder to `Missing` under its installation directory. Leave the Windows accounts and the credential provider in place. Restart the guest.

Check the new boot separately. Look for `Trial vault_ready=0` and `Trial cancelled=1` from the same provider process. Wait at least 30 seconds. The console should stay empty with no input block, no credential submission and no automatic session. Then sign in manually as `LabSeat` and check for `Entry route=manual`. The usual log checker expects automatic sign-in, so this control needs a separate check.

After testing, stop the guest and discard the writable disk, firmware copy and private test media.

### Trial, upgrade and removal checks

These checks need a fresh disposable Windows guest for each case. See the [Windows 11 Home results](../../docs/UpgradeTests.md) for the observed behaviour and the remaining limitations.

1. Choose **Test on next boot**. Check the saved boot number and UTC time against the latest Kernel-Boot event 27. Change just the saved time in the guest. The app must skip its password on the next boot.
2. Run `trial.ps1 ownerplan -PauseTrial` to simulate a build change. After a prepared restart, unlock and check the warning. Run `trial.ps1 ownerremove -PauseTrial` to check that the trial ended and the encrypted password is gone. Repeat with `ownerarsopause` and check that the recurring password remains.
3. With the previous version installed, leave the desktop warning open. Resume on the new version and check the five installed files against the manager resources. Repeat with a leftover `Helper.exe.new` in the installation folder.
4. Add a read permission for the guest administrator to the private folder. Check **Disable** and **Uninstall** separately. Confirm that each removes the encrypted password. Repeat removal in Safe Mode. Check that removal refuses redirected folders.
5. Put an unrelated file in the private folder. Check that uninstall preserves it. Move the file out and retry. Verify that the original account has opted out of Windows restart sign-in.
6. Repeat step 5 with the previous EXE for the first removal and the new EXE for the retry. Check the original account preference again.
7. Hold the trial password file open without delete sharing during the first pause. Release the handle and restart the service. Check that the file disappears and the trial stays inactive.
