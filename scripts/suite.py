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
PROFILES = ("quick", "standard", "full")
# These need separate observations. Never award a pass from normal boot traces.
REVIEWS = ("timeout310", "provider-exit", "both-helpers", "safe-mode",
           "major-change", "between-logon-and-lock")
# The next controller action asks for an unlock or a manual sign-in.
CHECKPOINTS = {"reset-trial", "native", "reset", "cold", "hybrid", "rejection",
               "pause95", "pause125", "pause240"}
# A manual unlock can take effect before Windows delivers the notification.
# Only consider this tolerance after an independently verified checkpoint.
MAX_UNLOCK_LEAD_MS = 1000


def plan(profile):
    """Fixed actions only. The controller never executes text from the guest."""
    if profile == "quick":
        return ["ownerreset", "reset-trial", "unlock-trial"]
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


def check_main(text, step, review_lead=None):
    """Recheck the prefix, including completed boots, on every transition."""
    starts = list(FIRMWARE.finditer(text))
    boots = FIRMWARE.split(text)[1:]
    quick = step in plan("quick")
    counts = dict(ownerreset=1, **{"reset-trial": 2, "unlock-trial": 2},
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
                  "ownerreset ready" if quick else "owneralways ready"):
        if "QA PASS " + token not in setup:
            errors.append("missing setup evidence: " + token)
    if quick and v.reset_history(setup) is None:
        errors.append("missing pre-reset crash history")
    if len(boots) == 1:
        return errors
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


def check(folder, step, *, record=False, replay=False, leads=None):
    freeze = re.fullmatch(r"(pause|unlock)(\d+)", step)
    stem = "pause" + freeze[2] if freeze else "main"
    path = folder / (stem + ".log")
    if not path.is_file():
        return ["waiting for " + path.name]
    data = path.read_bytes()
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
    if record and step in CHECKPOINTS and not errors:
        try:
            with checkpoint.open("xb") as out:
                out.write(f"{len(data)} {hashlib.sha256(data).hexdigest()}".encode())
        except FileExistsError:
            return ["checkpoint already exists, use a fresh capture folder"]
    return errors


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=PROFILES)
    parser.add_argument("folder", nargs="?", type=Path, help="Omit for a dry run")
    parser.add_argument("--step", help="Return the outstanding evidence for a live step as JSON")
    parser.add_argument("--record", action="store_true", help="Save a successful pre-input checkpoint")
    args = parser.parse_args()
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
    errors = [f"{s}: {error}" for s in final for error in check(args.folder, s, replay=True, leads=leads)]
    print(json.dumps(dict(automated_checks="failed" if errors else "passed",
                          errors=errors, unlock_lead_ms=leads, separate_reviews=reviews), indent=2))
    return int(bool(errors))


if __name__ == "__main__":
    sys.exit(main())
