"""Read one UTF-8 compare.yml job log per file and print a JSON report.

    python scripts/compare_trials.py first.log second.log

Use the hosted job log or gh run view --log. Each source number is the
one-based input position. No paths, messages or transcripts enter the report.
Latency starts at the end of the relevant utterance. Negative times are early
outlines. Each correction also measures permission withdrawal and disappearance
from the start of the replacement clip. A second withdrawal metric excludes
leading silence. Only observed events enter summaries, including failed runs.
"""
import argparse
import json
import re
from collections import defaultdict
from pathlib import Path
from statistics import median


FLAGS = {"practice": "meeting", "direct": "direct", "pause": "pause", "notepad-voice": "notepad", "dual": "dual", "redirect": "redirect", "redirect-twice": "repeat",
         "guide": "guide", "speech-vision": "vision", "speech-move": "move", "speech-switch": "switch",
         "speech-position": "position"}
EDITS = {"meeting": 2, "direct": 2, "pause": 2, "notepad": 1, "dual": 2, "redirect": 1, "repeat": 1}
CORRECTIONS = {"redirect": 1, "repeat": 2}
TERMINAL = {
    "notepad": r"Notepad, 1 proposal, 0 approvals, 1 dispatch, 1 verified edit, 1 Done receipt, [1-9]\d* frames",
    "meeting": r"meeting title and agenda verified in the separate practice application",
    "redirect": r"only the revised title appeared in the external editor",
    "vision": r"exact randomized UIA name, circle center inside blue button, provider coordinates (inside|outside|absent), zero actions",
    "move": r"fresh randomized UIA name, circle centered on the moved button, zero actions",
    "position": r"labels unchanged, circle centered on the relocated control, zero actions",
    "switch": r"updated blue button selected over the original gray decoy, zero actions",
    "guide": r"three correct guide positions, [0-3] exact names, [0-3] captions, no writes",
}
TERMINAL.update(direct=TERMINAL["meeting"], pause=TERMINAL["meeting"], dual=TERMINAL["meeting"],
                repeat=TERMINAL["redirect"])
PROFILE = {"False False False": "shipping", "True False False": "concise",
           "True True False": "normal", "True False True": "sync"}
QWEN_VAD = {"Semantic": "semantic_vad", "SemanticEc": "semantic_vad_ec",
            "SemanticEcShort": "semantic_vad_ec_520ms",  # first interval trial
            "SemanticEc680": "semantic_vad_ec_680ms", "Server": "server_vad"}
TIMINGS = ("first_annotation", "first_preview", "first_ready", "first_dispatch", "final_readback")
REVISIONS = ("revoke", "revoke_from_audible", "preview_gone", "recovery")
INCIDENTS = ("no_tool_reply", "empty_reply", "text_only_reply", "invalid_reply", "timeout",
             "wrong_annotation", "wrong_proposal", "wrong_write", "unverified_write",
             "stale_dispatch", "unbound_tool", "billing_or_limit", "ambiguous_timing", "replay_timing", "split_request")


def split_job(text):
    """Start only at an explicit live fixture or its connection marker.

    Identical cues, proposals, corrections and even final checks run offline
    before either live step. A reset of the clock alone cannot identify a model.
    """
    scenario = provider = None
    blocks, starts = {}, set()
    for line_number, raw in enumerate(text.splitlines()):
        line = re.sub(r"\x1b\[[0-9;]*m", "", raw).lstrip("\ufeff")
        line = re.sub(r"^(?:[^\n]*\t)?\d{4}-\d\d-\d\dT[\d:.]+Z\s+", "", line).strip()
        if line.startswith("##[group]"):
            provider = None
        if m := re.fullmatch(r"CASE: (\w+)", line):
            if scenario is not None or m[1] not in FLAGS.values():
                raise ValueError("Expected one supported compare.yml case")
            scenario = m[1]
        if m := re.fullmatch(r"(\d{1,9}) ms +(?:#(\d{1,12}) +)?(.*)", line):
            tick, sequence, msg = int(m[1]), int(m[2] or line_number), m[3]
            numbered = m[2] is not None
        else:
            tick, sequence, msg = None, None, line
        start, kind = None, "connection"
        if m := re.fullmatch(r"FIXTURE: --([\w-]+)-(live|moss)", line):
            if m[1] not in FLAGS or scenario not in (None, FLAGS[m[1]]):
                raise ValueError("Fixture does not match the comparison scenario")
            scenario = FLAGS[m[1]]
            start = "qwen" if m[2] == "live" else "moss"
            kind = "fixture"
        elif tick is not None:
            if msg in ("MOSS synthetic voice", "Qwen synthetic voice"):
                kind, start = "voice", msg.split()[0].lower()
            elif re.fullmatch(r"MOSS opening socket, hard limit \d+ s", msg):
                start = "moss"
            elif msg in ("connecting to dedicated endpoint", "connecting to public endpoint"):
                start = "qwen"
        if start:
            if (start, kind) in starts or start != provider and start in blocks:
                raise ValueError("Repeated provider block in one job")
            starts.add((start, kind))
            provider = start
            blocks.setdefault(provider, ([], []))
        if provider:
            events, markers = blocks[provider]
            if tick is None:
                markers.append(msg)
            else:
                events.append((tick, sequence, line_number, msg, numbered))
    if scenario is None or not blocks:
        raise ValueError("No supported live fixture in this job")
    for name, (events, markers) in blocks.items():
        yield scenario, name, [e[3] for e in sorted(events)], markers, any(e[4] for e in events)


def trial(source, scenario, provider, events, markers, sequenced):
    times = dict.fromkeys(TIMINGS)
    revisions, reads, previews, issues = [], [], [], set()
    profile = vad = annotation = terminal = None
    # A late packet belonging to a cancelled turn can appear in the
    # transport log. Prefer replies bound by the desktop session if present.
    matched = provider == "qwen" and any(re.fullmatch(
        r"matched Qwen reply (Proposal|Empty|Explanation|Invalid|Summary|LocalReceipt)", event) for event in events)
    for marker in markers:
        if provider == "moss" and (m := re.fullmatch(r"GROUNDFLY_FIXTURE_STUDY: (shipping|concise|normal|sync)", marker)):
            profile = m[1]
    tool = ended_without_tool = False
    for i, event in enumerate(events):
        if event in ("begin synthetic meeting request", "begin revised spoken title", "begin pinned visual request"):
            if event == "begin revised spoken title":
                revisions.append(dict.fromkeys(REVISIONS))
            tool = ended_without_tool = False
        if provider == "moss" and (m := re.fullmatch(r"MOSS study concise=(\w+) normal=(\w+) sync=(\w+)", event)):
            profile = PROFILE.get(" ".join(m.groups()))
        if provider == "qwen" and (m := re.fullmatch(r"Qwen voice activity detection (\w+)", event)):
            if vad is not None and QWEN_VAD.get(m[1]) != vad:
                raise ValueError("Conflicting Qwen speech detectors in one fixture")
            vad = QWEN_VAD.get(m[1])
        if matched:
            if event == "matched Qwen reply Empty":
                issues.update(("no_tool_reply", "empty_reply"))
            elif event == "matched Qwen reply Explanation":
                issues.update(("no_tool_reply", "text_only_reply"))
            elif event == "matched Qwen reply Invalid":
                issues.add("invalid_reply")
        else:
            if event == "tool proposal received" or re.fullmatch(r"response \d+ ended \(tool\), reported tokens so far -?\d+", event):
                tool = True
            if event == "reply completed" or re.fullmatch(r"response \d+ ended \(no tool\), reported tokens so far -?\d+", event):
                ended_without_tool = not tool
        if event in ("unbound proposal ignored", "overlapping unbound proposal ignored"):
            issues.add("unbound_tool")
        if event == "session time limit reached":
            issues.add("timeout")
        if m := re.fullmatch(r"read-only title cue (\d+) ms before speech end \(held 150 ms\)", event):
            if times["first_annotation"] is None:
                times["first_annotation"] = -int(m[1])
        if m := re.fullmatch(r"guide 1, speech end to annotation (-?\d+) ms", event):
            annotation = int(m[1])
        if m := re.fullmatch(r"preview (\d+), speech end to preview (-?\d+) ms", event):
            step, latency = int(m[1]), int(m[2])
            previews.append(step)
            if step == 1 and times["first_preview"] is None:
                times["first_preview"] = latency
            if revisions and step == len(revisions) + 1:
                revisions[-1]["recovery"] = latency
        if m := re.fullmatch(r"confirmation available \d+, speech end to ready (-?\d+) ms", event):
            if times["first_ready"] is None:
                times["first_ready"] = int(m[1])
        if m := re.fullmatch(r"dispatch \d+, speech end to dispatch (-?\d+) ms", event):
            if times["first_dispatch"] is None:
                times["first_dispatch"] = int(m[1])
        if m := re.fullmatch(r"edit readback (\d+), preview to edit \d+ ms, speech end to edit (-?\d+) ms", event):
            reads.append((int(m[1]), i))
            if int(m[1]) == EDITS.get(scenario):
                times["final_readback"] = int(m[2])
        if revisions:
            if m := re.fullmatch(r"old field preview revoked after (\d+) ms", event):
                revisions[-1]["preview_gone"] = int(m[1])
            if m := re.fullmatch(r"dispatch revoked (-?\d+) ms from (correction start|first audible PCM block)", event):
                revisions[-1]["revoke" if m[2] == "correction start" else "revoke_from_audible"] = int(m[1])
        if re.fullmatch("PASS / " + TERMINAL[scenario], event):
            terminal = i
            if annotation is not None:
                times["first_annotation"] = annotation

    # An ordinary spoken summary after a tool is not a missed request.
    if ended_without_tool and not tool:
        issues.add("no_tool_reply")
    for line in markers:
        if not line.startswith("FAIL / "):
            continue
        reason = line.partition(", last stage ")[0]
        for token, category in (
            ("Timeout", "timeout"), ("BillingOrLimit", "billing_or_limit"),
            ("annotation did not match the current blue button by name and center", "wrong_annotation"),
            ("unexpected practice proposal or target", "wrong_proposal"),
            ("premature or split meeting request", "split_request"),
            ("superseded title changed the field", "wrong_write"),
            ("edit readback failed", "unverified_write"), ("superseded edit was dispatched", "stale_dispatch"),
        ):
            if token in reason:
                issues.add(category)
    name = "MOSS" if provider == "moss" else "Qwen"
    failed = any(s.startswith(("FAIL / ", "##[error]")) or s == name + " task failed" for s in markers)
    skipped = any(s.startswith(("SKIP / ", "SKIP: ")) for s in markers + events)
    complete = terminal is not None and (not sequenced or name + " task verified" in markers)
    if scenario in EDITS:
        expected = EDITS[scenario]
        complete = (complete and [n for n, _ in reads] == list(range(1, expected + 1))
                    and terminal > reads[-1][1] and len(revisions) == CORRECTIONS.get(scenario, 0)
                    and previews == list(range(1, expected + len(revisions) + 1)))
    if scenario == "pause":
        # Early logs failed on the absent receipt before reporting the split.
        if events.count("server speech start") > 1 or events.count("server input committed") > 1:
            issues.add("split_request")
        complete = (complete and provider == "qwen" and
                    events.count("meeting pause, 280 ms of inserted silence after 2040 ms") == 1 and
                    events.count("meeting pause verified, one speech start, one commit, one receipt") == 1 and
                    events.count("server speech start") == events.count("server input committed") == 1)
    if scenario in ("direct", "pause", "notepad"):
        complete = complete and times["first_ready"] is None and times["first_dispatch"] is not None
    status = "failed" if failed else "skipped" if skipped else "verified" if complete else "incomplete"
    return dict(source=source, scenario=scenario, provider=provider, study=profile, vad=vad,
                status=status, correct_previews=len(previews) if scenario in EDITS and (previews or failed) else None,
                observed_issues=sorted(issues), timings_ms=times, corrections_ms=revisions)


def stats(values):
    data = [v for v in values if v is not None]
    return dict(n=len(data), median=median(data), min=min(data), max=max(data)) if data else None


def summary(rows):
    skipped = sum(t["status"] == "skipped" for t in rows)
    rows = [t for t in rows if t["status"] != "skipped"]
    counts = {k: sum(t["status"] == k for t in rows) for k in ("verified", "failed", "incomplete")}
    incidents = {k: sum(k in t["observed_issues"] for t in rows) for k in INCIDENTS}
    timing = {k: stats(t["timings_ms"][k] for t in rows) for k in TIMINGS}
    corrections = [c for t in rows for c in t["corrections_ms"]]
    previews = [t["correct_previews"] for t in rows if t["correct_previews"] is not None]
    return dict(attempts=len(rows), skipped=skipped, **counts, correct_previews=sum(previews) if previews else None,
                attempts_with_preview=sum(p > 0 for p in previews) if previews else None,
                attempts_with_observed_issue=incidents, timings_ms=timing, corrections=len(corrections),
                corrections_ms={k: stats(c[k] for c in corrections) for k in REVISIONS})


def four_turn(source, text):
    """Match the live connection only. A rehearsal can include the same terminal lines."""
    lines = []
    for raw in text.splitlines():
        raw = re.sub(r"\x1b\[[0-9;]*m", "", raw).lstrip("\ufeff")
        lines.append(re.sub(r"^(?:[^\n]*\t)?\d{4}-\d\d-\d\dT[\d:.]+Z\s+", "", raw).strip())
    start = re.compile(r"\d+ ms +#\d+ +one Qwen connection, four synthetic (editing )?requests")
    matches = [(n, bool(m[1])) for n, line in enumerate(lines) if (m := start.fullmatch(line))]
    if not matches:
        return None
    if len(matches) != 1:
        raise ValueError("Expected a single four-turn session")
    pos, draft = matches[0]
    case = "draft" if draft else "handoff"
    if any(s.startswith("CASE: ") and s != "CASE: " + case for s in lines[:pos]):
        raise ValueError("Four-turn scenario mismatch")
    lines = lines[pos:]
    ticks = [(int(m[1]), int(m[2]), m[3]) for line in lines
             if (m := re.fullmatch(r"(\d+) ms +#(\d+) +(.+)", line))]
    turns, issues, vad = [], set(), None
    done, tokens, receipts, dispatched = [], [], [], []
    images = None
    for tick, _, msg in sorted(ticks):
        if m := re.fullmatch(r"Qwen voice activity detection (\w+)", msg):
            vad = QWEN_VAD.get(m[1])
        elif m := re.fullmatch(r"turn ([1-4]), unpadded speech end at (\d+) ms, clip drift (-?\d+) ms, maximum block slip (\d+) ms", msg):
            turns.append(dict(turn=int(m[1]), end=int(m[2]), clip_drift_ms=int(m[3]), capture_slip_ms=int(m[4])))
            if abs(int(m[3])) > 120 or int(m[4]) > 240:
                issues.add("replay_timing")
        elif m := re.fullmatch(r"turn ([1-4]), maximum transport block slip (\d+) ms, final block slip (-?\d+) ms", msg):
            if not turns or turns[-1]["turn"] != int(m[1]) or "transport_slip_ms" in turns[-1]:
                issues.add("ambiguous_timing")
                continue
            turns[-1].update(transport_slip_ms=int(m[2]), final_block_slip_ms=int(m[3]))
            if int(m[2]) > 240 or abs(int(m[3])) > 120:
                issues.add("replay_timing")
        elif m := re.fullmatch(r"(?:turn|dispatch) ([1-4]), speech end to (proposal|arrow|preview|dispatch|verified readback) (-?\d+) ms", msg):
            key = {"arrow": "preview", "verified readback": "readback"}.get(m[2], m[2]) + "_ms"
            if not turns or turns[-1]["turn"] != int(m[1]) or key in turns[-1]:
                issues.add("ambiguous_timing")
                continue
            turns[-1][key] = int(m[3])
            if key == "dispatch_ms":
                dispatched.append(int(m[1]))
        elif m := re.fullmatch(r"receipt ([1-4])", msg):
            receipts.append(int(m[1]))
            if turns and turns[-1]["turn"] == int(m[1]):
                turns[-1]["receipt"] = tick
                turns[-1]["receipt_ms"] = tick - turns[-1]["end"]
        elif m := re.fullmatch(r"turn ([1-4]) verified, foreground (Edge|Notepad), (\d+ dispatches|native text, UIA and caret agree)", msg):
            n = int(m[1])
            if (turns and turns[-1]["turn"] == n and "receipt" in turns[-1] and
                    m[2] == ("Notepad" if draft or n >= 3 else "Edge") and
                    m[3] == ("native text, UIA and caret agree" if draft else f"{n-1} dispatches")):
                turns[-1]["after_receipt_ms"] = tick - turns[-1]["receipt"]
                done.append(n)
        elif m := re.fullmatch(r"verified native text, (\d+) checked images, 4 receipts", msg):
            images = int(m[1])
        elif m := re.search(r"tokens this reply (\d+), input \d+, output \d+$", msg):
            tokens.append(int(m[1]))
    for line in lines:
        if line.startswith("FAIL / "):
            if "BillingOrLimit" in line:
                issues.add("billing_or_limit")
            if "unexpected edit" in line or "unexpected application" in line:
                issues.add("wrong_proposal")
            if "ended (no tool)" in line and ("missing action" in line or "missing proposal" in line):
                issues.add("no_tool_reply")
    failed = any(s.startswith(("FAIL / ", "##[error]")) or s == "Qwen task failed" for s in lines)
    terminal = ("PASS / four editing turns, title retained, new line corrected and extended, zero approvals" in lines
                and "Qwen task verified" in lines) if draft else (
        any(s.endswith("PASS / one session, H8 arrow, one stone, one foreground switch, one verified Notepad edit, no approvals")
            for s in lines) and "GF:DONE" in lines)
    expected = [1, 2, 3, 4]
    complete = (terminal and not issues and images is not None and images >= 4 and
                [t["turn"] for t in turns] == receipts == done == expected and
                dispatched == (expected if draft else expected[1:]))
    # Older handoff logs predate the transport clock. Once present,
    # require it on every turn so a truncated trace cannot look healthy.
    transport_count = sum("transport_slip_ms" in t for t in turns)
    complete &= transport_count in (0, 4)
    for t in turns:
        t.pop("receipt", None)
        t.pop("end")
        fields = ["proposal_ms", "preview_ms"]
        if draft or t["turn"] > 1:
            fields += ["dispatch_ms", "readback_ms"]
        fields.append("receipt_ms")
        observed = [t[x] for x in fields if x in t]
        complete &= len(observed) == len(fields) and observed == sorted(observed) and t.get("after_receipt_ms", -1) >= 0
    times = dict.fromkeys(TIMINGS)
    if turns:
        times["first_preview"] = turns[0].get("preview_ms")
        times["first_dispatch"] = turns[0].get("dispatch_ms")
        if turns[-1]["turn"] == 4:
            times["final_readback"] = turns[-1].get("readback_ms")
    return dict(source=source, scenario=case, provider="qwen", study=None, vad=vad, turns=turns,
                reported_tokens=sum(tokens) if tokens else None, responses_with_usage=len(tokens), images=images,
                status="failed" if failed else "verified" if complete else "incomplete",
                correct_previews=sum("preview_ms" in t for t in turns), observed_issues=sorted(issues),
                timings_ms=times, corrections_ms=[])


def report(logs):
    trials, groups = [], defaultdict(list)
    for source, text in enumerate(logs, 1):
        session = four_turn(source, text)
        rows = [session] if session else [trial(source, *block) for block in split_job(text)]
        for row in rows:
            trials.append(row)
            groups[(row["scenario"], row["provider"], row["vad"] or "", row["study"] or "")].append(row)
    return dict(trials=trials, groups=[
        dict(scenario=s, provider=p, vad=vad or None, study=study or None, **summary(rows))
        for (s, p, vad, study), rows in sorted(groups.items())
    ])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("logs", type=Path, nargs="+", help="UTF-8 logs, one hosted comparison job per file")
    paths = parser.parse_args().logs
    if len({p.resolve() for p in paths}) != len(paths):
        parser.error("A log was provided more than once")
    try:
        print(json.dumps(report(p.read_text(encoding="utf-8-sig") for p in paths), indent=2))
    except (OSError, UnicodeError):
        parser.error("Unable to read a UTF-8 job log")
    except ValueError as error:
        parser.error(str(error))
