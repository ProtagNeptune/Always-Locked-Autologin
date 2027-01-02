# SPDX-License-Identifier: GPL-2.0-or-later
"""Offline checks for the QEMU display probe tools. No guest is started."""

from pathlib import Path
import re
import struct
import sys
import tempfile
import unittest
import zlib

REPO = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(REPO / "tests" / "qemu"), str(REPO / "scripts")]
import analyze_display as ad  # noqa: E402
import build_lab  # noqa: E402
import record_display as rd  # noqa: E402

MS = 1_000_000
OFFSET = 5_000_000_000  # host nanoseconds minus guest nanoseconds


def page(beat_ns, events, keys=0, controls=0):
    raw = bytearray(4096)
    rd.HEAD.pack_into(raw, 0, rd.MAGIC, 1, 10, 1, 240, 10_000_000, beat_ns // 100, 0, 0, 0,
                      0, 0, 0, 0, keys, 0, 0, 0, controls, len(events))
    for i, (at, kind, value) in enumerate(events):
        struct.pack_into("<qII", raw, rd.EVENTS + 16 * i, at // 100, kind, value)
    return bytes(raw)


def recording(folder, lit=()):
    """Unlocked from 1000 to 1100 ms and again at 3000 ms, in guest time."""
    events = [(0, 3, 0), (0, 4, 0), (998 * MS, 2, 0), (1000 * MS, 3, 16), (1001 * MS, 4, 16),
              (1098 * MS, 2, 16), (1100 * MS, 3, 0), (1101 * MS, 4, 0),
              (2998 * MS, 2, 0), (3000 * MS, 3, 0x111), (3001 * MS, 4, 0x111),
              (3200 * MS, 10, 33), (3233 * MS, 10, 0), (3302 * MS, 7, 1), (3405 * MS, 8, 1)]
    at = 3500 * MS
    (folder / "pages.bin").write_bytes(struct.pack("<qq", OFFSET + at, OFFSET + at + 1000) + page(at, events))
    samples = bytearray()
    for t in range(0, 3500, 4):
        mark = 12 if any(a <= t < b for a, b in lit) else 0
        samples += struct.pack("<qqB", OFFSET + t * MS, OFFSET + t * MS + MS, mark)
    (folder / "samples.bin").write_bytes(samples)
    (folder / "events.tsv").write_text(f"1\toffset\t{OFFSET}\t0\t0\t0\n"
                                       f"{OFFSET + 1050 * MS}\ttap\tkey\t0\t0\t0\n"
                                       f"{OFFSET + 3300 * MS}\ttap\tkey\t0\t0\t0\n"
                                       f"{OFFSET + 3400 * MS}\ttap\tclick\t0\t0\t0\n"
                                       f"2\tend\t875\t0\t0\n")


class DisplayProbe(unittest.TestCase):
    def test_page_layout_matches_the_header(self):
        source = (REPO / "tests/qemu/DisplayProbe.h").read_text()
        kinds = re.search(r"enum\n\{(.*?)\};", source, re.S)[1]
        names = re.findall(r"PROBE_(\w+)", re.sub(r"//.*", "", kinds))
        self.assertEqual([n.lower() for n in names], [ad.NAMES[i + 1] for i in range(len(names))])
        self.assertEqual(rd.HEAD.size, 128)
        self.assertEqual(rd.EVENTS % 8, 0)
        self.assertLessEqual(rd.EVENTS + 16 * 240, 4096)
        self.assertIn("events[240]", source)

    def test_clean_interval(self):
        with tempfile.TemporaryDirectory() as name:
            recording(Path(name), lit=[(3200, 3236)])
            result, window = ad.analyze(Path(name))
        self.assertEqual((window[1] - window[0]) // MS, 100)
        self.assertEqual(result["last_unlocked_ms"], 98)
        self.assertEqual(result["canary_before_unlock"], 0)
        self.assertEqual(result["flash_control"], [{"asked_ms": 33, "shown_ms": 33.0, "displayed_ms": 37.0}])
        self.assertLessEqual(result["cadence_interval"]["worst_ms"], 5)
        self.assertEqual(result["clock_late_at_most_ms"], 2)
        self.assertEqual((result["taps_in_interval"], result["taps_before_unlock"]), (1, 1))

    def test_exposure_and_missed_control_are_reported(self):
        with tempfile.TemporaryDirectory() as name:
            recording(Path(name), lit=[(1040, 1060)])
            result, _ = ad.analyze(Path(name))
        self.assertEqual(result["canary_before_unlock"], 5)
        self.assertIsNone(result["flash_control"][0]["displayed_ms"])

    def test_frame_deltas_rebuild_the_image(self):
        full = bytes(rd.FRAME)
        band = b"\xff\x00\xff\xff" * (rd.BAND // 4)
        with tempfile.TemporaryDirectory() as name:
            path = Path(name, "frames.bin")
            with path.open("wb") as f:
                for n, mask, data in ((1, (1 << 50) - 1, full), (2, 1 << 3, band)):
                    packed = zlib.compress(data, 1)
                    f.write(struct.pack("<IqqQII", n, n, n, mask, 0, len(packed)) + packed)
            images = [bytes(row[4]) for row in ad.frames(path)]
        self.assertEqual(images[0], full)
        self.assertEqual(images[1][3 * rd.BAND:4 * rd.BAND], band)
        self.assertEqual(images[1].count(band), 1)

    def test_probe_needs_the_observer(self):
        with self.assertRaisesRegex(ValueError, "require the sign-in observer"):
            build_lab.compile_lab(Path("zig"), Path("."), True, owner_trial=True, display_probe=True)
        with self.assertRaisesRegex(ValueError, "require the sign-in observer"):
            build_lab.compile_lab(Path("zig"), Path("."), True, owner_trial=True, key_listener=True)

    def test_release_build_calls_block_input_directly(self):
        source = (REPO / "src/native/Helper.c").read_text()
        self.assertEqual(source.count("DisplayProbe.h"), 1)
        before = source[:source.index("DisplayProbe.h")]
        self.assertTrue(before.rstrip().endswith('#ifdef LAB_DISPLAY_PROBE\n#include "../../tests/qemu/'))
        self.assertIn("#else\n#define holdInput BlockInput\n#endif", source)


if __name__ == "__main__":
    unittest.main()
