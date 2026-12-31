# v0.2.1 release tests

We tested Windows 11 Home 26300.10251 in offline QEMU guests with disposable local accounts on 2026-12-31. The Windows EXE had SHA-256 `5800d5e5e9b45e966b1229fdfabf77419b3c1acd8f11f1ee00b97f6428f2bc2f`.

**The session did not stay locked throughout sign-in.** After a reset and on Fast Startup, the observer saw an unlocked session before Windows reported a lock. These readings do not tell us whether anyone could see or use the desktop during those intervals. See the [earlier input tests](Protection21.md) and [recovery tests](Disconnect21.md).

## Automated checks

All 17 steps in the [Full suite](../tests/qemu/Suite.md) passed on replay. The completed sequence took 49 minutes 24 seconds. The lab enabled hibernation and Fast Startup in the guest and set the account preference for the fallback test. The app itself was unchanged across these tests.

| Test | What happened |
| --- | --- |
| Setup | The deliberately incorrect password left the original settings intact. The correct password enabled automatic sign-in. |
| Prepared restart | Windows recorded LSA event 320. Windows handled sign-in without the app submitting a password. |
| Windows restart sign-in off | The app handled sign-in. The observer wrote the lock notification immediately before the sign-in notification. Both reported the same locked session in the same millisecond. |
| Unexpected reset | Windows recorded event 41. The input helper confirmed a lock 57 ms after the observer reported an unlocked sign-in. The helper then released input. |
| Cold boot and Fast Startup | Windows confirmed a full boot and a hybrid boot. On the hybrid boot, the observer received a lock notification 277 ms after reporting an unlocked sign-in. |
| Changed password | Windows rejected the saved password. The helper reported input release 10 ms later. We selected the Windows password option, signed in with the new password and uninstalled. The original settings matched and restart sign-in was off for the account. |
| Freezes | QEMU paused for 95.148, 125.086 and 240.047 seconds. The recorded handoff and result times spanned each pause. The input helper confirmed a lock before releasing input on each boot. |

The Run entry and Startup shortcut both launched behind the lock on each successful automatic sign-in. We used test programs. We did not test T3 Code, Windows Hello, a Microsoft account or a physical PC.

During the requested manual unlock after the 95-second freeze, one poll saw an unlocked session 155 ms before the unlock notification. It followed the saved checkpoint. The [verifier](../tests/qemu/Suite.md) reports this difference separately.

The host paused QEMU at times to limit resource use. We discarded an initial setup attempt after the guest missed some keystrokes and the fixture timed out. We repeated setup on a fresh copy. We corrected the verifier to recognise the simultaneous locked reports described above and replayed the original capture. We did not edit the event records.

## Separate recovery checks

We reviewed these six cases separately. We used the Windows EXE for the timeout, Safe Mode and build change. We used diagnostic copies to stop components or delay locking in the other three cases.

| Test | What happened |
| --- | --- |
| Input timeout | QEMU paused for 310.090 seconds. The helper timed out and released input 3.476 seconds before the observer first reported a locked sign-in. Both programs started locked. The password unlocked the same session. We cannot confirm protection throughout the gap. |
| Provider exit | The provider stopped after writing the Windows lock request and before submitting the password. The setting was absent before the test. The helper deleted the request and released input after about 30 seconds. Both backups recognised the manual sign-in. One password entry restored the desktop. It stayed unlocked for over 30 seconds of observation. |
| Both backups stopped | Both lock helpers exited. The app requested the Windows lock. The input helper confirmed a lock before releasing input. Both programs started behind the lock. We unlocked the same session. |
| Safe Mode | The one-boot trial disarmed and removed the saved password. The test removed a helper and the main account identifier. Safe Mode offered only **Uninstall**. Removal succeeded without a password. The next normal boot matched the original settings and left no retired files. |
| Major build change | We changed the saved build number in the guest. Windows handled the prepared restart and both programs started locked. The app paused and showed the warning after unlock. We verified disabling, a trial, every-boot mode, password replacement, automatic removal and manual uninstall. |
| Freeze after sign-in | The diagnostic copy skipped the Windows lock request and delayed both backup locks. Before pausing, we recorded successful authentication, an unlocked session and the input helper waiting for a lock. QEMU paused for 125.008 seconds. Both backups requested a lock after resume. The input helper confirmed a lock before releasing input. Both programs started locked and the password unlocked the same session. We did not test input delivery during this interval. |

## When a disconnect does not finish

We simulated a stalled request in two more disposable guests. In both tests we suppressed the usual lock requests and stopped both backup lock helpers. The sign-out requests went to Windows.

- **Watchdog running.** The test also stopped the input helper. The diagnostic call reported success without disconnecting the session. The watchdog requested sign-out 3.512 seconds later. It retried three times at intervals of at least 3 seconds. Windows confirmed sign-out 11.232 seconds after the first request.
- **Watchdog stopped.** The sign-in script waited 3.058 seconds after the simulated call returned before requesting sign-out. Windows confirmed sign-out 2.286 seconds later. The input helper had already timed out. A scheduled test program started in the unlocked session about 16 seconds before the sign-out request.

We did not observe a real Windows disconnect request that succeeded but never completed. These tests show how the app responds to the simulated condition. They do not prove continuous protection.

## What remains unverified

The provider exit test covered a setting that was absent and a crash before password submission. It did not cover a pre-existing value, a provider crash after submission or the next manual sign-in with another account. The experimental Windows setting can remain after a crash. See the [longer-term test plan](../tests/qemu/Suite.md#continuous-lock-goal-for-v021).
