# Full QEMU results for v0.2.0

We tested commit `05b71d7` on Windows 11 Home x64 26300.10251 with a local administrator. The Windows EXE had SHA-256 `704ec7561cf851abc461e1a964e9771f7d937e54e5ebc5cd8958746b2f5ae5d6`. The two startup probes represented a Run entry and a Startup folder shortcut. We did not test a physical PC, a Microsoft account, Windows Hello or T3 Code itself.

## Routine boots and freezes

The [Full verifier](../tests/qemu/Suite.md) accepted all 17 automated steps on replay. The first run stopped when the controller missed the 95-second freeze window. We kept the shared log and checkpoints and retried the freezes on fresh copies. For the longer pauses we moved trace collection to a separate thread in the guest observer and shortened the controller's polling interval. The app stayed unchanged. We excluded attempts that missed the requested interval.

The shared sequence took 18 minutes 41 seconds. From setup to successful replay took about 64 minutes including retries, before the separate investigations. We have no comparable run of the previous plan to measure time saved.

| Test | What we observed |
| --- | --- |
| Prepared restart | A fresh LSA event 320 identified ARSO. The app did not submit a password. |
| ARSO off, unexpected reset and cold boot | The app signed in on all three boots. We verified a new Kernel-Power event 41 after the reset and boot type 0 after shutdown. |
| Fast Startup | Windows confirmed a hybrid boot (type 1). The observer first saw an unlocked session and received a lock notification 387 ms later. The helper began releasing input 26 ms after that notification. Explorer started about 19 seconds later. |
| Changed password | Windows rejected the saved password once. The helper released input 14 ms later. We signed in with the new password and uninstalled. The original settings matched and account ARSO was off. |
| Freezes before the password result | QEMU paused for 95.148, 125.070 and 240.134 seconds. On all three boots the helper confirmed the lock before releasing input. The test password unlocked the same session. |

Both programs started while locked on each successful automatic sign-in. During requested manual unlocks, the observer sampled an unlocked state before receiving the Windows notification on four boots. The leads were 220 ms on ARSO, 133 ms on reset, 269 ms on cold boot and 77 ms on the 95-second freeze. All followed the saved checkpoints. These observations cannot establish a continuous lock or show whether every input was blocked.

## Separate investigations

### Input timeout

We paused QEMU for 310.041 seconds after the password result and before the sign-in notification. The input helper timed out and released input 2.814 seconds before the observer first reported a signed-in, locked session. Both programs started while locked and we could unlock normally. We cannot confirm protection throughout the gap.

### Provider exit

In two instrumented runs we stopped the provider after it wrote the request and before it submitted the password. The setting was initially absent, became 1 and was absent again after the input helper reported successful deletion. Input returned after about 30 seconds. The replacement provider did not submit a password.

**Recovery issue in the tested build.** The backup helpers remained active. After the first correct manual sign-in, the observer reported a lock 2.597 seconds later in one run and 1.871 seconds later in the other. In the second run, entering the password again restored desktop access.

The provider had already marked the session as automatic. Removing the Windows request alone did not stop the backup helpers. The revised provider waits until it finishes the Windows lock request before creating that marker. It also defers the log write until Windows reports the password result.

**Focused retest on `0386803`.** We [repeated the exit](../tests/qemu/Suite.md#separate-full-investigations) on two fresh copies of the same recurring installation with ARSO off. The diagnostic build stopped the provider immediately after the Windows request returned, before it could create the session marker. Its EXE had SHA-256 `85832ba26564f0c69af02abe8823a4d77ae8b8a758afbff3627c996be89adfbf`.

In both runs the replacement provider declined another automatic attempt. The input helper released input after 30.000 and 30.031 seconds and removed the request. We confirmed the request and marker were absent before entering the password once. Both original backup helpers reported the same manual session. The observer saw no second lock or sign-out over 91.7 and 60.4 seconds after sign-in. These runs cover the specific exit above. A crash after marker creation can still affect manual sign-in.

**One-boot control on `0386803`.** We ran [Quick](../tests/qemu/Suite.md) on a fresh copy using the unmodified Windows EXE, SHA-256 `9da954ed6d1e7a30ea1fce30693136a10ca0a92a4047e275993132403c7bfccb`. We reset QEMU after setup. Windows recorded a new Kernel-Power event 41. The provider reported deleting the trial password before submission. The observer detected the automatic session marker.

Windows initially reported an unlocked session. The observer received the lock notification 39 ms after the sign-in notification. The input helper reported releasing input 6 ms after its own lock confirmation. Both Run and Startup launched while locked. The password unlocked the same session and replay passed. These notification times do not measure exactly how long the desktop was accessible.

We limited this retest to the two provider exits and the one-boot control. We did not repeat the Full suite or use the new marker signal to trigger a freeze.

### Both backup helpers stopped

We stopped just the two backup helpers in the instrumented build. The Windows request was present before submission and absent at the password result. The observer saw a locked session at sign-in. The input helper confirmed the lock and released input. Both programs started while locked and we unlocked normally. The trace cannot establish which Windows component applied the lock.

### Safe Mode

The one-boot trial ran both programs while locked. After unlocking, we verified that the trial was disarmed and its password file was gone. We removed a helper and the main account identifier, then booted into Safe Mode without the test drive. The saved EXE offered only **Uninstall**. After removal and a normal boot, the original settings matched, account ARSO was off and no retired files remained.

### Major build change

We simulated a major update by changing the build number saved by the app. Windows prepared ARSO and signed in without a fallback submission. Both test programs ran while locked. The pause warning appeared after unlock. Enter left it open and clicking the X closed it.

The app retained the major build option. We verified disabling, starting a trial, re-enabling every boot and changing the password. Automatic removal after a simulated revision change restored the original settings. Setup left an unrelated data directory untouched. A fresh installation and manual removal also passed.

### Freeze between sign-in and lock

The diagnostic build skipped the Windows lock request and delayed the two backup locks. Before pausing QEMU, we recorded a successful password result, an unlocked session in the independent observer and the input helper waiting for a lock. All three helpers were running. The screen still showed the Windows welcome animation.

QEMU paused for 125.072 seconds. After resume, the observer continued to sample an unlocked session. Both backups requested a lock. The input helper received the lock notification, confirmed the locked state and released input without timing out. It recorded 124.125 seconds of stalled time after sign-in. The observer received its lock notification 30 ms after input release. Explorer started 1.755 seconds after that notification. Both startup probes ran while locked and the password unlocked the same session.

This experiment tested recovery when the Windows request was missing. The regular EXE does not contain these test triggers. We did not test keystrokes or clicks during this interval.
