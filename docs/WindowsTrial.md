# Windows setup and removal

Choose between a one-boot trial and automatic sign-in on every boot. Both use the administrator sitting at the PC. Setup never creates a user. It does not require a separate administrator.

The project targets Windows PCs. We run the tests in [disposable QEMU guests](../tests/qemu/README.md#windows-installer). The [lab manager](Manager.md) is a separate build for experiments with recurring sign-in and recovery.

## What to check first

- **Windows.** This build targets native x64 Windows 10 version 1709 or later and Windows 11 with .NET Framework 4.x. Setup checks the processor architecture with [IsWow64Process2](https://learn.microsoft.com/en-us/windows/win32/api/wow64apiset/nf-wow64apiset-iswow64process2). See the [tested configuration](#tested-configuration) below.
- **Account.** Use the active console session. Windows must resolve your account to a local user and accept its password for interactive sign-in. Setup checks that your session, the elevated process and the verified password all identify the same user. It refuses to select another administrator during elevation.
- **Microsoft accounts.** A linked account can have a local Windows name. Seeing that name in setup does not prove that the password will work at boot. We have not tried this with a Microsoft account. If Windows rejects the password, stop. Repeated attempts can lock the account.
- **Recovery.** Keep the EXE on a local disk. Make sure you know the account password. Safe Mode requires a way to sign in as an administrator before you can open the uninstaller. A separate recovery administrator is useful if the main account becomes inaccessible.
- **Exposure.** The app's fallback starts an unlocked session. Input blocking can end early and a person nearby may see the screen. A Windows administrator can recover the saved password. Read [Security limits](Security.md).

## Removal and Windows settings

If removal stops, Windows restart sign-in can stay on even after the app deletes its password. If you recognise an unrelated file in the private folder, move it to a safe place. Leave files you do not recognise alone. Open the EXE again and choose **Uninstall**. [Recovery test results](UpgradeTests.md#recovery-checks)

A retry uses the original account identifier when it is still available. This also covers a previous release that removed the service before it could turn off Windows restart sign-in.

Windows can refuse a setting change even after the app has removed its files. If the warning says the app is gone, check the named setting in Windows Settings or Event Viewer. Automatic removal can show this warning only if a console session can receive it.

If a paused trial cannot delete its password, the service tries again the next time it starts while the trial remains paused. The trial stays inactive.

## Build

Use the [Windows build tools](../tests/qemu/README.md#build-the-media-for-the-original-script) and PowerShell 7. Set `$Zig` to the compiler path. Run this command from the repository root.

```powershell
.\scripts\lab.ps1 build --zig $Zig --owner-trial
```

Point your desktop shortcut to `artifacts\windows\Always Locked Autologin.exe`. Each successful build replaces the EXE at that path. If compilation fails, the previous EXE stays in place. Close the EXE before you rebuild.

The EXE contains the service, sign-in provider, input and lock helpers and backup script launcher. Rebuilding the EXE leaves installed components unchanged.

### Separate QEMU test build

To keep the desktop EXE unchanged, set `$Manager` and `$Image` to new EXE and IMG paths outside the checkout.

```powershell
.\scripts\lab.ps1 build --zig $Zig --owner-trial --manager $Manager --output $Image
```

The test drive contains the same EXE as `$Manager` and separate probes. The manager never installs probes or provisioning scripts. The [lab build](Manager.md) requires an output image and omits `--owner-trial`. The two versions refuse to manage one another's installations.

## Choose how often to sign in

1. Open the Windows EXE as the signed-in administrator. Check the account under **Set up automatic sign-in**. If you already see **Enabled on every boot**, [change your settings](#change-your-settings) instead.
2. Enter the Windows account password. Never enter a Windows Hello PIN. Choose **Test on next boot** or **Enable every boot**. Windows checks the password before the installer changes settings.
3. Wait for **One-boot trial ready** or **Enabled on every boot**. Successful setup turns on Windows restart sign-in for your account. The app does not restart the PC. Choose **Uninstall** to cancel, or restart when ready.
4. Unlock normally when you return. If Windows waits for you to sign in, use its usual sign-in options.

**Test on next boot** gives the app one boot to try. If the app handles sign-in, it spends the trial before reading the password and tries to delete the file after submitting it. Open the EXE again to check the status. **Trial ended** means the attempt was spent. It does not confirm that Windows authenticated or locked successfully. Choose **Uninstall** to finish cleanup.

**Enable every boot** keeps the encrypted password for later boots, including after a Windows-managed restart. The app can try once per boot. Locking, unlocking and signing out do not start a new boot.

## Change your settings

Open the latest EXE from the account that set up automatic sign-in. Under **After a Windows update**, choose what the app should do.

| Choice | What the app does |
| --- | --- |
| Pause on any version change (recommended) | Pauses when the build or revision changes. This is the default. |
| Pause on major build changes | Pauses when the number before the dot changes. It accepts a new revision after the dot. |
| Continue automatically | Keeps trying on new Windows versions, including untested builds. |
| Uninstall on version change | Removes the app and saved password without another prompt when the service starts after a build or revision change. |

These choices control the app. If the app cannot verify the version or setting, it skips automatic sign-in. A pause leaves your Windows restart sign-in setting alone. If Windows prepared ARSO for the update, Windows can still sign you in and lock the session. A later boot without ARSO requires manual sign-in while the app stays paused.

With **Enable every boot**, a pause keeps your saved password. With **Test on next boot**, the service ends a paused trial and tries to delete the password. The app checks both the event number and UTC time of the boot when you scheduled the trial. A reused event number alone cannot confirm that boot.

## Update the app

Open the latest EXE from the account that set up automatic sign-in. For an active every-boot installation, the manager compares the five installed files with the copies inside the EXE. It also checks whether the password still needs to move to ProgramData. The manager does not contact GitHub or decide which EXE is newer. An older EXE can also contain different files. After updating to v0.1.1, keep the new EXE for removal. The v0.1.0 uninstaller does not recognise `Notice.exe` and can stop before it finishes. If that happens, run **Uninstall** again with the v0.1.1 EXE.

An interrupted update can leave a temporary `.new` file beside an installed component. **Update app** removes these temporary copies even when all five installed files already match.

Choose **Update app** to install this copy. The app keeps the saved password if you leave the field blank. Enter your current Windows password to replace it. The button also saves your selected Windows update option. After a successful update, look for **App updated** and **Save changes**.

If automatic sign-in is off, updating does not start on its own. Set up a new trial or enable every boot when you want to use the app again. For **Upgrade from an earlier trial**, uninstall first and set up again with the latest EXE. Safe Mode still offers removal only.

If the earlier version stored your encrypted password in the installation folder, **Update app** moves it to [the private folder in ProgramData](Security.md#where-the-windows-app-saves-the-password). Both folders must be on the same volume. Keep the new EXE for removal.

If the manager says the update disabled automatic sign-in, enter your Windows password and choose **Enable every boot** to set it up again. If you already uninstalled the previous version, choose your update setting during setup and enter your password again.

To switch modes, enter the current Windows password and choose **Test on next boot** or **Enable every boot**. After a pause, check compatibility before enabling the app again. Enabling records the current Windows version for future comparisons.

**Disable** removes the saved password, stops the service and turns off ARSO for the account. The components stay installed. Enabling again turns ARSO on. Changing the update setting on an active installation preserves your ARSO preference. Safe Mode still offers removal only.

## Planned restarts

Use **Start → Power → Restart**. The app checks for [Automatic Restart Sign-On (ARSO)](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-) on the next boot. It needs no special restart button. The Windows setting allows ARSO. Whether Windows actually prepares sign-in depends on the restart and the account.

If you turn ARSO off in **Settings → Accounts → Sign-in options** after setup, the app leaves the switch off. It can still sign you in when Windows has no new preparation. Uninstall to stop both paths.

The app steps aside when Windows prepares sign-in, reports a preparation failure or the app cannot verify the boot. You may need to sign in manually. With **Enable every boot**, the app checks again at the next boot. With **Test on next boot**, a Windows preparation or reported failure spends the trial. A missed boot prevents a later trial attempt. [How detection works](Security.md#how-the-app-detects-a-prepared-restart)

## The Windows sign-in log

The app checks the **LSA Operational** event log to see whether Windows prepared automatic sign-in. This log covers the whole PC.

- If the log is off, setup tells you it will turn it on. Opening the EXE or entering a wrong password leaves the log unchanged.
- After Windows accepts your password, setup turns the log on if needed. Both setup options use the same check.
- Uninstall and setup rollback turn the log back off if setup turned it on. They leave a previously enabled log alone. The app never clears the log.

If Windows cannot save the change or read the log, setup cannot finish. If the log becomes unavailable later, the app skips sign-in. It does not turn the log back on during startup.

The [ARSO account setting](#planned-restarts) works differently. Uninstall always requests that Windows turn it off for the original account.

## Removal and recovery

Setup installs the service and sign-in components, assigns a local logon script and sets the machine policy to run logon scripts synchronously. It records the previous settings and attempts to roll back a failed installation. It enables ARSO for the selected account. It leaves the machine's ARSO policy and other accounts alone.

If you still have the first Windows trial installed, uninstall it before installing this version. That build disabled ARSO for the whole PC. The new manager recognises that installation for removal, restores the previous machine policy from its backup and turns off ARSO for the original account.

**The end of the trial stops the app's attempts.** Windows can still use ARSO independently. The software and policy change stay in place. A skipped attempt, crash or deletion failure may leave the encrypted password file on disk.

Open the same EXE and choose **Uninstall**, then **Confirm removal**. The uninstaller removes the saved password, service, provider and scripts. It restores previous policy values if they still match the installed settings. **It turns off ARSO for the original account even if it was on before setup.** If Windows refuses that change, the manager warns you to turn off restart sign-in in **Settings → Accounts → Sign-in options**. Your Windows account and Startup shortcuts stay in place. Windows may finish deleting a component at the next restart.

In Safe Mode the manager only offers removal. The uninstaller does not ask for a password or depend on a working service, an unchanged Windows build or the original user being the person carrying out the removal. If Windows cannot start or you cannot sign in as an administrator, the EXE alone cannot recover the computer.

## Tested configuration

The Windows installer tests use an offline Windows 11 Home x64 guest on build `26300.10251`. We renamed the computer and its local administrator before installation. No personal account, physical laptop, Windows Hello PIN or Microsoft sign-in was used for these tests.

### Editing an existing installation

We installed the previous every-boot release and opened the new EXE. Windows rejected an incorrect replacement password. The original password file and update choice stayed in place. We then selected **Pause on major build changes**, left the password blank and clicked **Save changes**. The service moved the encrypted file to ProgramData. Its modification time stayed the same and the original file was gone. Only SYSTEM and administrators had access to the new directory.

To simulate updates, we changed the version numbers in the app's saved settings. Windows itself stayed on `26300.10251`.

With only the revision changed, the app signed in after a full shutdown. It reported blocking input 159 ms before submission. Windows confirmed the lock 2.38 seconds after sign-in. Explorer started 4.59 seconds after the lock. Both startup probes ran while locked. Windows denied the unelevated probe both read and write access to the encrypted file.

When we changed the saved build number and powered on without ARSO, the app made no sign-in attempt and never requested an input block. We signed in manually and saw the pause warning. The manager still showed **Pause on major build changes**.

We also tested disabling, switching between both sign-in modes and replacing a password. We selected **Uninstall on version change** and restarted the service with a different saved revision. Automatic removal deleted the private folder and restored the settings in the snapshot. Setup left an unrelated folder with the same name untouched. After removing that test folder, we verified fresh setup and confirmed that manual uninstall also removed the private folder.

### When Windows prepared ARSO and the app paused

When the app pauses, its desktop helper waits for the signed-in account's console session to be unlocked and for the Windows desktop to be ready. The logon script finishes without waiting for the warning. Closing the window leaves the app paused. You can review your settings in the manager.

#### Desktop warning test

We installed the previous Windows build of the app with **Enable every boot** and **Pause on major build changes**. In the new EXE, we left the password blank and clicked **Save changes**. The installed logon helper changed and its hash matched the new registration. The password file's modification time, the update choice and the Windows ARSO preference stayed the same.

We simulated a major Windows update by changing the build number saved by the app. Windows stayed on Home `26300.10251`. We requested a restart with `shutdown /g`. A new LSA 320 event confirmed Windows prepared ARSO. The app made no password submission. Both startup probes ran in the locked session.

The lock screen and password prompt were clear. After we unlocked, the desktop showed one warning with a close button in the top right. Pressing Enter left the warning open. Clicking **X** closed it. Locking and unlocking the same session again did not bring it back.

We repeated the upgrade and prepared restart with the 🥸 icon on the warning. Before unlocking, we chose **Shut down** from the sign-in screen. Windows recorded a second LSA 320 event. On power-up, Windows used Fast Startup (Kernel-Boot event 27, type `0x1`) and signed in again. Both startup probes ran while locked. The warning appeared with the app icon after we unlocked. Enter left it open and **X** closed it.

We also tested a full shutdown with `shutdown /s /t 0`. On power-up, the last ARSO event was unchanged. Windows waited for manual sign-in. The app submitted no password and requested no input block. The warning appeared on the desktop after sign-in.

#### Earlier lock screen warning

On the previous release we chose **Pause on major build changes** and **Enable every boot**. We changed only the app's saved build number and requested a Windows restart with `shutdown /g`. The update was simulated. Windows performed a real [Automatic Restart Sign-On](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-).

Windows recorded a new LSA event 320. The first session check found Explorer running behind the lock. The app made no password submission and requested no input block. The pause warning appeared on the lock screen. Both the Run and Startup folder probes launched while locked, before anyone acknowledged the message.

The warning also appeared over the password prompt. Pressing Enter there submitted a blank password to Windows. Clicking **OK** on the warning dismissed it. After clearing the password error, we unlocked the same session with the correct password.

### Tests with the LSA log off and on

We switched the log off in a disposable guest. Opening setup and submitting a wrong password both left it off. **Enable every boot** turned it on after Windows accepted the password.

Windows recorded a new event 320 on the planned restart. The app did not submit its password. The first session sample showed a lock.

We then shut Windows down fully and powered the guest back on. The last event 320 had the same record number. The app handled sign-in. Its helper reported blocking input 252 ms before submission. Windows reported a lock 1.077 seconds after sign-in. The helper reported releasing input after it detected the lock. Both startup probes ran while locked on both boots.

Cancelling removal left the log on. Confirming removal turned it back off. The settings matched their original snapshot.

On a second copy, we started with the log on. **Test on next boot** left it on. Windows prepared the restart. Both probes ran while locked. The trial ended and the app deleted its password file. Uninstall left the log on and restored the settings in the snapshot.

These runs covered normal removal. We did not force a failure during installation or repeat Safe Mode removal with this change. [Repeat the log checks in QEMU](../tests/qemu/README.md#lsa-operational-log)

### Every boot and manual ARSO opt-out

We tested **Enable every boot** on a single installation. The exported EXE and the copy on the test media matched byte for byte. The wrong-password check left the original settings intact. With the correct password, setup enabled ARSO for the account and left the machine policy unset.

| Boot | What handled sign-in? | Time from sign-in to confirmed lock |
| --- | --- | --- |
| Planned restart with `shutdown /g` | Windows prepared ARSO. The app did not submit a password. | Already locked at the first observation |
| Same restart after we turned off **Use my sign-in info** in Windows Settings | The app | 1.063 s |
| QEMU reset while locked | The app | 0.960 s |
| Power-on after a full shutdown | The app | 1.181 s |
| Power-on after a hybrid shutdown | The app | 1.997 s |

On all five boots, Explorer and both startup probes ran behind the lock before manual unlock. On each fallback boot the service approved password access, the input helper reported blocking input before submission, the service checked again, and the provider submitted once. The helper reported a lock before releasing input. These observations cannot establish continuous protection.

Windows recorded one new LSA 320 event on the first restart. We switched ARSO off through Settings in the guest. The full boots that followed still showed the same old event. The service kept the fallback enabled and left the account switch off. The last boot was a verified type 1 Fast Startup. Cancelling removal kept the installation. Confirming removal cleared the saved password, restored the settings covered by the snapshot and left ARSO off.

The first implementation missed a simulated crash because the new System event number was lower. The revised service [checks the boot time as well](Security.md#how-the-app-detects-a-prepared-restart). In the repeat test the record dropped from 900 to 893, Windows logged an unexpected shutdown and the fallback ran. See the [QEMU procedure](../tests/qemu/README.md#every-boot-with-and-without-windows-restart-sign-in) and [log verifier](../scripts/verify_boots.py).

On a fresh guest copy, we used **Test on next boot** with the same EXE. Windows prepared the restart. The app skipped its password, the trial ended and the encrypted password file was absent. Both probes ran while locked. The same administrator uninstalled the app and the account's ARSO switch was off.

### Windows trial with ARSO

We compared the exported EXE with the manager on the QEMU drive. They matched byte for byte. The [test guide](../tests/qemu/README.md#automatic-restart-sign-on) explains how to reproduce the runs.

**Start menu restart.** We started with ARSO off for the account. Entering a wrong password left it off. Successful setup turned it on and left the machine policy unset. We closed the manager and used the Windows Start menu. Windows logged a new LSA event 320. The first sample already showed a locked session with Explorer. The Run and Startup folder probes each started once in that session and both reported a lock before we entered the guest password.

After unlocking, we checked the manager's ARSO message and the service's recorded decision. The trial had ended. The activation marker and encrypted password file were gone. The log showed no provider submission or input block by the app. Cancelling removal kept the installation.

**Restart after uninstall.** Confirming removal turned ARSO off for the original account and restored the other settings in the snapshot. We requested a restart with `shutdown /g`. The last LSA 320 record stayed the same. Windows waited at the password prompt with an empty console session. Neither startup probe ran.

**ARSO already on before setup.** We repeated the test with the final EXE that includes the 🥸 icon. We confirmed the icon in the manager window and requested a restart with `shutdown /g`. Windows prepared sign-in and both probes started locked. Removal set the original account's ARSO preference to off. The Start menu and crash runs used the same sign-in code before the icon was added.

**Simulated crash with an earlier ARSO record.** In an initial run, a reset shortly after setup left the guest without the registered service. The provider timed out, deleted the password file and waited for manual sign-in. Setup now verifies and flushes the service registration before reporting success.

On the repeat run we used Windows ARSO before setup, then reset QEMU about 11 seconds after setup finished. Windows logged the unexpected shutdown. The ARSO record number stayed the same. The app submitted once and reported deleting the saved password file. The input helper reported blocking input before submission and releasing it after lock confirmation. Windows reported a lock 0.857 seconds after sign-in. Explorer started 3.759 seconds after the lock. Both startup probes reported a locked session. Uninstall turned the account's ARSO preference off.

The probes cannot see the period before their first sample. This test establishes that the apps started behind the lock. It does not measure a zero-second lock time or guarantee a continuously locked desktop.

### Earlier Windows trial

The original Windows trial disabled ARSO. Its exported x64 EXE matched the copy on the test drive byte for byte. The independent guest probes recorded the following results on one run.

| Check | Observation |
| --- | --- |
| Wrong setup password | Windows rejected it. The settings snapshot matched the original. |
| Correct password | Setup selected only the signed-in administrator. It installed the service and armed one attempt. |
| Input | The input helper reported a block 60 ms before password submission and released input after detecting the lock. |
| Sign-in | The provider recorded one submission, successful deletion of the encrypted password file and successful authentication. |
| Lock | The guest reported a lock 1.989 seconds after sign-in. Explorer started 3.572 seconds after that lock. |
| Startup | The Run and Startup probes both reported a locked session before any manual unlock. |
| Simulated crash | A QEMU reset after both probes started led to manual sign-in. The log showed one submission in two boots. |
| Normal removal | The same administrator signed in manually. The manager showed **Trial ended** and the saved password file was absent. Cancelling removal kept the installation. Confirming it restored the original settings. |

On a second copy, the guest reported a lock 1.613 seconds after sign-in. Both startup probes ran behind the lock. After a manual unlock, the test stopped the service and deleted the helper and primary account identifier. With the test drive detached, the same administrator opened the EXE in Safe Mode. The only available action was **Uninstall**. After removal and a normal boot, the snapshot matched the original settings and no retired components remained.

The snapshot covers the two Windows policies, service, provider and COM registrations, application configuration and folder, logon script assignment and folders, account identifier, network logon share and common Startup files. It does not check every Windows setting.

The [two-boot verifier](../scripts/verify_boots.py) checked the order of the sign-in, lock and input events and the reports from the Run and Startup probes. These are timings from one run. The probes cannot establish that input was continuously blocked. They do not measure T3 Code thread recovery.
