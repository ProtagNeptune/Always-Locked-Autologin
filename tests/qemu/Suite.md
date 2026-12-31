# Running the QEMU suites

Use **Quick** for a development check, **Standard** for most pull requests and **Full** for a release or any change to lock or timeout behaviour. The time ranges are planning targets. In the [first Full run](../../docs/Full20.md), the shared sequence took 18 minutes 41 seconds. With retries, the automated checks alone took about 64 minutes. Allow extra time for the six investigations.

| Plan | What it runs | Target |
| --- | --- | --- |
| Quick | One-boot trial, unexpected reset, fallback lock, startup and unlock | 5–10 min |
| Standard | One recurring installation through removal, plus one 125 s freeze | 15–25 min |
| Full | The same installation, freezes of 95, 125 and 240 s, then six separate investigations | 35–60 min |

Full runs 125 s once. Quick uses a different sign-in mode. Run it separately when the trial changes. Keep the existing [individual procedures](README.md) for other changes, including upgrades.

## Preview and replay

From PowerShell 7 at the repository root, print the plan or check an existing capture folder. Neither command starts a VM.

```powershell
.\scripts\lab.ps1 suite standard
.\scripts\lab.ps1 suite standard $CaptureFolder
```

The verifier needs an append-only `main.log` with every Windows Boot Manager firmware banner, including setup. Record each freeze separately as `pause95.log`, `pause125.log` or `pause240.log`. Use a new folder for each run. Keep captures and disks private.

Keep the `*.checkpoint` files with the logs. Before requesting manual input, the coordinator checks the locked session or password rejection and records the length and SHA-256 of the capture so far. Replay checks those same bytes before evaluating the completed log. The checkpoint cannot tell when someone touched the keyboard. A poll can also reach the log after the checkpoint even though it started earlier.

The suite compares poll times against the guest's unlock notification, even for lines written after it. On fallback boots the interval starts when the helper begins releasing input. For ARSO it starts at the first observation of locked Explorer. Windows can expose the new session state before the observer receives the unlock notification. Earlier guest logs showed differences of 6 to 381 ms between the two reports.

For a requested manual unlock, the suite allows a poll to lead the notification by at most one second. Its log entry must follow the verified checkpoint and its query must start after every guest timestamp in that boot's saved prefix. Earlier or ambiguous observations still stop the run. The one-second limit is a test tolerance. Replay lists the largest lead for each affected boot in `unlock_lead_ms`. Review those intervals separately. The log cannot prove when the operator acted or that the session stayed locked until then.

An unlock notification alone is insufficient. Leave the guest running until the observer completes another unlocked poll of the same session that started after the notification. The observer polls serially, so this gives an earlier poll time to reach the log before the coordinator calls `close`.

A failure returns a nonzero exit code. **An automated pass covers only the serial checks.** Full lists outstanding investigations even on success. Record their outcomes separately, along with the EXE hash, Windows build, controller pause durations and elapsed time. Missing evidence stays unverified.

## Running with a lab controller

Prepare a powered-off [ownerprep guest](README.md#windows-installer) and the matching read-only test drive. Use a disposable local account. Enable hibernation and Fast Startup in the guest for Standard and Full. Match disk and firmware copies. Never share writable state or start a second VM.

`Invoke-Suite.ps1` schedules each action once. It checks new serial data every half second and advances when the evidence arrives. It stops on a guest fixture failure or timeout and rechecks the completed logs after closing the VM. If the guest loses serial output, a required event may never arrive. Keep the partial log and start the shared sequence again on a fresh copy. The ten-minute evidence timeout starts when the controller returns. Total runtime includes controller and operator time. The controller must bound its own calls because the coordinator cannot interrupt a blocked controller.

The lab supplies the `-Control` script block. It receives the fixed action name and the absolute serial file path. The coordinator has no machine-specific QEMU launcher, keyboard mapping or passwords. To run with an operator, use this adapter and perform the actions below in your existing isolated lab. Replace the prompt with your own controller calls to automate guest input and power operations.

```powershell
$operator = {
    param($Action, $Capture)
    Write-Host "$Action  $Capture"
    if ((Read-Host 'Type done after the action, or stop to abort') -ne 'done') {
        throw 'Operator stopped the run'
    }
}
.\tests\qemu\Invoke-Suite.ps1 -Profile standard -Folder $NewFolder -Control $operator
```

The controller must check that the lab is idle before starting, append serial output to the supplied file, wait for power-off before copying or switching disks, and throw if an action fails. The coordinator prevents simultaneous suite runs in the same Windows session. It cannot detect unrelated controllers. On `close`, stop only this run's guest, flush its log and keep the powered-off baseline until all copies are finished. This action receives the folder and also runs on errors. Keep guest commands, fault injection and credentials inside the disposable lab.

### Quick

1. **ownerreset** starts a clean copy. Run `trial.ps1 ownerreset` inside the guest, enter the disposable password and choose **Test on next boot**.
2. **reset-trial** resets that VM through QEMU within 120 seconds of `PASS ownerreset ready`. The updated guest fixture records the latest Kernel-Power event 41 or confirms that none exists before the reset. A missing baseline or a repeated record cannot prove a new crash. Wait for the locked startup checks.
3. **unlock-trial** unlocks the same session. Return control with the guest still running. Discard the copy after `close`.

### Standard and Full

| Action | What the controller or operator does |
| --- | --- |
| owneralways | Start a clean copy. Run `trial.ps1 owneralways`, enter the disposable password and choose **Enable every boot**. The fixture checks the wrong password first, validates storage permissions, enables ARSO and requests a restart. |
| native | Let Windows finish the prepared sign-in without touching the guest. If setup has already restarted the VM, keep the same log and let this step verify the second boot. Wait for locked startup. |
| owneroff | Unlock, turn off **Use my sign-in info** in the guest and run `trial.ps1 owneroff`. Wait for fallback startup after the restart. |
| reset | Reset the still-locked VM through QEMU. Wait for event 41 and the next locked startup. |
| ownerpower | Unlock and run `trial.ps1 ownerpower`. Wait for full shutdown. Keep this disk and firmware as the powered-off parent for the remaining copies. |
| cold | Start a writable child of that parent. Keep appending to the same log. |
| ownerhybrid | Unlock, run `trial.ps1 ownerhybrid` and wait for shutdown. |
| hybrid | Power on the same child and wait for locked startup. |
| ownerchange | Unlock and run `trial.ps1 ownerchange`. It requires a type 1 boot. Enter a different disposable 18-digit password at the masked prompt. Wait for shutdown. |
| rejection | Power on the same child and wait for Windows to reject the saved password and the helper to release input. |
| ownerrecover | Sign in manually with the new password. Run `trial.ps1 ownerrecover` to check the rejection marker, cancellation, uninstall, password removal and original settings. Shut down before starting any other child. |
| pauseN | Start a fresh child of the powered-off parent. Trigger the N-second pause on `Gauge automatic sid=` and resume. Wait for locked startup. Check that the pause fell between submission and the password result. Compare the controller's actual pause with the guest stall. |
| unlockN | Unlock the same session. Keep the child running until the coordinator calls `close` after the follow-up poll. |

The observer reports the automatic session marker when it first sees it appear. The marker alone cannot prove submission. The provider saves the handoff time in memory and writes `Trial submitted=1` only when Windows reports the password result. Do not wait for that line to pause.

The verifier measures the interval from handoff to the `Trial status` log entry. The provider writes that entry after registry cleanup. A pause during cleanup can therefore pass the timing check even if Windows already returned the result. To establish that a pause preceded the callback, capture the time at callback entry in a diagnostic build.

If a pause misses its window, keep the parent and the completed captures. Repeat only that pause on a fresh child. In a separate capture folder, check the locked log with `./scripts/lab.ps1 suite full $Retry --step pause125 --record` before unlocking. Substitute the required duration. Wait for an empty error list, unlock and run `./scripts/lab.ps1 suite full $Retry --step unlock125`. Wait for the follow-up poll and an empty error list before closing the guest. Copy the replacement log and checkpoint together into a new replay folder with the other completed evidence. Repeat any remaining pauses before replaying the folder.

On successful fallback boots the verifier checks both service approvals, both backup helpers' readiness, the protected password load, the [Windows request and release interval](../../docs/WindowsLock.md#checking-the-logs), independent lock evidence, Explorer timing and exactly one locked launch each for Run and Startup. A rejected password can leave the Windows value absent or require the provider to delete it. The recovery step checks the original settings after removal. Readiness alone cannot prove a backup would work. Recurring boots also require the startup probe to report denied read and write access. The one-boot trial deletes its password before startup. On native ARSO the app must stay out of authentication.

### Separate Full investigations

Each action must finish on its own disposable copy before the next starts. The automatic verifier cannot decide these outcomes.

- **timeout310** exceeds the 300 s input limit. Require an actual `Input timeout=1` before crediting timeout recovery. The helper can observe a lock first on resume. Record input recovery, desktop state and manual access. Never count this as an ordinary protected freeze.
- **provider-exit** checks cleanup and the first manual sign-in. Stop the diagnostic provider immediately after the Windows request returns, before it creates the automatic session marker. Verify the provider exited without submitting credentials. Inspect the registry before and after the attempt. Only `Input native_cleanup=0` confirms helper deletion. With `Input native_absent=1` the value was already gone. Once input returns, sign in with the correct password once. Check that both backups recognise a manual session. Require an unlocked desktop for at least 30 seconds with no lock request, lock notification, sign-out or second password entry. Use a fresh copy for the positive control and verify normal automatic locking.
- **both-helpers** checks recovery when both backup lock helpers fail. Verify that only the two backup helpers failed. The existing combined exercise also stops the input helper and watchdog, so it cannot establish this result. Record who locked the session and when input returned.
- **safe-mode** uses the [ownersafe and ownerverify procedure](README.md#windows-installer) on a fresh trial copy.
- **major-change** uses the [update fixture](README.md) on a separate guest and checks the pause and recovery.
- **between-logon-and-lock** needs a separate instrumented lab build. Require evidence of a signed-in, unlocked session and the helper's post-sign-in wait before pausing. If the lock wins the race, report a missed window. Keep this evidence separate from tests of the unmodified Windows EXE.

### When Windows reports a lock and sign-in together

The observer can write the lock line immediately before the sign-in line. The verifier accepts this pair when both timestamps match to the millisecond and both lines report the same locked test session. The startup checks still begin at sign-in. These timestamps cannot establish which event happened first.

## Continuous lock goal for v0.2.1

The original goal extends beyond the recovery changes in v0.2.1. The checks below also guide future work on continuous protection.

The goal is to start the usual apps behind a lock that stays in place until the user unlocks Windows. These are proposed checks for disposable QEMU guests. The current suite does not establish continuous protection.

In the [v0.2.0 one-boot test](../../docs/Full20.md#provider-exit), Windows initially reported an unlocked session. The observer received a lock notification 39 ms after the sign-in notification. That interval does not tell us how long anyone could see or use the desktop.

### What to check

- **Normal startup.** Test a prepared Windows restart separately from fallback sign-in after a cold boot and an unexpected reset. Verify that Run and Startup launch behind the lock. Unlock the same session with the test password.
- **Desktop and input.** Compare session state, guest display captures and input delivery from sign-in through the first manual unlock. Use a harmless test window to record keyboard and mouse events. Repeat the input after unlock to confirm the window can detect it.
- **Missing protection.** Simulate an ignored lock request, a stalled sign-in and loss of the helpers. If the app cannot ensure a locked sign-in, the proposed safe outcome is to wait for manual sign-in. Record this separately from successful automatic startup.
- **Disconnect recovery.** On separate copies, test a successful request, a rejected request and an accepted request that leaves the session active and unlocked. Keep the watchdog running. Track the original session number through the console change. Check the disconnect and lock separately, the scheduled launch and the return to the same session with a password. For a stalled or rejected request, require a fresh active and unlocked reading on the original console before sign-out. Repeat with the watchdog stopped and the sign-in script running. See [recovery timing](../../docs/Disconnect21.md).
- **Connected lock without the watchdog.** Stop the watchdog after its final readiness reply. Allow Windows to lock without disconnecting. Require the script to finish and both startup probes to run while locked. Unlock once, restart the watchdog and verify that the desktop stays usable beyond both deadlines.
- **Quick unlock.** With the watchdog stopped, unlock the same session before the script finishes its one-second lock check. Verify the order of the lock reading, unlock notification and active console reading. Require startup to finish with no second lock or sign-out. Repeat on reconnect while the script is waiting. With the watchdog running, check that `Watch unlock observed` never precedes the first lock or manual unlock.
- **Reconnect and overlapping timers.** Return promptly with the test password after a disconnect. Verify that neither component reuses the old deadline. In a separate run, delay the watchdog's disconnect until the script deadline. Check that the script waits for the grace period after observing the new request. If Windows accepts sign-out but delays it, check the original session and retry interval.
- **Slow requests.** Measure the interval from the return of each component's disconnect call to its next sign-out request. Require at least 3 seconds even if the call itself took a second or longer.
- **Late readings.** Delay the script's first locked reading with the watchdog stopped. Require a full second of locked readings from the first completed sample. In a separate run, switch consoles only during the final check before sign-out. Verify that recovery waits the full interval on return and tries a new disconnect before sign-out.
- **Crash recovery.** Start with the [Windows lock setting](../../docs/WindowsLock.md) absent, then repeat with a pre-existing value. Stop the provider before and after credential handoff on separate copies. Check for changes after recovery, reboot and removal. Preserve other software's settings. Verify that the next manual sign-in stays unlocked for both the original account and another account.

A single unlocked session sample before manual unlock rules out continuous locking in that run, even if input stayed blocked. Report any visible desktop or input delivered to the test window separately. Missing observations or a missed fault window make a run inconclusive. Successful samples alone cannot prove a guarantee. Keep the warning until we can explain what prevents access even if the app stops running.
