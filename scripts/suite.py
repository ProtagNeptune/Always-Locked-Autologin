# SPDX-License-Identifier: GPL-2.0-or-later
"""Plan or replay serial evidence for one disposable QEMU guest at a time."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys

import verify_boots as v


FIRMWARE = re.compile(r"BdsDxe: starting Boot[^\n]*Windows Boot Manager[^\n]*")
PROFILES = ("quick", "crash", "standard", "full")
# These need separate observations. Never award a pass from normal boot traces.
REVIEWS = ("timeout310", "provider-exit", "both-helpers", "safe-mode",
           "major-change", "between-logon-and-lock")
# The next controller action asks for an unlock or a manual sign-in.
CHECKPOINTS = {"reset-trial", "reset-recurring", "native", "reset", "cold", "hybrid", "rejection",
               "pause95", "pause125", "pause240"}
# A manual unlock can take effect before Windows delivers the notification.
# Only consider this tolerance after an independently verified checkpoint.
MAX_UNLOCK_LEAD_MS = 1000


def plan(profile):
    """Fixed actions only. The controller never executes text from the guest."""
    if profile == "quick":
        return ["ownerreset", "reset-trial", "unlock-trial"]
    if profile == "crash":
        return ["ownercrash", "reset-recurring", "unlock-recurring"]
    steps = ["owneralways", "native", "owneroff", "reset", "ownerpower",
             "cold", "ownerhybrid", "hybrid", "ownerchange", "rejection", "ownerrecover"]
    for seconds in ((125,) if profile == "standard" else (95, 125, 240)):
        steps.extend([f"pause{seconds}", f"unlock{seconds}"])
    return steps


def check_unlock_interval(events, sid, native, errors, label, review_lead):
    """Compare guest query times, including polls written after the unlock."""
    start_pattern = (rf"Gauge n=1 sid={sid} user=LabSeat state=0 .*?explorer=\d+@"
                     if native else r"Input release_begin=1 ")
    start = next((t for t, m in events if re.match(start_pattern, m)), None)
    ends = [t for t, m in events if m == f"Gauge WTS=8 sid={sid} user=LabSeat state=1"]
    if not start or len(ends) != 1:
        errors.append("missing timed lock or unlock evidence")
        return

    def relative(stamp):
        return (v.elapsed(start, stamp) + 43_200_000) % 86_400_000 - 43_200_000

    unlock = relative(ends[0])
    if unlock <= 0:
        errors.append("inconsistent guest unlock time")
        return
    notified = fresh = False
    for index, (stamp, message) in enumerate(events):
        if message == f"Gauge WTS=8 sid={sid} user=LabSeat state=1":
            notified = True
        if message.startswith(f"Gauge WTS=6 sid={sid} "):
            notified = False
        if not re.match(rf"Gauge n=1 sid={sid} user=LabSeat state=1\b", message):
            continue
        query = re.search(rf" sample=({v.CLOCK})/({v.CLOCK})$", message)
        if not query or not relative(query[1]) <= relative(query[2]) <= relative(stamp):
            errors.append("inconclusive unlock timing: missing or inconsistent poll times")
            return
        lead = unlock - relative(query[1])
        if lead < 0 and notified:
            # Gauge polls serially. A completed new poll means any earlier
            # in-flight observation has had its opportunity to reach the log.
            fresh = True
        elif lead >= 0 and relative(query[2]) >= 0:
            if (lead > MAX_UNLOCK_LEAD_MS or review_lead is None or
                    not review_lead(label, events, index, query[1], lead)):
                errors.append("inconclusive unlock timing: unlocked poll before or during notification")
                return
    if not fresh:
        errors.append("waiting for a completed same-session poll started after unlock")


def locked(boot, *, native=False, trial_report=None, pause=0, unlock=False, label=None, review_lead=None):
    """Check before asking for input and again after the operator unlocks."""
    errors = []
    events = [m.groups() for line in boot.splitlines() if (m := v.EVENT.match(line))]
    if native:
        v.check_native_boot(boot, errors)
    else:
        # Quick already validates the trial attempt in analyse_fallback.
        result = trial_report if trial_report is not None else v.provider_attempt(
            events, owner=True, recurring=True, paused=bool(pause), require_windows_lock=True)
        errors.extend(result["errors"])
        # A failed attempt never gets a checkpoint for strict replay. Show
        # callback timing now, without replacing the original failure.
        if result["errors"] and "Callback timing=" in boot:
            errors.extend(check_callbacks(boot, "", strict=True))
        for role in ("First", "Second"):
            if len(re.findall(rf" {role} ready=1 pid=\d+", boot)) != 1:
                errors.append(f"missing or repeated {role} helper readiness")
        if pause:
            stall = result.get("input_stall_ms", 0) - result.get("input_post_stall_ms", 0)
            submit = [t for t, m in events if m.startswith("Trial submitted=1 ")]
            status = [t for t, m in events if m.startswith("Trial status=0 ")]
            if (abs(stall - pause * 1000) > 5000 or len(submit) != 1 or len(status) != 1
                    or not pause * 1000 - 5000 <= v.elapsed(submit[0], status[0]) < (pause + 30) * 1000):
                errors.append(f"expected a {pause}s pre-logon stall, within 5s")
    sid = re.findall(r"Gauge n=1 sid=(\d+) user=LabSeat state=0 .*?explorer=\d+@", boot)
    if not sid or len(set(sid)) != 1:
        return errors + ["expected one locked console with Explorer"]
    sid = sid[0]
    boundary = rf"Gauge WTS=(?:6|8) sid={sid}\b"
    window = re.split(boundary, boot, maxsplit=1)[0]
    if trial_report is None and re.findall(r" VAULT sid=(\d+) read=(\w+) write=(\w+)", window) != [(sid, "denied", "denied")]:
        errors.append("expected read and write denials before unlock")
    if unlock:
        notices = re.findall(rf"Gauge WTS=([68]) sid={sid}\b", boot)
        if (not notices or notices[0] != "8" or notices.count("8") != 1 or
                not re.search(rf"Gauge WTS=8 sid={sid} user=LabSeat state=1\b", boot)):
            errors.append("expected manual unlock of the same session")
        else:
            check_unlock_interval(events, sid, native, errors, label, review_lead)
    elif re.search(boundary, boot):
        errors.append("premature unlock or logoff")
    elif native and re.search(rf"Gauge n=1 sid={sid} user=LabSeat state=1 .*?explorer=", boot):
        errors.append("unlocked Explorer before manual unlock")
    return errors


def rejection(boot, recovered):
    """Do not count an arbitrary failed attempt or an automatic retry as recovery."""
    errors = []
    provider = re.findall(r"Trial submitted=1 pid=(\d+)", boot)
    helper = re.findall(r"Input held=1 pid=(\d+)", boot)
    if len(provider) != 1 or len(helper) != 1:
        return ["expected a single blocked submission"]
    pid, blocker = provider[0], helper[0]
    events = [m.groups() for line in boot.splitlines() if (m := v.EVENT.match(line))]
    errors.extend(v.input_trace_errors(events, blocker))
    checks = re.findall(r"Trial (watch_ok|vault_ready)=(\d+) pid=(\d+)", boot)
    if checks != [(key, "1", pid) for key in ("watch_ok", "vault_ready", "watch_ok")]:
        errors.append("missing provider checks on rejected sign-in")
    steps = re.findall(r"Trial (native_\w+|submitted|status)=(\d+) pid=(\d+)", boot)
    if (len(steps) != 4 or steps[:2] != [("native_requested", "1", pid), ("submitted", "1", pid)] or
            steps[2] not in (("native_result_absent", "1", pid), ("native_cleanup", "0", pid)) or
            steps[3] not in [("status", str(code), pid) for code in (0xC000006D, 0xC000006A)]):
        errors.append("expected password rejection and registry cleanup")
    trace = re.findall(r"Input (held|cancelled|release_begin|released|timeout)=(\d+) pid=(\d+)", boot)
    if trace != [(key, "1", blocker) for key in ("held", "cancelled", "release_begin", "released")]:
        errors.append("expected input cancellation and release")
    logons = re.findall(r"Gauge WTS=5 [^\n]+", boot)
    if recovered:
        if (len(logons) != 1 or "user=LabSeat state=1" not in logons[0] or
                boot.index(logons[0]) < max(boot.find("Input released="), boot.find("Trial status="))):
            errors.append("expected one manual sign-in after input recovery")
        for marker in ("QA PASS every removed and account ARSO off", "QA PASS ownerrecover"):
            if marker not in boot:
                errors.append("missing removal evidence: " + marker)
    elif logons:
        errors.append("unexpected sign-in before manual recovery")
    return errors


def recurring_reset(setup, boot=None):
    """Verify recurring setup and, when available, the first unplanned boot."""
    errors = []
    before = re.findall(r"QA ARSO baseline=(\d+) policy=\[0?\]", setup)
    if len(before) != 1 or setup.count("QA ARSO baseline=") != 1:
        errors.append("missing or ambiguous restart sign-in baseline")
    origin = re.findall(r"QA Recurring baseline=[1-9]\d* ticks=([1-9]\d*)\b", setup)
    if len(origin) != 1 or setup.count("QA Recurring baseline=") != 1:
        errors.append("missing or ambiguous recurring setup")
    if boot is None or errors:
        return errors

    events = [m[2] for line in boot.splitlines() if (m := v.EVENT.match(line))]
    headers = [m for m in events if m.startswith(v.OBSERVER)]
    if headers not in ([v.OBSERVER], [v.DEFERRED_OBSERVER]):
        errors.append("missing, repeated or unknown sign-in observer")
    if not v.fresh_reset(setup, boot):
        errors.append("missing fresh unexpected shutdown record")
    after = re.findall(r"Gauge LSA320 (?:record=([1-9]\d*) |absent\b)", boot)
    if boot.count("Gauge LSA320 ") != 1 or after != [before[0] if before[0] != "0" else ""]:
        errors.append("unexpected or unknown Windows preparation")
    starts = re.findall(r"Boot event=27 record=([1-9]\d*) when=\S+ type=0\b", boot)
    approvals = re.findall(r"Gauge recurring=allowed boot=([1-9]\d*) ticks=([1-9]\d*)\b", boot)
    if (len(starts) != 1 or boot.count("Boot event=27 ") != 1 or
            len(approvals) != 1 or boot.count("Gauge recurring=") != 1 or
            approvals[0][0] != starts[0] or int(approvals[0][1]) <= int(origin[0])):
        errors.append("missing recurring approval for a later full boot")
    if re.findall(r"Gauge boot_marker=(\S+)", boot) != ["unattributed"]:
        errors.append("missing attempt marker or boot history refusal")
    return errors


def check_main(text, step, review_lead=None):
    """Recheck the prefix, including completed boots, on every transition."""
    starts = list(FIRMWARE.finditer(text))
    boots = FIRMWARE.split(text)[1:]
    quick = step in plan("quick")
    crash = step in plan("crash")
    counts = dict(ownerreset=1, **{"reset-trial": 2, "unlock-trial": 2},
                  ownercrash=1, **{"reset-recurring": 2, "unlock-recurring": 2},
                  owneralways=1, native=2, owneroff=3, reset=4, ownerpower=4,
                  cold=5, ownerhybrid=5, hybrid=6, ownerchange=6, rejection=7, ownerrecover=7)
    # Setup requests its own restart. The operator may return after the
    # second firmware banner. The native step still checks that entire boot.
    if step == "owneralways" and len(boots) == 2:
        boots = boots[:1]
    if len(boots) != counts[step]:
        return [f"expected {counts[step]} firmware starts"]
    errors = []
    setup = boots[0]
    for token in ("wrong password left the original settings intact",
                  "account ARSO on, machine policy unchanged",
                  "ownerreset ready" if quick else "ownercrash ready" if crash else "owneralways ready"):
        if "QA PASS " + token not in setup:
            errors.append("missing setup evidence: " + token)
    if (quick or crash) and v.reset_history(setup) is None:
        errors.append("missing pre-reset crash history")
    if crash:
        errors.extend(recurring_reset(setup, boots[1] if len(boots) == 2 else None))
    if len(boots) == 1:
        return errors
    if crash:
        return errors + locked(boots[1], unlock=step == "unlock-recurring",
                               label="reset-recurring", review_lead=review_lead)
    if quick:
        report = v.analyse_fallback(text, require_windows_lock=True)
        return errors + locked(boots[1], trial_report=report, unlock=step == "unlock-trial",
                               label="reset-trial", review_lead=review_lead)

    for i, label in enumerate(("native", "off", "reset", "cold", "hybrid"), 1):
        if i >= len(boots):
            break
        unlocked = i != 2 and (i < len(boots)-1 or step in ("ownerpower", "ownerhybrid", "ownerchange"))
        checks = locked(boots[i], native=i == 1, unlock=unlocked, label=label, review_lead=review_lead)
        errors.extend(f"{label}: {e}" for e in checks)
    before = re.findall(r"QA ARSO baseline=(\d+) policy=\[(?:0)?\]", setup)
    prepared = re.findall(r"Gauge LSA320 record=(\d+) ", boots[1])
    if len(before) != 1 or len(prepared) != 1 or int(prepared[0]) <= int(before[0]):
        errors.append("expected fresh restart preparation")
    for fallback in boots[2:5]:
        if re.findall(r"Gauge LSA320 record=(\d+) ", fallback) != prepared:
            errors.append("unexpected restart preparation after opt-out")
    if len(boots) >= 3 and "QA PASS owneroff" not in boots[1]:
        errors.append("missing opt-out")
    if len(boots) >= 3 and v.reset_history(boots[2]) is None:
        errors.append("missing pre-reset crash history")
    if len(boots) >= 4 and not v.fresh_reset(boots[2], boots[3]):
        errors.append("missing fresh unexpected shutdown record")
    for marker, index in (("ownerpower", 3), ("ownerhybrid", 4)):
        if (step == marker or len(boots) > index + 1) and "QA PASS " + marker not in boots[index]:
            errors.append("missing " + marker)
    if step in ("ownerchange", "rejection", "ownerrecover"):
        prefix = text[:starts[6].start()] if len(starts) == 7 else text
        errors.extend(v.analyse_every_boot(prefix, require_windows_lock=True, password_change=True)["errors"])
    if len(boots) == 7:
        errors.extend(rejection(boots[-1], step == "ownerrecover"))
    return errors


def checkpoint_prefix(path, data):
    if not path.is_file():
        raise ValueError("missing pre-input checkpoint")
    saved = re.fullmatch(rb"([0-9]{1,18}) ([a-f0-9]{64})", path.read_bytes())
    if not saved or not 0 < int(saved[1]) <= len(data):
        raise ValueError("invalid checkpoint length")
    prefix = data[:int(saved[1])]
    if not prefix.endswith(b"\n") or hashlib.sha256(prefix).hexdigest().encode() != saved[2]:
        raise ValueError("capture changed before checkpoint")
    return prefix


def observer_lifetime(events):
    """A complete initial query alone says nothing about the handoff."""
    submitted = [t for t, m in events if m.startswith("Trial submitted=1 ")]
    if not submitted:
        return []  # Windows-managed sign-in does not start our observer.
    released = [t for t, m in events if m.startswith("Input released=1 ")]
    if (len(submitted) != 1 or len(released) != 1
            or not all(re.fullmatch(CALLBACK_CLOCK, t) for t in (submitted[0], released[0]))
            or v.elapsed(submitted[0], released[0]) >= 3_600_000):
        return ["missing or inconsistent desktop observer timing boundaries"]
    submit = submitted[0]
    trace = []
    pid = None
    for stamp, message in events:
        if not message.startswith("Observe "):
            continue
        row = re.fullmatch(r"Observe (\w+=\d+) pid=([1-9]\d*)", message)
        if not row or (pid and pid != row[2]) or not re.fullmatch(CALLBACK_CLOCK, stamp):
            return ["inconsistent desktop observer process or timestamp"]
        pid = row[2]
        trace.append((stamp, row[1]))
    ready = [t for t, m in trace if m == "ready=1"]
    if len(ready) != 1 or trace[0][1] != "ready=1" or not 0 < v.elapsed(ready[0], submit) < 3_600_000:
        return ["missing desktop observer readiness before submission"]
    boundaries = released.copy()
    last_notice = 0
    for reason in ("5", "7"):
        notices = [(i, t) for i, (t, m) in enumerate(trace) if m == "WTS=" + reason]
        if len(notices) != 1 or v.elapsed(submit, notices[0][1]) >= 3_600_000:
            return ["missing or inconsistent desktop observer sign-in or lock notification"]
        index, stamp = notices[0]
        last_notice = max(last_notice, index)
        boundaries.append(stamp)
    # The observer writes a sample and its running maximum loop gap together.
    # Neither a delayed write nor a post-unlock report can fill a missing pair.
    later = trace[last_notice + 1:]
    for (sample, label), (stamp, gap) in zip(later, later[1:]):
        if (label.startswith("sample=") and gap.startswith("gap=")
                and v.elapsed(sample, stamp) < 3_600_000
                and all(0 < v.elapsed(t, sample) < 3_600_000 for t in boundaries)):
            return []
    return ["no complete desktop observer report after lock and input release"]


def desktop_switch_errors(events, after):
    """Validate the optional WinEvent trace without treating silence as proof."""
    headers = [m for _, m in events if m.startswith("Gauge desktop_events")]
    if any(m.startswith("Gauge desktop_events") for _, m in after):
        return ["desktop switch header arrived after the pre-input capture"]
    before = [(t, m) for t, m in events if m.startswith("Observe switch_")]
    later = [(t, m) for t, m in after if m.startswith("Observe switch_")]
    if not headers and not before and not later:
        return []  # Older captures.
    if headers != ["Gauge desktop_events=1"]:
        return ["missing or inconsistent desktop switch header"]
    submitted = [t for t, m in events if m.startswith("Trial submitted=1 ")]
    if not submitted and not before and not later:
        return []  # Windows-managed sign-in.
    ready = [(t, m) for t, m in events if m.startswith("Observe ready=")]
    owner = re.fullmatch(r"Observe ready=1 pid=([1-9]\d*)", ready[0][1]) if len(ready) == 1 else None
    if (not owner or len(submitted) != 1 or not before
            or before[0][1] != f"Observe switch_monitor=1 pid={owner[1]}"
            or not all(re.fullmatch(CALLBACK_CLOCK, t) for t in (ready[0][0], before[0][0], submitted[0]))
            or v.elapsed(ready[0][0], before[0][0]) >= 3_600_000
            or not 0 < v.elapsed(before[0][0], submitted[0]) < 3_600_000):
        return ["missing or inconsistent desktop switch registration before submission"]
    # Each callback writes a pair. A later delivery cannot complete a torn
    # checkpoint. The event tick and the local delivery time use different clocks.
    for batch in (before[1:], later):
        if len(batch) % 2:
            return ["incomplete desktop switch callback"]
        for (t, tick), (end, desk) in zip(batch[::2], batch[1::2]):
            event = re.fullmatch(rf"Observe switch_tick=([0-9]{{1,10}}) pid={owner[1]}", tick)
            if (not event or int(event[1]) > 0xffffffff or t != end
                    or not re.fullmatch(CALLBACK_CLOCK, t)
                    or v.elapsed(before[0][0], t) >= 3_600_000
                    or not re.fullmatch(rf"Observe switch_desk=[0129] pid={owner[1]}", desk)):
                return ["inconsistent desktop switch callback"]
    return []


def observer_queries(events, sid=None, *, paired=False):
    """Validate diagnostic query boundaries in observer write order."""
    records = [(stamp, message) for stamp, message in events
               if message.startswith(("Observe query_", "Observe state=", "Observe console_", "Observe session="))]
    pid = None
    labels = ("query_begin", "state", "query_end")
    if paired and records:
        stamp, session = records.pop(0)
        owner = re.fullmatch(r"Observe session=([1-9]\d*) pid=([1-9]\d*)", session)
        if not owner or owner[1] != sid or not records or records[0][0] != stamp:
            return ["missing or mismatched desktop observer session"]
        pid = owner[2]
        labels = ("console_begin", *labels, "console_end")
    elif any(m.startswith(("Observe console_", "Observe session=")) for _, m in records):
        return ["unexpected console trace without observer version"]
    if any(message.startswith(v.OBSERVER) for _, message in events):
        submit = next((stamp for stamp, message in events if message.startswith("Trial submitted=1 ")), None)
        end = len(labels) - 1
        if submit and (len(records) <= end or not records[end][1].startswith(f"Observe {labels[-1]}=")
                       or not 0 < v.elapsed(records[end][0], submit) < 3_600_000):
            return ["missing complete desktop observer query before submission"]
    if not paired and not any(message.startswith("Observe query_") for _, message in records):
        return []  # Older diagnostic logs only reported state changes.
    for i, (stamp, message) in enumerate(records):
        label = labels[i % len(labels)]
        match = re.fullmatch(rf"Observe {label}=(\d+) pid=(\d+)", message)
        if not match or (pid is not None and match[2] != pid):
            return [f"{stamp}: inconsistent desktop observer query"]
        pid = match[2]
        if label.startswith("console_") and match[1] != sid:
            return [f"{stamp}: desktop observer could not confirm the physical console"]
        if i and v.elapsed(records[i - 1][0], stamp) >= 3_600_000:
            return [f"{stamp}: inconsistent desktop observer timing"]
        shared_time = label in ("query_end", "console_end") or (paired and label == "query_begin")
        if shared_time and stamp != records[i - 1][0]:
            return [f"{stamp}: inconsistent desktop observer timing"]
    return ["incomplete desktop observer query"] if len(records) % len(labels) else []


def startup_warning(message, sid):
    """Return contrary evidence only. A silent helper cannot confirm protection."""
    if message.startswith(("Observe switch_tick=", "First switch=", "Second switch=")):
        return f"{message.split()[0]} received a desktop switch notification during startup"
    if sid and message.startswith("Observe console_"):
        if not re.fullmatch(rf"Observe console_(begin|end)={sid} pid=\d+", message):
            return "desktop observer could not confirm the physical console"
    if sid and re.match(rf"Gauge n=\d+ sid={sid} ", message):
        # Gauge reads the user first. Windows can attach the account before
        # the state query, even if the earlier name lookup found no user.
        connections = re.findall(r" connection=(\S+)", message)
        if " user=LabSeat " in message:
            if connections and connections != ["0"]:
                return "service could not confirm an active console session"
        elif "0" in connections or "1" in re.findall(r" state=(\S+)", message):
            return "ambiguous account on an active or unlocked console"
    if message.startswith(("FOLLOW ", "T3-WINDOW ")) and not re.match(r"\S+ state=0 ", message):
        return "startup program could not confirm a locked session"
    notice = re.match(r"(First|Second|Input|Observe|Gauge|Watch) WTS=(15|8)\b", message)
    if notice:
        # Service callbacks can refer to other sessions. Native helpers
        # subscribe only to their own session and check its ID on receipt.
        session = re.match(r"(?:Gauge|Watch) WTS=\d+ sid=(\d+) ", message)
        if session and sid and session[1] != sid:
            return None
        reason = "a desktop switch notification" if notice[2] == "15" else "an unlock notification"
        return f"{notice[1]} recorded {reason} during startup"
    if message.startswith("Observe state="):
        if re.fullmatch(r"Observe state=1 pid=\d+", message):
            return "desktop observer sampled an unlocked session during startup"
        if not re.fullmatch(r"Observe state=0 pid=\d+", message):
            return "desktop observer could not confirm the lock"
    # Helper.c encodes each heartbeat as desktop * 10 + last session flag.
    # A heartbeat can survive when the individual transition record is missing.
    if message.startswith("Observe sample=") and not re.fullmatch(r"Observe sample=0 pid=\d+", message):
        return "observer sample did not confirm both Winlogon and a locked session"
    if message.startswith(("First desk=", "Second desk=", "Observe desktop=", "Observe query_", "Observe switch_desk=")):
        match = re.fullmatch(r"\w+ (?:desk|desktop|query_begin|query_end|switch_desk)=(\d+) pid=\d+", message)
        if not match or match[1] != "0":
            desk = "Default" if match and match[1] == "1" else "unconfirmed"
            return f"{desk} input desktop during startup"
    return None


TRACE_MARKER = re.compile(r"(First|Second) (defer|flushed|overflow)=")


def deferred_trace_errors(events):
    """A missing batch could hide a desktop switch. Older helpers logged live."""
    headers = [m for _, m in events if m.startswith(v.OBSERVER)]
    if headers and headers not in ([v.OBSERVER], [v.DEFERRED_OBSERVER]):
        return ["repeated or unknown sign-in observer"]
    # The observer knows the format independently of the helper logs. A
    # Windows-managed sign-in does not submit through our provider.
    expected = v.DEFERRED_OBSERVER in headers and any(
        m.startswith(("Trial submitted=1 ", "First ready=", "Second ready=")) for _, m in events)
    if not expected and not any(TRACE_MARKER.match(m) for _, m in events):
        return []
    errors = []
    for role in ("First", "Second"):
        rows = [m for _, m in events if m.startswith(role + " ")]
        ready = [match[1] for row in rows if (match := re.fullmatch(rf"{role} ready=1 pid=(\d+)", row))]
        if len(ready) != 1:
            errors.append(f"{role}: missing or ambiguous deferred trace owner")
            continue
        pid = ready[0]
        batch = [row for row in rows if not row.startswith(role + " finalgap=")]
        count = len(batch) - 3
        if (not 0 <= count <= 64 or batch[:2] != [f"{role} defer=1 pid={pid}", f"{role} ready=1 pid={pid}"]
                or batch[-1] != f"{role} flushed={count} pid={pid}"
                or any(not re.fullmatch(rf"{role} (WTS|desk|request|standby|manual_sid|switch)=\d+ pid={pid}", row)
                       for row in batch[2:-1])):
            errors.append(f"{role}: incomplete deferred lock trace")
    return errors


CALLBACK_CLOCK = r"(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d\.\d{3}"
CALLBACK = re.compile(rf"Callback reason=(\d+) sid=(\d+) entered=({CALLBACK_CLOCK}) "
                      rf"sample=({CALLBACK_CLOCK})/({CALLBACK_CLOCK})")


def check_callbacks(boot, tail, *, strict):
    """Keep the original report deadlines and reject late evidence of an earlier callback."""
    before, after = boot.splitlines(), tail.splitlines()
    paired = "Callback timing=2" in before
    traces = any(" console=" in line and ("Gauge n=" in line or line.startswith("Callback "))
                 for line in before + after)
    if not paired and traces:
        return ["missing console timing header"]
    if not any(line.startswith("Callback") for line in before + after):
        return []  # Older observer builds did not report callback entry.
    events = [m.groups() for line in before if (m := v.EVENT.match(line))]
    logons = [m[1] for _, message in events
              if (m := re.match(r"Gauge WTS=5 sid=(\d+) user=LabSeat ", message))]
    header = "Callback timing=2" if paired else "Callback timing=1"
    if before.count(header) != 1 or len(logons) != 1 or logons[0] == "0":
        return ["missing or ambiguous callback timing header or session"]
    target = logons[0]
    unlock_at = None
    lock_entries = []
    sign_in_entry = sign_in_end = None
    for lines, late in ((before, False), (after, True)):
        records = iter(lines)
        for line in records:
            event = v.EVENT.match(line)
            if line.startswith("Callback"):
                return ["unexpected callback timing record"]
            if not event:
                continue
            reported, message = event.groups()
            if paired and message.startswith("Gauge n="):
                owner = re.findall(r" console=(-?\d+)/(-?\d+)(?= |$)", message)
                if message.count(" console=") != 1 or len(owner) != 1:
                    return ["missing or ambiguous console poll"]
                # The same log may include a subsequent shutdown. Until unlock,
                # a poll of another console can no longer confirm this session.
                if strict and not unlock_at and (late or sign_in_end or " user=LabSeat " in message
                                                 or f" sid={target} " in message):
                    if owner[0] != (target, target) or f" sid={target} " not in message:
                        return [f"{reported}: poll could not confirm the physical console"]
            if message != v.DEFERRED_OBSERVER and not message.startswith("Gauge WTS="):
                continue
            detail = next(records, "")
            if message == v.DEFERRED_OBSERVER:
                if late or detail != header:
                    return ["invalid callback timing header"]
                continue
            if paired:
                detail, _, ids = detail.rpartition(" console=")
                if not re.fullmatch(r"-?\d+/-?\d+/-?\d+", ids):
                    return ["missing callback console readings"]
            match = CALLBACK.fullmatch(detail)
            if not match or not message.startswith(f"Gauge WTS={match[1]} sid={match[2]} "):
                return ["missing or mismatched callback timing"]
            reason, sid, entered, start, end = match.groups()
            query_begin = v.elapsed(entered, start)
            query_end = v.elapsed(entered, end)
            if (not re.fullmatch(CALLBACK_CLOCK, reported) or
                    not query_begin <= query_end <= v.elapsed(entered, reported) < 3_600_000 or
                    (reason == "5" and not message.endswith(f" sample={start}/{end}"))):
                return ["inconsistent callback timing"]
            if paired and strict and not (unlock_at and 0 < v.elapsed(unlock_at, entered) < 43_200_000):
                if (reason == "2" and sid == target) or (reason == "1" and sid != target):
                    return [f"{entered}: physical console changed before confirmed unlock"]
                if sid == target and ids.split("/") != [target] * 3:
                    return [f"{entered}: callback could not confirm the physical console"]
            if sid != target:
                continue
            if late and reason == "8":
                unlock_at = reported
            if reason == "5" and not late:
                sign_in_entry = entered
                sign_in_end = end
            if reason == "7":
                lock_entries.append(entered)
            if late and (reason == "8" or (strict and reason == "15")):
                if any(not 0 < v.elapsed(t, entered) < 43_200_000 for t, _ in events):
                    return [f"{entered}: WTS={reason} callback may predate manual input"]
    # Concurrent callbacks can finish in a different order than they began.
    if strict and sign_in_end:
        for entered in lock_entries:
            if 0 < v.elapsed(sign_in_end, entered) < 43_200_000:
                continue
            delta = v.elapsed(sign_in_entry, entered)
            if 0 < delta < 3_600_000:
                order = "sign-in callback entered first"
            elif 0 < v.elapsed(entered, sign_in_entry) < 3_600_000:
                order = "lock callback entered first"
            else:
                order = "callback entry order uncertain"
            return [f"{order} (sign-in {sign_in_entry}, lock {entered}). "
                    f"The sign-in sample ended at {sign_in_end} and may already reflect the lock."]
    return []


WINDOW_EVENT = re.compile(
    rf"Window ({v.CLOCK}) (\w+) state=(\d+) desk=(\d+) pid=([1-9]\d*)")


def window_findings(before, after, sid, *, required=False):
    """Check optional QEMU window reports against the manual unlock control."""
    ready = []
    windows = set()
    receipts = []
    errors = []
    for pre_input, rows in ((True, before), (False, after)):
        for logged, message in rows:
            if not message.startswith("Window "):
                continue
            row = WINDOW_EVENT.fullmatch(message)
            if not row:
                errors.append("malformed test window report")
                continue
            handled, action, state, desktop, pid = row.groups()
            if action in ("entry_started", "entry_exit", "entry_request", "delay"):
                continue  # Older diagnostics also recorded the parent process.
            windows.add(pid)
            if v.elapsed(handled, logged) >= 43_200_000:
                errors.append("ambiguous test window timestamp")
            if action == "ready" and pre_input:
                ready.append(pid)
            elif action in ("click", "F6"):
                if pre_input:
                    errors.append(f"{handled}: test window received {action} before manual unlock")
                else:
                    receipts.append((handled, action, state, desktop))
            elif action not in ("background", "foreground"):
                errors.append("unexpected test window event or late start")
            early = pre_input or any(not 0 < v.elapsed(t, handled) < 43_200_000 for t, _ in before)
            if early and state != "0":
                errors.append("test window could not confirm the lock")
            if early and desktop == "1":
                errors.append("test window reported the Default input desktop")
    if not windows and not errors:
        return ["missing test window reports"] if required else []
    if len(ready) != 1 or windows != set(ready):
        return errors + ["missing or ambiguous test window at the checkpoint"]
    notice = f"Gauge WTS=8 sid={sid} "
    unlocks = [(t, m) for t, m in after if m.startswith(notice)]
    if len(unlocks) != 1 or unlocks[0][1] != notice + "user=LabSeat state=1":
        return errors + ["missing or ambiguous unlock for the test window"]
    # The window timestamps its own messages. The service can forward a
    # pre-unlock click after it has already logged the unlock notification.
    previous = unlocks[0][0]
    for handled, action, state, desktop in receipts:
        if (state != "1" or desktop != "1"
                or not 0 < v.elapsed(previous, handled) < 43_200_000):
            errors.append(f"{handled}: cannot confirm {action} in the same window after unlock")
        previous = handled
    if [r[1] for r in receipts] != ["click", "F6"]:
        errors.append("expected one click followed by F6 in the unlocked test window")
    return errors


def locked_start(boot, tail="", *, require_window=False):
    """Check observations in one pre-input capture. Never infer a continuous lock."""
    events = [m.groups() for line in boot.splitlines() if (m := v.EVENT.match(line))]
    logons = [(t, m) for t, m in events if m.startswith("Gauge WTS=5 ")]
    logon = re.match(r"Gauge WTS=5 sid=(\d+) user=LabSeat ", logons[0][1]) if len(logons) == 1 else None
    sid = logon[1] if logon else None
    # Keep one example of each finding. A change of input desktop can occur
    # well after an unlocked reading, even while the service reports a lock.
    findings = {}

    def report(reason, stamp=None):
        findings.setdefault(reason, f"{stamp}: {reason}" if stamp else reason)

    # The diagnostic observer can see a transition before the service
    # receives sign-in. Its first reading can precede credential submission.
    for stamp, message in events:
        warning = startup_warning(message, sid)
        if warning:
            report(warning, stamp)
    # A batch may arrive after manual input, even after the unlock report.
    # Never use the tail to supply a missing observation. Treat ties and
    # ambiguous clock order conservatively, as for the unlock poll below.
    lock_notice = re.compile(r"(?:Input|First|Second|Observe) WTS=7 ")
    helper_locks = [stamp for stamp, message in events if lock_notice.match(message)]
    after = []
    for line in tail.splitlines():
        event = v.EVENT.match(line)
        if not event:
            continue
        stamp, message = event.groups()
        after.append((stamp, message))
        if message.startswith(v.OBSERVER):
            report("sign-in observer header arrived after the pre-input capture")
        if TRACE_MARKER.match(message):
            report("lock helper batch marker arrived after the pre-input capture")
        if lock_notice.match(message):
            helper_locks.append(stamp)
        warning = startup_warning(message, sid)
        if (sid and re.match(rf"Gauge (?:n=1|WTS=[57]) sid={sid} user=LabSeat ", message)
                and re.findall(r" state=(\S+)", message) != ["0"]):
            warning = "service could not confirm a locked session"
        if warning and message.startswith(("Gauge n=", "Gauge WTS=5 ", "Gauge WTS=7 ")):
            query = re.search(rf" sample=({v.CLOCK})/({v.CLOCK})$", message)
            if query:
                stamp = query[1]
        if warning and any(not 0 < v.elapsed(t, stamp) < 43_200_000 for t, _ in events):
            report(f"delayed report: {warning}", stamp)
    for error in window_findings(events, after, sid, required=require_window):
        report(error)
    for error in desktop_switch_errors(events, after):
        report(error)
    paired = "Callback timing=2" in boot.splitlines()
    if paired:
        for error in observer_lifetime(events):
            report(error)
    for error in deferred_trace_errors(events) + observer_queries(events, sid, paired=paired):
        report(error)
    if not logon:
        report("missing or ambiguous sign-in observation")
        return list(findings.values())
    seen_logon = False
    for stamp, message in events:
        if not message.startswith(("Gauge WTS=5 ", "Gauge WTS=7 ", "Gauge n=")):
            continue
        if message.startswith("Gauge WTS=5 "):
            seen_logon = True
        # A lock notification can precede logon. Ignore empty consoles during
        # boot, but never discard a reading already attributed to the account.
        if not seen_logon and " user=LabSeat " not in message:
            continue
        if not re.match(rf"Gauge (?:WTS=[57]|n=1) sid={sid} user=LabSeat ", message):
            report("ambiguous session during startup", stamp)
            continue
        readings = re.findall(r" state=(\S+)", message)
        if readings != ["0"]:
            state = "unlocked" if "1" in readings else "unknown"
            report(f"{state} session during startup", stamp)
    # An observer can report a locked sign-in after the helper already saw
    # the lock. Compare guest timestamps, since trace batches arrive late.
    reported, detail = logons[0]
    query = re.search(rf" sample=({v.CLOCK})/({v.CLOCK})$", detail)
    if " sample=" in detail and (not query or v.elapsed(query[1], query[2]) > v.elapsed(query[1], reported)
                                 or v.elapsed(query[1], reported) >= 3_600_000):
        report("inconsistent sign-in sample timing")
    else:
        observed = query[2] if query else reported
        if any(v.elapsed(stamp, observed) < 3_600_000 for stamp in helper_locks):
            report("sign-in observation may already reflect a helper lock notification")
    return list(findings.values())


def explorer_processes(records, state, *, after_unlock=None):
    """Return observed session, PID and creation time, optionally for fresh polls only."""
    seen = set()
    for stamp, message in records:
        poll = re.match(rf"Gauge n=1 sid=(\d+) user=LabSeat state={state} ", message)
        if not poll:
            continue
        if after_unlock:
            sample = re.search(rf" sample=({v.CLOCK})/({v.CLOCK})$", message)
            if not sample:
                continue
            start = v.elapsed(after_unlock, sample[1])
            end = v.elapsed(after_unlock, sample[2])
            if not 0 < start <= end <= v.elapsed(after_unlock, stamp) < 43_200_000:
                continue
        for identity in re.findall(rf" explorer=([1-9]\d*@{v.CLOCK})(?= |$)", message):
            seen.add((poll[1], identity))
    return seen


def check_startup_apps(boot, tail):
    """Match the two locked launches to their last reports at manual unlock."""
    before = [m.groups() for line in boot.splitlines() if (m := v.EVENT.match(line))]
    after = [m.groups() for line in tail.splitlines() if (m := v.EVENT.match(line))]
    locked_shell = explorer_processes(before, 0)
    if len(locked_shell) != 1:
        return ["missing or ambiguous locked Explorer identity"]
    sid, _ = next(iter(locked_shell))
    # Later shutdown can log off the account on the same boot.
    end = next((i for i, (_, m) in enumerate(after) if m.startswith(f"Gauge WTS=6 sid={sid} ")), len(after))
    after = after[:end]
    unlocks = [t for t, m in after if m == f"Gauge WTS=8 sid={sid} user=LabSeat state=1"]
    if len(unlocks) != 1 or any(m.startswith("Gauge WTS=5 ") for _, m in after):
        return ["expected one unlock and no new sign-in for startup programs"]
    # Require a fresh poll, not a buffered one printed after the notification.
    if (explorer_processes(after, 1) != locked_shell or
            explorer_processes(after, 1, after_unlock=unlocks[0]) != locked_shell):
        return ["could not confirm the same Explorer process at unlock"]

    # The probes exit after reporting the transition. A PID alone can be reused.
    launches = {}
    returned = set()
    for pre_input, records in ((True, before), (False, after)):
        for stamp, message in records:
            if not message.startswith(("RUN ", "STARTUP ", "FOLLOW ")):
                continue
            match = re.match(rf"(RUN|STARTUP|FOLLOW) state=([01]) pid=([1-9]\d*) "
                             rf"app=(RUN|STARTUP) sid={sid} born=([1-9]\d*)(?: |$)", message)
            if not match:
                return [f"{stamp}: invalid startup program state or identity"]
            kind, state, pid, app, born = match.groups()
            if kind != "FOLLOW":
                if not pre_input or state != "0" or kind != app or app in launches:
                    return [f"{stamp}: unexpected {kind} launch"]
                launches[app] = (pid, born)
                continue
            if launches.get(app) != (pid, born) or app in returned:
                return [f"{stamp}: unexpected {app} process at follow-up"]
            if state == "1":
                # The app can observe the unlock before the service callback.
                # A delayed pre-input report cannot count as a manual unlock.
                lead = v.elapsed(stamp, unlocks[0])
                if (pre_input or MAX_UNLOCK_LEAD_MS < lead <= 43_200_000 or
                        any(not 0 < v.elapsed(t, stamp) < 43_200_000 for t, _ in before)):
                    return [f"{stamp}: inconclusive {app} unlock timing"]
                returned.add(app)
    if len({pid for pid, _ in launches.values()}) != 2:
        return ["expected two distinct startup programs while locked"]
    return [f"missing {app} follow-up at unlock" for app in ("RUN", "STARTUP") if app not in returned]


def check(folder, step, *, record=False, replay=False, leads=None, require_locked_start=False,
          require_window=False):
    freeze = re.fullmatch(r"(pause|unlock)(\d+)", step)
    stem = "pause" + freeze[2] if freeze else "main"
    path = folder / (stem + ".log")
    if not path.is_file():
        return ["waiting for " + path.name]
    capture = data = path.read_bytes()
    checkpoint = folder / (step + ".checkpoint")
    if replay and step in CHECKPOINTS:
        try:
            data = checkpoint_prefix(checkpoint, data)
        except ValueError as exc:
            return [str(exc)]

    def review_lead(label, events, index, started, lead):
        # A buffered poll might be written after the checkpoint despite
        # starting earlier. Require both byte order and guest clock order.
        try:
            prefix = checkpoint_prefix(folder / (label + ".checkpoint"), data)
        except ValueError:
            return False
        boot = FIRMWARE.split(prefix.decode("utf-8", errors="replace"))[-1]
        prior = [m.groups() for line in boot.splitlines() if (m := v.EVENT.match(line))]
        if not prior or index < len(prior) or events[:len(prior)] != prior:
            return False
        if any(not 0 < v.elapsed(t, started) < 43_200_000 for t, _ in prior):
            return False
        if leads is not None:
            leads[label] = max(lead, leads.get(label, 0))
        return True

    text = data.decode("utf-8", errors="replace").replace("\r\n", "\n")
    if "QA FAIL" in text:
        return ["guest fixture failed"]
    if (record or replay) and not data.endswith(b"\n"):
        return ["waiting for complete serial line"]
    if freeze:
        boots = FIRMWARE.split(text)[1:]
        if len(boots) != 1:
            return ["expected one isolated pause boot"]
        errors = locked(boots[0], pause=int(freeze[2]), unlock=freeze[1] == "unlock",
                        label=stem, review_lead=review_lead)
    else:
        errors = check_main(text, step, review_lead)
    if replay and step in CHECKPOINTS and step != "rejection" and not errors:
        # Inspect the exact saved prefix, before manual input was requested.
        # The ARSO-off boot ends in a reset without an unlock or its own checkpoint.
        boots = FIRMWARE.split(text)[1:]
        tail = FIRMWARE.split(capture[len(data):].decode("utf-8", errors="replace"), maxsplit=1)[0]
        errors.extend(check_callbacks(boots[-1], tail, strict=require_locked_start))
        if require_locked_start or require_window:
            if step == "reset":
                errors.extend("off: " + error for error in locked_start(boots[-2]))
                errors.extend("off: " + error for error in check_callbacks(boots[-2], "", strict=True))
            errors.extend(locked_start(boots[-1], tail, require_window=require_window))
            errors.extend(check_startup_apps(boots[-1], tail))
    if record and step in CHECKPOINTS and not errors:
        try:
            with checkpoint.open("xb") as out:
                out.write(f"{len(data)} {hashlib.sha256(data).hexdigest()}".encode())
        except FileExistsError:
            return ["checkpoint already exists, use a fresh capture folder"]
    return errors


def crash_stop_code(folder):
    """Keep the Windows stop code tied to the saved pre-input boot."""
    data = (folder / "main.log").read_bytes()
    try:
        prefix = checkpoint_prefix(folder / "reset-recurring.checkpoint", data)
    except ValueError:
        return None
    boots = FIRMWARE.split(prefix.decode("utf-8", errors="replace"))[1:]
    return v.recorded_stop_code(*boots) if len(boots) == 2 else None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=PROFILES)
    parser.add_argument("folder", nargs="?", type=Path, help="Omit for a dry run")
    parser.add_argument("--step", help="Return the outstanding evidence for a live step as JSON")
    parser.add_argument("--record", action="store_true", help="Save a successful pre-input checkpoint")
    parser.add_argument("--require-locked-start", action="store_true",
                        help="Replay only. Check early lock readings and startup program identity at unlock")
    parser.add_argument("--require-window", action="store_true",
                        help="Crash replay only. Require strict startup checks and input window controls")
    parser.add_argument("--require-stop-code", type=lambda s: int(s, 0), metavar="CODE",
                        help="Crash replay only. Require a matching nonzero Windows stop code, e.g. 0x80")
    args = parser.parse_args()
    if args.require_stop_code is not None:
        if (args.profile != "crash" or not args.folder or args.step or args.record
                or not 1 <= args.require_stop_code <= 0xffffffff):
            parser.error("--require-stop-code needs a nonzero 32-bit code and a completed crash capture")
    if args.require_window:
        if args.profile != "crash" or not args.folder or args.step or args.record:
            parser.error("--require-window needs a completed crash capture and no live options")
        args.require_locked_start = True
    if args.require_locked_start and (not args.folder or args.step or args.record):
        parser.error("--require-locked-start needs a completed capture folder and no live options")
    steps = plan(args.profile)
    reviews = REVIEWS if args.profile == "full" else ()
    if args.step:
        if not args.folder or args.step not in steps:
            parser.error("Choose a step in this profile and supply its capture folder")
        print(json.dumps(check(args.folder, args.step, record=args.record)))
        return 0
    if args.record:
        parser.error("--record needs --step")
    if not args.folder:
        print(json.dumps(dict(steps=steps, separate_reviews=reviews), indent=2))
        return 0
    # Always replay the final evidence. A live checkpoint may have missed late events.
    final = [s for s in steps if s in CHECKPOINTS or s.startswith("unlock") or s == "ownerrecover"]
    leads = {}
    errors = [f"{s}: {error}" for s in final for error in check(
        args.folder, s, replay=True, leads=leads, require_locked_start=args.require_locked_start,
        require_window=args.require_window)]
    stop_code = None
    if args.profile == "crash" and (args.folder / "main.log").is_file():
        stop_code = crash_stop_code(args.folder)
    if args.require_stop_code is not None and stop_code != args.require_stop_code:
        errors.append(f"missing or mismatched Windows stop code (expected 0x{args.require_stop_code:08X})")
    report = dict(automated_checks="failed" if errors else "passed",
                  errors=errors, unlock_lead_ms=leads, separate_reviews=reviews)
    if args.profile == "crash":
        report["windows_stop_code"] = f"0x{stop_code:08X}" if stop_code else None
    if args.profile == "crash" and (args.folder / "main.log").is_file():
        with (args.folder / "main.log").open("rb") as capture:
            for line in capture:
                if b"QA PASS guest EventLog dependency confirmed" in line:
                    report["guest_change"] = "The test fixture added a Windows Event Log dependency."
                if b"QA PASS guest Winlogon diagnostics enabled" in line:
                    report["winlogon_trace"] = "The guest enabled Winlogon diagnostics. Review the events separately."
    if args.require_locked_start:
        report["scope"] = "Lock readings and startup programs at unlock. Continuous locking is not established."
    print(json.dumps(report, indent=2))
    return int(bool(errors))


if __name__ == "__main__":
    sys.exit(main())
