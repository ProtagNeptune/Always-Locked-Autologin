# QEMU checks for the upgrade and recovery changes

We tested the Windows app from commit `079c3d8` on 2026-12-30. We used one disposable Windows 11 Home guest at a time. The guest ran build 26300.10251 with a local administrator and no network connection.

We rebuilt the managed components and reused the two unchanged native components from the earlier EXE. We used the guest test script and extra lab-only checks. The installer, service, credential provider and helpers had no test code added. We simulated Windows updates by changing the version the app remembered. We did not install a Windows update or test a Microsoft account.

[Guest procedures](../tests/qemu/README.md#trial-upgrade-and-removal-checks)

## Follow-up checks

The results below describe the earlier build. We could not tell why the event disappeared on boot 7. The proposed change covers one possible cause. Windows can discard older records as the log fills.

After round 4 we rebuilt the Windows manager and test media. All 22 Python tests passed. We also compiled [18 history checks](../tests/RestartHistory.cs) with [RestartSignOn.cs](../src/managed/RestartSignOn.cs) and ran them with synthetic records. All passed. They cover loss of the newer record before either password check. They do not exercise the Windows event reader.

Three QEMU checks remain for the revised build.

- Verify that Windows still handles prepared restarts. On later boots, check whether [the newer record](Security.md#how-the-app-detects-a-prepared-restart) survives when Windows drops the old event. If the evidence is missing, expect manual sign-in. Inspect the records and both service replies separately. The standard `--every-boot` test expects the original event to remain.
- Pause the VM for 52 seconds after submission and before Windows reports sign-in. Run `scripts/lab.ps1 verify --paused-boot <log>` on that boot alone. Check the host pause times too. The guest log alone cannot prove what caused a delay. Test cancellation and the timeout separately.
- Leave a spare `Helper.exe.new` beside a matching helper. Check that **Update app** removes the spare file and the next launch shows **Save changes**.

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
