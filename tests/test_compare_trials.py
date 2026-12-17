"""Run offline with python -m unittest discover -s tests -p test_compare_trials.py."""
import json
import unittest

from scripts import compare_trials, moss_usage


MEETING = """CASE: meeting
1 ms offline fixture
2 ms PASS / meeting title and agenda verified in the separate practice application
##[group]Run dotnet
FIXTURE: --practice-live
1 ms #001 Qwen synthetic voice
100 ms #002 read-only title cue 200 ms before speech end (held 150 ms)
300 ms #003 preview 1, speech end to preview 0 ms
350 ms #004 confirmation available 1, speech end to ready 50 ms
400 ms #005 dispatch 1, speech end to dispatch 100 ms
450 ms #006 edit readback 1, preview to edit 150 ms, speech end to edit 150 ms
460 ms #007 preview 2, speech end to preview 160 ms
650 ms #009 PASS / meeting title and agenda verified in the separate practice application
650 ms #008 edit readback 2, preview to edit 190 ms, speech end to edit 350 ms
Qwen task verified
"""


class Comparison(unittest.TestCase):
    def test_paired_provider_isolation_and_unknowns(self):
        mixed = MEETING + """##[group]Run dotnet
FIXTURE: --practice-moss
GROUNDFLY_FIXTURE_STUDY: normal
1 ms MOSS synthetic voice
2 ms private transcribed content
3 ms tool proposal received
4 ms unbound proposal ignored
5 ms session time limit reached
6 ms #006 MOSS usage audio_ms=20 video_ms=500 searches=0
FAIL / MOSS practice, unverified tool ticket, last stage private
MOSS task failed"""
        text = "\n".join("compare\tfixture\t2026-01-01T03:02:01.999Z " + line for line in mixed.splitlines())
        output = compare_trials.report([text])
        self.assertNotIn("private", json.dumps(output))
        qwen, moss = output["trials"]
        self.assertEqual((qwen["provider"], qwen["status"]), ("qwen", "verified"))
        self.assertEqual(qwen["timings_ms"], dict(first_annotation=-200, first_preview=0,
                                                first_ready=50, first_dispatch=100, final_readback=350))
        self.assertEqual((moss["study"], moss["status"]), ("normal", "failed"))
        self.assertEqual(moss["observed_issues"], ["timeout", "unbound_tool"])
        self.assertTrue(all(v is None for v in moss["timings_ms"].values()))
        self.assertEqual(moss_usage.attempt(text), (False, (20, 500, 0)))

    def test_comparison_keeps_detectors_and_missing_settings_separate(self):
        def variant(vad):
            return MEETING.replace("Qwen synthetic voice", "Qwen synthetic voice\n"
                                   "2 ms Qwen voice activity detection " + vad)
        report = compare_trials.report([MEETING, variant("Semantic"), variant("Semantic"),
                                        variant("SemanticEc"), variant("Server")])
        self.assertEqual({g["vad"]: g["attempts"] for g in report["groups"]},
                         {None: 1, "semantic_vad": 2, "semantic_vad_ec": 1, "server_vad": 1})
        self.assertNotIn("private", json.dumps(compare_trials.report([variant("private")])))
        with self.assertRaises(ValueError):
            compare_trials.report([variant("Server\n3 ms Qwen voice activity detection Semantic")])

    def test_matched_qwen_replies_distinguish_empty_text_and_invalid(self):
        start = """CASE: redirect
1 ms Qwen synthetic voice
2 ms matched Qwen reply Proposal
3 ms begin revised spoken title
4 ms response 2 ended (no tool), reported tokens so far -1
5 ms matched Qwen reply """
        for reply, expected in (("Empty", ["empty_reply", "no_tool_reply"]),
                                ("Explanation", ["no_tool_reply", "text_only_reply"]),
                                ("Invalid", ["invalid_reply"]), ("Summary", []), ("Proposal", [])):
            row, = compare_trials.report([start + reply])["trials"]
            self.assertEqual(row["observed_issues"], expected)
            self.assertEqual(row["status"], "incomplete")

    def test_pause_requires_one_whole_utterance_and_a_verified_pair(self):
        base = MEETING.replace("CASE: meeting", "CASE: pause").replace("--practice-live", "--pause-live")
        base = base.replace("confirmation available 1", "unrelated").replace("Qwen synthetic voice", """Qwen synthetic voice
2 ms #002 Qwen voice activity detection SemanticEcShort
3 ms #003 meeting pause, 280 ms of inserted silence after 2040 ms
4 ms #004 server speech start
5 ms #005 server input committed
6 ms #006 meeting pause verified, one speech start, one commit, one receipt""")
        result = compare_trials.report([base, base.replace("SemanticEcShort", "SemanticEc")])
        self.assertEqual({g["vad"] for g in result["groups"]}, {"semantic_vad_ec", "semantic_vad_ec_520ms"})
        self.assertTrue(all(t["status"]=="verified" for t in result["trials"]))
        for key in ("server speech start", "server input committed", "meeting pause verified", "280 ms of inserted"):
            row, = compare_trials.report([base.replace(key, "missing")])["trials"]
            self.assertEqual(row["status"],"incomplete")
        split = base + "\nFAIL / Qwen practice, premature or split meeting request, last stage synthetic"
        row, = compare_trials.report([split])["trials"]
        self.assertEqual((row["status"],row["observed_issues"]), ("failed",["split_request"]))

    def test_split_turn_without_a_receipt_remains_a_split(self):
        start = "CASE: pause\nFIXTURE: --pause-live\n1 ms #001 Qwen synthetic voice\n"
        events = """2 ms #002 Qwen voice activity detection SemanticEc680
3 ms #003 server speech start
4 ms #004 server input committed
5 ms #005 server speech start
6 ms #006 server input committed
FAIL / Qwen practice, no action receipt, last stage verified edits 0
Qwen task failed"""
        lines = events.splitlines()
        no_split = "\n".join(lines[:3] + lines[5:])
        split, single = compare_trials.report([start + events, start + no_split])["trials"]
        self.assertEqual((split["vad"], split["status"], split["observed_issues"]),
                         ("semantic_vad_ec_680ms", "failed", ["split_request"]))
        self.assertEqual((single["status"], single["observed_issues"]), ("failed", []))

    def test_moss_studies_stay_separate(self):
        start = "CASE: meeting\nFIXTURE: --practice-moss\nGROUNDFLY_FIXTURE_STUDY: "
        groups = compare_trials.report([start + "shipping", start + "concise"])["groups"]
        self.assertEqual({g["study"] for g in groups}, {"shipping", "concise"})

    def test_preview_mode_requires_dispatch_without_a_prompt(self):
        direct = MEETING.replace("CASE: meeting", "CASE: direct").replace("--practice-live", "--direct-live")
        self.assertEqual(compare_trials.report([direct])["trials"][0]["status"], "incomplete")
        direct = direct.replace("confirmation available 1", "unrelated")
        self.assertEqual(compare_trials.report([direct])["trials"][0]["status"], "verified")
        self.assertEqual(compare_trials.report([direct.replace("dispatch 1,", "omitted")])["trials"][0]["status"], "incomplete")
        note = direct.replace("CASE: direct", "CASE: notepad").replace("--direct-live", "--notepad-voice-live")
        note = note.replace("preview 2,", "omitted").replace("edit readback 2,", "omitted").replace(
            "meeting title and agenda verified in the separate practice application",
            "Notepad, 1 proposal, 0 approvals, 1 dispatch, 1 verified edit, 1 Done receipt, 3 frames")
        result = compare_trials.report([note])["trials"][0]
        self.assertEqual((result["scenario"], result["status"], result["timings_ms"]["final_readback"]),
                         ("notepad", "verified", 150))

    def test_early_pass_or_partial_receipt_is_insufficient(self):
        for text in (MEETING.replace("#009", "#007"), MEETING.replace("Qwen task verified", ""),
                     MEETING.replace("edit readback 2", "omitted"), MEETING.replace("preview 2,", "omitted")):
            self.assertEqual(compare_trials.report([text])["trials"][0]["status"], "incomplete")
        with self.assertRaises(ValueError):
            compare_trials.report([MEETING.split("##[group]")[0]])
        with self.assertRaises(ValueError):
            compare_trials.report([MEETING + MEETING])

    def test_two_corrections_and_a_failed_recovery(self):
        first = """CASE: repeat
1 ms Qwen synthetic voice
2 ms tool proposal received
3 ms preview 1, speech end to preview 140 ms
4 ms begin revised spoken title
5 ms dispatch revoked 168 ms from correction start
6 ms dispatch revoked 39 ms from first audible PCM block
6 ms old field preview revoked after 183 ms
"""
        success = first + """7 ms preview 2, speech end to preview 910 ms
8 ms begin revised spoken title
9 ms dispatch revoked 197 ms from correction start
10 ms tool proposal received
11 ms preview 3, speech end to preview 820 ms
12 ms edit readback 1, preview to edit 250 ms, speech end to edit 1070 ms
13 ms response 4 ended (no tool), reported tokens so far 10
15 ms PASS / only the revised title appeared in the external editor"""
        failed = first + """7 ms response 2 ended (no tool), reported tokens so far 9
FAIL / Qwen practice, missing interruption or revised receipt"""
        out = compare_trials.report([success, failed])
        ok, failure = out["trials"]
        self.assertEqual(ok["observed_issues"], [])
        self.assertEqual(failure["observed_issues"], ["no_tool_reply"])
        self.assertIsNone(failure["corrections_ms"][0]["recovery"])
        group, = out["groups"]
        self.assertEqual((group["verified"], group["failed"], group["corrections"]), (1, 1, 3))
        self.assertEqual(group["corrections_ms"]["recovery"], dict(n=2, median=865, min=820, max=910))
        self.assertIsNone(group["timings_ms"]["first_ready"])

    @staticmethod
    def four_turn_log(draft):
        # The rehearsal, including any billing and timing markers in it,
        # must contribute nothing to the live comparison.
        case = "draft" if draft else "handoff"
        log = [f"CASE: {case}", "1 ms #001 turn 4, speech end to preview 9100 ms",
               "2 ms #002 local id 1, status completed, output tool, tokens this reply 999, input 900, output 99",
               "3 ms #003 one Qwen connection, four synthetic " + ("editing " if draft else "") + "requests",
               "4 ms #004 Qwen voice activity detection SemanticEc"]
        for i in range(1,5):
            base = 1000*i
            log += [f"{base} ms #010 turn {i}, unpadded speech end at {base} ms, clip drift -4 ms, maximum block slip 10 ms",
                    f"{base+100} ms #011 turn {i}, speech end to proposal 100 ms",
                    f"{base+200} ms #012 turn {i}, speech end to preview 200 ms",
                    f"{base+205} ms #013 local id {i}, status completed, output tool, tokens this reply 117, input 91, output 26"]
            if draft or i > 1:
                log += [f"{base+620} ms #014 dispatch {i}, speech end to dispatch 620 ms",
                        f"{base+680} ms #015 turn {i}, speech end to verified readback 680 ms"]
            surface = "Notepad" if draft or i > 2 else "Edge"
            result = "native text, UIA and caret agree" if draft else f"{i-1} dispatches"
            log += [f"{base+690} ms #016 receipt {i}",
                    f"{base+715} ms #017 turn {i} verified, foreground {surface}, {result}"]
        log += ["4770 ms #018 verified native text, 12 checked images, 4 receipts"]
        if draft:
            log += ["PASS / four editing turns, title retained, new line corrected and extended, zero approvals",
                    "Qwen task verified"]
        else:
            log += ["4780 ms #019 PASS / one session, H8 arrow, one stone, one foreground switch, one verified Notepad edit, no approvals",
                    "GF:DONE"]
        return "\n".join(log)

    def test_four_turn_clocks_and_rehearsal_exclusion(self):
        for draft in (True, False):
            log = self.four_turn_log(draft)
            row, = compare_trials.report([log])["trials"]
            self.assertEqual((row["status"],row["reported_tokens"],row["images"]),("verified",468,12))
            self.assertEqual([t["after_receipt_ms"] for t in row["turns"]], [25]*4)
            self.assertEqual(row["timings_ms"]["first_dispatch"],620 if draft else None)
            self.assertEqual(row["timings_ms"]["final_readback"],680)
            self.assertNotIn("Notepad",json.dumps(row))
            with self.assertRaises(ValueError):
                compare_trials.report([log+"\n"+log])

    def test_four_turn_progress_needs_all_receipts_and_dispatches(self):
        draft = self.four_turn_log(True)
        bad = [draft.replace("receipt 3","lost receipt"), draft.replace("dispatch 1,",""),
               draft.replace("Qwen task verified",""), draft.replace("foreground Notepad","foreground Edge")]
        for row in compare_trials.report(bad)["trials"]:
            self.assertEqual(row["status"], "incomplete")
        row, = compare_trials.report([draft+"\nFAIL / spoken Notepad, BillingOrLimit"])["trials"]
        self.assertEqual(row["status"], "failed")
        self.assertIn("billing_or_limit",row["observed_issues"])

    def test_missing_action_is_separate_from_an_ordinary_summary(self):
        text = self.four_turn_log(False) + "\nFAIL / browser at response 4 ended (no tool), reported tokens so far 7271 (missing action)"
        bad, = compare_trials.report([text])["trials"]
        self.assertEqual((bad["status"],bad["observed_issues"]), ("failed",["no_tool_reply"]))
        normal, = compare_trials.report([self.four_turn_log(False)+"\n4782 ms #020 response 2 ended (no tool), reported tokens so far 468"])["trials"]
        self.assertEqual((normal["status"],normal["observed_issues"]), ("verified",[]))

    def test_four_turn_timing_limits_apply_to_capture_and_transport(self):
        handoff = self.four_turn_log(False)
        for i in range(1, 5):
            tag = f"{1000*i + 100} ms #011"
            handoff = handoff.replace(tag, f"{1000*i + 1} ms #011 turn {i}, maximum transport block slip 28 ms, final block slip 4 ms\n{tag}")
        good, = compare_trials.report([handoff])["trials"]
        self.assertEqual(good["status"], "verified")
        self.assertEqual([t["receipt_ms"] for t in good["turns"]], [690]*4)
        self.assertEqual([t["transport_slip_ms"] for t in good["turns"]], [28]*4)
        for metric in ("transport block slip 28", "maximum block slip 10", "final block slip 4", "clip drift -4"):
            bad, = compare_trials.report([handoff.replace(metric, metric.rsplit(" ", 1)[0] + " 315", 1)])["trials"]
            self.assertEqual(bad["status"], "incomplete")
            self.assertIn("replay_timing", bad["observed_issues"])
        for key in ("turn 3, maximum transport", "3 dispatches", "1690 ms #016 receipt"):
            bad, = compare_trials.report([handoff.replace(key, "missing")])["trials"]
            self.assertEqual(bad["status"], "incomplete")

    def test_position_only_requires_its_own_final_control_check(self):
        raw = """CASE: position
1 ms connecting to dedicated endpoint
2 ms guide 1, speech end to annotation 525 ms
3 ms provider coordinates relative to current button inside
"""
        end = "4 ms PASS / labels unchanged, circle centered on the relocated control, zero actions"
        wrong = "4 ms PASS / fresh randomized UIA name, circle centered on the moved button, zero actions"
        for log, expected in ((raw, "incomplete"), (raw + wrong, "incomplete"), (raw + end, "verified")):
            trial, = compare_trials.report([log])["trials"]
            self.assertEqual((trial["scenario"], trial["status"]), ("position", expected))

    def test_visual_correctness_requires_target_check(self):
        start = """CASE: switch
1 ms connecting to dedicated endpoint
2 ms guide 1, speech end to annotation 333 ms
"""
        ok = start + "3 ms PASS / updated blue button selected over the original gray decoy, zero actions"
        bad = start + "FAIL / spoken vision (annotation did not match the current blue button by name and center)"
        skip = "CASE: switch\nFIXTURE: --speech-switch-live\nSKIP / unavailable environment"
        output = compare_trials.report([ok, bad, skip])
        group, = output["groups"]
        self.assertEqual((group["attempts"], group["skipped"], group["verified"]), (2, 1, 1))
        self.assertEqual(group["timings_ms"]["first_annotation"]["n"], 1)
        self.assertEqual(group["attempts_with_observed_issue"]["wrong_annotation"], 1)
        self.assertIsNone(group["correct_previews"])
