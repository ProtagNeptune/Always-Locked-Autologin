# Security limits

## What the experiment protects

The prototype requests a lock as soon as the test account signs in. It tries to delay Explorer until Windows confirms the lock. A successful [LockWorkStation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-lockworkstation) call means the request started. The watchdog also checks the session lock notification and the session state.

Windows still creates an unlocked session. A background process can run before Explorer. A screenshot or a process sample can miss brief access. A locked screen also leaves apps running with the authority of the signed-in user.

## Input and recovery

The input helper asks Windows to block the keyboard and mouse for up to 30 seconds. Windows can release the block earlier. [Microsoft documents two cases](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-blockinput) that matter here. A blocking thread can exit, or someone can press Ctrl+Alt+Del.

Two helpers can request a lock. The sign-in script can also request one. The service requests sign-out if the automatic session remains unlocked for 10 seconds after it detects sign-in. The script separately requests sign-out after 20 seconds without confirmation. These safeguards depend on the helpers, service and script running. Actual timings can vary.

## Test account and media

The build generates a password for the disposable local account. The test image contains the password and the provider embeds it. Anyone with the image, the provider or the guest disk could recover it. Do not reuse the account, use a real password or distribute the binaries. Keep the guest offline and discard the test media and disk after testing.

The provider checks the guest name and a QEMU firmware identifier. These checks reduce accidental use on another computer. They do not authenticate the computer.

## Boot boundaries

The provider creates a [volatile registry key](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeyexw) when it attempts sign-in. Locking or signing out should leave that key in place. A full shutdown removes it. Windows Fast Startup can preserve the registry hive, so a hybrid shutdown needs a separate test.

## Before use on a personal device

The prototype needs a way to handle real credentials, an independent recovery path and tests with the intended Windows account type. A working password prompt in a VM cannot establish that the screen stayed protected throughout sign-in.
