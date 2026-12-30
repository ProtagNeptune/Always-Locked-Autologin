# Recovery changes for v0.1.1

The fallback still signs in before locking. The changes give Windows more time to finish after a stall. They cannot guarantee that the screen stays hidden or that input stays blocked.

## What changed

1. **Separate waits before and after sign-in.** The input helper starts a new 25-second wait at sign-in. It no longer spends that time waiting for Windows to accept the password. Each component counts up to one second per check. A long pause consumes less of the wait. The input helper still stops at the next check after five minutes of elapsed time. This limit allows recovery if Windows remains responsive while the helper runs slowly.
2. **Retry a lock request.** Windows can accept a request before the lock takes effect. Both helpers can retry while the session reports an unlocked state. They stop after a lock notification, sign-out or their time limit.
3. **Check for an interrupted sign-in.** The service checks whether the process that submitted the password disappeared without reporting a result. It checks again after five seconds of counted time with an empty console before removing the pending marker. This check cannot prove that authentication stopped.
4. **Cancel all helpers.** Before sign-in, all three helpers listen for the provider's cancellation signal. This includes a rejected password.
5. **Start the backup sooner.** The Windows package now uses a native sign-in program. The service wakes on session changes. The update warning runs separately in `Notice.exe`. The app adds this file when you update from v0.1.0.

## Checks

The automated tests cover the Windows package layout and the log verifier. They cannot establish that input stayed blocked during a real sign-in.

We built the Windows package and ran 23 automated tests. In a disposable Windows 11 Home 26300.10251 guest, setup rejected an incorrect password without changing the saved settings. We then enabled every-boot sign-in and turned off Windows restart sign-in for the guest account.

After Windows reported sign-in, we asked QEMU to pause for 125 seconds. The host logged 127 seconds between stop and resume. The first helper requested a lock before the pause and retried after it. The input helper recorded the lock and released input 18 ms after the independent observer received its lock notification. Explorer started 6.185 seconds after that notification. Both startup probes ran while locked. The test password unlocked the same session.

The test used the Windows build and independent guest probes. The timing includes notification delays. It does not show whether Windows blocked every key or mouse click. See the [earlier experiment](RestartStudy.md) for the failure that prompted this change.

We then changed the guest password outside the app. Windows rejected the saved password on the next boot. Both lock helpers recorded their exit paths within 20 ms of the rejection report. The input helper reported release 26 ms after that report. The next two samples showed one helper and then none. We selected the Windows password option and signed in manually with the new password.

We have not yet tested the new interrupted-submission cleanup with a terminated sign-in process, an upgrade from v0.1.0 or a failure of both lock helpers in this build.
