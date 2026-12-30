# Windows lock request in v0.2.0

The app still gives Windows Automatic Restart Sign-On (ARSO) priority. When Windows prepares sign-in, the app leaves authentication and locking to Windows.

On other eligible boots, the [provider](../src/native/LabView.c) checks the service, starts the helpers and marks the automatic session. It then asks Windows to lock the session during sign-in. The app keeps the [input blocker, backup locks and sign-out checks](Recovery11.md) active.

## What can go wrong?

The request uses the undocumented `ForceAutoLockOnLogon` value under the 64-bit Winlogon registry key. It affects the whole computer. Windows can ignore it or change its behaviour after an update.

The provider writes a DWORD of 1 only when it finds no value. If it finds an existing value or cannot write, the app continues with its own safeguards.

When Windows reports the password result, the provider checks the value again. It removes a remaining DWORD of 1 only if the key's last write time still matches. This check cannot prevent concurrent changes. A crash, another registry write or an error can leave the value in place. A later sign-in could then lock unexpectedly.

The setting does not prove that the screen stayed locked. The input helper checks for a lock notification and a locked session. Its time limit still allows input to return if the lock takes too long. [Security limits](Security.md)

## QEMU tests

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

We did not interrupt the provider between writing the setting and receiving the password result. We did not repeat the long freeze tests on this build.

### Missing Windows setting

We used a separate QEMU build to remove the setting immediately before the provider submitted the password. This simulated a missing request. The candidate EXE has no fault injection code.

The first helper requested a lock twice. The second helper also requested a lock. The independent observer recorded the lock 1.54 seconds after sign-in. The input helper confirmed the locked state before releasing input. Explorer started 3.35 seconds after the observer reported the lock.

We sent 33 Task Manager shortcuts and 11 clicks. The observer recorded no Task Manager process. Both test programs ran behind the lock. Other Windows versions may behave differently.
