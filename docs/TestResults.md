# Windows 11 Home test results

## Encrypted password tests on 2026-12-27

We used an offline QEMU guest running Windows 11 Home build 26300.10251 with two virtual CPUs, 1536 MiB of memory and no virtual TPM. The local account was a standard user. The app was T3 Code Beta 0.1.18 with no user profile or provider accounts from the host. A window shows that the app started. We did not test a live thread.

The setup image contained five executables, the credential provider and a script. We repackaged the six binaries with the current script template and compared the images byte for byte. They matched. The test controller generated the disposable account password after the build. The guest service encrypted it under LocalSystem, read it back and compared the result with the original. Setup registered the provider after that check. We detached the setup and app drives before the first boot.

The first setup run ended when the host test controller exited before power-on. We discarded that run and repeated setup on a fresh writable copy. The following observations come from the second copy.

### Password alone

On the first full boot, the provider reported a successful load and submitted one credential. Windows reported a session for the test account and a lock 4.064 seconds later. The T3 Code window appeared 106.503 seconds after the lock. Windows denied the standard account read and write access to the encrypted file. The account could not decrypt the separate test byte. We then unlocked with the disposable password.

The strict log check marked this run incomplete. The trace lacked the provider’s authentication result, as on the first boot of the previous build. We kept that requirement.

### Password for automatic sign-in and Windows Hello PIN for unlock

We set up a separate PIN in Windows Settings for the same local account. The prototype continued to use the protected password. Windows handled PIN setup and verification.

We requested a hybrid shutdown from the desktop and powered the guest on. Windows logged a type 1 boot with record 817. The input helper reported blocking input 6 ms before the provider submitted the password. Windows reported a lock 7.213 seconds after sign-in. The helper reported the lock before releasing input.

Explorer started 8.319 seconds after the lock. The monitor detected a T3 Code window 136.897 seconds after the lock. Windows offered the PIN by default. Entering the PIN unlocked the same session. The log passed with `--require-hybrid --require-vault --require-app`. We checked the PIN prompt and the subsequent unlock separately.

We reset QEMU while the session was unlocked and T3 Code was running. Windows logged events 41 and 6008 and a type 0 boot. This simulated an unexpected reset. We did not trigger a kernel crash.

The provider loaded the protected password again. The helper reported blocking input 24 ms before submission. Windows reported a lock 5.888 seconds after sign-in. Explorer started 7.956 seconds after the lock and the T3 Code window appeared 110.534 seconds after the lock. The storage and app checks passed on both boots with the PIN configured.

After the reset, Windows again offered PIN unlock. The host test controller stopped QEMU during PIN entry after it could not read its command file. That run provides no evidence of a successful unlock after reset.

### Repeat without the app package

We fixed the controller and used a fresh writable copy, the same provider and both startup probes. We left the T3 Code package out of this repeat. The full boot passed the storage and startup checks with a lock after 4.316 seconds. We unlocked with the local password and configured a separate PIN.

We reset QEMU again. Windows logged events 41 and 6008, accepted the automatic password sign-in and reported a lock after 3.321 seconds. The helper reported blocking input 33 ms before submission. Both startup probes ran while locked. The log passed with `--require-vault`. We entered the PIN and Windows reported an unlock in the same session.

### Missing file and manual recovery

We signed out, used the guest administrator to rename the storage folder and restarted Windows. The same provider process reported `vault_ready=0` and `cancelled=1`. The console stayed empty for over a minute. We saw no input block, password submission or automatic session on that boot.

The provider initially suggested the Windows password option. After the lock screen returned, we selected the standard account and Windows offered its PIN. The PIN signed us in. The watchdog and sign-in script recorded a manual sign-in and Explorer started. This test covered a missing file. We did not change the account password or test a damaged file.

The test controller found no copy of the repeat account password in ASCII or UTF-16LE in the setup image or the checked host logs. This check excluded guest disk contents, memory, screenshots and the app archive. We discarded the writable disks and checked the clean base image with `qemu-img check`.

## Previous Fast Startup build on 2026-12-27

The test used Windows 11 Home build 26300.10251 in offline QEMU with WHPX acceleration, two virtual CPUs and 1536 MiB of memory. The guest ran the image built by the repository scripts. It used the same writable disk, firmware and local account throughout this sequence. The guest kept Fast Startup on. Setup disabled Windows automatic restart sign-on in the guest.

| Boot | Sign-in to lock | Lock to Explorer | Lock to T3 Code process | Lock to T3 Code window |
| --- | ---: | ---: | ---: | ---: |
| First full boot | 4.554 s | 6.754 s | 97.934 s | 115.507 s |
| Menu shutdown after sign-out | 4.552 s | 8.494 s | 97.355 s | 109.896 s |
| Hybrid shutdown from the desktop | 2.811 s | 6.036 s | 56.144 s | 65.819 s |
| Restart | 5.367 s | 4.557 s | 66.240 s | 87.215 s |
| QEMU reset while locked | 2.110 s | 6.992 s | 46.963 s | 59.466 s |
| Power-on after full shutdown | 1.745 s | 6.253 s | 44.246 s | 53.695 s |

Windows created the profile on the first full boot. The log shows one credential submission, a session for the test account and a confirmed lock. Both startup probes and the T3 Code window appeared while locked. The provider trace and the serial log both lacked the authentication result. The checker marked that run incomplete.

The tester signed out. The provider waited 250 ms and declined another automatic sign-in. The host paused the VM for memory pressure at the signed-out screen. The tester then chose Shut down from the sign-in screen. After power-on, Windows recorded Kernel-Boot event 27 with record 809, up from 723. Type 1 indicated Fast Startup. The provider waited 735 ms for the watchdog. A manual unlock followed by Windows+L left the password prompt in place.

The tester unlocked the guest and ran `shutdown /s /hybrid /t 0`. Windows logged another type 1 boot with record 831. The provider waited 2422 ms for this request. The service cleared the old helper flags before the provider started the new helpers.

The tester then restarted the guest. After the T3 Code window appeared, the tester reset QEMU while the session was locked. Windows logged events 41 and 6008 on the next boot. This simulated a hardware reset. It did not trigger a Windows kernel crash.

The tester then used `shutdown /s /t 0` and powered the guest on. Windows logged a type 0 boot. This repeat full boot included the authentication result. The checker passed the last five runs. Both Fast Startup runs also passed with `--require-hybrid`.

### Input observations

The helper reported a successful input block 10 ms before submission on the first full boot. The intervals were 4 ms and 11 ms on the two Fast Startup boots. The intervals were 23 ms for restart, 211 ms for reset and 8 ms for the final power-on. On each boot, the same helper reported a lock before releasing input. The [security limits](Security.md) explain how Windows can release it early.

On the second hybrid boot, QEMU sent Ctrl+Shift+Esc nine times between the input report and receipt of the lock notification. The monitor sampled no Task Manager process before unlock. After the tester unlocked the session, one more press opened Task Manager. The monitor saw that process. The host received the serial notifications with a delay. Some presses may have reached Windows after the lock.

After the QEMU reset, the test sent six Windows+R presses and five clicks. Both startup probes reported no Run window. The guest showed the password prompt. After unlock, Windows+R opened Run. This test had no click counter. It cannot establish how many mouse clicks Windows blocked.

The observer sometimes reported the Windows desktop named `Default` while the session state still read locked. The reset captures from that period showed the Windows background and lock screen. A desktop name alone cannot establish whether a user could interact with an app.

## First repository test on 2026-12-27

The first revision checked for Fast Startup independently of the sign-in provider. The test used a new writable copy of the clean Home disk and media from the repository build.

The first full boot passed. The input helper reported a block 3 ms before submission. Windows reported a lock 4.949 seconds after sign-in. The monitor detected a T3 Code window 111.688 seconds after the lock. Windows+L and sign-out both left Windows at the password prompt.

After a menu shutdown, the watchdog read Kernel-Boot event 27 with record 806 and type 1. The provider reported no offer at 16:55:31.987. The watchdog logged its reset at 16:55:32.163, 176 ms later. The console stayed signed out. This timing led to the request and response check in the revised build.

## Original lab tests on 2026-12-27

The test used one offline QEMU guest with WHPX acceleration, two virtual CPUs and 1536 MiB of memory. Windows 11 Home build 26300.10251 used a local standard account. Windows automatic restart sign-on was off. The test kept the writable disk, firmware and account between boots. The setup media stayed detached.

| Boot | Sign-in to lock | Lock to Explorer | Lock to T3 Code process | Lock to T3 Code window |
| --- | ---: | ---: | ---: | ---: |
| First power-on | 7.462 s | 5.992 s | 93.344 s | 104.017 s |
| Normal restart | 2.364 s | 4.540 s | 96.008 s | 109.433 s |
| Unexpected reset | 1.511 s | 7.870 s | 82.864 s | 95.602 s |
| Menu shutdown with Fast Startup on | No sign-in | No Explorer | No app | No window |
| Menu shutdown with Fast Startup off | 3.234 s | 6.071 s | 53.438 s | 63.691 s |

The first boot followed a full shutdown and created the profile. The host paused the VM for memory pressure before this sign-in. The next boot followed a Windows restart. QEMU then reset while the session was locked and T3 Code was open. Windows recorded events 41 and 6008 on the next boot. This simulates a hardware reset. The test did not trigger a Windows kernel crash.

The monitor measured the time between the Windows session logon and lock notifications. It compared process start times with the lock notification time. The Startup probe polled for a T3 Code main window every two seconds. Notification delay, polling and VM load affect the measurements.

The [log checker](../scripts/verify_boots.py) saw both the registry Run probe and the Startup folder probe while locked. It also saw T3 Code Beta 0.1.18 running with a main window before unlock on all four full boots. The test used a shortcut to the guest installation. The VM had no real provider sessions, so these results cover app startup. They do not measure recovery of a live thread.

The VM ran the lab build prepared during the initial import. The repository tests above used separate writable disks.

## Manual lock, sign-out and Fast Startup

Windows+L brought back the password prompt. The provider did not offer another automatic sign-in. A manual unlock succeeded. Signing out then left Windows at the sign-in screen without a new automatic sign-in.

The tester chose Shut down from the sign-in screen. With Fast Startup on, Windows recorded Kernel-Boot event 27 with type 0x1. The monitor resumed in the same session and the provider logged `offer=0`. The user field remained empty for more than a minute. The tester then signed in manually as the setup administrator to inspect the event log.

The tester disabled Fast Startup inside the guest, signed out and used the same menu again. Windows recorded type 0x0 and signed in the test account. The last manual account differed between the two runs. The tests used the same disk and provider.

The [volatile key](Security.md#boot-boundaries) that limits sign-in attempts can survive a hybrid shutdown. The observed behaviour matches that limitation. The test did not inspect the key during resume.

## Earlier tests on separate disk copies

An earlier version used a fresh overlay for each test. The tests below cover that version. The current build does not include those failure controls.

| Condition | Sign-in to lock | Observations |
| --- | ---: | --- |
| Normal startup | 1.178 s | T3 Code started while locked. |
| Seven Ctrl+Shift+Esc presses | 1.437 s | No Task Manager process appeared in the samples. |
| Four Windows+R presses and three clicks | 1.431 s | No Run window or counted click appeared. The button was ready for the last click. |
| Both lock helpers exited | 7.307 s | The sign-in script requested the lock. |
| Input helper exited | 1.640 s | The lock succeeded. The input block could end before the lock. |
| Ctrl+Alt+Del | 1.606 s | The password prompt appeared. The subsequent input release call returned false. |
| Both lock helpers exited and 32 Ctrl+Shift+Esc presses | 7.463 s | The backup requested the lock. The monitor saw no Task Manager. |

The manual controls opened Task Manager and Run after unlock. The button then counted a click. No sample establishes continuous protection. See the [security limits](Security.md).
