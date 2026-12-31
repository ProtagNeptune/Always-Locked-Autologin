# Can the fallback keep the desktop locked?

**The desktop accepted input without a manual unlock when several protections stopped working together.** With the usual lock mechanisms active, we saw no desktop when the same two processes exited.

## Setup

We tested diagnostic copies of commit `6b82e27` on Windows 11 Home 26300.10251 in offline QEMU guests with two virtual cores. Each boot used a fresh copy of the same installation for that build. We turned off Windows automatic restart sign-on (ARSO) for the local test account.

[Entry](../src/native/Entry.c) is the sign-in script that delays Explorer. The [watchdog](../src/managed/Watch.cs) is a service that can sign the user out if Windows does not confirm a lock. We simulated crashes by making these processes exit at specific points. We left the [input blocker](../src/native/Helper.c) running.

We compared Windows session events, process start times, screen captures and messages that a test window received. The window recorded clicks inside it and F6 presses. Entry launched the window as a separate process under the test account. The window could stay open after Entry exited. We kept the test code outside the installer that users run.

## What happened with the usual timers?

| Test | What we observed |
| --- | --- |
| All protections enabled | Windows reported a locked session at the first sign-in event. Explorer started about 10 seconds later. We saw no desktop in the sign-in captures. |
| Entry exited before its own lock check | The session was already locked when Entry exited. Explorer started while Windows still reported a lock. |
| The watchdog exited at sign-in and Entry exited before its lock check | Windows reported a lock at sign-in. Explorer started behind that lock. |

We then skipped the app's [experimental Windows lock request](WindowsLock.md) and stopped both backup lock helpers at sign-in. This let us check what the remaining protections could do.

| Test | What we observed |
| --- | --- |
| Watchdog running, Entry set to delay or exit | In both runs the watchdog requested sign-out after about 10 seconds. Windows signed out before we saw Entry run. Neither run tested an actual Entry exit. |
| Watchdog and Entry both exited | In two runs, Explorer started while Windows reported an unlocked session. The input block ended about 25 seconds after sign-in. The desktop appeared and the window received a click and F6 without a manual unlock. |

On the repeat, QEMU sent 11 clicks and 10 F6 presses before the host received the input release message. The window recorded none during that interval. The screen still showed Welcome. The host can receive a message after the event in the guest.

## What happened with longer timers?

We increased the watchdog deadline from 10 to 23 seconds in a separate diagnostic build. This gave Entry time to start. We kept the experimental request and the two backup lock helpers out of these tests.

- **Entry exited.** Explorer started about 0.5 seconds after Entry exited. Windows still reported an unlocked session. The watchdog requested sign-out about 2.5 seconds after Entry exited. Windows signed the user out. The captures showed Welcome and then Signing out.
- **Entry and the watchdog exited.** For this test we also increased the input timeout from 25 to 47 seconds after sign-in. The desktop and the test window were visible. QEMU sent 17 clicks and 17 F6 presses during the block. The window recorded none. The window lost focus partway through the test, which limits the keyboard result. After the timeout, the same window received both inputs without a manual unlock.
- **Entry delayed its lock request by 3.4 seconds.** Windows first reported an unlocked session. About 21 seconds later, Windows confirmed the lock before the blocker released input. Explorer started after that confirmation. The window recorded none of the seven clicks and six F6 presses sent before the host received the lock notification. The first automated unlock attempt timed out. After we focused the password field and tried again, Windows unlocked the same session. The same window then recorded both inputs.

## Did a scheduled shortcut run behind the lock?

We set a task to run 30 seconds after sign-in. It used the interactive account and asked Explorer to open a shortcut. We kept that shortcut outside the Startup folder to distinguish the two launches. Both shortcuts ran test programs. We did not run T3 Code or a VPN.

- On the normal fallback boot, the scheduled program reported a locked session about 35 seconds after sign-in.
- In the delayed lock test, it reported a locked session after about 45 seconds. The Startup program reported a locked session about 83 seconds later.
- When Entry and the watchdog exited in the 47-second test, the scheduled program reported an unlocked session.

These times describe individual runs. The task delay does not check the lock state.

## What this means

Delaying Explorer did not prevent Explorer from starting after Entry exited. Blocking input did not hide the desktop. Signing out ended the session and stopped its apps.

The captures can miss brief changes. The test window could record input only while it was running. These tests do not establish continuous locking or show how often a physical PC would encounter these conditions. See the [remaining test plan](../tests/qemu/Suite.md#continuous-lock-goal-for-v021).
