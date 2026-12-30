# Recovery changes for v0.1.1

The fallback still signs in before locking. The changes give Windows more time to finish after a stall. They cannot guarantee that the screen stays hidden or that input stays blocked.

## What changed

1. **Separate waits before and after sign-in.** The input helper starts a new 25-second wait at sign-in. It no longer spends that time waiting for Windows to accept the password. Each component counts up to one second per check. A long pause consumes less of the wait. The input helper still stops at the next check after five minutes of elapsed time. This limit allows recovery if Windows remains responsive while the helper runs slowly.
2. **Retry a lock request.** Windows can accept a request before the lock takes effect. Both helpers can retry while the session reports an unlocked state. They stop after a lock notification, sign-out or their time limit.
3. **Keep the lock request active during slow sign-in.** The two lock helpers wait up to 92 counted seconds for sign-in. The input helper still has its own 30-second limit before sign-in. If the provider exits without reporting a result, Windows may still finish signing in. The app keeps the automatic sign-in marker. A manual sign-in in the same session may then lock again.
4. **Cancel all helpers.** Before sign-in, all three helpers listen for the provider's cancellation signal. This includes a rejected password.
5. **Start the backup sooner.** The Windows package now uses a native sign-in program. The service wakes on session changes. The update warning runs separately in `Notice.exe`. The app adds this file when you update from v0.1.0.

## Checks

The automated tests cover the Windows package layout and the log verifier. They cannot establish that input stayed blocked during a real sign-in.

We ran 24 automated tests. The helper records the total stall time and the part it observed after sign-in. The verifier checks each wait separately. For older logs it credits each wait only with stall time that could not fit in the other wait. The following QEMU checks used the first v0.1.1 candidate, before the review changes to the lock helpers, session marker and notice. In a disposable Windows 11 Home 26300.10251 guest, setup rejected an incorrect password without changing the saved settings. We then enabled every-boot sign-in and turned off Windows restart sign-in for the guest account.

After Windows reported sign-in, we asked QEMU to pause for 125 seconds. The host logged 127 seconds between stop and resume. The first helper requested a lock before the pause and retried after it. The input helper recorded the lock and released input 18 ms after the independent observer received its lock notification. Explorer started 6.185 seconds after that notification. Both startup probes ran while locked. The test password unlocked the same session.

The test used the Windows build and independent guest probes. The timing includes notification delays. It does not show whether Windows blocked every key or mouse click. See the [earlier experiment](RestartStudy.md) for the failure that prompted this change.

We then changed the guest password outside the app. Windows rejected the saved password on the next boot. Both lock helpers recorded their exit paths within 20 ms of the rejection report. The input helper reported release 26 ms after that report. The next two samples showed one helper and then none. We selected the Windows password option and signed in manually with the new password.

## Upgrade and removal after review

We tested the Windows x64 EXE built from `9761cad` on Windows 11 Home 26300.10251 in a disposable QEMU guest. The app code did not change between that build and these notes.

- **Upgrade.** We installed the published v0.1.0 EXE and chose **Pause on major build changes**. The new EXE showed the same choice. We left the password blank and clicked **Update app**. The guest checked all five installed files against the new package. The hash for the sign-in script changed and matched the new file. The saved password file kept its timestamp. Windows restart sign-in stayed enabled.
- **Fallback boot.** We turned off Windows restart sign-in for the guest account and shut down. Windows recorded a full boot. The app submitted the password. The first helper retried and the second also requested a lock. The input helper recorded a locked session before reporting input release. Both the Run and Startup folder probes reported a locked session with Explorer running. The password unlocked that session. Both probes retained their process IDs.
- **Removal.** Cancelling removal kept the installation. Confirming removal with v0.1.1 removed the service, installation folder and password folder. The settings snapshot matched the baseline. Windows restart sign-in was off for the account.

The independent timing service in this run had serial output disabled. We used the app trace for the order of lock requests and input release. The separate startup probes reported their own observations. We cannot infer continuous input protection or an independent lock time from that run.

We have not tested a terminated sign-in process or a failure of both lock helpers on the revised build. The long pause and password rejection checks above used the first candidate.
