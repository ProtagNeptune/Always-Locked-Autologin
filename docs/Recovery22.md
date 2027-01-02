# Can the app start the usual programs behind a lock?

**An immediate disconnect did not reliably preserve the session.** Windows signed the user out on one boot and kept the session on another. Waiting for the sign-in script also did not delay every startup program.

## Was the unlocked session attached to the console?

**Yes, at both ends of the query.** On 2027-01-02 we reset a disposable Windows 11 Home 26300.10251 guest after enabling automatic sign-in on every boot. Windows recorded events 41 and 6008. We saw no LSA event 320. The app submitted the sign-in.

The [diagnostic observers](../tests/qemu/Suite.md#check-the-first-sign-in-readings) used the Windows [physical console ID](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-wtsgetactiveconsolesessionid). The native observer ran in session 1. Its console readings before and after each query below were also 1.

| Guest time | Observation |
| --- | --- |
| 00:31:42.087 to 00:31:42.096 | The native observer reported a locked session before submission. |
| 00:31:42.277 | The app submitted the sign-in. |
| 00:31:44.543 | Windows reported session 1 unlocked. The input desktop was Winlogon on both sides of the query. |
| 00:31:44.738 to 00:31:44.742 | The native observer reported session 1 locked. Both desktop checks still identified Winlogon. |
| 00:31:44.811 and 00:31:44.821 | The service began handling sign-in and lock notifications respectively. |
| 00:31:44.825 to 00:31:44.845 | The service checked the sign-in state. It saw a lock. All three console IDs for this callback were 1. |
| 00:32:16.253 | The observer reported the Default input desktop. The service polls on either side reported session 1 locked and attached. |

The unlocked and locked results were **199 ms apart**. The first service callback began after both readings. The result rules out an observation of a different session at those sample times. It does not tell us how long Windows reported the unlocked state, what appeared on the display or whether an app could receive input. The added measurements can also affect timing.

The first observer report after sign-in showed a maximum loop gap of 203 ms since the observer started. We do not know exactly when that gap occurred. The test ran alongside another VM. The diagnostic image had SHA-256 `6bbbf9097ccb05768571af9914728d3633916bc8db1f4183c7427efb45857c0b`.

The same observer recorded readiness before submission, both session notifications and a sample with its gap at 00:31:45.165, after input release. To check the verifier, we separately omitted readiness, each notification and the gap records from copies in memory. Strict replay flagged each omission. These were replay tests. We did not stop the observer inside the guest.

The Run and Startup programs both reported a lock in session 1. The pre-input recovery check passed. The stricter check flagged the unlocked reading, overlapping notifications and the later desktop change. We saved the pre-input evidence before the host monitor requested shutdown because a host reading was stale. Two further copies shut down under memory pressure before setup. These runs did not test whether the same programs survived unlock.

### Did the unlocked reading recur with only one VM running?

**Yes.** We repeated the reset on two fresh copies using the same diagnostic image and the usual service order. On the first solo boot, the app reported error 1722 while Windows Event Log was starting. It left Windows at manual sign-in. There was no automatic sign-in to time.

On the second solo boot, Windows recorded events 41 and 6008 and no LSA event 320. The app submitted the sign-in. Both observers saw the attached session unlocked. The console ID stayed at 1 across each query.

| Guest time | Second solo boot |
| --- | --- |
| 01:37:38.096 | The desktop observer reported an unlocked session. |
| 01:37:38.215 | The service also reported it unlocked. |
| 01:37:38.237 | The desktop observer reported a lock. |
| 01:37:38.261 | The service reported a lock. |
| 01:37:38.302 | The input helper reported releasing input. |
| 01:38:00.320 | The observer reported the Default input desktop. Service polls before and after this reading reported a lock. |
| 01:39:01.476 and 01:40:02.063 | The Run and Startup programs each reported a locked launch. |
| 01:40:59.780 | Windows notified the service of an unlock after one password entry. Both programs reported the transition and the next service poll saw the same Explorer process. |

The observer readings were **141 ms apart** when running alone and **199 ms apart** with a second VM. A second guest was unnecessary to reproduce the unlocked reading. These samples cannot tell us whether the second guest affected timing, how long the session was unlocked or whether the desktop was visible or usable.

The recovery replay passed. It matched both programs and Explorer by session, process ID and start time through unlock. The strict replay failed on the unlocked readings and the later input desktop observations. These were hard resets. Neither solo test established recovery from a [Windows stop error](RestartStudy.md#did-windows-record-a-stop-error).

### Did the service detect a real console change?

Yes, during shutdown. The service received a [console disconnect notification](https://learn.microsoft.com/en-us/windows/win32/termserv/wm-wtssession-change) for session 1 at 00:39:39.735. At callback entry and on both sides of the query, Windows returned no attached console. At 00:39:39.945 the service received a connection notification for session 2. All three readings gave 2. This verifies the service measurement during shutdown. We did not change consoles during sign-in.

## Test setup

On 2026-12-31 we tested diagnostic builds based on `2823701` in QEMU. We used disposable copies of one Windows 11 Home 26300.10251 guest with a local account. We selected **Enable every boot** and then turned off Automatic Restart Sign-On (ARSO) for that account so the app would handle sign-in.

An observer recorded session changes, the lock state and process start times. Test programs reported the session state at launch from the Run key, the Startup folder and a scheduled task. The task asked Explorer to open a shortcut 30 seconds after sign-in. It used the interactive account. We used a test program instead of T3 Code.

## Six checks across eight diagnostic boots

We used two boots each for immediate disconnection and quick unlock. The scheduled task comparison used a normal boot and the delayed boot from check 2. Checks 4 and 6 each used a separate boot.

| Check | What happened |
| --- | --- |
| 1. Disconnect at the first opportunity | We removed the watchdog’s 10-second wait before requesting a disconnect. Both boots started with an unlocked reading. Windows then signed the user out on one boot and locked the disconnected session on the other. |
| 2. Delay the sign-in script | After the watchdog confirmed a locked session, the script waited another 50 seconds. The scheduled program ran during that wait. The Run and Startup programs started after it. |
| 3. Start an app from a scheduled task | The scheduled program started 35.35 seconds after sign-in on a normal boot and 31.70 seconds after sign-in with the delay. It saw a locked session both times. |
| 4. Stop the service and all three helpers at sign-in | The test build skipped the Windows lock request. The input helper exited at sign-in. Windows reported an unlocked session, then reported a lock 4.24 seconds later after the backup script requested it. All three programs ran while locked. |
| 5. Unlock promptly | One password entry unlocked the original session on both attempts. In the second test, Windows reported the unlock 349 ms into the script’s one-second check. |
| 6. Stop the service before sign-in | In **Enable every boot** mode, the test service exited before reporting that it was ready. The app waited about 10 seconds, then cancelled automatic sign-in. We saw no password submission or input block. We selected the password option and signed in manually once. All three programs ran afterwards. |

## What the timings mean

In checks 1, 4 and 5, the test build skipped the experimental Windows lock request to simulate Windows ignoring it. Both lock helpers exited at sign-in. The watchdog also exited at sign-in in checks 4 and 5. The input helper reported blocking input on both disconnect boots. It stayed until lock confirmation in the quick unlock tests.

In check 4, the app’s input block ended when the helper exited. The screen may have been accessible before Windows reported the lock. We did not test keystrokes or clicks during those 4.24 seconds. The backup script observed a locked session for one second and let startup continue. Explorer started afterwards.

The watchdog reported a successful disconnect request on both attempts. Windows reported sign-out less than a second after the first sign-in. The observer saw no request from the app to sign out. No startup program reported a launch. On the second attempt, Windows reported a disconnected session before it reported a lock. All three programs ran while locked. Entering the password reconnected the original session with the same Explorer process.

The scheduled task itself launched `explorer.exe` to open the shortcut. During the 50-second wait, the program detected an Explorer process but no desktop shell window. Seeing that process alone does not show that the desktop was visible. The program started 22.59 seconds before the wait ended. The script did not hold back the task, and the task’s timer did not check the lock. In [earlier recovery tests](Disconnect21.md#five-recovery-tests-on-windows-11-home), a scheduled program started while Windows still reported an unlocked session.

## Unlocking during the one-second check

On the first attempt, Windows reported an unlock 9.38 seconds after the lock. The script had already finished its check. We observed no second lock or sign-out for the next 32 seconds.

On the second attempt, we paused the script for 20 seconds after Windows locked so we could type the password before the check began. We left the one-second interval unchanged and submitted the password when the script recorded its first locked reading.

Windows reported the unlock 349 ms after that reading. The script recognised the unlock and let startup continue at 367 ms. All three programs ran in the original session. We observed no second lock or sign-out for the next 62 seconds. This test measured how the script handled the unlock. It did not measure how quickly someone could type a password.

## Lock helpers and crash recovery

The two lock helpers now keep up to 64 events each in memory while they try to lock Windows. A slow log write can no longer delay the next attempt inside that loop. Each helper records the time of each event and writes the events after the loop ends.

Either helper can signal that it has stopped while its process is still running. The provider creates a new signal for each attempt. It cancels if the signal already exists, a helper sets it before a check, or the check fails. It also checks the original process handles. These checks cannot detect every hang or prevent a failure after the last check.

The [Crash test](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) checks whether an unexpected reset led to automatic sign-in. The [extra replay checks](../tests/qemu/Suite.md#check-the-first-sign-in-readings) compare the first lock readings and track both startup programs through unlock. A crash can lose buffered events. Incomplete batches leave the evidence inconclusive.

In [four earlier QEMU resets](https://github.com/ProtagNeptune/Always-Locked-Autologin/blob/e183e56ca4588bf0734ee50b26a2c5c467b0ea57/docs/ContinuousLock.md#how-early-did-windows-identify-the-signed-in-user), the service found the signed-in account active and unlocked before either helper recorded sign-in. The difference was 26 to 46 ms. This measures the time between observations. It does not show how long the desktop was accessible.

## Windows 11 Home reset tests on 2027-01-01

We used fresh copies of the Windows 11 Home 26300.10251 guest. We kept Windows restart sign-in enabled, selected **Enable every boot** and reset QEMU without asking Windows to shut down. Each test used a local account and a diagnostic build. We checked the boot history and saved the log before any manual input.

**Early refusal.** On the first attempt at `7d9db1b`, the service reported an event log error when it checked the last boot. The observer could read the new boot and unexpected shutdown events later. The app left the console empty. This run did not reach the lock helpers.

**A helper stopped working but stayed alive.** We repeated the test at `2ee138f`, which also updates the version shown in the window. In the lab copy only, we made the first helper leave its loop after the Windows lock request and kept its process alive. We made the provider wait for that signal so we could test its final check.

The app cancelled before submitting the password. The input helper reported releasing input 2 ms later. The first helper was still running 762 ms after cancellation. Windows accepted one manual sign-in. Both the Run and Startup programs started in that session. We saw no second lock before shutdown.

**Automatic recovery failed on both control runs.** We tested the same build at `2ee138f` twice without the simulated helper failure or the extra wait. Both resets produced new boot and unexpected shutdown records. Both times the service reported `last_boot_failed reason=event_log_error` and declined automatic sign-in. The observer read the new records later. Neither run showed password submission, input blocking, sign-in or startup programs. On the last run we dismissed the lock screen and confirmed that Windows asked for a password.

This error comes from the first [boot history query](../src/managed/Compatibility.cs). We do not know why the query threw an exception. Reading the records later cannot establish what was available when the service started. The verifier rejected both runs as automatic recovery tests.

### Why did Windows ask for a password?

We repeated the reset with a [diagnostic build](../tests/qemu/Suite.md#check-the-first-sign-in-readings) that records the Windows error code. This time the first boot query failed with [error 1722](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--1700-3999-). The remote procedure call (RPC) server was unavailable. The app refused automatic sign-in. Immediately afterwards, it found the Windows Event Log service still starting.

The observer later read the new boot and unexpected shutdown records. All five console readings before manual input showed no user. Windows asked for a password. Neither lock helper started. This run did not test desktop protection after sign-in.

The timing suggests a startup order problem. The service state came from a separate query after refusal. It cannot prove the cause of error 1722 or explain the earlier runs that did not record an error code. A later successful query must never reverse an earlier refusal on that boot.

### Starting Windows Event Log first

We repeated the reset on a fresh copy of Windows 11 Home 26300.10251. Both images contained identical executables. In the second guest only, the test script made the app service depend on Windows Event Log and verified the saved setting before the reset. We left automatic restart sign-in enabled and kept the same boot checks. The installer does not add this dependency.

| Guest configuration | Result after the reset |
| --- | --- |
| Usual service order | The first query failed with error 1722. Windows waited for manual sign-in. |
| Event Log required first | Windows recorded a new full boot and events 41 and 6008. There was no LSA event 320. The app approved fallback sign-in for that boot. |

**Recovery passed.** The Run and Startup programs started while locked. One password unlock returned to the same session, Explorer process and two programs. The replay matched their process IDs and start times.

**The strict lock check failed.** The desktop observer sampled an unlocked session at 18:29:18.462, 70 ms before the first lock helper recorded sign-in. Its next sample reported a locked session at 18:29:18.699. The service’s first sign-in reading also reported a lock. The 237 ms between observer readings is a sampling interval. We did not measure how long the session was unlocked, whether the desktop appeared or whether an app received input.

### Reset within seconds of setup

We repeated the comparison on another fresh guest using the [optional test switch](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) from `5993e07`. The three executables matched the previous tests. The guest confirmed the dependency and reported ready at 18:42:42. The controller requested the reset at 18:42:45. The previous comparison waited about 40 seconds.

The app recognised the configured account and approved sign-in for the new full boot. Windows recorded events 41 and 6008 and no LSA event 320. **Both observers saw an unlocked session.** The desktop observer recorded it at 18:43:19.651. The service recorded it at sign-in at 18:43:20.008 and received the lock notification at 18:43:20.028. The strict replay failed again.

The host monitor paused the guest for about 38 seconds after the lock notification and before the programs started. The Run and Startup programs both reported a locked launch. The first attempt to unlock produced no unlock notification. Windows still reported a locked session and showed the password prompt again. We do not know why. The second attempt unlocked the same session. The recovery replay matched Explorer and both programs across that single recorded unlock. Do not use this run to compare startup speeds.

Two successful recoveries in modified guests cannot establish that the dependency prevented error 1722. Before considering an installer change, check upgrades, removal and manual sign-in when the service cannot start.

### Early reset with the usual service order

We repeated the early reset on a fresh copy using the same image without the optional switch. Setup reported ready at 19:01:13 and QEMU reset at 19:01:15. Windows recorded a new full boot, events 41 and 6008 and no LSA event 320. The provider submitted the automatic sign-in. Both programs started while locked and survived one password unlock in the same session as Explorer. This control shows that an early reset can also recover without changing the service order.

The strict check failed. The observer read an unlocked session at 19:01:53.500. It identified Winlogon as the input desktop immediately before and after the query. The service identified the configured account in an active, unlocked session at 19:01:53.836. The first helper recorded sign-in 86 ms later. By the time the service handled the sign-in notification it read a locked session. We did not measure display or input delivery between those observations.

### What if Windows reports a user in the lock record?

Windows can report an empty account name and then return a lock record for a session that already has a user. The service now checks the name in the [same Windows record as the connection and lock flags](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-wtsinfoex_level1_w). Both names must be empty. A short record or a nonempty name cancels approval. The check runs on both requests and during the polls between them. Recovery after sign-in still reads the state of an occupied session.

The [offline tests](../tests/SessionRecoveryTests.cs) cover both approvals, a conflicting poll and a record that ends one byte before the end of the name field. A name whose first UTF-16 character has a zero low byte must still count as occupied. For this extra check the service reads only the first character and does not log the name.

We reset a disposable Windows 11 Home 26300.10251 guest. The first approval passed. On the second request Windows reported a vacant, connected and locked console. The diagnostic build then passed a synthetic record with a nonempty name to the real parser. The service refused approval at 03:38:18.747. The provider cancelled at 03:38:18.757 without submitting the password. The helper reported input release at 03:38:18.759. The console remained vacant and we opened the password prompt. We did not switch accounts or enter a password on this boot. The diagnostic image had SHA-256 `63e0e4931dba0bf60103c3acc97c7e3f8d5b22f7975ebe6986fa574c2de95f1d`.

On a fresh copy without the simulated conflict, both approvals passed. Windows signed in automatically. Both startup programs reported a locked session and kept their process identities through one password unlock. The observer saw the requested unlock 345 ms before the service notification, within the [replay allowance](../tests/qemu/Suite.md). Both resets recorded new events 41 and 6008 and no LSA event 320. The control image had SHA-256 `2e0c620bf8fcd5df1878564c1abdc96fd54f0ec6e4fee04f7f8d6c913bf004c7`.

**Recovery passed. Continuous locking failed the strict check.** The observer sampled the attached session as unlocked at 03:45:14.909 and locked at 03:45:15.196. The service also recorded an unlocked session at 03:45:15.154. The observer identified Winlogon as the input desktop on either side of the first query. It reported Default at 03:45:43.667. The 287 ms between samples does not measure screen exposure. We did not test input delivery during that interval.

### How long was the desktop usable?

**We could not measure that.** Windows reports the [session lock state](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-wtsinfoex_level1_w) separately from the [desktop receiving input](https://learn.microsoft.com/en-us/windows/win32/winstation/desktops). A query can return unlocked while Winlogon still controls the screen and input. A notification can also arrive after the state changes.

We repeated the reset on a fresh Windows 11 Home 26300.10251 guest. This time the observer also subscribed to desktop switches before the app submitted the sign-in. Times below are relative to the first unlocked result in each run, using the guest clock.

| What the guest recorded | Original run | Repeat with switch notifications |
| --- | ---: | ---: |
| Observer read unlocked, with Winlogon immediately before and after the query | 0 ms | 0 ms |
| Service read unlocked while handling sign-in | +245 ms | +415 ms |
| Observer read locked, with Winlogon immediately before and after the query | +287 ms | +426 ms |
| Service began handling the lock notification | +281 ms | +462 ms |
| Service finished querying the lock state in that callback | +297 ms | +641 ms |
| Observer first saw the Default input desktop | +28,758 ms | +25,969 ms |

The last unlocked reading and the first locked reading were **42 ms apart** in the original run and **11 ms apart** in the repeat. This narrows down when the reported state changed. It cannot tell us when someone could use the desktop. The service also took 179 ms from entering the lock callback to finishing its query in the repeat. Counting that processing time as desktop exposure would be misleading.

The observer received no switch notification during the initial readings. It received one 99 ms after it first saw Default. Windows still reported a locked session. A later QEMU frame showed the lock screen. The observer also recorded switches when we opened the password prompt and unlocked Windows. [Windows queues these events](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook). The callback samples the desktop at delivery. It cannot reconstruct the screen between samples or prove that every switch reached the observer.

**Recovery passed. The strict check failed.** Both startup programs reported a locked session and kept their process identities through one manual unlock. Events 41 and 6008 were present, the stop code was zero and LSA event 320 was absent. The lab monitor paused the VM during initial setup and resumed it before the reset. We sent no input during the measurement. The [diagnostic build](../tests/qemu/Suite.md#desktop-switch-notifications) had SHA-256 `4d2d5bc50902f8dd894dfdf0cae7191f46fe5708ded9208de709a98cd28fff34`.

### When does the second approval expire?

The [first approval](../src/managed/SessionRecovery.cs) expires after 15 seconds. The provider has a shorter deadline once it sends the second request.

The [provider](../src/native/LabView.c) used to limit how long it polled for the service’s reply. It could still use the reply after a long delay. The [deadline](../src/native/Approval.h) now runs from the start of the second request. Waiting for the service and preparing to hand control to Windows share the same 1,800 ms.

The provider checks the time again before asking Windows to lock, before marking the session for automatic sign-in and immediately after creating the marker. If the last check expires it tries to remove that marker. Cancellation discards the prepared sign-in and signals the input helper to stop. A slow operation can still delay cancellation. The timer cannot interrupt a blocked call.

The clock uses [GetTickCount64](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount64), which normally advances in steps of 10 to 16 ms. A pause after the last check can still delay submission. The deadline cannot control Windows after submission or establish continuous locking.

The [offline tests](../tests/ApprovalTests.c) cover a missing start time, a clock moving backwards, long uptime and both time limits. They accept 1,799 ms and refuse 1,800 ms for the second check. The first request still has 3,500 ms to get a reply. This is separate from the service's 15-second limit between approvals.

We tested two diagnostic images on fresh Windows 11 Home 26300.10251 guests with the usual service order. In each case we selected **Enable every boot** and reset QEMU about two seconds after setup. Both boots recorded events 41 and 6008 and no LSA event 320.

| Test | Result |
| --- | --- |
| Normal sign-in | The provider recorded submission 4 ms after recording the second approval. Both startup programs ran while locked and survived one password unlock in the original session. |
| Delay after the Windows lock request | We added a 2,300 ms wait to a separate guest build. The provider reported successful removal of the temporary request and cancelled before submission. The helper released input. All eight console readings before manual input showed no user. |

The normal run **failed the strict lock check**. The observer saw an unlocked session at 19:14:26.639, 70 ms before both helpers recorded sign-in. The 4 ms covers only the interval between two provider records. The second check started earlier.

On the delayed run, Windows accepted one manual password sign-in and started Explorer. The service recorded no lock during the next 44 seconds. The helper reported blocking input for 2,625 ms. The deadline prevented a late submission but did not cut the wait short. The host monitor briefly paused the guest after cancellation. A separate attempt ended during setup when the host reached its temperature limit. We excluded it from the comparison.

### What if the session marker already exists when approval expires?

The helpers use a temporary marker to recognise an automatic sign-in. If it survives cancellation, they could lock a later manual sign-in. In a separate diagnostic build we waited 2,300 ms immediately after the marker was created and before the provider checked the deadline again.

We kept the usual service order. On the first two resets the app refused automatic sign-in because the boot query returned error 1722. Windows Event Log was still starting when the app checked. Neither boot reached the delay. After a third reset Windows Recovery reported insufficient memory for a RAM disk (`0xc0000017`). We selected **Retry**. The resulting boot recorded events 41 and 6008, no LSA event 320 and two service approvals. This run required operator input before Windows started.

| Guest time | Observation |
| --- | --- |
| 19:45:54.761 | The provider started the delay after creating the marker. |
| 19:45:54.773 | The independent observer detected the marker. A marker alone cannot confirm submission. |
| 19:45:57.064 | The provider reported successful removal of the marker and temporary Windows lock request. |
| 19:45:57.066 | The provider recorded expiry and cancellation. The input helper reported release after blocking input for 2,656 ms. |
| 19:47:02.676 | Windows reported a manual sign-in. All ten console samples before we interacted with the sign-in screen showed no user. |
| 19:48:20.676 | Explorer and both startup programs were running in the same session. All 84 console samples after sign-in showed an unlocked session. We saw no lock notification in those 78 seconds. |

This case tested the time check immediately after a successful write. We did not reproduce a stall inside the write, a failure to remove the marker or a pause after the final time check.

### What if a helper withdraws while the provider marks the session?

The [provider](../src/native/LabView.c) checks the active console, the original service and helper processes, the signal that a lock helper is stopping and the input helper's readiness after writing the marker. It uses zero-time waits. A failed wait or a missing signal of readiness cancels the attempt. The original 1.8-second deadline still applies. These checks cannot detect a failure that happens later.

On Windows 11 Home 26300.10251 we used a disposable diagnostic build with the usual service order. The first reset stopped at the boot history check with error 1722. We reset the guest again without signing in. On that boot the first lock helper left its loop when it saw the marker. Only in this test build, the provider waited up to 550 ms for the helper's stop signal before making the final check.

The second approval was logged at 20:01:03.126. The observer saw the marker at 20:01:03.322 and the provider saw the stop signal at 20:01:03.323. At 20:01:03.346 the provider recorded successful removal of the marker and temporary lock request, a failed readiness check and cancellation. The input helper reported release after 1,031 ms. There was no deadline expiry or automatic submission record.

All ten console samples before manual input showed no user. Windows accepted one manual password sign-in. Explorer and both startup programs ran in the same session. All 135 console samples over the next 123 seconds showed it unlocked.

### Did the extra check still allow normal recovery?

We repeated the test with a fresh guest and a diagnostic build without the simulated withdrawal or wait. The first reset again stopped at error 1722. The host monitor requested a graceful shutdown under memory pressure after that refusal. The guest exited normally. We started the same disk again, unlocked the session once and then reset QEMU while the user was signed in.

| Boot | First unlocked reading from the desktop observer | Service reading at sign-in | Recovery |
| --- | --- | --- | --- |
| After the monitored shutdown | 20:14:09.328 | Unlocked at 20:14:09.352, lock notification at 20:14:09.473 | Passed |
| After the unexpected reset | 20:18:14.290 | Locked at 20:18:14.604 | Passed |

Both boots **failed the strict lock check**. In each case the desktop observer identified Winlogon on both sides of the unlocked reading. Later it identified the Default desktop while Windows reported a locked session. These readings cannot tell us whether the user's windows appeared or received input.

On each boot the Run and Startup programs started while locked. One password unlock returned to the same Explorer and both original processes. On the unexpected reset, Windows recorded a new full boot, events 41 and 6008 and no LSA event 320. The first helper received the sign-in notification at 20:18:14.545, 255 ms after the observer's unlocked reading. This interval measures the separation between observations. We did not measure the duration of desktop exposure.

We checked the saved logs for each boot separately with the [recovery and lock checks](../scripts/suite.py). The shutdown interrupted the original test sequence. We did not count it as a complete run of the crash suite.

### What if the session marker disappears?

The helpers and sign-in script use a temporary registry key to recognise an automatic sign-in. They treat a missing key as a manual sign-in. Previously, the provider could create this marker and finish its checks without opening it again.

The provider now requires a successful read of the marker for its own session before handing sign-in to Windows. It uses the original 1.8-second deadline. If the lookup fails, the provider signals the input helper to restore input and tries to clear its Windows lock request. If the marker was already missing, the provider skips deleting that path in case a new key appears there.

The [offline decision tests](../tests/ApprovalTests.c) cover a missing key, missing path, access denial and an unexpected error. The helpers still err on the side of requesting a lock if they cannot tell whether the key exists. A successful lookup establishes only that the provider could open the path at that instant. It cannot rule out replacement, later removal or a different result under another account.

We tested this on Windows 11 Home 26300.10251 in a disposable QEMU guest. After an unexpected reset, a diagnostic build removed the marker immediately before the real lookup. Both service checks had passed. The provider reported a missing key (error 2), cancelled without submitting the password and cleared its lock request. The input helper reported release. Windows still reported an empty session 55 seconds later.

We selected the password option and signed in manually. The Run and Startup programs started in that session. We saw no further lock in the 155 seconds after sign-in. The diagnostic image had SHA-256 `bdb28c54863438e48d227809fb8355dd2dd7556b804fc49b1341f012520a1bb6`. The app does not include the test deletion.

On a fresh copy we left the marker intact and repeated the reset. Both boots recorded new Windows events 41 and 6008 and no LSA event 320. In the control, fallback signed in automatically. Both startup programs launched while locked. One password unlock returned to the same Explorer and both original processes. The control image had SHA-256 `55de104ad51588a17b640d5bda23ea238a0cc976a0533477ee4647bb32554b8d`.

The control passed the recovery checks and failed the [strict check](../tests/qemu/Suite.md#check-the-first-sign-in-readings). The observer sampled an unlocked session at 03:20:27.627 and a locked session at 03:20:27.870. The service also sampled an unlocked session at sign-in. At 03:20:54.961 the observer reported the Default input desktop. These readings do not tell us how long the desktop was visible or whether an app received input. The marker check can cancel before submission. It cannot guarantee what Windows will display afterwards.

### What if the lock request or desktop changes?

Writing the session marker can take time. In v0.2.2, the provider checks the lock request again after the write. It requires the same value, type and registry key timestamp. It also checks that Winlogon is still the input desktop, then checks the console and helper signals. The original 1.8-second limit includes these checks. A timeout cannot interrupt a call that has already started.

The [offline decision tests](../tests/ApprovalTests.c) reject an unconfirmed request and a Default, other or unknown input desktop. These decisions apply only while the provider still controls submission. Windows can switch desktops or ignore the lock request afterwards.

We tested on disposable Windows 11 Home 26300.10251 guests with a local account and the normal service startup order. Each fault was confined to a separate observer image.

**Request removed.** The first reset stopped at boot history error 1722 before the test could run. On the next reset both service checks passed. The fixture removed the app's own unchanged request immediately after the marker write. At 21:09:14.579 the provider reported that the marker was removed, the request was absent and sign-in was cancelled. The input helper reported release in the same millisecond. The deadline had not expired.

All nine console readings in the capture before manual input showed no user. We saw no password submission or automatic sign-in. Windows accepted one manual sign-in at 21:10:26.304. The Run and Startup programs started at 21:12:02.081 and 21:12:58.283. All 175 subsequent signed-in readings through 21:13:11.518 showed an unlocked session. We saw no lock notification.

**Desktop query unavailable.** On a fresh guest the first reset stopped at error 1722. The second stopped when the service did not give its second approval. We signed in manually and reset the guest again. Only the third reset reached the test. The fixture changed a successful Winlogon reading to the code for an unreadable desktop. We did not physically detach the console.

At 21:21:02.803 on the second boot, the app cancelled before requesting a lock. On the third boot at 21:24:23.534, it cancelled after creating the marker. It reported successful removal of both the marker and the unchanged request, then released input. All seven console readings before manual input showed no user. We saw no password submission. Windows accepted one manual sign-in at 21:25:28.374. Both programs and Explorer ran in that session. All 135 signed-in readings through 21:27:41.780 showed an unlocked session.

**Control without either fault.** The observer image had SHA-256 `5065d6577b04a28d877881ee28d4544a5069200b9b77fa9ed357a3e1fe2a46c7`. The first unexpected reset reached automatic sign-in. The [crash replay](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) passed the checkpoint before manual input but **failed the full run**.

| Guest time | Observation |
| --- | --- |
| 21:34:49.849 | The provider recorded submission after both service approvals. |
| 21:34:51.486 | The desktop observer sampled an unlocked session with Winlogon on both sides of the query. A separate service poll also reported unlocked. |
| 21:34:51.715 | The observer sampled a lock. The service recorded a locked session in its sign-in report at 21:34:51.723. |
| 21:36:28.161 and 21:37:30.307 | The Run and Startup programs started while locked. |
| 21:38:18.101 and 21:38:18.121 | After password entry, the same Startup and Run processes reported an unlocked session. The desktop observer received its unlock notification at 21:38:18.119. |
| 21:38:18.162 to 21:38:19.960 | The service began a poll that returned unlocked. It logged its unlock report 1,798 ms later. This build did not record when the callback began. |

The replay allows at most 1,000 ms between an early poll and the service notification. Both the service poll and the Startup report fell outside this limit, so unlock timing remains inconclusive. A separate comparison matched the original process IDs and start times for both programs and Explorer. The strict check also failed on the earlier unlocked reading during automatic sign-in. The 229 ms between the desktop observer's readings cannot tell us whether the desktop appeared or received input.

### Earlier captures checked again

- **Policy pause.** In an earlier [policy test](../tests/qemu/README.md#account-lock-policy), the service paused fallback and the test removed the policy before a reset. The replay confirmed a new crash, a paused installation and an empty console until manual sign-in. Both programs started afterwards. Removal restored the original settings.
- **Startup programs.** In a separate earlier reset, the two original programs survived unlock. The stricter replay found an unlocked desktop observation during sign-in. The log also listed the lock before sign-in and left the unlock timing uncertain. We could verify process continuity from the saved captures, but we could not count this as a passing end-to-end run.

## What did Winlogon record?

**Automatic recovery passed. The strict lock check failed.** On 2027-01-01 we reset a disposable Windows 11 Home 26300.10251 guest two seconds after setup confirmed **Enable every boot**. The account still allowed Windows restart sign-in. The [observer image](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) used the app from `1c500a6` with extra diagnostics in the guest. We left the service dependencies unchanged.

Windows recorded a full boot and new events 41 and 6008. The observer found no LSA event 320. The app submitted the password. We compared the guest's Winlogon event timestamps with the observer and service readings. Some records arrived late, so the table follows guest time.

| Guest time | What happened |
| --- | --- |
| 20:45:21.345 | The app submitted the password. |
| 20:45:21.657 | Winlogon recorded the start of sign-in (6108). |
| 20:45:23.754 | The observer read an unlocked session. It identified Winlogon as the input desktop immediately before and after the query. |
| 20:45:24.093–24.102 | The service independently sampled an unlocked session. |
| 20:45:24.108 | The observer read a locked session. |
| 20:45:24.162–24.174 | The service saw a locked session at the sign-in notification, then received the lock notification. |
| 20:45:52.871 | Winlogon recorded the end of sign-in (6112). |
| 20:45:54.182 | The observer identified the Default input desktop while the session still reported locked. |
| 20:46:55.707 and 20:47:56.174 | The Run and Startup programs started while locked. |
| 20:48:30.756–31.614 | Winlogon recorded the password unlock (6105 and 6106). Both programs and Explorer kept their original processes. |

The two observer readings were 354 ms apart. They do not measure how long the desktop was visible or responsive. The saved checkpoint also placed the first unlocked service poll during manual unlock 2 ms before the unlock notification. The replay verified that this poll came after the checkpoint.

**Manual lock comparison.** We saved the completed crash test before pressing Windows + L. In the same session, Winlogon recorded a lock start (6113) at 20:48:55.131. The service received the lock notification at 20:48:55.900. The sixth and final read at 20:49:50.816 still showed no lock stop (6114 or 6115).

None of the six reads showed a separate lock start or stop for automatic recovery. The manual comparison shows the trace could report a lock start on this guest. It does not explain the missing events. Neither the end of sign-in nor the presence or absence of a lock event establishes what Windows displayed or whether it accepted input. The app makes no sign-in decision from these records.

## When did the service start checking the session?

The service can start handling a lock while it is still processing sign-in. A locked reading in its sign-in report can therefore miss an earlier unlocked session. We added [callback timestamps](../tests/qemu/Suite.md) to the QEMU observer to distinguish callback entry from the state query and the final report. This changes the test image only.

On Windows 11 Home 26300.10251, the first reset timed out waiting for the service. On the second reset, the first check passed but the second did not. The app left both boots at manual sign-in without submitting the password. On the second boot the input helper also reported releasing input. Windows accepted manual sign-in and Explorer started. We reset that guest again. These retries rule out a first-try crash recovery pass.

On the third reset, both checks passed and Windows signed in. The observer image had SHA-256 `64c60df8bff93524740ae839975c860b229be750fc9abe40288bdf5b7067461c`.

| Guest time | Observation |
| --- | --- |
| 21:58:49.671 | The desktop observer read an unlocked session. It identified Winlogon before and after the query. |
| 21:58:49.765 | The service entered the sign-in callback. |
| 21:58:49.775 | The service entered the lock callback. |
| 21:58:49.777 | The desktop observer read a locked session. |
| 21:58:50.008 to 21:58:50.014 | The sign-in callback queried the session and reported a lock. |
| 21:58:50.043 to 21:58:50.045 | The lock callback queried the session and also reported a lock. |

The sign-in query began 233 ms after the lock callback started. Strict replay flags both the unlocked observation and the overlapping callbacks. The 106 ms between desktop observer readings does not measure exposure to the screen or input.

**Manual unlock.** The Run and Startup programs both launched while locked. The host monitor paused the guest under memory pressure between the launches, so we did not compare startup speeds. We saved the log before entering the password. Both programs and Explorer retained their process IDs and start times across one unlock.

The desktop observer recorded unlock at 22:03:32.060. The service entered its unlock callback 345 ms later at 22:03:32.405 and logged the result at 22:03:32.419. Only 14 ms elapsed inside this callback before the report. That cannot explain how much of the earlier 1,798 ms gap came from the queries in that other run.

We checked the third boot separately against the saved pre-input log. The recovery and unlock checks passed for that boot. The initial lock checks failed. We kept both earlier attempts in the capture and did not count the sequence as a passing crash profile.

## What if Windows reports a lock before sign-in?

The empty console can already report a lock. Previously, a lock notification could stop both lock helpers before they received sign-in. The input helper could also accept a locked reading from the empty console.

The three helpers now wait for both [sign-in and lock notifications](https://learn.microsoft.com/en-us/windows/win32/termserv/wm-wtssession-change) for their session, in either order. To confirm the lock, each helper then checks that the same session is [active](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ne-wtsapi32-wts_connectstate_class) and [locked](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-wtsinfoex_level1_w) in one Windows reading. An unlock before sign-in clears the earlier lock. An unlock after both notifications lets the helpers stop without requesting another lock.

Cancellation, sign-out and time limits still let input return. A helper can exit or Windows can restore input independently. This change cannot keep the desktop hidden between authentication and the first lock.

The [offline tests](../tests/ApprovalTests.c) cover both notification orders, duplicate messages, an unlock between lock and sign-in, a logon at tick zero and a rapid unlock. On 2027-01-02 we also ran three disposable Windows 11 Home 26300.10251 guests with the usual service order. Each recorded a new full boot after a QEMU reset, events 41 and 6008, a zero stop code and no LSA event 320.

### Normal guest with the updated helpers

The input helper recorded sign-in at 01:59:02.380 and lock at 01:59:02.398. It confirmed the lock and released input at 01:59:02.420. Both lock helpers also received sign-in first. The desktop observer had already seen the attached session **unlocked** at 01:59:02.317 and then locked at 01:59:02.416. These readings were 99 ms apart. They do not measure exposure time.

**The automated recovery check failed.** The service started handling sign-in at 01:59:02.404 and lock at 01:59:02.408. The lock report finished first, at 01:59:02.430, followed by sign-in at 01:59:02.432. We kept the original order and saved the log separately without a passing checkpoint. An independent check matched both startup programs and Explorer across one password unlock. The diagnostic image had SHA-256 `8269e63477511a6cc5bab2a32585b39bf27703b074e2e67f6d59b61e7f7bb5bd`.

### Repeat on a fresh copy of the same image

The observer again saw the attached session unlocked at 02:21:59.608 and locked at 02:21:59.713. The input helper received sign-in at 02:21:59.723 and lock at 02:21:59.745. It confirmed the lock and released input at 02:21:59.761. Both lock helpers also received sign-in first.

**The automated check failed again.** The service began handling sign-in at 02:21:59.737 and lock at 02:21:59.741. The lock report finished 9 ms before the sign-in report. We saved the evidence without a passing checkpoint. The overlapping reports cannot establish when protection began.

The Run and Startup programs both reported a locked launch. After one password unlock at 02:25:49, the separate continuity check matched both programs and Explorer by session, process ID and start time. Neither run measured what the user could see or do between the two observer readings.

We ran the [updated diagnostic check](../tests/qemu/Suite.md#check-the-first-sign-in-readings) on both saved pre-input logs. In each case it reported that the service began handling sign-in 4 ms before lock. Both logs still failed the original order check and neither produced a checkpoint.

### Early lock while the console was empty

Only this guest simulated lock notifications. Its input helper read a locked session and handled a simulated lock before announcing readiness. The first lock helper handled another simulated lock after the provider created the session marker. The provider waited up to 700 ms for withdrawal and would also cancel on timeout. A brief host resource pause ended before either simulation.

The input helper recorded the early lock at 02:11:47.079. The service approved the second check at 02:11:47.224. The provider cancelled at 02:11:47.240 without submitting credentials. It reported successful removal of the marker and Windows lock request. The input helper recorded cancellation and released input at 02:11:47.244. It never reported a confirmed lock.

Windows accepted one manual sign-in at 02:13:02.422. Explorer and both test programs started in the unlocked session. We saw no further sign-in or lock during the next 150 seconds.

The simulation tested early lock followed by cancellation. We have only tested early lock followed by successful sign-in in the offline decision tests. The modified guest image had SHA-256 `3d34c5cbe238c6a1f62494efd74b8e13fa8c32a96f9e44c1afa12dfe9a0d8e10`. Neither simulation is in the app.

## What if the desktop switches between checks?

The provider checks which desktop has input before and after creating its session marker. Both checks can see Winlogon even if another desktop briefly took control. The two lock helpers now [subscribe](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook) to [desktop switches](https://learn.microsoft.com/en-us/windows/win32/winauto/event-constants) before reporting readiness. If either subscription fails, the provider cannot proceed.

On delivery, the helper withdraws approval before recording the event. The provider checks the same signal it uses for session changes. A return to Winlogon cannot restore approval. The helpers continue trying to lock if Windows already received the sign-in. They do not monitor keystrokes or mouse movements.

Windows queues these notifications. A helper can miss the final check even if Windows switched desktops earlier. This only gives the provider another reason to cancel while it still controls sign-in. It cannot ensure that Windows will keep the screen locked.

### Simulated switch before submission

We tested on Windows 11 Home 26300.10251. In this [disposable build](../tests/qemu/Suite.md#desktop-switch-notifications), the first helper called its own callback once after seeing the session marker. The provider waited up to 800 ms for the withdrawal signal. This tests the decision after delivery. We did not make Windows switch desktops. The image had SHA-256 `c46efa506b4b4ac9c8c96946e42b4c4857ad9935b532e11c43a1e3ec82a451de`.

The first reset stopped at [boot history error 1722](#why-did-windows-ask-for-a-password). It never reached the switch test. On a fresh copy we required Windows Event Log to start before the app service, in the guest only. Both resets recorded events 41 and 6008, a zero stop code and no LSA event 320.

Both service checks passed. The provider saw the withdrawal signal and cancelled 15 ms after recording the second approval. The deadline had not expired. At 04:24:15.956 it reported successful removal of the marker and the lock request. The input helper reported release at 04:24:16.120. The switch trace followed the signal because the helper signalled before recording it. All six console polls in the pre-input capture showed no user. We saw no submission.

Windows accepted one manual sign-in at 04:25:21.605. The Run program started at 04:27:05.838 and the Startup program at 04:27:25.029. All 143 signed-in polls through 04:27:39.521 reported an unlocked session. We saw no lock or second sign-in.

### Control resets without the simulated switch

We tested the unmodified observer build (`switch109.img`, SHA-256 `673b1c7ba2c8e01e593619ddeffc977e60cb3dd4eba904923f55eebb0504e651`) on fresh copies of Windows 11 Home 26300.10251 with the usual service order.

- On the first reset, both service checks passed and fallback signed in automatically. Neither lock helper withdrew approval. The observer sampled an unlocked session at 05:06:38.188 and a locked session at 05:06:38.478 (290 ms apart), with Winlogon on both sides of each query. Both Run and Startup programs launched while locked. The verifier declined to record a checkpoint because the serial log printed the lock callback (`05:06:38.494`) before the sign-in callback (`05:06:38.480`).
- On the second reset, the boot history query returned [error 1722](#why-did-windows-ask-for-a-password) while Windows Event Log was starting. The app refused fallback and left Windows at manual sign-in.

The follow-up control with the [bounded Event Log retry](#what-if-windows-event-log-is-still-starting) passed the full crash recovery replay through manual unlock on the first try.

## What if Windows Event Log is still starting?

On an unexpected restart, `BenchWatch` can start before Windows Event Log finishes binding its remote procedure call (RPC) endpoint. Previously, the service queried the boot history once and refused the entire boot on the first [error 1722](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--1700-3999-).

The service now retries boot history checks in [Compatibility.cs](../src/managed/Compatibility.cs) for up to 15 seconds, polling every 250 ms, and the provider waits up to 17 seconds for service readiness in [LabView.c](../src/native/LabView.c). It retries only when an `EventLogException` reports Win32 error 1722 (RPC server unavailable) or 1753 (endpoint not registered). Any other error, a backwards clock or a signed-in user on the console stops retries immediately. If the retry window expires, the service sets an in-memory refusal flag in [Watch.cs](../src/managed/Watch.cs) and writes `used.once`. That refusal cannot be reversed later on the same boot, even if Windows Event Log starts shortly afterwards. A verified Fast Startup boot clears the flag for that new boot.

All [26 offline retry tests](../tests/BootRetryTests.cs) passed. They cover error classification, transient recovery, non-transient errors, occupied consoles before and after sleeping, timeout capping, oversleeping past the deadline and backwards clocks.

We tested two disposable observer builds on fresh Windows 11 Home 26300.10251 guests with the usual service startup order and no guest service dependencies.

| Build | Retry window | Result after unexpected reset |
| --- | --- | --- |
| `retry115.img` (`d7391b5943bdada7cfc0a26b864d418fa6dd0efe75a03654f8c2bf4a640c2817`) | 5 s | The retry budget expired with error 1722 as Event Log transitioned to `running`. The service refused fallback (`Trial offer=0`) and left Windows at manual sign-in with no input block. |
| `retry116.img` (`a9c5edbba7726dcb16f25c627a642937814ecf74f44056b29116187767210a17`) | 15 s | Both service approvals passed on the first reset. Fallback signed in automatically, both startup programs launched behind the lock and one manual password unlock returned to the same Explorer and startup processes. |

On `retry116.img`, the [crash recovery replay](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) passed with zero errors and zero recorded unlock lead (`unlock_lead_ms: {}`). Windows recorded a new full boot, events 41 and 6008, a zero stop code and no LSA event 320. Neither lock helper withdrew approval or needed a backup lock request.

**The strict lock check still failed.** The desktop observer sampled an unlocked session at 05:29:36.320 and a locked session at 05:29:36.618 (298 ms apart), with Winlogon on both sides of each query. The service sampled an unlocked session at 05:29:36.576 and a locked session at 05:29:36.610 (34 ms apart). At 05:30:04.314 the observer received a desktop switch notification and identified Default while Windows still reported a locked session. Retrying Event Log startup improves recovery reliability after a crash, but it cannot establish continuous locking after credential submission.

### Pre-existing Windows lock setting

On 2027-01-02 we tested `retry116.img` and `scope121.img` (SHA-256 `ce34275f8ae097ab3e09515e6d391d4913c3115d4378da0b08380afd13ae7f38`) on fresh Windows 11 Home 26300.10251 guests where `ForceAutoLockOnLogon` already existed as DWORD `0` before setup. After an unexpected reset, both service approvals passed, the provider detected the existing value (`Trial native_skip=0`) and cancelled without creating a session marker or submitting credentials (`Trial cancelled=1`). The input helper released input promptly (`Input released=1`).

In the `ownerreset` run on `scope121.img`, manual password sign-in succeeded at 10:01:49.229, both the Run program (10:02:22.039) and Startup program (10:02:29.984) launched unlocked, and `trial.ps1 ownerremove` passed (`QA PASS ownerremove`) with its `Snapshot` comparison matching `baseline.json`. That confirmed `ForceAutoLockOnLogon` remained DWORD `0` after cancellation, manual sign-in and uninstall.

### Changed Winlogon key timestamp before handoff

On 2027-01-02 we tested a disposable fault build (`stamp121.img`, SHA-256 `71f99c09531ef1670142b944695998e2f7869fffb0f961aaafeb12b33c1638fc`) on Windows 11 Home 26300.10251. After the provider wrote `ForceAutoLockOnLogon = 1` and created the session marker, the guest-only fault briefly wrote and removed a separate value under `Winlogon` (`Trial fault_stamp_touch=0`), advancing the key timestamp while leaving `ForceAutoLockOnLogon = 1` in place.

At 10:09:06.179 the provider detected the changed timestamp (`Trial handoff_unconfirmed=1`), deleted the session marker (`Trial cancel_error=0`), left `ForceAutoLockOnLogon` untouched rather than deleting an unowned write (`Trial native_changed=0`) and cancelled (`Trial cancelled=1`). The input helper released input and both lock helpers exited in the same millisecond (10:09:06.179).

On the subsequent manual sign-in at 10:09:53.437, with all three helpers stopped and the session marker absent, Windows itself consumed the preserved `ForceAutoLockOnLogon = 1` value: the service reported `Gauge WTS=5 state=1` at 10:09:53.437 followed 30 ms later by `Gauge WTS=7 state=0` at 10:09:53.467. One password unlock at 10:10:31.524 restored the desktop and both startup programs ran cleanly. This confirms that Windows' own `ForceAutoLockOnLogon` transition reports an unlocked `WTS=5` state even on a manual sign-in with no app helpers running.

## Standard suite on the v0.2.2 build

On 2027-01-02 we ran the 13-step [Standard suite](../tests/qemu/Suite.md#standard-and-full) on a clean non-observer v0.2.2 owner-trial image on Windows 11 Home 26300.10251. The guest image had SHA-256 `1730ca0321d1a142348e6851a297e096788a2b7b7c3e14a70307433a311c5044` and its embedded manager EXE had SHA-256 `1eebf07d7f86ea8118939079b45b80e9fb327d732feaf5d8f7f1d65cfdaef801`.

All 13 automated checks passed with zero errors (`owneralways`, `native`, `owneroff`, `reset`, `ownerpower`, `cold`, `ownerhybrid`, `hybrid`, `ownerchange`, `rejection`, `ownerrecover`, `pause125` and `unlock125`). The `pause125` step paused QEMU for 125.163 seconds on its second fresh child after an earlier freeze hit the abandonment case described below. Replay reported unlock leads of 112 ms on `native`, 346 ms on `reset`, 70 ms on `hybrid` and 598 ms on `pause125`.

**Strict replay still failed on all six automatic sign-in boots.** Even without the extra sign-in observer, the service recorded an unlocked session (`Gauge WTS=5 state=1`) on all four fallback boots (`off`, `reset`, `cold` and `hybrid`). On `native`, Windows signed in before the service started. On `pause125`, the input helper recorded a lock notification before the service sampled sign-in.

After adding the abandoned sign-in cleanup and session-marker deletion fallback below, we also ran the [Quick suite](../tests/qemu/Suite.md#quick) on a clean non-observer v0.2.2 image (`v022final.img`, SHA-256 `1602430524e9981332c4a58e5db3cb23f0650229636840d65ce8f832586bdc6a`, manager EXE SHA-256 `ab7be53042ee1b83084bff3530f9f1c16dd798fd5438e59b85df18bfb1bb567d`). All three automated checks passed on the first reset with zero errors and zero recorded unlock lead (`unlock_lead_ms: {}`). Strict replay failed because a helper lock notification preceded the service's sign-in reading.

On 2027-01-02 we also verified an in-place upgrade from the delivered [v0.2.1 EXE](Full21.md) (SHA-256 `5800d5e5e9b45e966b1229fdfabf77419b3c1acd8f11f1ee00b97f6428f2bc2f`) to the latest v0.2.2 build (SHA-256 `181723401408b0a7840b0f2933d47cd27b5519dd03a95c8d27925ca2c43a30df`) on Windows 11 Home 26300.10251 using `trial.ps1 ownerarsopause -UpgradeNotice`. **Update app** refreshed all five modules (`Watch.exe`, `Entry.exe`, `Helper.exe`, `LabView.dll` and `Notice.exe`) without retyping the password, updated `EntryHash` and preserved the saved password timestamp and account ARSO setting (`QA PASS desktop notice upgrade kept password timestamp and ARSO preference`). After a simulated major build change and prepared restart, Windows signed in via ARSO (`Gauge LSA320 record=494`), both Run and Startup launched behind the lock and survived one password unlock, and the desktop pause notice appeared on unlock.

On 2027-01-02 we also verified Safe Mode removal of a damaged installation on `v022final.img` (Windows 11 Home 26300.10251). After a one-boot trial signed in behind the lock and unlocked (`ownersafe`), the fixture stopped `BenchWatch`, deleted `Helper.exe` and `TestSid`, and configured one minimal Safe Mode boot without the test drive attached. In Safe Mode, the manager showed **Safe Mode allows removal only**, uninstalled without a password and turned off Windows restart sign-in for the enrolled account. On the following normal boot, `trial.ps1 ownerverify` confirmed `QA PASS normal boot after removal restored baseline with no retired files` (account ARSO opt-out set to 1, `Snapshot` matching `baseline.json` and zero pending retired files).

## What if Windows resets sign-in without reporting a result?

During two `pause125` attempts on the Standard image above, QEMU froze the guest 2 ms after the provider wrote its Windows lock request. After QEMU resumed 125.151 seconds later, Windows Logon UI reset the sign-in screen and called `SetUsageScenario` without calling `ReportResult`.

Previously, `SetUsageScenario` removed the unchanged `ForceAutoLockOnLogon` request (`Trial native_cleanup=0`) but did not release input or delete the volatile `Auto<session>` marker. On that boot, input stayed blocked for 26.4 seconds until the input helper timed out (`Input timeout=1`), both lock helpers stayed running for 88.4 seconds, and the stale session marker remained in the registry.

[LabView.c](../src/native/LabView.c) now handles an abandoned submission in `scenario()` via `abandonPendingSignIn()`. When `SetUsageScenario` resets `CPUS_LOGON` while `submissionPending` is still set, the provider signals the input helper to release keyboard and mouse input, removes any unchanged `ForceAutoLockOnLogon` request (`Trial native_cleanup=0`), deletes its volatile session marker (`Trial cancel_error=0`) and logs `Trial abandoned=1`. Other usage scenarios remove only an unchanged lock request. Clearing the marker assumes Windows stopped authenticating when it reset `CPUS_LOGON`. If authentication finished in the background anyway, backup locking would no longer run. [verify_boots.py](../scripts/verify_boots.py) and [tests/test_lab.py](../tests/test_lab.py) reject `Trial abandoned=1` on any expected automatic sign-in.

On 2027-01-02 we tested this change on Windows 11 Home 26300.10251 using observer image SHA-256 `367c38774a0fec9096ce750228b8f01787c67355df1ea0a7dd2a6c5f88afe8bc`.

| Test | Guest observation |
| --- | --- |
| Normal crash recovery control | Passed `suite crash` on the first unexpected reset with zero errors and zero unlock lead. Strict replay still failed on early unlocked readings from the desktop observer (09:02:46.413) and service (09:02:46.638) plus a later switch to `Default` while locked (09:03:17.219). |
| Abandoned sign-in after a 125-second freeze | At 09:13:24.907, `SetUsageScenario` logged `Trial cancel_error=0`, `Trial native_cleanup=0` and `Trial abandoned=1` (09:13:24.909). The input helper released input in the same millisecond (`09:13:24.907`, `Input cancelled=1`, `Input released=1`). Both lock helpers exited within 83 ms (09:13:24.937 and 09:13:24.990). One manual password sign-in succeeded at 09:13:49.032, both Run and Startup launched unlocked, and all 179 signed-in polls reported an unlocked session with zero lock notifications. |

This fix recovers manual access promptly if Windows abandons a submitted sign-in. It does not establish continuous locking on boots where Windows proceeds with automatic sign-in.

## What if the provider cannot delete the session marker after cancellation?

When another process holds an open handle to `Auto<session>` during deletion, Windows can return `ERROR_KEY_DELETED` (1018) on later opens. [Scope.h](../src/native/Scope.h), [Scope.cs](../src/managed/Scope.cs) and [LabView.c](../src/native/LabView.c) now treat error 1018 as an absent marker rather than an active automatic session.

If `RegDeleteKeyExW` fails to delete `Auto<session>` on cancellation, `cancelAttemptQuiet()` in [Scope.h](../src/native/Scope.h) now writes a `Cancelled = 1` DWORD inside the key (logged after registry cleanup via `recordMarkerCancel()` as `Trial cancel_fallback=<rc>`). Both [Scope.h](../src/native/Scope.h) and [Scope.cs](../src/managed/Scope.cs) treat `Cancelled = 1` as non-automatic so the helpers, logon script and service leave a subsequent manual sign-in unlocked. [ApprovalTests.c](../tests/ApprovalTests.c) also rejects error codes 1018 and 1223 (`ERROR_CANCELLED`) at handoff.

On 2027-01-02 we tested this on Windows 11 Home 26300.10251 across two disposable observer builds:

| Test | Guest observation |
| --- | --- |
| Failed marker deletion (`markerfail121.img`, SHA-256 `96f205036a86c0af8965795a5611cd6966cb73ce7a2e2423993aaa4247f4c199`) | A guest-only fault created volatile subkey `Auto1\Hold` (`Trial fault_hold_subkey=0`) before cancellation. `RegDeleteKeyExW` failed with `ERROR_ACCESS_DENIED` (`Trial cancel_error=5`). The fallback wrote `Cancelled = 1` (`Trial cancel_fallback=0`), removed `ForceAutoLockOnLogon` (`Trial native_cleanup=0`) and cancelled (`Trial cancelled=1`). Input returned (`Input cancelled=1`, `Input released=1`). Manual sign-in succeeded at 09:29:10.531, both Run and Startup launched unlocked, and all 184 subsequent polls stayed unlocked with zero lock notifications. |
| Clean crash control (`scope121.img`, SHA-256 `ce34275f8ae097ab3e09515e6d391d4913c3115d4378da0b08380afd13ae7f38`) | Passed `suite crash` on the first unexpected reset with zero errors and zero unlock lead. Strict replay still failed on early unlocked readings from the observer (09:36:51.626) and service (09:36:51.853) plus a later switch to `Default` while locked (09:37:21.962). |

## What if the credential provider exits before marking the session?

Previously, if the credential provider exited after writing `ForceAutoLockOnLogon` and before creating `Auto<session>`, the input helper waited its full 30-second pre-logon timeout before releasing keyboard and mouse input and calling `recoverAbandonedRequest()`, while both lock helpers lingered for up to 92 seconds.

[LabView.c](../src/native/LabView.c) now passes its process ID and creation timestamp to each helper on launch. In [Helper.c](../src/native/Helper.c), the input and lock helpers open the original provider process and verify its creation time before reporting ready. Before sign-in, if that provider process exits and `automaticSession()` confirms no active `Auto<session>` marker exists (`providerAbandonedBeforeSignIn()` in [LockProgress.h](../src/native/LockProgress.h)), the input helper immediately releases input (`Input provider_exited=1`, `Input cancelled=1`, `Input released=1`) and removes the orphaned lock request using the same process handle, while both lock helpers exit right away (`provider_exited=1`). Once `Auto<session>` exists or sign-in arrives, a normal `LogonUI` exit no longer cancels waiting. [verify_boots.py](../scripts/verify_boots.py), [ApprovalTests.c](../tests/ApprovalTests.c) and [tests/test_lab.py](../tests/test_lab.py) cover this decision.

On 2027-01-02 we tested this on Windows 11 Home 26300.10251 across two disposable observer builds:

| Test | Guest observation |
| --- | --- |
| Provider exit after lock request (`provexit126.img`, SHA-256 `c6bd65af9f75fe7b053a1d806ec66fe6d17340b3ebd6032d4fa896a41ffad08c`) | After an unexpected reset, a guest-only fault exited the provider at `11:57:18.655` right after `Trial native_requested=1` and before creating `Auto1`. Both lock helpers exited 460 ms later (`11:57:19.115`, `provider_exited=1`). The input helper released input 462 ms after the exit (`11:57:19.117`, `Input provider_exited=1`, `Input released=1`, `Input elapsed=610` ms instead of 30 seconds) and deleted `ForceAutoLockOnLogon` (`11:57:19.119`, `Input native_cleanup=0`) before the replacement `LogonUI` finished starting (`11:57:19.622`, `Trial offer=0`). Manual password sign-in succeeded at `11:57:37.142`, both Run and Startup launched unlocked, and all 270 signed-in polls reported an unlocked session with zero lock notifications. |
| Clean crash control (`prov126.img`, SHA-256 `a7f095a2217a8d42b7511807bbbf884166278c0e101954e4dd870fb301d22a4e`) | After an unexpected reset (`Boot event=41 record=802`, `LSA320 absent`), fallback signed in (`12:25:42.649`), all three helpers confirmed the lock with zero `provider_exited` triggers, both Run (`pid=6764`) and Startup (`pid=4536`) ran behind the lock and survived one password unlock (`12:28:21.734`) with the same Explorer (`pid=5012`). The automated checkpoint failed because the service printed its lock and sign-in callbacks in reverse order at `12:25:44.634`, and strict readings still showed unlocked samples (`12:25:44.327` observer on Winlogon, `12:25:44.595` service) followed by locked at `12:25:44.636` (309 ms apart) plus a later switch to `Default` while locked (`12:26:05.897`). |
| Clean non-observer Quick suite (`v022provq.img`, SHA-256 `417ed8328ea072876cf31f6f0fa876c472013e773f148538471697e4609d1dd9`, manager EXE SHA-256 `7b314e312c0af04f41278c12ce51f85a78b1b47ed6f39b6f267d502092b340cf`) | Passed all three automated steps of `suite quick` (`ownerreset`, `reset-trial`, `unlock-trial`) on the first unexpected reset with zero errors (`unlock_lead_ms: {"reset-trial": 197}`). Strict replay failed because a helper lock notification preceded the service's sign-in reading. |
| Clean non-observer Quick suite after council fixes (`v022r3q.img`, SHA-256 `e0e65519d8f1089a32e6c6ab286b7eadd164b96e58dc96cde933a228d55bdac2`, manager EXE SHA-256 `ac60a9f4b8c362853cb6d892762de52844618a9f418424c95dd3e7096069325b`) | Passed all three automated steps of `suite quick` (`ownerreset`, `reset-trial`, `unlock-trial`) on the first unexpected reset with zero errors (`unlock_lead_ms: {"reset-trial": 562}`). Strict replay failed as expected. |
| Clean non-observer Quick suite after Round 4 fixes (`v022r4q.img`, SHA-256 `5a71965ab531db2bf306abef6e84daa6610e102362409c38b8b616430d57cfae`, delivered manager EXE SHA-256 `e34fe3e6e838f4776c4588a6f03511b658ed66f0c7cff03e72f682925910000d`) | Passed all three automated steps of `suite quick` (`ownerreset`, `reset-trial`, `unlock-trial`) on the first unexpected reset with zero errors and zero recorded unlock lead (`unlock_lead_ms: {}`). Strict replay failed as expected. |

## What if a lock helper blocks during an actual write?

On 2027-01-02 we tested a disposable fault build (`slowwrite122.img`, SHA-256 `bbc952af6cf0934247b471468d562d43e773abc1f661e4d823df2748c57ff1a2`) on Windows 11 Home 26300.10251. After the provider saved its Windows lock request (`10:21:32.756`), the first lock helper left its loop, set `LOCK_STOPPING_EVENT` and entered a synchronous `WriteFile` on a full 64-byte anonymous pipe (`10:21:32.760 First write_begin=1`) whose reader waited six seconds before draining it.

At `10:21:32.915` the provider detected the stop signal (`Trial lock_helper_unavailable=0`), removed its unchanged lock request (`Trial native_cleanup=0`) and cancelled (`Trial cancelled=1`). The input helper released input 4 ms later (`10:21:32.919`, `Input cancelled=1`, `Input released=1`), **5.86 seconds before** the blocked `WriteFile` completed (`10:21:38.779 First write_end=4096`). One manual password sign-in succeeded at `10:22:04.775`, both Run and Startup launched unlocked, and all 184 signed-in polls reported an unlocked session with zero lock notifications.

## Active console input during fallback sign-in

On 2027-01-02 we ran an unexpected reset on `scope121.img` (Windows 11 Home 26300.10251) and sent `Ctrl + Alt + Del`, `Win + R`, `Ctrl + Shift + Esc`, a mouse click and `F6` from QEMU as soon as the host observed the fallback handoff in the serial log. The host captured 252 display samples with zero missing frames.

Both observers still recorded the usual early unlocked state (`10:29:46.412` observer, `10:29:46.495` service) followed by locked readings (`10:29:46.529` service, `10:29:46.559` observer). The host input burst reached QEMU after the locked reading, so this run does not test key delivery during the 147 ms interval between `10:29:46.412` and `10:29:46.559`. Reviewed frames showed the locked password prompt immediately after the input burst, the lock screen wallpaper without taskbar or desktop icons after the switch to `Default` at `10:30:20.911`, and a clean user desktop only after manual unlock at `10:32:42`. Neither the Run dialog nor Task Manager opened (`run=False`), and both startup programs ran behind the lock (`state=0`).

We repeated the reset on `prov126.img` and triggered a continuous burst (`Ctrl + Alt + Del`, followed by four alternating `Win + R` and `Ctrl + Shift + Esc` pairs spaced about 340 ms apart) as soon as `Gauge automatic sid=1` appeared (`13:06:34.744` guest clock, `13:06:37.238` host clock). Because `Ctrl + Alt + Del` arrived while `Input` (`pid=3696`) held `BlockInput(TRUE)` and before `Observe state=1` (`13:06:35.335`), Windows cancelled `BlockInput` independently. When `Input` later called `BlockInput(FALSE)`, it returned `FALSE` and exited via `ExitProcess(12)` without flushing its trace, confirming that `Ctrl + Alt + Del` ended the input block during sign-in.

Even with `BlockInput` cancelled and `Win + R` and `Ctrl + Shift + Esc` delivered directly across the 141 ms unlocked-to-locked interval (`13:06:35.335` to `13:06:35.476`, both on `Winlogon`), Windows kept `Winlogon` in control (`Observe desktop=0` until `13:07:04.056` while locked). Neither Run nor Task Manager opened (`run=False`), and both Run (`pid=2456`) and Startup (`pid=4156`) ran behind the lock and survived one password unlock (`13:09:23`) with the same Explorer (`pid=4752`). All 246 host display samples had zero missing frames and showed only the lock screen and password prompt until manual unlock, though QEMU paused screen sampling for 3.22 seconds during the synchronous key burst. This confirms empirically that `Ctrl + Alt + Del` breaks `BlockInput(TRUE)` during sign-in and cannot provide a v0.3.0 guarantee, even though the observed shortcuts did not reach the desktop on this boot.

## What if the session changes after the second approval?

Either lock helper can now withdraw readiness as soon as it handles a [Windows session change](https://learn.microsoft.com/en-us/windows/win32/termserv/wm-wtssession-change) for its own session. The helper signals the [manual-reset event](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-setevent) before logging the notification. Neither helper resets it. The monitoring service also binds an attempt-specific `WatchRevoke` manual-reset event on the second approval and signals it immediately on any session change, account lock-policy conflict or loop error (`Trial watch_revoked=1`). If the provider sees either signal at its last check, it cancels. Once Windows takes over, the helpers continue to handle sign-in and request a lock as before.

We tested a [simulated console connection](../tests/qemu/Suite.md) on Windows 11 Home 26300.10251. In this disposable image only, the first helper called its own notification handler after seeing the session marker. The provider waited up to 700 ms for the signal before its final check. We did not switch physical consoles. The image had SHA-256 `752d91a859e30eb74d2d941cbc50159fd0809411d40579d2d2d776f4c7f4c5a7`.

| Guest time | Observation |
| --- | --- |
| 22:19:35.034 and 22:19:35.974 | The provider recorded both service approvals. |
| 22:19:35.976 | The provider requested the Windows lock. |
| 22:19:35.989 | The first helper recorded the simulated connection. The provider reported successful marker removal in the same millisecond. |
| 22:19:35.993 | The provider removed the lock request and cancelled at the final check. It reported no submission or expiry. |
| 22:19:35.997 | The input helper reported releasing input. Both lock helpers finished logging afterwards. |
| 22:20:53.847 | Windows reported one sign-in after manual password entry. All eight console readings saved before manual input showed no user. |

Explorer started and all 60 signed-in readings over 67 seconds showed an unlocked session. We saw no second lock. This test covers a notification the helper processed in time. Windows can still deliver it after the provider's final check.

### Did the updated helpers still allow automatic sign-in?

**Yes, on one of nine resets across two disposable guests.** The Run and Startup programs started behind the lock and survived one unlock. The early observer still saw an unlocked session.

We removed the simulation and the extra wait. The diagnostic image had SHA-256 `4905351ccb509f3aced65e55dac86c4aba5ca5ff17028b490e032d2cea83640c`. Two copies hit host memory limits before installation. Neither tested sign-in.

On the next copy, all seven resets stopped before the new helper check. The provider reported no password submission. We signed in manually after resets 2, 3, 4 and 6. All four attempts worked.

| Reset | Where automatic sign-in stopped |
| --- | --- |
| 1, 2 and 6 | The boot history query returned error 1722 while Windows Event Log was starting. The host monitor paused the guest for about 31 seconds during reset 2 because of memory pressure. |
| 3, 4, 5 and 7 | The first service check failed. On reset 7, Windows Recovery first reported insufficient memory for a RAM disk (`0xc0000017`). We selected **Retry** before Windows started. |

The provider records `service_timeout` for several failures, including a refusal. On reset 5, only 212 ms separated the attempt marker and the failed check. The log does not establish that the 3.5-second wait expired.

On a fresh copy, the first reset again stopped at error 1722. Windows reported Event Log running when we checked after the error. We reset again from the sign-in screen without entering a password. Windows recorded events 41 and 6008 with new timestamps. The observer found no LSA event 320. We checked this second reset separately because the first reset did not complete automatic sign-in.

| Guest time on the second reset | Observation |
| --- | --- |
| 23:03:50.564 and 23:03:57.711 | The service approved both checks. |
| 23:03:57.718 | The provider submitted the password. Windows reported success at 23:03:58.381. |
| 23:03:59.718 | The early observer sampled an unlocked session. The input desktop read `Winlogon` immediately before and after the query. |
| 23:03:59.821 to 23:03:59.859 | A separate service poll also reported the signed-in account unlocked on the active console. |
| 23:03:59.877 | The early observer sampled a locked session. The 159 ms between its readings does not measure desktop exposure. |
| 23:03:59.883 | Both lock helpers recorded sign-in after the provider's final check. |
| 23:04:00.085 | The input helper reported a lock and released input. |
| 23:04:00.133 | Both the sign-in and lock callbacks sampled a locked session. The service poll had caught the earlier unlocked state. |
| 23:04:32.201 to 23:04:59.344 | The observer recorded a change to the `Default` input desktop and then back to `Winlogon`. Eight periodic reports identified `Default` with a last known locked state. Four service polls reported a locked session during this interval. |
| 23:06:15.811 and 23:07:16.204 | The Run and Startup programs each reported a locked session. The Startup program could neither read nor write the password store. |
| 23:08:02.859 and 23:08:02.902 | After manual input, the service polled an unlocked session and then logged the unlock notification. The timing check was inconclusive. |

The host monitor briefly paused the guest for memory pressure after both programs had started and before manual input. We matched both programs and Explorer by session, process ID and start time across unlock. The startup and recovery checks passed on this boot. The continuous-lock check failed. This was a diagnostic comparison, not a pass of the full suite.

The [strict replay](../tests/qemu/Suite.md#check-the-first-sign-in-readings) originally stopped at the first unlocked reading. Replaying the same capture now reports the service reading and the later desktop change too. These are separate observations. We did not record continuous video or measure where input went during the change to `Default`.

## What did the screen show?

Between the second reset above and the manual unlock attempt, QEMU took 243 screen samples and saved 65 distinct frames. We inspected selected frames around the changes in the guest log.

| Host capture times | What the samples showed |
| --- | --- |
| 23:03:51.216 to 23:04:01.010 | 28 samples of the same lock screen with the clock. The next frame showed the account and a spinner. |
| 23:04:09.799 to 23:04:33.975 | 66 samples of the lock screen with the clock. |
| 23:04:36.600 to 23:05:07.462 | 12 samples of the wallpaper without the clock. The next frame showed the password prompt. |

These are host capture times. The guest recorded the session state and input desktop on its own clock. We cannot match a frame to the 159 ms between readings or rule out a change between samples. A report of `Default` alone does not tell us what was visible.

### Did input reach a program?

We checked the [earlier QEMU window tests](Protection21.md) separately. The test window recorded its own clicks and F6 presses. The service added a second timestamp when it forwarded each report. We used the window's timestamp to check when it handled the input.

* **Both backup locks stopped.** The window recorded a click at 00:10:28.104 and F6 at 00:10:29.025. Windows had recorded no unlock. The new check flagged both inputs.
* **The backup lock ran late.** Windows reported unlock at 00:13:07.354. The same window recorded a click at 00:13:17.630 and F6 at 00:13:18.257. It had recorded neither before unlock. The replay still flagged an earlier unlocked reading and a change to the `Default` input desktop.

Those logs predate the current checkpoints. For this comparison we split the reports at Windows' unlock notification, or used the whole boot when there was no unlock. These are separate diagnostic runs. They cannot tell us where input went during the reset shown above.

We also replayed six saved Crash captures without a test window. Five passed the ordinary checks. One had inconclusive unlock timing. All six failed the strict startup checks. Asking the [replay to require the window](../tests/qemu/Suite.md#optional-input-window) preserved those findings and flagged missing window reports in each capture.

Four attempts to run a fresh window test ended during setup. The host monitor requested shutdown for memory pressure and all four guests exited cleanly. None reached the test reset.

### Did the window see the first unlocked reading?

**No.** On the next attempt, the window opened about 20 seconds after Windows reported a lock. We ran Windows 11 Home 26300.10251 alone in QEMU and reset it once after setup. We added a window to the lab copy of the sign-in script and forwarded its reports through the test service. The provider, lock helpers and installed monitoring service used the same code as [the v0.2.2 comparison](https://github.com/ProtagNeptune/Always-Locked-Autologin/tree/207d0766040d6ecf46c2e1941fc14b6be80e6ace). The extra process can affect timing.

| Guest time | Observation |
| --- | --- |
| 23:46:45.933 to 23:46:46.274 | The early observer sampled an unlocked session and then a locked one. The service also reported unlocked at sign-in and locked 215 ms later. |
| 23:47:05.975 | The window opened in the locked session. It was in the background. |
| 23:47:17.893 and 23:47:17.895 | The window and the observer both identified the input desktop as `Default`. The window still reported a locked session. |
| 23:48:28.184 and 23:49:28.135 | The Run and Startup programs started behind the lock. |
| 23:50:18.590 | Windows reported a manual unlock. Both programs and Explorer survived. |
| 23:50:31.657 and 23:50:32.857 | The same window recorded a click and then F6. |

Before manual unlock, QEMU sent one click and one F6 press. Windows showed the password prompt. The background window recorded neither input. It did not have keyboard focus, so this tells us little about where F6 went. After unlock, the window had focus and received both inputs. We cannot place the first click relative to the switch back to `Winlogon` using the host and guest clocks.

The monitor paused the guest for about three seconds when host readings went stale. That pause came after the first switch to `Default` and before the input test. It did not interrupt the first pair of session readings. The 341 ms between those readings does not measure how long the desktop was visible or usable.

The ordinary Crash replay passed. The [strict replay with the window required](../tests/qemu/Suite.md#optional-input-window) failed. It flagged the unlocked readings and the later input desktop change. Verifying the window after unlock cannot cover the time before it opened.

## When does input return after cancellation?

If the provider cancels after creating the session marker, it signals the input helper before trying to remove that marker or the Windows lock request. It also signals the helper before cleanup when Windows rejects the password. The provider still waits for cleanup before returning to Windows.

The [thread that blocked input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) must release it. That thread now keeps its input and session reports in memory until it calls Windows to restore input. If the call fails, the thread exits without waiting to write a log. The missing release report leaves the result unverified.

Other operations can still delay cancellation, including an earlier registry write or an unresponsive helper. Restoring input does not guarantee that the password prompt is ready. It also tells us nothing about continuous protection on a successful sign-in.

### QEMU cancellation with delayed cleanup

On 2027-01-02 we tested a disposable Windows 11 Home 26300.10251 guest. Two earlier attempts ended during setup when the host ran short of memory. We ran the timing check alone. The monitor recorded no pause during the test.

After an unexpected reset, both service checks passed. The lab copy forced a refusal at the final check after the provider created the session marker. It delayed cleanup by six seconds and delayed the input helper's log by 1.2 seconds after release. These delays are absent from the app. The diagnostic image had SHA-256 `13d561a347ee6e46072d8506aec45b3a092c2826875c40cd1d4db0ce0a0adb91`.

| Guest time | Observation |
| --- | --- |
| 00:14:13.339 | The provider recorded the refusal and the start of the cleanup delay. |
| 00:14:13.341 | The helper reported a successful input release, 2 ms after the refusal. |
| 00:14:14.601 | The helper finished writing the buffered event and recorded the cancellation. |
| 00:14:19.370 to 00:14:19.375 | Cleanup resumed. The provider removed the session marker and lock request and cancelled without submitting credentials. |
| 00:15:21.311 | Windows reported one manual sign-in after we selected the password option. |
| 00:16:05.821 | Explorer was running in the same unlocked session. We saw no second lock during the 44 seconds after sign-in. |

This test checked the order of operations. It did not time the first usable keystroke or simulate a registry call that never returns. Both deletions succeeded. We did not test a failed deletion, a Windows password rejection during automatic sign-in or a successful automatic sign-in with this build.

## What these tests cannot show

These diagnostic builds do not verify the release EXE or establish a failure rate. The tests did not measure desktop visibility or input delivery during the unlocked readings. They do not establish continuous locking. We did not test Windows Hello, a Microsoft account or a physical PC.
