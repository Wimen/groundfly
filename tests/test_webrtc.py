"""Offline contract checks for one-shot SDP exchange and fresh-video reporting."""
import io
from unittest import TestCase, mock

from tests.browser import webrtc

BASE = "https://fixture.cn-beijing.maas.aliyuncs.com/compatible-mode/v1"
OFFER = "v=0\r\nm=audio ...\r\n"
KEY = "fixture-key"


class WebRtcSignaling(TestCase):
    def test_rejects_custom_destinations_and_bad_credentials(self):
        for url in ("", "https://dashscope.aliyuncs.com", BASE.replace("cn-beijing", "ap-southeast-1"),
                    BASE.replace("https:", "http:"), BASE + "?other", BASE.replace(".com/", ".com.invalid/"),
                    BASE.replace("fixture", "user@fixture"), BASE.replace("fixture", "a.b")):
            with self.assertRaises(ValueError):
                webrtc.exchange_once(url, KEY)
        for key in ("", "***", "line\nbreak"):
            with self.assertRaises(ValueError):
                webrtc.exchange_once(BASE, key)

    @mock.patch("http.client.HTTPSConnection")
    def test_one_offer_no_extra_auth_in_client(self, connect):
        exchange = webrtc.exchange_once(BASE, KEY)
        connection = connect.return_value
        connection.getresponse.return_value.status = 200
        connection.getresponse.return_value.read.return_value = b"v=0\nm=audio ...\n"
        self.assertIn("error", exchange("unexpected"))
        connect.assert_not_called()
        self.assertEqual(exchange(OFFER), {"sdp": OFFER})
        self.assertEqual(exchange(OFFER), {"error": "invalid_offer"})
        connect.assert_called_once_with("fixture.cn-beijing.maas.aliyuncs.com", timeout=10)
        connection.request.assert_called_once_with("POST", webrtc.RESOURCE, OFFER.encode(),
            {"Authorization": "Bearer " + KEY, "Content-Type": "application/sdp"})
        connection.close.assert_called_once()

    @mock.patch("http.client.HTTPSConnection")
    def test_rejects_redirects_and_opaque_server_replies(self, connect):
        response = connect.return_value.getresponse.return_value
        for status, body in [(307, OFFER), (429, KEY), (200, KEY), (200, OFFER + KEY),
                             (200, OFFER + "x" * 65536)]:
            response.status = status
            response.read.return_value = body.encode()
            result = webrtc.exchange_once(BASE, KEY)(OFFER)
            self.assertEqual(set(result), {"error"})
            self.assertNotIn(KEY, result["error"])
        self.assertEqual(connect.call_count, 5)


class WebRtcContinuation(TestCase):
    @staticmethod
    def proof(tool=True):
        return {"pass": True, "closed": True, "receipt": True, "firstToolMs": 100,
                "changedMs": 250, "encodedMs": 290, "receiptMs": 300, "requestMs": 320,
                "responseCreate": True, "secondSpeech": False, "secondCall": tool, "desktopFollowUp": tool,
                "classification": "exact_tool" if tool else "exact_text",
                "freshVideo": True, "refreshEncoded": 1, "encoderWaitMs": 40, "followUpMs": 90}

    def test_only_reports_verified_follow_up(self):
        for tool in (False, True):
            proof = self.proof(tool)
            result = webrtc.continuation_report("continuation", proof, True)
            self.assertTrue(result["pass"])
            self.assertEqual(result["desktopFollowUp"], tool)
            for field in proof:
                partial = proof.copy()
                partial.pop(field)
                self.assertFalse(webrtc.continuation_report("continuation", partial, True)["pass"], field)

    def test_silent_arm_requires_encoder_receipt_then_request_without_second_speech(self):
        for changes in ({"changedMs": 99}, {"encodedMs": 100}, {"receiptMs": 230}, {"requestMs": 250},
                        {"secondVadStartMs": 350}, {"secondAudioStartMs": 350}, {"secondSpeech": True},
                        {"refreshRequestedMs": 200}, {"responseCreate": False}):
            result = webrtc.continuation_report("continuation", self.proof() | changes, True)
            self.assertFalse(result["pass"], changes)

    def test_second_speech_control_requires_new_recording_and_vad_not_response_create(self):
        proof = self.proof() | {"responseCreate": False, "secondSpeech": True,
                                "secondAudioStartMs": 340, "secondAudioEndMs": 4200,
                                "secondVadStartMs": 530, "secondVadStopMs": 4400, "secondCommitMs": 4450,
                                "followUpMs": 4300}
        def report(values):
            return webrtc.continuation_report("continuation-voice", values, True, second_speech=True, vad="server_vad")

        self.assertTrue(report(proof)["pass"])
        self.assertEqual(report(proof)["trigger"], "second_speech")
        for field in proof:
            partial = proof.copy()
            partial.pop(field)
            self.assertFalse(report(partial)["pass"], field)
        for changes in ({"responseCreate": True}, {"secondAudioStartMs": 303}, {"secondAudioEndMs": 350},
                        {"secondVadStartMs": 120}, {"secondCommitMs": 4300}, {"followUpMs": 30}):
            self.assertFalse(report(proof | changes)["pass"], changes)

    def test_task_update_requires_ack_before_fresh_frame(self):
        def report(**times):
            return webrtc.continuation_report("continuation-refresh", self.proof() | times, True, refresh_tools=True)
        self.assertTrue(report(refreshRequestedMs=120, toolsUpdatedMs=200)["pass"])
        self.assertFalse(report(refreshRequestedMs=120)["pass"])
        self.assertFalse(report(refreshRequestedMs=120, toolsUpdatedMs=260)["pass"])
        self.assertFalse(report(refreshRequestedMs=120, toolsUpdatedMs=115)["pass"])

    def test_nonexact_diagnostics_never_pass_or_echo_provider_output(self):
        for label in ("old_only", "new_included", "old_and_new", "no_code", "almost_exact", "wrong_code", "unknown"):
            result = webrtc.continuation_report("continuation", self.proof() | {"classification": label}, True)
            self.assertFalse(result["pass"])
            self.assertEqual(result["classification"], label)
        for value in (KEY, OFFER, [KEY], {"headers": KEY}):
            result = webrtc.continuation_report("continuation", self.proof() | {
                "classification": value, "text": value, "arguments": value, "lettersOff": 777777}, True)
            self.assertFalse(result["pass"])
            self.assertEqual(result["classification"], "unknown")
            self.assertNotIn("lettersOff", result)
            self.assertNotIn(KEY, repr(result))
            self.assertNotIn("v=0", repr(result))

    def test_live_results_never_accept_negative_controls_or_echo_untrusted_fields(self):
        stale = {"closed": True, "error": "stale_code"}
        self.assertTrue(webrtc.continuation_report("continuation-stale", stale, False)["pass"])
        self.assertFalse(webrtc.continuation_report("continuation-stale", stale, True)["pass"])
        for message in (KEY, {"headers": KEY}, OFFER):
            result = webrtc.continuation_report("continuation", {
                "error": message, "transcript": KEY, "jpeg": KEY, "receipt": KEY, "requestMs": KEY}, True)
            self.assertEqual(result["error"], "probe_failed")
            self.assertNotIn(KEY, repr(result))
            self.assertNotIn("v=0", repr(result))

    @mock.patch("sys.stderr", new_callable=io.StringIO)
    def test_paid_mode_must_be_explicit_and_separate(self, _):
        for flag in ("--native", "--native-task", "--continuation", "--qwen", "--relay-port=5000"):
            with mock.patch("sys.argv", ["webrtc.py", "--qwen-continuation", flag]), self.assertRaises(SystemExit):
                webrtc.main()
        for flags in (["--second-speech"], ["--qwen", "--refresh-tools"], ["--native", "--vad", "server_vad"],
                      ["--qwen-continuation", "--second-speech", "--refresh-tools"]):
            with mock.patch("sys.argv", ["webrtc.py", *flags]), self.assertRaises(SystemExit):
                webrtc.main()
