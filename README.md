# 🥸 Always Locked Autologin

The goal is to **sign you in automatically once per boot** so your usual apps can start before you unlock the desktop.

For example, after a crash, Windows can sign you in and open T3 Code from the Startup folder. When you return, you unlock Windows with your password or Windows Hello PIN.

> [!WARNING]
> **The app's fallback signs in before it locks.** The desktop can be visible and input can resume during that gap. This is experimental software. We run installation and sign-in tests in disposable QEMU virtual machines.

## What can I do with the app?

Open the [Windows EXE](docs/WindowsTrial.md) as the administrator using the PC. Enter your Windows password and choose **Test on next boot**. Setup turns on Windows restart sign-in for your account and installs a one-boot fallback. It leaves your Startup folder alone.

| What happens next? | Who signs you in? | Who locks the screen? |
| --- | --- | --- |
| Windows prepares a planned restart | Windows uses Automatic Restart Sign-On (ARSO) | Windows handles the lock |
| No Windows preparation and the trial is ready | The app tries once | The app asks Windows to block input before sign-in and lock afterwards |
| Windows reports a preparation failure | The app steps aside. You may need to sign in | Windows controls sign-in |
| Later boots while installed | Windows can still use ARSO. Otherwise you sign in | Windows controls sign-in |
| After uninstall | The app turns off ARSO for your account. You sign in manually | Windows controls sign-in |

**Uninstall turns off ARSO for your account even if it was already on before setup.** Open the EXE and choose **Uninstall**. Safe Mode offers only removal. You must still be able to sign in as an administrator.

If the Windows build or revision changes, the trial stops. An encrypted password file can remain until you uninstall.

## Does a planned restart use Windows' own automatic sign-in?

**Yes, when Windows prepares it.** Use **Start → Power → Restart** as usual. The app checks for ARSO at startup. Windows decides whether to prepare sign-in under the PC's existing policies. A crash gives Windows no time to prepare it.

**An ARSO restart uses up the one-boot fallback.** The app tries to delete its saved password on that boot. Open the EXE again to see whether the service detected ARSO. [See the restart tests and limitations](docs/WindowsTrial.md#planned-restarts). Uninstall an older trial before trying this version.

## What about every boot?

Automatic sign-in on every boot is the goal. The [separate lab manager](docs/Manager.md) already supports **Install and enable**, password changes, **Disable** and [four Windows update options](docs/Manager.md#windows-updates). The current Windows build offers the one-boot trial only.

The [Windows update and recovery tests](docs/UpdateTests.md) cover an actual update from `26300.9457` to `26300.10251`. If Windows starts Automatic Repair after repeated crashes, sign-in and Startup apps must wait until Windows boots normally.

## What happens when Windows starts?

In [two planned restart tests](docs/WindowsTrial.md#windows-trial-with-arso), we tried the Start menu and `shutdown /g`. Windows prepared sign-in both times. The app stepped aside. Explorer was already running behind the lock at the first check. The Run and Startup folder test apps each started once while Windows was locked.

After a **simulated crash with the trial ready**, the app signed in once. Windows reported a lock **0.857 seconds after sign-in**. Both test apps started while locked. After uninstall, a planned restart waited for manual sign-in.

The table below shows [earlier tests of the lab manager](docs/Manager.md#safe-mode-recovery) with automatic sign-in enabled on every boot and ARSO disabled. Both builds used local accounts in an offline Windows 11 Home virtual machine on build 26300.10251.

| How Windows started | Automatic sign-in? | Input block reported? | Result |
| --- | --- | --- | --- |
| Restart into normal Windows | Yes | Yes | Locked after 2.15 s |
| Restart after a simulated crash | Yes | Yes | Locked after 0.94 s |
| Power on after a full shutdown | Yes | Yes | Locked after 1.95 s |
| Power on with Fast Startup | Yes | Yes | Locked after 2.71 s |

**Startup apps ran while Windows was locked on all four boots.** Each time measures one run from sign-in to lock.

- In the [earlier one-boot trial](docs/TrialTests.md), Windows signed in and locked once. A simulated crash **after the trial ended** led to manual sign-in.
- In a [separate test with automatic sign-in on every boot](docs/TrialTests.md#t3-code-and-windows-hello), T3 Code opened once from the user's Startup folder while Windows was locked. A Windows Hello PIN unlocked the same session.
- [15 simulated crashes](docs/UpdateTests.md#repeated-crashes) with time for startup between resets all reached a locked desktop. Two rapid resets led to Automatic Repair.
- [Hibernation](docs/UpdateTests.md#power-states) returned to the same locked session. We could not verify wake from ordinary sleep.

## Is the screen always locked?

**We cannot guarantee that.** With the app's fallback, the session starts unlocked. Blocking the keyboard and mouse leaves the screen visible. With ARSO, Windows manages the session and the lock itself.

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

The Windows app uses Microsoft's [Fluent Disguised Face emoji](https://github.com/microsoft/fluentui-emoji/tree/main/assets/Disguised%20face) under the [MIT license](src/managed/FluentEmoji.LICENSE.txt).
