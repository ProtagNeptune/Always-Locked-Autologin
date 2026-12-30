# QEMU checks for the upgrade and recovery changes

On 2026-12-30 we tested the Windows app from `079c3d8` and the revisions in `c2b2447`. We used one disposable Windows 11 Home guest at a time. The guest ran build 26300.10251 with a local administrator and no network connection.

For `079c3d8` we rebuilt the managed components and reused two unchanged native components from the earlier EXE. For `c2b2447` we rebuilt both native and managed components. We used the guest test script and extra lab-only checks. The installer, service, credential provider and helpers had no test code added. We simulated Windows updates by changing the version the app remembered. We did not install a Windows update or test a Microsoft account.

[Guest procedures](../tests/qemu/README.md#trial-upgrade-and-removal-checks)

## Follow-up checks

These checks cover `c2b2447` after Prime Council round 5. The remaining sections describe the earlier build.

After round 4 we rebuilt the Windows manager and test media. All 22 Python tests passed. We also compiled [18 history checks](../tests/RestartHistory.cs) with [RestartSignOn.cs](../src/managed/RestartSignOn.cs) and ran them with synthetic records. All passed. They cover loss of the newer record before either password check. They do not exercise the Windows event reader.

### Updating matching files

We left `Helper.exe.new` beside the installed helper. All four components already matched the EXE. **Update app** accepted a blank password and removed the spare file. The saved password file kept its timestamp. The account kept its Windows restart sign-in preference. Reopening the EXE showed **Save changes**.

### Pausing QEMU during sign-in

Windows handled the prepared restart. The service recorded decision 320. Explorer and both startup probes ran while locked. The app did not submit a password.

We turned off Windows restart sign-in for the guest account and simulated a minor revision. We set QEMU to pause for 52 seconds after submission and before the sign-in notification. The host logged 53 seconds between stop and resume at whole-second precision.

The same input helper reported a 57.58-second hold. It counted 51.97 seconds as a stall. It confirmed the lock and released input 3 milliseconds later. Windows took 3.047 seconds from sign-in to lock. Explorer started 4.585 seconds after the lock. Both startup probes reported a locked session. The isolated log passed `scripts/lab.ps1 verify --paused-boot <log>`.

### Manual recovery

We changed the guest account password without updating the app. Windows rejected the stored password. The helper cancelled the block after 203 milliseconds. We dismissed the error, chose the Windows password option and reached Explorer with the new password. Both lock helpers identified a manual sign-in.

In another disposable copy, we paused QEMU for 95 seconds after submission. The helper could not run during the pause. It reported a timeout on resume and released input after 95.56 seconds in total. Windows reported sign-in 0.483 seconds after release and confirmed the lock 3.626 seconds after sign-in. Explorer started 0.290 seconds after the lock.

This leaves **4.109 seconds between input release and lock confirmation**. We did not test which actions a person could perform during that interval. We did not force a separate 30-second timeout without a pause on this build.

### Windows log rollover

After the pause test, we started the guest ten times with Windows restart sign-in off. We used the same installation, including a disposable copy for the last two boots. All ten boots had two service approvals, one password submission and a lock before Explorer. The lock took 0.555 to 1.398 seconds after sign-in.

Nine boots passed the full checks for input and startup. On the first boot the Run probe reported a locked session. We restarted before the Startup folder probe reported, so that result is incomplete.

Windows retained record 483 of event 320 through the first six normal boots. On boot 7 the oldest remaining record was 505. The service saved the original event and the [later record](Security.md#how-the-app-detects-a-prepared-restart) numbered 1020. Both service checks approved sign-in. The session locked in 0.555 seconds. On boot 8 the service used the new empty baseline and the session locked in 1.398 seconds. Both startup probes ran while locked on both boots.

We checked the Windows event query inside the guest and inspected the saved decisions and service replies. The standard `--every-boot` test expects the original event to remain. This run confirms that rollover occurred in the new test. It cannot establish why the earlier build missed two sign-ins.

## Updating the app

| Check | Result |
| --- | --- |
| Upgrade an active installation from `e77b1f5` | **Update app** accepted a blank password. The four installed files matched the new EXE. The password file kept its timestamp. The major build setting and the account's Windows restart sign-in preference stayed the same. |
| Open the current EXE again | The button read **Save changes**. |
| Prepared restart | Windows recorded event 320. Explorer and both startup probes ran in the locked session. The app did not submit a password. |
| Turn off Windows restart sign-in and simulate a minor revision | The preference stayed off. The app signed in and locked the session in 2.685 seconds. |
| Simulate a major build change with Windows restart sign-in | The app paused. Windows started a locked session. We shut down from the password screen before unlocking. The warning appeared after the next unlock and again after a full shutdown and manual sign-in. |
| Change settings after a pause | Disable, a new one-boot trial, recurring sign-in and password replacement all worked. Automatic removal restored the prior settings. A new installation left an unrelated folder alone. |
| Simulate a major build change with Windows restart sign-in off | Windows waited for the password. The warning appeared after manual sign-in. |

## Boot reliability

We timed the interval between the Windows session logon and lock notifications. The input helper reports when it blocks and releases input. Two small programs checked whether Windows was locked at startup. One ran from the Run registry key and the other from the Startup folder. These observations cannot rule out every gap in input protection.

A separate full power-on locked in 1.256 seconds. We reset the guest while it was locked. Windows recorded an unexpected shutdown and locked the new session in 1.326 seconds. A second reset after both probes started led to Windows diagnostics before sign-in. We kept Windows recovery enabled.

### Ten normal boots on one installation

Windows restart sign-in was off. We used the same installation for three power-ons and seven restarts. Eight boots signed in automatically and locked. Two required a password. Seven passed all the checks for input blocking and startup.

| Boot | Time from sign-in to lock | Result |
| --- | ---: | --- |
| 1 | 1.050 s | Passed |
| 2 | 1.054 s | Passed |
| 3 | 1.222 s | Passed |
| 4 | 1.416 s | Passed |
| 5 | 1.276 s | Passed |
| 6 | 1.208 s | Passed |
| 7 | n/a | Manual sign-in |
| 8 | n/a | Manual sign-in |
| 9 | 1.067 s | Passed |
| 10 | 2.952 s | Input block expired before sign-in |

On each passing boot, the same helper reported blocking input before password submission and releasing it after detecting the lock. Both probes started while locked.

On boot 10 the host paused QEMU for disk load after the app submitted the password. The helper reported a timeout and released input before the sign-in notification. Windows still locked before Explorer and both probes started. This test shows a limit of the input block. It does not measure typical lock time on a physical computer.

### Two missed sign-ins

On boots 7 and 8, the app left Windows at the password prompt. The provider reported `watch_ok=0` and `service_timeout=1`. It neither blocked input nor submitted a password. Manual sign-in worked both times. Both startup probes first appeared after manual sign-in.

The observer saw the same Windows restart sign-in event on boots 1 to 6. It could no longer find that event on boot 7. The service had authorised fallback for that boot, but the provider did not receive approval. The log does not say which check prevented sign-in.

On boot 8 the service saved an empty history and decision `-1`. The app skips automatic sign-in when it cannot account for a change in restart history. Boot 9 worked with the history still empty. We did not change the app settings or replace the password between boots.

## Recovery checks

| Guest test | What happened |
| --- | --- |
| Fast Startup with Windows restart sign-in off | The app locked in 3.784 seconds. Both probes ran while locked. The guest confirmed a new type 1 boot. |
| Change the account password outside the app | Windows rejected the old password once. The helper released input 4 ms after the rejection. We selected the password option and signed in with the new password. The following boot skipped the saved password. |
| Disable the LSA Operational log | The app waited for manual sign-in. It did not ask us to finish removal. **Save changes** turned the log back on with the password field blank. |
| Change the trial's saved boot time by one second | The saved event number still matched the original event. The app skipped sign-in, ended the trial and removed the saved password. |
| Pause a trial during a prepared restart | Windows signed in and locked. Both probes ran before unlock. The warning appeared after unlock. The trial ended and the password file was gone. |
| Hold the trial password file open during a pause | A guest administrator could not open the file for reading. A temporary system task held it open without reading the contents. The service ended the trial. It removed the file on the next service start after the handle closed. |
| Update while the previous warning was open | We entered the password to resume. All four installed files matched the new EXE. The warning closed and reopening the manager showed **Save changes**. |
| Leave a stale `Helper.exe.new` | If the installed helper already matched, the spare file remained. When we simulated an incomplete helper, the app replaced it and removed the spare file. |
| Add a read permission to the private folder | **Disable** removed the password. We enabled sign-in again, changed the permission again and uninstalled. The original settings returned and Windows restart sign-in was off. |
| Put an unrelated file in the private folder | Removal preserved the file and deleted the password. Windows restart sign-in stayed on until we moved the unrelated file out and completed removal. This also worked when the first attempt used the older EXE. |
| Redirect the private folder | The app refused removal. The unrelated target stayed intact. We restored the original folder and completed removal. |
| Remove a damaged copy in Safe Mode | We changed the private folder permissions and removed the helper and primary account identifier. The EXE offered only **Uninstall**. After removal, a normal boot confirmed the original settings, Windows restart sign-in off and no retired app files. |
