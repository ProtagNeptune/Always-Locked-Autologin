# Can Windows keep sign-in locked after an unexpected restart?

We tested Windows 11 Home 26300.10251 with a local account in disposable QEMU guests. Windows waited for a password after a hard reset. An experimental version of the app handled two 95-second pauses but released input too early in a longer test. **The experiment does not change v0.1.0.**

## Windows alone

We enabled Automatic Restart Sign-On (ARSO) for the account and left machine policy unchanged. The guest had no app credential provider or watch service. A separate service sampled the console session and read Windows events. We added two test programs, one to the Run key and one to the Startup folder.

| Test | What Windows did |
| --- | --- |
| Planned restart with `shutdown /g /t 3` | Windows recorded ARSO preparation in LSA event 320. Explorer was running and the session was locked at the first sample. Both test programs ran while locked. |
| QEMU reset while that session was still locked | Events 41 and 6008 confirmed an unexpected shutdown. The latest event 320 still referred to the planned restart. No user signed in during the two minutes we observed. Neither test program ran. Windows asked for a password. |

Event 320 can refer to an earlier boot. The first sample on the planned restart also cannot tell us whether the session was locked continuously.

Microsoft documents [how Windows prepares ARSO](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-) and [how to request it during shutdown](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/shutdown). We found no documented way to request the same locked sign-in after an unprepared reset. A hard reset simulates an unexpected restart. A Windows stop error could behave differently.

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
