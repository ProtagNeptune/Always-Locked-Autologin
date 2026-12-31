# Can the app start the usual programs behind a lock?

**An immediate disconnect did not reliably preserve the session.** Windows signed the user out on one boot and kept the session on another. Waiting for the sign-in script also did not delay every startup program.

## Test setup

On 2026-12-31 we tested diagnostic builds based on `2823701` in QEMU. We used disposable copies of one Windows 11 Home 26300.10251 guest with a local account. We turned off Automatic Restart Sign-On (ARSO) for that account after setup so the app would handle sign-in.

An observer recorded session changes, the lock state and process start times. Test programs reported the session state at launch from the Run key, the Startup folder and a scheduled task. The task asked Explorer to open a shortcut 30 seconds after sign-in. It used the interactive account. We used a test program instead of T3 Code.

## Six checks across eight diagnostic boots

We used two boots each for immediate disconnection and quick unlock. The scheduled task comparison used a normal boot and the delayed boot from check 2. Checks 4 and 6 each used a separate boot.

| Check | What happened |
| --- | --- |
| 1. Disconnect at the first opportunity | We removed the watchdog’s 10-second wait before requesting a disconnect. Both boots started with an unlocked reading. Windows then signed the user out on one boot and locked the disconnected session on the other. |
| 2. Delay the sign-in script | After confirming protection, the script waited another 50 seconds. The scheduled program ran during that wait. The Run and Startup programs started after it. |
| 3. Start an app from a scheduled task | The scheduled program started 35.35 seconds after sign-in on a normal boot and 31.70 seconds after sign-in with the delay. It saw a locked session both times. |
| 4. Stop the service and all three helpers | Windows reported an unlocked session at sign-in. The backup script requested a lock. Windows reported the lock 4.24 seconds after sign-in, before Explorer started. All three programs ran while locked. |
| 5. Unlock promptly | One password entry unlocked the original session on both attempts. In the second test, Windows reported the unlock 349 ms into the script’s one-second check. |
| 6. Stop the service before sign-in | The app waited about 10 seconds for the service, then cancelled automatic sign-in. We saw no password submission or input block. We selected the password option and signed in manually once. All three programs ran afterwards. |

## What the timings mean

The disconnect tests, backup test and quick unlock test simulated Windows ignoring the experimental lock request. Both lock helpers exited at sign-in. In the backup and quick unlock tests, the watchdog also exited at sign-in. The input helper exited in the backup test and stayed until lock confirmation in the quick unlock test.

The watchdog reported a successful disconnect request on both attempts. Windows reported sign-out less than a second after the first sign-in. The observer saw no request from the app to sign out. No startup program reported a launch. On the second attempt, Windows reported a disconnected session before it reported a lock. All three programs ran while locked. Entering the password reconnected the original session with the same Explorer process.

During the 50-second wait, the scheduled program saw an Explorer process but no desktop shell window. It reported its launch 22.59 seconds before the wait ended. A delay in the sign-in script cannot by itself hold back that task. The task's timer does not check the lock. In [earlier recovery tests](Disconnect21.md#five-recovery-tests-on-windows-11-home), a scheduled program started while Windows still reported an unlocked session.

## Unlocking during the one-second check

On the first attempt, Windows reported an unlock 9.38 seconds after the lock. The script had already finished its check. We observed no second lock or sign-out for the next 32 seconds.

On the second attempt, we paused the script for 20 seconds after Windows locked so we could type the password before the check began. We left the one-second interval unchanged and submitted the password when the script recorded its first locked reading.

Windows reported the unlock 349 ms after that reading. The script recognised the unlock and let startup continue at 367 ms. All three programs ran in the original session. We observed no second lock or sign-out for the next 62 seconds. This test measured how the script handled the unlock. It did not measure how quickly someone could type a password.

## What these tests cannot show

The tests did not measure desktop visibility or input delivery during the unlocked readings. They do not establish continuous locking. We did not test Windows Hello, a Microsoft account or a physical PC.
