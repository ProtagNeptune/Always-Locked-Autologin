# SPDX-License-Identifier: GPL-2.0-or-later
"""Verify event order in a serial log from the isolated Windows guest."""

import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import sys

CLOCK = r"\d{2}:\d{2}:\d{2}\.\d{3}"
EVENT = re.compile(rf"^(?:\d{{4}}-\d\d-\d\dT)?({CLOCK}) (.+)$")
HYBRID = re.compile(r"Watch boot record=(\d+) type=1 previous=(\d+)")
OBSERVER = "Gauge observer enabled"
DEFERRED_OBSERVER = OBSERVER + " trace=deferred"


def millis(stamp):
    h, m, s, ms = map(int, re.split("[:.]", stamp))
    return ((h * 60 + m) * 60 + s) * 1000 + ms


def elapsed(start, end):
    # A single trial should be short. Accommodate a crossing of midnight.
    return (millis(end) - millis(start)) % 86_400_000


def sessions(text):
    """Keep full boots and Fast Startup launches separate, even in one log."""
    group = []
    firmware = False
    for line in text.splitlines():
        if "BdsDxe: starting Boot" in line and "Windows Boot Manager" in line:
            if group or firmware:
                yield group
            group = []
            firmware = True
            continue
        match = EVENT.match(line)
        if not match:
            continue
        stamp, message = match.groups()
        if message == "Gauge ready" or HYBRID.fullmatch(message):
            if group:
                yield group
            group = [(stamp, message)]
            firmware = False
        elif group:
            group.append((stamp, message))
    if group or firmware:
        yield group


def input_trace_errors(events, pid, required=False):
    """Keep live legacy logs readable. Never accept a truncated deferred batch."""
    headers = [m for _, m in events if m.startswith("Gauge input_trace=")]
    deferred_observer = any(m == DEFERRED_OBSERVER or m.startswith("Gauge desktop_events=")
                            for _, m in events)
    batch = [m for _, m in events if m.startswith((
        "Input held=", "Input WTS=", "Input locked=", "Input flushed=", "Input overflow="))]
    if (not required and not headers and not deferred_observer
            and not any(m.startswith(("Input flushed=", "Input overflow=")) for m in batch)):
        return []
    if headers != ["Gauge input_trace=deferred"] and (headers or deferred_observer):
        return ["missing or unexpected input trace header"]
    count = len(batch) - 1
    if (not 1 <= count <= 64 or batch[0] != f"Input held=1 pid={pid}"
            or batch[-1] != f"Input flushed={count} pid={pid}"
            or any(not re.fullmatch(rf"Input (?:WTS=\d+|locked=1) pid={pid}", m)
                   for m in batch[1:-1])):
        return ["incomplete or inconsistent input trace"]
    # The footer is written before the timestamped release record. Compare
    # event times, including midnight rollover, rather than serial order.
    flush = next(t for t, m in events if m == batch[-1])
    releases = [t for t, m in events if m == f"Input released=1 pid={pid}"]
    if len(releases) != 1 or elapsed(releases[0], flush) >= 43_200_000:
        return ["input trace does not confirm release before flush"]
    return []


def input_check(events, logon, errors, measures, *, paused=False, require_deferred_input=False):
    """The native trace arrives in batches. Compare its own timestamps."""
    held = [(t, m) for t, m in events if m.startswith("Input held=")]
    helper = re.fullmatch(r"Input held=1 pid=(\d+)", held[0][1]) if len(held) == 1 else None
    if not helper:
        errors.append("missing or ambiguous input helper readiness")
        return
    pid = helper.group(1)
    errors.extend(input_trace_errors(events, pid, required=require_deferred_input))
    stamps = [held[0][0]]
    for label in ("locked", "released"):
        entries = [t for t, m in events if m == f"Input {label}=1 pid={pid}"]
        if len(entries) != 1:
            errors.append(f"missing or ambiguous input helper {label}")
            return
        stamps.append(entries[0])
    start, locked, released = stamps
    begins = [(t, m) for t, m in events if m.startswith("Input release_begin=")]
    if sum(m.startswith("Input released=") for _, m in events) != 1:
        errors.append("ambiguous input release")
        return
    if begins:
        if (len(begins) != 1 or begins[0][1] != f"Input release_begin=1 pid={pid}" or
                not elapsed(start, locked) <= elapsed(start, begins[0][0]) <= elapsed(start, released)):
            errors.append("inconsistent input release interval")
            return
        measures["release_call_ms"] = elapsed(begins[0][0], released)
    submit = next((t for t, m in events if m.startswith("Trial submitted=1 ")), None)
    if not submit or any(m.startswith(("Input timeout=", "Input cancelled=", "Input provider_exited=", "Input released=0"))
                         for _, m in events):
        errors.append("input timeout, cancellation, unsuccessful release or missing submission")
        return
    # Session notifications reach different processes at different times.
    # Use the helper's own phase boundary when we have both notifications.
    # analyse() still requires a separate lock report from the guest service.
    notices = [(stamp, m) for stamp, m in events
               if m.startswith(("Input WTS=5 ", "Input WTS=7 "))]
    if notices:
        if [m for _, m in notices] != [f"Input WTS=5 pid={pid}", f"Input WTS=7 pid={pid}"]:
            errors.append("missing or reordered input helper notifications")
            return
        logon = notices[0][0]
        if not elapsed(start, logon) <= elapsed(start, notices[1][0]) <= elapsed(start, locked):
            errors.append("input lock does not follow helper notifications")
            return
    offsets = [elapsed(start, stamp) for stamp in (submit, logon, locked, released)]
    if offsets != sorted(offsets) or offsets[-1] >= 300_000:
        errors.append("inconsistent input helper timing")
        return
    pre = offsets[1]
    post = offsets[-1] - pre
    pre_stall = post_stall = 0
    if paused:
        def readings(label):
            return [int(match[1]) for _, message in events
                    if (match := re.fullmatch(rf"Input {label}=(\d+) pid={pid}", message))]

        totals = readings("stall_ms")
        later = readings("stall_post_ms")
        if len(totals) != 1 or len(later) > 1 or not 50_000 <= totals[0] <= offsets[-1]:
            errors.append("missing or inconsistent long pause during sign-in")
            return
        total = totals[0]
        if later:
            post_stall = later[0]
            pre_stall = total - post_stall
        else:
            # Earlier builds logged one total. Credit only time that could
            # not have occurred in the opposite phase.
            pre_stall = max(0, total - post)
            post_stall = max(0, total - pre)
        if (not 0 <= pre_stall <= pre or post_stall > post or
                max(pre - offsets[0], offsets[2] - pre) < 50_000):
            errors.append("inconsistent sign-in stall timing")
            return
        measures["input_stall_ms"] = total
        measures["input_post_stall_ms"] = post_stall
        measures["stall_after_logon"] = post_stall >= 50_000
    if pre - pre_stall >= 30_000 or post - post_stall >= 25_000:
        errors.append("input helper exceeded a sign-in phase limit")
    measures["input_before_submission_ms"] = offsets[0]
    measures["input_to_release_ms"] = offsets[-1]


def windows_request(events, required, errors, measures):
    """Absence at ReportResult cannot establish what caused the lock."""
    native = [(i, m) for i, (_, m) in enumerate(events) if m.startswith("Trial native_")]
    if not native and not required:
        return
    steps = [(i, match[1]) for i, (_, m) in enumerate(events)
             if (match := re.fullmatch(r"Trial submitted=1 pid=(\d+)", m))]
    if len(steps) != 1:
        errors.append("missing unique Windows lock submission")
        return
    submit, pid = steps[0]
    # Lock helpers flush their notifications later. Use the guest timestamps,
    # even if a notification appears after the password result in the file.
    for stamp, message in events:
        if message.startswith(("First WTS=", "Second WTS=")):
            if not 0 < elapsed(events[submit][0], stamp) < 43_200_000:
                errors.append("lock helper saw a session change before or at submission")
                break
    approvals = [i for i, (_, m) in enumerate(events) if m == f"Trial watch_ok=1 pid={pid}"]
    results = [i for i, (_, m) in enumerate(events) if m == f"Trial status=0 pid={pid}"]
    if len(approvals) != 2 or len(results) != 1 or not native:
        errors.append("missing Windows lock request or provider checks")
        return
    request, action = native[0]
    status = results[0]
    order = [approvals[-1], request, submit, status]
    if action == f"Trial native_skip=0 pid={pid}" and len(native) == 1:
        outcome = "skipped"
    elif action == f"Trial native_requested=1 pid={pid}" and len(native) == 2:
        finish, message = native[1]
        order.insert(3, finish)
        outcome = {f"Trial native_result_absent=1 pid={pid}": "absent",
                   f"Trial native_absent=1 pid={pid}": "unattributed_absence",
                   f"Trial native_cleanup=0 pid={pid}": "removed"}.get(message)
    else:
        outcome = None
    stamps = [elapsed(events[order[0]][0], events[i][0]) for i in order]
    if not outcome or order != sorted(order) or stamps != sorted(stamps) or stamps[-1] >= 3_600_000:
        errors.append("inconsistent Windows lock request or cleanup")
        return
    measures["windows_request"] = outcome
    if required and outcome != "absent":
        errors.append("expected a Windows lock request absent at the password result")


def check_release(events, sid, lock, errors, measures, *, manual_unlock, require_app):
    releases = [stamp for stamp, m in events if m.startswith("Input released=1 ")]
    if len(releases) != 1:
        return
    release = releases[0]

    def relative(stamp):
        return (elapsed(release, stamp) + 43_200_000) % 86_400_000 - 43_200_000

    measures["release_to_observer_lock_ms"] = relative(lock)
    # Polling can see a manual unlock before its notification. Only shorten
    # the window when a later unlock event and every required launch exist.
    cutoff = None
    if manual_unlock:
        launches = [relative(lock)]
        for label in ("RUN", "STARTUP"):
            observed = [relative(t) for t, m in events
                        if re.match(rf"{label} state=0 .* sid={sid}(?: |$)", m)]
            if not observed:
                break
            launches.extend(observed)
        else:
            # The window probe reports a PID only. analyse() has already
            # matched it to a locked process in the target session.
            if not require_app:
                cutoff = max(launches)
            elif "window_after_lock_ms" in measures:
                cutoff = max(*launches, relative(lock) + measures["window_after_lock_ms"])
    for stamp, line in events:
        if not re.match(rf"Gauge (?:n=1|WTS=5) sid={sid} user=LabSeat state=1\b", line):
            continue
        query = re.search(rf" sample=({CLOCK})/({CLOCK})$", line)
        if query:
            start, end = map(relative, query.groups())
            if not start <= end <= relative(stamp):
                errors.append("inconsistent observer query times")
            elif cutoff is not None and start > cutoff:
                continue
            elif start > 0:
                errors.append("observer sampled an unlocked session after input release")
            elif end >= -measures.get("release_call_ms", 0):
                errors.append("unlocked sample overlaps input release, timing inconclusive")
        elif relative(stamp) >= -measures.get("release_call_ms", 0):
            errors.append("unlocked report after input release without query timing, inconclusive")


def analyse(events, require_app=False, require_hybrid=False, require_vault=False, *, reset=False,
            owner=False, paused=False, require_windows_lock=False, require_deferred_input=False):
    errors = []

    def result():
        return {"pass": not errors, "errors": errors, **measures}

    measures = {}
    windows_request(events, require_windows_lock, errors, measures)
    failures = ("Trial watch_unconfirmed=", "Trial watch_revoked=", "Trial input_unconfirmed=",
                "Trial helper_stopped=", "Trial helper_wait_error=", "Trial lock_helper_unavailable=",
                "Trial console_unconfirmed=", "Trial request_unconfirmed=", "Trial handoff_unconfirmed=",
                "Trial approval_expired=", "Trial cancelled=1 ", "Trial abandoned=1 ")
    if any(m.startswith(failures) for _, m in events):
        errors.append("provider cancelled or failed a pre-sign-in check")
    starts = [(i, t, m) for i, (t, m) in enumerate(events)
              if m.startswith("Gauge WTS=5 ")]
    if not starts:
        errors.append("missing logon")
        return result()
    index, logon, detail = starts[0]
    user = re.fullmatch(rf"Gauge WTS=5 sid=(\d+) user=LabSeat state=([01])(?: sample={CLOCK}/{CLOCK})?", detail)
    if not user:
        errors.append("unexpected first user")
        return result()
    sid = user.group(1)
    if any(m.startswith((OBSERVER, "Trial watch_locked_sid=")) for _, m in events):
        # The provider records each validated service reply before watch_ok.
        # Require both to refer to the session Windows actually signed in.
        checks = [m for _, m in events if m.startswith(("Trial watch_locked_sid=", "Trial watch_ok=",
                                                        "Trial vault_ready=", "Trial submitted="))]
        submit = re.fullmatch(r"Trial submitted=1 pid=(\d+)", checks[-1]) if checks else None
        expected = [f"watch_locked_sid={sid}", "watch_ok=1", "vault_ready=1",
                    f"watch_locked_sid={sid}", "watch_ok=1", "submitted=1"]
        if not submit or checks != [f"Trial {item} pid={submit[1]}" for item in expected]:
            errors.append("missing or inconsistent locked console approvals")
    hybrid = HYBRID.fullmatch(events[0][1])
    if hybrid:
        record, previous = map(int, hybrid.groups())
        marker = f"Watch hybrid record={record} type=1 sid={sid}"
        if not 0 < previous < record or sum(m == marker for _, m in events[:index]) != 1:
            errors.append("missing or mismatched Fast Startup record")
        else:
            measures["hybrid_record"] = record
        # Match the reply to the provider that submitted this sign-in.
        # Ignore later queries at the manual lock or sign-out screen.
        provider = next((m.split("pid=")[-1] for _, m in events
                         if m.startswith("Trial submitted=1 pid=")), None)
        wait = next((re.fullmatch(r"Trial hybrid_wait_ms=(\d+) pid=(\d+)", m)
                     for _, m in events if m.startswith("Trial hybrid_wait_ms=")), None)
        if not wait or wait.group(2) != provider:
            errors.append("missing matching Fast Startup provider request")
        else:
            measures["hybrid_wait_ms"] = int(wait.group(1))
    elif require_hybrid or any(m.startswith("Watch hybrid ") for _, m in events):
        errors.append("missing Fast Startup boot event")
    if sum("Trial submitted=" in line for _, line in events) != 1:
        errors.append("expected one automatic credential submission")
    if not any(line.startswith("Trial status=0 ") for _, line in events):
        errors.append("missing successful authentication")
    if not owner and sum("Entry route=automatic " in line for _, line in events) != 1:
        errors.append("expected one automatic route")

    # Retain evidence up to the first unlock or logoff. An app launched
    # after a human signed in cannot satisfy the background startup check.
    end = next((i for i, (_, line) in enumerate(events) if i > index and
                line.startswith((f"Gauge WTS=8 sid={sid} ", f"Gauge WTS=6 sid={sid} ",
                                 f"Watch WTS=8 sid={sid} ", f"Watch WTS=6 sid={sid} "))), len(events))
    window = events[index:end]
    if reset:
        if end != len(events) or len(starts) != 1 or hybrid:
            errors.append("unexpected unlock, logoff, second sign-in or resume during reset test")
        if any(" taskmgr=" in line or (" explorer=" in line and " state=1 " in line)
               for _, line in events if line.startswith(f"Gauge n=1 sid={sid} ")):
            errors.append("observed Task Manager or an unlocked shell during reset test")
    input_check(events[:end], logon, errors, measures, paused=paused,
                require_deferred_input=require_deferred_input)
    if require_windows_lock and "release_call_ms" not in measures:
        errors.append("missing input release interval")
    if require_vault:
        # Native trace messages can arrive after the session notification.
        markers = [m for _, m in events[:end] if m.startswith("Trial vault_ready=")]
        submission = next((m for _, m in events[:end] if m.startswith("Trial submitted=1 pid=")), "")
        if not submission or markers != [submission.replace("submitted", "vault_ready")]:
            errors.append("missing matching protected credential load")
        probes = [m for _, m in window if m.startswith("VAULT ")]
        if probes != [f"VAULT sid={sid} read=denied write=denied sample=denied"]:
            errors.append("missing or unsuccessful standard user storage checks")

    def first(pattern):
        return next((t for t, m in window if re.search(pattern, m)), None)

    lock = first(rf"^Gauge WTS=7 sid={sid} user=LabSeat state=0$")
    # Concurrent callbacks can write the same millisecond in either order.
    # Keep the launch window unchanged. Never borrow an earlier lock.
    if (not lock and index > 0 and user[2] == "0"
            and events[index - 1] == (logon, f"Gauge WTS=7 sid={sid} user=LabSeat state=0")):
        lock = logon
    if not lock:
        # Report an out-of-order callback separately. It cannot establish
        # that the sign-in was protected, even if the timestamps are close.
        earlier = [t for t, m in events[:index] if m == f"Gauge WTS=7 sid={sid} user=LabSeat state=0"]
        if earlier:
            errors.append(f"log lists lock ({earlier[-1]}) before sign-in ({logon})")
        else:
            errors.append("missing lock notification before unlock or logoff")
        return result()
    manual_unlock = not reset and end < len(events) and " WTS=8 " in events[end][1]
    measures["lock_ms"] = elapsed(logon, lock)
    allowance = measures.get("input_post_stall_ms", 0)
    if measures["lock_ms"] >= 30_000 + allowance:
        errors.append("late lock or inconsistent clock")
    # The Windows components never write to a physical serial port. Observe
    # the shell and both startup probes from the independent guest tools.
    expected = [] if owner else [
        ("automatic session", rf"^Entry route=automatic sid={sid} "),
        ("lock confirmation", rf"^Watch lock-confirmed sid={sid} state=0"),
        ("script release before shell", r"^Entry released state=0 shell=False"),
    ]
    if not reset:
        for label in ("RUN", "STARTUP"):
            launches = [(i, m) for i, (_, m) in enumerate(events[:end]) if m.startswith(label + " state=")]
            if (len(launches) != 1 or launches[0][0] < index or
                    not re.match(rf"{label} state=0 pid=\d+ app={label} sid={sid}\b", launches[0][1])):
                errors.append(f"expected exactly one locked {label} launch in the console session")
    for title, pattern in expected:
        if not first(pattern):
            errors.append(f"missing {title}")
    for title, process in [("explorer", "explorer"), ("app", r"t3 code \(beta\)")]:
        seen = next((re.search(rf" {process}=\d+@({CLOCK})", line) for _, line in window
                     if line.startswith(f"Gauge n=1 sid={sid} user=LabSeat ") and
                     re.search(rf" {process}=\d+@({CLOCK})", line)), None)
        if seen:
            ms = elapsed(lock, seen.group(1))
            measures[title + "_after_lock_ms"] = ms
            if ms > 3_600_000:
                errors.append(f"{title} started before lock or clock inconsistent")
        elif title == "explorer" or require_app:
            errors.append(f"missing {title} process")
    if require_app:
        locked_pids = set()
        shells = set()
        for _, line in window:
            if line.startswith(f"Gauge n=1 sid={sid} user=LabSeat state=0 "):
                locked_pids.update(re.findall(r"t3 code \(beta\)=(\d+)@", line))
                shells.update(re.findall(r" explorer=(\d+)@", line))
        if not locked_pids:
            errors.append("missing locked app process")
        # The personal Startup fixture observes process creation as well as
        # sampling processes. Electron children are not separate app launches.
        if any(m.startswith(("App launch monitor ", "App start ")) for _, m in events):
            if not any(m == "App launch monitor ready" for _, m in events[:index]):
                errors.append("app launch monitor was not ready before sign-in")
            launches = []
            for _, line in window:
                match = re.fullmatch(rf"App start pid=(\d+) parent=(\d+) sid={sid} state=(\d+)", line)
                if match and match.group(2) in shells:
                    launches.append(match)
            measures["explorer_app_launches"] = len(launches)
            if len(launches) != 1 or launches[0].group(3) != "0":
                errors.append("expected one Explorer launch while locked")
            else:
                locked_pids.intersection_update({launches[0].group(1)})
        for stamp, line in window:
            match = re.match(r"T3-WINDOW state=0 pid=(\d+) ", line)
            if match and match.group(1) in locked_pids:
                delay = elapsed(lock, stamp)
                if delay < measures.get("app_after_lock_ms", 0) or delay > 3_600_000:
                    errors.append("inconsistent app window timestamp")
                measures["window_after_lock_ms"] = delay
                break
        else:
            errors.append("missing locked app window for a matching process")
    check_release(events[:end], sid, lock, errors, measures, manual_unlock=manual_unlock,
                  require_app=require_app)
    return result()


def analyse_log(text, require_app=False, require_hybrid=False, require_vault=False, *, reset=False, require_windows_lock=False):
    reports = []
    deferred_seen = False
    for events in sessions(text):
        hybrid = bool(events and HYBRID.fullmatch(events[0][1]))
        has_deferred = any(m in (DEFERRED_OBSERVER, "Gauge input_trace=deferred") or
                           m.startswith("Gauge desktop_events=") for _, m in events)
        if not hybrid:
            deferred_seen = has_deferred
        elif has_deferred:
            deferred_seen = True
        reports.append(analyse(events, require_app, require_hybrid, require_vault, reset=reset,
                               require_windows_lock=require_windows_lock,
                               require_deferred_input=hybrid and deferred_seen))
    if reset:
        count = sum("BdsDxe: starting Boot" in line and "Windows Boot Manager" in line
                    for line in text.splitlines())
        if count != len(reports):
            return [{"pass": False, "errors": ["expected one firmware start per reset boot"]}]
    # Hybrid resume can keep the service alive. Never silently omit a launch.
    return reports or [{"pass": False, "errors": ["no boot or Fast Startup marker in log"]}]


def provider_attempt(first, *, owner, recurring=False, paused=False, require_windows_lock=False,
                     require_deferred_input=False):
    """Verify one provider attempt, including both watchdog approvals."""
    result = analyse(first, owner=owner, paused=paused, require_windows_lock=require_windows_lock,
                     require_deferred_input=require_deferred_input)
    errors = result["errors"]
    if sum(m.startswith("Gauge WTS=5 ") for _, m in first) != 1:
        errors.append("expected exactly one sign-in on the provider boot")
    steps = ["spent", "watch_ok", "vault_ready", "watch_ok", "forgotten", "submitted", "status"]
    pattern = re.compile(r"Trial (" + "|".join(steps) + r")=(\d+) pid=(\d+)")
    if recurring:
        steps = ["watch_ok", "vault_ready", "watch_ok", "submitted", "status"]
    trace = [(t, match.groups()) for t, m in first if (match := pattern.fullmatch(m))]
    observed = [key for _, (key, _, _) in trace]
    if not recurring and not require_windows_lock:
        # Older trial captures removed the password after preparing the response.
        legacy = steps[:4] + ["submitted", "forgotten", "status"]
        if observed == legacy:
            steps = legacy
    if (observed != steps or
            len({pid for _, (_, _, pid) in trace}) != 1 or
            any(value != ("0" if key == "status" else "1") for _, (key, value, _) in trace)):
        errors.append("missing, reordered or mismatched provider events")
    else:
        times = [elapsed(trace[0][0], stamp) for stamp, _ in trace]
        if not recurring:
            result["spent_before_submission_ms"] = times[steps.index("submitted")]
        if times != sorted(times) or times[steps.index("submitted")] >= 30_000:
            errors.append("inconsistent provider event times")
        vault = steps.index("vault_ready")
        for stamp, message in first:
            if message.startswith("Input held=1 ") and not times[vault] <= elapsed(trace[0][0], stamp) <= times[vault+1]:
                errors.append("input block outside the two service checks")
    result["pass"] = not errors
    return result


def analyse_trial(text, *, owner=False, require_windows_lock=False):
    """Two boots on one disk, followed by the recovery account's spent check."""
    text = re.sub(r"(?m)^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d) QA ", r"\1.000 QA ", text)
    groups = list(sessions(text))
    if len(groups) != 2 or text.count('BdsDxe: starting Boot') != 2:
        return {"pass": False, "errors": ["expected trial boot and follow-up boot"]}
    first, second = groups
    result = provider_attempt(first, owner=owner, require_windows_lock=require_windows_lock)
    errors = result["errors"]
    if any(m.startswith(("Input held=", "Trial submitted=", "Trial offer=1", "Trial vault_ready=",
                         "Trial native_", "Trial spent=", "Trial once=")) for _, m in second):
        errors.append("second boot attempted automatic sign-in or blocked input")
    logons = [m for _, m in second if m.startswith("Gauge WTS=5 ")]
    user = "LabSeat" if owner else "other"
    recovery = re.fullmatch(rf"Gauge WTS=5 sid=(\d+) user={user} state=[01](?: sample={CLOCK}/{CLOCK})?", logons[0]) if len(logons) == 1 else None
    if not recovery or (not owner and not any(m == f"Watch manual sid={recovery.group(1)}" for _, m in second)):
        errors.append("expected one manual recovery session on the second boot")
    checks = (("QA opened Trial ended", "QA PASS ownerremove") if owner else
              ("Trial offer=0 ", "QA PASS trial spent,", "QA PASS spent"))
    for token in checks:
        if not any(m.startswith(token) for _, m in second):
            errors.append("missing follow-up evidence: " + token)
    result["pass"] = not errors
    return result


def analyse_fallback(text, *, require_windows_lock=False):
    """Check that the Windows trial can still run after an unprepared boot."""
    boots = re.split(r"BdsDxe: starting Boot[^\n]*Windows Boot Manager[^\n]*", text)
    if len(boots) < 3 or "QA ARSO baseline=" in "".join(boots[:-2]):
        return {"pass": False, "errors": ["expected setup immediately before the fallback boot"]}
    setup, restart = boots[-2:]
    groups = list(sessions(restart))
    if len(groups) != 1:
        return {"pass": False, "errors": ["expected one fallback boot"]}
    result = provider_attempt(groups[0], owner=True, require_windows_lock=require_windows_lock)
    errors = result["errors"]
    before = re.findall(r"QA ARSO baseline=(\d+) policy=\[([01]?)\]", setup)
    after = re.findall(r"Gauge LSA320 (?:record=(\d+) |absent)", restart)
    case = re.findall(r"QA PASS owner(reset ready|plain|policy)\b", setup)
    if len(case) != 1 or len(before) != 1 or "QA FAIL" in text:
        errors.append("incomplete fallback setup")
    else:
        record, policy = before[0]
        if after != [record if record != "0" else ""] or "QA PASS Windows prepared" in restart:
            errors.append("unexpected or unknown Windows preparation")
        if (case[0] == "policy") != (policy == "1"):
            errors.append("unexpected ARSO policy")
        if case[0] == "reset ready" and not fresh_reset(setup, restart):
            errors.append("missing baseline or fresh unexpected shutdown record")
    result["pass"] = not errors
    return result


def analyse_arso(text):
    """Compare setup and the next boot. A clock screen alone proves nothing."""
    errors = []
    boots = re.split(r"BdsDxe: starting Boot[^\n]*Windows Boot Manager[^\n]*", text)
    if len(boots) not in (3, 4):
        return {"pass": False, "errors": ["expected setup and one planned restart"]}
    _, setup, restart = boots[:3]
    before = re.findall(r"QA ARSO baseline=(\d+) policy=\[(?:0)?\]", setup)
    after = re.findall(r"Gauge LSA320 record=(\d+) ", restart)
    if len(before) != 1 or len(after) != 1 or int(after[0]) <= int(before[0]):
        errors.append("missing fresh Windows restart sign-in preparation")
    if ("QA FAIL" in text or not re.search(r"QA PASS owner(plan|menu) ready", setup) or
            "QA PASS account ARSO on, machine policy unchanged" not in setup):
        errors.append("incomplete planned restart setup")
    if "QA PASS ownermenu ready" in setup and "QA ARSO initial opt-out=[1]" not in setup:
        errors.append("missing initial opt-out")
    if "QA PASS ownerplan ready" in setup and "QA ARSO initial opt-out=[0]" not in setup:
        errors.append("missing initial opt-in")
    check_native_boot(restart, errors)
    for token in ("QA PASS Windows prepared sign-in and the service skipped the app password",
                  "QA PASS account ARSO off after removal",
                  "QA PASS spent trial disarmed and password absent", "QA PASS ownerremove"):
        if token not in restart:
            errors.append("missing recovery evidence: " + token)
    if len(boots) == 4:
        removed = boots[3]
        if (re.findall(r"Gauge LSA320 record=(\d+) ", removed) != after or
                not re.search(r"Gauge n=0 sid=\d+ user=empty ", removed) or
                re.search(r"Gauge WTS=(?:5|8) |Gauge n=\d+ sid=\d+ user=(?!empty )|"
                          r" (?:RUN|STARTUP) state=|Trial native_|Trial submitted=|Input held=", removed)):
            errors.append("expected manual sign-in after removal")
    return {"pass": not errors, "errors": errors}


def check_native_boot(restart, errors):
    if re.search(r"Trial (?:native_|offer=1|once=|submitted=|vault_ready=|armed_sid=)|Input held=| helper=\d+", restart):
        errors.append("the app tried to handle the Windows restart")
    if "Gauge ready" not in restart or not re.search(r"Boot event=27 record=\d+", restart):
        errors.append("missing guest boot observations")
    target = re.search(r"Gauge n=1 sid=(\d+) user=LabSeat state=0 .*?explorer=\d+@", restart)
    if not target:
        errors.append("missing locked Explorer on Windows restart")
        return
    window = re.split(rf"Gauge WTS=(?:6|8) sid={target[1]}\b", restart, maxsplit=1)[0]
    # Polling can observe the later manual unlock before WTS delivers its
    # notification. Check the samples through the last required launch.
    launches = list(re.finditer(r" (?:RUN|STARTUP) state=", window))
    startup = window[:launches[-1].end()] if launches else ""
    sessions_seen = set(re.findall(r"Gauge n=1 sid=(\d+) user=LabSeat state=0 .*?explorer=\d+@", startup))
    if len(sessions_seen) != 1:
        errors.append("expected one locked console with Explorer")
    else:
        sid = sessions_seen.pop()
        if len(re.findall(r"Gauge WTS=5 ", restart)) > 1:
            errors.append("multiple sign-ins")
        if re.search(r"Gauge n=1 sid=\d+ user=\S+ state=1 .*?explorer=", startup):
            errors.append("observed unlocked Explorer during startup")
        for app in ("RUN", "STARTUP"):
            probes = re.findall(rf" {app} state=(-?\d+) pid=\d+ app={app} sid=(\d+) ", window)
            if probes != [("0", sid)]:
                errors.append(f"expected exactly one locked {app} launch in the console session")


def boot_event_time(boot, code, *, allow_absent=False):
    """Require one complete report. A failed query is never an empty history."""
    entries = re.findall(rf"Boot event={code}\b([^\r\n]*)", boot)
    if len(entries) != 1:
        return None
    entry = entries[0]
    if allow_absent and entry == " absent":
        return datetime.min
    suffix = " type=0" if code == 27 else ""
    if code == 41:
        suffix = r"(?: stopcode=(unknown|0|[1-9][0-9]{0,9}))?"
    stamp = r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}"
    match = re.fullmatch(rf" record=[1-9]\d* when=({stamp}){suffix}", entry)
    if not match:
        return None
    if code == 41 and match[2] not in (None, "unknown") and int(match[2]) > 0xffffffff:
        return None
    try:
        return datetime.fromisoformat(match[1])
    except ValueError:
        return None


def reset_history(boot):
    return boot_event_time(boot, 41, allow_absent=True)


def recorded_stop_code(previous, current):
    """Return only a nonzero Windows stop code from this unexpected restart."""
    if not fresh_reset(previous, current):
        return None
    match = re.search(r"Boot event=41 record=\d+ when=\S+ stopcode=([1-9][0-9]*)", current)
    return int(match[1]) if match else None


def fresh_reset(previous, current):
    # A reset can roll the System log back and reuse every record number.
    # A clean boot can still report both events from a previous crash.
    before = reset_history(previous)
    start = boot_event_time(current, 27)
    power = boot_event_time(current, 41)
    shutdown = boot_event_time(current, 6008)
    if None in (before, start, power, shutdown):
        return False
    # Quick and Crash only record the previous power event during setup.
    if "Boot event=27 " in previous:
        prior_start = boot_event_time(previous, 27)
        if prior_start is None or start <= prior_start:
            return False
    return before < start <= power and start <= shutdown


def analyse_every_boot(text, *, require_windows_lock=False, password_change=False):
    """One installation, Windows first, then fallback boots with the account opted out."""
    boots = re.split(r"BdsDxe: starting Boot[^\n]*Windows Boot Manager[^\n]*", text)
    if len(boots) not in (6, 7):
        return {"pass": False, "errors": ["expected setup, ARSO, opt-out, reset and power-on"]}
    _, setup, native, off, reset, power = boots[:6]
    hybrid = boots[6] if len(boots) == 7 else None
    errors = []
    if password_change and hybrid is None:
        errors.append("expected Fast Startup before password change")
    before = re.findall(r"QA ARSO baseline=(\d+) policy=\[(?:0)?\]", setup)
    after = re.findall(r"Gauge LSA320 record=(\d+) ", native)
    if len(before) != 1 or len(after) != 1 or int(after[0]) <= int(before[0]):
        errors.append("missing fresh Windows restart preparation")
    if ("QA FAIL" in text or "QA PASS owneralways ready" not in setup or
            "QA PASS account ARSO on, machine policy unchanged" not in setup):
        errors.append("incomplete recurring setup")
    check_native_boot(native, errors)
    last_time = ""
    timings = {}
    for label, boot, case in (("native", native, "owneroff"), ("off", off, None),
                              ("reset", reset, "ownerpower"),
                              ("power", power, "ownerhybrid" if hybrid is not None else "ownerend")):
        records = re.findall(r"Boot event=27 record=(\d+) when=(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d) type=0", boot)
        if len(records) != 1 or records[0][1] <= last_time:
            errors.append(f"{label}: missing or repeated boot record")
            continue
        record, last_time = records[0]
        if case:
            decision = 320 if label == "native" else 0
            if (f"QA every decision={decision} boot={record} opt-out=1 armed" not in boot or
                    f"QA PASS {case}" not in boot):
                errors.append(f"{label}: expected recurring state and account opt-out")
        if label == "native":
            continue
        if re.findall(r"Gauge LSA320 record=(\d+) ", boot) != after:
            errors.append(f"{label}: changed or missing Windows preparation history")
        groups = list(sessions(boot))
        if len(groups) != 1:
            errors.append(f"{label}: expected one provider boot")
            continue
        result = provider_attempt(groups[0], owner=True, recurring=True, require_windows_lock=require_windows_lock)
        errors.extend(f"{label}: {error}" for error in result["errors"])
        if result["pass"]:
            timings[label] = result["lock_ms"]
    if not fresh_reset(off, reset):
        errors.append("missing unexpected shutdown evidence")
    if hybrid is not None:
        # A resumed observer has no second "Gauge ready" message. The guest
        # fixture compares both the record and UTC time with Kernel-Boot.
        deferred_seen = any(
            tag in "\n".join(boots[:-1])
            for tag in (DEFERRED_OBSERVER, "Gauge input_trace=deferred", "Gauge desktop_events="))
        markers = re.findall(r"QA verified boot=(\d+) type=1\b", hybrid)
        final_case = "ownerchange" if password_change else "ownerend"
        if (len(markers) != 1 or f"QA every decision=0 boot={markers[0]} opt-out=1 armed" not in hybrid or
                f"QA PASS {final_case}" not in hybrid):
            errors.append("missing verified Fast Startup or account opt-out")
        events = [m.groups() for line in hybrid.splitlines() if (m := EVENT.match(line))]
        result = provider_attempt(events, owner=True, recurring=True,
                                  require_windows_lock=require_windows_lock,
                                  require_deferred_input=deferred_seen)
        errors.extend(f"hybrid: {error}" for error in result["errors"])
        if result["pass"]:
            timings["hybrid"] = result["lock_ms"]
        waits = re.findall(r"Trial hybrid_wait_ms=\d+ pid=(\d+)", hybrid)
        if not waits or waits[0:1] != re.findall(r"Trial submitted=1 pid=(\d+)", hybrid):
            errors.append("missing Fast Startup request by the submitting provider")
    if password_change:
        if "QA PASS changed guest password outside the app" not in boots[-1]:
            errors.append("missing password change")
    elif "QA PASS every removed and account ARSO off" not in boots[-1]:
        errors.append("missing uninstall evidence")
    return {"pass": not errors, "errors": errors, "fallback_lock_ms": timings}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", nargs="+", type=Path)
    parser.add_argument("--require-windows-lock", action="store_true",
                        help="Require a fallback lock request absent when Windows reports the password result")
    parser.add_argument("--require-app", action="store_true")
    trials = parser.add_mutually_exclusive_group()
    trials.add_argument("--trial", action="store_true",
                        help="Check a two-boot trial and manual recovery log")
    trials.add_argument("--owner-trial", action="store_true",
                        help="Check a two-boot Windows trial and removal by the same administrator")
    trials.add_argument("--arso", action="store_true",
                        help="Check a planned Windows restart from setup through removal")
    trials.add_argument("--fallback", action="store_true",
                        help="Check an unprepared Windows boot from setup through startup")
    trials.add_argument("--every-boot", action="store_true",
                        help="Check Windows restart, opt-out, reset and power-on on one installation")
    trials.add_argument("--paused-boot", action="store_true",
                        help="Check one recurring boot with a stall of at least 50 seconds during sign-in")
    parser.add_argument("--require-vault", action="store_true",
                        help="Require a protected sign-in and three standard user denials")
    parser.add_argument("--require-hybrid", action="store_true",
                        help="Require a new Fast Startup record for every boot in these logs")
    parser.add_argument("--boots", type=int, help="Expected number of boots including Fast Startup")
    parser.add_argument("--reset", action="store_true",
                        help="Check cold reset boots through locked Explorer startup, before app probes")
    args = parser.parse_args()
    if args.arso and args.require_windows_lock:
        parser.error("--require-windows-lock applies to app fallback boots, not --arso")
    strict = args.require_windows_lock
    if args.trial or args.owner_trial or args.arso or args.fallback or args.every_boot or args.paused_boot:
        if args.require_hybrid or args.require_app or args.require_vault or args.reset or args.boots is not None:
            parser.error("Trial verification takes boot logs without other options")
        reports = []
        for path in args.logs:
            text = path.read_text(encoding="utf-8", errors="replace")
            if args.paused_boot:
                groups = list(sessions(text))
                if len(groups) != 1:
                    parser.error("--paused-boot requires one isolated boot per log")
                reports.append(provider_attempt(groups[0], owner=True, recurring=True, paused=True,
                                                require_windows_lock=strict))
            elif args.every_boot:
                reports.append(analyse_every_boot(text, require_windows_lock=strict))
            elif args.fallback:
                reports.append(analyse_fallback(text, require_windows_lock=strict))
            elif args.arso:
                reports.append(analyse_arso(text))
            else:
                reports.append(analyse_trial(text, owner=args.owner_trial, require_windows_lock=strict))
        print(json.dumps(reports, indent=2))
        return sys.exit(int(not all(r["pass"] for r in reports)))
    if args.reset and (args.require_hybrid or args.require_app or args.require_vault):
        parser.error("--reset checks only through Explorer startup. Use separate logs for full checks.")
    reports = [item for path in args.logs
               for item in analyse_log(path.read_text(encoding="utf-8", errors="replace"),
                                       args.require_app, args.require_hybrid, args.require_vault, reset=args.reset,
                                       require_windows_lock=strict)]
    print(json.dumps(reports, indent=2))
    if not reports or (args.boots is not None and len(reports) != args.boots):
        raise SystemExit("Unexpected boot count")
    if any(not report["pass"] for report in reports):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
