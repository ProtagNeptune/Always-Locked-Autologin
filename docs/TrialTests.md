# One-boot trial and recovery tests

We used disposable copies of an offline Windows 11 Home 26300.10251 guest. We ran one copy at a time with two virtual CPUs and 1,536 MiB of memory. All accounts and passwords belonged to the guest. The [QEMU guide](../tests/qemu/README.md#trial-and-recovery) describes the fixtures.

The first shutdown trial and the Safe Mode test used the initial trial build. We then improved the manager's warning for a damaged installation. We tested the revised build with T3 Code, a standalone installation and a Windows restart. The watchdog freeze used a separate test build.

## One attempt across two boots

We used **Test on next boot** with the default update preference. The manager showed **One-boot trial ready**. The first boot after shutdown passed the following checks.

| What the guest reported | Time |
| --- | --- |
| Trial recorded as spent | 646 ms before password submission |
| Keyboard and mouse block accepted | 76 ms before submission |
| Password file deletion reported | 2 ms after the provider prepared the submission |
| Windows lock notification | 3.042 seconds after sign-in |
| Explorer start | 3.362 seconds after the lock notification |

Both startup probes ran behind the lock. The storage probe could not check access to the deleted file. We verified its absence separately as the recovery administrator.

We reset QEMU while the session was locked. On the next boot the provider offered no automatic sign-in. We saw no input block, password submission or automatic session. We signed in manually as the recovery administrator. The manager showed **Trial ended**. The activation and password files were absent. We cancelled removal once and then confirmed it. The two-boot log passed the trial checker.

These observations cover the tested sequence. The session still starts unlocked. The timing of the Windows lock notification can differ from the timing seen by each helper.

## T3 Code and Windows Hello

We set up a Windows Hello PIN for a local administrator in the guest. We installed T3 Code 0.1.18.0 with a fresh profile and created a shortcut in that account's Startup folder using the app ID. We used **Install and enable** for this test. The manager took the Windows password. We entered the PIN only in Windows.

Windows reported a lock 2.223 seconds after sign-in. The input helper reported blocking input 67 ms before submission and releasing it when it detected the lock. Explorer started one T3 Code process about 101 seconds after the lock. That process started four child processes before unlock. The monitor found the app window behind the lock about 112 seconds after the lock.

We then entered the test PIN. Windows reported an unlock in the same session. The original Explorer and T3 Code processes were still running. The app opened at first-run setup. We tested the shortcut and the unlock without copying a personal profile or connecting a live thread.

## Missing backup and damaged installation

We removed one copy of the sign-in script after enabling recurring sign-in. The watchdog detected a missing file and declined the first request. The provider stopped before loading the password or blocking input. Windows initially selected the test tile. We selected the recovery account and signed in manually.

The manager still showed **Enabled** in that build. We changed its installation checks. In the next test we changed the script contents while the trial was ready. The revised manager showed **Removal needed** and prevented enabling. Restoring the original script restored the trial controls.

On the guest with the missing script we also removed the helper and primary account identifier. We booted into minimal Safe Mode and used the standalone manager on the guest disk. It offered removal alone. We confirmed removal without the automatic account password. After normal startup the recorded settings matched the baseline. The test found no pending retired files.

## Frozen watchdog

The [fault build](../scripts/build_lab.py) suspends the watchdog loop when it receives the first health request. The service has already published its process ID. The normal build excludes this test code.

We selected the trial and used a Windows restart with `shutdown /g`. The watchdog recorded the simulated freeze. The provider timed out about 3.5 seconds after it spent the trial. It reported deleting the password file. We observed no input block or password submission. After another reset, Windows showed a manual password prompt and the session monitor reported no signed-in user. That last boot lacked an explicit provider offer result.

## Standalone EXE without a serial port

We started a clean guest with no virtual serial port. We attached a read-only drive containing only the manager EXE. We created a standard local account and opened the EXE as the recovery administrator. Windows rejected the first password entry. We entered the full password again and selected **Test on next boot**. The manager confirmed that the trial was ready.

We shut down, detached the drive and started the guest again. Windows signed in the test account and reached the lock screen. We unlocked it manually and read the local trace. We also checked that only the prototype's service appeared under the lab service prefix.

The trace showed one submission, two successful service checks and successful password file deletion. The input helper reported blocking input 166 ms before submission. It received the lock notification 2.165 seconds after the sign-in notification, confirmed the locked state and released input. These times came from the helper. We had no independent session monitor or Startup probes in this test.

## Windows restart sign-on

These results cover the separate lab manager. The [Windows trial](WindowsTrial.md#planned-restarts) now leaves the ARSO policy unchanged.

We set the machine policy to allow Windows automatic restart sign-on before installation. Setup set `DisableAutomaticRestartSignOn` to 1. We tested a full shutdown and a separate restart with `shutdown /g`. Each trial produced one submission and one sign-in.

On the restart, the provider recorded the trial as spent 674 ms before submission. The input helper reported a block 114 ms before submission. Windows confirmed the lock 2.056 seconds after sign-in. Explorer started 2.974 seconds after the lock. Both startup probes ran while the session was locked.

We reset QEMU while the session was still locked. Windows recorded events 41 and 6008. The provider did not offer another automatic sign-in. We signed in manually as the recovery administrator, verified the password file was absent and uninstalled. Uninstall restored the previous policy value of 0 on both copies.

These tests verify the policy change and the observed sign-ins. They cannot establish whether Windows would have used its own automatic sign-in on either boot without the manager.
