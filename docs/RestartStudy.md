# Can Windows keep sign-in locked after an unexpected restart?

We tested Windows 11 Home 26300.10251 with a local account in disposable QEMU guests. Windows waited for a password after a hard reset. In a separate experiment, a test build handled two 95-second pauses but released input too early in a longer test.

## Windows alone

We enabled Automatic Restart Sign-On (ARSO) for the account and left machine policy unchanged. The guest had no app credential provider or watch service. A separate service sampled the console session and read Windows events. We added two test programs, one to the Run key and one to the Startup folder.

| Test | What Windows did |
| --- | --- |
| Planned restart with `shutdown /g /t 3` | Windows recorded ARSO preparation in LSA event 320. Explorer was running and the session was locked at the first sample. Both test programs ran while locked. |
| QEMU reset while that session was still locked | Events 41 and 6008 confirmed an unexpected shutdown. The latest event 320 still referred to the planned restart. No user signed in during the two minutes we observed. Neither test program ran. Windows asked for a password. |

Event 320 can refer to an earlier boot. The first sample on the planned restart also cannot tell us whether the session was locked continuously.

Microsoft documents [how Windows prepares ARSO](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-) and [how to request it during shutdown](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown). We found no documented way to request the same locked sign-in after an unprepared reset. A hard reset simulates an unexpected restart. A Windows stop error could behave differently.

### Can a startup service observe native ARSO sign-in?

**Not the initial transition.** On 2027-01-02 we tested a planned restart (`owneralways`) on a fresh Windows 11 Home 26300.10251 guest using a disposable diagnostic image (`arso117.img`, SHA-256 `264acfe6da996eebb9e948b020497ef6d25994320d923f88c882c4b692bf6175`) that adds a 5 ms Session-0 state poller to the observer service.

Windows recorded LSA event 320 at 05:37:40 and booted at 05:37:47. Windows started `userinit.exe` at 05:37:59.309, **9.1 seconds before** the `Automatic` observer service began polling at 05:38:08.475. The app provider skipped sign-in (`Trial offer=0`). Across 2,138 polls over 45 seconds (maximum loop gap 379 ms, covering Explorer starting at 05:38:08.736), every poll reported active console session 1 locked (`state=0`). Both Run and Startup programs launched while locked and kept their process identities across one manual password unlock at 05:40:14. Because Windows ARSO signed the account in before the tested `Automatic` observer service started on that boot, that service could not observe whether `SessionFlags` briefly reported unlocked during ARSO sign-in.

## Did Windows record a stop error?

**We verified automatic recovery after a forced keyboard stop error (`0x000000E2`). Other stop errors and continuous locking remain unverified.** Microsoft explains that [Kernel-Power event 41](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/event-id-41-restart) records a decimal stop code when Windows writes a bugcheck. A zero value leaves the cause open. Events 41 and 6008 alone only establish an unexpected shutdown.

### Forced keyboard stop error (`0x000000E2`)

On 2027-01-02 we tested a disposable Windows 11 Home 26300.10251 guest using the observer build with the [15-second Event Log retry](Recovery22.md#what-if-windows-event-log-is-still-starting) (`retry116.img`, SHA-256 `a9c5edbba7726dcb16f25c627a642937814ecf74f44056b29116187767210a17`) and the default service startup order. In the guest only, we enabled Microsoft's [keyboard-initiated crash](https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/forcing-a-system-crash-from-the-keyboard) (`i8042prt\Parameters\CrashOnCtrlScroll = 1`), restarted once, ran `ownercrash` (**Enable every boot** with ARSO on) and sent `Right Ctrl + Scroll Lock` twice.

Windows triggered stop code `0x000000E2` (`MANUALLY_INITIATED_CRASH`) and rebooted automatically into a new full boot (`Boot event=27 record=873 type=0`). Kernel-Power event 41 recorded decimal `BugcheckCode` `226` (`0x000000E2`), and LSA event 320 remained absent.

- **Recovery passed with `--require-stop-code 0xE2`.** Both service checks passed on the first boot after the stop error. Fallback signed in automatically (`Trial submitted=1`, `Trial native_result_absent=1`), both Run and Startup programs launched while locked, and one manual password unlock returned to the same session, Explorer process and startup processes (`errors: []`, `unlock_lead_ms: {}`, `windows_stop_code: "0x000000E2"`).
- **The strict lock check still failed.** The desktop observer sampled an unlocked session at 06:27:20.476 and a locked session at 06:27:20.522 (**46 ms** apart), with Winlogon on both sides of each query. The service sampled an unlocked session at 06:27:20.512 and a locked session at 06:27:20.588. At 06:27:36.473 the observer reported the `Default` input desktop while Windows still reported a locked session.

This confirms that a keyboard-initiated kernel stop error did not trigger Windows ARSO and that fallback recovery worked on the tested guest. It does not establish continuous locking or cover hardware or driver stop errors.

### Earlier NMI attempt

In an earlier v0.2.2 observer guest with the app installed, QEMU accepted one diagnostic interrupt request (`inject-nmi`). The guest clock advanced and Windows remained on the desktop. There was no restart in the next 82 seconds. We then deliberately reset QEMU. Only the reset produced a second boot.

* The observer found a new full boot, events 41 and 6008 and no LSA event 320. Event 41 reported `BugcheckCode` zero. The [replay check](../tests/qemu/Suite.md#crash-with-restart-sign-in-enabled) found no confirmed Windows stop code.
* The service reported error 1722 while Windows Event Log was starting. The app declined automatic sign-in. Windows waited for a password and Explorer started after one manual sign-in.

This earlier run was a refusal and manual recovery. It did not test a lock during automatic sign-in. The diagnostic image had SHA-256 `f67ed368ea90f90ed897e656ddcce08ae77251c5d012a4a94255fbd7cae99af8`.

## Can a restart countdown prepare ARSO for a crash?

**Windows waited for a password after both resets.** On 2026-12-31 we ran the three v0.2.2 tests in the order shown, using one disposable guest disk throughout. We used the Windows setup described above. We signed in manually before each request and ran the [shutdown command](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown) inside the guest. Timed restarts can close apps and discard unsaved work.

| Test | What Windows did |
| --- | --- |
| Cancel a four-minute restart | Windows accepted `/g /t 240` and then `/a`. We checked the log 15 seconds after cancellation and reset QEMU. Windows waited for a password. |
| Interrupt a four-minute restart | We reset QEMU about 34 seconds after Windows accepted `/g /t 240`, while the countdown was still running. Windows waited for a password. |
| Let a planned restart finish | Windows accepted `/g /t 10`, recorded ARSO preparation during shutdown and signed in automatically on restart. Both test programs started while locked. |

We checked the [LSA Operational log](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-#troubleshooting) before and during each countdown. We saw no events for ARSO preparation (320), cleanup (321) or preparation failure (322) at those checks.

After each hard reset, Windows logged events 41 and 6008. We found no event 320 before either reset or on the next boot. The observer reported no signed-in user for more than two minutes. Neither test program ran during that time. Both started after we signed in manually.

On the completed restart, Windows recorded event 320 after the countdown expired. The first sign-in notification already showed the session locked. Explorer started about two seconds later. The Run and Startup programs started about 25 and 30 seconds after sign-in. Both reported the unlock in the same session when we entered the password.

A QEMU reset simulates an abrupt restart. We did not trigger a Windows stop error or cut power to a physical computer. These observations cannot establish a continuous lock before the first sample. They give us no reason to rely on a pending or cancelled restart for crash recovery.

## What happens if the VM stops during sign-in?

We turned off ARSO for the guest account so the app would handle sign-in. We paused QEMU at different points after the app submitted the password. We compared the results with an [earlier test](UpgradeTests.md#manual-recovery) of the released code.

The released build sets a 90-second deadline for the input helper and a 92-second deadline for the lock helpers. A 95-second pause can exhaust both limits while none of the helpers can run.

We changed only the helper code in an experimental build based on `b9e39c0`. Each helper can extend its deadline once when all three conditions hold.

- At least 60 seconds passed between two checks.
- The helper has been running for at least 85 seconds and less than 120 seconds.
- The app marked that session for automatic sign-in and the helper can read the marker.

The input helper checks for cancellation before extending its deadline. It waits up to six more seconds and keeps its existing 30-second limit on counted time. Each check counts at most one second toward that limit. The two lock helpers get up to eight more seconds. The following tests used the experimental build except for the first row.

| Test | Result |
| --- | --- |
| [Earlier build, 95-second pause](UpgradeTests.md#manual-recovery) | The helper released input 4.109 seconds before the independent observer received the lock notification. |
| 95-second pause before the provider reported success | The helper received the lock notification, checked the session state and reported releasing input 2 ms later. The independent observer received its notification 12 ms after the release report. Both startup programs ran while locked. |
| 95-second pause after Windows accepted the password but before sign-in | The helper checked the locked state and reported release in the same millisecond. The independent observer recorded 3.538 seconds from sign-in to lock and received the lock notification 12 ms after release. Explorer started 4.870 seconds after that notification. Both startup programs ran while locked. |
| Experimental build, no pause | The observer recorded 1.871 seconds from sign-in to lock. The helper reported release 51 ms after that lock notification. Both startup programs ran while locked. |
| 125-second pause before the provider reported a result | The helper timed out on resume. The console stayed empty for over a minute and Windows accepted input at the password prompt. |
| 125-second pause just after sign-in | The helper timed out. The observer still saw an unlocked session 1.255 seconds after release. It recorded the lock 4.523 seconds after release, followed by sign-out. We saw no Explorer or startup programs. |
| Saved password no longer valid | The helper cancelled and reported release 16 ms after the provider reported rejection. We used the keyboard and mouse to select Windows password sign-in. The new password opened the desktop. Both lock helpers recognised the manual sign-in and stepped aside. |

Each row describes one run. We set the pause duration in QEMU. The host logged 95 and 97 seconds for the two shorter pauses and 126 and 127 seconds for the longer ones. The second long pause shows why we cannot rely on Windows to fall back to manual sign-in every time.

## What the timings mean

The independent observer recorded 2.842 seconds between sign-in and lock in the first 95-second experiment. The helper and observer receive notifications separately. The 12 ms difference between their records does not establish when someone could use the keyboard or mouse. These events cannot prove continuous input protection.

[LockWorkStation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) requires a signed-in user and can return before the lock completes. Windows can also [restore input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) if the blocking thread exits or someone presses Ctrl+Alt+Del. Waiting longer can help after a stall. It cannot guarantee that the session stays locked throughout sign-in.
