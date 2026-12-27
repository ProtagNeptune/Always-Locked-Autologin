# Always Locked Autologin

This Windows 11 Home experiment signs in a test account automatically, requests a lock and starts the usual sign-in apps. The goal is to require an unlock on every boot. This includes restarts, recovery after a crash and power-on after a deliberate shutdown.

**Use a disposable QEMU virtual machine.** Windows briefly reports an unlocked session before the lock takes effect. The prototype cannot guarantee continuous protection. Use only a disposable local account.

## Current status

### Sign-in and recovery

The [QEMU recovery tests](docs/RecoveryTests.md) uncovered two limits. The provider can still submit a password after the watchdog exits. When both lock helpers and the input helper exited, the backup script locked the session after 7.620 seconds. The input block had already ended.

The provider now signals the input helper when Windows rejects an automatic sign-in. The helper reported a successful release 30 ms and 24 ms after rejection in two runs. The original build blocked input for 30 seconds. We signed in manually with the new password both times. The next boot still tried the old password because the prototype cannot update it yet.

**The updated build passed the checks after a simulated crash in QEMU.** With a valid password, Windows reported a lock 3.957 seconds after sign-in. The helper released input after detecting the lock. Both startup probes ran while locked. The checker rejected the earlier normal restart log because it lacked the provider’s authentication result.

We also tested removal and offline deactivation. A lab script restored all 16 recorded settings on a clean test image. Renaming the activation file from recovery media stopped automatic sign-in on another copy. This left the stored password in place. The project has no general uninstaller.

### Test password storage

The provider and setup drive no longer include a password. During setup, the guest’s [watchdog service](src/managed/LabVault.cs) encrypts the test password with Windows DPAPI under LocalSystem. Only SYSTEM has permission to open the encrypted file. The provider needs the password in memory to sign in. An administrator or someone with the disk and system keys could still recover it. See [security limits](docs/Security.md).

**Automatic password sign-in and Windows Hello PIN unlock worked together in QEMU.** On Windows 11 Home build 26300.10251, Windows offered the PIN after Fast Startup. We used it to unlock the local test account after T3 Code had opened. The provider never needed the PIN.

The [storage tests](docs/TestResults.md#encrypted-password-tests-on-2026-12-27) also covered an unexpected QEMU reset. Fast Startup and the reset both passed the storage, lock and app checks. Windows denied the standard user read and write access to the encrypted file. It also rejected an attempt to decrypt an unrelated SYSTEM test value.

The first full boot lacked the provider’s authentication result. A controller error interrupted PIN entry after the reset. We repeated both tests on a fresh copy with the startup probes alone. The repeat full boot passed and the PIN unlocked the session after the repeat reset.

When we moved the encrypted file out of reach, the provider cancelled automatic sign-in before blocking input. We could still sign in manually with the PIN. These tests used local accounts. Compatibility with a Microsoft account remains unverified.

### Previous Fast Startup build

**Both Fast Startup tests passed in QEMU.** The guest signed in after a shutdown from the sign-in screen and again after a hybrid shutdown from the desktop. Windows+L still required the password. Signing out left the account signed out.

The [QEMU test report](docs/TestResults.md) covers Windows 11 Home build 26300.10251. The offline guest used a local test account and T3 Code Beta `0.1.18`. We checked whether Windows started the app before anyone entered the password. We did not connect a real account or resume a live thread.

| Earlier build on the same virtual disk | Sign-in to lock | Lock to T3 Code window | Log check |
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

1. A [Windows credential provider](src/native/LabView.c) checks whether it can offer one automatic sign-in. It waits for the watchdog and loads the protected password. If that fails, it skips the input block and leaves sign-in to the user.
2. The [input helper](src/native/Helper.c) asks Windows to block keyboard and mouse input before sign-in. The provider signals the helper to release input if it cancels the attempt or Windows rejects it. After sign-in, two other helpers can request a lock. The input helper normally releases the block after it detects the lock. Ctrl+Alt+Del, a helper exit or the timeout can end the block early.
3. The [watchdog](src/managed/Watch.cs) confirms the lock from a Windows notification and a session state check. The [sign-in script](src/managed/Entry.cs) can request a backup lock and waits for confirmation before releasing Explorer.
4. Windows runs the usual startup entries. The user must unlock the session to use the desktop.

Read the [security limits](docs/Security.md) before testing.

## Development

The [QEMU guide](tests/qemu/README.md) covers the test environment, build and boot sequence. The build creates disposable media outside the checkout. It never installs the provider on the build machine.

Run the local checks from PowerShell 7 on Windows with Python 3.10 or later installed.

```powershell
.\scripts\lab.ps1 test
```

The [local tests](tests/test_lab.py) check the setup drive contents, the disk image layout and the [log checker](scripts/verify_boots.py) with synthetic data. They do not boot Windows.
