# Windows 11 Home test results

## Repeated boots on 2026-12-27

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

The VM ran the lab build prepared during the initial import. The repository build also produced a separate image. The test did not provision the machine a second time with that image.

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
