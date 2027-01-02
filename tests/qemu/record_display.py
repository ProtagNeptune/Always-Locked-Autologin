# SPDX-License-Identifier: GPL-2.0-or-later
"""Record a disposable QEMU guest's display and probe page on one host clock.

Reads video memory and the DisplayProbe.h page straight from the QEMU process,
so sampling never pauses the guest. Needs a second QMP socket on localhost.
Output stays in the lab: never commit frames or recordings.
"""

import argparse
import ctypes
from ctypes import wintypes as w
import json
from pathlib import Path
import queue
import re
import socket
import struct
import sys
import threading
import time
import zlib

WIDTH, HEIGHT = 1280, 800
FRAME = WIDTH * HEIGHT * 4
ROWS = 16
BAND = WIDTH * 4 * ROWS
MAGIC = bytes((0xA7 ^ (i * 29 + 3)) & 255 for i in range(32))
MAGENTA = b"\xff\x00\xff"
CANARY = [(y * WIDTH + x) * 4 for y in (40, 90, 140) for x in (1050, 1110, 1170, 1230)]
HEAD = struct.Struct("<32s4Iqq Q qq 4i 5i i".replace(" ", ""))
FIELDS = ("magic version pid session limit frequency beat utc worst_beat worst_query "
          "desk reading queries beats keys mouse paints input_ticks controls count").split()
EVENTS = (HEAD.size + 7) // 8 * 8

kernel = ctypes.WinDLL("kernel32", use_last_error=True)
psapi = ctypes.WinDLL("psapi", use_last_error=True)
crt = ctypes.cdll.msvcrt
crt.memcmp.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]
kernel.OpenProcess.restype = w.HANDLE
kernel.ReadProcessMemory.argtypes = [w.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t,
                                     ctypes.POINTER(ctypes.c_size_t)]
psapi.QueryWorkingSetEx.argtypes = [w.HANDLE, ctypes.c_void_p, w.DWORD]


class Qmp:
    def __init__(self, port):
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=10)
        self.file = self.sock.makefile("rb")
        self.lock = threading.Lock()
        self.file.readline()
        self.call("qmp_capabilities")

    def call(self, verb, **arguments):
        with self.lock:
            message = {"execute": verb}
            if arguments:
                message["arguments"] = arguments
            self.sock.sendall(json.dumps(message).encode() + b"\n")
            while True:
                line = self.file.readline()
                if not line:
                    raise EOFError("QMP closed")
                reply = json.loads(line)
                if "return" in reply or "error" in reply:
                    return reply.get("return", reply)

    def hmp(self, command):
        return self.call("human-monitor-command", **{"command-line": command})


def read(process, address, buffer, size):
    got = ctypes.c_size_t()
    return bool(kernel.ReadProcessMemory(process, address, buffer, size, ctypes.byref(got))) and got.value == size


def resident_runs(process, base, size):
    """Yield resident ranges so a scan never pages in unused guest RAM."""
    chunk = 8192
    for start in range(0, size, chunk * 4096):
        pages = min(chunk, (size - start) // 4096)
        info = (ctypes.c_uint64 * (pages * 2))()
        for i in range(pages):
            info[2 * i] = base + start + i * 4096
        if not psapi.QueryWorkingSetEx(process, info, ctypes.sizeof(info)):
            raise ctypes.WinError(ctypes.get_last_error())
        first = None
        for i in range(pages + 1):
            valid = i < pages and info[2 * i + 1] & 1
            if valid and first is None:
                first = i
            if not valid and first is not None:
                yield base + start + first * 4096, (i - first) * 4096
                first = None


def parse_page(raw):
    return dict(zip(FIELDS, HEAD.unpack_from(raw)))


def page_events(raw, page):
    rows = [struct.unpack_from("<qII", raw, EVENTS + 16 * i) for i in range(min(page["count"], page["limit"]))]
    return [r for r in rows if r[1]]


class Recorder:
    def __init__(self, args):
        self.args = args
        self.out = args.output
        self.out.mkdir(parents=True)
        self.qmp = Qmp(args.qmp)
        self.process = kernel.OpenProcess(0x100410, False, args.pid)
        if not self.process:
            raise ctypes.WinError(ctypes.get_last_error())
        blocks = self.qmp.hmp("info ramblock")
        (self.out / "ramblock.txt").write_text(blocks)
        self.vram = self.ram = None
        for line in blocks.splitlines():
            hva = re.findall(r"0x[0-9a-fA-F]+", line)
            if "vga.vram" in line:
                self.vram = int(hva[-1], 16)
            if "pc.ram" in line:
                self.ram, self.ram_size = int(hva[-1], 16), int(hva[-2], 16)
        if not self.vram or not self.ram:
            raise RuntimeError("Cannot find the guest memory blocks")
        self.stop = threading.Event()
        self.page_address = None
        self.latest = None
        self.work = queue.Queue()
        self.pending = 0
        self.log_lock = threading.Lock()
        self.log_file = (self.out / "events.tsv").open("w", encoding="ascii")
        self.arrivals = {}

    def log(self, kind, *values, at=None):
        with self.log_lock:
            print(at or time.perf_counter_ns(), kind, *values, sep="\t", file=self.log_file, flush=True)

    def writer(self):
        with (self.out / "frames.bin").open("wb") as data:
            while True:
                item = self.work.get()
                if item is None:
                    return
                n, begin, end, mask, mark, payload = item
                packed = zlib.compress(payload, 1)
                data.write(struct.pack("<IqqQII", n, begin, end, mask, mark, len(packed)) + packed)
                self.pending -= len(payload)

    def finder(self):
        """Look for a live probe page. Its history makes late discovery harmless."""
        buffer = ctypes.create_string_buffer(4 << 20)
        page = ctypes.create_string_buffer(4096)
        while not self.stop.is_set():
            if self.page_address or not self.armed():
                time.sleep(.05)
                continue
            try:
                self.scan(buffer, page)
            except OSError as error:
                self.log("scan_error", error.winerror)
                time.sleep(.2)

    def scan(self, buffer, page):
        began = time.perf_counter()
        for address, size in resident_runs(self.process, self.ram, self.ram_size):
            for offset in range(0, size, len(buffer)):
                part = min(len(buffer), size - offset)
                if self.stop.is_set() or not read(self.process, address + offset, buffer, part):
                    continue
                hit = ctypes.string_at(buffer, part).find(MAGIC)
                if hit < 0 or hit & 4095:
                    continue
                found = address + offset + hit
                read(self.process, found, page, 4096)
                first = parse_page(page.raw)["beat"]
                time.sleep(.06)
                read(self.process, found, page, 4096)
                if page.raw[:32] == MAGIC and parse_page(page.raw)["beat"] != first:
                    self.page_address = found
                    self.log("page", f"{time.perf_counter() - began:.3f}")
                    break
            if self.page_address or self.stop.is_set():
                break

    def armed(self):
        return "Trial vault_ready=1" in self.arrivals

    def serial(self):
        path = self.args.serial
        offset = path.stat().st_size if path.exists() else 0
        terms = ("Trial vault_ready=1", "Gauge automatic sid=", "Trial submitted=1", "Gauge WTS=7 ", "Gauge WTS=5 ",
                 "Gauge WTS=8 ", "userinit=", "explorer=", "RUN state=", "STARTUP state=", "Observe desktop=1")
        text = ""
        while not self.stop.is_set():
            with path.open("rb") as f:
                f.seek(offset)
                new = f.read()
            if new:
                now = time.perf_counter_ns()
                offset += len(new)
                text = text[-200:] + new.decode("ascii", "replace")
                for term in terms:
                    if term not in self.arrivals and term in text:
                        self.arrivals[term] = now
                        self.log("serial", term.strip(), at=now)
            time.sleep(.015)

    def tap(self, number):
        before = time.perf_counter_ns()
        if number % 2:
            kind = "key"
            for down in (True, False):
                self.qmp.call("input-send-event", events=[
                    {"type": "key", "data": {"down": down, "key": {"type": "qcode", "data": "f6"}}}])
        else:
            kind = "click"
            x, y = 1140, 100
            self.qmp.call("input-send-event", events=[
                {"type": "abs", "data": {"axis": "x", "value": round((x + number % 7) * 32767 / (WIDTH - 1))}},
                {"type": "abs", "data": {"axis": "y", "value": round(y * 32767 / (HEIGHT - 1))}},
                {"type": "btn", "data": {"button": "left", "down": True}}])
            self.qmp.call("input-send-event", events=[
                {"type": "btn", "data": {"button": "left", "down": False}}])
        self.log("tap", kind, time.perf_counter_ns() - before, at=before)

    def typist(self):
        """Optional input through sign-in, then a short control after unlock."""
        number = 0
        while self.args.input and not self.stop.is_set() and not (
                self.page_address or "Gauge automatic sid=" in self.arrivals):
            time.sleep(.004)
        began = time.monotonic()
        while self.args.input and not self.stop.is_set() and time.monotonic() - began < self.args.input:
            self.tap(number)
            number += 1
            time.sleep(.016 if time.monotonic() - began < 8 else .25)
        self.log("input_end", number)
        while not self.stop.is_set() and not (self.latest and self.latest["controls"]):
            time.sleep(.1)
        time.sleep(1)
        for i in range(10):
            if self.stop.is_set():
                return
            self.tap(i)
            time.sleep(.1)
        self.log("control_end", 10)

    def run(self):
        ctypes.WinDLL("winmm").timeBeginPeriod(1)
        sys.setswitchinterval(.0005)
        kernel.GetCurrentProcess.restype = w.HANDLE
        kernel.SetPriorityClass(w.HANDLE(kernel.GetCurrentProcess()), 0x4000)
        threads = [threading.Thread(target=t, daemon=True) for t in (self.finder, self.serial, self.typist)]
        writer = threading.Thread(target=self.writer)
        for t in threads + [writer]:
            t.start()
        frames = [ctypes.create_string_buffer(FRAME) for _ in range(2)]
        views = [memoryview(f).cast("B") for f in frames]
        page = ctypes.create_string_buffer(4096)
        current = n = dropped = failed = 0
        last_end = None
        offset = None
        last_state = None
        last_save = 0
        pages = (self.out / "pages.bin").open("wb", buffering=0)
        samples = (self.out / "samples.bin").open("wb")
        finish = time.monotonic() + self.args.seconds
        period = self.args.period / 1000
        due = time.perf_counter()
        stopfile = self.out / "stop"
        while time.monotonic() < finish:
            if n % 64 == 0 and stopfile.exists():
                break
            n += 1
            begin = time.perf_counter_ns()
            good = read(self.process, self.vram, frames[current], FRAME)
            end = time.perf_counter_ns()
            if not good:
                failed += 1
                self.log("failed", n, at=begin)
                if kernel.WaitForSingleObject(self.process, 0) == 0 or failed > 50:
                    break
                time.sleep(.01)
                continue
            mark = sum(views[current][p:p + 3] == MAGENTA for p in CANARY)
            samples.write(struct.pack("<qqB", begin, end, mark))
            mask = 0
            a, b = ctypes.addressof(frames[current]), ctypes.addressof(frames[current ^ 1])
            if last_end is None or crt.memcmp(a, b, FRAME):
                for i in range(HEIGHT // ROWS):
                    if last_end is None or crt.memcmp(a + i * BAND, b + i * BAND, BAND):
                        mask |= 1 << i
                payload = b"".join(views[current][i * BAND:(i + 1) * BAND]
                                   for i in range(HEIGHT // ROWS) if mask >> i & 1)
                if self.pending > 48 << 20:
                    dropped += 1
                    self.log("dropped", n, mark, at=begin)
                    # Keep the old image as the base so the next delta includes this change.
                else:
                    self.pending += len(payload)
                    self.work.put((n, begin, end, mask, mark, payload))
                    current ^= 1
            last_end = end
            if self.page_address:
                h0 = time.perf_counter_ns()
                ok = read(self.process, self.page_address, page, 4096)
                h1 = time.perf_counter_ns()
                raw = page.raw
                if not ok or raw[:32] != MAGIC:
                    self.log("page_lost")
                    self.page_address = None
                else:
                    info = parse_page(raw)
                    self.latest = info
                    # The beat happened before the read ended. The smallest lag bounds the clock offset.
                    lag = h1 - info["beat"] * 1_000_000_000 // info["frequency"]
                    if offset is None or lag < offset or lag > offset + 300_000_000:
                        offset = lag
                        self.log("offset", lag, info["beat"], info["utc"], h1 - h0, at=h1)
                    if lag - offset > 20_000_000:
                        self.log("stale", f"{(lag - offset) / 1e6:.1f}", at=h1)
                    state = tuple(info[k] for k in ("desk", "reading", "keys", "mouse", "controls", "count"))
                    if state != last_state or h1 - last_save > 1_000_000_000:
                        last_state, last_save = state, h1
                        pages.write(struct.pack("<qq", h0, h1) + raw)
            due += period
            wait = due - time.perf_counter()
            if wait > 0:
                time.sleep(wait)
            else:
                due = time.perf_counter()
        self.stop.set()
        self.work.put(None)
        writer.join()
        pages.close()
        samples.close()
        self.log("end", n, dropped, failed)
        self.log_file.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--qmp", type=int, required=True, help="Local port of a second QMP socket")
    parser.add_argument("--serial", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True, help="New folder outside the repository")
    parser.add_argument("--seconds", type=float, default=300)
    parser.add_argument("--period", type=float, default=4, help="Milliseconds between samples")
    parser.add_argument("--input", type=float, default=0, help="Send F6 and clicks for this many seconds")
    parser.add_argument("--reset", action="store_true", help="Reset the guest once recording is ready")
    args = parser.parse_args()
    if args.output.resolve().is_relative_to(Path(__file__).resolve().parents[2]):
        parser.error("Keep recordings outside the repository")
    recorder = Recorder(args)
    if args.reset:
        recorder.log("reset", recorder.qmp.call("system_reset"))
    recorder.run()


if __name__ == "__main__":
    main()
