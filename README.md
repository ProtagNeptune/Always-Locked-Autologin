# Always Locked Autologin

The goal is to **sign you in automatically once per boot** so your usual apps can start before you unlock the desktop.

For example, after a crash, Windows can sign you in and open T3 Code from the Startup folder. When you return, you unlock Windows with your password or Windows Hello PIN.

> [!WARNING]
> **Windows signs in before it locks.** The desktop can be visible and input can resume during that gap. This is experimental software. We run installation and sign-in tests in disposable QEMU virtual machines.

## What can I do with the app?

The [Windows installer](docs/WindowsTrial.md) lets the administrator who is using the PC try one automatic sign-in. It works independently of the QEMU tools. The app leaves your Startup folder alone.

| When | What the Windows trial does | What you do |
| --- | --- | --- |
| Setup | Checks your account and password before installing | Enter your Windows password and choose **Test on next boot** |
| Next normal boot | Asks Windows to block input, signs you in once and requests a lock | Unlock Windows as usual |
| Later boots | Leaves sign-in to you | Sign in manually |
| Cancel or clean up | Removes the service, saved password and sign-in components and restores settings | Open the same EXE and choose **Uninstall** |

**Uninstall after the trial.** The service and settings stay in place after the attempt. Safe Mode skips automatic sign-in and offers only removal. You must still be able to sign in as an administrator.

If the Windows build or revision changes, the trial stops. An encrypted password file can remain until you uninstall.

## Does a planned restart use Windows' own automatic sign-in?

**No.** Integration with Windows Automatic Restart Sign-On (ARSO) is a proposal. Both builds use the app's own sign-in provider for planned restarts, full shutdowns followed by power-on and restarts after a crash.

Setup disables ARSO for **all users on the PC** so Windows and the app cannot both try to sign in. ARSO stays disabled even after the one-boot trial ends. **Uninstall** restores the previous policy if it still matches the value set by the app. [See the restart and shutdown tests](docs/TrialTests.md#windows-restart-sign-on).

## What about every boot?

Automatic sign-in on every boot is the goal. The [separate lab manager](docs/Manager.md) already supports **Install and enable**, password changes, **Disable** and [four Windows update options](docs/Manager.md#windows-updates). The current Windows build offers the one-boot trial only.

The [Windows update and recovery tests](docs/UpdateTests.md) cover an actual update from `26300.9457` to `26300.10251`. If Windows starts Automatic Repair after repeated crashes, sign-in and Startup apps must wait until Windows boots normally.

## What happens when Windows starts?

In the [Windows installer test](docs/WindowsTrial.md#tested-configuration), Windows reported a lock **1.99 seconds after sign-in**. Explorer and both test apps started while the session was locked. After a simulated crash, Windows waited for manual sign-in.

The table below shows [earlier tests of the lab manager](docs/Manager.md#safe-mode-recovery) with automatic sign-in enabled on every boot. Both builds used local accounts in an offline Windows 11 Home virtual machine on build 26300.10251.

| How Windows started | Automatic sign-in? | Input block reported? | Result |
| --- | --- | --- | --- |
| Restart into normal Windows | Yes | Yes | Locked after 2.15 s |
| Restart after a simulated crash | Yes | Yes | Locked after 0.94 s |
| Power on after a full shutdown | Yes | Yes | Locked after 1.95 s |
| Power on with Fast Startup | Yes | Yes | Locked after 2.71 s |

**Startup apps ran while Windows was locked on all four boots.** Each time measures one run from sign-in to lock.

- In the [one-boot trial](docs/TrialTests.md), Windows signed in and locked once. After a simulated crash it waited for manual sign-in.
- In a [separate test with automatic sign-in on every boot](docs/TrialTests.md#t3-code-and-windows-hello), T3 Code opened once from the user's Startup folder while Windows was locked. A Windows Hello PIN unlocked the same session.
- [15 simulated crashes](docs/UpdateTests.md#repeated-crashes) with time for startup between resets all reached a locked desktop. Two rapid resets led to Automatic Repair.
- [Hibernation](docs/UpdateTests.md#power-states) returned to the same locked session. We could not verify wake from ordinary sleep.

## Is the screen always locked?

**No.** The session starts unlocked. Blocking the keyboard and mouse leaves the screen visible.

One helper blocks input while two others ask Windows to lock. The block normally ends when Windows confirms the lock. It can end sooner if you press `Ctrl + Alt + Del`, the input helper stops or 30 seconds pass.

| What went wrong? | Keyboard and mouse | Result |
| --- | --- | --- |
| Wrong saved password on recurring sign-in | Released on rejection | Automatic sign-in paused until we updated the password |
| Missing or damaged password file | Stayed available | Windows waited for manual sign-in |
| All three helpers stopped | Block ended early | A backup locked Windows after 7.6 s |
| Helpers and service stopped together | Block ended early | Windows locked and signed out. Startup apps could not stay running |
| Service stopped or frozen before sign-in | Stayed available | Windows waited for manual sign-in |
| Missing backup script | Stayed available | Windows waited for manual sign-in |

We also [uninstalled a damaged copy in Safe Mode](docs/TrialTests.md#missing-backup-and-damaged-installation) and verified the original settings after restarting.

## Can I use it on my PC?

The [Windows trial](docs/WindowsTrial.md) targets x64 Windows PCs. It checks the signed-in administrator and the PC's settings before installation. We have tested a local account on **Windows 11 Home 26300.10251 in QEMU**. Physical PCs and Microsoft-linked accounts remain unverified.

- **Password.** The app stores an encrypted copy. An administrator could still recover it. The trial tries to delete that copy after one attempt. On recurring sign-in, a rejected password pauses automatic sign-in until you update it.
- **Windows Hello PIN.** Windows handles the PIN when you unlock the desktop. The prototype never stores it.

[How sign-in works](docs/Security.md) · [Test results](docs/TestResults.md) · [Recovery tests](docs/RecoveryTests.md) · [Build and test in QEMU](tests/qemu/README.md)
