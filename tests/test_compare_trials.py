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
