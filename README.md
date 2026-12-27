# Always Locked Autologin

This Windows 11 Home experiment signs in a test account automatically, requests a lock and starts the usual sign-in apps. The goal is to require an unlock on every boot. This includes restarts, recovery after a crash and power-on after a deliberate shutdown.

**Use a disposable QEMU virtual machine.** Windows briefly reports an unlocked session before the lock takes effect. The prototype cannot guarantee continuous protection. It uses a test password that anyone with the virtual disk can recover.

## Fast Startup limitation

**The test account stayed signed out after a menu shutdown with Fast Startup on.** The same menu action worked with Fast Startup off in the guest. The current prototype needs a full boot to reset its sign-in state. The project does not change this power setting automatically.

## Current status

The [QEMU test report](docs/TestResults.md) covers Windows 11 Home build 26300.10251. The offline guest used a local test account and T3 Code Beta `0.1.18`. We checked whether Windows started the app before anyone entered the password. We did not connect a real account or resume a live thread.

| Boot on the same virtual disk | Sign-in to lock | Lock to T3 Code window |
| --- | ---: | ---: |
| First power-on after full shutdown | 7.46 s | 104.02 s |
| Normal restart | 2.36 s | 109.43 s |
| QEMU reset while locked | 1.51 s | 95.60 s |
| Menu shutdown with Fast Startup on | No sign-in | No window |
| Menu shutdown with Fast Startup off | 3.23 s | 63.69 s |

Each row shows one run of the original lab build. We built and checked a separate image from this repository. We have yet to boot that image in QEMU. On all four full boots, Windows reported a lock before Explorer started. The monitor detected the app window while the session was locked. A manual lock or sign-out did not trigger a second automatic sign-in.

## How it works

1. A [Windows credential provider](src/native/LabView.c) offers one automatic sign-in per full boot. It waits for the service and the helpers to report readiness.
2. The [helpers](src/native/Helper.c) try to block input temporarily and request a lock. A separate observer records session changes.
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
