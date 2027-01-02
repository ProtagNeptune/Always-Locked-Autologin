# 🥸 Always Locked Autologin

The goal is to **sign you in automatically once per boot** so your usual apps can start before you unlock the desktop.

For example, after a crash, Windows can sign you in and open T3 Code from the Startup folder. When you return, you unlock Windows with your password or Windows Hello PIN.

> [!WARNING]
> **The app cannot guarantee a continuous lock.** Windows can report an unlocked session during sign-in. The desktop can be visible and input can resume before the lock takes effect.

In [v0.2.0](docs/WindowsLock.md), the app asks Windows to lock the session during fallback sign-in. It keeps its own input blocker and backup locks. The Windows setting is experimental and affects the whole computer.

In the [v0.2.1 release tests](docs/Full21.md), the startup programs ran behind the lock. After a reset and on Fast Startup, the observer first saw an unlocked session. In [earlier tests](docs/Protection21.md), the desktop accepted input without a manual unlock when several protections stopped working together.

**New in v0.2.1.** If the desktop stays unlocked, the app first tries to [disconnect your session](docs/Disconnect21.md). This can keep your apps running. If the session stays active and unlocked, the app can sign you out. You may lose unsaved work.

If the monitoring service stops after sign-in, the backup script can let startup continue after one second of locked readings from Windows. It also checks for a quick manual unlock. If it misses the transition, you may need to unlock twice.

**The screen may be accessible while the app tries to recover.** A scheduled task’s timer does not check whether Windows has locked the session. A scheduled app started while Windows reported an unlocked session in [two of five earlier recovery tests](docs/Disconnect21.md#five-recovery-tests-on-windows-11-home).

In [diagnostic tests for v0.2.2](docs/Recovery22.md), the scheduled app saw a locked session on both comparison boots. Delaying the sign-in script held back the Run and Startup programs, but the scheduled app still ran during the wait.

In a [crash recovery test](docs/Recovery22.md#what-did-winlogon-record), both startup programs ran behind the lock and survived unlock. Windows had reported an unlocked session earlier during sign-in. A [follow-up test](docs/Recovery22.md#when-did-the-service-start-checking-the-session) showed why the service can miss that gap. By the time it checked the session during sign-in, Windows had already sent it a lock notification.

In a [QEMU crash test](docs/Recovery22.md#did-the-window-see-the-first-unlocked-reading), a test window received a click and F6 only after manual unlock. It opened too late to tell us whether input worked during sign-in.

The app normally waits 10 seconds before requesting a disconnect. When we removed that wait in a test build, Windows kept the session on one boot and signed the user out on the other.

If automatic sign-in stops at the password screen, wait for input to return and sign in manually. In [two v0.2.0 QEMU recovery tests](docs/Full20.md#provider-exit), input returned after about 30 seconds and one password entry was enough. In **v0.2.2**, the helpers monitor the provider process. If it exits before marking the session, they [release input, exit and remove an orphaned lock request](docs/Recovery22.md#what-if-the-credential-provider-exits-before-marking-the-session) (462 ms in one disposable QEMU test, though timing is not guaranteed). A crash later in sign-in can still cause a second lock. If that happens, enter your password again to unlock Windows.

## Why might I need to sign in manually?

In **v0.2.2**, the app checks twice that the same console is connected and locked with nobody signed in. If [Windows gives conflicting answers about who is signed in](docs/Recovery22.md#what-if-windows-reports-a-user-in-the-lock-record) or [a check expires](docs/Recovery22.md#when-does-the-second-approval-expire), the app leaves you at manual sign-in.

The app also cancels if it detects a service restart between checks, an unlocked session, a failed helper, an early release of input, an existing `ForceAutoLockOnLogon` value or another problem with its [Windows lock request](docs/WindowsLock.md).

Both lock helpers must be able to [listen for desktop switches](docs/Recovery22.md#what-if-the-desktop-switches-between-checks). If either reports a switch before the final check, the app leaves you at manual sign-in even if the sign-in screen is back. Windows can deliver that notification too late to cancel.

Before it signs you in, the app checks that it can still read the [marker that tells the helpers to lock your session](docs/Recovery22.md#what-if-the-session-marker-disappears). If that check fails, Windows waits for you to sign in.

The helpers now [wait for sign-in before accepting a lock](docs/Recovery22.md#what-if-windows-reports-a-lock-before-sign-in). Windows can report the empty sign-in screen as locked. That reading alone cannot tell us whether your session will stay locked.

If the app cancels at the final check, Windows rejects the password or [Windows resets the sign-in screen without reporting a result](docs/Recovery22.md#what-if-windows-resets-sign-in-without-reporting-a-result), the app asks the helper to [restore keyboard and mouse input before cleanup](docs/Recovery22.md#when-does-input-return-after-cancellation) and clears its automatic session marker (or marks it cancelled if [deletion fails](docs/Recovery22.md#what-if-the-provider-cannot-delete-the-session-marker-after-cancellation)) so manual sign-in stays unlocked, unless another program changed the Winlogon key (in which case Windows may still lock once more). Clearing the marker on a sign-in screen reset assumes Windows stopped authenticating. If authentication finished in the background anyway, backup locking would no longer run. You may still need to wait for Windows to show the sign-in prompt.

In the [v0.2.2 Standard QEMU suite](docs/Recovery22.md#standard-suite-on-the-v022-build) (on an earlier v0.2.2 build), all 13 recovery checks passed across prepared restart, crash reset, cold boot, Fast Startup, password change, removal and a 125-second freeze, while Windows still reported an unlocked session during startup on all four fallback boots. Quick and focused crash, cancellation, upgrade, Safe Mode and provider-exit tests cover the later v0.2.2 changes.

After a [simulated crash](docs/Recovery22.md#was-the-unlocked-session-attached-to-the-console), Windows briefly reported the session attached to the console as unlocked. [Running the VM alone](docs/Recovery22.md#did-the-unlocked-reading-recur-with-only-one-vm-running) reproduced that reading. Both startup programs ran behind the lock and survived unlock. We could not tell whether the desktop was visible or usable during sign-in.

The [QEMU checks](tests/qemu/Suite.md#check-the-first-sign-in-readings) flag a recording that loses the early observer between automatic sign-in and input release. When the lock report arrives before the sign-in report, the checks can also show [which Windows notification the service began handling first](docs/Recovery22.md#repeat-on-a-fresh-copy-of-the-same-image). The run still fails.

If either lock helper or the monitoring service reports a [session change](docs/Recovery22.md#what-if-the-session-changes-after-the-second-approval) before the final check, or the service revokes approval after a lock-policy conflict or error, the app leaves sign-in to you. A notification can still arrive too late to cancel.

In [nine resets with the updated helpers](docs/Recovery22.md#did-the-updated-helpers-still-allow-automatic-sign-in), eight stopped at earlier checks. On the one automatic sign-in, both programs started behind the lock. Two observers saw an unlocked session earlier. The [test report](tests/qemu/Suite.md#check-the-first-sign-in-readings) now shows later warnings too, including a change of input desktop while Windows reported a lock.

It [checks again just before handing sign-in to Windows](docs/Recovery22.md#what-if-a-helper-withdraws-while-the-provider-marks-the-session). In a QEMU test a helper stopped during that last step. The app returned control to the user and manual sign-in worked.

The final check also [confirms the lock request and the Windows sign-in screen](docs/Recovery22.md#what-if-the-lock-request-or-desktop-changes). If either check fails, the app leaves sign-in to you. Manual sign-in worked in both tests. In a separate crash test, both apps survived unlock, but Windows reported an unlocked session during startup and the unlock timing check failed.

In [two delay tests](docs/Recovery22.md#when-does-the-second-approval-expire), the app cancelled automatic sign-in and returned control to the keyboard and mouse. We could sign in manually both times. On a normal boot, Windows still reported an unlocked session during automatic sign-in.

If you see **Check Windows lock settings**, the app cannot confirm that your account allows locking. Setup and changes stop. If the service detects a policy conflict after setup, it pauses the app’s automatic sign-in. After correcting the policy, open the app and enter your password to enable it again.

**Windows can still sign you in after a prepared restart.** Choose **Disable** to turn off both methods and remove the saved password. The service can miss a policy change when your profile is unloaded. Even when all checks pass, Windows can unlock the session during sign-in.

In a [Windows 11 Home test](tests/qemu/README.md#account-lock-policy), the service paused automatic sign-in when a policy value had the wrong type. The pause survived removal of the value and an unexpected restart. **Disable** and **Uninstall** both worked.

The two helpers that ask Windows to lock now save their logs after they finish trying to lock. If either helper stops and the app detects this before submitting your password, Windows waits for manual sign-in. [The recovery tests](docs/Recovery22.md#lock-helpers-and-crash-recovery) explain why a running helper cannot guarantee continuous locking.

**After a crash, Windows may still ask for your password.** If Windows Event Log is still starting after a reset, the service now retries transient RPC startup errors (`1722` and `1753`) for up to 15 seconds while the console stays vacant. The provider waits up to 17 seconds for the service to publish readiness before leaving sign-in to you. If the app still cannot verify the [Windows boot history](docs/Recovery22.md#what-if-windows-event-log-is-still-starting), it refuses fallback for that boot and leaves sign-in to you. In a [default-order crash test with the 15-second retry](docs/Recovery22.md#what-if-windows-event-log-is-still-starting), recovery passed on the first reset and both startup programs survived one unlock, though Windows still reported an unlocked session during sign-in. The installer does not change the service order.

## How do I update the app?

The version at the top right identifies the EXE you opened. The installed files may still be from an earlier release.

Open the latest EXE from the account that set up automatic sign-in. If the blue button says **Update app**, click it. Leave the password blank and keep the selected Windows update option. You do not need to uninstall first.

After **App updated** appears, the button changes to **Save changes**. Opening the EXE alone does not install an update. Keep the new EXE for removal. The v0.1.0 uninstaller cannot remove the new `Notice.exe` file.

| What you see | What to do |
| --- | --- |
| **Save changes** | The installed files already match this EXE. You can close it. |
| **Automatic sign-in paused** | Check why it paused. To resume, enter your Windows password and choose **Enable every boot**. |
| **Upgrade from an earlier trial** | Choose **Uninstall**, then open the new EXE and set up sign-in again. |

[How the app checks for different files](docs/WindowsTrial.md#update-the-app)

## What can I do with the app?

The [Windows build](docs/WindowsTrial.md#build) saves the app at `artifacts\windows\Always Locked Autologin.exe`. You can keep the same desktop shortcut when you rebuild.

Open the EXE as the signed-in administrator. Enter your Windows password, choose what happens after a Windows update and select a sign-in mode.

- **Enable every boot** keeps the encrypted password until you disable or uninstall the app. The app can sign you in once each time Windows starts.
- **Test on next boot** gives the app one boot to try. It tries to delete the saved password even if Windows handles sign-in. This also applies when an update pauses the trial.
- **Save changes** lets you change the update setting without entering your password again. To replace the saved password, enter your current Windows password before saving.
- **Disable** removes the saved password and turns off Windows restart sign-in for your account. The app stays installed.

The app checks the **LSA Operational** event log to see whether Windows prepared automatic sign-in. Setup turns this log on if needed. If you turn it off later, the app skips sign-in. In every-boot mode, **Save changes** or **Update app** turns it back on. Uninstall turns it back off if setup turned it on. [How the app uses the log](docs/WindowsTrial.md#the-windows-sign-in-log)

Setup turns on Windows Automatic Restart Sign-On (ARSO) for your account. It leaves your Startup folder alone.

| What happens next? | Who signs you in? | Who locks the screen? |
| --- | --- | --- |
| Windows prepares a planned restart | Windows uses ARSO | Windows handles the lock |
| Crash, power-on or restart without ARSO preparation | The app tries once if enabled | The app blocks input, requests a Windows lock and keeps its backup locks ready |
| You turn off ARSO in Windows Settings | The app can still sign you in on every boot | The app uses the same input block and lock |
| Windows reports a preparation failure or the app cannot verify the boot | The app steps aside. You may need to sign in | Windows controls sign-in |
| After the one-boot trial ends | Windows can still use ARSO. Otherwise you sign in | Windows controls sign-in |
| After uninstall | The app turns off ARSO for your account. You sign in manually | Windows controls sign-in |

**Uninstall asks Windows to turn off ARSO for your account even if it was already on before setup.** Open the EXE and choose **Uninstall**. Safe Mode offers only removal. You must still be able to sign in as an administrator. [If removal stops or Windows keeps a setting](docs/WindowsTrial.md#removal-and-windows-settings)

## How do I keep automatic sign-in after minor updates?

Under **After a Windows update**, choose **Pause on major build changes**. During setup, enter your Windows password and click **Enable every boot**. If the screen already says **Enabled on every boot**, leave the password blank. Click **Save changes** or **Update app**, whichever appears.

The app compares the number before the dot. For example, it keeps working from `26300.9457` to `26300.10251`. It pauses if `26300` changes.

**What if the update uses ARSO?** Windows can still sign you in and lock the session. Your startup apps can run while the screen is locked. The [pause warning](docs/WindowsTrial.md#when-windows-prepared-arso-and-the-app-paused) appears on the desktop after you unlock or sign in manually.

**What if I shut down before unlocking?** The warning will appear the next time you reach your desktop. Close it with the **X** in the top right. It returns at each new sign-in while the app is paused. Locking and unlocking the same session will not bring it back.

The default pauses on any build or revision change. [All four update choices and how to resume](docs/WindowsTrial.md#change-your-settings) · [QEMU results for the major build option](docs/WindowsTrial.md#editing-an-existing-installation)

## Where is my password saved?

Windows encrypts the password and saves it in `%ProgramData%\Always Locked Autologin\seat.bin`. Explorer normally hides ProgramData. Windows file permissions restrict access to the encrypted file to SYSTEM. A local administrator can still recover the password.

**Disable** deletes the password. **Uninstall** also removes the app's data folder. If [removal stops](docs/UpgradeTests.md#recovery-checks), Windows restart sign-in can stay on until you finish uninstalling. [How password storage works](docs/Security.md#where-the-windows-app-saves-the-password)

## Does a planned restart use Windows' own automatic sign-in?

**Yes, when Windows prepares it.** Use **Start → Power → Restart** as usual. The app checks for ARSO at startup. Windows decides whether to prepare sign-in under the PC's existing policies. A crash gives Windows no time to prepare it.

**Turning off ARSO does not turn off Always Locked Autologin.** The app leaves the switch off. When Windows has no new preparation, the app can use its saved password. An ARSO restart uses up the one-boot trial. With **Enable every boot**, the app checks again on each boot. [See the restart tests and limitations](docs/WindowsTrial.md#planned-restarts).

The [Windows update and recovery tests](docs/UpdateTests.md) cover an actual update from `26300.9457` to `26300.10251`. If Windows starts Automatic Repair after repeated crashes, sign-in and Startup apps must wait until Windows boots normally.

## What happens when Windows starts?

We tested **Enable every boot** on Windows 11 Home 26300.10251 in QEMU. The [revised build](docs/UpgradeTests.md#follow-up-checks) signed in and locked on all ten normal boots. Both startup programs reported a locked session on nine boots. On the first boot we restarted Windows before the second program reported.

The table shows examples from the [earlier build](docs/UpgradeTests.md). The times measure the interval from sign-in to lock.

| How Windows started | Who handled sign-in? | Input block reported? | Result |
| --- | --- | --- | --- |
| Prepared restart with ARSO | Windows | Windows handled the lock | Locked at first check |
| Restart with ARSO off after a simulated minor update | The app | Yes | Locked after 2.69 s |
| Restart after a simulated crash | The app | Yes | Locked after 1.33 s |
| Power on after a full shutdown | The app | Yes | Locked after 1.26 s |
| Power on with Fast Startup | The app | Yes | Locked after 3.78 s |

Both test programs started while Windows was locked in all five examples.

**[Ten normal boots on the earlier build](docs/UpgradeTests.md#ten-normal-boots-on-one-installation)** gave mixed results. Seven passed all checks. Two needed manual sign-in. On the last boot, the app signed in and locked, but the input block expired during a VM pause.

In the follow-up tests, the app kept working when Windows dropped the old event. The input helper also waited for the lock through a separate [VM pause](docs/UpgradeTests.md#pausing-qemu-during-sign-in). **Update app** removed a leftover temporary file even when the installed files already matched.

### Earlier tests

- In the [one-boot tests](docs/WindowsTrial.md#windows-trial-with-arso), Windows handled both the Start menu restart and `shutdown /g`. A simulated crash with the trial ready used the fallback. A crash [after the trial ended](docs/TrialTests.md) led to manual sign-in.
- In a [separate test with automatic sign-in on every boot](docs/TrialTests.md#t3-code-and-windows-hello), T3 Code opened once from the user's Startup folder while Windows was locked. A Windows Hello PIN unlocked the same session.
- [15 simulated crashes](docs/UpdateTests.md#repeated-crashes) with time for startup between resets all reached a locked desktop. Two rapid resets led to Automatic Repair.
- [Hibernation](docs/UpdateTests.md#power-states) returned to the same locked session. We could not verify wake from ordinary sleep.

## Is the screen always locked?

**We cannot guarantee that.** During fallback sign-in, Windows can report an unlocked session. Blocking the keyboard and mouse leaves the screen visible. With ARSO, Windows manages the session and the lock itself.

In [two QEMU tests](docs/Recovery22.md#how-long-was-the-desktop-usable), Windows reported the session unlocked while the sign-in screen still had control of input at the surrounding checks. The readings were 287 ms apart in one test and 426 ms apart in the other. Neither interval tells us how long anyone could see or use the desktop. In [four later resets](docs/ContinuousLock.md#was-the-desktop-visible-or-usable-during-the-unlocked-reading), we recorded the screen about every 5 ms. The sign-in screen stayed visible and kept control of input throughout the unlocked reading, which lasted up to 1.66 seconds. One guest cannot show that this always holds.

We [tested Windows alone in QEMU for v0.2.2](docs/RestartStudy.md#can-a-restart-countdown-prepare-arso-for-a-crash). After a completed restart, Windows signed in automatically and the first observation showed a locked session. When we reset the VM during a restart countdown or after cancelling it, Windows waited for a password. Neither startup program ran until we signed in.

Most crash simulations use a hard reset. We also verified [automatic recovery after a keyboard-initiated Windows stop error (`0x000000E2`)](docs/RestartStudy.md#did-windows-record-a-stop-error), where fallback signed in, both startup programs ran behind the lock and one unlock returned to the same session, though Windows still reported an unlocked session during sign-in. Other stop errors and continuous locking remain unverified.

One helper blocks input while two others ask Windows to lock. The block normally ends when Windows confirms the lock. It can end sooner if you press `Ctrl + Alt + Del`, the input helper stops or it times out. The [input helper](docs/Security.md#input-and-recovery) waits up to 30 seconds before sign-in and starts a new 25-second wait at sign-in. Long stalls can extend the total wait to five minutes.

**A long pause can leave input available before Windows locks.** In an earlier build, after a [95-second VM pause](docs/UpgradeTests.md#manual-recovery), the helper released input on resume. Windows confirmed the lock 4.11 seconds later. Explorer started after the lock.

In a [separate QEMU experiment](docs/RestartStudy.md), waiting longer helped in two 95-second tests. Input still returned too early after a longer pause.

In the [v0.1.1 upgrade test](docs/Recovery11.md#upgrade-and-removal-after-review), we updated from v0.1.0 without retyping the password. Both startup programs ran while Windows was locked. We unlocked the session and uninstalled with the new EXE.

In the [v0.2.0 Full test](docs/Full20.md), the helper confirmed the lock before releasing input after freezes of 95, 125 and 240 seconds. After a **310-second freeze**, the helper timed out and released input before we could confirm a lock. Both test programs started while locked in all four cases.

| What went wrong in earlier builds? | Keyboard and mouse | Result |
| --- | --- | --- |
| Wrong saved password on recurring sign-in | Released on rejection | Automatic sign-in paused until we updated the password |
| Missing or damaged password file | Stayed available | Windows waited for manual sign-in |
| All three helpers stopped | Block ended early | A backup locked Windows after 7.6 s |
| Helpers and service stopped together | Block ended early | Windows locked and signed out. Startup apps could not stay running |
| Service stopped or frozen before sign-in | Stayed available | Windows waited for manual sign-in |
| Missing backup script | Stayed available | Windows waited for manual sign-in |

We also [uninstalled a damaged copy in Safe Mode](docs/TrialTests.md#missing-backup-and-damaged-installation) and verified the original settings after restarting.

## What is the goal for v0.3.0?

**Your startup apps should run behind the Windows lock, even after a crash.** The desktop must stay hidden until you authenticate. Input must be at least as restricted as after Windows + L. If Windows cannot protect it from the start, the app must leave you at manual sign-in.

**We have not met that goal yet.** The checks in v0.2.2 can stop sign-in early. Once Windows takes over, it can ignore the lock request or restore input. The [QEMU investigation](docs/ContinuousLock.md) tracks what happened on Windows 11 Home.

| Test | What happened |
| --- | --- |
| [Service restarted between checks](docs/ContinuousLock.md#service-restart-between-checks) | Automatic sign-in stopped. Manual sign-in worked. |
| [Input helper released input early](docs/ContinuousLock.md#early-input-release-after-an-unexpected-reset) | The app cancelled even though the helper was still running. |
| [Lock helper stopped but stayed alive](docs/ContinuousLock.md#did-the-provider-detect-a-helper-that-stopped-working) | The app cancelled before submitting the password. One manual sign-in started both programs. |
| [Lock request disappeared or the desktop check failed](docs/ContinuousLock.md#can-the-final-check-detect-a-missing-lock-request-or-unreadable-desktop) | The app cancelled both times. Manual sign-in worked and both programs started. |
| [Unexpected reset after a policy pause](docs/ContinuousLock.md#did-the-policy-pause-survive-an-unexpected-reset) | The pause survived. Both programs started after one manual sign-in. |
| [Unexpected reset with automatic sign-in enabled](docs/ContinuousLock.md#unexpected-reset-with-enable-every-boot-and-arso-on) | Both programs started behind the lock and survived one unlock. Two observers saw an unlocked session during sign-in. We could not tell whether the desktop was visible or usable. |
| [Two resets with the updated helpers](docs/ContinuousLock.md#did-input-release-explain-the-unlocked-readings) | Windows reported an unlocked session before the helper released input. We could not tell whether an app could receive input then. |
| [Windows lock events](docs/ContinuousLock.md#could-winlogon-events-confirm-protection-before-sign-in) | Windows recorded a lock start for Windows + L. We found no separate lock start during automatic recovery. |
| [Event Log startup retry and native ARSO timing](docs/ContinuousLock.md#what-did-the-event-log-retry-and-native-arso-tests-show) | Crash recovery passed on the first default-order reset, while strict replay still saw an unlocked reading on Winlogon. On native ARSO, `userinit.exe` started 9.1 seconds before the observer service began polling. |
| [Screen and input recorded about every 5 ms](docs/ContinuousLock.md#was-the-desktop-visible-or-usable-during-the-unlocked-reading) | In four resets, Windows reported an unlocked session for 79 to 1,663 ms. The recordings showed the sign-in screen throughout that time. No test input reached the desktop. Later, on two of the resets, a key pressed on the lock screen reached our test window. |
| [Keys pressed on the lock screen](docs/ContinuousLock.md#can-an-ordinary-app-receive-a-key-pressed-on-the-lock-screen) | An ordinary app running in the background saw the key or click that dismissed the lock screen. The same happened after Windows + L. The focused window and a hotkey received nothing. The app did not see the password. |
| [Cold boot after setup](docs/ContinuousLock.md#why-does-a-cold-boot-sometimes-stop-at-manual-sign-in) | The app declined automatic sign-in on two of three cold boots and left the password prompt. We have not confirmed the cause. |

We also considered [starting the session away from the physical console](docs/ContinuousLock.md#could-the-session-start-away-from-the-physical-console). Windows Home cannot host Remote Desktop. We have not verified that one local sign-in would restore the same apps on other editions.

In [four QEMU crash recovery tests](docs/ContinuousLock.md#how-early-did-windows-identify-the-signed-in-user), Windows reported an unlocked session before either lock helper recorded sign-in. This also happened after we [moved logging out of the lock loop](docs/ContinuousLock.md#can-writing-the-log-delay-a-lock-request). Both startup programs later ran behind the lock in that test. We could not tell whether the desktop appeared or accepted input during sign-in.

In a [later recovery test](docs/ContinuousLock.md#can-the-first-sign-in-reading-miss-an-unlocked-session), the service saw a locked session at sign-in. A separate observer had already recorded an unlocked session.

The [release criteria](docs/ContinuousLock.md#release-criteria) require an explanation of what keeps the desktop protected even if the app stops, plus separate tests of the display, input and session. They compare input with [Windows + L](docs/ContinuousLock.md#can-an-ordinary-app-receive-a-key-pressed-on-the-lock-screen), because Windows itself lets a background app see the key that dismisses the lock screen. Passing samples alone cannot prove continuous locking. Requiring manual sign-in after every crash would also miss the goal.

## Can I use it on my PC?

The [Windows installer](docs/WindowsTrial.md) targets x64 Windows PCs. It checks the signed-in administrator and the PC's settings before installation. Automated tests cover a local account on **Windows 11 Home 26300.10251 in QEMU**. The author uses v0.2.1 on a physical PC. Automated tests have not verified v0.2.2 on physical PCs or with Microsoft-linked accounts.

- **Password.** If Windows rejects the saved password, sign in manually. Enter your current password in the app and choose **Enable every boot**.
- **Windows Hello PIN.** Windows handles the PIN when you unlock the desktop. The prototype never stores it.

[How sign-in works](docs/Security.md) · [Test results](docs/TestResults.md) · [Recovery tests](docs/RecoveryTests.md) · [Build and test in QEMU](tests/qemu/README.md)

The [QEMU suite guide](tests/qemu/Suite.md) explains how to repeat the tests and how the verifier handles simultaneous lock and sign-in reports. The [v0.2.0 results](docs/Full20.md) cover the earlier automated checks, retries and separate recovery tests.

## Licence

You can use, modify and distribute Always Locked Autologin under the [GNU General Public License](LICENSE), version 2 or any later version (`GPL-2.0-or-later`).

The Windows app uses Microsoft's [Fluent Disguised Face emoji](https://github.com/microsoft/fluentui-emoji/tree/main/assets/Disguised%20face) under the [MIT license](src/managed/FluentEmoji.LICENSE.txt).
