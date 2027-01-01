# Can the app start the usual programs behind a lock?

**An immediate disconnect did not reliably preserve the session.** Windows signed the user out on one boot and kept the session on another. Waiting for the sign-in script also did not delay every startup program.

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

## What these tests cannot show

We ran each case once or twice. These diagnostic builds do not verify the release EXE or establish a failure rate. The tests did not measure desktop visibility or input delivery during the unlocked readings. They do not establish continuous locking. We did not test Windows Hello, a Microsoft account or a physical PC.
