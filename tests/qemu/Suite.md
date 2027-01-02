# Running the QEMU suites

Use **Quick** for a development check, **Standard** for most pull requests and **Full** for a release or any change to lock or timeout behaviour. The time ranges are planning targets. In the [first Full run](../../docs/Full20.md), the shared sequence took 18 minutes 41 seconds. With retries, the automated checks alone took about 64 minutes. Allow extra time for the six investigations.

| Plan | What it runs | Target |
| --- | --- | --- |
| Quick | One-boot trial, unexpected reset, fallback lock, startup and unlock | 5–10 min |
| Crash | Every boot with ARSO enabled, unexpected reset, fallback lock, startup and unlock | Separate diagnostic run |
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

The suite compares poll times against the service's unlock report, even for lines written after it. On fallback boots the interval starts when the helper begins releasing input. For ARSO it starts at the first observation of locked Explorer. Windows can expose the new session state before the service logs the unlock. Earlier guest logs showed differences of 6 to 381 ms between the two reports.

Observer images with `Callback timing=1` or `Callback timing=2` record when the service enters each session callback, before it looks up the user. The two `sample` times bracket the session state query. The timestamp on the preceding `Gauge WTS` line comes after both queries and before the serial write. It remains the reference for the one-second limit. None of these times tells us when Windows queued the notification.

With `Callback timing=2`, the service also records the [physical console session ID](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-wtsgetactiveconsolesessionid). Each callback includes three IDs after `console=`. The first comes from callback entry. The next two surround the lock query. Polls record the last two. Replay checks the format. Strict replay also checks the IDs against the signed-in session. An unattached console can appear as `-1` in the service or `4294967295` in the native observer.

On replay, keep each report and its timing line together on the same side of the checkpoint. Missing, mismatched or out-of-order times fail the check. For the signed-in session, an unlock reported after the checkpoint must also have entered the callback after every timestamp in the saved prefix. Strict replay applies this check to desktop switches too. Older logs without callback records retain their original checks.

Strict replay also checks whether the service entered a lock callback before the sign-in query finished, including a tie. If so, that query may reflect the later lock. The [overlapping callbacks](../../docs/Recovery22.md#when-did-the-service-start-checking-the-session) show why the order of the reports alone can mislead.

If a fallback attempt already failed and the log includes callback timing, the suite also runs the strict callback check before requesting a checkpoint. It keeps the original error. For an overlap it reports both entry times and the end of the sign-in sample. It leaves the order uncertain when entry times tie or differ by at least an hour in both directions across midnight. These times describe the service handlers. They cannot establish when Windows protected the desktop.

For a requested manual unlock, the suite allows a poll to lead the notification by at most one second. Its log entry must follow the verified checkpoint and its query must start after every guest timestamp in that boot's saved prefix. Earlier or ambiguous observations still stop the run. The one-second limit is a test tolerance. Replay lists the largest lead for each affected boot in `unlock_lead_ms`. Review those intervals separately. The log cannot prove when the operator acted or that the session stayed locked until then.

An unlock notification alone is insufficient. Leave the guest running until the observer completes another unlocked poll of the same session that started after the notification. The observer polls serially, so this gives an earlier poll time to reach the log before the coordinator calls `close`.

A failure returns a nonzero exit code. **An automated pass covers only the serial checks.** Full lists outstanding investigations even on success. Record their outcomes separately, along with the EXE hash, Windows build, controller pause durations and elapsed time. Missing evidence stays unverified.

When checking a successful fallback sign-in, the verifier rejects a recorded cancellation, a failed helper check or an unconfirmed service, console or lock request. `Trial watch_unconfirmed` means the provider could no longer confirm the original service process was ready. It does not tell us whether the process exited. A later lock report cannot clear those errors. Check [deliberate cancellations](../../docs/ContinuousLock.md#can-the-second-check-stop-sign-in) separately.

### Check the first sign-in readings

With `--require-locked-start`, the replay reports one example of each distinct startup warning per boot. Check the guest timestamps because it groups findings by check. A delayed report can describe an earlier event. For example, [one reset](../../docs/Recovery22.md#did-the-updated-helpers-still-allow-automatic-sign-in) produced both an unlocked reading and a later change to the Default input desktop while the service reported a lock.

For an independent view of the handoff, build a separate QEMU image with the optional observer. Use a new image path outside the checkout.

```powershell
.\scripts\lab.ps1 build --zig $Zig --owner-trial --observe-sign-in --output $Image
```

This command writes only the guest image. It cannot export a manager EXE or replace the desktop shortcut target. Use the disposable owner trial guest described below. Keep the image and all logs in the lab. Run the regular release candidate separately because the extra observer can change timing.

If a [full boot stops before the helpers start](../../docs/ContinuousLock.md#when-windows-boot-history-was-unavailable), check for `Gauge boot_marker`. Check both `Trial offer=0` and an offer followed by a failed first approval. Use a fresh copy. The observer reads the marker once, about 28 seconds after starting. The service records the failed step only after it has decided to refuse the boot. The app never uses the diagnostic to approve a sign-in.

| Reading | Meaning |
| --- | --- |
| `last_boot_failed` | The service could not read the latest boot record. |
| `restart_check_failed` | Reading the boot record succeeded, then the restart check threw an exception. |
| `unattributed` | The marker exists without a recorded reason. A normal attempt also creates this marker. |
| `absent`, `unreadable`, `unknown` or no reading | The observer cannot attribute the decision. |

For `last_boot_failed`, the observer can append a reason. The [diagnostic code](BootHistory.cs) maps an empty result to `no_record` and a record without an ID to `no_record_id`. It reports `access_denied` for an unauthorised access exception and `event_log_error` for an event log exception. Older images and other exceptions can leave the reason unspecified. Keep that result inconclusive. Never infer the cause from a later successful query.

On an event log exception, new observer builds can also report `win32` and `eventlog_after`. The first is the numeric error from the .NET Framework exception, when available. The second is the [Windows Event Log service state](https://learn.microsoft.com/en-us/dotnet/api/system.serviceprocess.servicecontrollerstatus) sampled **after** the app refused this boot. The service may already have changed state. A missing detail or `unknown` does not identify a cause. No diagnostic field can approve sign-in.

The sample describes the marker at read time. It cannot establish when it appeared or who first created it. Fast Startup can preserve the marker across boots. Confirm a fresh full boot separately.

The observer records the input desktop immediately before and after a Windows session state query. Look for three desktop and lock records from the same process in order, even if other processes write between them. `query_begin` gives the initial desktop. `state` gives the Windows lock flag. `query_end` gives the final desktop. The last two records share the end time. The observer writes the records after sampling, on the initial reading, on a state change or when it detects a desktop change during the check. Matching desktop names cannot exclude a change between the two reads.

For the [display check](../../docs/ContinuousLock.md#pending-qemu-checks), record the start and end of each host screen capture. Keep a record even when the image is identical to the last one. Mark a failed capture as missing. Never count the previous image as a new observation after a failure. Report the largest gap between captures and any VM pauses. Keep host and guest timestamps separate unless you can bound the difference between their clocks. A frame showing the user desktop before authentication rules out the guarantee. A collection of lock screen images cannot exclude a brief switch between captures.

On a fallback boot, the diagnostic provider records `Trial watch_locked_sid` for each approval. Both session numbers must match the eventual Windows sign-in. The same provider process must record both approvals, one before preparing the password and one afterwards. The verifier checks this sequence on images with `Gauge observer enabled`. Older captures without either marker do not establish that the service checked the lock flag.

For a refusal test, simulate an unlocked second reading in a disposable guest. Check for no submission, release of the input block and a working manual sign-in. Record the service result separately from the observer's console polls. The two processes can query Windows at different times.

For the paired checks, run a control boot after an unexpected reset. Verify both approvals, startup behind the lock and a single authenticated unlock of the same session. Keep fault injection in the disposable lab. Use a fresh copy for each case.

- Simulate a session change after the first approval. Keep both readings locked, vacant and connected to the same console. Record that the service processed the change and refused the second request.
- In a separate copy, change only one intervening poll to report an unlocked session. Leave both approval queries and session notifications alone. Verify that the second query still finds a vacant, connected and locked console. Require a refusal within 15 seconds of the first approval so expiry alone cannot explain it.
- Restart the service between requests. The provider can detect the loss of the original process before asking for the second approval. Distinguish that cancellation from a negative reply or a timeout.
- [Restart the service after both approvals](../../docs/ContinuousLock.md#service-restart-after-both-approvals). Confirm the Windows lock request and cleanup receipt before the restart. Check that the replacement service started before the final check. Require `watch_unconfirmed=1`, successful cleanup of the unchanged request, cancellation and input release.
- [Release input before handoff](../../docs/ContinuousLock.md#what-if-the-input-helper-releases-input-but-keeps-running). In the disposable guest, delay the provider after the lock request. Have the input helper release input after observing its own cleanup receipt. Keep it running through the provider's final check. Require `input_unconfirmed=1`, cleanup and cancellation. Confirm that the same helper was still alive after cancellation. A helper exit alone tests a different check.
- Stop one [lock helper](../../docs/Recovery22.md#lock-helpers-and-crash-recovery) after the provider saves the lock request. Keep the helper alive after it signals that it has stopped. Require `lock_helper_unavailable=0`, removal of the unchanged request, cancellation and input release. Match the process ID at readiness and after cancellation. Check that Windows still allows one manual sign-in.

- In separate disposable [marker tests](../../docs/Recovery22.md#what-if-the-lock-request-or-desktop-changes), remove the app's own unchanged request or simulate an unavailable input desktop after creating the marker. Verify both service approvals and marker creation before the fault. Require `cancel_error=0`, `handoff_unconfirmed=1`, cancellation and input release without expiry. Check for an absent request in the first case and successful cleanup in the second. Save proof of a vacant console before manual input. Repeat without the fault to check recovery.

- In a separate [session change test](../../docs/Recovery22.md#what-if-the-session-changes-after-the-second-approval), have the first lock helper simulate a console connection for its own session after the marker appears. Keep both helpers running. Allow up to 700 ms for the withdrawal signal before the final check. Require both approvals, the simulated notification, cancellation, marker and lock request cleanup, input release and one successful manual sign-in. A timeout or helper exit cannot substitute for withdrawal. Repeat on a fresh copy without the simulation or extra wait. Replay compares the helpers' event times with submission even if the events reach the log later. A tie is inconclusive.

For each cancellation, verify that the app submitted no credentials and manual sign-in worked. If the check failed before the input helper started, input should stay available throughout. Compare guest timestamps because trace batches can arrive late. Two matching session numbers in an older log cannot establish that the service linked the checks.

In version 2 the native observer records its own `session` once. Each group starts with `console_begin` and ends with `console_end`. They share the start and end times of the desktop checks respectively. A change of console also triggers a report. Strict replay checks the session, both console IDs, timestamps and process ID. Matching readings do not rule out a switch between samples. Older recordings lack these checks.

On a fallback boot with `Callback timing=2`, keep recording before manual input until the same observer reports a `sample` and its `gap` after both session notifications and input release. Strict replay requires readiness before submission, one sign-in notification and one lock notification. It rejects a replacement observer or a report supplied only after the checkpoint. Windows-managed sign-in does not launch this observer.

The `gap` value is the longest time in milliseconds between passes through the observer loop since it started. It does not locate the gap or measure the time between every pair of lock queries. A complete report shows that the observer was still running. It cannot establish uninterrupted protection.

If the service starts late, it can skip trace lines more than 12 seconds old. In observer images it forwards up to 21 skipped query records (12 in older images) with the prefix `Earlier` for manual review. These records may come from another boot. The replay ignores them. When the log contains `Gauge observer enabled` and the provider submits credentials, the extra check requires a complete live query that ended before submission. A missing sign-in notification still fails the check. See the [reset test](../../docs/ContinuousLock.md#which-desktop-was-active-when-windows-reported-an-unlocked-session).

For the [v0.3.0 investigation](../../docs/ContinuousLock.md), replay a completed capture with the extra check below. Use the same profile that produced the logs.

```powershell
.\scripts\lab.ps1 suite full $CaptureFolder --require-locked-start
```

The usual checks still run. The extra checks read the saved portion of each log before the operator was asked to unlock and compare it with the rest of that boot. The boot with Windows restart sign-in turned off ends in a reset. Its evidence comes from the reset checkpoint and it has no unlock to check. The checks exclude setup and manual recovery after a rejected password.

An unlocked or unknown `FOLLOW` or `T3-WINDOW` reading before manual input counts against a locked start. When the test includes an unlock, both Run and Startup must report the transition in the same processes that launched while locked. The replay compares session ID, process ID and creation time. A new process with a reused ID fails. A fresh poll started after the unlock notification must also show the same Explorer process.

The probes can see the transition before the service receives the unlock notification. The replay allows up to one second of lead only when the report follows the checkpoint in both the file and guest timestamps. This tolerance concerns notification timing. It cannot confirm when Windows accepted the password. A report from a later boot cannot fill a gap.

For each expected automatic sign-in, the observer must record one sign-in notification for the test account. The check rejects an unlocked or unknown state in the account's sign-in notification, lock notifications or console polls. It also checks account readings before the sign-in notification, since the notifications can arrive out of order. An ambiguous session or missing sign-in notification means there is insufficient evidence.

The service reads the account name before querying the session state. If the eventual sign-in session already appears active or unlocked but the name lookup did not identify the test account, strict replay flags the ambiguity. A locked poll for the test account must also report an active connection when the capture includes that field. Older logs can lack the connection field. A late poll can contradict the saved capture if its query began before the cutoff.

To [compare a poll with the helpers](../../docs/ContinuousLock.md#how-early-did-windows-identify-the-signed-in-user), use the end of the poll's `sample` interval. Match both helper process IDs to their `ready` and `WTS=5` records. Compare guest times because the service lists processes before writing the poll and the helpers can defer their logs.

The observer records when its sign-in query starts and ends, including for a locked result. If a helper recorded a lock notification by the end of the query, the reading may already reflect that lock. The replay flags the timing as inconclusive. For older captures without a query interval it uses the report time. A late report alone cannot establish what Windows showed at sign-in.

The replay checks session state changes from the optional desktop observer in diagnostic builds. An unlocked or unknown state fails the check even if the service later reports a locked session. In [two QEMU boots](../../docs/ContinuousLock.md#what-did-the-second-observer-see) the service missed an earlier unlocked reading.

The replay also checks input desktop readings from the lock helpers and the desktop observer. A reading of 0 identifies Winlogon. A reading of 1 identifies Default and requires review. Other values leave the desktop unconfirmed. A change to Default can occur while the lock screen remains visible. These readings cannot establish which pixels appeared on screen or whether an app received input. Older logs can lack desktop samples altogether.

The [v0.2.2 lock helpers](../../docs/ContinuousLock.md#can-writing-the-log-delay-a-lock-request) write their events after their lock loops end. Read each event's guest time. File order across processes can differ from event order. New observer builds report `Gauge observer enabled trace=deferred`. On an app sign-in, strict replay requires both complete batches before manual input, even if the log lost every batch marker. A Windows-managed sign-in does not start these helpers. For older builds, a batch marker still triggers both checks. Each must match its original process ID and reported event count. A missing batch, overflow or incomplete write leaves the evidence inconclusive. A later log cannot fill the gap. Older logs without batch markers still use the original checks.

The check also flags a [desktop switch notification](../../docs/ContinuousLock.md#did-windows-report-a-desktop-switch-before-locking) (`WTS=15`) or an unlock notification (`WTS=8`) before manual input. The observer's periodic `sample` combines the input desktop number times ten with the last session flag. Only zero indicates both Winlogon and a locked reading. A sample can reveal a problem even when the log lacks the individual change record.

Helpers can report events in batches. The replay reads past the checkpoint up to the next boot. It flags a contradictory desktop reading, observer state or notification if the guest time is earlier than or equal to a time in the saved prefix, or if the order is ambiguous. It also checks delayed helper lock notifications against the sign-in query. Late records cannot supply missing evidence for a pass.

The flag is for offline replay. It does not change the live test sequence or its timeouts. **A pass cannot prove continuous locking.** The last recorded guest timestamp can precede the operator's first input. Unrecorded activity, gaps between samples and events after that timestamp can still escape this check. The existing checks for later events still apply.

### Record the display and input

This check records whether the user's desktop appears or accepts input while Windows reports an unlocked session. Add `--display-probe` to the observer build.

```powershell
.\scripts\lab.ps1 build --zig $Zig --owner-trial --observe-sign-in --display-probe --output $Image
```

**Never install this image outside a disposable guest.** It opens a magenta window on the user's desktop. It counts key presses and clicks but stores no key codes. It leaves input unblocked on every second fallback boot.

Start QEMU with a second QMP socket on `127.0.0.1` and a 1280 × 800 display. The [recorder](record_display.py) reads the screen and the [probe page](DisplayProbe.h) from the QEMU process without pausing the guest. Use `--reset` to begin with an unexpected reset. Add `--input 45` on boots with unblocked input. Pass the same log file that receives the guest's serial output.

```powershell
pythonw tests\qemu\record_display.py --pid $QemuPid --qmp $Port --serial $Log --output $Run --seconds 560 --reset
```

Create a file named `stop` in the output folder to end the recording. Unlock the guest by hand before that. The probe then flashes its window and the recorder sends ten test inputs. Analyse the recording afterwards.

```powershell
pythonw tests\qemu\analyze_display.py $Run --frames --after 160 --limit 400
```

Check these values in `summary.json`.

| Value | What to look for |
| --- | --- |
| `dropped`, `failed` | Both must be zero. |
| `cadence_interval` | The longest gap between screen samples near the unlocked reading. |
| `clock_late_at_most_ms` | The limit on how late a converted guest time can be. |
| `guest_stalls` | Any stall over 20 ms during the unlocked reading leaves the result inconclusive. |
| `desktop` | The input desktop. `0` is Winlogon, `1` is Default and `9` is unknown. |
| `canary_before_unlock` | Any value above zero means the user's desktop was visible. |
| `default_input_before_unlock` | Input that reached the magenta window before the manual unlock. |
| `flash_control` | The flashes that the recording showed. Windows does not draw every short flash. |

Review the exported frames as well. Windows can take longer to draw the magenta window than to switch desktops. Keep recordings in the lab because frames can show account details.

### Check whether an ordinary app receives input

Add `--key-listener` to the observer build. The test program in the Startup folder then opens a small window as the signed-in user.

```powershell
.\scripts\lab.ps1 build --zig $Zig --owner-trial --observe-sign-in --key-listener --output $Image
```

The [listener](KeyListener.cs) reports F6, F7, the space bar and left clicks to the serial log. It counts any other key without naming it. Each `KEYS via=` line gives the method, the Windows lock flag and the input desktop.

1. Wait for `KEYS ready`. Check that it reports `elevated=False`.
2. Wait for `KEYS now state=0 desktop=Default`. Windows is then locked and the lock screen is on the user's desktop. An ordinary app reports the Winlogon desktop as `unavailable`.
3. Send one input. Windows can switch to the password prompt afterwards, so wait for step 2 again before the next one.
4. Unlock the guest. Click the window, then send the same inputs as a control.
5. Press Windows + L and repeat steps 2 and 3 for comparison.

Check the `KEYS other` totals before and after you type the password. An increase means that the app saw those keys.

### Desktop switch notifications

The two lock helpers must register before reporting readiness. A registration failure logs `switch_unavailable=1`. When either receives a switch, it signals withdrawal first and adds `switch=1` to its deferred trace. The timestamp can follow cancellation. Strict replay flags a switch in either helper even if the diagnostic observer missed it.

To reproduce the [cancellation check](../../docs/Recovery22.md#what-if-the-desktop-switches-between-checks), use a separate disposable build. Have one helper call its switch callback once when it first sees the session marker before sign-in. In this build only, let the provider wait up to 800 ms for the withdrawal signal after the marker write. Require two approvals, a signalled wait, a switch record, cancellation before expiry, successful marker and request removal, and input release. Check for an empty console and no submission before manual input. Verify one manual sign-in with both programs running and no second lock. Use an unmodified observer build for the recovery control.

With `--observe-sign-in`, newer diagnostic builds write `Gauge desktop_events=1`. On fallback, strict replay requires the observer to report `switch_monitor=1` before submission. A Windows-managed sign-in does not start this observer. Older logs without the header and switch records still use the polling checks.

Each [desktop switch](https://learn.microsoft.com/en-us/windows/win32/winauto/event-constants) produces two records from one process with the same delivery timestamp. The [event tick](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nc-winuser-wineventproc) in `switch_tick` uses the system tick clock. Do not subtract it from a time of day. The observer reads `switch_desk` at delivery. It can already differ from the desktop that triggered the event.

Strict replay flags a switch before manual input even if Winlogon has regained control by delivery. It rejects incomplete pairs and counts delayed reports against their original capture time. A later switch while unlocking is expected. Silence cannot establish a continuous lock. See the [reset comparison](../../docs/Recovery22.md#how-long-was-the-desktop-usable).

### Input release after cancellation

The input helper buffers up to 64 reports while it holds input. It writes them after release, using the original event times. A new diagnostic service announces this with `Gauge input_trace=deferred`. For an app sign-in or password rejection, replay requires a complete batch from the original helper whenever `Gauge input_trace=deferred`, `Gauge observer enabled trace=deferred` or `Gauge desktop_events=1` is present. It checks the count and process ID on `Input flushed` and rejects overflow. Older captures without those markers use the previous checks.

For a [cancellation test](../../docs/Recovery22.md#when-does-input-return-after-cancellation), compare the helper's `release_begin` and `released` times with the provider's cleanup times. Check manual sign-in separately. The time a report reaches the serial log can differ from the time of the event.

Do not use the arrival of `Input held=1` to trigger a live test. The helper now writes that report after it releases input. The batch footer appears before the release record in the file. Replay checks that the footer timestamp is at or after the release time.

### Optional input window

For [diagnostic captures with a test window](../../docs/Recovery22.md#did-input-reach-a-program), strict replay checks the window's own event times. Its `ready` report must precede the checkpoint. Record any pre-unlock test input before saving that checkpoint. After Windows confirms a manual unlock, click the same window once and press F6 once. Keep the log running until both reports arrive.

The check flags input before the checkpoint. It also flags a late report if the window handled the input at or before the unlock notification. Both control events must come from the original process in an unlocked session on the default desktop, in order. A successful control shows that the window could receive those inputs after unlock. It cannot show where earlier input went or cover time before the window opened.

Normal builds have no window. For a completed Crash capture from a diagnostic build with the window, use the following command. It includes the strict startup checks and fails if all window reports are missing.

```powershell
.\scripts\lab.ps1 suite crash $CaptureFolder --require-window
```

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

### How the verifier identifies a reset

Before the reset, record the latest Kernel-Power event 41 with its time or confirm that there is no such event. After the reset, require a full boot (Kernel-Boot event 27, type 0). Its time must be later than the previous event 41 and the previous boot time, if recorded. Both event 41 and EventLog event 6008 must have times at or after the new boot.

Windows can [reuse record numbers after a reset](../../docs/ContinuousLock.md#when-windows-boot-history-was-unavailable). A higher number alone cannot confirm a new crash. If the clock moves backwards, records conflict or an older capture lacks the required times, the verifier cannot confirm the reset. This check identifies the boot to review. The suite checks sign-in and locking separately.

### Quick

1. **ownerreset** starts a clean copy. Run `trial.ps1 ownerreset` inside the guest, enter the disposable password and choose **Test on next boot**.
2. **reset-trial** resets that VM through QEMU within 120 seconds of `PASS ownerreset ready`. Wait for the [reset evidence](#how-the-verifier-identifies-a-reset) and the locked startup checks.
3. **unlock-trial** unlocks the same session. Return control with the guest still running. Discard the copy after `close`.

### Crash with restart sign-in enabled

Use the [observer image](#check-the-first-sign-in-readings) on a fresh disposable copy. Quick tests a one-boot trial. Standard and Full turn off the Windows account setting before the reset. This additional test keeps the setting on throughout.

Use `-Profile crash` with the [coordinator](#running-with-a-lab-controller), or run the steps below manually. The coordinator records the checkpoint itself. Run the extra lock check separately after it finishes.

1. **ownercrash** runs `trial.ps1 ownercrash` in the guest. Choose **Enable every boot**. The fixture checks the account setting and records the original boot and crash history.
2. **reset-recurring** resets the VM through QEMU within 120 seconds of `PASS ownercrash ready`. Wait for the service decision, lock and both startup programs before sending input. Save the checkpoint with `suite crash $CaptureFolder --step reset-recurring --record`. A manual prompt with no signed-in user fails automatic recovery.
3. **unlock-recurring** requires one authenticated unlock. Keep the log running until both programs report back and the observer sees the same Explorer process again. Run `suite crash $CaptureFolder` and repeat with `--require-locked-start`. Discard the guest after shutdown.

**Did Windows record a stop error?** A QEMU reset tests an unexpected restart. To check a specific Windows stop error, use a sign-in observer build and replay the completed capture with `suite crash $CaptureFolder --require-stop-code 0x80` (replace `0x80` with the expected nonzero code). You can combine this with `--require-locked-start`. The two checks answer separate questions.

The observer reads the decimal `BugcheckCode` from Kernel-Power event 41. Replay reports `windows_stop_code` in hexadecimal only if the saved pre-input checkpoint contains fresh restart evidence and a nonzero code. Older captures, missing or zero codes and invalid checkpoints give `null` and cannot pass a requested code check. See the [reset comparison](../../docs/RestartStudy.md#did-windows-record-a-stop-error).

**Optional [Event Log comparison](../../docs/Recovery22.md#starting-windows-event-log-first).** Run the manual test twice with the same observer image, a fresh guest and a separate capture folder for each run. For the second run only, use `trial.ps1 ownercrash -EventLogDependency` in the guest. The fixture checks that the installed service has no dependencies, adds Windows Event Log and verifies the saved configuration. Require `QA PASS guest EventLog dependency confirmed` before the ready line. Label this result as a modified guest. It cannot count as a test of the default installation. Keep the same sign-in checks and never retry a refusal on the same boot.

**Optional [Winlogon comparison](../../docs/Recovery22.md#what-did-winlogon-record).** Run the manual test on a fresh observer guest with `trial.ps1 ownercrash -TraceWinlogon`. Require `QA PASS guest Winlogon diagnostics enabled` before the ready line. The fixture checks the guest event definitions and enables the diagnostic channel only on the disposable disk. Keep the default service dependencies for this comparison.

The observer checks the current console's Winlogon process every 45 seconds for six passes. Each pass repeats the matching records since process start. Compare the times after `@` with the session readings. The leading timestamp gives the collection time. Keep raw logs private. Check for missing passes, empty results or `Winlogon unavailable` before interpreting the trace.

Save the crash replay through unlock first. For a separate control, press Windows + L before the last pass and look for a lock start (6113). Keep the control outside the crash replay. Replay labels the diagnostic run even on failure. Review the events separately. They cannot establish continuous locking or override a failed check.

Require a new crash record, a full boot with a later timestamp, an unchanged LSA 320 record and a service approval tied to that boot's event number and timestamp. The event number alone can go backwards after a reset. A recorded boot history failure rules out a pass. The absence of that failure cannot establish that the screen stayed locked.

In the [first recurring reset](../../docs/ContinuousLock.md#unexpected-reset-with-enable-every-boot-and-arso-on), the lock notification arrived before the sign-in notification. The verifier reports both times and refuses the checkpoint. Preserve the log in its original order. Report any subsequent manual unlock separately.

### Standard and Full

| Action | What the controller or operator does |
| --- | --- |
| owneralways | Start a clean copy. Run `trial.ps1 owneralways`, enter the disposable password and choose **Enable every boot**. The fixture checks the wrong password first, validates storage permissions, enables ARSO and requests a restart. |
| native | Let Windows finish the prepared sign-in without touching the guest. If setup has already restarted the VM, keep the same log and let this step verify the second boot. Wait for locked startup. |
| owneroff | Unlock, turn off **Use my sign-in info** in the guest and run `trial.ps1 owneroff`. Wait for fallback startup after the restart. |
| reset | Reset the still-locked VM through QEMU. Wait for the [reset evidence](#how-the-verifier-identifies-a-reset) and the next locked startup. |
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

A single unlocked session sample before manual unlock fails the strict startup check, even if input stayed blocked. Report the session flag, what appeared on the display and any input the test window received separately.

The replay also flags `Default` after a lock notification. In [two diagnostic runs](../../docs/ContinuousLock.md#what-did-the-second-observer-see), Windows still reported a lock and the capture showed the lock screen. Record whether the reading came before or after the lock. A desktop name alone cannot establish exposure.

Missing observations or a missed fault window leave the affected question open. Successful samples alone cannot prove a guarantee. Keep the warning until we can explain what prevents access even if the app stops running.
