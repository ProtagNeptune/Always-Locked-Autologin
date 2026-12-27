# Security limits

## How automatic sign-in works

1. The [credential provider](../src/native/LabView.c) checks whether it can offer one automatic sign-in on this boot. It waits for the watchdog service and loads the encrypted password. If either check fails, it leaves Windows at manual sign-in.
2. The [input helper](../src/native/Helper.c) asks Windows to block keyboard and mouse input. The provider waits for the helper to report that Windows accepted the request before submitting the password.
3. Two other helpers can request a lock. The [watchdog service](../src/managed/Watch.cs) checks for both a Windows lock notification and a locked session state.
4. The [sign-in script](../src/managed/Entry.cs) can request a backup lock. It waits for confirmation before letting Explorer start the desktop. Windows then runs the usual startup entries.

The [boot checks](#boot-boundaries) also cover Fast Startup. The prototype leaves the Windows Fast Startup setting unchanged.

## What the experiment protects

The prototype requests a lock as soon as the test account signs in. A successful [LockWorkStation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) call means the request started. Windows may take several seconds to lock the session.

Windows still creates an unlocked session. A background process can run before Explorer. A screenshot or a process sample can miss brief access. A locked screen also leaves apps running with the authority of the signed-in user.

## Input and recovery

The input helper normally releases input after it receives a lock notification and reads a locked session state. It also stops on sign-out or after a 30-second timeout.

Before sign-in, the helper also waits for a cancellation signal. The provider creates a fresh event in the console session and skips automatic sign-in if that event already exists. The provider signals cancellation if it abandons the attempt or receives a failure through [ReportResult](https://learn.microsoft.com/en-us/windows/win32/api/credentialprovider/nf-credentialprovider-icredentialprovidercredential-reportresult). The helper stops listening for cancellation when it receives the sign-in notification. A missing result or signal can still leave input blocked until the timeout.

Windows can release the block earlier. [Microsoft documents two cases](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) that matter here. A blocking thread can exit, or someone can press Ctrl+Alt+Del. The readiness flag records a past success. It cannot tell the provider that the block ended early. Blocking input also leaves the screen visible.

Two helpers can request a lock. The sign-in script can also request one. The service requests sign-out if the automatic session remains unlocked for 10 seconds after it detects sign-in. The script separately requests sign-out after 20 seconds without confirmation. These safeguards depend on the helpers, service and script running. Actual timings can vary.

The [recovery tests](RecoveryTests.md) showed that a watchdog readiness marker can outlive the service. In that case the provider still submitted a password. In a separate test the backup script locked the session after both lock helpers and the input helper exited. It could not keep input blocked in the meantime.

## How the guest stores the password

The build produces the provider and setup media before the test password exists. During guest setup, the tester enters 18 random digits at a masked prompt. These digits form a local account password. [Windows Hello PINs](https://support.microsoft.com/en-us/windows/security/change-or-reset-your-pin-in-windows) are a separate sign-in method.

Setup creates the local account and passes the password to the [watchdog service](../src/managed/LabVault.cs) through a one-time named pipe. The pipe allows local SYSTEM clients and denies network access. The service takes a random pipe identifier as its sole argument.

The service uses the Windows Data Protection API (DPAPI) under its own LocalSystem identity. It uses the [current user scope](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata). Machine scope would let other users on the computer decrypt a copy. The account identifier supplies additional input to DPAPI. It is public. The encrypted file grants access only to SYSTEM. Setup reads it back and verifies the password before it registers the provider.

The provider [decrypts the file](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptunprotectdata) before starting the input helper. If it cannot load a valid test value, it cancels automatic sign-in and leaves the Windows password prompt available. A stale but readable password can still fail authentication. A manual sign-in leaves the saved password unchanged. The next boot can try it again. Discard the test copy after a password change.

The standard account checks whether it can open the file for reading or writing. It also tries to decrypt a separate public test byte that SYSTEM protected and verified. This lets us test the DPAPI scope without giving the user a copy of the encrypted password.

## What remains exposed

Automatic sign-in needs a recoverable password. LocalSystem can recover it. An administrator, a process with SYSTEM privileges or someone with the guest disk and its system keys could also recover it. Setup and the provider clear temporary buffers they control. The password still passes through memory during setup and Windows authentication. Paging, hibernation, snapshots and crash dumps may retain copies.

Keep the guest offline. Use a fresh disposable password and discard the writable disk and media after testing. Older builds included the password on the setup drive and in the provider. Rebuild from source and start with a clean guest to avoid carrying those copies forward.

The provider checks the guest name and a QEMU firmware identifier. These checks reduce accidental use on another computer. They do not authenticate the computer.

## Boot boundaries

The provider creates a [volatile registry key](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeyexw) when it attempts sign-in. Locking or signing out leaves that key in place. A full shutdown removes it. [Fast Startup](https://learn.microsoft.com/en-us/windows-hardware/drivers/kernel/distinguishing-fast-startup-from-wake-from-hibernation) can preserve both the key and the running watchdog.

The [watchdog](../src/managed/Watch.cs) records the latest Windows Kernel-Boot event 27 when it starts. The [provider](../src/native/LabView.c) checks for an earlier attempt. If it finds one, it leaves the marker in place. It skips the check for an existing automatic session. Otherwise it gives the watchdog up to seven seconds to answer a new request for this console session.

The watchdog looks for a newer record of type 1 when the console has no user. This is the Fast Startup signal on the tested Windows build. The event must follow the last sign-in and be at most two minutes old.

The watchdog clears the helper flags and resets its lock checks. It checks the session again before allowing one sign-in for that request. The provider has seven seconds to use the decision. A service restart uses the latest event as a new baseline. A missing, late or rejected response leaves the guest waiting for a manual sign-in. The prototype leaves the Fast Startup setting alone.

## Before use on a personal device

The prototype needs a way to update and remove credentials, a supported recovery procedure and tests with the intended Windows account type. In the [recovery tests](RecoveryTests.md), renaming the activation file from outside the guest stopped automatic sign-in. This requires access to the volume and leaves the stored password in place. The removal script covered one lab configuration.

We tested a local account with a password and a separate Windows Hello PIN for unlock. The provider does not store or submit a PIN. We have not tested Microsoft accounts, a device that requires Hello sign-in, or TPM-backed credentials. A working unlock prompt in a VM cannot establish that the screen stayed protected throughout sign-in.
