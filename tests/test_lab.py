"""Synthetic event streams and FAT image checks, with no Windows setup."""

from pathlib import Path
import struct
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from build_lab import media
from verify_boots import analyse, analyse_log, sessions


TRACE = """12:00:00.000 Gauge ready
12:00:00.010 Input held=1 pid=402
12:00:00.020 Trial submitted=1 pid=401
12:00:00.040 Trial status=0 pid=401
12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=1
12:00:02.201 Gauge WTS=7 sid=1 user=LabSeat state=0
12:00:02.204 Watch lock-confirmed sid=1 state=0
12:00:03.011 Entry route=automatic sid=1 n=1
12:00:03.200 Entry released state=0 shell=False
12:00:04.220 Gauge n=1 sid=1 user=LabSeat state=0 explorer=26@12:00:04.200
2026-01-01T12:00:30.401 RUN state=0 pid=11 app=RUN sid=1 born=1
2026-01-01T12:00:32.023 STARTUP state=0 pid=12 app=STARTUP sid=1 born=2
12:00:35.000 Gauge n=1 sid=1 user=LabSeat state=0 t3 code (beta)=35@12:00:34.900
2026-01-01T12:00:39.600 T3-WINDOW state=0 pid=35 app=STARTUP
12:01:00.200 Gauge WTS=8 sid=1 user=LabSeat state=1
"""


class BootTests(unittest.TestCase):
    def check(self, text):
        return analyse(next(sessions(text)), require_app=True)

    def test_repeated_boot(self):
        boots = list(sessions("firmware\n" + TRACE + TRACE))
        self.assertEqual(len(boots), 2)
        for events in boots:
            result = analyse(events, require_app=True)
            self.assertTrue(result["pass"], result)
            self.assertEqual(result["lock_ms"], 1201)
            self.assertEqual(result["app_after_lock_ms"], 32699)

    def test_missing_or_unrelated_evidence(self):
        for old, new in [
            ("pid=35 app=STARTUP", "pid=99 app=STARTUP"),
            ("Trial submitted=1", "Trial cancelled=1"),
            ("Trial status=0", "Trial status=1"),
            ("Input held=1", "Input held=0"),
            ("WTS=7 sid=1", "WTS=7 sid=2"),
            ("state=0 shell=False", "state=0 shell=True"),
            ("lock-confirmed", "lock-requested"),
            ("RUN state=0", "RUN state=1"),
            ("STARTUP state=0", "STARTUP state=1"),
            ("T3-WINDOW state=0", "T3-WINDOW state=1"),
            ("@12:00:04.200", "@12:00:01.500"),
            ("@12:00:34.900", "@12:00:01.000"),
            ("12:00:35.000", "12:00:34.000 Gauge WTS=8 sid=1 user=LabSeat state=1\n12:00:35.000"),
            ("Trial submitted=1", "Trial submitted=1\n12:00:00.030 Trial submitted=1"),
        ]:
            with self.subTest(old=old):
                self.assertFalse(self.check(TRACE.replace(old, new))["pass"])

    def test_no_evidence_carried_between_boots(self):
        first, second = list(sessions(TRACE + "13:10:00.000 Gauge ready\n"))
        self.assertTrue(analyse(first)["pass"])
        self.assertFalse(analyse(second)["pass"])

    def test_resume_without_service_start(self):
        resume = "13:45:00.000 Gauge n=1 sid=3 user=empty state=0\n13:45:00.100 Trial offer=0 pid=9"
        self.assertFalse(analyse_log(resume)[0]["pass"])

    def test_optional_app(self):
        trace = TRACE.split("12:00:35.000")[0]
        self.assertTrue(analyse(next(sessions(trace)))["pass"])
        self.assertFalse(self.check(trace)["pass"])


class MediaTests(unittest.TestCase):
    def test_fat_mirrors_and_cluster_chain(self):
        data = b"q" * 1200
        disk = media({"Helper.exe": data, "Check.exe": b"next"})
        self.assertEqual(disk[510:512], b"\x55\xaa")
        self.assertEqual(disk[512:65*512], disk[65*512:129*512])
        self.assertEqual(struct.unpack_from("<3H", disk, 516), (3, 65535, 65535))
        self.assertEqual(disk[129*512:129*512+11], b"HELPER  EXE")
        self.assertEqual(disk[161*512:161*512+1200], data)
        self.assertEqual(disk[165*512:165*512+4], b"next")

    def test_duplicate_or_invalid_entry(self):
        for files in ({"A.bin": b"X", "a.BIN": b"Y"}, {"wrongName.exe": b"Z"}):
            with self.assertRaises(ValueError):
                media(files)


if __name__ == "__main__":
    unittest.main(verbosity=2)
