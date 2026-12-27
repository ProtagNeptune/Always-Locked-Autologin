"""Verify event order in a serial log from the isolated Windows guest."""

import argparse
import json
from pathlib import Path
import re

CLOCK = r"\d{2}:\d{2}:\d{2}\.\d{3}"
EVENT = re.compile(rf"^(?:\d{{4}}-\d\d-\d\dT)?({CLOCK}) (.+)$")
HYBRID = re.compile(r"Watch boot record=(\d+) type=1 previous=(\d+)")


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


def input_check(events, logon, errors, measures):
    """The native trace arrives in batches. Compare its own timestamps."""
    held = [(t, m) for t, m in events if m.startswith("Input held=")]
    helper = re.fullmatch(r"Input held=1 pid=(\d+)", held[0][1]) if len(held) == 1 else None
    if not helper:
        errors.append("missing or ambiguous input helper readiness")
        return
    pid = helper.group(1)
    stamps = [held[0][0]]
    for label in ("locked", "released"):
        entries = [t for t, m in events if m == f"Input {label}=1 pid={pid}"]
        if len(entries) != 1:
            errors.append(f"missing or ambiguous input helper {label}")
            return
        stamps.append(entries[0])
    start, locked, released = stamps
    submit = next((t for t, m in events if m.startswith("Trial submitted=1 ")), None)
    if not submit or any(m.startswith(("Input timeout=", "Input cancelled=", "Input released=0"))
                         for _, m in events):
        errors.append("input timeout, cancellation, unsuccessful release or missing submission")
        return
    offsets = [elapsed(start, stamp) for stamp in (submit, logon, locked, released)]
    if offsets != sorted(offsets) or offsets[-1] >= 30_000:
        errors.append("inconsistent input helper timing")
        return
    measures["input_before_submission_ms"] = offsets[0]
    measures["input_to_release_ms"] = offsets[-1]


def analyse(events, require_app=False, require_hybrid=False, require_vault=False, *, reset=False):
    errors = []

    def result():
        return {"pass": not errors, "errors": errors, **measures}

    measures = {}
    starts = [(i, t, m) for i, (t, m) in enumerate(events)
              if m.startswith("Gauge WTS=5 ")]
    if not starts:
        errors.append("missing logon")
        return result()
    index, logon, detail = starts[0]
    user = re.fullmatch(r"Gauge WTS=5 sid=(\d+) user=LabSeat state=[01]", detail)
    if not user:
        errors.append("unexpected first user")
        return result()
    sid = user.group(1)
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
    if sum("Entry route=automatic " in line for _, line in events) != 1:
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
    input_check(events[:end], logon, errors, measures)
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
    if not lock:
        errors.append("missing lock notification before unlock or logoff")
        return result()
    measures["lock_ms"] = elapsed(logon, lock)
    if measures["lock_ms"] >= 30_000:
        errors.append("late lock or inconsistent clock")
    expected = [
        ("automatic session", rf"^Entry route=automatic sid={sid} "),
        ("lock confirmation", rf"^Watch lock-confirmed sid={sid} state=0"),
        ("script release before shell", r"^Entry released state=0 shell=False"),
    ]
    if not reset:
        expected.extend([("Run probe", rf"^RUN state=0 .* sid={sid} "),
                         ("Startup probe", rf"^STARTUP state=0 .* sid={sid} ")])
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
        for _, line in window:
            if line.startswith(f"Gauge n=1 sid={sid} user=LabSeat state=0 "):
                locked_pids.update(re.findall(r"t3 code \(beta\)=(\d+)@", line))
        if not locked_pids:
            errors.append("missing locked app process")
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
    return result()


def analyse_log(text, require_app=False, require_hybrid=False, require_vault=False, *, reset=False):
    reports = [analyse(events, require_app, require_hybrid, require_vault, reset=reset)
               for events in sessions(text)]
    if reset:
        count = sum("BdsDxe: starting Boot" in line and "Windows Boot Manager" in line
                    for line in text.splitlines())
        if count != len(reports):
            return [{"pass": False, "errors": ["expected one firmware start per reset boot"]}]
    # Hybrid resume can keep the service alive. Never silently omit a launch.
    return reports or [{"pass": False, "errors": ["no boot or Fast Startup marker in log"]}]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", nargs="+", type=Path)
    parser.add_argument("--require-app", action="store_true")
    parser.add_argument("--require-vault", action="store_true",
                        help="Require a protected sign-in and three standard user denials")
    parser.add_argument("--require-hybrid", action="store_true",
                        help="Require a new Fast Startup record for every boot in these logs")
    parser.add_argument("--boots", type=int, help="Expected number of boots including Fast Startup")
    parser.add_argument("--reset", action="store_true",
                        help="Check cold reset boots through locked Explorer startup, before app probes")
    args = parser.parse_args()
    if args.reset and (args.require_hybrid or args.require_app or args.require_vault):
        parser.error("--reset checks only through Explorer startup. Use separate logs for full checks.")
    reports = [item for path in args.logs
               for item in analyse_log(path.read_text(encoding="utf-8", errors="replace"),
                                       args.require_app, args.require_hybrid, args.require_vault, reset=args.reset)]
    print(json.dumps(reports, indent=2))
    if not reports or (args.boots is not None and len(reports) != args.boots):
        raise SystemExit("Unexpected boot count")
    if any(not report["pass"] for report in reports):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
