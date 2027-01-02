# What would establish continuous locking in v0.3.0?

**The current design does not establish continuous locking.** The goal covers the local console from the start of automatic sign-in until the user authenticates to unlock Windows. The desktop must stay hidden. Keyboard, mouse and touch input must be at least as restricted as after Windows + L on the same Windows build. Normal interaction with the Windows sign-in screen must remain available.

## What protects the session?

| Mechanism | What the evidence supports |
| --- | --- |
| [Windows Automatic Restart Sign-On](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-) | Windows prepares sign-in for eligible restarts and shutdowns. In the [countdown tests](RestartStudy.md#can-a-restart-countdown-prepare-arso-for-a-crash), neither abrupt reset resulted in automatic sign-in. |
| [Credential provider](https://learn.microsoft.com/en-us/windows/win32/secauthn/credential-providers-in-windows) | The provider submits credentials. Windows enforces authentication. A report that the helpers are running cannot establish what Windows will display after sign-in. |
| [Experimental lock request](WindowsLock.md#what-can-go-wrong) | The app asks Windows to lock at sign-in. We have no documented assurance that Windows will honour the request on every supported boot. |
| [LockWorkStation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) and [BlockInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) | A lock request is asynchronous. Windows can restore input when the blocking thread exits. Neither action establishes a lock before sign-in. |

### Could Windows restore an already locked session on every boot?

[Hibernate Once/Resume Many](https://learn.microsoft.com/en-us/windows/configuration/unified-write-filter/hibernate-once-resume-many-horm) starts from a saved hibernation image. It would restore an older snapshot instead of starting the current account's apps after a crash. It also requires [Unified Write Filter](https://learn.microsoft.com/en-us/windows/configuration/unified-write-filter/), which Windows Home lacks. Microsoft excludes Windows 11 version 24H2 and later when virtualization-based security is enabled. We ruled this out from the documentation and did not change the guest's security settings.

## Who controls the screen during sign-in?

Windows controls the switch from the sign-in desktop to the user's desktop. Microsoft [describes two triggers](https://learn.microsoft.com/en-us/windows/win32/winstation/desktops) for that switch. The shell can signal that it is ready, or 30 seconds can elapse. [Delaying Explorer](Recovery22.md) cannot keep the sign-in desktop active indefinitely. A scheduled task can also start before Explorer.

The [Windows restart policy](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-windowslogon) covers eligible planned boots. Its **Always Enabled** option concerns BitLocker requirements. It does not document a way to prepare a sign-in after an unexpected loss of power.

The [machine inactivity limit](https://learn.microsoft.com/en-us/windows/security/threat-protection/security-policy-settings/interactive-logon-machine-inactivity-limit) cannot protect the start of sign-in. Windows measures inactivity in an existing session. A positive timeout leaves time before the lock, and zero disables the policy.

### Would a separate desktop keep startup apps hidden?

Windows can [assign a thread to a desktop](https://learn.microsoft.com/en-us/windows/win32/winstation/thread-connection-to-a-desktop). That choice affects where the thread creates its windows. A task launched independently can still use the default desktop. Moving the shell to a separate desktop would leave that task outside the app's control.

[SwitchDesktop](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-switchdesktop) changes which desktop is visible and receives input. It offers no way to reserve that desktop until an authenticated unlock. Microsoft also documents that a process associated with a secure desktop, including a custom UserInit process, cannot use this call to switch desktops. A blank desktop would give us no assurance that Windows will keep the user's desktop hidden if the app stops.

### Can the provider wait for a lock before letting Windows proceed?

The provider can [return credentials or decline to submit them](https://learn.microsoft.com/en-us/windows/win32/api/credentialprovider/ne-credentialprovider-credential_provider_get_serialization_response). That interface has no option to make submission conditional on Windows keeping the desktop locked. A lock flag on the vacant console describes the session before authentication. It cannot confirm what happens when Windows signs the user in.

By the time [ReportResult](https://learn.microsoft.com/en-us/windows/win32/api/credentialprovider/nf-credentialprovider-icredentialprovidercredential-reportresult) runs, Windows has an authentication result. Windows [ignores the return value of session change messages](https://learn.microsoft.com/en-us/windows/win32/termserv/wm-wtssession-change). Neither interface lets a helper veto a desktop switch. The older [GINA shell activation callback](https://learn.microsoft.com/en-us/windows/win32/api/winwlx/nf-winwlx-wlxactivateusershell) is unavailable on Windows 11.

The missing step is a Windows commitment **before submission** that the new session will stay protected even if the provider, helpers and service all exit. If Windows cannot make that commitment, the design must decline submission. Declining on every unexpected restart would still leave crash recovery unsolved.

[Unattended Power Automate flows](https://learn.microsoft.com/en-us/power-automate/desktop-flows/run-unattended-desktop-flows) keep the local screen locked while they run in a Remote Desktop session. They do not start the console session. [Windows Home](https://learn.microsoft.com/en-us/power-automate/desktop-flows/requirements) also lacks the unattended cloud runtime. This cannot provide the requested local session after a crash.

### Could the session start away from the physical console?

One proposal is to start the usual apps in a separate session for the same account. Windows would keep the physical screen at sign-in. After one local authentication, Windows would need to attach that same session with its apps still running. **We have not verified this design.**

[Windows Home cannot host Remote Desktop](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/clients/remote-desktop-allow-access). On editions that can, we still need evidence that local sign-in returns to the original session. Microsoft [describes reconnection](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/nf-wtsapi32-wtsdisconnectsession) on the same Remote Desktop Session Host server. That description does not guarantee a transfer to the physical console on Windows 11.

The same documentation covers disconnecting a user who has already signed in. It gives no assurance that a vacant sign-in session can survive disconnection and complete sign-in. Our [earlier tests](Recovery22.md) disconnected the user after sign-in. They did not test this proposal.

The [new observer test](Recovery22.md#was-the-unlocked-session-attached-to-the-console) recorded [which session owned the physical console](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-wtsgetactiveconsolesessionid) before and after each lock query. On the existing fallback path, the unlocked reading came from the attached session. The first service callback missed it. The session was already reporting a lock by then.

This rules out treating the early unlocked reading as a sample from a different session on that boot. It leaves the separate-session proposal untested. A future test would need to show that the console remained protected while the other session started, including if every helper stopped. Treat a missing console ID during a switch as inconclusive. Check that the same Explorer and startup processes survive authentication.

### Can Windows isolate the apps until unlock?

The user must get back the same Windows account, session and running programs. These alternatives change what starts or who can interact with it.

| Windows feature | What happens at the console |
| --- | --- |
| [Assigned Access](https://learn.microsoft.com/en-us/windows/configuration/assigned-access/) | A single-app kiosk runs an interactive app above the lock screen. The multi-app option exposes a restricted desktop. Windows Home supports neither mode. |
| [Custom Logon](https://learn.microsoft.com/en-us/windows/configuration/custom-logon/) | It can hide the Welcome screen. It leaves Winlogon's credential handling unchanged and makes no commitment to keep the desktop locked. |
| [Agent workspace](https://support.microsoft.com/en-gb/windows/ai/ai-features/experimental-agentic-features) | The preview runs apps in a separate session under a separate account. Unlocking the user's account does not return to that session. |

## What if Windows policy prevents locking?

Microsoft documents [Remove Lock Computer](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-admx-ctrlaltdel#disablelockcomputer) as a restriction on the user. The development manager reads `DisableLockWorkstation` in the signed-in account's loaded registry hive. It accepts an absent restriction or a zero DWORD. A missing hive, a failed read, an unexpected type or size, or a nonzero value stops setup. The app never changes this policy.

The manager checks when it displays the controls, before verifying the password, after checking the account again and just before activation. A refusal before installation leaves the existing settings intact. A failure during installation uses the normal rollback procedure. **If sign-in is already enabled, choose Disable before restarting.** Uninstall remains available.

### What if the policy changes after setup?

The development service checks the policy while it recognises the configured user at the console. It also checks before each of the two fallback approvals. It reads the account's [loaded settings](https://learn.microsoft.com/en-us/windows/win32/sysinfo/registry-hives) under `HKEY_USERS`. It never loads an offline profile.

If the service detects a restriction, malformed data or a read error, it refuses further approvals. It moves the app's `armed` file to `paused` so the next boot also skips fallback. If the move fails, the running service remembers the refusal and retries. A crash before it saves the pause could lose that decision. The service keeps monitoring any automatic sign-in already in progress.

The pause leaves the Windows restart sign-in preference unchanged. Windows can still handle a prepared restart. After correcting the policy, open the manager and enter the account password to enable fallback again.

**The service can miss a change.** Windows normally has no account profile loaded before sign-in. In that case the service has no new policy reading. The account can also sign out or the computer can crash between checks. An absent restriction cannot establish that Windows will keep the desktop locked during sign-in.

### QEMU results

On 2027-01-01 we ran [the account policy test](../tests/qemu/README.md#account-lock-policy) on Windows 11 Home 26300.10251. The fixture changed the registry type while the manager was open. It used the string `0` in place of a DWORD.

The earlier image checked the policy during setup. Its SHA-256 was `95de67e93b8c3faa5b48e58a23c2ee5234f923eebc4b3b0ddc2ffe3568bd469e`. The manager refused to save changes, but the existing installation stayed active.

We repeated the test with the service check. The new image had SHA-256 `0361c845c9323b26c822ac84b6943c9be188bb31df683d5cf7fdef1fa3eb092e`.

| Action | Result |
| --- | --- |
| Test on next boot | The manager reported the policy problem. The original settings remained intact. |
| Remove the test value and enable every boot | The manager rejected a wrong password, then accepted the correct disposable password. |
| Reintroduce the invalid value and wait without clicking | The service paused fallback before the fixture pressed **Save changes**. The saved file remained in place and Windows restart sign-in stayed on. |
| Save without a password and remove the invalid value | The manager refused the change. Fallback was still paused 1.8 seconds after the fixture removed the value. |
| Disable, cancel removal, then uninstall | Disable removed the saved password and turned off restart sign-in. Cancelling preserved the installation. Uninstall restored the settings checked by the fixture. |

All [27 offline checks](../tests/LockPolicyTests.cs) passed, including an explicit restriction, failed reads and a profile unloading after a refusal. The guest test covered the invalid type and the absent value. We did not enable the restriction, restart the paused guest or attempt automatic sign-in in this test.

### Did the policy pause survive an unexpected reset?

Yes, in one [separate Windows 11 Home test](../tests/qemu/README.md#unexpected-reset-after-a-policy-pause) on build 26300.10251. The diagnostic image had SHA-256 `82a4636379455df17ac5a87229296be8c46f8f07a50b8453ee1db0a369782529`.

We enabled sign-in on every boot. The service paused fallback after detecting the invalid policy value. We removed that value before resetting QEMU. This let us check whether the saved pause survived after the original reason had gone.

| Guest time | Observation |
| --- | --- |
| 14:48:33 | The test confirmed the policy value was absent and fallback remained paused. |
| 14:49:37 to 14:51:10 | The observer recorded 11 readings with nobody signed in. It found the pause marker and no activation marker. |
| 14:50:05 | Windows events 27, 41 and 6008 identified a new full boot after an unexpected shutdown. No LSA 320 event indicated a prepared restart. |
| 14:51:18 | Windows recorded one sign-in after manual password entry. The desktop notice asked us to check the Windows lock settings. |
| 14:52:05 and 14:52:16 | The Run and Startup programs started in that session. Neither appeared in the log saved before manual entry. |
| 14:53:31 to 14:53:38 | The manager showed the pause. The policy value was absent. Disable removed the saved password, and uninstall restored the settings the fixture checked. |

This run tested manual recovery after the service saved a pause. It did not test a crash during the save or establish a continuous lock during automatic sign-in.

## Can a locked reading in the sign-in callback establish protection?

No. In a [Windows 11 Home reset test](Recovery22.md#when-did-the-service-start-checking-the-session), the service began handling sign-in first. It started handling a lock 10 ms later. The sign-in callback only began its state query 233 ms after the lock callback started. Both reported a locked session. An independent observer had already read an unlocked session.

In the [solo reset comparison](Recovery22.md#did-the-unlocked-reading-recur-with-only-one-vm-running), the service itself caught the unlocked state. The independent observer recorded it 86 ms before the service began handling sign-in. Both startup programs survived the authenticated unlock. Making a helper faster once Windows calls it cannot protect the time before the call.

The [strict replay](../tests/qemu/Suite.md#check-the-first-sign-in-readings) now flags that overlap even if the lock report arrives later. Moving the state query earlier could improve the measurement. It would still leave Windows free to change the session after the query. A guarantee requires Windows to keep the console protected across that transition, including when the service stops.

### Can helpers mistake a lock on the empty console for a lock on the user's session?

The [updated helpers](Recovery22.md#what-if-windows-reports-a-lock-before-sign-in) require both notifications and a fresh reading of the active session before they accept a lock. An early lock on its own no longer qualifies. In a simulated early lock followed by cancellation, Windows accepted one manual sign-in and the helpers did not lock it again.

On both ordinary resets the observer saw the attached session unlocked before the helpers received sign-in. Both startup programs survived unlock. The service reports overlapped on both boots, so neither run earned a passing recovery checkpoint. Improving how the helpers confirm a lock still leaves the earlier transition under Windows control.

### Did input release explain the unlocked readings?

**The helper reported releasing input later on both boots.** We compared the [two saved pre-input captures](Recovery22.md#repeat-on-a-fresh-copy-of-the-same-image) from the diagnostic build. These are guest clock times. We checked the observer findings separately because the failed recovery checks produced no checkpoints.

| Observation | First reset | Repeat |
| --- | --- | --- |
| Input helper reported blocking input | 01:59:01.102 | 02:21:58.033 |
| Provider submitted sign-in | 01:59:01.224 | 02:21:58.246 |
| Observer read unlocked | 01:59:02.317 | 02:21:59.608 |
| Observer read locked | 01:59:02.416 | 02:21:59.713 |
| Input helper began releasing input | 01:59:02.420 | 02:21:59.761 |
| Observer first identified the Default input desktop | 01:59:24.125 | 02:22:33.145 |

The observer identified Winlogon on both sides of each unlocked and locked query. The helper began releasing input 4 ms and 48 ms after the respective locked readings. Those times show when the helper acted. They cannot establish whether Windows restored input independently.

Strict analysis flagged both the early unlocked readings and the later Default desktop readings. The nearest service polls before and after each Default reading still reported a locked session attached to the console. Neither the session flag nor the desktop name tells us which pixels appeared on screen or whether an app received input. The [test window in an earlier run](Recovery22.md#did-the-window-see-the-first-unlocked-reading) opened too late to settle that question.

## What cancels fallback before sign-in?

The service compares the separate account lookup with the name in the session record that supplies the lock flag. [A simulated disagreement](Recovery22.md#what-if-windows-reports-a-user-in-the-lock-record) stopped the second approval before submission. The control recovered the startup programs after a reset, but the observer and service both recorded an unlocked session. Checking the account again can detect a change that has already happened. Windows can still change the session after the last check.

The provider now reopens the session marker before it submits the password. In [two reset tests](Recovery22.md#what-if-the-session-marker-disappears), deleting the marker caused cancellation and allowed manual sign-in. Leaving it in place allowed automatic recovery. In that second test the observer sampled an unlocked session and then a locked one 243 ms later. The check can prevent an attempt when the marker is missing. It cannot keep the session locked after Windows accepts the password.

The development version checks that its session is [attached to the physical console](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-wtsgetactiveconsolesessionid) and that [the input desktop](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-openinputdesktop) is Winlogon. Checking just the desktop name is insufficient. A disconnected session can report the desktop it would use on reconnect.

Windows can [ask for sign-in credentials during unlock](https://learn.microsoft.com/en-us/windows/win32/api/credentialprovider/ne-credentialprovider-credential_provider_usage_scenario). The provider therefore asks the service twice whether the console session is vacant. It asks once before reading the saved password and again after starting the helpers. Before each approval the service [queries Windows for the session user](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/nf-wtsapi32-wtsquerysessioninformationw) again. Only an empty, terminated string counts as vacant. A failed query, missing data or a malformed response cannot authorise sign-in.

The service also checks the [connection state](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ne-wtsapi32-wts_connectstate_class) and [lock flag](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-wtsinfoex_level1_w) on both requests. It requires `WTSConnected` and `WTS_SESSIONSTATE_LOCK` for the same session. `WTSActive` means a user has signed in, even if the separate name query returned an empty string. The service refuses an unknown state, an incomplete reply or a different session number.

The two checks now share one attempt ID. The service remembers the first approval in memory and accepts the matching second request only once, for the same session. A service restart loses the first approval. Fast Startup clears it when the service grants a new attempt. The provider and service reject replies and requests from older versions that checked each reading independently.

Any session change notification the service processes during the checks invalidates the pair. Even a notification for another session can require manual sign-in. While the first approval is pending, the service also checks the session on each poll. It cancels if the console changes, someone signs in, the session disconnects or unlocks, or Windows cannot confirm the state. A later safe reading cannot restore a cancelled approval.

The first approval expires after 15 seconds on the service's stopwatch. This limits how long the service keeps polling if the provider stops. The service checks the deadline again when it answers the second request. A slow sign-in can therefore require manual entry. If the second check fails, the provider signals the input helper to release input and discards the prepared credentials.

The provider starts a separate 1.8-second timer when it sends the second request. Waiting for the reply and preparing the sign-in share that time. In the [delayed QEMU test](Recovery22.md#when-does-the-second-approval-expire), a 2.3-second pause after the lock request caused the provider to cancel. Manual sign-in still worked. In the normal run the provider logged submission 4 ms after logging approval. That run passed recovery and failed the strict lock check. The timer cannot interrupt an operation or prevent a pause after the last check.

After the second approval, either lock helper can still withdraw readiness if it receives a session change before the provider's final check. In a [QEMU test with a simulated connection](Recovery22.md#what-if-the-session-changes-after-the-second-approval), the provider cancelled and returned control to the user. Both helpers were still running when it cancelled.

In the [comparison without the simulation](Recovery22.md#did-the-updated-helpers-still-allow-automatic-sign-in), eight of nine resets stopped before that check. On the remaining reset, the early observer sampled an unlocked session 165 ms before either helper recorded sign-in. A service poll also reported an unlocked session. Both helpers recorded the notification after submission. By the time the service handled the sign-in notification it saw a lock. Withdrawing on notification could no longer prevent the earlier unlocked state.

The [replay](../tests/qemu/Suite.md#check-the-first-sign-in-readings) now keeps separate findings for session state and the input desktop. We rechecked nine saved automatic sign-ins from different diagnostic builds. These were nine boots that reached sign-in, a different set from the nine resets above. All nine included an unlocked reading. Six also recorded the Default input desktop before manual input. These selected captures cannot establish a failure rate or show which windows appeared. Future display and input checks must cover the interval after the first lock notification through manual unlock.

**A locked session before submission cannot establish a lock during sign-in.** A switch can go undetected between polls. Windows can deliver a notification after the final check. Neither the service nor the helpers control what Windows displays after submission.

The [offline tests](../tests/SessionRecoveryTests.cs) simulate notifications during and between checks, a service restart, a console that moves away and back, and a repeated or mismatched second request. They also cover an unlocked or unreadable poll between safe readings and a second request just before or at the deadline. The [paired check tests](#what-happened-with-the-paired-checks) are separate from the earlier guest results.

On 2027-01-01 all 181 offline console and recovery checks passed. With otherwise safe readings, the service accepted the second request at 14,999 ms and refused it at 15,000 ms. The [guest test](#one-unlocked-reading-between-approvals) confirmed that a single simulated unlock cancelled the first approval and that manual sign-in worked.

The provider also requires a fresh [Windows lock request](WindowsLock.md#what-can-go-wrong) and a saved cleanup receipt. It cancels if it finds an existing value, if setup fails or if it cannot confirm the value and key timestamp before handoff. The check cannot make the write and sign-in atomic. Another process can still change the setting, and Windows can ignore it.

**The development build still submits credentials when these checks pass.** It can detect some failures before sign-in, but it cannot detect in advance whether Windows will honour the request. That is why the current fallback fails the [release criteria](#release-criteria) even on a boot where every check succeeds.

### What if the service exits after approving sign-in?

The [Service Control Manager](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-queryservicestatusex) reports the last status it received. The app's readiness record can also outlive the process that wrote it. After the second reply, a replacement service could be running without knowing about the first service's approval.

The development provider now opens a handle to the original service process before asking for the first approval. It checks the process ID against the service status and readiness record. It also [checks the original handle without waiting](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-waitforsingleobject). It repeats these checks when requesting and accepting each reply and on both sides of the Windows lock request.

If it cannot confirm the original process, it declines sign-in. If the helpers have started, the provider signals input release. If it has written a lock request, it follows the [usual cleanup rules](WindowsLock.md#what-can-go-wrong). A process can hang while its handle still indicates that it is running. It can also exit after the final check.

## What if a helper stops before sign-in?

A readiness file can remain after a helper exits. The development version keeps the original process handles for both lock helpers and the input helper. It [checks those handles](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-waitformultipleobjects) while waiting for readiness and immediately before and after asking Windows to lock at sign-in.

If a process has exited or the check fails, the provider cancels the attempt without handing credentials to Windows. It signals the input helper to release input. If it already requested a Windows lock, it also attempts to [undo its own request](WindowsLock.md#what-can-go-wrong).

**A running process does not prove that the screen is protected.** A helper can hang or stop after the last check. Windows can also ignore the lock request. The check and the sign-in are separate operations.

### Can writing the log delay a lock request?

Both lock helpers used to write to the trace file before processing the sign-in notification and before calling `LockWorkStation`. A slow write could delay both helpers. We have no evidence that a slow write caused the unlocked readings in earlier tests.

Each lock helper now keeps up to 64 events in memory during the lock loop. It records the original times and writes the batch after leaving the loop. The desktop observer still reports live events.

The input helper also buffers up to 64 events while it holds input. It writes them after release. In the [delayed cleanup test](Recovery22.md#qemu-cancellation-with-delayed-cleanup), the helper reported release 2 ms after the provider refused sign-in. Cleanup resumed about six seconds later. The test did not measure when Windows first accepted input or what happens if a registry call hangs.

Before either lock helper writes its batch, it [signals](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-setevent) that it has stopped. Both helpers share one signal for the attempt. The provider refuses to reuse an existing signal. It cancels if it sees the signal or cannot check it before submission. It still checks the original process handles in case a helper exits without signalling.

The [strict replay](../tests/qemu/Suite.md#check-the-first-sign-in-readings) checks the batches for missing events. A crash can lose buffered records. A helper can still hang, or stop after the final check. Neither the signal nor the event times prove that Windows kept the desktop protected.

### Did the helpers run before the first unlocked reading?

**Both helpers were ready, but neither had received the sign-in notification.** We tested two fresh Windows 11 Home 26300.10251 guests with the [same diagnostic image](#when-windows-boot-history-was-unavailable) on 2027-01-01. The first reset left Windows at manual sign-in after a boot history error. On the second copy we reset QEMU 45 seconds after setup. Windows recorded a new full boot, events 41 and 6008, and no LSA event 320. The app signed in automatically.

| Guest time on the second copy | Observation |
| --- | --- |
| 15:47:21.587 and 15:47:21.605 | The two lock helpers reported ready. |
| 15:47:21.766 | The input helper reported that it blocked input. |
| 15:47:22.109 | The provider submitted the sign-in. |
| 15:47:23.940 | The observer read an unlocked session. It identified Winlogon as the input desktop immediately before and after the query. |
| 15:47:24.258 | The observer read a locked session. Both helpers recorded the sign-in notification. |
| 15:47:24.266 and 15:47:24.270 | The helpers recorded the lock notification. Each then wrote both of its events. Neither issued a backup lock request. |
| 15:47:24.282 | The input helper reported that it released input. |
| 15:47:43.658 | The observer identified Default as the input desktop. The next sample still reported a locked session. The screen capture from 15:47:41 predates this change. |
| 15:48:44.103 and 15:49:05.653 | The Run program and Startup shortcut both reported a locked session. |
| 15:50:00.914 | Windows reported one unlock after manual password entry. Both programs and Explorer retained their original process identities. |

The **318 ms** between the unlocked and locked samples does not measure desktop exposure. We did not measure input delivery during that interval. Both lock helpers stayed alive through the two samples and wrote complete batches. Deferring the log writes did not establish a continuous lock. This run also cannot tell us whether the change speeds up a backup lock request.

The independent startup app check passed. **The recovery suite did not pass.** Its service log listed the lock notification before sign-in even though the lock timestamp was 12 ms later. The verifier rejected that order and did not create an unlock checkpoint. A poll also reported the manual unlock 24 ms before the notification, so its timing remains unverified under the checkpoint rules. The separate strict check rejected the unlocked reading during automatic sign-in.

### How early did Windows identify the signed-in user?

**On four unexpected restarts, the test service saw the signed-in account in an active, unlocked session before either lock helper recorded sign-in.** When the service handled the sign-in notification, it read the session as locked on all four boots. Checking only that notification would miss the earlier readings.

We replayed four saved Windows 11 Home 26300.10251 QEMU captures from 2027-01-01. Each passed the [reset history check](../tests/qemu/Suite.md#how-the-verifier-identifies-a-reset) and recorded one automatic submission. We matched the poll to the session that signed in and to both helper process IDs from before submission. The last column measures from the end of the state query to the earlier of the two helpers' sign-in timestamps.

| Setup | Service query completed | First helper recorded sign-in | Difference |
| --- | --- | --- | --- |
| [One-boot trial](#what-happened-with-the-paired-checks) | 01:25:51.328 | 01:25:51.374 | 46 ms |
| Second one-boot trial | 01:40:23.073 | 01:40:23.099 | 26 ms |
| [Every boot](#unexpected-reset-with-enable-every-boot-and-arso-on) | 03:43:50.991 | 03:43:51.037 | 46 ms |
| [Every boot with deferred logging](#did-the-helpers-run-before-the-first-unlocked-reading) | 15:47:24.220 | 15:47:24.258 | 38 ms |

The [test service](../tests/qemu/Gauge.cs) looks up the console session and account before querying Windows. It reads the [connection state](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ne-wtsapi32-wts_connectstate_class) and [lock flag](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/ns-wtsapi32-wtsinfoex_level1_w) together. The account lookup and the query are separate, so the [strict check](../tests/qemu/Suite.md#check-the-first-sign-in-readings) treats inconsistent readings as inconclusive.

These are differences between recorded events on four boots. They do not measure exposure or establish how fast Windows delivers notifications. Even a helper that responds immediately to an unlocked poll would be reacting to a state Windows had already reported. A guarantee requires Windows to keep the console protected through the transition.

### What if the input helper releases input but keeps running?

The helper can still be writing logs or checking cleanup after it has released input. Its process and the registry key used for cleanup can both outlive the block.

The development provider creates a fresh [manual-reset event](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createeventw) in the console session. It refuses to reuse an existing event. The input helper signals readiness after Windows accepts the input block. It [clears the signal](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-resetevent) before calling Windows to release input. The helper does not wait for acknowledgement.

The provider checks the signal when the helpers report ready and on both sides of the lock request. A missing signal or failed check cancels automatic sign-in. The provider also checks the original process handles in case a helper exits without clearing the signal.

**The signal only tells us what the helper reported.** [Windows can restore input independently](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput), for example on Ctrl+Alt+Delete. The helper can also start releasing input after the final check. The signal has no control over what the screen displays.

The [offline regression test](../tests/test_lab.py) adds a helper exit, a failed process check, an unconfirmed input signal, desktop or request, or a cancellation to an otherwise successful sign-in log. The verifier must reject each case, even when the error arrives after the lock report. This checks how we interpret logs. It does not exercise the Windows provider.

## Windows 11 Home test results

On 2026-12-31 we tested a diagnostic build in disposable QEMU copies of Windows 11 Home 26300.10251. We used one local account with **Enable every boot** and disabled Windows restart sign-in in the guest to exercise fallback. Test programs started from a scheduled task, the Run key and the Startup folder. The diagnostic EXE had SHA-256 `fd8e5deb076ad7d7e87e8e627ef4e7587c7e382861f652d2d0e8cdbfe37de61e`.

| Test | Observation |
| --- | --- |
| Input helper exited after readiness | The provider detected the exit, removed its request and cancelled. Windows accepted manual sign-in and all three test programs started. |
| One lock helper exited after readiness | The provider cancelled and removed its request. The input helper reported release. Manual sign-in worked and all three programs started. |
| The test supplied an existing DWORD of zero | The provider left the value at zero and cancelled. Input resumed, manual sign-in worked and all three programs started. |
| The test removed the new request before the final check | The provider detected the missing request, cancelled and left it absent. The input helper released input. |
| Next boot after the lock helper failure, without a forced exit | Windows accepted one automatic sign-in. The observer saw an unlocked session at sign-in and a locked session 122 ms later. All three programs ran while locked. One manual unlock returned to the same session. |
| Simulated power loss after that unlock | The app signed in once. All three programs started while locked and one manual unlock returned to the same session. The state at the start of sign-in is inconclusive. |

For each forced exit the diagnostic build waited for the process to finish after the provider wrote its request and before the final check. In all four cancellation cases, no automatic session marker remained. We checked the logs before using the Windows password option. All four manual sign-ins worked, all three startup programs ran each time and we saw no unexpected lock during observation.

The host monitor paused the VM during shutdown and again during the next boot. It resumed before automatic sign-in. The unlocked reading fails our [strict startup check](../tests/qemu/Suite.md#check-the-first-sign-in-readings). The 122 ms separates two guest observations. Neither reading tells us whether anyone could see the desktop or send input to an app.

We then stopped QEMU without shutting down Windows and booted the same disk again. This simulates an unexpected loss of power. The input helper recorded sign-in at 22:24:09.185 and a lock notification at 22:24:09.236. The observer logged its first sign-in reading as locked at 22:24:09.238. The reading could already reflect the lock. The old observer did not record when it queried a locked session. The [updated observer and replay check](../tests/qemu/Suite.md#check-the-first-sign-in-readings) now account for this uncertainty.

### What did the second observer see?

On the same Windows build we repeated the tests with session-specific approvals and the updated sign-in observer. We also enabled a second observer in the disposable guest. It sampled session state and the input desktop before the provider submitted credentials and throughout startup. The diagnostic EXE had SHA-256 `f59944dfeecda8a822ed66d4c5f13c6c39fc00fb99f385bdc1aaa93e8b49549a`. Adding an observer can change timing.

First we substituted another session number in the second approval. The provider cancelled before submitting credentials. The input helper reported release 6 ms later. The mouse opened Windows sign-in options. One manual sign-in started all three test programs and we saw no further lock. This tested the reply check. We did not physically detach the console.

We then booted a fresh copy of the same installation without changing the approval. After unlocking it, we stopped QEMU without shutting down Windows and booted that disk again. Windows recorded Kernel-Power event 41. The table shows guest times from each boot.

| Boot | Second observer saw unlocked | Next locked reading | Service queried at sign-in | Service result |
| --- | --- | --- | --- | --- |
| Normal fallback | 22:56:05.112 | 22:56:05.213 | 22:56:05.239–05.245 | Locked |
| After power loss | 22:59:02.053 | 22:59:02.141 | 22:59:02.157–02.179 | Locked |

The two observations were **101 ms** apart on the first boot and **88 ms** apart on the second. Both service queries began after the lock. The intervals measure the separation between readings. They cannot establish how long the session was unlocked or whether the desktop was visible or usable. The host paused the first VM later, after the lock. The second log contained padding before the initial offer. The approval, submission and state records in the table were readable.

On both boots the input desktop initially read Winlogon. About 20 seconds after the lock it changed to Default while Windows still reported a lock and the screen capture showed the lock screen. The desktop name alone cannot establish that input reached a user app. We did not test input delivery during the transition.

Each boot recorded one automatic sign-in. The scheduled task, Run entry and Startup shortcut each launched once while locked. One password entry unlocked the same session with the same Explorer process. The strict replay rejected both captures because the second observer recorded an unlocked state.

### Which desktop was active when Windows reported an unlocked session?

On the same Windows 11 Home build, we selected **Test on next boot** and reset the disposable VM without shutting down Windows. Windows recorded a new Kernel-Power event 41. We used the [diagnostic image](../tests/qemu/Suite.md#check-the-first-sign-in-readings) with SHA-256 `f00fae2969d35f7a7576ad4bf930de32f79771232257f2606ea7b7a1e3027698`. The table shows guest times from the original trace.

| Query interval | Input desktop before | Windows session state | Input desktop after |
| --- | --- | --- | --- |
| 23:15:12.237–12.246 | Winlogon | Locked, before submission | Winlogon |
| 23:15:13.163–13.163 | Winlogon | Unlocked | Winlogon |
| 23:15:13.215–13.229 | Winlogon | Locked | Winlogon |

The provider submitted at 23:15:12.352 and recorded success at 23:15:12.666. The input helper reported release at 23:15:13.253. **The unlocked and locked results were 66 ms apart.** This measures the time between completed queries. Winlogon at both ends of a query cannot tell us what appeared between readings or where input went.

The Run entry and Startup shortcut both reported a lock. One password entry unlocked the same session with the same Explorer process.

**The automated check failed.** The host paused the VM several times. The service that forwards logs started about 156 seconds after submission on the guest clock. It missed the sign-in notification and skipped trace lines older than 12 seconds. We inspected the original guest trace after unlocking. That manual check cannot replace the missing live evidence. We then changed the diagnostic collector to label skipped readings separately.

### Did both checks pass after an unexpected restart?

**Yes, but Windows still reported an unlocked session after submission.** We repeated the one-boot trial on Windows 11 Home 26300.10251 in a disposable QEMU guest. We reset it without a shutdown. Windows recorded a new Kernel-Power event 41. The [observer image](../tests/qemu/Suite.md#check-the-first-sign-in-readings) had SHA-256 `c03ff4003abcbb76f405b3d4831d38b6fb35246b9fbb4d6e606037dca57abb84`.

| Guest time | Observation |
| --- | --- |
| 00:15:51.392 and 00:15:51.678 | The service approved the same locked, connected, vacant console twice. |
| 00:15:51.681 | The provider submitted credentials. |
| 00:15:52.248 | The observer read **unlocked**. It saw Winlogon immediately before and after the query. |
| 00:15:52.305 | The observer read **locked**. Both desktop checks still returned Winlogon. |
| 00:15:52.335–52.502 | The service sampled the session on the sign-in notification and saw a lock. |
| 00:16:21.235 | The observer reported the `Default` input desktop. The service still saw a lock at 00:16:22.908. We later saw the lock screen. |
| 00:17:21.871 and 00:18:37.030 | The Run program and Startup shortcut both reported a lock. |
| 00:19:13.756 | Windows reported an unlock after one password entry. The next poll showed the same session and Explorer process. |

The **Quick recovery check passed**. During manual unlock, the service started its first unlocked poll 120 ms before it logged the unlock notification, within the [replay tolerance](../tests/qemu/Suite.md).

**The stricter startup check failed.** The unlocked and locked results during startup were 57 ms apart. That interval does not tell us how long the session was unlocked. Neither the session flag nor the desktop name tells us whether anyone saw the desktop or could use it.

### Can a late collector fill gaps in the live evidence?

After saving the completed trial, we restarted the guest's logging service. It labelled 12 old records `Earlier`. All 12 matched the live trace. When we substituted only that history for the observer's live records in an offline check, the verifier rejected the missing pre-submission query. This tests how the collector handles old data. We did not reproduce the original boot delay.

### What if the second check reports an unlocked session?

We used a separate diagnostic image on the same Windows build, with SHA-256 `ecb21ee70cc96222e44bb3727cea5c7226f89f4f40843d0a3fd52d34ed558005`. We waited 40 seconds after setup confirmed the trial before requesting a reset. After the first approval, the test service substituted an unlocked flag for the second locked reading before running the normal decision code. The independent observer still saw a locked, vacant console. This tests the app's response to a simulated change.

| Guest time after the reset | Observation |
| --- | --- |
| 00:39:56.570 | The first check passed. |
| 00:39:56.809 | The input helper reported that it had blocked input. |
| 00:39:56.834 | The service recorded the simulated unlocked flag. |
| 00:39:56.860 | The second check failed. The provider cancelled and the input helper reported release. |
| 00:40:49.409 | After we selected **Sign-in options** and entered the password, Windows reported a manual sign-in for the enrolled account. |

The trace contained no automatic submission. We could use the mouse and keyboard at the Windows sign-in screen. The Run entry started at 00:41:43.706 and the Startup shortcut at 00:42:09.912. Neither started on this boot until we signed in. We saw no further lock or sign-out before the test ended.

We excluded two earlier attempts. One reset about four seconds after setup left no provider trace, and the logger could not identify the manual session as the enrolled user. The cause remains unknown. In another attempt the test did not inject the fault and the app signed in. We changed the guest name comparison in the test to ignore case and required an explicit fault record. A password prompt alone cannot show why automatic sign-in stopped.

### What happened with the paired checks?

On 2027-01-01 we tested development commit `1377de8` on Windows 11 Home 26300.10251 in a disposable QEMU guest with two virtual cores and 1,024 MiB of RAM. The setup window still showed v0.2.1. The diagnostic image had SHA-256 `58b96a11734b5395347043d7b5afe0bdefbb6e2177ac6c9054c8f87fbc61366c`.

We armed a one-boot trial and reset QEMU without shutting down Windows. Windows recorded a new Kernel-Power event 41. The two approvals covered the same session. **Two independent observers still saw an unlocked session after submission.**

| Guest time | Observation |
| --- | --- |
| 01:25:47.339 and 01:25:48.565 | The provider accepted both service replies. |
| 01:25:48.571 | The provider submitted credentials. |
| 01:25:51.018 and 01:25:51.372 | The desktop observer read unlocked, then locked. Both queries started and ended on Winlogon. |
| 01:25:51.326–51.328 | The service observer also read unlocked in a routine poll. |
| 01:25:51.382 | The input helper reported a lock and released input. |
| 01:27:22.227 and 01:28:04.118 | The Run program and Startup shortcut both reported a lock. |
| 01:28:37.415 | After one password entry Windows reported an unlock. The next poll showed the original session and Explorer process. |

The **354 ms** between the desktop observer's readings measures sample spacing. It does not measure access to the desktop. The host recorded 272 screen samples after reset and before manual input. None failed. The longest gap between capture calls was 2.63 seconds. We saw the Windows lock screen and sign-in progress in the reviewed frames. We did not establish the offset between the host and guest clocks or test input delivery in that interval.

**The automated Quick check did not pass.** The observer recorded the lock notification 16 ms before the sign-in notification. The verifier could not associate that earlier lock with this sign-in. We saved the log separately before manual input and did not create a verified checkpoint. The first unlocked poll during manual unlock began 143 ms before the unlock notification. Without the verified checkpoint, the timing check remains inconclusive.

### Can the second check stop sign-in?

We excluded two attempts to simulate a session change on separate copies. Both recorded a new Kernel-Power event 41. On the first boot the provider made no offer. Neither check ran. On the second boot the provider accepted both replies and signed in. The log had no record of the simulated change. The desktop observer sampled unlocked and then locked 188 ms apart. A second observer also read unlocked. We cannot attribute the different outcomes to the delay between setup and reset.

We changed the lab's computer name comparison to ignore case and added a record of the selected test. To count a refusal, we require evidence of the change or service restart between checks, a negative second reply, cancellation before submission, input release and a successful manual sign-in.

On the next reset, the observer confirmed the selected test, but the provider made no offer. We restarted from the Windows sign-in screen without signing in first. The provider then offered the trial, failed its **first** check and reported that it had discarded the saved password. We signed in manually. The log still listed the earlier crash, with the same event number and timestamp. This second boot was a planned restart. Neither boot tested the second check.

#### Simulated change between two safe readings

We used a fresh copy and a normal restart directly after setup. The diagnostic image had SHA-256 `41b1fec4a69b44b43263a2508b2895aa8921003c6c378879526e6dbbf0afbef3`. It added a four-second delay after the first reply. The service called the same invalidation method it uses on session changes, after deciding to approve the first request and before returning that reply. We did not physically change the console or test Windows notification delivery.

Both queries found the same vacant, connected and locked session. The same service process refused the second request at 02:04:31.827. The provider recorded cancellation at 02:04:31.843 without submitting credentials. The input helper reported release 4 ms later. We selected the password tile with the mouse. The host briefly paused the VM when a second guest exited, then resumed before password entry.

Windows reported one manual sign-in at 02:05:19.563. The Run program and Startup shortcut each ran once in that session. We saw no further lock or sign-out before shutdown. This shows that the service discarded a stale approval on a planned restart. It leaves the interval after a successful submission unresolved.

#### Service restart between checks

This test predates the [service process check](#what-if-the-service-exits-after-approving-sign-in). We used the same diagnostic image on a separate copy and again requested a normal restart after setup. This time the guest stopped and started the app's service after the first reply. It did not simulate a session change.

| Guest time | Observation |
| --- | --- |
| 02:13:18.133 | The original service (PID 2616) found a vacant, connected and locked console. The provider accepted its reply. |
| 02:13:18.155–19.661 | The test requested and confirmed a service restart. |
| 02:13:22.464 | The replacement service (PID 3696) saw the same session and flags. It explicitly refused the second request. |
| 02:13:22.494 | The provider recorded cancellation and the input helper recorded release. The log showed no credential submission. |
| 02:13:58.896 | Windows reported one manual sign-in after we selected the password tile and entered the password. |
| 02:15:19.179 and 02:15:42.026 | The Run program and Startup shortcut each ran once in that session. We saw no further lock or sign-out before shutdown. |

The Startup shortcut also ran during setup, before Windows restarted. We excluded that launch. Both refusal tests used a delay to make the change reproducible. Neither demonstrates continuous protection if Windows proceeds with automatic sign-in.

#### Service restart after both approvals

We then added the [service process check](#what-if-the-service-exits-after-approving-sign-in). We repeated a planned restart with a fresh one-boot trial on the same Windows 11 Home build. The diagnostic image had SHA-256 `8c5cbd923143a5181549715619d3f409fb4772dd9a08916343727e53c825df31`. Only the fault image delayed the provider for 5.5 seconds after it saved the lock request. A separate observer in the guest waited for both the second approval and the cleanup receipt before restarting the service.

| Guest time | Observation |
| --- | --- |
| 02:31:44.797 and 02:31:45.356 | The provider accepted both replies for session 1. |
| 02:31:45.358 | The provider recorded the Windows lock request. |
| 02:31:45.404–47.094 | The guest requested and confirmed the restart of the service. |
| 02:31:50.878 | The provider could no longer confirm the original service. It reported successful removal of the request and cancelled. The input helper reported release. |
| 02:32:23.995 | After we chose the password tile with the mouse and entered the password, Windows reported one manual sign-in. |
| 02:33:49.936 and 02:34:43.442 | The Run program and Startup shortcut each ran once in that session. |

We saw no automatic submission, unexpected lock or sign-out before shutdown. The delay made the restart observable before the final check. It did not test a service exit after that check.

#### Normal restart with the same service

We tested the same check without the delay or service restart on a separate Windows 11 Home 26300.10251 guest. The diagnostic image had SHA-256 `2bc4e407572b755d98ed24af54b9455de80ead37a989b7348c80b6470bf9cc6c`. This was a planned restart with the app's one-boot fallback. Neither this run nor the service restart after both approvals included a controller pause.

| Guest time | Observation |
| --- | --- |
| 02:43:18.815 and 02:43:19.295 | The service approved both checks. |
| 02:43:19.297–19.653 | The provider requested the lock and submitted credentials. The request was absent when Windows reported success. That does not tell us what caused the lock. |
| 02:43:20.202 | The desktop observer read an unlocked session. It identified Winlogon as the input desktop immediately before and after the query. |
| 02:43:20.341 and 02:43:20.390 | The service read an unlocked session at sign-in and a locked session at the lock notification. |
| 02:43:20.394–20.404 | The desktop observer read a locked session. Both surrounding desktop checks again identified Winlogon. |
| 02:44:45.134 and 02:45:27.699 | The Run program and Startup shortcut each started once while Windows reported the session locked. |
| 02:46:00.742 | Windows reported one unlock after manual password entry. The session, Explorer and both test programs retained their identities. |

The ordinary fallback check passed. The [stricter startup check](../tests/qemu/Suite.md#check-the-first-sign-in-readings) rejected the recording at 02:43:20.202. The 49 ms between service readings measures the time between observations. It cannot tell us how long the session was unlocked or whether the desktop was visible or accepted input.

### Early input release after an unexpected reset

We set up a one-boot trial in a disposable Windows 11 Home 26300.10251 guest. QEMU reset the guest 44 seconds after setup confirmed the trial. Windows logged a new Kernel-Power event 41 and event 6008. We saw no ARSO preparation event.

The diagnostic image had SHA-256 `63826290a3f44f7259e1b782fd962856db7d121f6deca0ce0850f5041cab431f`. It delayed the provider for four seconds after the lock request. The input helper started its usual release sequence when it saw its own cleanup receipt. It stayed alive for another 12 seconds so the provider could still observe a running process.

| Guest time | Observation |
| --- | --- |
| 03:06:31.450 and 03:06:32.068 | The service approved both checks. |
| 03:06:32.070 | The provider recorded the Windows lock request. |
| 03:06:32.100 | The helper found its receipt and reported successful input release. |
| 03:06:36.074 | The provider recorded `input_unconfirmed=1`, successful cleanup and cancellation. |
| 03:06:36.641 and 03:06:44.108 | The service still saw the original input helper. The same helper later wrote its final test record. |
| 03:07:29.272 | Windows reported one manual sign-in after we selected the password option and entered the guest password. |
| 03:08:31.021 and 03:08:52.938 | The Run program and Startup shortcut each ran once in that session. |

The guest stayed at the sign-in screen until manual input. We saw no automatic submission, second lock or sign-out before the host monitor requested a graceful shutdown for memory pressure at 03:09:01. QEMU exited normally. This tests the helper withdrawing its own readiness before submission. It does not cover Windows restoring input independently or a helper releasing it after the provider's final check.

### Two resets without the simulated fault

We repeated the one-boot trial on two fresh copies of the same Windows 11 Home guest. Both used the observer image with SHA-256 `8ba8d346a9e88477c516d0a6ab3ec6593b2208617d7cd23d2c91e51f66e6421b`. We removed the provider delay and the simulated early release. Each reset came 44 seconds after setup confirmed the trial. Both boots recorded new events 41 and 6008, a full boot (event 27, type 0) and no observed LSA event 320.

| Reset | Provider decision | Console readings before keyboard input |
| --- | --- | --- |
| 03:14:58 | Declined at 03:15:30.163 | All eight readings from 03:15:31.098 to 03:16:35.752 showed no user. |
| 03:21:42 | Declined at 03:22:13.210 | All six readings from 03:22:14.089 to 03:22:59.931 showed no user. |

Both times, the provider found the marker that prevents a second attempt on the same boot. It checked for a Fast Startup exception and recorded `offer=0`. That check alone does not mean Windows used Fast Startup. The logs do not establish why the marker was present. The service can set it if it cannot verify boot history.

Windows showed a password prompt. We did not enter a password. Neither boot recorded an input block, automatic submission, user sign-in or launch of either startup program. **These tests did not demonstrate automatic recovery.** They stopped before the new input check.

The [QEMU observer](../tests/qemu/Suite.md#check-the-first-sign-in-readings) now distinguishes an exception reading the latest boot from one checking restart eligibility. It cannot explain the earlier recordings retroactively. We still need a one-boot trial that reproduces the refusal with this observer.

### Unexpected reset with Enable every boot and ARSO on

**The startup apps survived one unlock. The continuous-lock check failed.** We ran the [Crash test](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) in a disposable Windows 11 Home 26300.10251 guest. This was a recurring installation. The setup window still displayed v0.2.1. The development observer image had SHA-256 `6850834825d868f40a658c1ed9e1371f8c9a5228e4fc12d52656c63f415c4d5a`.

We left Windows restart sign-in enabled and reset QEMU about 45 seconds after setup confirmed the installation. Windows recorded a new Kernel-Power event 41, event 6008 and a full boot. We saw no LSA event 320 before or after the reset. The service approved fallback for the new boot. The observer matched the service's saved event number and timestamp to the current Windows boot event. The marker had no recorded history error.

| Guest time | Observation |
| --- | --- |
| 03:43:49.251 | The helper reported that Windows accepted its input block. |
| 03:43:49.355–03:43:49.357 | The provider recorded the second approval, requested the Windows lock and submitted the sign-in. |
| 03:43:50.884 | The desktop observer read **unlocked**. The input desktop was Winlogon on both sides of the query. |
| 03:43:50.991 | The service observer also read **unlocked** for the signed-in user. |
| 03:43:51.041–03:43:51.043 | The input helper received a lock notification and released input. |
| 03:43:51.273 | The desktop observer next reported a locked session. |
| 03:43:51.314 and 03:43:51.320 | The service observer recorded a lock notification and then a sign-in notification. |
| 03:44:40.974 and 03:44:48.898 | The Run program and Startup shortcut both launched while locked. |
| 03:45:32.067 | Windows reported one unlock after we entered the guest password. |

The ordinary verifier rejected the lock notification because it preceded the sign-in notification by 6 ms. We saved the pre-input log separately and did not create a passing checkpoint. An independent comparison confirmed the same session, Explorer process and both startup programs across unlock. The separate check of early readings rejected the first unlocked sample.

The host recorded 247 screen samples before manual input. None failed. The longest gap between capture calls was 2.67 seconds. QEMU did not pause during the reset or sign-in. We did not establish the clock offset or test whether a user app received input during the transition. These observations cannot tell us whether the desktop was visible or usable, or for how long.

### Manual sign-in after the second check

On 2027-01-01 we used a fresh copy of Windows 11 Home 26300.10251 after the host interrupted an earlier boot during setup. We enabled **Enable every boot** and left Windows restart sign-in on. The diagnostic image had SHA-256 `8335a14ec232160d7f624c1edb1791878926683956d982c559cbc53349f54502`.

We reset QEMU about 44 seconds after setup. Windows recorded events 41 and 6008. We saw no LSA event 320. The service allowed fallback for the new boot.

| Guest time | Observation |
| --- | --- |
| 04:14:09.672 | The provider accepted the first approval. |
| 04:14:10.083 | The input helper reported that it blocked input. |
| 04:14:10.337 | The provider did not receive a valid second approval. It cancelled and the input helper reported release. |
| 04:15:14.486 | Windows reported one sign-in after manual password entry. |
| 04:16:28.040 and 04:16:35.488 | The Run program and Startup shortcut started in that session. |

We saved the log before entering the password. It showed no credential submission, signed-in user, Explorer or startup program after the reset. We saw no further lock before shutdown.

**The reason for cancellation remains unconfirmed.** The test build could simulate an unlocked poll between approvals. The service build omitted the diagnostic messages that would show whether this happened. The [test procedure](../tests/qemu/Suite.md#check-the-first-sign-in-readings) requires a record of that poll and the next safe reading. The 665 ms between the two provider results does not explain the cancellation.

### When Windows boot history was unavailable

We repeated the test with extra service messages on 2027-01-01. The disposable Windows 11 Home 26300.10251 guest used **Enable every boot** with Windows restart sign-in on. The image had SHA-256 `e8d71c66cbc6167f1faa69b542231eb36dd18b852e81ebefa406affaa73a9252`.

All three full boots recorded `last_boot_failed`. The service could not read the latest Kernel-Boot event 27 when it started. About 28 seconds after the observer started, it could read that event. We saw no LSA event 320. We did not sign in between boots.

| Boot | Event 27 time and record number | What the app did |
| --- | --- | --- |
| Reset after setup | 04:39:23, record 786 | The provider did not offer automatic sign-in. |
| Reset at the sign-in screen | 04:40:35, record 786 | The provider asked for approval. The service refused the first request. |
| Restart from the sign-in screen | 04:41:41, record 868 | The service again refused the first request. |

Both resets recorded events 41 and 6008 with different timestamps but the same record numbers. The normal restart recorded a new event 1074. Its latest events 41 and 6008 still referred to the second reset.

The [updated verifier](../tests/qemu/Suite.md#how-the-verifier-identifies-a-reset) identified both resets and excluded the normal restart when we replayed these logs. It also identified the reset in the [manual recovery test](#manual-sign-in-after-the-second-check) and only the expected reset in the [saved Full run](#replay-of-the-v021-full-run). The Full recovery checks passed again. The stricter lock check still failed.

The provider logged `service_timeout=1` on the last two boots. The service also recorded a refusal on each boot. The provider uses this label for a failed first check, so the label alone cannot establish a timeout.

**None of the three boots reached the simulated unlock.** We saw no credential submission, input block, user sign-in or startup program. These results explain why the service refused these boots. They cannot explain the earlier one-boot trials or the [previous second check](#manual-sign-in-after-the-second-check).

The image did not record why the initial query failed. The [updated observer](../tests/qemu/Suite.md#check-the-first-sign-in-readings) can distinguish an empty result from an access error or another event log error. Its [12 offline checks](../tests/BootHistoryTests.cs) passed. A later successful query cannot trigger another automatic attempt.

On 2027-01-01 we reset a fresh Windows 11 Home 26300.10251 guest after enabling automatic sign-in on every boot. This image included the [changes to lock helper logging](#can-writing-the-log-delay-a-lock-request) and had SHA-256 `d9d25eb7eb5b4030a550fb695c5f6d75d9f7853beca6df28e75325509dae8d1c`. The reset check passed. Windows recorded events 27, 41 and 6008.

The service recorded `last_boot_failed reason=event_log_error`. This identifies the type of exception, but we do not know why the query failed. About 28 seconds after the observer started, it could read event 27. The provider had already declined automatic sign-in. The console stayed at manual sign-in through the final poll at 15:30:27. No lock helpers or startup apps ran. This boot tested refusal and diagnostic reporting only.

### Can the first sign-in reading miss an unlocked session?

**Yes.** In the [Event Log comparison](Recovery22.md#starting-windows-event-log-first), the service reported a locked session when it received the sign-in notification. The independent observer had already seen Windows report an unlocked session. Both helpers sent complete logs.

| Guest time | Observation |
| --- | --- |
| 18:29:17.190 | The provider submitted the automatic sign-in. |
| 18:29:18.462 | The observer read an unlocked session. |
| 18:29:18.532 and 18:29:18.536 | The lock helpers recorded sign-in. |
| 18:29:18.697 to 18:29:18.709 | The service queried the session at sign-in and recorded a locked state. |
| 18:29:18.699 | The observer finished its next query and recorded a locked state. |
| 18:29:18.715 | The service recorded the lock notification. |

Even a locked reading before the service receives the lock notification can miss an earlier unlocked state. The independent observation came 70 ms before either helper recorded sign-in. Making those helpers more reliable cannot establish what protected the desktop before they received the notification. We still need evidence of protection throughout the handoff to Windows. These timestamps measure neither desktop visibility nor input delivery.

After an [early reset with the usual service order](Recovery22.md#early-reset-with-the-usual-service-order), both observers saw the unlocked state. The service saw it 86 ms before the first helper recorded sign-in. By the time the service handled the sign-in notification it saw a locked session. The startup programs survived the unlock. This run leaves the cause of the earlier service startup failure open.

### One unlocked reading between approvals

**The app cancelled before submitting the password.** On 2027-01-01 we used a fresh Windows 11 Home 26300.10251 guest with **Enable every boot** and Windows restart sign-in on. We reset QEMU 45 seconds after setup. The diagnostic image had SHA-256 `a5f17db526a429bc33ac1875f7234e62ad3530d599aeca2926004dfaec9534a7`.

The [reset check](../tests/qemu/Suite.md#how-the-verifier-identifies-a-reset) passed. Windows recorded a full boot at 05:10:36, event 41 at 05:10:38 and event 6008 at 05:10:43. We found no LSA event 320. The service allowed a fallback attempt for this boot.

We changed one intermediate reading in the test service to report an unlock. We left both approval queries unchanged. The test did not unlock Windows.

| Guest time | Observation |
| --- | --- |
| 05:11:04.078 | The service approved the first request for session 1. |
| 05:11:04.695 | The test service supplied the simulated unlocked reading. |
| 05:11:04.837 | The input helper reported that it blocked input. |
| 05:11:05.051 | The second query found the same console connected, vacant and locked. |
| 05:11:05.139 | The service had no pending approval. Its session change counter was still zero. Its stopwatch showed 1,062 ms since approval, well below the 15-second limit. |
| 05:11:05.171 | The provider recorded refusal and cancellation. The input helper recorded release in the same millisecond. |

We selected Windows sign-in options and opened the password prompt with the mouse. The log saved before manual password entry showed no submission, signed-in user, Explorer or startup program. Windows recorded one manual sign-in at 05:11:54.125. The Run program started at 05:12:35.890 and the Startup shortcut at 05:12:42.907 in the same session.

This checks cancellation when the service observes a change. It cannot detect what happens between samples or establish protection after a successful submission. The [earlier reset with both approvals](#did-both-checks-pass-after-an-unexpected-restart) still shows why that distinction matters.

### Did the provider detect a helper that stopped working?

**Yes, when the signal arrived before the final check.** In the [v0.2.2 backport test](Recovery22.md#windows-11-home-reset-tests-on-2027-01-01), both console checks passed. A diagnostic delay kept the provider waiting after the Windows lock request. The first helper left its lock loop, set the shared signal and stayed alive before writing its batch.

| Guest time | Observation |
| --- | --- |
| 16:32:45.181 | The provider recorded its Windows lock request. |
| 16:32:45.195 | The wait for the stop signal completed. The provider detected the unavailable helper. |
| 16:32:45.199 | The provider cancelled without submitting the password. |
| 16:32:45.201 | The input helper reported releasing input. |
| 16:32:45.961 | The first helper reported that it had seen cancellation. Its process ID matched the one at readiness. |

We tested a stop before the final check. The delay made the order predictable. It did not measure how often this happens or simulate a blocked disk write. Both control resets without the delay stopped at the boot history check, so they provided no evidence about the handoff.

**The remaining gap starts after the last check.** If the helper stops after the provider has handed control to Windows, its signal cannot recall the submission. A [credential provider](https://learn.microsoft.com/en-us/windows/win32/secauthn/credential-providers-in-windows) has no enforcement role. A successful [lock request](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) only starts the operation. Moving this check later cannot establish the guarantee.

### Can the provider still cancel after creating the sign-in marker?

Yes, while it still controls the submission. In the [second expiry test](Recovery22.md#what-if-the-session-marker-already-exists-when-approval-expires), the service saw the temporary marker during a delay after its creation. The provider then detected the expired approval and reported that it removed the marker and the lock request. Input returned. After manual sign-in, Explorer and both startup programs ran in the same session. We recorded no lock during the following 78 seconds.

The marker is useful for timing a test. It can appear on a cancelled attempt, so any test of a stall after submission also needs the provider's submission record. The first two boots refused automatic sign-in after a boot history error. The third needed a retry in Windows Recovery. This test cannot establish unattended recovery after a crash.

The provider also [checks for withdrawal after creating the marker](Recovery22.md#what-if-a-helper-withdraws-while-the-provider-marks-the-session). It compares the console ID, checks the original process handles and the lock helpers' stop signal, then checks the input helper's readiness and the deadline. None of the waits for those handles blocks. This catches a helper that has already withdrawn. The checks are separate and do not reserve the console or control what Windows does after submission.

In the withdrawal test the provider cancelled 220 ms after logging the second approval. The deadline had not expired. In [both control boots](Recovery22.md#did-the-extra-check-still-allow-normal-recovery), the apps survived unlock and the strict lock check failed. On the unexpected reset the observer sampled an unlocked session 255 ms before the first lock helper received the sign-in notification. The service saw a locked session at notification time. An earlier notification to the helpers alone would still leave us without a guarantee from Windows.

### Can the final check detect a missing lock request or unreadable desktop?

Yes, if the change is observable before submission. The provider checks the request and its timestamp again after writing the marker. It also checks the input desktop, console, helper signals and original deadline. A failed check cancels automatic sign-in. These separate checks cannot reserve the console or ensure that Windows honours the request.

In [two Windows 11 Home tests](Recovery22.md#what-if-the-lock-request-or-desktop-changes), the provider refused a missing request and a simulated desktop query failure. It removed its marker and released input. One manual sign-in worked in each case. Earlier refusals due to unavailable boot history or a missing second approval did not reach these tests.

The control boot started both programs behind the lock and kept them through unlock. **The full recovery test failed** because the service received its unlock notification too late to verify the timing. The strict check also found an unlocked session during startup. The next design still needs Windows to protect the screen and input across submission even if every helper stops.

### Pending QEMU checks

| Test | Required evidence |
| --- | --- |
| A lock helper stalls during an actual write | In the [blocking WriteFile test](Recovery22.md#what-if-a-lock-helper-blocks-during-an-actual-write) (`slowwrite122.img`), `First` signalled `LOCK_STOPPING_EVENT` and blocked inside a 6-second synchronous pipe `WriteFile`. The provider cancelled (`lock_helper_unavailable=0`, `native_cleanup=0`) and the input helper released input 5.86 seconds before `WriteFile` finished. Manual sign-in stayed unlocked across 184 polls. |
| The provider cannot remove the marker after cancellation | In the [failed deletion test](Recovery22.md#what-if-the-provider-cannot-delete-the-session-marker-after-cancellation) (`Auto1\Hold`, `cancel_error=5`), `cancelAttempt()` wrote `Cancelled = 1` (`cancel_fallback=0`), released input and left a subsequent manual sign-in unlocked across 184 polls with both startup programs running. A blocked registry call that never returns remains untested. |
| Other pre-existing values or a changed timestamp | In the [pre-existing DWORD 0 test](Recovery22.md#pre-existing-windows-lock-setting) (`scope121.img`), `trial.ps1 ownerremove` matched `baseline.json` after cancellation, manual sign-in and uninstall, confirming `ForceAutoLockOnLogon = 0` stayed intact. In the [changed timestamp test](Recovery22.md#changed-winlogon-key-timestamp-before-handoff) (`stamp121.img`), the provider logged `native_changed=0`, cancelled, released input and left the modified key untouched. Other non-zero pre-existing values remain untested. |
| The local console changes | We [observed a detach during shutdown](Recovery22.md#did-the-service-detect-a-real-console-change). Repeat during sign-in. The simulated unreadable desktop tested the refusal decision only. Repeat the [two refusal tests](../tests/qemu/Suite.md#check-the-first-sign-in-readings) after a reset that reaches both checks. |
| Display and input through sign-in | In the [first active input test](Recovery22.md#active-console-input-during-fallback-sign-in) (`scope121.img`), 252 display samples had zero missing frames and neither Run nor Task Manager opened, though the burst arrived after the locked reading. In the [mid-window repeat](Recovery22.md#active-console-input-during-fallback-sign-in) (`prov126.img`), `Ctrl + Alt + Del` arrived while `Input` held `BlockInput(TRUE)` and broke the block (`BlockInput(FALSE)` returned `FALSE`, triggering `ExitProcess(12)` without flushing). Even with `BlockInput` cancelled and `Win + R` and `Ctrl + Shift + Esc` sent across the 141 ms unlocked-to-locked interval on `Winlogon`, neither opened and both startup programs ran behind the lock across 246 display samples (zero missing frames, with a 3.22-second capture pause during the synchronous key burst). This proves empirically that `Ctrl + Alt + Del` cancels `BlockInput(TRUE)` during sign-in and cannot provide a v0.3.0 guarantee. In [four later resets](#was-the-desktop-visible-or-usable-during-the-unlocked-reading) sampled about every 5 ms, the screen and input desktop stayed on the sign-in screen throughout the unlocked reading. An [ordinary app](#can-an-ordinary-app-receive-a-key-pressed-on-the-lock-screen) received keys pressed on the lock screen, both after a reset and after Windows + L. |
| Cold boot after enrolment | The app [declined two of three cold boots](#why-does-a-cold-boot-sometimes-stop-at-manual-sign-in). Record when Windows writes the new boot record, then test a wait for it. |

If the helper stops after the final check, record that as a separate case. It cannot establish that the cancellation path worked.

### Could Winlogon events confirm protection before sign-in?

**No.** In the [crash test with Winlogon diagnostics](Recovery22.md#what-did-winlogon-record), the first Winlogon sign-in event came 312 ms after the provider's submission timestamp. The desktop observer and the service both sampled an unlocked session before the service received its sign-in notification. The lock notification arrived more than 28 seconds before Winlogon recorded the end of sign-in.

The same trace showed a lock start for Windows + L but no separate lock start during automatic recovery. Waiting for that event could miss a real lock. Waiting for sign-in to finish would also leave the earlier interval unchecked. Neither event can prevent Windows from showing the desktop if the helpers exit.

For the next design, first identify the Windows operation that would keep the console protected **before** the app submits a password. Specify what Windows does if every app process exits immediately afterwards. Only then can a fault test check that behaviour against the design. Keep the trace in the disposable guest for comparison.

### Can desktop switch notifications settle the timing question?

They help separate two observations. In the [repeat reset](Recovery22.md#how-long-was-the-desktop-usable), Windows reported an unlocked session while the surrounding desktop checks identified Winlogon. The first switch notification arrived about 26 seconds later. By then Windows reported a locked session. The monitor also detected switches at the password prompt and after manual unlock.

The monitor runs only in the diagnostic build. Windows can queue the notification until after a switch. Its arrival cannot prevent a switch, and silence cannot rule one out. Keep the unlocked reading as a strict failure. Do not describe the interval between samples as time with an exposed desktop or subtract an assumed reporting delay.

### What did the Event Log retry and native ARSO tests show?

**Recovery reliability improved, and the platform boundary remains unchanged.** On 2027-01-02 we added desktop-switch withdrawal to both lock helpers and a 15-second bounded retry for transient Windows Event Log RPC startup errors (1722 and 1753) in [Compatibility.cs](../src/managed/Compatibility.cs) and [Watch.cs](../src/managed/Watch.cs).

- In the [default-order crash test](Recovery22.md#what-if-windows-event-log-is-still-starting) (`retry116.img`), crash recovery passed on the first reset with zero replay errors and zero recorded unlock lead. Both startup programs ran behind the lock and survived one manual password unlock in the same session as Explorer. Strict replay still failed on the early unlocked observer sample (298 ms before the locked sample, both on Winlogon), the service unlocked sample and the later switch to the `Default` input desktop while locked. The host recorded 243 screen samples with zero missing frames. Reviewed frames showed the sign-in spinner and the lock screen wallpaper without desktop icons or taskbar after the `Default` switch, with the user desktop appearing only after manual unlock.
- In the [5-second retry test](Recovery22.md#what-if-windows-event-log-is-still-starting) (`retry115.img`), the budget expired with error 1722 as Windows Event Log transitioned to `running`. The service refused fallback for that boot and left Windows at manual sign-in with no input block.
- In the [high-frequency native ARSO test](RestartStudy.md#can-a-startup-service-observe-native-arso-sign-in) (`arso117.img`), Windows started `userinit.exe` 9.1 seconds before the `Automatic` observer service started polling. All 2,138 polls over 45 seconds reported active console session 1 locked. A normal Session-0 service cannot observe the initial ARSO sign-in transition.
- In the [clean non-observer v0.2.2 Standard suite](Recovery22.md#standard-suite-on-the-v022-build), all 13 recovery checks passed with zero errors, while strict replay still failed on all six automatic sign-in boots. All four fallback boots (`off`, `reset`, `cold` and `hybrid`) recorded unlocked `Gauge WTS=5 state=1` readings even without `--observe-sign-in`, ruling out diagnostic observer overhead as the cause.
- In the [abandoned sign-in fix](Recovery22.md#what-if-windows-resets-sign-in-without-reporting-a-result), handling `SetUsageScenario` without a prior `ReportResult` released input in the same millisecond (`Input cancelled=1`, `Input released=1`), deleted the volatile `Auto1` marker (`Trial cancel_error=0`), stopped both lock helpers within 83 ms and left a subsequent manual sign-in unlocked across 179 polls with both startup programs running. On the control reset from the same image, automatic crash recovery passed on the first boot while strict replay still flagged early unlocked readings.
- In the [pre-marker provider-exit fix](Recovery22.md#what-if-the-credential-provider-exits-before-marking-the-session), monitoring the provider process ID and creation time caused both lock helpers to exit 460 ms after a simulated crash and the input helper to release input and delete `ForceAutoLockOnLogon` 462 ms after the crash (`Input elapsed=610` ms instead of 30 seconds), before the replacement `LogonUI` finished starting. Manual sign-in stayed unlocked across 270 polls with zero lock notifications, and the clean non-observer `Quick` suite (`v022provq.img`) passed on the first reset while strict replay still failed.

**Platform boundary for v0.3.0.** Across Windows 11 Home 26300.10251, every documented mechanism we checked fails at least one release criterion:

| Mechanism | Why it cannot establish the v0.3.0 guarantee on Windows 11 Home |
| --- | --- |
| Windows ARSO | Handles eligible planned restarts only. After an unexpected reset or interrupted countdown, Windows waits for manual sign-in. |
| Credential provider (`ICredentialProviderCredential2`) | Has no interface option to require Windows to keep the desktop locked after authentication. All pre-submission checks end before handoff. |
| Undocumented `ForceAutoLockOnLogon` | Has no documented Microsoft contract and produced an unlocked `SessionFlags` reading (46 to 426 ms before the locked reading in earlier observer runs and [up to 1,663 ms in a later one](#was-the-desktop-visible-or-usable-during-the-unlocked-reading), on all four fallback boots in the clean Standard suite, and 30 ms before lock even on a manual sign-in with zero app helpers running in the [changed timestamp test](Recovery22.md#changed-winlogon-key-timestamp-before-handoff)). |
| `LockWorkStation`, `BlockInput`, `WTSDisconnectSession`, `RunLogonScriptSync` | All operate reactively or with documented limits. `Ctrl+Alt+Del` and thread exit cancel `BlockInput`. Winlogon switches desktops after 30 seconds regardless of scripts, and scheduled tasks run during logon scripts. |
| Disconnected session / RDP / UWF HORM | Windows 11 Home cannot host Remote Desktop, provides no documented API to create a disconnected interactive session before logon and lacks UWF. |

Until a supported Windows mechanism guarantees that the console stays locked from before automatic sign-in until authenticated unlock across unexpected restarts, keep the warning in [README.md](../README.md) and do not claim that continuous locking is guaranteed.

## Release criteria

1. For each supported Windows edition, build, account type and boot path, identify what keeps Windows in control of the console throughout sign-in. Explain why it still works if the app and its helpers stop. A successful request or a later lock event alone is insufficient.
2. Keep normal manual sign-in available if that protection cannot be established. In that case the app must not submit credentials, leave input blocked or start the user's apps automatically.
3. Demonstrate automatic startup after a planned restart, cold start, Fast Startup, unexpected reset and Windows stop error. Verify that the usual apps run behind the lock and that one authenticated unlock returns to the same session. A manual prompt on every unexpected reset would leave the recovery goal unmet.
4. In disposable QEMU guests, check the sign-in state, display and input independently. Include service and helper failures, a stalled sign-in, rejection and manual recovery. A visible desktop before authentication rules out the claim. So does input that reaches a user app in a way that Windows + L prevents on the same build. Missing observations leave the result open.

Use Windows + L as the comparison for input. In [our test](#can-an-ordinary-app-receive-a-key-pressed-on-the-lock-screen), a background app saw the key or click that dismissed the lock screen in both cases. That result alone does not rule out the claim. Input that reaches the focused window or a registered hotkey does. So does any part of the password reaching an app. Repeat the comparison on each supported build, because Windows can change this behaviour. This comparison covers input only. The other criteria still apply.

For the stop-error case, require a [matching Windows stop code](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) in the same capture as the lock and startup checks. In the [keyboard-initiated stop-error test (`0x000000E2`)](RestartStudy.md#forced-keyboard-stop-error-0x000000e2), automatic recovery passed `--require-stop-code 0xE2` on the first boot with both startup programs surviving one manual unlock, while strict replay still failed on an early unlocked reading (46 ms before the locked reading, on Winlogon) and a later switch to `Default` while locked. Captured frames showed the `MANUALLY_INITIATED_CRASH (0xE2)` stop screen, sign-in spinner, lock wallpaper without desktop icons or taskbar after the `Default` switch and the lock clock, with the user desktop appearing only after manual unlock. Other stop errors and continuous locking remain unverified.

## Replay of the v0.2.1 Full run

The [saved Windows 11 Home 26300.10251 run](Full21.md) passed its original recovery checks. Replaying the same logs with [the extra startup check](../tests/qemu/Suite.md#check-the-first-sign-in-readings) identified two unlocked readings and four inconclusive boots.

| Boot | Recorded evidence |
| --- | --- |
| Windows-managed restart | The first poll showed a lock. The observer missed the sign-in notification, so the state at sign-in is unknown. |
| Windows restart sign-in turned off, 95-second pause and 125-second pause | On each of these three boots, a helper had already recorded a lock notification by the time the observer logged sign-in. |
| Unexpected reset | Windows reported an unlocked session at sign-in. |
| Fast Startup | Windows reported an unlocked session at sign-in. |

These are session readings. They do not tell us whether someone saw the desktop or could use it. The replay used existing captures and did not test a new EXE.

### Did the same programs survive unlock?

Yes, in all seven Full tests that included a manual unlock. These covered a Windows-managed restart, an unexpected reset, a cold boot, Fast Startup and three pauses of 95, 125 and 240 seconds. The boot that ended in a reset had no manual unlock to check. The [development control](#normal-restart-with-the-same-service) also passed this check separately.

The [replay](../tests/qemu/Suite.md#check-the-first-sign-in-readings) matched Explorer and both test programs by session, process ID and start time. The Run and Startup programs each reported a locked launch and observed the transition to unlocked. The service saw the same Explorer process in a fresh poll after the unlock notification.

This evidence covers the two test programs. It does not show that every startup app survived or that the desktop stayed hidden. In particular, the unexpected reset and Fast Startup passed this check but failed the earlier lock check.

### Did Windows report a desktop switch before locking?

**Yes, in a separate diagnostic test that deliberately delayed locking.** We rechecked the [v0.2.1 freeze after sign-in](Full21.md). That build skipped the experimental Windows lock request and delayed both backup locks. The controller paused QEMU for 125 seconds after sign-in. This was a separate investigation outside the automated Full checks.

| Guest time | Evidence from the same boot |
| --- | --- |
| 17:55:48.122 | Windows reported an unlocked session at sign-in. |
| 17:57:53.831 | Both lock helpers and the input helper recorded the desktop switch notification. |
| 17:57:54.062 and 17:57:57.669 | The service sampled the session and still saw it unlocked. |
| 17:57:57.698 | Both lock helpers identified the input desktop as `Default`. |
| 17:57:58.414 | All three helpers recorded the lock notification. |
| 17:57:58.416 | The input helper reported that it had released input. |

The helpers recorded the two notifications **4.583 seconds apart**. The test did not measure what the display showed or whether an app received input. The interval does not measure exposure time on a normal boot.

Microsoft documents [WTS_SESSION_DESKTOP_READY](https://learn.microsoft.com/en-us/windows/win32/termserv/wm-wtssession-change) as a notification that Windows has switched to the user's desktop. Windows ignores the receiver's return value. A helper can record the switch but cannot use the message to prevent it.

The [strict replay](../tests/qemu/Suite.md#check-the-first-sign-in-readings) now flags that notification before manual input. It also checks for delayed reports from the same boot. The absence of a notification cannot establish continuous protection.

### Can a lock reading tell us what the user saw or could do?

No. In the [reset comparison](Recovery22.md#what-did-the-screen-show), the observer reported the default input desktop while the service reported a locked session. Selected QEMU frames showed the clock, wallpaper and password prompt. The captures have gaps and the host and guest clocks can differ. The frames cannot establish continuous coverage.

The [input window check](../tests/qemu/Suite.md#optional-input-window) answers a narrower question. Did one application handle a click or F6 before unlock? In an earlier test with both backup locks stopped, the answer was yes. When the backup lock ran late, the window recorded both inputs only after unlock. Neither result covers other apps or the time before the window opened.

In the [new crash test](Recovery22.md#did-the-window-see-the-first-unlocked-reading), the service and the early observer both saw the session unlocked during sign-in. The test window opened about 20 seconds after the lock notification. It received both inputs after manual unlock and neither while it was in the background. Moving that window earlier could extend the observation period. It could not establish protection before sign-in.

### Was the desktop visible or usable during the unlocked reading?

**We saw no sign of that in four unexpected resets.** On 2027-01-02 we recorded the guest's screen about every 5 ms. A probe inside the guest sampled the input desktop about every millisecond. Both used one host clock. This is a result for one guest on Windows 11 Home 26300.10251. It does not show that Windows will always behave this way.

The [diagnostic image](../tests/qemu/Suite.md#record-the-display-and-input) places a magenta window on the user's desktop before sign-in. The window counts key presses and clicks. On resets 2 and 4, the image left input unblocked and the host sent F6 and clicks for 45 seconds. The released app asks Windows to block input during every fallback sign-in.

| | Reset 1 | Reset 2 | Reset 3 | Reset 4 |
| --- | --- | --- | --- | --- |
| App's input block | On | Off | On | Off |
| Time from the first unlocked reading to the next locked reading | 153 ms | 96 ms | **1,663 ms** | 79 ms |
| Input desktop during that time | Winlogon | Winlogon | Winlogon | Winlogon |
| Longest gap between screen samples | 5.5 ms | 5.6 ms | 6.6 ms | 5.4 ms |
| What changed on screen | Sign-in spinner | Sign-in spinner | Sign-in spinner | Sign-in spinner |
| Keys and clicks sent during that time | 0 | 5 | 0 | 3 |
| Keys and clicks the window received during that time | 0 | 0 | 0 | 0 |
| Magenta window on screen before manual unlock | No | No | No | No |

The host compared every sample of the full screen with the one before. During the unlocked reading, the differences stayed inside the spinner, an area of at most 42 × 42 pixels. Until the manual unlock, the larger changes we reviewed showed the sign-in screen, the lock screen, the password prompt or a black screen. No sample was missing. Both startup programs ran behind the lock on all four resets. One manual unlock opened the session each time.

After each unlock, the window received all ten test inputs. The window also flashed ten times for 17 to 200 ms. The recording showed 6 to 8 of those flashes. Every recording missed both 17 ms flashes. A missing magenta window alone is weak evidence, so the full-screen comparison carries more weight.

The quickest test input limits the clock error to about 2 ms. On resets 3 and 4, the recorder found no guest stall over 20 ms during the unlocked reading. We added that check after reset 2.

#### Why did one unlocked reading last 1.66 seconds?

On reset 3, the service received the Windows sign-in notification about 0.03 seconds after the observer first read an unlocked session. Both lock helpers received theirs about 1.67 seconds after that reading. The observer read a locked session at about the same time. The helpers could not have shortened the delay by reacting to their notification. We have not established why it came late.

#### Did any input reach the desktop while Windows reported a lock?

**Yes, one key press on reset 1 and one on reset 4.** This happened long after the unlocked reading. The input desktop had changed to Default while Windows still reported a lock. The screen showed the lock screen. Our script pressed a key to open the password prompt, and the magenta window counted it. The input desktop then returned to Winlogon. The window received no keys while the script typed the password.

The magenta window runs as the Windows system account and asks for input in the background. The next test used an ordinary app.

#### Can an ordinary app receive a key pressed on the lock screen?

**Yes. The same happens after Windows + L.** On 2027-01-02 we ran a [test app](../tests/qemu/Suite.md#check-whether-an-ordinary-app-receives-input) from the Startup folder on the same Windows build in QEMU. It ran as the signed-in user without administrator rights. We sent F6, F7, the space bar or a click while the lock screen was visible and the input desktop was Default.

| How the app listened | After an unexpected reset | After Windows + L | Unlocked |
| --- | --- | --- | --- |
| Keyboard or mouse hook | 8 of 8 | 6 of 6 | Clicks only, 3 of 12 inputs |
| Background raw input | 8 of 8 | 6 of 6 | 9 of 12 |
| Polling the key state | 7 of 8 | 5 of 6 | 12 of 12 |
| Window with focus | 0 of 8 | 0 of 6 | 9 of 12 |
| F7 registered as a hotkey | 0 of 2 | 0 of 1 | 3 of 3 |

The inputs after a reset come from two boots. On a third boot, the input desktop stayed on Winlogon until the manual unlock, so we sent no test input there. The Windows + L results come from all three boots. F7 goes to the hotkey instead of the focused window when Windows is unlocked. We have not established why the keyboard hook missed keys while the app had focus.

An app that already runs in the session can see the key or click that dismisses the lock screen. In this test, Windows withheld that input from the focused window and from the hotkey. We typed the password nine times at the password prompt. The app counts every other key without naming it, and that count did not rise while we typed.

These results show normal Windows behaviour on this build. They do not show a leak that our sign-in adds. A program that listens this way can still act on the key. The [release criteria](#release-criteria) now use Windows + L as the standard for input. Automatic sign-in matched it in this test.

#### Why does a cold boot sometimes stop at manual sign-in?

Two of the three cold boots that we could check after enrolment stopped at the password prompt. The third signed in automatically. All the unexpected resets in both tests signed in. Stopping is safe but misses the recovery goal.

| Cold boot | Result | Reason in the log |
| --- | --- | --- |
| Before the display test | Manual sign-in | `boot_marker=unattributed` |
| First key test attempt | Manual sign-in | `boot_marker=restart_check_failed` |
| Third key test attempt | Automatic sign-in | None |

The app reads the newest Windows boot record twice at startup. If Windows has not written the record for this boot yet, the app sees the previous boot and treats it as already used. If the new record arrives between the two reads, the record numbers differ and the check fails. Either case would match one of the refusals. The app's existing retry covers Windows Event Log errors, not an old record. We have not confirmed this cause.

### What do these results change?

Keep the warning. A successful input check cannot replace a Windows guarantee that the user desktop stays inaccessible from before sign-in until authenticated unlock.
