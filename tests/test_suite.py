# SPDX-License-Identifier: GPL-2.0-or-later
"""Replay a synthetic controller run without a VM, input or credentials."""
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import suite
from test_lab import RECURRING

BOOT = "BdsDxe: starting Boot0001 Windows Boot Manager\n"
SETUP = BOOT + """QA PASS wrong password left the original settings intact
QA PASS account ARSO on, machine policy unchanged
QA ARSO baseline=7 policy=[]
"""
FALLBACK = RECURRING.split("12:01:00.200")[0].replace("12:00:00.010", """12:00:00.006 First ready=1 pid=404
12:00:00.007 Second ready=1 pid=405
12:00:00.010""").replace("12:00:00.020", """12:00:00.018 Trial native_requested=1 pid=401
12:00:00.020""").replace("12:00:00.040", """12:00:00.039 Trial native_result_absent=1 pid=401
12:00:00.040""") + "12:00:33.000 VAULT sid=1 read=denied write=denied sample=unknown\n"
NOTICE = "12:01:00.200 Gauge WTS=8 sid=1 user=LabSeat state=1\n"
POLL = "12:01:00.620 Gauge n=1 sid=1 user=LabSeat state=1 sample=12:01:00.600/12:01:00.601\n"
UNLOCK = NOTICE + POLL


def captures():
    """Additional serial output after each action in the shared installation."""
    def boot(i):
        return BOOT + f"Boot event=27 record={i} when=2026-01-01T12:0{i}:00 type=0\nGauge LSA320 record=9 when=now\n"

    def decision(i, name):
        return UNLOCK + f"QA every decision={320 if i == 1 else 0} boot={i} opt-out=1 armed\nQA PASS {name}\n"

    yield "owneralways", SETUP + "QA PASS owneralways ready\n"
    yield "native", boot(1) + "Gauge ready\n" + FALLBACK[FALLBACK.index("12:00:04.220"):]
    yield "owneroff", decision(1, "owneroff") + boot(2) + "Boot event=41 absent\n" + FALLBACK
    yield "reset", boot(3) + "Boot event=41 record=88\n" + FALLBACK
    yield "ownerpower", decision(3, "ownerpower")
    yield "cold", boot(4) + FALLBACK
    yield "ownerhybrid", decision(4, "ownerhybrid")
    yield "hybrid", BOOT + FALLBACK.replace("Gauge ready", "Trial hybrid_wait_ms=85 pid=401")
    yield "ownerchange", decision(5, "ownerchange") + """QA verified boot=5 type=1
QA PASS changed guest password outside the app
"""
    yield "rejection", BOOT + FALLBACK.split("12:00:00.040")[0] + """12:00:00.040 Trial status=3221225581 pid=401
12:00:00.045 Input cancelled=1 pid=402
12:00:00.042 Input release_begin=1 pid=402
12:00:00.043 Input released=1 pid=402
"""
    yield "ownerrecover", """12:01:00.000 Gauge WTS=5 sid=1 user=LabSeat state=1
QA PASS every removed and account ARSO off
QA PASS ownerrecover
"""


def paused(seconds):
    prefix, rest = FALLBACK.split("12:00:00.039")
    minutes, s = divmod(3600 - seconds, 60)
    return (BOOT + prefix.replace("12:00:00.", f"11:{minutes:02}:{s:02}.") +
            "12:00:00.039" + rest + f"12:00:02.201 Input stall_ms={seconds*1000} pid=402\n")


class SuiteTests(unittest.TestCase):
    def test_unlock_waits_for_observer_and_reports_short_notification_delay(self):
        early = "12:01:00.010 Gauge n=1 sid=1 user=LabSeat state=1 sample=12:01:00.000/12:01:00.001\n"
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "pause125.log"
            prefix = paused(125)
            path.write_text(prefix)
            self.assertEqual(suite.check(root, "pause125", record=True), [])
            for tail in (NOTICE, NOTICE + POLL.replace("sid=1", "sid=2"), early + NOTICE):
                path.write_text(prefix + tail)
                self.assertIn("waiting for a completed", str(suite.check(root, "unlock125")))
            path.write_text(prefix + early + UNLOCK)
            leads = {}
            self.assertEqual(suite.check(root, "unlock125", replay=True, leads=leads), [])
            self.assertEqual(leads, {"pause125": 200})
            path.write_text(prefix + UNLOCK.rstrip())
            self.assertEqual(suite.check(root, "unlock125", replay=True), ["waiting for complete serial line"])
            # Even a short lead cannot excuse a poll sampled by checkpoint time.
            prefix += "12:01:00.005 Gauge n=1 sid=1 user=LabSeat state=0\n"
            retry = root / "retry"
            retry.mkdir()
            path = retry / "pause125.log"
            path.write_text(prefix)
            self.assertEqual(suite.check(retry, "pause125", record=True), [])
            path.write_text(prefix + early + UNLOCK)
            self.assertIn("inconclusive unlock timing", str(suite.check(retry, "unlock125", replay=True)))

    def test_pre_unlock_evidence_survives_replay(self):
        sample = "12:00:47.002 Gauge n=1 sid=1 user=LabSeat state=1 sample=12:00:47.000/12:00:47.001\n"
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "pause125.log"
            prefix = paused(125)
            path.write_text(prefix + sample)
            self.assertTrue(suite.check(root, "pause125", record=True))
            self.assertEqual(suite.check(root, "pause125", replay=True), ["missing pre-input checkpoint"])
            path.write_text(prefix)
            self.assertEqual(suite.check(root, "pause125", record=True), [])
            for tail in (sample + UNLOCK, NOTICE + sample.replace("12:00:47.002", "12:01:00.500") + POLL):
                path.write_text(prefix + tail)
                self.assertEqual(suite.check(root, "pause125", replay=True), [])
                self.assertIn("inconclusive unlock timing", str(suite.check(root, "unlock125", replay=True)))
            path.write_text(prefix + UNLOCK + sample.replace("12:00:47", "12:01:01"))
            self.assertEqual(suite.check(root, "unlock125", replay=True), [])
            path.write_text(prefix.replace("First ready", "First error") + UNLOCK)
            self.assertTrue(suite.check(root, "pause125", replay=True))

    def test_fresh_reset_and_session_boundaries(self):
        parts = dict(captures())
        text = "".join(parts[s] for s in ("owneralways", "native", "owneroff", "reset"))
        self.assertTrue(suite.check_main(text.replace("record=88", "absent"), "reset"))
        stale = text.replace("event=41 absent", "event=41 record=88")
        self.assertTrue(suite.check_main(stale, "reset"))
        other = "12:00:00.001 Gauge WTS=6 sid=9 user=other state=1\n"
        self.assertEqual(suite.locked(other + FALLBACK), [])
        self.assertTrue(suite.locked(other.replace("sid=9", "sid=1") + FALLBACK))
        rejected = parts["rejection"].replace("native_result_absent=1", "native_cleanup=0")
        self.assertEqual(suite.rejection(rejected, False), [])
        self.assertTrue(suite.rejection(rejected.replace("native_cleanup=0", "native_cleanup=5"), False))

    def test_restart_can_overtake_setup_callback(self):
        steps = dict(captures())
        setup = steps["owneralways"]
        self.assertEqual(suite.check_main(setup + BOOT, "owneralways"), [])
        self.assertTrue(suite.check_main(setup + BOOT, "native"))
        self.assertTrue(suite.check_main(setup + BOOT * 2, "owneralways"))
        late = setup + steps["native"]
        self.assertEqual(suite.check_main(late, "owneralways"), [])
        self.assertEqual(suite.check_main(late, "native"), [])
        self.assertTrue(suite.check_main(late.replace("PASS owneralways", "missing"), "owneralways"))

    def test_shared_disk_and_recovery(self):
        main = ""
        for step, evidence in captures():
            self.assertTrue(suite.check_main(main, step), step)
            main += evidence
            self.assertEqual(suite.check_main(main, step), [], step)
        for marker in ("type=1", "write=denied", "First ready", "QA PASS wrong password", "Input cancelled",
                       "Trial status=3221225581", "QA PASS every removed", "changed guest password"):
            self.assertTrue(suite.check_main(main.replace(marker, "missing"), "ownerrecover"), marker)
        self.assertTrue(suite.check_main(main + BOOT, "ownerrecover"))

    def test_pause_must_match_profile_and_phase(self):
        for profile in ("standard", "full"):
            self.assertEqual(suite.plan(profile).count("pause125"), 1)
        self.assertTrue(suite.locked(paused(125), pause=95))
        for seconds in (95, 125, 240):
            log = paused(seconds)
            self.assertEqual(suite.locked(log, pause=seconds), [])
            self.assertTrue(suite.locked(log + UNLOCK, pause=seconds))
            self.assertEqual(suite.locked(log + UNLOCK, pause=seconds, unlock=True), [])

    def test_quick_needs_trial_and_unlock(self):
        setup = SETUP + "QA Boot event=41 absent\nQA PASS ownerreset ready\n"
        trace = FALLBACK.replace("12:00:00.002", "12:00:00.001 Trial spent=1 pid=401\n12:00:00.002")
        trace = trace.replace("12:00:00.018", "12:00:00.017 Trial forgotten=1 pid=401\n12:00:00.018")
        main = setup + BOOT + trace + "Boot event=41 record=88\nGauge LSA320 record=7 when=now\n"
        self.assertEqual(suite.check_main(main, "reset-trial"), [])
        late = main.replace("12:00:00.017 Trial forgotten=1 pid=401\n", "").replace(
            "12:00:00.039", "12:00:00.030 Trial forgotten=1 pid=401\n12:00:00.039")
        self.assertIn("missing, reordered or mismatched provider events", suite.check_main(late, "reset-trial"))
        for baseline in ("record=88", "error", ""):
            self.assertTrue(suite.check_main(main.replace("absent", baseline, 1), "reset-trial"))
        self.assertEqual(suite.check_main(main.replace("absent", "record=64", 1), "reset-trial"), [])
        self.assertTrue(suite.check_main(main, "unlock-trial"))
        self.assertEqual(suite.check_main(main + UNLOCK, "unlock-trial"), [])
