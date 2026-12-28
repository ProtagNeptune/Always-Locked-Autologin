# Always Locked Autologin

Keep [README.md](README.md) current in the same change as any update to behaviour, build steps, test coverage, limitations or project status. Check it before finishing a task. Link detailed evidence from the README and distinguish goals from observed results. Leave it unchanged when it is already accurate.

Build the installer and uninstaller for Windows computers. Run installation, sign-in and recovery tests only in disposable QEMU guests. Keep all test accounts, probes and fault injection in the lab. Do not run guest provisioning on the host. Never commit generated account data, build products, VM images, local paths, private profiles or raw captures.

Keep the Windows EXE at `artifacts\windows\Always Locked Autologin.exe` so desktop shortcuts keep working. For a [separate QEMU test build](docs/WindowsTrial.md#separate-qemu-test-build), copy the tested EXE to that same path when delivering it.
