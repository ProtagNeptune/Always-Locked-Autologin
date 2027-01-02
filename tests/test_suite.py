# SPDX-License-Identifier: GPL-2.0-or-later
"""Replay a synthetic controller run without a VM, input or credentials."""
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import suite
from test_lab import RECURRING, RESET_EVENTS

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
POLL = ("12:01:00.620 Gauge n=1 sid=1 user=LabSeat state=1 explorer=26@12:00:04.200 "
        "sample=12:01:00.600/12:01:00.601\n")
RUN_RETURN = "12:01:00.150 FOLLOW state=1 pid=11 app=RUN sid=1 born=1\n"
STARTUP_RETURN = "12:01:00.320 FOLLOW state=1 pid=12 app=STARTUP sid=1 born=2\n"
UNLOCK = RUN_RETURN + NOTICE + STARTUP_RETURN + POLL


def captures():
    """Additional serial output after each action in the shared installation."""
    def boot(i):
        return BOOT + f"Boot event=27 record={i} when=2026-01-01T12:0{i}:00 type=0\nGauge LSA320 record=9 when=now\n"

    def decision(i, name):
        return UNLOCK + f"QA every decision={320 if i == 1 else 0} boot={i} opt-out=1 armed\nQA PASS {name}\n"

    yield "owneralways", SETUP + "QA PASS owneralways ready\n"
    yield "native", boot(1) + "Gauge ready\n" + FALLBACK[FALLBACK.index("12:00:04.220"):]
    yield "owneroff", decision(1, "owneroff") + boot(2) + "Boot event=41 absent\n" + FALLBACK
    yield "reset", (boot(3) + "Boot event=41 record=88 when=2026-01-01T12:03:02\n"
                    "Boot event=6008 record=71 when=2026-01-01T12:03:09\n" + FALLBACK)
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
    def test_only_a_fresh_nonzero_event_41_can_identify_a_windows_stop(self):
        setup = "QA Boot event=41 absent\n"

        def capture(value):
            return RESET_EVENTS.replace("12:00:02", "12:00:02 stopcode=" + value)

        self.assertEqual(suite.v.recorded_stop_code(setup, capture("128")), 128)
        for value in ("0", "unknown"):
            self.assertTrue(suite.v.fresh_reset(setup, capture(value)))
            self.assertIsNone(suite.v.recorded_stop_code(setup, capture(value)))
        for value in ("-1", "4294967296", "128 stopcode=128", "128x", ""):
            self.assertFalse(suite.v.fresh_reset(setup, capture(value)))
        self.assertIsNone(suite.v.recorded_stop_code(capture("128"), capture("128")))
        self.assertIsNone(suite.v.recorded_stop_code(setup, RESET_EVENTS))
        self.assertIsNone(suite.v.recorded_stop_code(setup, capture("128") + capture("128")))

    def test_stop_code_check_is_only_for_completed_crash_captures(self):
        for args in (["crash"], ["full", "."], ["crash", ".", "--step", "reset-recurring"],
                     ["crash", ".", "--record"], ["crash", ".", "--require-stop-code", "0"],
                     ["crash", ".", "--require-stop-code", "0x100000000"]):
            argv = ["suite", *args]
            if "--require-stop-code" not in argv:
                argv.extend(["--require-stop-code", "128"])
            with self.subTest(argv=argv), patch.object(sys, "argv", argv), redirect_stderr(StringIO()) as err:
                with self.assertRaises(SystemExit) as failure:
                    suite.main()
                self.assertEqual(failure.exception.code, 2)
                self.assertIn("--require-stop-code needs", err.getvalue())

    def test_switch_monitor_registration(self):
        header = "23:59:59.600 Gauge desktop_events=1\n"
        ready = "23:59:59.700 Observe ready=1 pid=17\n"
        monitor = "23:59:59.701 Observe switch_monitor=1 pid=17\n"
        submit = "00:00:00.001 Trial submitted=1 pid=18\n"

        def findings(boot, tail=""):
            return [e for e in suite.locked_start(boot, tail) if "desktop switch" in e]

        self.assertEqual(findings(header), [])  # Windows-managed sign-in
        self.assertEqual(findings(ready + submit), [])  # Earlier observer
        self.assertEqual(findings(header + ready + monitor + submit), [])
        self.assertTrue(findings(ready + monitor + submit, header))
        for bad in ("", header * 2, header.replace("events=1", "events=2")):
            self.assertTrue(findings(bad + ready + monitor + submit))
        for bad in ("", monitor * 2, monitor.replace("=17", "=19"), monitor.replace("monitor=1", "monitor=0"),
                    monitor.replace(".701", ".699"), monitor.replace("23:59:59.701", "00:00:00.001")):
            self.assertTrue(findings(header + ready + bad + submit))

    def test_switch_delivery_during_and_after_startup(self):
        boot = ("23:59:59.600 Gauge desktop_events=1\n"
                "23:59:59.700 Observe ready=1 pid=17\n"
                "23:59:59.700 Observe switch_monitor=1 pid=17\n"
                "23:59:59.800 Trial submitted=1 pid=18\n"
                "23:59:59.900 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
                "00:00:00.010 Gauge WTS=7 sid=1 user=LabSeat state=0\n")
        tick = "00:00:00.020 Observe switch_tick=4294967295 pid=17\n"
        desk = "00:00:00.020 Observe switch_desk=0 pid=17\n"
        pair = tick + desk
        # A switch matters even when Winlogon is back by delivery.
        self.assertIn("desktop switch notification", suite.locked_start(boot + pair)[0])
        self.assertIn("delayed report", suite.locked_start(boot, pair.replace(".020", ".010"))[0])
        self.assertEqual(suite.locked_start(boot, pair.replace("desk=0", "desk=1")), [])
        self.assertTrue(any("incomplete" in e for e in suite.locked_start(boot + tick, desk)))
        for bad in (tick, desk, desk + tick, tick + desk.replace("=17", "=19"),
                    tick + desk.replace(".020", ".021"), pair.replace("desk=0", "desk=3"),
                    pair.replace("4294967295", "4294967296")):
            with self.subTest(bad=bad):
                self.assertTrue(any("switch callback" in e for e in suite.locked_start(boot, bad)))

    def test_strict_observer_must_survive_handoff(self):
        boot = """23:59:59.600 Gauge observer enabled trace=deferred
Callback timing=2
23:59:59.700 Observe ready=1 pid=17
23:59:59.710 Observe session=1 pid=17
23:59:59.710 Observe console_begin=1 pid=17
23:59:59.710 Observe query_begin=0 pid=17
23:59:59.712 Observe state=0 pid=17
23:59:59.712 Observe query_end=0 pid=17
23:59:59.712 Observe console_end=1 pid=17
23:59:59.800 Trial submitted=1 pid=18
00:00:00.010 Gauge WTS=5 sid=1 user=LabSeat state=0
00:00:00.012 Observe WTS=5 pid=17
00:00:00.020 Observe WTS=7 pid=17
00:00:00.040 Input released=1 pid=19
"""
        pulse = "00:00:02.701 Observe sample=0 pid=17\n00:00:02.702 Observe gap=81 pid=17\n"

        def observer_errors(before, after=""):
            return [e for e in suite.locked_start(before, after) if "desktop observer" in e]

        self.assertEqual(observer_errors(boot + pulse), [])
        self.assertTrue(observer_errors(boot, pulse))
        for bad in (boot, boot + pulse.splitlines()[0], boot + pulse.replace("gap=81 pid=17", "gap=81 pid=22"),
                    boot + pulse.replace("02.701", "00.040"), boot.replace("WTS=7", "WTS=4") + pulse,
                    boot.replace("Observe WTS=5", "Observe WTS=1") + pulse,
                    boot.replace("00:00:00.040", "23:59:59.600") + pulse,
                    boot.replace("59.700", "59.800") + pulse, boot + pulse.replace("02.702", "02.700")):
            with self.subTest(bad=bad):
                self.assertTrue(observer_errors(bad))

    def test_callback_and_poll_console_ownership(self):
        prefix = ("12:00:00.000 Gauge observer enabled trace=deferred\nCallback timing=2\n"
                  "12:00:00.110 Gauge WTS=5 sid=1 user=LabSeat state=0 sample=12:00:00.105/12:00:00.106\n"
                  "Callback reason=5 sid=1 entered=12:00:00.100 sample=12:00:00.105/12:00:00.106 console=1/1/1\n")
        tail = POLL.replace(" sample=", " console=1/1 sample=")
        self.assertEqual(suite.check_callbacks(prefix, tail, strict=True), [])
        for ids in ("-1/1/1", "1/2/1", "1/1/2"):
            changed = prefix.replace("console=1/1/1", "console=" + ids)
            self.assertTrue(suite.check_callbacks(changed, tail, strict=True))
            self.assertEqual(suite.check_callbacks(changed, tail, strict=False), [])
        for poll in (POLL, tail.replace("1/1 ", "1/-1 "), tail.replace("1/1 ", "2/1 "),
                     tail.replace("1/1 ", "1/1 console=1/1 ")):
            self.assertTrue(suite.check_callbacks(prefix, poll, strict=True))
        for bad in (prefix.replace("timing=2", "timing=1"), prefix.replace(" console=1/1/1", "")):
            self.assertTrue(suite.check_callbacks(bad, tail, strict=False))
        unlock = NOTICE + ("Callback reason=8 sid=1 entered=12:01:00.100 "
                           "sample=12:01:00.120/12:01:00.130 console=1/1/1\n")
        detach = ("12:01:02.120 Gauge WTS=2 sid=1 user=empty state=-1\n"
                  "Callback reason=2 sid=1 entered=12:01:02.100 sample=12:01:02.100/12:01:02.120 console=-1/-1/-1\n")
        self.assertIn("changed", suite.check_callbacks(prefix, detach, strict=True)[0])
        self.assertEqual(suite.check_callbacks(prefix, unlock + detach, strict=True), [])
        late = detach.replace("entered=12:01:02.100", "entered=12:00:00.100")
        self.assertTrue(suite.check_callbacks(prefix, unlock + late, strict=True))
        self.assertTrue(suite.check_callbacks(prefix, detach.replace("-1/-1/-1", "1/1/1"), strict=True))

    def test_console_brackets_around_native_query(self):
        rows = ("session=1", "console_begin=1", "query_begin=0", "state=0", "query_end=0", "console_end=1")
        query = "".join(f"12:00:00.00{int(i >= 3)} Observe {field} pid=17\n" for i, field in enumerate(rows))
        header = "Callback timing=2\n12:00:00.005 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        self.assertEqual(suite.locked_start(header + query), [])
        for bad in (query.replace("session=1", "session=2"), query.replace("console_begin=1", "console_begin=4294967295"),
                    query.replace("console_end=1", "console_end=2"), query.replace("session=1 pid=17", "session=1 pid=18"),
                    query.replace(".001 Observe console_end", ".002 Observe console_end"),
                    query.splitlines(keepends=True)[0], "".join(query.splitlines(keepends=True)[:-1])):
            self.assertTrue(suite.locked_start(header + bad))
        self.assertTrue(suite.locked_start(header.replace("timing=2", "timing=1") + query))
        delayed = "12:00:00.002 Observe console_end=2 pid=17\n"
        self.assertIn("delayed report", suite.locked_start(header + query, delayed)[0])

    def test_rejection_checks_deferred_input_even_without_logon(self):
        boot = dict(captures())["rejection"]
        header = "12:00:00.001 Gauge input_trace=deferred\n"
        footer = "12:00:00.046 Input flushed=1 pid=402\n"
        self.assertTrue(suite.rejection(header + boot, False))
        report = boot.replace("12:00:00.045 Input cancelled", footer + "12:00:00.045 Input cancelled")
        self.assertEqual(suite.rejection(header + report, False), [])
        self.assertTrue(suite.rejection(header + report.replace("flushed=1", "overflow=1"), False))

    def test_replay_checks_service_entry_without_extending_unlock_deadline(self):
        prefix = paused(125).replace(BOOT, BOOT + "11:57:54.000 Gauge observer enabled trace=deferred\n"
                                     "Callback timing=1\n11:57:54.001 Gauge input_trace=deferred\n")
        prefix = prefix.replace("12:00:02.198 Input locked=1 pid=402\n",
                                "12:00:02.198 Input locked=1 pid=402\n12:00:02.200 Input flushed=2 pid=402\n")
        for stamp in ("11:57:55.002", "11:57:55.015"):
            prefix = prefix.replace(stamp, f"{stamp} Trial watch_locked_sid=1 pid=401\n{stamp}")
        for reason, stamp, state in (("5", "12:00:01.000", "1"), ("7", "12:00:02.201", "0")):
            row = f"{stamp} Gauge WTS={reason} sid=1 user=LabSeat state={state}"
            sample = f" sample={stamp}/{stamp}"
            prefix = prefix.replace(row, row + (sample if reason == "5" else "") +
                                    f"\nCallback reason={reason} sid=1 entered={stamp}{sample}")
        callback = "Callback reason=8 sid=1 entered=12:01:00.100 sample=12:01:00.120/12:01:00.130\n"
        tail = UNLOCK.replace(NOTICE, NOTICE + callback)
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "pause125.log"
            path.write_text(prefix)
            self.assertEqual(suite.check(root, "pause125", record=True), [])
            path.write_text(prefix + tail)
            self.assertEqual(suite.check(root, "pause125", replay=True), [])
            path.write_text(prefix + tail.replace("12:01:00.100", "12:00:33.000"))
            self.assertIn("predate", suite.check(root, "pause125", replay=True)[0])
            path.write_text(prefix + tail.replace(NOTICE, POLL + NOTICE.replace("00.200", "01.601")) +
                            POLL.replace("12:01:00.", "12:01:02."))
            self.assertEqual(suite.check(root, "pause125", replay=True), [])
            self.assertTrue(any("unlock timing" in e for e in suite.check(root, "unlock125", replay=True)))

    def test_failed_attempt_reports_callback_entries_without_accepting_early_lock(self):
        boot = ("23:59:59.900 Gauge observer enabled trace=deferred\nCallback timing=2\n"
                "00:00:00.010 Gauge WTS=7 sid=1 user=LabSeat state=0\n"
                "Callback reason=7 sid=1 entered={lock} sample=00:00:00.008/00:00:00.009 console=1/1/1\n"
                "00:00:00.012 Gauge WTS=5 sid=1 user=LabSeat state=0 sample=00:00:00.011/00:00:00.012\n"
                "Callback reason=5 sid=1 entered=23:59:59.999 sample=00:00:00.011/00:00:00.012 console=1/1/1\n")
        for entered, order in (("00:00:00.001", "sign-in callback entered first"),
                               ("23:59:59.998", "lock callback entered first"),
                               ("23:59:59.999", "callback entry order uncertain")):
            with self.subTest(entered=entered):
                capture = boot.format(lock=entered)
                errors = suite.locked(capture)
                self.assertIn("log lists lock (00:00:00.010) before sign-in (00:00:00.012)", errors)
                self.assertTrue(any(order in e and entered in e for e in errors), errors)
                self.assertEqual(suite.check_callbacks(capture, "", strict=False), [])

    def test_callback_clock_and_checkpoint(self):
        prefix = ("23:59:58.000 Gauge observer enabled trace=deferred\nCallback timing=1\n"
                  "23:59:59.100 Gauge WTS=5 sid=1 user=LabSeat state=0 sample=23:59:59.020/23:59:59.090\n"
                  "Callback reason=5 sid=1 entered=23:59:59.010 sample=23:59:59.020/23:59:59.090\n")
        tail = ("00:00:00.010 Gauge WTS=8 sid=1 user=LabSeat state=1\n"
                "Callback reason=8 sid=1 entered=23:59:59.101 sample=23:59:59.999/00:00:00.010\n")
        self.assertEqual(suite.check_callbacks(prefix, tail, strict=True), [])
        tied = tail.replace("59.101", "59.100")
        for bad in (tied, tail.replace("59.101", "59.099"), tail.split("Callback")[0],
                    tail.replace("reason=8", "reason=7"), tail.replace("sid=1", "sid=2", 1),
                    tail.replace("23:59:59.999", "24:00:00.000"), tail.replace("59.999", "59.098"),
                    tail.replace("/00:00:00.010", "/00:00:00.011"), tail + tail.split("\n")[1]):
            with self.subTest(bad=bad):
                self.assertTrue(suite.check_callbacks(prefix, bad, strict=False))
        self.assertEqual(suite.check_callbacks(prefix, tied.replace("sid=1", "sid=2"), strict=True), [])
        switch = tied.replace("=8 ", "=15 ")
        self.assertTrue(suite.check_callbacks(prefix, switch, strict=True))
        self.assertEqual(suite.check_callbacks(prefix, switch, strict=False), [])
        for bad in (prefix.replace("Callback timing=1\n", ""), prefix + "Callback timing=1\n",
                    prefix.replace("59.020", "59.019", 1), prefix.replace("trace=deferred", "")):
            self.assertTrue(suite.check_callbacks(bad, tail, strict=True))
        report, detail = tail.split("Callback")
        self.assertTrue(suite.check_callbacks(prefix + report, "Callback" + detail, strict=True))
        lock = tail.replace("=8 ", "=7 ").replace("state=1", "state=0")
        for entered in ("59.010", "59.090"):
            overlap = lock.replace("59.101", entered)
            self.assertTrue(suite.check_callbacks(prefix + overlap, "", strict=True))
            self.assertTrue(suite.check_callbacks(prefix, overlap, strict=True))
            self.assertEqual(suite.check_callbacks(prefix + overlap, "", strict=False), [])
        self.assertEqual(suite.check_callbacks(prefix + lock, "", strict=True), [])

    def test_strict_replay_requires_original_apps_and_shell_at_unlock(self):
        prefix = paused(125).replace("user=LabSeat state=1", "user=LabSeat state=0")
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "pause125.log"
            path.write_text(prefix)
            self.assertEqual(suite.check(root, "pause125", record=True), [])
            for tail in (UNLOCK.replace("born=1", "born=3"), UNLOCK.replace("pid=12", "pid=13"),
                         UNLOCK.replace("sid=1 born=2", "sid=2 born=2"), UNLOCK.replace("26@", "27@"),
                         UNLOCK.replace("04.200", "04.201"), UNLOCK + STARTUP_RETURN,
                         UNLOCK.replace("00.600/", "00.199/"),
                         RUN_RETURN + NOTICE + POLL + BOOT + STARTUP_RETURN,
                         UNLOCK.replace(RUN_RETURN, ""), UNLOCK.replace("12:01:00.150", "12:00:59.199"),
                         NOTICE + "12:01:00.250 Gauge WTS=6 sid=1 user=empty state=1\n" + UNLOCK):
                with self.subTest(tail=tail):
                    path.write_text(prefix + tail)
                    self.assertTrue(suite.check(root, "pause125", replay=True, require_locked_start=True))
            path.write_text(prefix + UNLOCK + "12:01:01.000 Gauge WTS=6 sid=1 user=empty state=1\n")
            self.assertEqual(suite.check(root, "pause125", replay=True, require_locked_start=True), [])

    def test_program_unlock_across_midnight_and_delayed_readings(self):
        prefix = FALLBACK.replace("12:00:", "23:59:")
        tail = UNLOCK.replace("12:01:", "00:00:").replace("12:00:", "23:59:")
        self.assertEqual(suite.check_startup_apps(prefix, tail), [])
        too_early = tail.replace("00:00:00.150", "23:59:58.900")
        self.assertIn("timing", suite.check_startup_apps(prefix, too_early)[0])
        self.assertTrue(suite.check_startup_apps(prefix + RUN_RETURN, tail))
        self.assertTrue(suite.check_startup_apps(prefix, tail + "00:00:09.000 Gauge WTS=5 sid=1 user=LabSeat state=1\n"))

    def test_program_state_before_input_cannot_be_ignored(self):
        logon = "12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        prefix = logon + "12:00:32.000 Gauge n=1 sid=1 user=LabSeat state=0\n"
        for label in ("FOLLOW", "T3-WINDOW"):
            for state in ("1", "-1", "unknown"):
                event = f"12:00:32.000 {label} state={state} pid=12 app=STARTUP sid=1 born=2\n"
                with self.subTest(event=event):
                    self.assertIn("startup program", suite.locked_start(prefix + event)[0])
                    self.assertIn("delayed report", suite.locked_start(prefix, event)[0])
        self.assertEqual(suite.locked_start(prefix + RUN_RETURN.replace("state=1", "state=0")), [])

    def test_window_receipts_use_the_handler_time(self):
        prefix = ("12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
                  "12:00:02.000 Window 12:00:01.900 ready state=0 desk=9 pid=53\n"
                  "12:00:32.000 Gauge n=1 sid=1 user=LabSeat state=0\n")
        click = "12:01:01.000 Window 12:01:00.500 click state=1 desk=1 pid=53\n"
        key = "12:01:02.000 Window 12:01:01.500 F6 state=1 desk=1 pid=53\n"
        control = NOTICE + click + key
        self.assertEqual(suite.locked_start(prefix, control), [])
        for action in (click, key):
            with self.subTest(action=action):
                findings = suite.locked_start(prefix + action, control)
                self.assertIn("before manual unlock", " ".join(findings))
        delayed = "12:01:02.500 Window 12:00:31.999 background state=1 desk=9 pid=53\n"
        self.assertIn("test window could not confirm", " ".join(suite.locked_start(prefix, control + delayed)))
        for stamp in ("12:00:59.999", "12:01:00.200", "12:01:01.001"):
            with self.subTest(stamp=stamp):
                late = control.replace("12:01:00.500", stamp)
                self.assertIn("window", " ".join(suite.locked_start(prefix, late)))

    def test_window_control_requires_both_inputs_and_one_identity(self):
        ready = "23:59:58.000 Window 23:59:57.900 ready state=0 desk=9 pid=53\n"
        unlock = NOTICE.replace("12:01:00.200", "23:59:59.999")
        click = "00:00:01.000 Window 00:00:00.500 click state=1 desk=1 pid=53\n"
        key = "00:00:02.000 Window 00:00:01.500 F6 state=1 desk=1 pid=53\n"

        def events(text):
            return [suite.v.EVENT.fullmatch(line).groups() for line in text.splitlines()]

        control = unlock + click + key
        self.assertEqual(suite.window_findings(events(ready), events(control), "1"), [])
        for before, after in (
                ("", control), (ready * 2, control), (ready, click + key),
                (ready, unlock + control), (ready, unlock + key), (ready, unlock + click),
                (ready, control + key), (ready, unlock + key + click),
                (ready, control.replace("01.500 F6", "00.400 F6")),
                (ready, control.replace("pid=53", "pid=54")),
                (ready, control.replace("sid=1", "sid=2")),
                (ready, control.replace("desk=1", "desk=9")),
                (ready, control.replace("F6 state=1", "F6 state=0")),
                (ready.replace("desk=9", "desk=1"), control),
                (ready.replace("state=0", "state=1"), control),
                (ready + "23:59:58.001 Window broken\n", control)):
            with self.subTest(before=before, after=after):
                self.assertTrue(suite.window_findings(events(before), events(after), "1"))

    def test_desktop_switch_or_unlock_invalidates_locked_polls(self):
        logon = "12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        for role in ("First", "Second", "Input", "Observe", "Gauge", "Watch"):
            for code, reason in ((15, "desktop switch"), (8, "unlock notification")):
                with self.subTest(role=role, code=code):
                    detail = "sid=1 user=LabSeat state=0" if role in ("Gauge", "Watch") else "pid=17"
                    notice = f"12:00:00.900 {role} WTS={code} {detail}\n"
                    self.assertIn(reason, suite.locked_start(notice + logon)[0])
                    self.assertEqual(suite.locked_start(logon + "Earlier " + notice), [])
                    if "sid=1" in detail:
                        self.assertEqual(suite.locked_start(notice.replace("sid=1", "sid=2") + logon), [])

    def test_late_reports_can_disprove_but_never_fill_a_checkpoint(self):
        logon = "23:59:59.998 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        lock = "00:00:00.010 Gauge WTS=7 sid=1 user=LabSeat state=0\n"
        prefix = logon + lock
        self.assertTrue(suite.locked_start(lock, logon))
        for event in ("Input WTS=15", "Observe WTS=8", "First desk=1", "Second desk=9",
                      "First switch=1", "Second switch=1",
                      "Observe state=1", "Observe state=9", "Observe query_begin=1",
                      "Observe query_end=9", "Observe sample=10", "Observe sample=1"):
            with self.subTest(event=event):
                notice = f" {event} pid=17\n"
                for early in ("23:59:59.999", "00:00:00.010"):
                    self.assertIn("delayed", suite.locked_start(prefix, early + notice)[0])
                self.assertEqual(suite.locked_start(prefix, "00:00:00.011" + notice), [])
        self.assertEqual(suite.locked_start(prefix, "23:59:59.999 Observe sample=0 pid=17\n"), [])
        self.assertIn("helper lock", suite.locked_start(prefix, "23:59:59.997 Input WTS=7 pid=17\n")[0])
        self.assertEqual(suite.locked_start(prefix, "00:00:00.002 Input WTS=7 pid=17\n"), [])
        poll = ("00:00:01.100 Gauge n=1 sid=1 user=LabSeat state=1 "
                "sample=00:00:00.009/00:00:00.012\n")
        self.assertIn("delayed", suite.locked_start(prefix, poll)[0])
        self.assertEqual(suite.locked_start(prefix, poll.replace(".009", ".011")), [])

    def test_replay_checks_delayed_switch_in_same_boot_only(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "pause125.log"
            prefix = paused(125).replace("user=LabSeat state=1", "user=LabSeat state=0")
            path.write_text(prefix)
            self.assertEqual(suite.check(root, "pause125", record=True), [])
            switch = "12:00:01.550 First WTS=15 pid=404\n"
            path.write_text(prefix + UNLOCK + switch)
            self.assertEqual(suite.check(root, "pause125", replay=True), [])
            errors = suite.check(root, "pause125", replay=True, require_locked_start=True)
            self.assertIn("desktop switch", errors[0])
            path.write_text(prefix + UNLOCK + BOOT + switch)
            self.assertEqual(suite.check(root, "pause125", replay=True, require_locked_start=True), [])

    def test_skipped_history_cannot_replace_live_observations(self):
        flag = "23:17:47.853 Gauge observer enabled\n"
        submit = "23:15:12.352 Trial submitted=1 pid=808\n"
        logon = "23:15:13.230 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        query = ("23:15:12.237 Observe query_begin=0 pid=3648\n"
                 "23:15:12.246 Observe state=0 pid=3648\n"
                 "23:15:12.246 Observe query_end=0 pid=3648\n")
        history = "".join("Earlier " + line for line in query.splitlines(keepends=True))
        for sample in ("", history, query.replace(".246", ".352"), query.replace(".246", ".353")):
            with self.subTest(sample=sample):
                errors = suite.locked_start(flag + sample + submit + logon)
                self.assertIn("before submission", errors[0])
        self.assertTrue(suite.locked_start(flag + query + submit + history))
        self.assertEqual(suite.locked_start(flag + query + submit + logon + history.replace("state=0", "state=1")), [])
        self.assertEqual(suite.locked_start(flag + logon), [])  # Native ARSO has no provider submission.

    def test_locked_start_requires_complete_deferred_traces_before_input(self):
        boot = """12:00:00.001 First defer=1 pid=17
12:00:00.002 Second defer=1 pid=18
12:00:00.003 First ready=1 pid=17
12:00:00.004 Second ready=1 pid=18
12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0
12:00:00.900 First WTS=5 pid=17
12:00:01.010 Second WTS=7 pid=18
12:00:01.011 First WTS=7 pid=17
12:00:01.020 Second flushed=1 pid=18
"""
        end = "12:00:01.021 First flushed=2 pid=17\n"
        self.assertEqual(suite.locked_start(boot + end), [])
        self.assertIn("incomplete", suite.locked_start(boot)[0])
        self.assertIn("after the pre-input capture", suite.locked_start(boot, end)[0])
        for change in (end.replace("flushed", "overflow"), end.replace("=2 ", "=1 "),
                       end.replace("pid=17", "pid=19"), end + end):
            with self.subTest(change=change):
                self.assertIn("incomplete", suite.locked_start(boot + change)[0])
        self.assertIn("desktop switch", suite.locked_start(boot.replace("First WTS=5", "First WTS=15") + end)[0])
        for old, new in (("First WTS=5", "First switch=1"), ("Second WTS=7", "Second switch=1")):
            switched = suite.locked_start(boot.replace(old, new) + end)
            self.assertEqual(len(switched), 1)
            self.assertIn("desktop switch notification", switched[0])
        self.assertIn("helper lock", suite.locked_start(boot.replace("01.011", "00.999") + end)[0])

    def test_observer_identifies_deferred_format_even_if_all_batch_markers_are_lost(self):
        header = "12:00:00.001 Gauge observer enabled trace=deferred\n"
        logon = "12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        attempt = """12:00:00.010 Observe query_begin=0 pid=9
12:00:00.011 Observe state=0 pid=9
12:00:00.011 Observe query_end=0 pid=9
12:00:00.020 Trial submitted=1 pid=10
"""
        batches = "".join(
            f"12:00:00.015 {role} defer=1 pid={pid}\n"
            f"12:00:00.016 {role} ready=1 pid={pid}\n"
            f"12:00:01.010 {role} WTS=7 pid={pid}\n"
            f"12:00:01.011 {role} flushed=1 pid={pid}\n"
            for role, pid in (("First", 11), ("Second", 12)))
        no_markers = "".join(line for line in batches.splitlines(True)
                             if " defer=" not in line and " flushed=" not in line)
        boot = header + attempt + logon
        self.assertEqual(suite.locked_start(boot + batches), [])
        self.assertIn("incomplete", suite.locked_start(boot + no_markers)[0])
        self.assertIn("missing", suite.locked_start(boot)[0])
        self.assertTrue(suite.locked_start(boot.replace("deferred", "other") + batches))
        self.assertTrue(suite.locked_start(header + boot + batches))
        self.assertTrue(suite.locked_start(attempt + logon, header))
        self.assertEqual(suite.locked_start(boot.replace(" trace=deferred", "") + no_markers), [])
        self.assertEqual(suite.locked_start(header + logon), [])  # Windows handled sign-in.

    def test_locked_start_distinguishes_late_observation_from_late_logging(self):
        logon = "22:24:09.238 Gauge WTS=5 sid=1 user=LabSeat state=0"
        lock = "22:24:09.236 Input WTS=7 pid=3476\n"
        for role in ("Input", "First", "Second"):
            notice = lock.replace("Input", role)
            for sample in ("", " sample=22:24:09.235/22:24:09.236",
                           " sample=22:24:09.237/22:24:09.238"):
                with self.subTest(role=role, sample=sample):
                    self.assertTrue(suite.locked_start(logon + sample + "\n" + notice))
            early = logon + " sample=22:24:09.234/22:24:09.235\n"
            self.assertEqual(suite.locked_start(notice + early), [])
        self.assertTrue(suite.locked_start(logon + " sample=22:24:09.234/22:24:09.239\n"))
        self.assertTrue(suite.locked_start(logon + " sample=unknown\n"))
        midnight = logon.replace("22:24:09.238", "00:00:00.001")
        self.assertTrue(suite.locked_start(midnight + "\n" + lock.replace("22:24:09.236", "23:59:59.999")))

    def test_query_brackets_require_one_observer_and_consistent_times(self):
        begin = "23:59:59.999 Observe query_begin=0 pid=17\n"
        state = "00:00:00.002 Observe state=0 pid=17\n"
        end = "00:00:00.002 Observe query_end=0 pid=17\n"
        logon = "00:00:00.005 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        self.assertEqual(suite.locked_start(begin + logon + state + end), [])
        for records in (begin + state, state + end, begin + end, begin + state + end + end,
                        (begin + state + end) * 2,
                        begin + state + end.replace("17", "18"),
                        begin + state + end.replace(".002", ".001"),
                        begin.replace("23:59:59.999", "00:00:00.003") + state + end,
                        begin.replace("begin=0", "begin=9") + state + end,
                        begin + state + end.replace("end=0", "end=1")):
            with self.subTest(records=records):
                self.assertTrue(suite.locked_start(records + logon))

    def test_report_independent_startup_findings_once(self):
        boot = """12:00:00.800 Observe state=1 pid=17
12:00:00.959 Observe state=0 pid=17
12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0
12:00:33.000 Observe desktop=1 pid=17
12:00:34.000 Observe sample=10 pid=17
12:00:35.000 Gauge n=1 sid=1 user=LabSeat state=0 connection=0
12:00:37.000 Observe sample=10 pid=17
12:00:40.000 Observe desktop=0 pid=17
"""
        expected = [
            "12:00:00.800: desktop observer sampled an unlocked session during startup",
            "12:00:33.000: Default input desktop during startup",
            "12:00:34.000: observer sample did not confirm both Winlogon and a locked session",
        ]
        self.assertEqual(suite.locked_start(boot), expected)
        tail = """12:00:41.000 Observe WTS=8 pid=17
12:00:39.000 First WTS=15 pid=22
12:00:39.001 First WTS=15 pid=22
"""
        self.assertEqual(suite.locked_start(boot, tail), expected + [
            "12:00:39.000: delayed report: First recorded a desktop switch notification during startup",
        ])

    def test_service_reading_and_partial_query_survive_other_warnings(self):
        boot = """12:00:00.800 Observe query_begin=1 pid=17
12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=1
12:00:02.000 Gauge n=1 sid=1 user=LabSeat state=1 connection=0
"""
        self.assertEqual(suite.locked_start(boot), [
            "12:00:00.800: Default input desktop during startup",
            "incomplete desktop observer query",
            "12:00:01.000: unlocked session during startup",
        ])

    def test_locked_session_report_does_not_override_desktop_observations(self):
        logon = "12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        state = "12:00:00.800 Observe state={} pid=17\n"
        self.assertEqual(suite.locked_start(state.format(0) + logon), [])
        self.assertEqual(suite.locked_start(logon + state.format(1) + state.format(0)),
                         ["12:00:00.800: desktop observer sampled an unlocked session during startup"])
        self.assertTrue(suite.locked_start(state.format(9) + logon))
        for label in ("First desk", "Second desk", "Observe desktop"):
            evidence = "12:00:00.800 " + label + "={} pid=17\n"
            self.assertEqual(suite.locked_start(evidence.format(0) + logon), [])
            for value in (1, 2, 9, "?"):
                with self.subTest(label=label, value=value):
                    observed = "Default" if value == 1 else "unconfirmed"
                    self.assertEqual(suite.locked_start(logon + evidence.format(value)),
                                     [f"12:00:00.800: {observed} input desktop during startup"])
        self.assertTrue(suite.locked_start(logon + "12:00:00.950 Observe WTS=7 pid=17\n"))

    def test_locked_start_requires_a_locked_sign_in_even_before_explorer(self):
        logon = "12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        lock = "12:00:01.001 Gauge WTS=7 sid=1 user=LabSeat state=0\n"
        poll = "12:00:01.002 Gauge n=1 sid=1 user=LabSeat state=0\n"
        empty = "12:00:00.500 Gauge n=1 sid=1 user=empty state=-1\n"
        self.assertEqual(suite.locked_start(empty + lock + logon + poll), [])
        for bad in (lock + poll, logon + logon, logon.replace("state=0", "state=1") + lock,
                    logon + poll.replace("state=0", "state=-1"), logon + poll.replace("sid=1", "sid=2"),
                    poll.replace("state=0", "state=1") + logon, logon + poll.replace("state=0", ""),
                    logon + poll.replace("state=0", "state=0 state=1")):
            with self.subTest(bad=bad):
                self.assertTrue(suite.locked_start(bad))

    def test_console_poll_during_account_change_cannot_hide_active_or_unlocked_state(self):
        logon = "12:00:02.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        poll = ("12:00:02.100 Gauge n=1 sid=1 user=empty state=1 connection=0 "
                "sample=12:00:01.980/12:00:01.984\n")
        # The account lookup, state query and write are three separate operations.
        for line in (poll, poll.replace("empty", "unknown"), poll.replace("state=1", "state=0"),
                     poll.replace(" connection=0", ""), poll.replace("empty", "other")):
            with self.subTest(line=line):
                self.assertIn("ambiguous", suite.locked_start(line + logon)[0])
                self.assertIn("delayed", suite.locked_start(logon, line)[0])
        vacant = poll.replace("state=1 connection=0", "state=0 connection=1")
        self.assertEqual(suite.locked_start(vacant + logon), [])
        self.assertEqual(suite.locked_start(poll.replace("sid=1", "sid=2") + logon), [])
        self.assertEqual(suite.locked_start(logon, poll.replace("01.98", "02.08")), [])

    def test_locked_poll_from_disconnected_session_is_inconclusive(self):
        logon = "12:00:02.000 Gauge WTS=5 sid=1 user=LabSeat state=0\n"
        poll = "12:00:01.900 Gauge n=1 sid=1 user=LabSeat state=0 connection=0\n"
        self.assertEqual(suite.locked_start(poll + logon), [])
        for state in ("1", "4", "-1", "0 connection=4"):
            line = poll.replace("connection=0", "connection=" + state)
            self.assertTrue(suite.locked_start(line + logon))
            self.assertTrue(suite.locked_start(logon, line))

    def test_native_first_locked_poll_cannot_replace_sign_in(self):
        parts = dict(captures())
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "main.log").write_text(parts["owneralways"] + parts["native"])
            self.assertEqual(suite.check(root, "native", record=True), [])
            (root / "main.log").write_text(parts["owneralways"] + parts["native"] + UNLOCK)
            self.assertEqual(suite.check(root, "native", replay=True, require_locked_start=True),
                             ["missing or ambiguous sign-in observation"])

    def test_locked_start_uses_verified_prefix_not_manual_unlock(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "pause125.log"
            prefix = paused(125).replace("user=LabSeat state=1", "user=LabSeat state=0")
            path.write_text(prefix)
            self.assertEqual(suite.check(root, "pause125", record=True), [])
            path.write_text(prefix + UNLOCK)
            self.assertEqual(suite.check(root, "pause125", replay=True, require_locked_start=True), [])
            path.write_text(paused(125) + UNLOCK)
            self.assertEqual(suite.check(root, "pause125", replay=True, require_locked_start=True),
                             ["capture changed before checkpoint"])

    def test_locked_start_checks_off_and_reset_separately(self):
        parts = dict(captures())
        text = "".join(parts[s] for s in ("owneralways", "native", "owneroff", "reset"))
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "main.log").write_text(text)
            self.assertEqual(suite.check(root, "reset", record=True), [])
            (root / "main.log").write_text(text + UNLOCK)
            self.assertEqual(suite.check(root, "reset", replay=True), [])
            errors = suite.check(root, "reset", replay=True, require_locked_start=True)
            self.assertEqual(errors, ["off: 12:00:01.000: unlocked session during startup",
                                      "12:00:01.000: unlocked session during startup"])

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

    def test_recurring_crash_keeps_arso_enabled_and_requires_a_new_boot(self):
        setup = (SETUP + "QA Recurring baseline=20 ticks=1000\nQA Boot event=41 absent\n"
                 "QA PASS ownercrash ready\n")
        # A reset can roll the event log back. The newer boot time matters.
        trace = FALLBACK.replace("Gauge ready", "Gauge ready\n12:00:00.001 Gauge observer enabled")
        trace = trace.replace("12:00:00.010", """12:00:00.008 Observe query_begin=0 pid=406
12:00:00.009 Observe state=0 pid=406
12:00:00.009 Observe query_end=0 pid=406
12:00:00.010""")
        for stamp in ("12:00:00.002", "12:00:00.015"):
            trace = trace.replace(stamp + " Trial watch_ok", stamp + " Trial watch_locked_sid=1 pid=401\n" +
                                  stamp + " Trial watch_ok")
        main = setup + BOOT + trace + RESET_EVENTS + """Gauge LSA320 record=7 when=earlier
Gauge boot_marker=unattributed
Gauge recurring=allowed boot=18 ticks=2000
"""
        start, reset, unlock = suite.plan("crash")
        self.assertEqual(suite.check_main(setup, start), [])
        self.assertTrue(suite.check_main(setup.replace("policy=[]", "policy=[1]"), start))
        self.assertTrue(suite.check_main(setup + "QA Recurring baseline=5 ticks=2\n", start))
        self.assertTrue(suite.check_main(setup + "QA ARSO baseline=7 policy=[]\n", start))
        self.assertEqual(suite.check_main(main, reset), [])
        current = main.replace("Gauge observer enabled",
                               "Gauge observer enabled trace=deferred\n12:00:00.001 Gauge input_trace=deferred").replace(
            "12:00:02.198 Input locked=1 pid=402\n",
            "12:00:02.198 Input locked=1 pid=402\n12:00:02.200 Input flushed=2 pid=402\n")
        self.assertEqual(suite.check_main(current, reset), [])
        self.assertTrue(suite.check_main(main.replace("Gauge observer enabled",
                                                      "Gauge observer enabled trace=deferred"), reset))
        self.assertTrue(suite.check_main(current.replace("trace=deferred", "trace=other"), reset))
        self.assertTrue(suite.check_main(current.replace("watch_locked_sid=1", "watch_locked_sid=2"), reset))
        self.assertTrue(suite.check_main(main, unlock))
        self.assertEqual(suite.check_main(main + UNLOCK, unlock), [])
        self.assertTrue(suite.check_main(main, "reset-trial"))
        for old, new in (("ownercrash", "ownerreset"), ("policy=[]", "policy=[1]"),
                         ("account ARSO on", "account ARSO off"), ("absent", "record=88"),
                         ("LSA320 record=7", "LSA320 record=8"), ("type=0", "type=1"),
                         ("boot=18", "boot=20"), ("ticks=2000", "ticks=1000"),
                         ("observer enabled", "observer missing"), ("watch_locked_sid=1", "watch_locked_sid=2"),
                         ("allowed", "declined"), ("unattributed", "last_boot_failed"),
                         ("unattributed", "last_boot_failed reason=no_record"),
                         ("unattributed", "last_boot_failed reason=event_log_error"),
                         ("unattributed", "last_boot_failed reason=event_log_error win32=1722 eventlog_after=running"),
                         ("unattributed", "restart_check_failed"), ("boot_marker", "missing"),
                         ("submitted=1", "submitted=0"), ("STARTUP state=0", "STARTUP state=1")):
            with self.subTest(old=old, new=new):
                self.assertTrue(suite.check_main(main.replace(old, new), reset))
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / "main.log"
            path.write_bytes(main.encode())
            self.assertEqual(suite.check(root, reset, record=True), [])
            path.write_bytes((main + UNLOCK).encode())
            self.assertEqual(suite.check(root, reset, replay=True), [])
            self.assertEqual(suite.check(root, unlock, replay=True), [])
            errors = suite.check(root, reset, replay=True, require_locked_start=True)
            self.assertIn("unlocked", errors[0])
            self.assertNotIn("missing test window reports", errors)
            argv = ["suite", "crash", folder, "--require-window"]
            with patch.object(sys, "argv", argv), redirect_stdout(StringIO()) as out:
                self.assertEqual(suite.main(), 1)
            findings = json.loads(out.getvalue())["errors"]
            self.assertIn("reset-recurring: missing test window reports", findings)
            self.assertTrue(any("unlocked" in message for message in findings))

            def replay(target, code, *extra):
                argv = ["suite", "crash", target, "--require-stop-code", code, *extra]
                with patch.object(sys, "argv", argv), redirect_stdout(StringIO()) as output:
                    result = suite.main()
                return result, json.loads(output.getvalue())["windows_stop_code"]

            self.assertEqual(replay(folder, "0x80"), (1, None))
            self.assertIsNone(suite.crash_stop_code(root))
            with tempfile.TemporaryDirectory() as second:
                root2 = Path(second)
                log = root2 / "main.log"
                marked = main.replace("12:00:02\n", "12:00:02 stopcode=128\n")
                log.write_bytes(marked.encode())
                self.assertEqual(suite.check(root2, reset, record=True), [])
                log.write_bytes((marked + UNLOCK).encode())
                self.assertEqual(replay(second, "0x80"), (0, "0x00000080"))
                self.assertEqual(replay(second, "0x80", "--require-locked-start"), (1, "0x00000080"))
                self.assertEqual(replay(second, "129"), (1, "0x00000080"))
                log.write_bytes((marked.replace("stopcode=128", "stopcode=129") + UNLOCK).encode())
                self.assertEqual(replay(second, "129"), (1, None))

    def test_crash_replay_labels_modified_guest_even_on_failure(self):
        with tempfile.TemporaryDirectory() as folder:
            for modified, trace in ((False, False), (True, False), (False, True), (True, True)):
                setup = SETUP + ("QA PASS guest EventLog dependency confirmed\n" if modified else "")
                if trace:
                    setup += "QA PASS guest Winlogon diagnostics enabled\n"
                (Path(folder) / "main.log").write_bytes(setup.encode())
                with patch.object(sys, "argv", ["suite", "crash", folder]), redirect_stdout(StringIO()) as out:
                    self.assertEqual(suite.main(), 1)
                report = json.loads(out.getvalue())
                self.assertEqual("guest_change" in report, modified)
                self.assertEqual("winlogon_trace" in report, trace)

    def test_quick_needs_trial_and_unlock(self):
        setup = SETUP + "QA Boot event=41 absent\nQA PASS ownerreset ready\n"
        trace = FALLBACK.replace("12:00:00.002", "12:00:00.001 Trial spent=1 pid=401\n12:00:00.002")
        trace = trace.replace("12:00:00.018", "12:00:00.017 Trial forgotten=1 pid=401\n12:00:00.018")
        main = setup + BOOT + trace + RESET_EVENTS + "Gauge LSA320 record=7 when=now\n"
        self.assertEqual(suite.check_main(main, "reset-trial"), [])
        late = main.replace("12:00:00.017 Trial forgotten=1 pid=401\n", "").replace(
            "12:00:00.039", "12:00:00.030 Trial forgotten=1 pid=401\n12:00:00.039")
        self.assertIn("missing, reordered or mismatched provider events", suite.check_main(late, "reset-trial"))
        for baseline in ("record=88", "error", ""):
            self.assertTrue(suite.check_main(main.replace("absent", baseline, 1), "reset-trial"))
        earlier = main.replace("absent", "record=64 when=2025-12-31T23:59:59", 1)
        self.assertEqual(suite.check_main(earlier, "reset-trial"), [])
        self.assertTrue(suite.check_main(main, "unlock-trial"))
        self.assertEqual(suite.check_main(main + UNLOCK, "unlock-trial"), [])
