# Windows one-boot trial

The Windows build uses the administrator sitting at the PC. You can try automatic sign-in once and remove it using the same account. Setup never creates a user. It does not require a separate administrator.

The project targets Windows PCs. We run the tests in [disposable QEMU guests](../tests/qemu/README.md#windows-installer). The [lab manager](Manager.md) is a separate build for experiments with recurring sign-in and recovery.

## What to check first

- **Windows.** This build targets native x64 Windows 10 version 1511 or later and Windows 11 with .NET Framework 4.x. The version check is a minimum requirement. See the [tested configuration](#tested-configuration) below.
- **Account.** Use the active console session. Windows must resolve your account to a local user and accept its password for interactive sign-in. Setup checks that your session, the elevated process and the verified password all identify the same user. It refuses to select another administrator during elevation.
- **Microsoft accounts.** A linked account can have a local Windows name. Seeing that name in setup does not prove that the password will work at boot. We have not tried this with a Microsoft account. If Windows rejects the password, stop. Repeated attempts can lock the account.
- **Recovery.** Keep the EXE on a local disk. Make sure you know the account password. Safe Mode requires a way to sign in as an administrator before you can open the uninstaller. A separate recovery administrator is useful if the main account becomes inaccessible.
- **Exposure.** The app's fallback starts an unlocked session. Input blocking can end early and a person nearby may see the screen. A Windows administrator can recover the saved password. Read [Security limits](Security.md).

## Build

Use the [Windows build tools](../tests/qemu/README.md#build-the-media-for-the-original-script) and PowerShell 7. Set `$Zig` to the compiler and `$Manager` to a new EXE path outside the checkout.

```powershell
.\scripts\lab.ps1 build --zig $Zig --manager $Manager --owner-trial
```

The EXE contains the service, sign-in provider, input and lock helpers and backup script launcher. To also build the test drive, add `--output $Image` with a new IMG path outside the checkout. The drive contains an identical EXE and separate probes. The manager never installs probes or provisioning scripts. The [lab build](Manager.md) requires an output image and omits `--owner-trial`. The two versions refuse to manage one another's installations.

## Try once

1. Open the Windows EXE as the signed-in administrator. Check the account shown under **Try one automatic sign-in**. Setup checks for conflicting services, sign-in settings, scripts and installation files before showing the password field.
2. Enter the Windows account password. Never enter a Windows Hello PIN. Choose **Test on next boot**. Windows checks the password before the installer changes settings. Successful setup turns on Windows restart sign-in for your account.
3. Wait for **One-boot trial ready**. The app does not restart the PC. Choose **Uninstall** to cancel, or restart when ready.
4. On the next boot the app checks whether Windows prepared automatic sign-in. If it did, the app leaves sign-in and locking to Windows. Otherwise the app can use its own provider. The provider spends the trial before reading the password and tries to delete the file after submitting it. Use the usual sign-in options if Windows waits for you.
5. Open the same EXE after signing in. **Trial ended** means the attempt was spent. It does not confirm that Windows authenticated or locked successfully. Choose **Uninstall** to finish cleanup.

## Planned restarts

Use **Start → Power → Restart**. The app checks for [Automatic Restart Sign-On (ARSO)](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-) on the next boot. It needs no special restart button. The Windows setting allows ARSO. Whether Windows actually prepares sign-in depends on the restart and the account.

Open the EXE after unlocking. **Windows prepared automatic sign-in (ARSO)** means the service detected a new preparation and stepped aside. If Windows reported a preparation failure, the app also skips its attempt. Either outcome spends the trial. A new boot without preparation, such as a crash, can use the app's fallback if the trial is still ready. A missed boot, an unreadable boot record or a change to the Windows version prevents a later attempt by the app. [How detection works](Security.md#how-the-trial-detects-a-prepared-restart)

## Removal and recovery

Setup installs the service and sign-in components, assigns a local logon script and sets the machine policy to run logon scripts synchronously. It records the previous settings and attempts to roll back a failed installation. It enables ARSO for the selected account. It leaves the machine's ARSO policy and other accounts alone.

If you still have the first Windows trial installed, uninstall it before installing this version. That build disabled ARSO for the whole PC. The new manager recognises that installation for removal, restores the previous machine policy from its backup and turns off ARSO for the original account.

**The end of the trial stops the app's attempts.** Windows can still use ARSO independently. The software and policy change stay in place. A skipped attempt, crash or deletion failure may leave the encrypted password file on disk.

Open the same EXE and choose **Uninstall**, then **Confirm removal**. The uninstaller removes the saved password, service, provider and scripts. It restores previous policy values if they still match the installed settings. **It turns off ARSO for the original account even if it was on before setup.** If Windows refuses that change, the manager warns you to turn off restart sign-in in **Settings → Accounts → Sign-in options**. Your Windows account and Startup shortcuts stay in place. Windows may finish deleting a component at the next restart.

In Safe Mode the manager only offers removal. The uninstaller does not ask for a password or depend on a working service, an unchanged Windows build or the original user being the person carrying out the removal. If Windows cannot start or you cannot sign in as an administrator, the EXE alone cannot recover the computer.

## Tested configuration

The Windows installer tests use an offline Windows 11 Home x64 guest on build `26300.10251`. We renamed the computer and its local administrator before installation. No personal account, physical laptop, Windows Hello PIN or Microsoft sign-in was used for these tests.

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
