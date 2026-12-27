# Always Locked Autologin

This Windows 11 Home experiment signs in a test account automatically, requests a lock and starts the usual sign-in apps. The goal is to require an unlock on every boot. This includes restarts, recovery after a crash and power-on after a deliberate shutdown.

**Use a disposable QEMU virtual machine.** Windows briefly reports an unlocked session before the lock takes effect. The prototype cannot guarantee continuous protection. It uses a test password that anyone with the virtual disk can recover.

## Current status

**Both Fast Startup tests passed in QEMU.** The guest signed in after a shutdown from the sign-in screen and again after a hybrid shutdown from the desktop. Windows+L still required the password. Signing out left the account signed out.

The [QEMU test report](docs/TestResults.md) covers Windows 11 Home build 26300.10251. The offline guest used a local test account and T3 Code Beta `0.1.18`. We checked whether Windows started the app before anyone entered the password. We did not connect a real account or resume a live thread.

| Revised build on the same virtual disk | Sign-in to lock | Lock to T3 Code window | Log check |
| --- | ---: | ---: | --- |
| First full boot | 4.554 s | 115.507 s | Incomplete |
| Menu shutdown with Fast Startup | 4.552 s | 109.896 s | Passed |
| Hybrid shutdown from the desktop | 2.811 s | 65.819 s | Passed |
| Normal restart | 5.367 s | 87.215 s | Passed |
| QEMU reset while locked | 2.110 s | 59.466 s | Passed |
| Power-on after full shutdown | 1.745 s | 53.695 s | Passed |

Each row shows one run. Windows reported a lock before Explorer started in all six runs. The monitor detected a T3 Code window while locked each time. The first run lacked the provider’s authentication result in both logs. The repeat full boot included it.

## Fast Startup

Fast Startup can keep the previous sign-in marker in memory after a shutdown. The provider now asks the watchdog to check for a new Windows boot event. The watchdog can approve one request for the current console session. A missing reply leaves Windows at manual sign-in. The prototype leaves the Fast Startup setting unchanged.

## How it works

1. A [Windows credential provider](src/native/LabView.c) checks whether it can offer one automatic sign-in. It waits for the watchdog and the helpers to report readiness.
2. The [input helper](src/native/Helper.c) asks Windows to block keyboard and mouse input before sign-in. Two other helpers can request a lock. The input helper normally releases the block after it detects the lock. Ctrl+Alt+Del, a helper exit or the timeout can end the block early.
3. The [watchdog](src/managed/Watch.cs) confirms the lock from a Windows notification and a session state check. The [sign-in script](src/managed/Entry.cs) can request a backup lock and waits for confirmation before releasing Explorer.
4. Windows runs the usual startup entries. The user must unlock the session to use the desktop.

Read the [security limits](docs/Security.md) before testing.

## Development

The [QEMU guide](tests/qemu/README.md) covers the test environment, build and boot sequence. The build creates disposable media outside the checkout. It never installs the provider on the build machine.

Run the local checks from PowerShell 7 on Windows with Python 3.10 or later installed.

```powershell
.\scripts\lab.ps1 test
```

The [local tests](tests/test_lab.py) exercise the disk image layout and the [log checker](scripts/verify_boots.py) with synthetic data. They do not boot Windows.
