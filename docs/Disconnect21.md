# Can Windows protect the session without closing apps?

**Windows preserved the session in some tests.** In the original experiment, Windows disconnected the unlocked session and required the test account's password to return. The same window was still running. Disconnecting did not erase the time the session spent unlocked. In [two later tests without the usual wait](Recovery22.md#what-the-timings-mean), Windows signed the user out on one boot.

## Recovery in v0.2.1

The app still asks Windows to lock and keeps the backup lock helpers. The [watchdog](../src/managed/Watch.cs) now tries to preserve running apps when the lock takes too long.

1. After 10 seconds, the watchdog checks that the original automatic session is still active, unlocked and on the local console. It asks Windows to disconnect that session.
2. The watchdog keeps checking the original session number. Windows can move the console to a new session. A disconnect alone does not confirm a lock.
3. If the original session remains active and unlocked on the console, the watchdog can request sign-out after another 3 seconds. It checks the account, automatic sign-in marker and current state again before acting. A missing reading does not count as an unlocked desktop.

The [sign-in script](../src/native/Entry.c) has its own backup timer. It can try a disconnect after 20 seconds and consider sign-out 3 seconds later. Each timer starts when its component starts tracking the session. A pause can extend the wait. Signing out closes apps and can lose unsaved work.

These are recovery measures. They cannot guarantee continuous protection. See the [remaining test plan](../tests/qemu/Suite.md#continuous-lock-goal-for-v021).

## What changed after the first tests?

The script used to wait indefinitely if the watchdog stopped and Windows locked the session without disconnecting it. It now lets startup continue after one second of locked readings on the original active console. It measures the interval from the completion of the first locked reading. A missing reading, a console change or a gap longer than one second between completed readings restarts that check. The script can also finish when Windows reports a disconnected, locked session or the watchdog confirms protection.

The watchdog recognises a Windows unlock notification even if it missed the lock reading. A restarted watchdog needs a new readiness exchange or automatic sign-in event before it can act. It cannot take over an existing session just because the automatic sign-in marker remains.

If you unlock before the script finishes its one-second check, the script can recognise your return even without the watchdog. It must first observe a lock on the active console or a disconnection. It then needs an unlock notification for its own session and a current reading that shows the session active and unlocked on the console. If registration fails or the script misses the transition, it keeps polling and may ask Windows to lock again.

Both components cancel an old sign-out deadline if they observe a console switch, disconnection or lock on the active console. This includes changes seen only in the final check before a request. If recovery is still necessary when the original session returns, the app waits a full interval and tries a new disconnect first.

The three-second wait starts when the disconnect call returns. The watchdog records the start and return of its call. If that record changes by the script's deadline, the script waits another 3 seconds. It still has to request its own disconnect before it can request sign-out.

These checks cannot prevent every race between a state reading and a Windows request. The watchdog keeps checking after Windows accepts a sign-out request and waits at least 3 seconds before retrying.

The [decision tests](../tests/SessionRecoveryTests.cs) cover the watchdog's reconnect and retry deadlines with simulated readings. The [QEMU plan](../tests/qemu/Suite.md#continuous-lock-goal-for-v021) also covers cases outside the focused checks below.

## Five recovery tests on Windows 11 Home

On 2026-12-31 we ran five diagnostic boots based on `9ecc354` in offline QEMU guests running Windows 11 Home 26300.10251. Each boot used its own disposable disk. We turned off Windows restart sign-in for the guest account, skipped the experimental Windows lock request and stopped both lock helpers to isolate recovery. A scheduled test program stood in for the user's app.

| Case | What we observed |
| --- | --- |
| Watchdog stopped, first reading delayed by 900 ms | The script let startup continue 1.009 s after the first completed locked reading. The scheduled task, Run entry and Startup shortcut all reported a locked session. One unlock returned to the same desktop. Restarting the watchdog left the same Explorer process running without another lock or sign-out. |
| Unlock while the script was waiting | We extended the one-second check to 60 s. The script received the unlock notification and exited. Windows reported no second lock over the next 26 s. |
| Slow rejection, then a console switch at the final check | The watchdog selected sign-out 3.144 s after a simulated rejection. A simulated console change cancelled it. The watchdog waited 10.265 s before trying a real disconnect. Windows confirmed the lock. All three startup programs ran while locked. The password reopened the original session. |
| Slow rejection with the watchdog stopped | The script requested sign-out 3.068 s after the simulated rejection. Windows confirmed sign-out another 4.733 s later. The scheduled program had already started in the unlocked session, 875 ms before the request. |
| Overlapping timers and reconnect | The script waited 3.048 s after observing the watchdog's request and another 3.003 s after observing its completion. The watchdog stopped after the simulated rejection. The script disconnected the session. Windows confirmed the lock, but the scheduled program had started 1.900 s before the lock notification. We withheld the disconnected lock reading from the script to keep it waiting. It recognised the unlock and exited on return to the same session. |

These are individual guest log intervals. The host paused some guests to limit disk load, including during the extended unlock test and before reconnect. The pauses did not span the reported disconnect or sign-out grace periods. The first reconnect attempt in the overlap test timed out. After the pause, we verified the password prompt and retried.

The extended wait tested event order. A [later diagnostic test](Recovery22.md#unlocking-during-the-one-second-check) paused the script for 20 seconds before the normal one-second check. The unlock occurred during that check. The two unlocked launches show why the warning remains. We did not test keyboard or mouse access during those intervals. These diagnostic builds do not verify the release EXE.

## Tests of the first disconnect implementation

We tested a diagnostic build on Windows 11 Home 26300.10251 in offline QEMU guests. Each boot used a separate copy of the enrolled guest. We skipped the experimental Windows lock request, stopped both backup lock helpers and turned off ARSO for the test account.

- **Watchdog alone.** The input blocker exited about 3.5 seconds after sign-in. The sign-in script did not request a lock. At about 10 seconds, the watchdog requested a disconnect. Windows reported the original session disconnected and locked. A scheduled test app started in that session at about 40 seconds. After password entry, the same test window received a click and F6. Windows recorded an unlock and no second sign-in.
- **Simulated rejection.** A test switch returned failure instead of calling Windows. The session stayed active and unlocked. The watchdog requested sign-out about 3 seconds later. Windows confirmed sign-out about 17 seconds after sign-in.
- **Backup script alone.** We stopped the watchdog and input blocker and suppressed the script's normal lock requests. The script disconnected the session about 20 seconds after it started. Windows reported a lock about 1.8 seconds later. The scheduled app started behind the lock. The script then waited for its next deadline before exiting.
- **Revised backup script.** We removed that extra wait. The script recorded a disconnected, locked session and exited in the same polling cycle. The test password reopened the same window, which received a click and F6.

**The scheduled app can start before recovery.** The host paused the revised backup test for about 34 seconds before the disconnect. On resume, the test window came to the foreground. The scheduled app reported an unlocked session about 9 seconds before Windows reported the lock. We did not test input during that interval. The pause makes this run unsuitable for measuring the normal sign-in delay.

The [decision tests](../tests/SessionRecoveryTests.cs) use synthetic session readings. They cover the deadlines, missing information, a console change and a delayed lock flag.

## Earlier experiment with the input blocker

We used diagnostic copies of commit `6b82e27` on Windows 11 Home 26300.10251 in offline QEMU guests with two virtual cores. Each test boot used a fresh disk overlay. We turned off automatic restart sign-on (ARSO) for the local test account.

To isolate the recovery paths, we skipped the experimental Windows lock request and stopped both backup lock helpers at sign-in. We set the sign-in script to start a test window and exit before it could lock. We also stopped the watchdog service except where indicated. These conditions differ from a [normal fallback boot](Protection21.md).

## What happened when the input blocker requested a disconnect?

The test blocker called `WTSDisconnectSession` about 14 seconds after sign-in. Windows had reported an unlocked session, and Explorer and the test window were already running.

| Question | Observation |
| --- | --- |
| Could Windows disconnect the local session? | Yes. Windows reported the original session disconnected and locked, then assigned the console a different session number. |
| Could someone return without a password? | Windows rejected an empty password. The correct password reconnected and unlocked the original session. We did not test Windows Hello. |
| Did the running app survive? | The window reported its status during disconnection. After reconnection, the same process received a click and F6. Windows recorded no second sign-in. |
| Could a scheduled app still start? | A task with a 30-second sign-in delay launched a test app about 43 seconds after sign-in, while the original session was disconnected and locked. |
| Could the blocker recover on its own? | Yes, in this run. The blocker saw the lock before releasing input. The watchdog and other lock helpers had exited. |

The scheduled task used the interactive account and asked Explorer to open a shortcut outside the Startup folder. This isolated the scheduled launch. We did not run T3 Code, a VPN or a real thread recovery.

## Did disconnecting and locking happen together?

In a separate boot, we let the input timer expire. The desktop appeared. The test window then called the same function from the signed-in user's session.

Windows moved the console to a different session and showed the lock screen. The original session still reported an unlocked state when it first reported disconnection. About 7.5 seconds passed between the disconnect and lock notifications. We did not observe anyone controlling the disconnected desktop during that interval.

The return value from the disconnect request alone cannot tell the app when Windows has locked. A recovery test needs to check both states for the original session.

## What if the blocker exits or someone presses Ctrl+Alt+Del?

For this sixth check we disabled the experimental disconnect and tested each interruption with and without the watchdog.

| Interruption | Watchdog running | Watchdog stopped |
| --- | --- | --- |
| Blocker exited about 3.5 seconds after sign-in | The watchdog requested sign-out at about 10 seconds. Windows confirmed sign-out at 13 seconds. | The desktop accepted a click and F6 without authentication. |
| QEMU sent Ctrl+Alt+Del shortly after sign-in | The watchdog requested sign-out at about 10 seconds. Windows confirmed sign-out at 17 seconds. | Windows showed security options. After the input timer expired, dismissing the menu exposed the desktop. The test window received a click and F6 without authentication. |

We repeated the blocker exit with the watchdog running because the host paused the first run. The table uses the uninterrupted sign-out measurement. The host also paused some other runs, including the first security menu test. These are individual observations, not timing guarantees.

### Can input return before the timer expires?

Yes. We repeated the test without the watchdog and extended the timer from 25 to 47 seconds. In the first run, the window recorded a click 59 milliseconds before timeout. F6 arrived afterward.

On the repeat, QEMU sent Ctrl+Alt+Del earlier, followed by Escape. The same window received all three clicks and all three F6 presses about 19 to 23 seconds after sign-in. The blocker was still running. Its timer expired about 47 seconds after sign-in. The host did not pause either extended run.

This agrees with [Microsoft's description of BlockInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput). Windows can restore input when the blocking thread exits or someone presses Ctrl+Alt+Del.

## What remains open

The [release tests](Full21.md#when-a-disconnect-does-not-finish) simulated a request that never completed. We have not observed Windows accepting a real disconnect request that never completes. The diagnostic tests do not establish continuous locking or show how a physical PC will behave.
