# Always Locked Autologin

The goal is to **sign you in automatically every time Windows boots** and start your usual apps before you unlock the desktop.

For example, after a crash, Windows can sign you in and open T3 Code from the Startup folder. When you return, you unlock Windows with your password or Windows Hello PIN.

> [!WARNING]
> **Test this prototype in a disposable QEMU virtual machine.** Windows signs in first and locks a few seconds later. The prototype cannot guarantee protection during those seconds.

## When does it sign in?

We tested a local account in an offline virtual machine running Windows 11 Home build 26300.10251. Before automatic sign-in, the prototype asks Windows to block the keyboard and mouse.

| Event | Automatic sign-in? | Input block reported? | Result |
| --- | --- | --- | --- |
| Normal restart | Yes | Yes | Locked after 4.8 s |
| Restart after a simulated crash | Yes | Yes | Locked after 4.0 s |
| Power on after a full shutdown | Yes | Yes | Locked after 1.7 s |
| Power on with Fast Startup | Yes | Yes | Locked after 7.2 s |
| Press `Windows + L` | No | Not applicable | Windows asked for the password |
| Sign out | No | Not applicable | Windows stayed signed out |

**Startup apps ran while Windows was locked on all four boots.** Each time measures one run from sign-in to lock.

- The [restart tests](docs/RecoveryTests.md) used two test apps. The restart after a simulated crash passed all checks. The normal restart log was incomplete.
- [Earlier tests](docs/TestResults.md) covered the other four rows. T3 Code opened before unlock after both types of shutdown. We did not test whether it resumed a live thread.

## Is the screen always locked?

**No.** The session starts unlocked. Blocking the keyboard and mouse leaves the screen visible.

One helper blocks input while two others ask Windows to lock. The block normally ends when Windows confirms the lock. It can end sooner if you press `Ctrl + Alt + Del`, the input helper stops or 30 seconds pass.

| What went wrong? | Keyboard and mouse | Result |
| --- | --- | --- |
| Wrong saved password | Released 24 ms and 30 ms after rejection | We signed in with the new password |
| Missing or damaged password file | Stayed available | Windows waited for manual sign-in |
| All three helpers stopped | Block ended early | A backup locked Windows after 7.6 s |
| The service that checks the lock stopped | Released after lock | Windows signed in, locked, then signed out |

## Can I use it on my PC?

**Keep it in QEMU for now.** Use a disposable test account. We have not tested Microsoft accounts. The prototype has no general uninstaller.

- **Password.** The prototype stores an encrypted copy for automatic sign-in. An administrator could still recover it. After a password change, the next boot still tries the old password.
- **Windows Hello PIN.** Windows handles the PIN when you unlock the desktop. The prototype never stores it.

[How sign-in works](docs/Security.md) · [Test results](docs/TestResults.md) · [Recovery tests](docs/RecoveryTests.md) · [Build and test in QEMU](tests/qemu/README.md)
