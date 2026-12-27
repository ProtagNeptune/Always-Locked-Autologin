# Sign-in failure and recovery tests

We tested commit `71d8b11` on 2026-12-27, then tested the input cancellation change separately. The offline QEMU guest ran Windows 11 Home build 26300.10251 with two virtual CPUs and 1536 MiB of memory. We used disposable local accounts and the two startup probes. We left out T3 Code, Windows Hello and Microsoft accounts.

We built the setup media from the repository. The test harness recorded the original settings and delayed creation of the activation marker until each test. Each case used a separate writable disk. The interrupted setup used a separate copy of the clean image. All changes to Windows took place inside QEMU.

## 1. Change the password

The guest administrator changed the test account password. We left the encrypted file in place and restarted Windows. The provider submitted the previous password once. Windows rejected it 66 ms after submission.

**Manual recovery worked after a 30-second input delay.** Enter and a click on OK left the error on screen. The input helper reported a timeout and released input after 30,000 ms. Enter then dismissed the error. We chose the Windows password option, entered the new password and reached Explorer. The watchdog and sign-in script recorded a manual sign-in.

The original [provider](../src/native/LabView.c) cleared the automatic session marker after rejection. The [input helper](../src/native/Helper.c) had no signal for a rejected password.

### Repeat with the cancellation signal

We rebuilt the provider and helper, verified their hashes in the guest and repeated the password change on a fresh copy. Windows rejected the stored password. The helper reported a successful release **30 ms after the provider logged the rejection**. The helper measured 359 ms from the start of the block through release. These are measurements from one run.

Enter dismissed the error about 10 seconds after rejection. We used the mouse to choose the Windows password option before the old timeout. Windows accepted the new password. Both lock helpers recognised the manual sign-in and Explorer started. We paused the VM for memory pressure after entering the new password. This pause came after the release measurement.

The repeat trace contained the rejection status and the helper’s cancellation and release records. It lacked the submission line, so we could not count submissions from that trace.

We powered off the VM abruptly and booted a copy of that disk. Windows recorded an unexpected shutdown. This trace showed **one new submission of the old password**. The provider logged rejection and the helper reported a successful release 24 ms later. The helper measured 265 ms for the full block. A click dismissed the error before the old timeout. We signed in manually with the new password and reached Explorer again. Manual sign-in did not refresh the stored password.

### Control with the correct password

We verified the same two binaries on another copy with the correct stored password. The helper reported a block 12 ms before submission. It received a lock notification, checked the state and released input without cancellation. The monitor recorded 4.777 seconds from sign-in to lock. Explorer started 9.855 seconds after the lock. The Run and Startup probes both ran while locked. Windows denied the standard account read and write access to the encrypted file. The account could not decrypt the separate test value.

The [log checker](../scripts/verify_boots.py) rejected this boot because the trace lacked the provider’s success status. The other checks passed.

### Unexpected reset with the correct password

We reset QEMU while the control session was locked. Windows recorded events 41 and 6008 on the next boot. **This boot passed the log checker with the credential checks enabled.** The trace included submission and successful authentication. The helper reported a block before submission and released input after checking the locked state. It did not receive a cancellation.

The monitor recorded 3.957 seconds from sign-in to lock. Explorer started 7.169 seconds after the lock. The Run probe reported a locked session 99.587 seconds after the lock. The Startup folder probe did the same after 159.311 seconds. Windows still displayed the password prompt. These timings describe one boot in QEMU.

## 2. Supply a damaged file

We moved the original store aside on a fresh copy. We put eight invalid bytes at the expected file path. After restart the provider recorded `vault_ready=0` and `cancelled=1`. We saw no input block or password submission. We selected the Windows password option by mouse and signed in manually. Explorer started. This covers malformed data. It does not cover every kind of damage.

## 3. Stop the watchdog after it reports readiness

We used a test copy of the watchdog that exited with code 71 immediately after publishing its readiness marker. This simulated loss of the process at a known point. The provider still submitted a password. Windows accepted it. A helper requested a lock and Windows reported the lock 3.757 seconds after sign-in. The input helper released input.

The watchdog could no longer confirm the lock. The sign-in script waited about 20 seconds and requested sign-out. Windows confirmed sign-out. We saw no Explorer process in the automatic session. We signed in manually to a new session and Explorer started.

**Manual recovery worked.** The readiness marker survived the watchdog process. Automatic sign-in proceeded without a running watchdog and the usual startup sequence did not complete.

## 4. Stop both lock helpers and the input helper

We modified the three helpers to exit with code 72 when Windows notified them of sign-in. The observer, watchdog and sign-in script kept running. All three exits appeared in the trace.

**The backup lock worked, but the input block ended early.** The sign-in script requested a lock. Windows reported the lock 7.620 seconds after the monitor received the sign-in notification. The watchdog confirmed it. Explorer started 606 ms after the lock. A screen sample before the lock showed the welcome screen.

The blocking thread had already exited. We did not test keystrokes or clicks in that interval.

## 5. Interrupt setup

We added a pause after setup created the account, saved the encrypted password and set the service to start automatically. We reset QEMU before setup registered the credential provider. Windows booted, started the watchdog and offered both accounts. We signed in with the original administrator password. The original Startup script reported a running shell.

**Access survived this interruption.** Setup left the new account and service in place. We did not test every interruption point or observe an automatic rollback.

## 6. Remove the prototype and check the original settings

We let an unmodified build sign in and lock. We unlocked the test account, signed out and signed in with the original administrator account. A lab script removed the activation marker, provider registrations, services, encrypted file, test account, profile and other setup changes. We restarted the guest and signed in with the original account again.

**All 16 recorded fields matched the baseline.** We compared both policies, the LSA log setting, the original Startup script hash, services, account, Run entry and both provider registrations. We also checked the file share, shortcut, installation folder, registry key, two sign-in scripts and their directories. Separate checks found neither the encrypted file nor the profile directory. The original Startup script later reported a running shell.

This was a one-off removal test on a known clean image. The newer [manager](Manager.md) can uninstall its own installation. We did not check for recoverable data in deleted disk blocks or other copies.

## 7. Disable automatic sign-in from recovery media

We made a writable copy of the disk from test 4. We booted into Windows Setup from the Windows 11 Enterprise LTSC 2024 DVD image with 2048 MiB of memory. We renamed the prototype’s four-byte `armed` file to `disabled` and shut down the recovery environment. We left both accounts, the encrypted file and Windows authentication settings unchanged.

We removed the DVD and booted Windows 11 Home from the virtual disk. The watchdog started. The provider reported `offer=0`. We saw no input block or password submission. Windows waited at the password prompt. We entered the test password and both the watchdog and sign-in script recorded a manual sign-in. Explorer started.

**Offline deactivation worked on this disk.** It requires access to the guest volume. It leaves the provider, services and stored password in place. We did not test an encrypted volume or a provider that crashes while Windows loads it.
