# Security limits

## What the experiment protects

The prototype requests a lock as soon as the test account signs in. It tries to delay Explorer until Windows confirms the lock. A successful [LockWorkStation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) call means the request started. The watchdog also checks the session lock notification and the session state.

Windows still creates an unlocked session. A background process can run before Explorer. A screenshot or a process sample can miss brief access. A locked screen also leaves apps running with the authority of the signed-in user.

## Input and recovery

The [input helper](../src/native/Helper.c) asks Windows to block keyboard and mouse input before the provider submits the sign-in. The provider waits for a successful request. The helper normally releases input after it receives a lock notification and reads a locked session state. It also stops on sign-out or after a 30-second timeout.

Windows can release the block earlier. [Microsoft documents two cases](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) that matter here. A blocking thread can exit, or someone can press Ctrl+Alt+Del. The readiness flag records a past success. It cannot tell the provider that the block ended early. Blocking input also leaves the screen visible.

Two helpers can request a lock. The sign-in script can also request one. The service requests sign-out if the automatic session remains unlocked for 10 seconds after it detects sign-in. The script separately requests sign-out after 20 seconds without confirmation. These safeguards depend on the helpers, service and script running. Actual timings can vary.

## Test account and media

The build generates a password for the disposable local account. The test image contains the password and the provider embeds it. Anyone with the image, the provider or the guest disk could recover it. Do not reuse the account, use a real password or distribute the binaries. Keep the guest offline and discard the test media and disk after testing.

The provider checks the guest name and a QEMU firmware identifier. These checks reduce accidental use on another computer. They do not authenticate the computer.

## Boot boundaries

The provider creates a [volatile registry key](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeyexw) when it attempts sign-in. Locking or signing out leaves that key in place. A full shutdown removes it. [Fast Startup](https://learn.microsoft.com/en-us/windows-hardware/drivers/kernel/distinguishing-fast-startup-from-wake-from-hibernation) can preserve both the key and the running watchdog.

The [watchdog](../src/managed/Watch.cs) records the latest Windows Kernel-Boot event 27 when it starts. The [provider](../src/native/LabView.c) checks for an earlier attempt. If it finds one, it leaves the marker in place. It skips the check for an existing automatic session. Otherwise it gives the watchdog up to seven seconds to answer a new request for this console session.

The watchdog looks for a newer record of type 1 when the console has no user. This is the Fast Startup signal on the tested Windows build. The event must follow the last sign-in and be at most two minutes old.

The watchdog clears the helper flags and resets its lock checks. It checks the session again before allowing one sign-in for that request. The provider has seven seconds to use the decision. A service restart uses the latest event as a new baseline. A missing, late or rejected response leaves the guest waiting for a manual sign-in. The prototype leaves the Fast Startup setting alone.

## Before use on a personal device

The prototype needs a way to handle real credentials, an independent recovery path and tests with the intended Windows account type. A working password prompt in a VM cannot establish that the screen stayed protected throughout sign-in.
