# SPDX-License-Identifier: GPL-2.0-or-later
"""Summarise a record_display.py folder and export frames around sign-in."""

import argparse
import json
from pathlib import Path
import struct
import zlib

import record_display as rd

NAMES = {1: "ready", 2: "previous", 3: "begin", 4: "end", 5: "desk_previous", 6: "desk", 7: "key", 8: "mouse",
         9: "paint", 10: "mark", 11: "last_input", 12: "error"}
UNLOCKED, LOCKED = 1, 0


def png(path, raw):
    rgb = bytearray(len(raw) // 4 * 3)
    rgb[0::3], rgb[1::3], rgb[2::3] = raw[2::4], raw[1::4], raw[0::4]
    stride = rd.WIDTH * 3
    rows = b"".join(b"\0" + rgb[i:i + stride] for i in range(0, len(rgb), stride))

    def part(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + part(b"IHDR", struct.pack(">2I5B", rd.WIDTH, rd.HEIGHT, 8, 2, 0, 0, 0)) +
                     part(b"IDAT", zlib.compress(rows, 6)) + part(b"IEND", b""))


def frames(path):
    """Yield each saved change as (number, begin, end, canary points, image, changed rows)."""
    image = bytearray(rd.FRAME)
    with path.open("rb") as f:
        while head := f.read(36):
            n, begin, end, mask, mark, size = struct.unpack("<IqqQII", head)
            data = zlib.decompress(f.read(size))
            at = 0
            for i in range(rd.HEIGHT // rd.ROWS):
                if mask >> i & 1:
                    image[i * rd.BAND:(i + 1) * rd.BAND] = data[at:at + rd.BAND]
                    at += rd.BAND
            yield n, begin, end, mark, image, mask.bit_count() * rd.ROWS


def load_pages(path):
    raw = path.read_bytes()
    for i in range(0, len(raw) - 4111, 4112):
        h0, h1 = struct.unpack_from("<qq", raw, i)
        yield h0, h1, raw[i + 16:i + 4112]


def session(reading):
    return reading >> 4 & 15


def runs(samples, test):
    """Intervals of consecutive samples that pass. Ends are the neighbouring samples."""
    out, start, before = [], None, None
    for begin, end, mark in samples:
        if test(mark) and start is None:
            start = (before, begin)
        if not test(mark) and start:
            out.append((*start, last, end))
            start = None
        before = last = end
    if start:
        out.append((*start, last, None))
    return out


def analyze(folder):
    log = [line.split("\t") for line in (folder / "events.tsv").read_text().splitlines()]
    samples = list(struct.iter_unpack("<qqB", (folder / "samples.bin").read_bytes()
                                      [:(folder / "samples.bin").stat().st_size // 17 * 17]))
    pages = list(load_pages(folder / "pages.bin"))
    if not pages:
        return {"error": "No probe page"}, None
    final = pages[-1][2]
    info = rd.parse_page(final)
    lags = [(h1, h1 - rd.parse_page(raw)["beat"] * 10**9 // info["frequency"]) for _, h1, raw in pages]
    lags += [(int(r[0]), int(r[2])) for r in log if r[1] == "offset"]

    def host(qpc):
        """Convert guest QPC using the smallest lag seen within 20 seconds."""
        t = qpc * 10**9 // info["frequency"]
        near = [lag for at, lag in lags if abs(at - t - lag) < 20e9]
        return t + min(near or [lag for _, lag in lags])
    events = [(host(q), NAMES.get(kind, str(kind)), value) for q, kind, value in rd.page_events(final, info)]
    queries = [(t, name, value) for t, name, value in events if name in ("previous", "begin", "end")]
    first = next((i for i, e in enumerate(queries) if e[1] == "begin" and session(e[2]) == UNLOCKED), None)
    result = {"samples": len(samples), "dropped": int(log[-1][3]), "failed": int(log[-1][4]),
              "worst_beat_ms": info["worst_beat"] * 1e3 / info["frequency"],
              "worst_query_gap_ms": info["worst_query"] * 1e3 / info["frequency"],
              "errors": [hex(v) for _, n, v in events if n == "error"],
              "offset_spread_ms": (max(lags, key=lambda x: x[1])[1] - min(lags, key=lambda x: x[1])[1]) / 1e6}
    if first is None:
        result["error"] = "No unlocked reading"
        return result, None
    zero = queries[first][0]

    def ms(t):
        return None if t is None else round((t - zero) / 1e6, 2)
    locked = next((i for i in range(first, len(queries))
                   if queries[i][1] == "begin" and session(queries[i][2]) == LOCKED), None)
    close = queries[locked][0] if locked else zero
    unlock = next((t for t, n, v in queries[locked or 0:] if n == "begin" and session(v) == UNLOCKED), samples[-1][1])
    result["last_locked_before_ms"] = ms(queries[first - 1][0]) if first and queries[first - 1][1] == "previous" else None
    result["last_unlocked_ms"] = ms(queries[locked - 1][0]) if locked else None
    result["first_locked_ms"] = ms(close) if locked else None
    result["first_locked_end_ms"] = ms(queries[locked + 1][0]) if locked else None
    result["manual_unlock_ms"] = ms(unlock)
    result["transitions"] = [(ms(t), n, f"{v & 15}/{session(v)}/{v >> 8 & 15}") for t, n, v in queries]
    result["desktop"] = [(ms(t), n, v) for t, n, v in events if n.startswith("desk")]
    gaps = [(b[1] - a[0], a[1]) for a, b in zip(samples, samples[1:])]

    def worst(low, high):
        rows = [g for g, t in gaps if low <= t <= high]
        return {"samples": len(rows), "worst_ms": round(max(rows, default=0) / 1e6, 2),
                "median_ms": round(sorted(rows)[len(rows) // 2] / 1e6, 2) if rows else None}
    result["cadence_interval"] = worst(zero - 50e6, close + 50e6)
    result["cadence_until_unlock"] = worst(zero - 2e9, unlock)
    # A recording that begins with a reset still shows the previous session's desktop.
    started = min(t for t, _, _ in events)
    samples = [s for s in samples if s[0] >= started]
    seen = runs(samples, bool)
    result["canary_on_screen"] = [[ms(x) for x in r] for r in seen]
    result["canary_before_unlock"] = sum(1 for b, e, m in samples if m and e < unlock - 50e6)
    marks = [(t, v) for t, n, v in events if n == "mark"]
    result["flash_control"] = [
        {"asked_ms": v, "shown_ms": round((marks[i + 1][0] - t) / 1e6, 1) if i + 1 < len(marks) else None,
         # Windows composes the window later. Match a display run to the latest request before it.
         "displayed_ms": next((round(((r[2] if r[3] is None else r[3]) - r[1]) / 1e6, 1) for r in seen
                               if t <= r[1] < (marks[i + 2][0] if i + 2 < len(marks) else t + 600e6)), None)}
        for i, (t, v) in enumerate(marks) if v]
    for name in ("key", "mouse", "last_input", "paint"):
        result[name] = [(ms(t), v) for t, n, v in events if n == name]
    for name in ("keys", "mouse", "input_ticks", "controls", "count"):
        result["total_" + name] = info[name]
    early = [raw for _, h1, raw in pages if h1 < unlock - 50e6]
    result["default_input_before_unlock"] = {k: rd.parse_page(early[-1])[k] for k in ("keys", "mouse")} if early else None
    # Only pages read inside the interval count, so this is a lower bound.
    ticks = [rd.parse_page(raw)["input_ticks"] for h0, h1, raw in pages if zero <= h0 and h1 <= close + 8e6]
    result["input_ticks_in_interval"] = ticks[-1] - ticks[0] if ticks else None
    taps = [(int(r[0]), r[2]) for r in log if r[1] == "tap"]
    # A tap cannot arrive before it was sent, so the quickest arrival limits how late converted times can be.
    arrivals = [min((t - at for t, n, _ in events if n == ("key" if kind == "key" else "mouse") and 0 <= t - at < 100e6),
                    default=None) for at, kind in taps]
    arrivals = [a for a in arrivals if a is not None]
    result["clock_late_at_most_ms"] = round(min(arrivals) / 1e6, 2) if arrivals else None
    beats = [(h0, h1 - host(rd.parse_page(raw)["beat"])) for h0, h1, raw in pages if zero - 50e6 <= h0 <= close + 50e6]
    result["probe_age_in_interval"] = {"pages": len(beats), "worst_ms": round(max((b for _, b in beats), default=0) / 1e6, 2)}
    result["taps_in_interval"] = sum(zero <= t <= close for t, _ in taps)
    stale = [(ms(int(r[0])), float(r[2])) for r in log if r[1] == "stale"]
    result["guest_stalls"] = {"readings": len(stale), "in_interval": [s for s in stale if -50 <= s[0] <= ms(close) + 50]}
    result["taps_before_unlock"] = sum(t < unlock for t, _ in taps)
    result["serial"] = [(ms(int(r[0])), r[2]) for r in log if r[1] == "serial"]
    return result, (zero, close, unlock)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--frames", action="store_true", help="Export every changed frame near the interval")
    parser.add_argument("--before", type=float, default=1.5)
    parser.add_argument("--after", type=float, default=40)
    parser.add_argument("--limit", type=int, default=60)
    args = parser.parse_args()
    result, window = analyze(args.folder)
    if window:
        zero, close, unlock = window
        target = args.folder / "png"
        if args.frames:
            target.mkdir(exist_ok=True)
        rows, saved, lit = [], 0, 0
        for n, begin, end, mark, image, changed in frames(args.folder / "frames.bin"):
            at = (begin - zero) / 1e9
            if -args.before <= at <= args.after:
                rows.append((round(at * 1000, 1), changed, mark))
                # Large changes are the interesting ones. Spinner frames change few rows.
                if args.frames and saved < args.limit and (changed > 200 or -.1 <= at <= (close - zero) / 1e9 + .1):
                    png(target / f"{n:06}_{at * 1000:+09.1f}ms.png", image)
                    saved += 1
        result["frame_changes"] = rows
    (args.folder / "summary.json").write_text(json.dumps(result, indent=1))
    print(json.dumps(result))


if __name__ == "__main__":
    main()
