# Always Locked Autologin

The goal is to **sign you in automatically once per boot** so your usual apps can start before you unlock the desktop.

For example, after a crash, Windows can sign you in and open T3 Code from the Startup folder. When you return, you unlock Windows with your password or Windows Hello PIN.

> [!WARNING]
> **Test this prototype in a disposable QEMU virtual machine.** Windows signs in first and locks a few seconds later. The prototype cannot guarantee protection during those seconds.

## What can I do with the app?

Open **Always Locked Autologin.exe** inside the test VM. Choose a local test account and enter its Windows password. The app leaves your Startup folder alone.

| What you want | Choose | What happens |
| --- | --- | --- |
| Try it once | **Test on next boot** | Windows can try once on the next boot. After that, you sign in manually. |
| Use it on every boot | **Install and enable** | Windows can sign in once each time it starts. |

Both choices install the service and sign-in components. The [one-boot trial](docs/Manager.md#one-boot-trial) counts the attempt before sending Windows the password. Even if sign-in fails, the trial cannot try again. It leaves the software installed. Choose **Uninstall** to restore the previous settings.

The [standalone EXE worked without the test tools](docs/TrialTests.md#standalone-exe-without-a-serial-port). We removed the installer drive before starting Windows again.

Setup turns off [Windows' own automatic restart sign-on](docs/TrialTests.md#windows-restart-sign-on) for the whole VM. **Uninstall** restored the original setting in both trials.

Open the same EXE to update the saved password, disable automatic sign-in or uninstall. **Disable** deletes the saved password. **Uninstall** also removes the components and restores the settings changed during setup. Both keep your account and files.

**After a Windows update**, the default setting pauses automatic sign-in whenever the build or revision changes. Sign in manually and check compatibility. You can then re-enable automatic sign-in or uninstall. A pause keeps the encrypted password. [See the four update options](docs/Manager.md#windows-updates).

The [Windows update and recovery tests](docs/UpdateTests.md) cover an actual update from `26300.9457` to `26300.10251`. If Windows starts Automatic Repair after repeated crashes, sign-in and Startup apps must wait until Windows boots normally.

**Safe Mode** skips automatic sign-in. You can [uninstall in Safe Mode](docs/Manager.md#uninstall-in-safe-mode) without the saved password. All other controls stay hidden. You can still uninstall in normal Windows.

[Build and test the manager](docs/Manager.md)

## What happens when Windows starts?

These results come from the [earlier manager tests](docs/Manager.md#safe-mode-recovery) with a local account in an offline Windows 11 Home virtual machine on build 26300.10251. Before automatic sign-in, the prototype asks Windows to block the keyboard and mouse.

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

**Keep it in QEMU for now.** The manager only runs in the test VM. We have not tested Microsoft accounts.

- **Password.** The app stores an encrypted copy. An administrator could still recover it. The trial tries to delete that copy after one attempt. On recurring sign-in, a rejected password pauses automatic sign-in until you update it.
- **Windows Hello PIN.** Windows handles the PIN when you unlock the desktop. The prototype never stores it.

[How sign-in works](docs/Security.md) · [Test results](docs/TestResults.md) · [Recovery tests](docs/RecoveryTests.md) · [Build and test in QEMU](tests/qemu/README.md)
