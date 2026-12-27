# Windows update and recovery tests

We tested one offline Windows 11 Home guest at a time. We used disposable local accounts, QEMU hardware acceleration, two virtual CPUs and 1,536 MiB of guest memory. We preserved the clean disks and used writable copies. The [manager exercises](../tests/qemu/README.md#manager-exercises) explain how to repeat the checks.

## A real Windows update

We installed the manager on build 26300.9457. Setup confirmed that the service was running and the guest had no NETLOGON share. We applied KB5143579 from read-only media. The update wrapper reported a missing exit code. DISM recorded that it needed a reboot. Both the Windows version dialog and the guest probe subsequently reported 26300.10251.

The service recorded a pause during servicing and on the next boot. The provider offered no automatic sign-in. We saw no input block or password submission. Windows waited for a password and showed the version-change notice when we signed in as the recovery administrator. The manager offered **Re-enable**, **Disable** and **Uninstall**.

We changed the disposable account password and re-enabled automatic sign-in through the form. On the next boot the input helper reported blocking 21 ms before submission. The session locked 4.932 seconds after sign-in. The helper reported a successful release. The logon script ran without a share, waited for confirmation and finished before the shell started. Explorer started 3.931 seconds after the lock. Both Run and Startup probes ran while locked. The standard account could neither read nor write the password file or decrypt the public test sample.

## Other update preferences

We tested these comparisons on build 26300.10251. Each case used a fresh copy. We changed only the manager's saved comparison data and preference before restarting. The Windows installation stayed the same.

| Saved comparison | Preference | Observed on restart |
| --- | --- | --- |
| Different revision | Disable on major build changes | Signed in, locked and released input before Explorer started |
| Different build | Disable on major build changes | Paused before submission |
| Different build | Continue automatically | Signed in, locked and released input before Explorer started |
| Different revision | Uninstall on version change | Removed the installation without asking for a password |
| Missing revision | Uninstall on version change | Paused and kept the installation |

After automatic removal, Fast Startup and a full restart both returned to manual sign-in. We signed in as the recovery administrator and confirmed that the baseline matched and no retired files remained. The automatic removal run crossed midnight. The test service replayed earlier trace lines with their original pre-midnight timestamps. We checked the boot boundary and timestamps directly and fixed the test service's time comparison.

## Removal and recovery

- **Two sessions.** We left the automatic session locked and signed in separately as the recovery administrator. Windows denied deletion of the loaded provider DLL. We updated the uninstaller to handle access denied and repeated the test from the same updated disk. The revised manager restored the baseline and queued one renamed file for deletion. After reboot, the test found no retired files and confirmed the baseline again.
- **Damage and interruption.** We removed the helper and primary account identifier. Windows refused an in-place write to the password file even from the elevated recovery account. To simulate damage we deleted the disposable copy and created an invalid replacement. We held a policy backup open during uninstall to interrupt restoration. The manager disarmed sign-in, removed the password and provider registration and kept its recovery journal. Reopening the manager and retrying completed removal. The original settings matched and reinstallation succeeded.
- **Safe Mode after a version mismatch.** We changed the saved revision and booted into minimal Safe Mode once. Windows required manual sign-in. The standalone EXE offered only Uninstall and accepted removal without the saved password. We restarted normally and verified that the settings matched the baseline and no retired files remained.

The baseline comparison covers policy values, service, provider and COM registrations, the lab registry key and installation directory, share presence, script assignment and directories, account identifier and common Startup file hashes. It does not compare the entire Windows installation.

## Repeated crashes

We simulated a crash by resetting the running VM without shutting Windows down. The first reset after locked Explorer startup passed. The next rapid reset led to Windows Automatic Repair before sign-in. No sign-in component could start a user session there. We kept Windows recovery enabled.

On a fresh copy we waited at least 130 seconds after observing Explorer and required the Run, Startup and storage checks before each reset. All **15 consecutive resets** passed both log checks. We counted the initial boot separately. The guest recorded 15 distinct events each for unexpected shutdown (6008) and kernel power loss (41).

| What the guest reported | Range over 15 recoveries |
| --- | --- |
| Input block before password submission | 6 to 177 ms |
| Time from sign-in to lock | 0.830 to 1.883 s |
| Time from input block to release | 1.309 to 3.527 s |
| Explorer start after the lock | 2.522 to 4.831 s |

We saw no unlocked Explorer or Task Manager in the samples. A host resource pause during recovery four occurred after lock and both startup probes. These measurements cannot establish continuous protection or rule out a visible frame. A QEMU reset also differs from a Windows bug check or physical power loss.

## Combined failures

The test service stopped the watchdog and four helper processes, including the observer, in each case. Ending the input helper early removes its protection.

| Failure point | Lock after sign-in | Result |
| --- | --- | --- |
| 41 ms after submission, before sign-in | 5.582 s | The local script requested a lock and signed out after waiting for confirmation. We could select the recovery account. |
| 102 ms after sign-in | 4.912 s | A helper had already requested a lock. The script found a locked session. Windows signed out the target account and we signed in as the recovery administrator. |

Neither run showed Explorer in the automatic session. Without the service the script could not confirm the lock, so the session did not stay alive for startup apps. The sign-in screen remained usable.

## Administrator account and T3 Code

We added the disposable test account to the local Administrators group before setup. We copied the application files for T3 Code 0.1.18.0 into the guest and created a new shortcut in the common Startup folder. We used no personal profile, provider session, Microsoft account or network.

The helper reported an input block 32 ms before submission and released input after the lock. The session locked 3.186 seconds after sign-in. Explorer started 3.885 seconds later. The guest saw a T3 Code process 159.368 seconds after lock and a window from the same process at 176.517 seconds. The host paused the VM for disk load during app startup. These times do not predict launch speed on physical hardware.

The boot passed the log checker with both `--require-app` and `--require-vault`. The unelevated app in that administrator session could neither read nor write the password file or decrypt the public sample. An administrator with elevated privileges can still recover the password. We tested the window opening behind the lock. Resuming a live thread remains untested.

## Power states

An explicit hibernation request and a separate sleep request both resulted in a type 2 resume. Each returned to the same locked session with the original Explorer process and start time. We saw no second submission or unlock. The password prompt appeared when we dismissed the lock screen.

**Ordinary sleep remains inconclusive.** The guest's power report listed hibernation and Fast Startup. It reported that graphics prevented S3 sleep. Exposing S3 and disabling S4 in QEMU produced no suspend event with the standard display adapter. On two more guest copies without that adapter, QEMU reported both SUSPEND and WAKEUP. Windows produced no further session evidence after wake with either one or two virtual CPUs. We could not verify the lock or a successful Windows resume in those cases.
