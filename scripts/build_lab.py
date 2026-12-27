"""Build disposable QEMU test media. No host configuration or installation."""

import argparse
import ctypes
import hashlib
import os
from pathlib import Path
import secrets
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


def compile_lab(zig, work):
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

    # This random password belongs to a synthetic standard account in the guest.
    # Do not accept passwords from callers. The image and DLL contain the fixture.
    value = "".join(secrets.choice("0123456789") for _ in range(18))
    (work / "seat.h").write_text(f'#define TEST_DATA L"{value}"\n', encoding="ascii")
    cc = [zig, "cc", "-isystem", lib / "libc/include/any-windows-any", "-I", work,
          "-target", "x86_64-windows-gnu", "-O1", "-fno-stack-protector",
          "-fno-builtin", "-nostdlib", "-Wl,--subsystem,windows", "-fno-stack-check"]
    libs = ["-lkernel32", "-luser32", "-ladvapi32"]
    run(*cc, NATIVE / "Helper.c", "-o", "Helper.exe", "-Wl,--entry,WinMainCRTStartup",
        *libs, "-lwtsapi32", "-ldwmapi")
    run(*cc, "-shared", NATIVE / "LabView.c", "-o", "LabView.dll",
        "-Wl,--entry,_DllMainCRTStartup", *libs, "-lole32", "-lsecur32")
    cs = [csc, "/nologo", "/target:winexe"]
    run(*cs, "/out:Check.exe", GUEST / "check.cs")
    for name in ("Watch", "Entry", "Gauge"):
        source = GUEST if name == "Gauge" else MANAGED
        run(*cs, "/r:System.ServiceProcess.dll", f"/out:{name}.exe", source / f"{name}.cs",
            MANAGED / "state.cs", MANAGED / "common.cs", MANAGED / "Scope.cs")
    files = {f: (work / f).read_bytes() for f in
             ("Helper.exe", "Watch.exe", "Entry.exe", "Check.exe", "Gauge.exe", "LabView.dll")}
    digest = hashlib.sha256(files["LabView.dll"]).hexdigest()
    setup = (GUEST / "prep.ps1").read_text(encoding="ascii")
    if setup.count("__LAB_DLL_SHA256__") != 1:
        raise ValueError("Missing or repeated lab checksum placeholder")
    files["prep.ps1"] = setup.replace("__LAB_DLL_SHA256__", digest).replace("\n", "\r\n").encode("ascii")
    files["seat.txt"] = value.encode("ascii")
    return media(files)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zig", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True, help="New .img file outside the repository")
    args = parser.parse_args()
    output = args.output.resolve()
    if output.suffix.lower() != ".img" or output.is_relative_to(REPO) or output.exists():
        parser.error("Provide a new .img path outside this checkout.")
    if os.name != "nt":
        parser.error("The guest build requires a Windows host.")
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
    with tempfile.TemporaryDirectory(dir=output.parent, prefix="lab-build-") as folder:
        disk = compile_lab(args.zig.resolve(), Path(folder))
    with output.open("xb") as stream:
        stream.write(disk)
    print("Created test media. Protect and discard it with the guest disk.")


if __name__ == "__main__":
    main()
