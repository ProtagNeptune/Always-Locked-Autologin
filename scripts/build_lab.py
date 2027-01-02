# SPDX-License-Identifier: GPL-2.0-or-later
"""Build the Windows manager or disposable QEMU media without installing anything."""

import argparse
import ctypes
import hashlib
import os
from pathlib import Path
import struct
import subprocess
import tempfile

REPO = Path(__file__).resolve().parents[1]
GUEST = REPO / "tests" / "qemu"
NATIVE = REPO / "src" / "native"
MANAGED = REPO / "src" / "managed"
BLOCK = 512
SECTORS = 32768
FAT_SECTORS = 64
ROOT_SECTORS = 32


def media(files):
    """Build a 16 MiB FAT16 volume with a single directory of 8.3 files."""
    image = bytearray(BLOCK * SECTORS)
    image[:11] = b"\xeb\x3c\x90MSDOS5.0"
    struct.pack_into("<HBHBHHBHHHII", image, 11, BLOCK, 2, 1, 2, 512,
                     SECTORS, 248, FAT_SECTORS, 32, 64, 0, 0)
    struct.pack_into("<BBB I 11s 8s", image, 36, 128, 0, 41, 0x43434343,
                     b"LABMEDIA   ", b"FAT16   ")
    image[510:512] = b"\x55\xaa"
    root = (1 + 2 * FAT_SECTORS) * BLOCK
    offset = root + ROOT_SECTORS * BLOCK
    fat = [0xfff8, 0xffff]
    names = set()
    for i, (filename, data) in enumerate(files.items()):
        name, ext = filename.upper().split(".")
        if not (1 <= len(name) <= 8 and 1 <= len(ext) <= 3 and
                name.isalnum() and ext.isalnum() and data and i < 512):
            raise ValueError(f"Invalid lab media entry {filename}")
        short = f"{name:<8}{ext:<3}".encode("ascii")
        if short in names:
            raise ValueError(f"Duplicate filename {filename}")
        names.add(short)
        start = len(fat)
        count = (len(data) + 1023) // 1024
        pos = offset + (start - 2) * 1024
        if pos + count * 1024 > len(image):
            raise ValueError("Lab files exceed the FAT16 volume")
        image[pos:pos + len(data)] = data
        fat.extend(range(start + 1, start + count))
        fat.append(0xffff)
        struct.pack_into("<11sB14xHI", image, root + i * 32,
                         short, 32, start, len(data))
    for block in (1, 1 + FAT_SECTORS):
        struct.pack_into(f"<{len(fat)}H", image, block * BLOCK, *fat)
    return image


def compile_lab(zig, work, manager=False, *, frozen_watch=False, owner_trial=False, test_media=True,
                observe_sign_in=False, display_probe=False, key_listener=False):
    if (display_probe or key_listener) and not observe_sign_in:
        raise ValueError("The display probe and key listener require the sign-in observer.")
    if observe_sign_in and not (owner_trial and test_media):
        raise ValueError("The sign-in observer requires Windows trial media.")
    if owner_trial and (not manager or frozen_watch):
        raise ValueError("The owner trial needs a manager without fault injection.")
    if not test_media and not owner_trial:
        raise ValueError("Only the Windows trial can be built without lab media.")
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    lib = zig.parent / "lib"
    if not zig.is_file() or not (lib / "libc").is_dir() or not csc.is_file():
        raise FileNotFoundError("Expected Zig with its lib folder and .NET Framework 4.x")
    env = dict(os.environ, ZIG_GLOBAL_CACHE_DIR=str(work / "cache"),
               ZIG_LOCAL_CACHE_DIR=str(work / "local-cache"), ZIG_LIB_DIR=str(lib))

    def run(*cmd):
        si = subprocess.STARTUPINFO()
        si.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        si.wShowWindow = subprocess.SW_HIDE
        subprocess.run(cmd, check=True, cwd=work, env=env, startupinfo=si,
                       creationflags=subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS)

    cc = [zig, "cc", "-isystem", lib / "libc/include/any-windows-any",
          "-target", "x86_64-windows-gnu", "-O1", "-fno-stack-protector",
          "-fno-builtin", "-nostdlib", "-Wl,--subsystem,windows", "-fno-stack-check"]
    libs = ["-lkernel32", "-luser32", "-ladvapi32"]
    if owner_trial:
        cc.append("-DOWNER_TRIAL")
        run(*cc, NATIVE / "Entry.c", "-o", "Entry.exe", "-Wl,--entry,WinMainCRTStartup",
            *libs, "-lwtsapi32")
    if observe_sign_in:
        cc.append("-DLAB_OBSERVE_SIGN_IN")
    probe = ["-DLAB_DISPLAY_PROBE", "-lgdi32"] if display_probe else []
    run(*cc, NATIVE / "Helper.c", "-o", "Helper.exe", "-Wl,--entry,WinMainCRTStartup",
        *libs, "-lwtsapi32", "-ldwmapi", *probe)
    run(*cc, "-shared", NATIVE / "LabView.c", "-o", "LabView.dll",
        "-Wl,--entry,_DllMainCRTStartup", *libs, "-lole32", "-lsecur32", "-lcrypt32", "-lshell32")
    cs = [csc, "/nologo", "/target:winexe", "/r:System.Security.dll"]
    profile = (["/define:OWNER_TRIAL", MANAGED / "OwnerTrial.cs", MANAGED / "RestartSignOn.cs",
                MANAGED / "LockPolicy.cs"]
               if owner_trial else [])
    components = ["Watch", "Notice" if owner_trial else "Entry"]
    if test_media:
        listener = (["/platform:x64", "/define:LAB_KEY_LISTENER", "/r:System.Windows.Forms.dll",
                     "/r:System.Drawing.dll"] if key_listener else [])
        run(*cs, *(["/define:OWNER_TRIAL"] if owner_trial else []), *listener,
            "/r:System.ServiceProcess.dll", "/out:Check.exe", GUEST / "check.cs",
            MANAGED / "common.cs", MANAGED / "state.cs", *([GUEST / "KeyListener.cs"] if key_listener else []))
        components.append("Gauge")
    for name in components:
        source = GUEST if name == "Gauge" else MANAGED
        extra = ["/platform:x64", "/r:System.Management.dll", MANAGED / "SessionRecovery.cs", MANAGED / "LabVault.cs",
                 MANAGED / "Compatibility.cs", MANAGED / "GuestSetup.cs",
                 MANAGED / "Recovery.cs", *profile] if name == "Watch" else []
        if name == "Gauge":
            extra = ["/platform:x64", "/r:System.Management.dll", MANAGED / "Recovery.cs", GUEST / "Exercises.cs"]
        if observe_sign_in and name in ("Watch", "Gauge"):
            extra.extend(["/define:LAB_OBSERVE_SIGN_IN", GUEST / "BootHistory.cs"])
        if name == "Entry":
            extra = ["/r:System.Windows.Forms.dll"]
        if name == "Notice":
            extra = ["/platform:x64", "/define:OWNER_TRIAL", "/r:System.Windows.Forms.dll",
                     "/r:System.Drawing.dll", "/win32icon:" + str(MANAGED / "DisguisedFace.ico"),
                     MANAGED / "DesktopNotice.cs", MANAGED / "Compatibility.cs", MANAGED / "RestartSignOn.cs"]
        if name == "Watch" and frozen_watch:
            extra.append("/define:FROZEN_WATCH_TEST")
        run(*cs, "/r:System.ServiceProcess.dll", f"/out:{name}.exe", source / f"{name}.cs", *extra,
            MANAGED / "state.cs", MANAGED / "common.cs", MANAGED / "Scope.cs")
    if not manager:
        return package_lab(work)
    embedded = ("Helper.exe", "Watch.exe", "Entry.exe", "LabView.dll")
    if owner_trial:
        embedded += ("Notice.exe",)
    run(*cs, "/platform:x64", "/out:Manager.exe", "/r:System.ServiceProcess.dll",
        "/r:System.Management.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll",
        "/win32manifest:" + str(MANAGED / "Manager.manifest"),
        "/win32icon:" + str(MANAGED / "DisguisedFace.ico"),
        "/resource:" + str(MANAGED / "FluentEmoji.LICENSE.txt") + ",FluentEmoji.LICENSE.txt",
        *(f"/resource:{name},{name}" for name in embedded),
        MANAGED / "Manager.cs", MANAGED / "GuestSetup.cs", MANAGED / "LabVault.cs",
        MANAGED / "common.cs", MANAGED / "Recovery.cs", MANAGED / "Compatibility.cs", *profile)
    return package_manager(work) if test_media else None


def package_manager(work):
    files = {f: (work / f).read_bytes() for f in ("Manager.exe", "Gauge.exe", "Check.exe")}
    files["trial.ps1"] = (GUEST / "trial.ps1").read_bytes()
    return media(files)


def package_lab(work):
    files = {f: (work / f).read_bytes() for f in
             ("Helper.exe", "Watch.exe", "Entry.exe", "Check.exe", "Gauge.exe", "LabView.dll")}
    digest = hashlib.sha256(files["LabView.dll"]).hexdigest()
    setup = (GUEST / "prep.ps1").read_text(encoding="ascii")
    if setup.count("__LAB_DLL_SHA256__") != 1:
        raise ValueError("Missing or repeated lab checksum placeholder")
    files["prep.ps1"] = setup.replace("__LAB_DLL_SHA256__", digest).replace("\n", "\r\n").encode("ascii")
    return media(files)


def build(zig, output, manager, *, owner_trial, frozen_watch, observe_sign_in=False,
          display_probe=False, key_listener=False):
    # Keep the shortcut target intact until the compiler and any requested
    # media export succeed. Stage on the same volume for a single rename.
    if observe_sign_in and (not owner_trial or not output or manager or frozen_watch):
        raise ValueError("The observer is available only in a dedicated Windows trial image.")
    publish = owner_trial and manager is None and not observe_sign_in
    if publish:
        manager = REPO / "artifacts" / "windows" / "Always Locked Autologin.exe"
        if manager.resolve() != manager:
            raise ValueError("The Windows output path must not redirect to another location.")
        manager.parent.mkdir(parents=True, exist_ok=True)
    parent = manager.parent if publish else (output or manager).parent
    with tempfile.TemporaryDirectory(dir=parent, prefix="lab-build-") as folder:
        work = Path(folder)
        disk = compile_lab(zig, work, bool(manager) or frozen_watch or observe_sign_in,
                           frozen_watch=frozen_watch, owner_trial=owner_trial,
                           test_media=bool(output), observe_sign_in=observe_sign_in,
                           display_probe=display_probe, key_listener=key_listener)
        if output:
            with output.open("xb") as stream:
                stream.write(disk)
        if publish:
            (work / "Manager.exe").replace(manager)
        elif manager:
            with manager.open("xb") as stream:
                stream.write((work / "Manager.exe").read_bytes())
    return manager


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zig", type=Path, required=True)
    parser.add_argument("--output", type=Path, help="New QEMU .img outside the repository. Optional for --owner-trial.")
    parser.add_argument("--manager", type=Path, help="Export to a new .exe outside this checkout instead.")
    parser.add_argument("--owner-trial", action="store_true",
                        help="Build the Windows manager in artifacts/windows unless --manager selects a separate copy.")
    parser.add_argument("--frozen-watch", action="store_true",
                        help="Fault injection media only. Freeze the service at the first health check.")
    parser.add_argument("--observe-sign-in", action="store_true",
                        help="QEMU only. With --owner-trial and --output, include a desktop observer in the image. "
                             "Never export a standalone EXE or update the shortcut target.")
    parser.add_argument("--display-probe", action="store_true",
                        help="QEMU only. With --observe-sign-in, add the shared memory probe and leave input "
                             "unblocked on every second fallback boot.")
    parser.add_argument("--key-listener", action="store_true",
                        help="QEMU only. With --observe-sign-in, make the Startup test program report how test "
                             "keys and clicks reach an ordinary app.")
    args = parser.parse_args()
    if (args.display_probe or args.key_listener) and not args.observe_sign_in:
        parser.error("--display-probe and --key-listener require --observe-sign-in")
    if args.observe_sign_in and (not args.owner_trial or not args.output or args.manager):
        parser.error("--observe-sign-in requires --owner-trial and --output without --manager")
    if args.owner_trial and args.frozen_watch:
        parser.error("--owner-trial cannot inject a fault")
    if not args.output and not args.owner_trial:
        parser.error("Provide --output for lab builds")
    if args.frozen_watch and (args.manager or args.output.name.lower() != "frozen.img"):
        parser.error("Use --output <folder>/frozen.img without --manager for this fault test.")
    output = args.output.resolve() if args.output else None
    if output and (output.suffix.lower() != ".img" or output.is_relative_to(REPO) or output.exists()):
        parser.error("Provide a new .img path outside this checkout.")
    manager = args.manager.resolve() if args.manager else None
    if manager and (manager.suffix.lower() != ".exe" or manager.is_relative_to(REPO) or manager.exists()):
        parser.error("Provide a new .exe path outside this checkout.")
    if os.name != "nt":
        parser.error("The build requires a Windows host.")
    kernel = ctypes.windll.kernel32
    kernel.GetCurrentProcess.restype = ctypes.c_void_p
    process = ctypes.c_void_p(kernel.GetCurrentProcess())
    kernel.SetPriorityClass(process, 0x40)
    allowed, system = ctypes.c_size_t(), ctypes.c_size_t()
    if not kernel.GetProcessAffinityMask(process, ctypes.byref(allowed), ctypes.byref(system)):
        raise ctypes.WinError()
    cpu = 1 << (allowed.value.bit_length() - 1)
    if not kernel.SetProcessAffinityMask(process, ctypes.c_size_t(cpu)):
        raise ctypes.WinError()
    manager = build(args.zig.resolve(), output, manager,
                    owner_trial=args.owner_trial, frozen_watch=args.frozen_watch,
                    observe_sign_in=args.observe_sign_in, display_probe=args.display_probe,
                    key_listener=args.key_listener)
    if manager:
        print(f"Created the manager at {manager}")
    if output:
        print("Created test media. Enrol a disposable account inside the offline guest.")


if __name__ == "__main__":
    main()
