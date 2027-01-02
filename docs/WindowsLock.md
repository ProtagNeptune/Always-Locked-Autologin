# Windows lock request

The app still gives Windows Automatic Restart Sign-On (ARSO) priority. When Windows prepares sign-in, the app leaves authentication and locking to Windows.

On other eligible boots, the [provider](../src/native/LabView.c) checks the service and starts the helpers. On a one-boot trial it tries to remove the saved password after preparing the credentials. It then requests a Windows lock and marks the session as automatic just before handing the credentials to Windows. The app keeps the [input blocker, backup locks and sign-out checks](Recovery11.md) active.

The [provider exit tests](Full20.md#provider-exit) explain why this order matters. If the provider cannot create a new marker, it cancels the attempt and returns no credentials. It also checks whether it can remove its Windows lock request. An exit after the marker appears and before Windows receives the credentials can still affect manual sign-in. In v0.2.2, if Windows resets `CPUS_LOGON` through `SetUsageScenario` without reporting a password result, the provider releases input, removes its unchanged lock request and clears the session marker so manual sign-in stays unlocked. That assumes Windows stopped authenticating. If authentication still finished in the background, backup locking would no longer run.

In v0.2.2, the provider [checks the request and input desktop again](Recovery22.md#what-if-the-lock-request-or-desktop-changes) after creating the marker. It checks the original deadline on both sides of those final checks. It attempts to remove the marker and cancel if time runs out or a check fails.

The provider records the handoff time in memory. It writes that time to the log as `Trial submitted=1` when Windows reports the password result, after checking the registry request. This keeps file writes out of the gap between creating the marker and returning the credentials. If the provider exits before the callback, a missing log entry alone cannot tell us whether Windows received the password.

## What can go wrong?

The request uses the undocumented `ForceAutoLockOnLogon` value under the 64-bit Winlogon registry key. It affects the whole computer. Windows can ignore it or change its behaviour after an update.

The provider writes a DWORD of 1 only when it finds no value. In v0.2.0, if it found an existing value or could not write, the app continued with its own safeguards.

[v0.2.2](ContinuousLock.md#what-cancels-fallback-before-sign-in) cancels fallback in those cases and leaves Windows at manual sign-in. It also cancels if it cannot save the cleanup receipt or confirm its request immediately before handoff. A successful check still cannot establish that Windows will lock the session.

The provider checks the key's last write time before the write and records it again afterwards. If both attempts to read the new timestamp fail, it reports the error and leaves the value alone. Another program might have written the same value.

The provider checks for a remaining request when Windows reports the password result or starts another sign-in cycle. It removes a remaining DWORD of 1 only if the key's last write time still matches. It saves the timestamp and process IDs in the input helper's temporary registry key. This key survives removal of the automatic session marker at sign-out. After releasing input, the matching helper checks once for a request from a provider process that has exited. It applies the same value and timestamp checks.

These checks cannot prevent concurrent changes. A reset, a crash before the provider saves the timestamp or after the helper's only check, a change to the key or a failed deletion can leave the value behind. A later sign-in could then lock unexpectedly. Uninstall does not delete this machine-wide setting.

The setting does not prove that the screen stayed locked. The input helper checks for a lock notification and a locked session. Its time limit still allows input to return if the lock takes too long. [Security limits](Security.md)

## Checking the logs

For a paused fallback boot, run `./scripts/lab.ps1 verify --paused-boot --require-windows-lock boot.log`. The strict option requires a request and an absent value at the password result. Absence does not prove that Windows acted on the request. The verifier still checks the helper and the independent observer.

Strict checks require `native_result_absent` from the password callback and timestamps immediately before and after the input release call. Older logs can still be replayed without the option. Their `native_absent` events cannot identify the callback.

The observer records the start and end of unlocked state queries. An unlocked query after release fails verification. A query that overlaps the release call or a late unlocked report without query times makes the result inconclusive. When an unlock notification follows startup, the verifier stops checking new queries after the lock report and the last required launch. This avoids counting a later manual unlock as an early release. Standalone logs cannot establish when someone requested the unlock. The [suite](../tests/qemu/Suite.md) also rechecks the capture saved before requesting input. It compares poll times with the Windows unlock notification across the completed boot. The suite requires a completed poll started after the notification. It reports polls that lead the notification by up to one second for review if they follow the verified checkpoint in both query time and log order. This tolerance applies only to requested manual unlocks. A longer lead or an overlap with the checkpoint remains inconclusive.

A pause between the observer's and helper's sign-in notifications can still trigger a late-lock error. Inspect both timelines and repeat an ambiguous run. Do not count it as a pass.

## QEMU tests

The [Full run on `05b71d7`](Full20.md) covers registry cleanup, observer timing and recovery. On [two fresh copies with the recovery fix](Full20.md#provider-exit), the input helper cleared the abandoned request and the first manual sign-in stayed unlocked. In v0.2.2, the provider also deleted its own remaining request in live QEMU [cancellation](Recovery22.md#what-if-the-lock-request-or-desktop-changes) and [abandoned sign-in](Recovery22.md#what-if-windows-resets-sign-in-without-reporting-a-result) tests. The runs below used earlier builds.

We tested a local account on Windows 11 Home x64 26300.10251. The guest used two test programs in the Run key and the Startup folder. These tests did not use a Microsoft account, a Windows Hello PIN or a physical PC.

### First build

The first build used the original v0.1.1 recovery changes. The observer saw a locked session at the first sign-in notification after a full shutdown. After a QEMU reset, it saw an unlocked session followed by a lock notification 20 ms later. Windows recorded events 41 and 6008.

We sent 33 Task Manager shortcuts and 11 mouse clicks around the first sign-in. The observer recorded no Task Manager process. This sample cannot show whether Windows blocked every input.

Two hybrid shutdown requests led to full boots (type 0). A planned restart recorded a fresh LSA event 320. The app made no fallback attempt. Both test programs ran while locked on all five boots.

The helper and the independent observer receive Windows notifications at different times. The [verifier](../scripts/verify_boots.py) checks the helper's own notification order when available. It still requires separate lock evidence from the observer.

### Candidate with the revised v0.1.1 safeguards

We rebuilt the Windows EXE with the [changes for delayed sign-in](Recovery11.md). We verified the password and enabled automatic sign-in on every boot. We then turned off ARSO for the guest account to exercise the fallback.

| Boot | What the guest recorded |
| --- | --- |
| Full shutdown | The independent observer recorded the lock 140 ms after sign-in. The input helper received its own lock notification 12 ms after its sign-in notification. It checked the lock and released input 8 ms later. |
| Fast Startup | Windows confirmed boot type 1. The independent observer recorded the lock 126 ms after sign-in. The helper released input 56 ms after that report. |
| Planned restart with ARSO enabled again | Windows prepared sign-in. The app made no lock request or password submission. Windows reported a locked session at the first sign-in notification. |
| QEMU reset while locked | Windows recorded events 41 and 6008. The previous ARSO event did not suppress the fallback. The first sign-in notification already showed a locked session. |

On the full boot, the independent observer received its lock notification 102 ms after the helper released input. These delays measure notification delivery. They do not measure how long someone could use the desktop.

Both programs started while locked on all four boots. We unlocked the full boot and Fast Startup sessions with the test password. The Windows setting was absent when the provider received the password result and when we checked after unlocking.

We sent 27 Task Manager shortcuts and nine mouse clicks during the full boot. The observer saw no Task Manager process.

We also changed the guest password outside the app. Windows rejected the saved password on the next boot. The setting was already absent at that point. The input helper reported release 14 ms after the rejection report. We selected the Windows password option and signed in manually with the new password.

### Long freezes during sign-in

We tested the candidate from `ca3c730` on three fresh copies of the guest with ARSO off. The EXE's SHA-256 was `e5007b9d2ed591def7b7417d689e7a113d177a45e73ab279ae8a8287ac81bc34`. On each boot, we paused the whole VM after password submission, before Windows reported the result. We checked QEMU's pause duration against the helper's timestamps.

| Measured pause | Session at the observer's first sign-in report | Helper's lock check to input release | Observer's lock notification to Explorer start |
| --- | --- | --- | --- |
| 95.142 s | Locked | 2 ms | 7.372 s |
| 125.139 s | Unlocked | 2 ms | 9.818 s |
| 240.100 s | Locked | Same millisecond | 13.715 s |

In all three runs, the helper received the lock notification, confirmed the locked state and then released input without timing out. Both the Run and Startup folder programs started while locked. The test password unlocked the same session each time.

In the 125-second run, the observer first reported an unlocked session 69 ms before input release. It sampled a locked session 790 ms after release and received its lock notification 1.767 seconds after release. The helper received its own lock notification 16 ms before release. These observations cannot tell us whether anyone could use the desktop between samples.

### Could we freeze the guest between sign-in and lock?

We tried on three more boots. The observer already saw a locked session at the first sign-in notification on all three. We skipped the pause twice. On the third boot, we paused QEMU for 125.124 seconds while Windows still showed the sign-in animation. The helper had already confirmed the lock and released input. Both programs started while locked after the guest resumed. The test password unlocked the same session.

The [log verifier](../scripts/verify_boots.py) accepted all four completed freezes. None reproduced the [earlier pause between sign-in and lock](RestartStudy.md). Pausing the whole VM also stops the helpers. We did not terminate the provider between writing the setting and receiving the password result.

### Missing Windows setting

We used a separate QEMU build to remove the setting immediately before the provider submitted the password. This simulated a missing request. The candidate EXE has no fault injection code.

The first helper requested a lock twice. The second helper also requested a lock. The independent observer recorded the lock 1.54 seconds after sign-in. The input helper confirmed the locked state before releasing input. Explorer started 3.35 seconds after the observer reported the lock.

We sent 33 Task Manager shortcuts and 11 clicks. The observer recorded no Task Manager process. Both test programs ran behind the lock. Other Windows versions may behave differently.
