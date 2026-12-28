# QEMU lab manager

For the Windows installer that uses the signed-in administrator, see the [Windows one-boot trial](WindowsTrial.md). This guide covers the separate lab build with a recovery administrator and a second test account.

The manager is one Windows executable. It contains the service, credential provider and helpers. Windows needs those components on the guest disk at boot. After setup you can detach the installer drive. Keep a copy of the EXE for managing or removing the installation.

**Only use the disposable, offline Windows 11 Home test image.** The session starts unlocked. The screen may be visible, and the keyboard and mouse may work before the lock takes effect. Read [Security limits](Security.md) before testing.

## Build and open the manager

Use the [build tools and guest configuration](../tests/qemu/README.md). Set `$Zig` to the Zig compiler. Choose new paths outside the checkout for `$Image` and `$Manager`, ending in `.img` and `.exe`. Run this from the repository root in PowerShell 7.

```powershell
.\scripts\lab.ps1 build --zig $Zig --output $Image --manager $Manager
```

The build produces the standalone x64 executable and a 16 MiB test drive with an identical copy named `Manager.exe`. The drive also contains a test script and two independent probes. The manager uses the .NET Framework installed in the guest.

1. Make a new writable copy of the clean HomeLab image. Keep the network off and attach the test drive read-only. Skip the original `prep.ps1` installation.
2. Keep the local administrator `LabUser` for recovery. Use a separate, enabled local account with a disposable password. The manager never creates a user.
3. Keep a copy of `Manager.exe` on the guest disk for recovery. As the recovery administrator, open the EXE inside the guest and approve elevation. Choose the local account and enter its Windows password. Never use a personal password or a Windows Hello PIN.
4. Choose **Test on next boot** for a trial or **Install and enable** for every boot. Wait for **One-boot trial ready** or **Enabled**. Restart the guest.

## One-boot trial

The trial installs the same components as the recurring option. Windows can attempt automatic sign-in on the next boot. Each later boot requires manual sign-in. This choice remains available after you disable automatic sign-in.

Open the manager before restarting to cancel with **Disable**. You can also enter the password and choose **Enable every boot** to switch to recurring sign-in.

The provider records the attempt as spent before it reads the password or blocks input. It then tries to delete the encrypted password file before returning to Windows. A crash or file error can leave the file on disk. Check the manager after a trial. **Trial ended** means that automatic sign-in is off. Choose **Disable** if the manager reports a remaining password.

The trial leaves the service, sign-in components and policy changes installed. To restore the original settings, use **Uninstall**. If the manager shows **Removal needed**, uninstall before trying another installation.

## Manage an installation

| Action | What changes |
| --- | --- |
| Save changes | Check and replace the saved password and update preference. This leaves the Windows account password unchanged. |
| Disable | Stop automatic sign-in, stop the service and delete the saved password. The components and policy changes stay installed. |
| Enable | Verify the current password and save a new encrypted copy. |
| Update and enable | Resume after Windows rejected the saved password. |
| Uninstall | Review what will change, then confirm removal or cancel. Keep the local account, files and Startup entries. |

An incorrect password in the manager leaves the current configuration alone. If the account password changes elsewhere, Windows can reject the saved copy during boot. The provider then asks the input helper to release the keyboard and mouse. A trial ends after that attempt. On recurring sign-in the manager shows **Paused**.

1. Dismiss the error with Enter. If the test tile stays selected, choose **Sign-in options** (**Options de connexion**) and select the key icon.
2. Use the current password for manual sign-in, or select the separate recovery administrator.
3. Open the manager as the recovery administrator. Enter the test account's current password and select **Update and enable**. You can also disable or uninstall without entering a password.

## Windows updates

Choose **After a Windows update** before enabling automatic sign-in. To change it later, enter the current account password and choose **Save changes**. The manager saves the Windows build and revision at the same time. In `26300.10251`, the build is `26300` and the revision is `10251`.

| Choice | Revision changes | Build changes |
| --- | --- | --- |
| Disable on any version change (recommended) | Pause | Pause |
| Disable on major build changes | Continue | Pause |
| Continue automatically | Continue | Continue |
| Uninstall on version change | Remove | Remove |

These settings apply while automatic sign-in is enabled. A downgrade counts as a change. If the service or provider cannot verify the version or the saved settings, Windows waits for manual sign-in. An unreadable version never authorizes removal.

**Pause** leaves the encrypted password in place. Sign in manually and open the manager as the recovery administrator. After verifying compatibility, enter the target account password and choose **Re-enable**. You can also choose **Disable** to erase the saved copy or **Uninstall** to remove the app. A pause stays in effect even if you roll back Windows.

**Remove** lets the service uninstall without prompting. It uses the installation's saved settings. Windows may keep a running component mapped until reboot. The manager queues that file for deletion under a unique name. Keep the standalone EXE on separate media in case you need to finish an interrupted uninstall.

## Uninstall in Safe Mode

Normal Windows keeps all the controls, including **Uninstall**. In Safe Mode, the provider skips automatic sign-in and the manager offers removal alone. The setup code also refuses installation, password changes, enabling and disabling in Safe Mode.

1. Boot the disposable guest in Safe Mode and sign in as the separate recovery administrator.
2. Open the local copy of the EXE. Choose **Uninstall**. Review the confirmation and select **Confirm removal** or **Cancel**.
3. Wait for the manager to report removal. Restart normally and sign in manually.

The [Safe Mode removal code](../src/managed/Recovery.cs) checks the guest firmware without Windows Management Instrumentation. It checks the service path and stopped state before deleting the service. For legacy installations only, it checks the location of the old share before removing its definition.

## What setup changes

- The [manager](../src/managed/Manager.cs) and [setup code](../src/managed/GuestSetup.cs) check the guest name, firmware serial, Windows Home edition and elevated recovery account. In normal Windows they also check the QEMU disk. Removing the app does not depend on a specific build.
- Setup installs **Always Locked Autologin** (service name `BenchWatch`) and registers a credential provider. It uses a protected folder under Program Files for the components and the [encrypted password](Security.md#how-the-guest-stores-the-password).
- The guest uses a synchronous logon script for the selected account. Setup creates two local script locations. It creates no `NETLOGON` share. It enables synchronous scripts and disables Windows automatic restart sign-on to avoid two automatic sign-in mechanisms. Both policies affect the whole guest.
- Setup records the previous policy values and which directories it created. It checks for conflicts before changing settings and enables sign-in last. A failed installation attempts to undo the changes. If an interruption leaves an incomplete installation, reopen the manager to uninstall it. If that fails, discard the writable copy.
- Uninstall removes the managed components, script assignment and stored password. It restores the policy values if they still match the installation. It leaves unrelated files and Startup entries alone. It cannot erase copies in older virtual disks, snapshots or memory dumps.

## Repeat the automated tests

Run [trial.ps1](../tests/qemu/trial.ps1) from the test drive in elevated Windows PowerShell **inside the guest only**. The script drives the form controls and reports events on COM1. Most setup cases generate a temporary password and add independent Run and Startup probes. The `solo`, `profile` and `personal` cases ask for a disposable 18-digit password at a masked prompt. The default action after setup is a full shutdown. Add `-Restart` for a Windows restart with `shutdown /g`.

| Argument | Starting point | Test |
| --- | --- | --- |
| `full` (default) | Clean copy | Reject blank and incorrect passwords, force rollback, install, update, disable, enable, cancel removal, uninstall, compare settings and reinstall. |
| `stale` | Clean copy | Change the Windows password after setup. Boot twice and check for only one rejected automatic attempt. |
| `recover` | Paused installation | Open the paused manager, set a fresh test password in Windows and update the saved copy. |
| `watch` | Clean copy | Leave the watchdog on manual start. The next boot should wait for manual sign-in. |
| `once` | Clean copy | Allow Windows restart sign-on, select the trial and check the warning for a damaged script. Restore the script before boot. |
| `spent` | Recovery account after the trial | Check the spent state, password removal and policy restoration after uninstall. |
| `broken` | Clean copy | Remove one backup script after setup. Check that the next boot requires manual sign-in. |
| `damagedsafe` | Recovery account after `broken` | Remove the helper and primary account identifier. Copy the manager and request one Safe Mode boot. |
| `solo` | Clean copy | Install without the test probes. Detach the media and serial port before booting again. |
| `profile` | Clean copy | Create a local administrator and prepare the startup probes. Sign in as TestDesk, set a disposable PIN and sign out. |
| `personal` | Recovery account after `profile`, with the app disc | Install the app and create a personal Startup shortcut using the Windows AppsFolder. |
| `remove` | Managed copy | Cancel once, then confirm removal. Boot again to check for manual sign-in. |
| `safe` | Clean copy | Run the full sequence, save the original settings and prepare a one-time minimal Safe Mode boot. |
| `verify` | Normal boot after Safe Mode removal | Compare the guest settings with the saved baseline. |
| `update` | Home 26300.9457 with the separate offline lab update disc | Install with the default preference, then run the guest update script. |
| `resume` | Paused after a version change | Set a fresh test password, re-enable through the form and check the service. |
| `admin` | Clean copy | Add the test account to Administrators. With the optional app disk, also create a guest T3 Code Startup shortcut. |
| `stress` | Clean copy | Interrupt removal, recover, compare settings, reinstall and prepare the [reset and fault exercises](../tests/qemu/README.md#manager-exercises). |
| `damage`, `interrupt` | Clean copy | Remove an installation with missing files and a damaged vault. The second case also interrupts restoration. |
| `revision`, `major`, `continue`, `auto`, `unknown`, `safechange` | Clean copy | Change the saved version for a boot test. The last case also selects Safe Mode once. |

The probes label the selected account `LabSeat` in the logs even when the account name differs. For recurring sign-in, capture a separate serial log for each boot. Check a successful boot with `.\scripts\lab.ps1 verify --require-vault --boots 1 $Log`. For a [trial and manual recovery](../tests/qemu/README.md#trial-and-recovery), keep both boots in one log and use `.\scripts\lab.ps1 verify --trial $Log`. Keep the disk and firmware together. Discard writable test copies when finished.

## What we observed

See [Windows update and recovery tests](UpdateTests.md) for the version-aware manager. The results below describe earlier builds.

On 2026-12-27 we tested the x64 manager in an offline QEMU guest running Windows 11 Home 26300.10251 with two virtual CPUs and 1536 MiB of RAM. The standard test account had a generated password with letters, digits, punctuation and an accented character. The recovery administrator stayed separate.

The form rejected a blank password and an incorrect one before setup. A file in the second logon script location then caused setup to stop after it had changed the two policies. The manager rolled back. The test compared the policies, service, provider and COM registrations, share, account identifier, logon script, lab registry key, installation directory, script directories and common Startup file hashes with the original values.

After a successful install, an incorrect password update left the existing file timestamp and activation unchanged. A valid update replaced the file. Disabling removed it and stopped the service. Enabling saved a fresh copy. We cancelled removal once, then confirmed it. The same comparison passed after uninstall. We reinstalled and detached the test drive.

| Boot | Block reported before submission | Sign-in to lock | Lock to Explorer | Lock to Startup probe |
| --- | --- | --- | --- | --- |
| Full shutdown, then power on | 22 ms | 2,614 ms | 3,102 ms | 72.9 s |
| QEMU reset while locked | 14 ms | 896 ms | 2,046 ms | 81.8 s |

Both boots passed the [log checker](../scripts/verify_boots.py) with the credential checks enabled. Windows logged events 41 and 6008 after the reset. The input helper reported release after checking the locked state. Both Run and Startup probes ran before manual unlock. The standard account could neither read nor write the encrypted file, and it could not decrypt a separate sample protected by the service.

An earlier manager build also passed the automatic restart checks after a normal Windows restart. The input helper reported blocking 13 ms before submission. The session locked in 2,891 ms and Explorer started 2,695 ms later. The provider gained an additional service process ID check after that run.

### Password change outside the manager

We changed the test account's Windows password after installation. On the first boot Windows rejected the stored password. The helper reported cancellation and successful release. It reported blocking input for 125 ms in total. Enter dismissed the error. The mouse opened the Windows password field through **Sign-in options**.

We reset QEMU again. Windows waited for manual sign-in. The log showed one submission and one input block across the two boots. We signed in as the recovery administrator and launched the standalone EXE directly. Windows asked for elevation and listed an unknown publisher because the build was unsigned. The manager displayed **Paused**. The recovery test updated the stored password and restored **Enabled**. On the next boot the session locked in 2,265 ms. The startup and credential checks passed.

### Service unavailable

We set the watchdog service to start manually, then booted the guest. The provider reported a service timeout. We saw no password submission, input block or automatic session. This tests a missing service at boot. An exit after the final check remains possible.

### Safe Mode recovery

We repeated the rollback, normal uninstall and reinstall checks with the Safe Mode build. The test prepared a one-time minimal Safe Mode boot in the guest. We detached the test drive and signed in manually as the recovery administrator. Starting the EXE from the guest disk showed **Uninstall** with no password field or other setup actions. Cancel returned to that screen. Confirming removal cleared the installation without asking for the saved password.

We shut down, reattached the independent test drive and booted normally. Windows waited for manual sign-in. The `verify` test found the same settings, account identifier and common Startup file hashes as before setup. We tested minimal Safe Mode. We did not test Safe Mode with Networking.

On a second copy, we restarted normally from the Safe Mode password prompt without uninstalling. We then reset QEMU while the automatic session was locked. Both normal boots passed the log checker and the three storage checks with the Safe Mode build. Windows recorded events 41 and 6008 after the reset.

| Boot with the Safe Mode build | Block reported before submission | Sign-in to lock | Lock to Explorer | Lock to Startup probe |
| --- | --- | --- | --- | --- |
| Restart from Safe Mode | 32 ms | 2,154 ms | 2,648 ms | 70.4 s |
| QEMU reset while locked | 18 ms | 935 ms | 1,885 ms | 87.8 s |
| Full shutdown from Safe Mode, then power on | 27 ms | 1,945 ms | 2,537 ms | 76.3 s |
| Shut down from the lock screen, then Fast Startup | 32 ms | 2,705 ms | 3,211 ms | 26.6 s |

All four boots passed the log checker with `--require-vault`. We confirmed a type 0 boot after the full shutdown. After selecting **Shut down** from the lock screen, we powered the guest back on. Windows recorded a new type 1 boot. The provider waited 515 ms for the watchdog to confirm Fast Startup. That log also passed with `--require-hybrid`.

### Test limits

These are individual measurements. The crash test used a sudden QEMU reset. We used two probes for these four boots. A [later test with T3 Code and Windows Hello](TrialTests.md#t3-code-and-windows-hello) confirmed that a PIN unlocked the same local session. We kept live threads and Microsoft accounts out of the guest.
