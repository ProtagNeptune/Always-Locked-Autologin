# Security limits

## How automatic sign-in works

Both Windows setup options give [Windows Automatic Restart Sign-On](https://learn.microsoft.com/en-us/windows-server/identity/ad-ds/manage/component-updates/winlogon-automatic-restart-sign-on--arso-) priority. Windows controls authentication and locking on that path. The app does not read the credentials Windows prepares. Its input helper protects only the app's own sign-in attempt.

On a fallback boot, the provider also requests a [Windows lock during sign-in](WindowsLock.md). The setting affects the whole computer. A provider crash can leave it set for a later sign-in. The app still requires a separate lock confirmation.

### How the app detects a prepared restart

At setup, [RestartSignOn](../src/managed/RestartSignOn.cs) records the most recent event 320 or 322 from the Windows LSA Operational log. It saves the event number, record ID and UTC timestamp, or an empty-history marker. This lets the service distinguish an earlier restart from a new preparation.

The installer changes the account's `Winlogon\UserARSO\<SID>\OptOut` preference. Installation and enabling after **Disable** write 0. Disabling or uninstalling writes 1 for the original account, even if a different administrator runs the uninstaller. A rejected password or initial setup rollback leaves the preference alone. Saving an update setting on an active installation preserves the current preference. Group Policy and Windows eligibility checks still apply.

On the next boot the service checks for a change. Preparation (320), failed preparation (322), missing history or a session that already has a user cause the service to spend the pending trial and try to delete the saved password. A failed history check also prevents the service from approving the provider's requests before password access and submission. An unreadable boot record or a stopped service can leave the file in place. Uninstall to remove it.

With **Enable every boot**, the service saves the latest Kernel-Boot record number and UTC timestamp, LSA event and decision together. A hard reset can lose System log records. In one QEMU run the new record number fell from 901 to 894. The service accepts a later timestamp even if the record number repeats or drops. An older timestamp or a changed record number at the same timestamp prevents approval. A clock change can therefore require manual sign-in.

A fresh preparation or reported failure makes the service skip that boot. Restarting the service keeps the same decision. The app keeps the encrypted password for later boots. The next boot can use the fallback if the LSA record has stayed the same. The service checks the records again before the provider reads the password and before it submits the password.

Windows can discard old records as the log fills. In every-boot mode the service also saves a newer LSA record when one is available. If the earlier preparation disappears, three checks must pass before the app can sign in.

1. The oldest remaining record must have a higher number than the missing preparation.
2. The service must still find the newer record with the same event number, record ID and UTC timestamp.
3. No later record may report a preparation or failure. One query checks both conditions by asking Windows for the latest matching record.

The service keeps both record identities for that boot. It repeats the checks before loading the password and before submitting it. Loss of the newer record at either check stops the attempt. Only a later boot can use the empty history as its starting point. A one-boot trial always skips sign-in if its saved preparation disappears.

This is a precaution based on the machine's event history. It cannot prove successful sign-in or continuous locking. Another user's preparation can suppress the app's attempt. A missing event can look like no preparation if the log is still readable. The [QEMU tests](WindowsTrial.md#planned-restarts) check startup separately.

### What the app does when Windows has not prepared sign-in

1. The [credential provider](../src/native/LabView.c) checks whether it can offer one automatic sign-in on this boot. It waits for a reply from the watchdog service before loading the encrypted password. If either check fails, it leaves Windows at manual sign-in.
2. The [input helper](../src/native/Helper.c) asks Windows to block keyboard and mouse input. The provider waits for the helper to report that Windows accepted the request before submitting the password.
3. Two other helpers can request a lock. The [watchdog service](../src/managed/Watch.cs) checks for both a Windows lock notification and a locked session state.
4. The [sign-in script](../src/native/Entry.c) can request a backup lock. It waits for confirmation before letting Explorer start the desktop. Windows then runs the usual startup entries.

The [boot checks](#boot-boundaries) also cover Fast Startup. The prototype leaves the Windows Fast Startup setting unchanged.

The [update preference](WindowsTrial.md#change-your-settings) is a precaution. An unchanged build number cannot guarantee that Windows will behave the same way. The provider compares Windows with the saved version before offering sign-in, starting helpers and submitting the password. The service checks independently when it starts and before granting a Fast Startup request. A mismatch can leave the encrypted password on disk. Disabling or uninstalling deletes the current copy.

## What the experiment protects

The prototype requests a lock as soon as the test account signs in. A successful [LockWorkStation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) call means the request started. Windows may take several seconds to lock the session.

Windows still creates an unlocked session. A background process can run before Explorer. A screenshot or a process sample can miss brief access. A locked screen also leaves apps running with the authority of the signed-in user.

## Input and recovery

The input helper normally releases input after it receives a lock notification and reads a locked session state. It also stops on sign-out. Before sign-in it waits up to 30 seconds. After sign-in it starts a new 25-second wait. Each check counts at most one second towards these limits. If five minutes have elapsed since the input block began, the helper releases input on its next check.

Before sign-in, all three helpers listen for cancellation. The provider creates a fresh event in the console session and skips automatic sign-in if that event already exists. The provider signals cancellation if it abandons the attempt, receives a failure through [ReportResult](https://learn.microsoft.com/en-us/windows/win32/api/credentialprovider/nf-credentialprovider-icredentialprovidercredential-reportresult) or sees Windows reset `CPUS_LOGON` without reporting a result. Before sign-in, if the provider exits without creating the session marker, the helpers also detect that exit, release input, remove an orphaned lock request and stop waiting. The helper stops listening for cancellation when it receives the sign-in notification. A missing result or signal can still leave input blocked until the timeout.

Windows can release the block earlier. [Microsoft documents two cases](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) that matter here. A blocking thread can exit, or someone can press Ctrl+Alt+Del. The readiness flag records a past success. It cannot tell the provider that the block ended early. Blocking input also leaves the screen visible.

The two lock helpers retry while the session remains unlocked. The native sign-in script also requests a lock. In v0.2.1, the service can request a disconnect after 10 seconds and the script after 20 seconds. Each counts up to one second per check and starts at a different time. If the original session stays active and unlocked on the console for another 3 seconds, the app can request sign-out. Input can return before recovery finishes. See [current recovery rules](Disconnect21.md) and [earlier sign-out tests](Recovery11.md).

The [earlier recovery tests](RecoveryTests.md) showed that a watchdog readiness marker can outlive the service. The provider checks the running service's process ID and requests two separate replies from its main loop. Each request carries a new identifier. The first reply has a 3.5 second deadline. The second has a 1.8 second deadline after the helpers start. A missing or negative reply cancels the attempt. The service can still stop or freeze after the last reply.

Before each reply, the service checks the script assignment, both copies of the script, the hash of the backup executable and both policies. This can detect missing files and accidental changes. An administrator can change the stored hash as well as the file.

## One-boot trial

The manager saves the record number and UTC time of the latest Kernel-Boot event 27 when it schedules the trial. On a full or Fast Startup boot, the preceding boot record must match both values. The current record must have a higher number and a later time. Missing or inconsistent evidence prevents submission. This relies on the event history Windows supplies. It cannot count a reset that Windows did not record.

The provider first claims the ordinary per-boot attempt. It then changes the trial setting from pending to spent, flushes the registry key and removes the activation file. It requires all three operations before checking the service or reading the password. A spent trial cannot offer another sign-in. This also applies after a password rejection or timeout.

The provider requests deletion of the encrypted password file before returning to Windows. A crash or error can leave the file on disk. A boot that never reaches the provider can also leave a pending marker. Choose **Disable** to remove a remaining password or **Uninstall** for full removal. Neither action removes old snapshots.

## Where the Windows app saves the password

The Windows app stores the encrypted password in `%ProgramData%\Always Locked Autologin\seat.bin`. The service and sign-in components stay in Program Files. Explorer usually hides ProgramData. Anyone who knows the path can still try to open it.

Setup creates the directory with a private access list for SYSTEM and local administrators. It refuses to use a directory someone else already created. The password file has its own access list that grants only SYSTEM access. The service encrypts it with [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata) under its LocalSystem identity. An administrator or software running as SYSTEM can still recover the password. Windows Hello handles your PIN separately.

**Disable** deletes the password and leaves the private folder for re-enabling. **Uninstall** removes the empty folder too. Neither action can erase copies in backups or VM snapshots.

## How the guest stores the password

The [manager](Manager.md) takes a password for an existing local test account. It checks the password with Windows and compares the returned account identifier with the selected one. Failed checks can count towards Windows account lockout. The older setup script creates a test account with an 18-digit password. [Windows Hello PINs](https://support.microsoft.com/en-us/windows/security/change-or-reset-your-pin-in-windows) are a separate sign-in method.

Both methods pass the password to the [watchdog service](../src/managed/LabVault.cs) through a one-time named pipe. The pipe allows local SYSTEM clients and denies network access. The service takes a random pipe identifier as its sole argument.

The service uses the Windows Data Protection API (DPAPI) under its own LocalSystem identity. It uses the [current user scope](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata). Machine scope would let other users on the computer decrypt a copy. The public account identifier supplies additional input to DPAPI. The encrypted file grants access only to SYSTEM. The service reads back the new file and verifies the password before replacing any previous copy.

The provider [decrypts the file](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptunprotectdata) before starting the input helper. If it cannot load a valid test value, it cancels automatic sign-in and leaves the Windows password prompt available. A stale but readable password can still fail authentication. When Windows reports a rejection, the provider signals input release and renames the activation file to pause future attempts. A crash before that callback or a failed file change can still allow a retry. A manual sign-in leaves the saved password unchanged.

The standard account checks whether it can open the file for reading or writing. It also tries to decrypt a separate public test byte that SYSTEM protected and verified. This lets us test the DPAPI scope without giving the user a copy of the encrypted password.

## What remains exposed

Automatic sign-in needs a recoverable password. LocalSystem can recover it. An administrator, a process with SYSTEM privileges or someone with the guest disk and its system keys could also recover it. Setup and the provider clear temporary buffers they control. The password still passes through memory during setup and Windows authentication. Paging, hibernation, snapshots and crash dumps may retain copies.

Keep the guest offline. Use a fresh disposable password and discard the writable disk and media after testing. Older builds included the password on the setup drive and in the provider. Rebuild from source and start with a clean guest to avoid carrying those copies forward.

The lab provider checks the guest name and a QEMU firmware identifier. These checks reduce accidental use of the lab tools on another computer. They do not authenticate the computer.

The [Windows installer](WindowsTrial.md) checks the active console user against the elevated administrator and the identifier Windows returns when it verifies the password. It resolves that identifier against the local computer at sign-in. The service and provider both check the selected [Windows update setting](WindowsTrial.md#change-your-settings). The Windows components never write to the serial port. Only the separate QEMU test probes send observations over that port.

## Boot boundaries

The provider creates a [volatile registry key](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeyexw) when it attempts sign-in. Locking or signing out leaves that key in place. A full shutdown removes it. [Fast Startup](https://learn.microsoft.com/en-us/windows-hardware/drivers/kernel/distinguishing-fast-startup-from-wake-from-hibernation) can preserve both the key and the running watchdog.

The [watchdog](../src/managed/Watch.cs) records the latest Windows Kernel-Boot event 27 when it starts. The [provider](../src/native/LabView.c) checks for an earlier attempt. If it finds one, it leaves the marker in place. It skips the check for an existing automatic session. Otherwise it gives the watchdog up to seven seconds to answer a new request for this console session.

The watchdog looks for a newer record of type 1 when the console has no user. This is the Fast Startup signal on the tested Windows build. The event must follow the last sign-in and be at most two minutes old.

The watchdog clears the helper flags and resets its lock checks. It checks the session again before allowing one sign-in for that request. The provider has seven seconds to use the decision. A service restart uses the latest event as a new baseline. A missing, late or rejected response leaves the guest waiting for a manual sign-in. The prototype leaves the Fast Startup setting alone.

## Before use on a personal device

The manager can update and remove the saved password in its own guest installation. Personal use still needs a reliable recovery procedure and tests with the intended Windows account type. In the [recovery tests](RecoveryTests.md), renaming the activation file from outside the guest stopped automatic sign-in. This requires access to the volume and leaves the stored password in place.

We tested a local account with a password and a separate Windows Hello PIN for unlock. The provider does not store or submit a PIN. We have not tested Microsoft accounts, a device that requires Hello sign-in, or TPM-backed credentials. A working unlock prompt in a VM cannot establish that the screen stayed protected throughout sign-in.
