"""Probe Qwen's WebRTC transport without microphone, desktop or input access.

Run "python tests/browser/webrtc.py" with Playwright and Chromium or Edge.
For an offline .NET desktop conversation, build "dotnet build tests/Groundfly.Tests -c Release"
then run "python tests/browser/webrtc.py --native". The answering peer simulates Qwen.
--native-task also opens and edits one disposable Chromium document on the same connection.
--native-return follows that task with a second synthetic spoken request on the same peer.
The default connects two local peers. --continuation runs a local rehearsal
of reading a new button code after a tool receipt without further speech.
Only --qwen or --qwen-continuation submits one billable 30-second test with
DASHSCOPE_API_KEY and a dedicated Beijing DASHSCOPE_BASE_URL. The latter
checks fresh pixels (freshVideo) and flags a second tool (desktopFollowUp).
The silent condition sends response.create. Add --second-speech to replay
the same synthetic utterance instead, or --refresh-tools to update the
task instructions first. Each condition runs in a separate invocation.
When direct host candidates are disabled, --relay-port PORT takes a local
TCP TURN service on 127.0.0.1 (user groundfly, password RTC_TEST_RELAY).
That option cannot be combined with live probes. No live clicks or retries.
No SDP, token or raw event is logged.

https://help.aliyun.com/zh/model-studio/omni-realtime-webrtc-access
"""
import argparse
import base64
from contextlib import contextmanager, nullcontext
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
from queue import SimpleQueue
import re
import shutil
import subprocess
import sys
from threading import Thread
import wave

HERE = Path(__file__).resolve().parent
PRODUCTION = HERE.parents[1] / "src/Groundfly.Windows/Media/peer.js"
WAV = HERE.parent / "Groundfly.Windows.Tests" / "speech-vision.wav"
DIGEST = "41fa908aaf55f370571897f0c1268f6d61b9554b1c1c5c30ed227e9227f3b1e7"
HOST = re.compile(r"https://([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\."
                  r"cn-beijing\.maas\.aliyuncs\.com)(?:/compatible-mode/v1)?/?")
RESOURCE = "/api/v1/webrtc/realtime?model=qwen3.8-omni-flash-realtime"


def exchange_once(base_url, key):
    """The browser can submit one offer, never choose a URL or read auth headers."""
    host = HOST.fullmatch(base_url.strip())
    if not host or not re.fullmatch(r"[!-~]{1,1023}", key) or "*" in key:
        raise ValueError("--qwen requires an approved Beijing HTTPS Base URL and API key")
    used = False

    def exchange(sdp):
        nonlocal used
        if used or not isinstance(sdp, str) or len(sdp) > 65536 or not sdp.startswith("v=0\r\n"):
            return {"error": "invalid_offer"}
        used = True
        conn = http.client.HTTPSConnection(host[1], timeout=10)
        try:
            conn.request("POST", RESOURCE, sdp.encode("ascii"),
                         {"Authorization": "Bearer " + key, "Content-Type": "application/sdp"})
            res = conn.getresponse()
            if res.status != 200:  # No redirects or error bodies in the browser.
                return {"error": "http_" + str(res.status)}
            answer = res.read(65537).decode("ascii")
            if len(answer) > 65536 or key in answer or not answer.startswith(("v=0\r\n", "v=0\n")):
                return {"error": "invalid_answer"}
            return {"sdp": "\r\n".join(answer.splitlines()) + "\r\n"}
        except (OSError, UnicodeError, http.client.HTTPException):
            return {"error": "sdp_exchange"}
        finally:
            conn.close()
    return exchange


@contextmanager
def native_bridge(page, window):
    # Drain stdout concurrently so the C# media writers cannot block a
    # control message behind a large image and a full OS pipe.
    dll = HERE.parent / "Groundfly.Tests/bin/Release/net10.0/Groundfly.Tests.dll"
    with subprocess.Popen(["dotnet", str(dll), "--rtc-loopback"], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, text=True, encoding="utf-8") as child:
        pending = SimpleQueue()

        def drain():
            for line in child.stdout:
                if line.startswith("@") and window is not None:
                    window.put(line.strip())
                else:
                    pending.put(line)

        def sync(messages):
            if child.poll() is not None:
                raise RuntimeError("Native peer exited early")
            for packet in messages:
                child.stdin.write(json.dumps(packet) + "\n")
            child.stdin.flush()
            replies = []
            while not pending.empty():
                replies.append(json.loads(pending.get_nowait()))
            return replies

        try:
            Thread(target=drain, daemon=True).start()
            page.expose_function("nativeSync", sync)
            yield child
        finally:
            if child.poll() is None:
                child.kill()


def task_window(browser, peer, child, commands):
    """Only fixed fixture controls and screenshots are reachable through this pipe."""
    app = browser.new_page(viewport={"width": 640, "height": 480})
    app.route("**/*", lambda route: route.abort())
    app.set_default_timeout(2000)
    try:
        app.set_content("""
            <style>
            body { margin:0; font:24px/30px sans-serif; color:#203044 }
            header { background:#1254de; color:white; padding:32px }
            main, button { margin:64px } input, button { font:36px/44px sans-serif; padding:12px }
            </style>
            <header>Meeting notes</header>
            <button onclick="this.hidden=true; document.querySelector('main').hidden=false;
                document.querySelector('header').style.background='#dc870d'">Open draft</button>
            <main hidden>Meeting title<br><input aria-label="Title" oninput="
                document.querySelector('header').style.background='#13854c'"></main>""")
        peer.evaluate("() => { window.probeResult.then(r => window.taskResult = r) }")
        expected = ["@waiting", "@editor", "@edited"]
        while not (result := peer.evaluate("() => window.taskResult")):
            if commands.empty():
                peer.wait_for_timeout(10)
                continue
            command, _, payload = commands.get_nowait().partition(" ")
            if not expected or command != expected.pop(0):
                raise RuntimeError("Unexpected fixture command")
            if command == "@editor":
                app.get_by_role("button").click()
            if command == "@edited":
                field = app.get_by_label("Title")
                value = json.loads(payload)
                if value != "项目复盘" or field.input_value():
                    raise RuntimeError("Unexpected task edit")
                field.fill(value)
                if field.input_value() != "项目复盘":
                    raise RuntimeError("Fixture readback failed")
            picture = app.screenshot(type="jpeg", quality=90, caret="hide")
            child.stdin.write("@" + base64.b64encode(picture).decode() + "\n")
            child.stdin.flush()
        if result.get("pass"):
            result["pass"] = result["inputVerified"] = not expected and commands.empty()
        return result
    finally:
        app.close()


def continuation_report(test, result, live, *, second_speech=False, refresh_tools=False, vad="semantic_vad"):
    """Report only known outcomes and counters. Never echo model or browser strings."""
    report = {"peer": "qwen" if live else "local", "test": test, "vad": vad,
              "trigger": "second_speech" if second_speech else "response.create", "refreshTools": refresh_tools}
    classification = result.get("classification")
    kinds = {"old_only", "new_included", "old_and_new", "no_code", "almost_exact", "wrong_code",
             "exact_tool", "exact_text"}
    report["classification"] = classification if isinstance(classification, str) and classification in kinds else "unknown"
    for name in ("lettersOff", "firstToolMs", "requestMs", "followUpMs", "readyMs", "vadStartMs", "vadStopMs",
                 "changedMs", "encodedMs", "receiptMs", "refreshRequestedMs", "toolsUpdatedMs",
                 "secondAudioStartMs", "secondAudioEndMs", "secondVadStartMs", "secondVadStopMs", "secondCommitMs",
                 "refreshEncoded", "encoderWaitMs", "encodedFrames", "decodedFrames", "sentAudioPackets", "receivedAudioPackets"):
        value = result.get(name)
        if type(value) is int and 0 <= value <= (7 if name == "lettersOff" else 1_000_000):
            report[name] = value
    for name in ("secondCall", "closed", "receipt", "freshVideo", "desktopFollowUp", "responseCreate", "secondSpeech"):
        report[name] = result.get(name) is True

    def ordered(*keys):
        return all(key in report for key in keys) and all(report[a] <= report[b] for a, b in zip(keys, keys[1:]))

    refresh = ("refreshRequestedMs", "toolsUpdatedMs") if refresh_tools else ()
    order = ordered("firstToolMs", *refresh, "changedMs", "encodedMs", "receiptMs", "requestMs")
    if not refresh_tools:
        order &= "refreshRequestedMs" not in report and "toolsUpdatedMs" not in report
    order &= result.get("responseCreate") is (not second_speech) and result.get("secondSpeech") is second_speech
    if second_speech:
        order &= ordered("requestMs", "secondAudioStartMs", "secondVadStartMs", "secondVadStopMs", "secondCommitMs")
        order &= ordered("secondAudioStartMs", "secondAudioEndMs")
        if order:
            order &= report["secondAudioEndMs"] - report["secondAudioStartMs"] >= 3500
            order &= max(report["secondCommitMs"], report["secondAudioEndMs"]) <= report["requestMs"] + report.get("followUpMs", 0)
    else:
        order &= not any(k.startswith("second") and k.endswith("Ms") for k in report)
    report["causalOrder"] = order
    error = result.get("error")
    known = {"unexpected_format", "unexpected_speech", "missing_second_vad", "unexpected_update", "refresh_timeout",
             "provider_error", "unbound_response", "unbound_call",
             "unconfirmed_response", "unconfirmed_call", "first_tool_missing", "invalid_text",
             "wrong_first_code", "stale_code", "wrong_fresh_code", "continuation_timeout",
             "timeout", "connection_timeout", "configuration_timeout", "no_ice_candidates", "encoder_stalled",
             "sdp_exchange", "invalid_answer", "channel_closed", "disconnected", "audio_backlog",
             "first_frame_unreadable", "no_pixel_change", "no_outbound_media", "cleanup"}
    if error:
        safe = isinstance(error, str) and (error in known or re.fullmatch(r"http_[0-9]{3}", error))
        report["error"] = error if safe else "probe_failed"
    expected = {"continuation-no-tool": "first_tool_missing", "continuation-stale": "stale_code",
                "continuation-no-second-vad": "missing_second_vad", "continuation-refresh-missing": "refresh_timeout",
                "continuation-silent": "continuation_timeout", "continuation-speech": "unexpected_speech"}.get(test)
    if expected and not live:
        report["pass"] = report["closed"] and not result.get("pass") and report.get("error") == expected
        if report["pass"]:
            report["rejected"] = report.pop("error")
    else:
        tool = report["desktopFollowUp"]
        report["pass"] = bool(not error and result.get("pass") is True and report["closed"] and report["receipt"]
                              and report["freshVideo"] and report.get("refreshEncoded", 0) >= 1
                              and "encoderWaitMs" in report and order
                              and "firstToolMs" in report and "followUpMs" in report
                              and result.get("secondCall") is tool and result.get("desktopFollowUp") is tool
                              and report["classification"] == ("exact_tool" if tool else "exact_text")
                              and (live or tool == (test != "continuation-text")))
    return report


def fixture_audio(wav, digest):
    audio = wav.read_bytes()
    if hashlib.sha256(audio).hexdigest() != digest:
        raise ValueError("Expected the checked-in synthetic " + wav.name)
    with wave.open(io.BytesIO(audio)) as source:
        return base64.b64encode(source.readframes(source.getnframes())).decode()


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--qwen", action="store_true", help="use one paid session instead of loopback")
    mode.add_argument("--qwen-continuation", action="store_true", help="one paid fresh-video continuation probe")
    mode.add_argument("--relay-port", type=int, help="TCP TURN on localhost for offline peers")
    probe = parser.add_mutually_exclusive_group()
    probe.add_argument("--native", action="store_true", help="use the real .NET conversation in loopback")
    probe.add_argument("--native-task", action="store_true", help="rehearse RTC collaboration on a local page")
    probe.add_argument("--native-return", action="store_true", help="rehearse a new voice turn after an RTC task")
    probe.add_argument("--continuation", action="store_true", help="offline fresh-video and rejection checks")
    arm = parser.add_mutually_exclusive_group()
    arm.add_argument("--second-speech", action="store_true", help="replay the fixture on the same audio track instead of response.create")
    arm.add_argument("--refresh-tools", action="store_true", help="wait for an in-band task tool update before the new frame")
    parser.add_argument("--vad", choices=("semantic_vad", "server_vad"), help="continuation detector (default semantic_vad)")
    parser.add_argument("--probe",choices=["ax","pixels","text","baseline","late","post","state","speech","late-speech","stale","state-stale"],help="Run a single observation timing probe")
    args = parser.parse_args()
    if args.probe:
        if args.probe in ("stale","state-stale") and args.qwen_continuation:
            parser.error("Negative controls are local only")
        if not(args.continuation or args.qwen_continuation) or args.second_speech or args.refresh_tools:
            parser.error("Use a single explicit continuation test")
        args.second_speech = args.probe in ("speech","late-speech")
    live = args.qwen or args.qwen_continuation
    task = args.native_task or args.native_return
    native = args.native or task
    if (native or args.continuation) and live:
        parser.error("Local probes require offline loopback")
    if (args.second_speech or args.refresh_tools or args.vad) and not (args.continuation or args.qwen_continuation):
        parser.error("Select --continuation or --qwen-continuation for these controls")
    vad = args.vad or "semantic_vad"
    wav, digest = WAV, DIGEST
    if task:
        wav = WAV.with_name("note-title.wav")
        digest = "5ddca60fcdf0371bb6a3bab0418a957abbef7d693c6c0b7dfad246a8ec381cdc"
    try:
        encoded = fixture_audio(wav, digest)
        followup = fixture_audio(WAV, DIGEST) if args.native_return else None
    except ValueError as error:
        parser.error(str(error))
    # Playwright starts a driver as well as a browser. Neither inherits the key.
    key = os.environ.pop("DASHSCOPE_API_KEY", "")
    base_url = os.environ.pop("DASHSCOPE_BASE_URL", "")
    if live:
        os.environ.pop("DEBUG", None)  # Playwright protocol tracing includes SDP and media.
    try:
        exchange = exchange_once(base_url, key) if live else None
    except ValueError as error:
        parser.error(str(error))
    password = os.environ.pop("RTC_TEST_RELAY", "")
    relay = None
    if args.relay_port is not None:
        if not 1024 <= args.relay_port <= 65535 or not password:
            parser.error("--relay-port requires a local port and RTC_TEST_RELAY")
        relay = {"urls": f"turn:127.0.0.1:{args.relay_port}?transport=tcp",
                 "username": "groundfly", "credential": password}

    # Use the same one-script policy as RtcHost. No live document is fetched.
    script = PRODUCTION.read_text(encoding="utf-8")
    digest = base64.b64encode(hashlib.sha256(script.encode()).digest()).decode()
    headers = {"Content-Security-Policy": f"default-src 'none'; script-src 'sha256-{digest}'; "
               "base-uri 'none'; form-action 'none'; frame-ancestors 'none'; frame-src 'none'; worker-src 'none'",
               "Permissions-Policy": "microphone=(), camera=(), display-capture=()"}
    from playwright.sync_api import sync_playwright
    with sync_playwright() as p:
        browser = p.chromium.launch(
            channel="msedge" if sys.platform == "win32" else None,
            executable_path=shutil.which("chromium") if sys.platform == "linux" else None)
        try:
            tests = ["media"] if args.qwen else [
                "encoder", "pixels", "bad_pixels", "early_pixels", "playback", "unavailable",
                "media", "vp8", "early", "missing", "backlog", "disconnect"]
            if native:
                tests = ["native-return" if args.native_return else "native-task" if task else "native"]
            if args.qwen_continuation or args.continuation:
                if args.second_speech:
                    tests = ["continuation-voice", "continuation-no-second-vad"]
                elif args.refresh_tools:
                    tests = ["continuation-refresh", "continuation-refresh-missing"]
                else:
                    tests = ["continuation"]
                    tests.extend(["continuation-text", "continuation-stale", "continuation-no-tool",
                                  "continuation-silent", "continuation-speech"])
                if live or args.probe:
                    tests = ["continuation-stale"] if args.probe in ("stale","state-stale") else tests[:1]
            for test in tests:
                page = browser.new_page()
                page.route("**/*", lambda route: route.abort())
                page.route("https://peer.groundfly.invalid/", lambda route: route.fulfill(
                    status=200, headers=headers, content_type="text/html", body="<!doctype html><body>"))
                page.goto("https://peer.groundfly.invalid/")
                if exchange:
                    page.expose_function("exchangeOffer", exchange)
                if args.probe:
                    import supplement
                    side,observer=supplement.bind(page,args.probe,base_url,key,live)
                    page.evaluate("(p)=> { window.probePolicy=Object.freeze(p) }",
                                  {"source":args.probe,"beforeMs":4500 if args.probe in ("late","state","late-speech","stale","state-stale") else 0,
                                   "afterMs":4500 if args.probe=="post" else 0,"fact":args.probe in ("state","state-stale")})
                if test.startswith("continuation"):
                    page.evaluate(HERE.joinpath("continuation.js").read_text(encoding="utf-8"))
                window = SimpleQueue() if task else None
                with native_bridge(page, window) if native else nullcontext() as child:
                    page.evaluate(HERE.joinpath("webrtc.js").read_text(encoding="utf-8"),
                                  {"live": live, "wav": encoded, "followup": followup, "relay": relay, "test": test,
                                   "secondSpeech": args.second_speech, "refreshTools": args.refresh_tools, "vad": vad})
                    page.add_script_tag(content=script)
                    result = (task_window(browser, page, child, window) if task
                              else supplement.wait_for_fixture(page,observer) if args.probe and observer else page.evaluate("() => window.probeResult"))
                    if child and result.get("pass"):
                        try:
                            result["pass"] = result["conversation"] = child.wait(timeout=4) == 0
                        except subprocess.TimeoutExpired:
                            result.update({"pass": False, "error": "native_shutdown"})
                page.close()
                if test.startswith("continuation"):
                    counters=result.get("probe", {})
                    result = continuation_report(test, result, live, second_speech=args.second_speech,
                                                 refresh_tools=args.refresh_tools, vad=vad)
                if args.probe:
                    data={k:v for k,v in counters.items() if re.fullmatch(r"(?:commits|starts|responses|sideCorrect|userItems|implicitReplies|fact|exposure|triggerAt|rtcp(?:RttMs|Lost|Reports)|(?:sent|encoded|audio|bytes|keyFrames)AfterChange|(?:first|next)(?:Total|_(?:text|audio|video|image|cached)_tokens))",k)
                          and type(v) is int and 0<=v<100000000}
                    result["probe"]=data
                    result["arm"]=args.probe
                    result["side"]=side
                    result["textFact"]=args.probe in ("state","state-stale","ax","pixels")
                    result["videoOnlyCorrect"]=not result["textFact"] and result.get("freshVideo",False)
                    if not result.get("error") and args.probe not in ("baseline","speech","ax","pixels","text") and (data.get("exposure",0)<4400 or data.get("sentAfterChange",0)<5):
                        result.update({"pass":False,"error":"exposure_too_short"})
                print(json.dumps(result, sort_keys=True), flush=True)
                if not result.get("pass"):
                    return 1
        finally:
            browser.close()
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception:
        if "--qwen-continuation" not in sys.argv:
            raise
        # Playwright exceptions can contain snippets of arguments or SDP.
        print(json.dumps({"pass": False, "error": "probe_runtime"}))
        sys.exit(1)
