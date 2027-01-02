# SPDX-License-Identifier: GPL-2.0-or-later
"""Synthetic event streams and FAT image checks, with no Windows setup."""

import hashlib
import io
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from build_lab import build, compile_lab, media, package_lab, package_manager
from verify_boots import (analyse, analyse_arso, analyse_every_boot, analyse_fallback,
                          analyse_log, analyse_trial, fresh_reset, main, provider_attempt, sessions)


RESET_EVENTS = """Boot event=27 record=18 when=2026-01-01T12:00:00 type=0
Boot event=41 record=88 when=2026-01-01T12:00:02
Boot event=6008 record=73 when=2026-01-01T12:00:09
"""


TRACE = """12:00:00.000 Gauge ready
12:00:00.010 Input held=1 pid=402
12:00:00.020 Trial submitted=1 pid=401
12:00:00.040 Trial status=0 pid=401
12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=1
12:00:02.201 Gauge WTS=7 sid=1 user=LabSeat state=0
12:00:02.198 Input locked=1 pid=402
12:00:02.198 Input release_begin=1 pid=402
12:00:02.199 Input released=1 pid=402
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


RECURRING = TRACE.replace("12:00:00.010", """12:00:00.002 Trial watch_ok=1 pid=401
12:00:00.004 Trial vault_ready=1 pid=401
12:00:00.010""").replace("12:00:00.020", """12:00:00.015 Trial watch_ok=1 pid=401
12:00:00.020""")


class BootTests(unittest.TestCase):
    def test_deferred_input_reports_keep_original_times_and_require_the_whole_batch(self):
        header = "12:00:00.001 Gauge input_trace=deferred\n"
        held = "12:00:00.010 Input held=1 pid=402\n"
        lock = "12:00:02.198 Input locked=1 pid=402\n"
        footer = "12:00:03.510 Input flushed=4 pid=402\n"
        batch = (held + "12:00:01.000 Input WTS=5 pid=402\n"
                 "12:00:02.190 Input WTS=7 pid=402\n" + lock + footer)
        trace = RECURRING.replace(held, header).replace(lock, batch)

        def verify(text):
            return provider_attempt(next(sessions(text)), owner=True, recurring=True)

        self.assertTrue(verify(trace)["pass"])
        for damaged in (trace.replace(footer, ""), trace.replace("flushed=4", "overflow=4"),
                        trace.replace("flushed=4", "flushed=5"), trace.replace(footer, footer * 2),
                        trace.replace(header, header * 2), trace.replace("deferred", "unknown"),
                        trace.replace("03.510 Input flushed", "02.198 Input flushed"),
                        trace.replace("flushed=4 pid=402", "flushed=4 pid=999"),
                        trace.replace("12:00:02.190 Input WTS=7 pid=402\n", ""),
                        trace.replace(header, "12:00:00.001 Gauge observer enabled trace=deferred\n")
                        .replace("12:00:01.000 Input WTS=5 pid=402\n", "")
                        .replace("12:00:02.190 Input WTS=7 pid=402\n", "")
                        .replace(footer, "")):
            with self.subTest(damaged=damaged):
                self.assertIn("input trace", " ".join(verify(damaged)["errors"]))

    def test_reset_can_reuse_all_record_numbers(self):
        previous = RESET_EVENTS.replace("12:00", "11:59")
        self.assertTrue(fresh_reset(previous, RESET_EVENTS))
        self.assertTrue(fresh_reset("QA Boot event=41 absent\n", RESET_EVENTS))
        future = "Boot event=27 record=4 when=2026-01-01T12:01:00 type=0\nBoot event=41 absent\n"
        self.assertFalse(fresh_reset(future, RESET_EVENTS))
        self.assertFalse(fresh_reset(RESET_EVENTS, previous))
        self.assertFalse(fresh_reset(RESET_EVENTS, RESET_EVENTS.replace("record=88", "record=89")))
        for bad in ("", "QA Boot event=41 failed", "QA Boot event=41 record=42",
                    "QA Boot event=41 absent\n" + previous):
            with self.subTest(bad=bad):
                self.assertFalse(fresh_reset(bad, RESET_EVENTS))
        for old, new in (("12:00:00", "12:01:00"), ("12:00:02", "11:59:59"),
                         ("12:00:09", "11:59:59"), ("12:00:02", "25:00:00"),
                         ("type=0", "type=1"), ("record=88", "record=0"),
                         ("event=6008", "missing"), ("event=27", "missing")):
            with self.subTest(old=old, new=new):
                self.assertFalse(fresh_reset(previous, RESET_EVENTS.replace(old, new)))
        for event in RESET_EVENTS.splitlines():
            self.assertFalse(fresh_reset(previous, RESET_EVENTS + event))

    def test_earlier_lock_notification_cannot_prove_a_locked_sign_in(self):
        logon = "12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=0"
        lock = "12:00:02.201 Gauge WTS=7 sid=1 user=LabSeat state=0\n"
        missing = RECURRING.replace(lock, "").replace(logon[:-1] + "1", logon)
        early = missing.replace(logon, lock.replace("12:00:02.201", "12:00:00.994") + logon)
        reordered = missing.replace(logon, lock.replace("12:00:02.201", "12:00:01.012") + logon)
        for log, reason in ((missing, "missing lock notification before unlock or logoff"),
                            (early, "log lists lock (12:00:00.994) before sign-in (12:00:01.000)"),
                            (reordered, "log lists lock (12:00:01.012) before sign-in (12:00:01.000)")):
            report = provider_attempt(next(sessions(log)), owner=True, recurring=True)
            self.assertFalse(report["pass"])
            self.assertIn(reason, report["errors"])

    def test_both_locked_console_approvals_must_match_the_actual_sign_in(self):
        log = RECURRING.replace("Gauge ready", "Gauge ready\n12:00:00.001 Gauge observer enabled")
        for stamp in ("12:00:00.002", "12:00:00.015"):
            marker = stamp + " Trial watch_ok=1"
            log = log.replace(marker, stamp + " Trial watch_locked_sid=1 pid=401\n" + marker)
        self.assertTrue(provider_attempt(next(sessions(log)), owner=True, recurring=True)["pass"])
        for change in ("", "watch_locked_sid=1 pid=402", "watch_locked_sid=2 pid=401"):
            for stamp in ("12:00:00.002", "12:00:00.015"):
                altered = log.replace(stamp + " Trial watch_locked_sid=1 pid=401", stamp + " Trial " + change)
                report = provider_attempt(next(sessions(altered)), owner=True, recurring=True)
                self.assertIn("missing or inconsistent locked console approvals", report["errors"])
        missing = RECURRING.replace("Gauge ready", "Gauge ready\n12:00:00.001 Gauge observer enabled")
        self.assertFalse(provider_attempt(next(sessions(missing)), owner=True, recurring=True)["pass"])

    def test_failed_preflight_invalidates_an_otherwise_successful_sign_in(self):
        events = next(sessions(RECURRING))
        self.assertTrue(provider_attempt(events, owner=True, recurring=True)["pass"])
        for failure in ("watch_unconfirmed=1", "watch_revoked=1", "input_unconfirmed=1",
                        "helper_stopped=0", "helper_stopped=2", "helper_wait_error=6",
                        "lock_helper_unavailable=0", "lock_helper_unavailable=4294967295",
                        "console_unconfirmed=1", "request_unconfirmed=1", "handoff_unconfirmed=1",
                        "approval_expired=1", "cancelled=1", "abandoned=1"):
            with self.subTest(failure=failure):
                # The provider can flush a pre-submission event after the lock report.
                trace = RECURRING + f"12:00:00.018 Trial {failure} pid=401\n"
                report = provider_attempt(next(sessions(trace)), owner=True, recurring=True)
                self.assertFalse(report["pass"])
                self.assertIn("provider cancelled or failed a pre-sign-in check", report["errors"])

    def test_adjacent_lock_and_locked_logon_in_same_millisecond(self):
        lock = "12:00:02.201 Gauge WTS=7 sid=1 user=LabSeat state=0"
        logon = "12:00:02.201 Gauge WTS=5 sid=1 user=LabSeat state=0"
        trace = RECURRING.replace("12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=1\n" + lock,
                                  lock + "\n" + logon).replace(
            "12:00:02.198 Input locked", "12:00:02.170 Input WTS=5 pid=402\n"
            "12:00:02.190 Input WTS=7 pid=402\n12:00:02.198 Input locked")

        def passes(data):
            return provider_attempt(next(sessions(data)), owner=True, recurring=True)["pass"]

        self.assertTrue(passes(trace))
        self.assertTrue(passes(trace.replace(logon, logon + " sample=12:00:02.200/12:00:02.201")))
        for other in (lock.replace(".201", ".200"), lock.replace("sid=1", "sid=2"),
                      lock.replace("LabSeat", "other"), lock.replace("state=0", "state=1"),
                      lock + "\n12:00:02.201 Gauge WTS=8 sid=1 user=LabSeat state=1"):
            self.assertFalse(passes(trace.replace(lock, other)), other)
        self.assertFalse(passes(trace.replace(logon, logon.replace("state=0", "state=1"))))

    def test_input_helper_receives_lock_before_independent_observer(self):
        events = RECURRING.replace("12:00:01.000 Gauge WTS=5 sid=1 user=LabSeat state=1",
                                   "12:00:02.200 Gauge WTS=5 sid=1 user=LabSeat state=0")
        events = events.replace("12:00:02.198 Input locked",
                                "12:00:02.170 Input WTS=5 pid=402\n"
                                "12:00:02.190 Input WTS=7 pid=402\n12:00:02.198 Input locked")

        def passes(trace):
            return provider_attempt(next(sessions(trace)), owner=True, recurring=True)["pass"]

        self.assertTrue(passes(events))
        self.assertFalse(passes(events.replace("Input WTS=7 pid=402", "Input WTS=7 pid=405")))
        unrelated = events.replace("Input WTS=5 pid=402", "Input WTS=5 pid=405")
        self.assertFalse(passes(unrelated.replace("Input WTS=7 pid=402", "Input WTS=7 pid=405")))
        self.assertFalse(passes(events.replace("02.190 Input", "02.199 Input")))
        self.assertFalse(passes(events.replace("Gauge WTS=7", "Gauge WTS=8")))

    def test_windows_lock_request_does_not_replace_lock_evidence(self):
        request = "12:00:00.018 Trial native_requested=1 pid=401\n"
        result = "12:00:00.039 Trial native_result_absent=1 pid=401\n"
        trace = RECURRING.replace("12:00:00.020", request + "12:00:00.020").replace(
            "12:00:00.040", result + "12:00:00.040")

        def passes(log, required=True):
            return provider_attempt(next(sessions(log)), owner=True, recurring=True,
                                    require_windows_lock=required)["pass"]

        self.assertTrue(passes(trace))
        for role in ("First", "Second"):
            notice = f" {role} WTS=1 pid=404\n"
            self.assertFalse(passes(trace + "12:00:00.019" + notice))
            self.assertFalse(passes(trace + "12:00:00.020" + notice))
            self.assertTrue(passes(trace + "12:00:00.021" + notice))
        self.assertFalse(passes(trace.replace("native_result_absent", "native_absent")))
        self.assertFalse(passes(trace.replace("Input release_begin", "Old release_begin")))
        removed = trace.replace("native_result_absent=1", "native_cleanup=0")
        self.assertFalse(passes(removed))
        self.assertTrue(passes(removed, False))
        skipped = trace.replace("native_requested=1", "native_skip=0").replace(result, "")
        self.assertTrue(passes(skipped, False))
        self.assertFalse(passes(skipped))
        self.assertFalse(passes(RECURRING))
        for before, after in [
                (request, ""), (result, ""), (request, request * 2),
                ("native_requested=1 pid=401", "native_requested=1 pid=999"),
                ("native_result_absent=1", "native_cleanup=5"),
                ("00.018 Trial native", "00.021 Trial native")]:
            self.assertFalse(passes(trace.replace(before, after)), before)
        self.assertFalse(passes(request + trace.replace(request, "")))

    def test_strict_paused_cli_checks_request_and_result(self):
        prefix, rest = RECURRING.split("12:00:00.040")
        log = (prefix.replace("12:00:00.", "11:59:08.") + "12:00:00.040" + rest).replace(
            "12:00:02.199 Input released", "12:00:02.199 Input stall_ms=51000 pid=402\n"
            "12:00:02.199 Input released")
        log = log.replace("11:59:08.020", "11:59:08.018 Trial native_requested=1 pid=401\n11:59:08.020")

        def verify(outcome, strict=True):
            args = ["verify_boots", "--paused-boot", "guest.log"]
            if strict:
                args.append("--require-windows-lock")
            data = log.replace("12:00:00.040", "12:00:00.039 Trial " + outcome + " pid=401\n12:00:00.040")
            if not outcome:
                data = log.replace("11:59:08.018 Trial native_requested=1 pid=401\n", "")
            with patch.object(sys, "argv", args), patch.object(Path, "read_text", return_value=data), \
                    patch("sys.stdout", new_callable=io.StringIO) as out, self.assertRaises(SystemExit) as exit:
                main()
            result = json.loads(out.getvalue())[0]
            self.assertEqual(exit.exception.code, int(not result["pass"]))
            return result

        self.assertTrue(verify("native_result_absent=1")["pass"])
        self.assertFalse(verify("")["pass"])
        self.assertTrue(verify("", False)["pass"])
        self.assertFalse(verify("native_cleanup=0")["pass"])
        self.assertEqual(verify("native_cleanup=0", False)["windows_request"], "removed")

    def test_observer_query_at_release(self):
        def passes(timing):
            sample = "12:00:03.000 Gauge n=1 sid=1 user=LabSeat state=1" + timing + "\n"
            data = RECURRING.replace("12:00:02.201 Gauge", sample + "12:00:03.500 Gauge")
            return provider_attempt(next(sessions(data)), owner=True, recurring=True)["pass"]

        self.assertTrue(passes(" sample=12:00:02.100/12:00:02.101"))
        self.assertFalse(passes(" sample=12:00:02.200/12:00:02.201"))
        self.assertFalse(passes(" sample=12:00:02.100/12:00:02.210"))
        self.assertFalse(passes(""))

    def test_release_interval_and_late_manual_unlock(self):
        def passes(data):
            return provider_attempt(next(sessions(data)), owner=True, recurring=True)["pass"]

        self.assertFalse(passes(RECURRING.replace("12:00:02.199 Input released",
                                "12:00:02.199 Input released=1 pid=999\n12:00:02.199 Input released")))
        observed = "Gauge n=1 sid=1 user=LabSeat state=1 sample="
        early = RECURRING.replace("12:00:02.201 Gauge", "12:00:02.200 " + observed +
                                  "12:00:02.198/12:00:02.198\n12:00:02.201 Gauge")
        self.assertFalse(passes(early))
        late = RECURRING.replace("12:01:00.200 Gauge", "12:01:00.100 " + observed +
                                 "12:01:00.001/12:01:00.002\n12:01:00.200 Gauge")
        self.assertTrue(passes(late))
        self.assertTrue(self.check(late)["pass"])
        self.assertFalse(self.check(late.replace("12:01:00.001/12:01:00.002", "12:00:38.001/12:00:38.002"))["pass"])
        self.assertFalse(passes(late.replace("Gauge WTS=8", "Gauge WTS=6")))
        self.assertFalse(passes(late.replace("12:01:00.001/12:01:00.002", "12:00:02.200/12:00:02.201")))

    def test_long_stall_after_logon_still_needs_lock_before_release(self):
        prefix, rest = RECURRING.split("12:00:02.201")
        prefix = prefix.replace("12:00:00.", "11:58:00.").replace("12:00:01.", "11:58:01.")
        trace = (prefix + "12:00:02.201" + rest).replace(
            "12:00:02.199 Input released", "12:00:02.199 Input stall_ms=119000 pid=402\n"
            "12:00:02.199 Input released")

        def verify(log):
            return provider_attempt(next(sessions(log)), owner=True, recurring=True, paused=True)

        self.assertTrue(verify(trace)["pass"])
        self.assertTrue(verify(trace)["stall_after_logon"])
        # The 119-second stall and a longer wait before sign-in still fit.
        split = trace.replace("11:58:00.", "11:57:32.").replace(
            "12:00:02.199 Input released", "12:00:02.199 Input stall_post_ms=119000 pid=402\n"
            "12:00:02.199 Input released")
        self.assertTrue(verify(split)["pass"])
        # A stall before sign-in cannot excuse a 52-second delay afterwards.
        late = split.replace("11:57:32.", "11:57:55.").replace("11:58:01.", "11:59:10.")
        late = late.replace("stall_ms=119000", "stall_ms=74000").replace("post_ms=119000", "post_ms=0")
        self.assertFalse(verify(late)["pass"])
        self.assertFalse(verify(late.replace("post_ms=0 pid=402", "post_ms=0 pid=403"))["pass"])

    def test_input_limits_are_separate_at_sign_in(self):
        def passes(trace):
            return provider_attempt(next(sessions(trace)), owner=True, recurring=True)["pass"]

        # Almost 29 seconds to sign in, then just over 5 to release input.
        trace = RECURRING.replace("12:00:00.", "11:59:28.").replace("12:00:01.", "11:59:57.")
        self.assertTrue(passes(trace))
        self.assertFalse(passes(trace.replace("11:59:28.", "11:59:26.")))
        self.assertFalse(passes(trace.replace("11:59:57.", "11:59:37.")))

    def test_paused_boot_needs_a_matching_stall_before_logon(self):
        prefix, rest = RECURRING.split("12:00:00.040")
        trace = (prefix.replace("12:00:00.", "11:59:08.") + "12:00:00.040" + rest).replace(
            "12:00:02.199 Input released", "12:00:02.199 Input stall_ms=51000 pid=402\n"
            "12:00:02.199 Input released")

        def passes(log, paused=True):
            return provider_attempt(next(sessions(log)), owner=True, recurring=True, paused=paused)["pass"]

        self.assertTrue(passes(trace))
        self.assertFalse(passes(trace, paused=False))
        self.assertFalse(passes(trace.replace("51000 pid=402", "51000 pid=403")))
        self.assertFalse(passes(trace.replace("11:59:08.", "11:58:08.")))
        # A long pause must account for the extra elapsed time on the same helper.
        longer = trace.replace("11:59:08.", "11:57:55.").replace("51000 pid=", "124000 pid=")
        self.assertTrue(passes(longer))
        self.assertFalse(passes(longer.replace("11:57:55.", "11:55:00.")
                                .replace("124000 pid=", "299000 pid=")))
        self.assertFalse(passes(trace.replace("11:59:08.020", "12:00:00.020")))
        self.assertFalse(passes(trace.replace("Input released=1", "Input timeout=1")))

    def test_recurring_uses_new_preparation_once_and_retains_opt_out(self):
        boot = "BdsDxe: starting Boot0001 Windows Boot Manager\n"
        log = boot + """QA PASS account ARSO on, machine policy unchanged
QA ARSO baseline=7 policy=[]
QA PASS owneralways ready
"""
        fallback = RECURRING
        for number, case in enumerate(("owneroff", None, "ownerpower", "ownerend"), 100):
            log += boot + f"Boot event=27 record={number} when=2026-01-01T12:0{number-100}:00 type=0\n"
            log += "Gauge LSA320 record=9 when=now\n"
            if number == 100:
                log += "Gauge ready\n" + TRACE[TRACE.index("12:00:04.220"):]
            else:
                log += fallback
            if case is None:
                log += "Boot event=41 absent\n"
            if case == "ownerpower":
                log += ("Boot event=41 record=112 when=2026-01-01T12:02:02\n"
                        "Boot event=6008 record=103 when=2026-01-01T12:02:09\n")
            if case:
                decision = 320 if number == 100 else 0
                log += f"QA every decision={decision} boot={number} opt-out=1 armed\nQA PASS {case}\n"
        log += "QA PASS every removed and account ARSO off\n"
        self.assertTrue(analyse_every_boot(log)["pass"])
        self.assertFalse(analyse_every_boot(log.replace(
            "Gauge ready", "Gauge ready\n12:00:00.005 Trial native_requested=1 pid=401", 1))["pass"])
        # A reset can lose System log records even after a registry flush.
        for record in ("101", "97"):
            rollback = log.replace("record=102", "record=" + record).replace("boot=102", "boot=" + record)
            self.assertTrue(analyse_every_boot(rollback)["pass"])
        hybrid = log.split("QA PASS ownerend")[0] + "QA PASS ownerhybrid\n" + boot
        hybrid += fallback.replace("12:00:00.000 Gauge ready", "12:00:00.000 Trial hybrid_wait_ms=85 pid=401")
        hybrid += """QA verified boot=104 type=1
QA every decision=0 boot=104 opt-out=1 armed
QA PASS every removed and account ARSO off
QA PASS ownerend
"""
        self.assertTrue(analyse_every_boot(hybrid)["pass"])
        for before, after in [("boot=104 type=1", "boot=104 type=0"), ("boot=104 type=1", "boot=103 type=1"),
                              ("85 pid=401", "85 pid=404"), ("PASS ownerhybrid", "missing")]:
            self.assertFalse(analyse_every_boot(hybrid.replace(before, after))["pass"], before)
        for before, after in [
                ("baseline=7", "baseline=9"), ("decision=320", "decision=0"),
                ("opt-out=1", "opt-out=0"), ("T12:02:00", "T12:01:00"),
                ("T12:01:00 type=0\nGauge LSA320 record=9", "T12:01:00 type=0\nGauge LSA320 record=10"),
                ("12:00:04.220", "Trial submitted=1\n12:00:04.220"),
                ("watch_ok=1", "watch_ok=0"), ("vault_ready=1 pid=401", "vault_ready=1 pid=402"),
                ("12:00:00.010", "12:00:00.009 Trial spent=1 pid=401\n12:00:00.010"),
                ("STARTUP state=0", "STARTUP state=1"), ("Boot event=41", "missing"),
                ("PASS ownerpower", "FAIL ownerpower"), ("every removed", "unknown"), (boot, "")]:
            self.assertFalse(analyse_every_boot(log.replace(before, after, 1))["pass"], before)

    def test_planned_restart_needs_windows_evidence_and_no_app_submission(self):
        boot = "BdsDxe: starting Boot0001 Windows Boot Manager\n"
        log = boot + """QA ARSO initial opt-out=[0]
QA PASS account ARSO on, machine policy unchanged
QA ARSO baseline=7 policy=[]
QA PASS ownerplan ready
""" + boot + """Gauge ready
Boot event=27 record=200
Gauge WTS=5 sid=1 user=LabSeat state=0
Gauge LSA320 record=9 time=now
""" + TRACE[TRACE.index("12:00:04.220"):] + """QA PASS spent trial disarmed and password absent
QA PASS Windows prepared sign-in and the service skipped the app password
QA PASS account ARSO off after removal
QA PASS ownerremove
"""
        self.assertTrue(analyse_arso(log)["pass"])
        menu = log.replace("ownerplan", "ownermenu").replace("opt-out=[0]", "opt-out=[1]")
        self.assertTrue(analyse_arso(menu)["pass"])
        removed = menu + boot + "Gauge n=0 sid=1 user=empty state=0\nGauge LSA320 record=9 when=old\n"
        self.assertTrue(analyse_arso(removed)["pass"])
        self.assertFalse(analyse_arso(removed.replace("record=9 when", "record=10 when"))["pass"])
        self.assertFalse(analyse_arso(removed + "Gauge WTS=5 sid=1")["pass"])
        unlocked = "Gauge n=1 sid=1 user=LabSeat state=1 explorer=26@12:00:04.200\n"
        self.assertTrue(analyse_arso(log.replace("12:01:00", unlocked + "12:01:00"))["pass"])
        self.assertFalse(analyse_arso(log.replace("12:00:30", unlocked + "12:00:30"))["pass"])
        for before, after in [
                (boot, ""), ("baseline=7", "baseline=9"), ("policy=[]", "policy=[1]"),
                ("opt-out=[0]", "opt-out=[1]"), ("ARSO off", "unknown"), ("ARSO on", "unknown"),
                ("LSA320", "unrelated"), ("Gauge ready", "Trial submitted=1\nGauge ready"),
                ("Gauge ready", "Input held=1\nGauge ready"), ("Gauge ready", "Gauge ready\nQA FAIL"),
                ("Gauge WTS=5", "Gauge WTS=5 sid=1\nGauge WTS=5"),
                ("state=0 explorer", "state=1 explorer"), ("RUN state=0", "RUN state=1"),
                ("app=RUN sid=1", "app=RUN sid=2"), ("STARTUP state=0", "Gauge WTS=8 sid=1\n STARTUP state=0"),
                ("PASS Windows prepared", "unknown"), ("PASS spent", "FAIL spent"), ("PASS ownerremove", "removed")]:
            self.assertFalse(analyse_arso(log.replace(before, after))["pass"], before)

    def test_trial_requires_consumption_and_manual_recovery(self):
        boot = "BdsDxe: starting Boot0001 Windows Boot Manager\n"
        trace = TRACE.replace("12:00:00.010", """12:00:00.001 Trial spent=1 pid=401
12:00:00.002 Trial watch_ok=1 pid=401
12:00:00.004 Trial vault_ready=1 pid=401
12:00:00.010""").replace("12:00:00.020", """12:00:00.015 Trial watch_ok=1 pid=401
12:00:00.020""").replace("12:00:00.040", """12:00:00.030 Trial forgotten=1 pid=401
12:00:00.040""")
        log = boot + trace + boot + """13:00:00.000 Gauge ready
13:00:01.000 Trial offer=0 pid=182
13:00:19.990 Gauge WTS=5 sid=1 user=other state=1
13:00:20.000 Watch manual sid=1
2026-01-01T13:02:12 QA PASS trial spent, password absent
2026-01-01T13:02:13 QA PASS spent
"""
        self.assertTrue(analyse_trial(log)["pass"])
        self.assertEqual(analyse_trial(log)["spent_before_submission_ms"], 19)
        for before, after in [("Trial spent=1", "Trial spent=0"), ("forgotten=1", "forgotten=0"),
                              ("watch_ok=1", "watch_ok=0"), ("vault_ready=1 pid=401", "vault_ready=1 pid=99"),
                              ("Trial offer=0", "Input held=1"), ("manual sid=1", "manual sid=2"),
                              ("00.010 Input held", "00.002 Input held"),
                              ("00.004 Trial vault_ready", "00.017 Trial vault_ready"),
                              ("user=other state=1", "user=LabSeat state=1"),
                              ("Gauge WTS=7", "Gauge WTS=5 sid=1 user=other state=1\n12:00:02.201 Gauge WTS=7"),
                              ("PASS spent", "FAIL spent"), (boot, "")]:
            self.assertFalse(analyse_trial(log.replace(before, after))["pass"], before)
        self.assertFalse(analyse_trial(log + "13:10:00.000 Trial submitted=1 pid=182")["pass"])

        owner = "\n".join(line for line in log.splitlines()
                          if " Entry " not in line and " Watch " not in line and
                          "Trial offer=0" not in line and " QA " not in line)
        owner = owner.replace("user=other", "user=LabSeat") + """
2026-01-01T13:02:12 QA opened Trial ended
2026-01-01T13:02:13 QA PASS ownerremove
"""
        self.assertTrue(analyse_trial(owner, owner=True)["pass"])
        reset = (boot + "QA ARSO baseline=12 policy=[]\nQA Boot event=41 absent\nQA PASS ownerreset ready\n" +
                 boot + owner.split(boot)[1] + "\nGauge LSA320 record=12 when=earlier\n" + RESET_EVENTS)
        self.assertTrue(analyse_fallback(boot + reset)["pass"])
        disabled = reset.replace("reset ready", "policy").replace("policy=[]", "policy=[1]")
        self.assertTrue(analyse_fallback(disabled)["pass"])
        plain = reset.replace("reset ready", "plain").replace("baseline=12", "baseline=0")
        self.assertTrue(analyse_fallback(plain.replace("record=12 when=earlier", "absent"))["pass"])
        for before, after in [("record=12", "record=13"), ("event=41", "event=27"),
                              ("policy=[]", "policy=[1]"), ("watch_ok=1", "watch_ok=0"),
                              ("LSA320", "unrelated"), ("submitted=1", "submitted=0"),
                              ("QA PASS", "QA FAIL"), ("STARTUP state=0", "STARTUP state=1")]:
            self.assertFalse(analyse_fallback(reset.replace(before, after))["pass"], before)
        self.assertFalse(analyse_fallback(reset + boot)["pass"])
        self.assertFalse(analyse_trial(owner)["pass"])
        self.assertFalse(analyse_trial(log, owner=True)["pass"])
        for before, after in [("PASS ownerremove", "FAIL ownerremove"),
                              ("Trial ended", "Trial inactive"),
                              ("STARTUP state=0", "STARTUP state=1"),
                              ("Input locked=1", "Input locked=0"),
                              ("13:00:19.990 Gauge", "13:00:19.990 Input held=1 pid=1\n13:00:19.991 Gauge")]:
            self.assertFalse(analyse_trial(owner.replace(before, after), owner=True)["pass"], before)

    def test_reset_stops_at_locked_shell(self):
        boot = "BdsDxe: starting Boot0001 Windows Boot Manager\n"
        short = TRACE.split("2026-01")[0]
        self.assertFalse(analyse_log(boot + short)[0]["pass"])
        self.assertEqual([r["pass"] for r in analyse_log((boot + short) * 20, reset=True)], [True] * 20)
        for bad in [short, boot + TRACE, boot + short.replace("released=1", "released=0"),
                    boot + short.replace("state=0 explorer", "state=1 explorer"),
                    boot + short.replace(" explorer", " taskmgr=31@12:00:02.201 explorer"),
                    boot + short + boot]:
            self.assertFalse(all(r["pass"] for r in analyse_log(bad, reset=True)))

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
            self.assertEqual(result["input_before_submission_ms"], 10)
            self.assertEqual(result["input_to_release_ms"], 2189)

    def test_missing_or_unrelated_evidence(self):
        for old, new in [
            ("pid=35 app=STARTUP", "pid=99 app=STARTUP"),
            ("Trial submitted=1", "Trial cancelled=1"),
            ("Trial status=0", "Trial status=1"),
            ("Input held=1", "Input held=0"),
            ("Input released=1", "Input released=0"),
            ("Input locked=1 pid=402", "Input locked=1 pid=403"),
            ("00.010 Input held", "00.030 Input held"),
            ("02.199 Input released", "02.197 Input released"),
            ("02.198 Input locked", "02.198 Input timeout=1 pid=402\n12:00:02.198 Input locked"),
            ("02.198 Input locked", "02.198 Input cancelled=1 pid=402\n12:00:02.198 Input locked"),
            ("02.198 Input locked", "02.198 Input provider_exited=1 pid=402\n12:00:02.198 Input locked"),
            ("WTS=7 sid=1", "WTS=7 sid=2"),
            ("state=0 shell=False", "state=0 shell=True"),
            ("lock-confirmed", "lock-requested"),
            ("RUN state=0", "RUN state=1"),
            ("RUN state=0", "RUN state=1 pid=70 app=RUN sid=1 born=1\n12:00:30.405 RUN state=0"),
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

    def test_fast_startup(self):
        boot = 'BdsDxe: starting Boot0005 "Windows Boot Manager"\n'
        resume = TRACE.replace("Gauge ready", "Watch boot record=78 type=1 previous=42\n"
                               "12:00:00.001 Watch hybrid record=78 type=1 sid=1\n"
                               "12:00:00.002 Trial hybrid_wait_ms=200 pid=401")
        reports = analyse_log(boot + TRACE + boot + resume, require_app=True)
        self.assertEqual(len(reports), 2)
        self.assertTrue(all(r["pass"] for r in reports), reports)
        self.assertEqual(reports[1]["hybrid_record"], 78)
        self.assertEqual(reports[1]["hybrid_wait_ms"], 200)
        self.assertFalse(self.check(resume.replace("200 pid=401", "200 pid=402"))["pass"])
        self.assertTrue(analyse_log(resume, require_hybrid=True)[0]["pass"])
        self.assertFalse(analyse_log(TRACE, require_hybrid=True)[0]["pass"])
        for stale in (0, 78, 79):
            self.assertFalse(self.check(resume.replace("previous=42", f"previous={stale}"))["pass"])
        self.assertFalse(self.check(resume.replace("hybrid record=78", "hybrid record=75"))["pass"])
        for marker in ("type=0 sid=1", "type=1 sid=2"):
            self.assertFalse(self.check(resume.replace("type=1 sid=1", marker))["pass"])
        self.assertFalse(analyse_log(TRACE + boot + "12:02:24.012 Trial offer=0 pid=13")[-1]["pass"])

    def test_optional_app(self):
        trace = TRACE.split("12:00:35.000")[0]
        self.assertTrue(analyse(next(sessions(trace)))["pass"])
        self.assertFalse(self.check(trace)["pass"])

    def test_personal_startup_counts_explorer_launches(self):
        trace = TRACE.replace("Gauge ready", "Gauge ready\n12:00:00.001 App launch monitor ready")
        trace = trace.replace("12:00:35.000", """12:00:34.905 App start pid=35 parent=26 sid=1 state=0
12:00:34.990 App start pid=39 parent=35 sid=1 state=0
12:00:35.000""")
        self.assertTrue(self.check(trace)["pass"])
        self.assertEqual(self.check(trace)["explorer_app_launches"], 1)
        for old, new in [("parent=35", "parent=26"), ("parent=26", "parent=99"),
                         ("monitor ready", "monitor error"), ("pid=35 parent", "pid=39 parent"),
                         ("parent=26 sid=1 state=0", "parent=26 sid=1 state=1")]:
            self.assertFalse(self.check(trace.replace(old, new))["pass"], old)

    def test_vault_checks(self):
        protected = TRACE.replace("12:00:00.010", "12:00:00.009 Trial vault_ready=1 pid=401\n12:00:00.010")
        probe = "12:00:32.100 VAULT sid=1 read=denied write=denied sample=denied\n"
        verified = protected.replace("12:00:35.000", probe + "12:00:35.000")

        def passes(trace):
            return analyse_log(trace, require_app=True, require_vault=True)[0]["pass"]

        self.assertTrue(passes(verified))
        for trace in [TRACE, protected, protected + probe, verified.replace("VAULT sid=1", "VAULT sid=2"),
                      verified.replace("vault_ready=1", "vault_ready=0"),
                      verified.replace("vault_ready=1 pid=401", "vault_ready=1 pid=9"),
                      verified.replace("read=denied", "read=allowed"),
                      verified.replace("write=denied", "write=allowed"),
                      verified.replace("sample=denied", "sample=unknown")]:
            self.assertFalse(passes(trace))


class MediaTests(unittest.TestCase):
    def test_observer_only_exports_a_guest_image(self):
        with tempfile.TemporaryDirectory() as folder, patch("build_lab.compile_lab") as compiler:
            base = Path(folder).resolve()
            image = base / "observe.img"
            target = base / "artifacts/windows/Always Locked Autologin.exe"
            target.parent.mkdir(parents=True)
            target.write_bytes(b"working")
            with patch("build_lab.REPO", base):
                for output, manager, owner, frozen in (
                        (None, None, True, False), (image, base / "guest.exe", True, False),
                        (image, None, False, False), (image, None, True, True)):
                    with self.assertRaises(ValueError):
                        build(None, output, manager, owner_trial=owner, frozen_watch=frozen, observe_sign_in=True)
                compiler.assert_not_called()
                compiler.return_value = b"media"
                self.assertIsNone(build(None, image, None, owner_trial=True, frozen_watch=False,
                                        observe_sign_in=True))
                self.assertTrue(compiler.call_args.kwargs["observe_sign_in"])
                self.assertEqual(image.read_bytes(), b"media")
                self.assertEqual(target.read_bytes(), b"working")
                self.assertFalse((base / "guest.exe").exists())

    def test_windows_rebuild_keeps_one_shortcut_target(self):
        with tempfile.TemporaryDirectory() as folder, patch("build_lab.compile_lab") as compiler:
            root = Path(folder).resolve()
            target = root / "artifacts/windows/Always Locked Autologin.exe"
            with patch("build_lab.REPO", root):
                for version in (b"first", b"second"):
                    def compile_version(zig, work, manager, **options):
                        self.assertTrue(manager and options["owner_trial"])
                        self.assertEqual(work.parent, target.parent)
                        (work / "Manager.exe").write_bytes(version)

                    compiler.side_effect = compile_version
                    result = build(None, None, None, owner_trial=True, frozen_watch=False)
                    self.assertEqual(result, target)
                    self.assertEqual(target.read_bytes(), version)
                self.assertEqual(list(target.parent.iterdir()), [target])

    def test_failed_windows_build_preserves_previous_exe(self):
        def partial_build(zig, work, manager, **options):
            (work / "Manager.exe").write_bytes(b"partial")
            raise RuntimeError("compiler failed")

        with tempfile.TemporaryDirectory() as folder, patch("build_lab.compile_lab", partial_build):
            root = Path(folder).resolve()
            target = root / "artifacts/windows/Always Locked Autologin.exe"
            target.parent.mkdir(parents=True)
            target.write_bytes(b"working")
            with patch("build_lab.REPO", root), self.assertRaisesRegex(RuntimeError, "compiler failed"):
                build(None, None, None, owner_trial=True, frozen_watch=False)
            self.assertEqual(target.read_bytes(), b"working")
            self.assertEqual(list(target.parent.iterdir()), [target])

    def test_separate_exports_leave_shortcut_target_untouched(self):
        def compile_copy(zig, work, manager, **options):
            (work / "Manager.exe").write_bytes(b"test")
            return b"media"

        with tempfile.TemporaryDirectory() as folder, patch("build_lab.compile_lab", compile_copy):
            base = Path(folder).resolve()
            root = base / "checkout"
            target = root / "artifacts/windows/Always Locked Autologin.exe"
            target.parent.mkdir(parents=True)
            target.write_bytes(b"working")
            with patch("build_lab.REPO", root):
                for owner_trial in (True, False):
                    name = "candidate" if owner_trial else "lab"
                    exe, image = base / (name + ".exe"), base / (name + ".img")
                    build(None, image, exe, owner_trial=owner_trial, frozen_watch=False)
                    self.assertEqual(exe.read_bytes(), b"test")
                    self.assertEqual(image.read_bytes(), b"media")
                    self.assertEqual(target.read_bytes(), b"working")

    def test_windows_profile_cannot_include_fault_injection(self):
        for options in (dict(owner_trial=True),
                        dict(manager=True, observe_sign_in=True),
                        dict(manager=True, owner_trial=True, test_media=False, observe_sign_in=True),
                        dict(manager=True, owner_trial=True, frozen_watch=True),
                        dict(manager=True, test_media=False)):
            with self.assertRaises(ValueError):
                compile_lab(None, None, **options)

    def owner_commands(self, **options):
        with tempfile.TemporaryDirectory() as folder, patch.dict("os.environ", WINDIR=folder), \
                patch("build_lab.subprocess") as compiler, patch("build_lab.package_manager") as package:
            path = Path(folder)
            (path / "lib/libc").mkdir(parents=True)
            zig = path / "zig.exe"
            zig.touch()
            csc = path / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
            csc.parent.mkdir(parents=True)
            csc.touch()
            result = compile_lab(zig, path, manager=True, owner_trial=True, **options)
            if options.get("test_media", True):
                package.assert_called_once_with(path)
                self.assertIs(result, package.return_value)
            else:
                package.assert_not_called()
                self.assertIsNone(result)
            commands = [list(map(str, call.args[0])) for call in compiler.run.call_args_list]
        return zig, commands

    def test_observer_build_only_instruments_expected_guest_components(self):
        for enabled in (False, True):
            _, commands = self.owner_commands(observe_sign_in=enabled)
            native = [Path(arg).name for command in commands if "-DLAB_OBSERVE_SIGN_IN" in command
                      for arg in command if arg.endswith(".c")]
            managed = [arg for command in commands if "/define:LAB_OBSERVE_SIGN_IN" in command
                       for arg in command if arg.startswith("/out:")]
            self.assertCountEqual(native, ["Helper.c", "LabView.c"] if enabled else [])
            self.assertCountEqual(managed, ["/out:Watch.exe", "/out:Gauge.exe"] if enabled else [])
            history = [arg for command in commands if any(Path(p).name == "BootHistory.cs" for p in command)
                       for arg in command if arg.startswith("/out:")]
            self.assertCountEqual(history, managed)

    def test_standalone_build_excludes_lab_components(self):
        zig, commands = self.owner_commands(test_media=False)
        self.assertTrue(any("Entry.c" in [Path(arg).name for arg in command] and
                            "Entry.exe" in command for command in commands))
        self.assertTrue(any("/out:Notice.exe" in command for command in commands))
        for command in commands:
            self.assertNotIn("-DLAB_OBSERVE_SIGN_IN", command)
            self.assertNotIn("/define:LAB_OBSERVE_SIGN_IN", command)
            self.assertNotIn("BootHistory.cs", [Path(arg).name for arg in command])
            self.assertIn("-DOWNER_TRIAL" if command[0] == str(zig) else "/define:OWNER_TRIAL", command)
            self.assertFalse(any(Path(arg).name in ("Gauge.cs", "check.cs", "Exercises.cs", "trial.ps1")
                                 for arg in command))
        resources = [arg.split(",")[-1] for arg in commands[-1] if arg.startswith("/resource:")]
        self.assertCountEqual(resources, ["Helper.exe", "Watch.exe", "Entry.exe", "LabView.dll", "Notice.exe",
                                          "FluentEmoji.LICENSE.txt"])
        icons = [Path(arg.split(":", 1)[1]) for arg in commands[-1] if arg.startswith("/win32icon:")]
        self.assertEqual(len(icons), 1)
        icon = icons[0].read_bytes()
        reserved, kind, count = struct.unpack_from("<HHH", icon)
        self.assertEqual((reserved, kind), (0, 1))
        sizes = set()
        for i in range(count):
            w, h, size, offset = struct.unpack_from("<BB6xII", icon, 6 + 16 * i)
            self.assertEqual(w, h)
            self.assertGreater(size, 0)
            self.assertLessEqual(offset + size, len(icon))
            sizes.add(w or 256)
        self.assertTrue({16, 20, 24, 32, 40, 48, 64, 128, 256} <= sizes)

    def test_manager_media_contains_only_manager_and_independent_tests(self):
        names = ("Manager.exe", "Check.exe", "Gauge.exe")
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)
            for name in names:
                (path / name).write_bytes(name.encode("ascii"))
            for extra in ("seat.bin", "TestSid", "Account", "Watch.exe", "prep.ps1"):
                (path / extra).write_bytes(b"UNRELATED-LAB-FIXTURE")
            disk = package_manager(path)
        root = disk[129*512:161*512]
        entries = [root[i:i+11] for i in range(0, len(root), 32) if root[i]]
        self.assertCountEqual(entries, [b"MANAGER EXE", b"CHECK   EXE", b"GAUGE   EXE", b"TRIAL   PS1"])
        self.assertNotIn(b"UNRELATED-LAB-FIXTURE", disk)
        self.assertIn(b"Manager.exe", disk)

    def test_setup_media_excludes_account_data(self):
        names = ("Helper.exe", "Watch.exe", "Entry.exe", "Check.exe", "Gauge.exe", "LabView.dll")
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)
            for name in names:
                (path / name).write_bytes(name.encode("ascii"))
            for extra in ("seat.txt", "seat.h", "seat.bin"):
                (path / extra).write_bytes(b"UNRELATED-LAB-FIXTURE")
            disk = package_lab(path)
        root = disk[129*512:161*512]
        entries = [root[i:i+11] for i in range(0, len(root), 32) if root[i]]
        expected = [f"{Path(n).stem:<8}{Path(n).suffix[1:]:<3}".upper().encode("ascii")
                    for n in (*names, "prep.ps1")]
        self.assertCountEqual(entries, expected)
        self.assertNotIn(b"UNRELATED-LAB-FIXTURE", disk)
        self.assertIn(hashlib.sha256(b"LabView.dll").hexdigest().encode("ascii"), disk)
        self.assertIn(b"-AsSecureString", disk)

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
