# Windows validation

[Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess) · [Realtime trials](voice-trials.md) · [Architecture](architecture.md) · [Earlier measurements](https://github.com/Wimen/groundfly/blob/d01ff8bdc51373a76289b347be54851873321d37/docs/validation.md)

## Groundfly 0.1.0

[Download Windows x64](https://github.com/Wimen/groundfly/releases/download/v0.1.0/Groundfly-0.1.0-win-x64.zip) · [Release](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) · [Source](https://github.com/Wimen/groundfly/commit/c4d7d53609e68845ad6ba112d63956eb320cb8bb) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/49970265331)

The release contains a self-contained Windows x64 executable, `START.txt`, `SHA256SUMS.txt` and `NOTICES.txt`. No separate runtime is needed. The executable is unsigned. A matching SHA-256 identifies this build. It does not certify a publisher.

| File | SHA-256 |
| --- | --- |
| Groundfly-0.1.0-win-x64.zip | `b67bb1587755ea19def3d3ba5474d4367ed05822b6fc542ee52fdff52cf22c33` |
| Groundfly.exe | `aab094774cca897dfdf4e7576b6c6067ece7e9249c91471d6375a77648bdc47a` |

To verify both files in PowerShell 7, put the ZIP and its extracted folder in the current directory. Use the folder name below or adjust the path.

~~~powershell
$zip = 'Groundfly-0.1.0-win-x64.zip'
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne 'b67bb1587755ea19def3d3ba5474d4367ed05822b6fc542ee52fdff52cf22c33') { throw 'Wrong ZIP' }
$folder = 'Groundfly-0.1.0-win-x64'
if ((Get-FileHash (Join-Path $folder 'Groundfly.exe') -Algorithm SHA256).Hash -ne 'aab094774cca897dfdf4e7576b6c6067ece7e9249c91471d6375a77648bdc47a') { throw 'Wrong EXE' }
~~~

The [verification script](../scripts/verify-windows.ps1) also checks the PE header, product name, version, full revision, package manifest and Authenticode result. From a trusted checkout, pass `-Folder`, `-ExpectedSha256` with the **executable** digest, `-Commit c4d7d53609e68845ad6ba112d63956eb320cb8bb` and `-AllowUnsignedRelease`. The default requires a valid signature.

### Windows acceptance

- The hosted runner ran 925 Core checks, 14 comparison tests and the MOSS usage examples. The Core tests also ran against the assembly extracted from this ZIP.
- Windows detected the resident dock **1486 ms** after launching the packaged executable without test flags. The test polls every 100 ms. The application closed normally. The packaged UI test exercised setup, sharing, cancellation, Notepad and returning to standby.
- Full-desktop replay withdrew the old preview **70 ms** after an application switch. Changing tabs in the same window required a fresh request. A delayed response after F8 produced no edit. A simulated provider overlap left a retry notice without stealing the keyboard.
- [Native rendering](../tests/Groundfly.Windows.Tests/DrawingSessionTests.cs) edited the same screen note and kept it cleared after F8. [Guidance](../tests/Groundfly.Windows.Tests/SpokenVision.cs) accepted only four display operations. Target movement and replacement were tested with scripted provider events.
- The runner had one display. The test for moving between physical monitors with different scaling was skipped. The rendering tests covered 100% and 150% scaling.
- [Initial failure](https://github.com/Wimen/groundfly/actions/runs/49961433968/job/154008365824) included a stale test schema, a foreground case and a final audio packet 127 ms late. The audio limits stayed at 240 ms peak and 120 ms final. The diagnostic now reports the final block separately. A single passing run cannot rule out host scheduling delays.
- [A full-desktop trace](https://github.com/Wimen/groundfly/actions/runs/49969154774/job/154022846333) isolated a blinking 1 × 18 pixel caret. [Follow-up checks](https://github.com/Wimen/groundfly/actions/runs/49969861937/job/154025178988) wrote to the empty foreground editor without a confirmation. The change applies only to a small, solid, black native EDIT caret on flat white in the capture copy. The visible cursor and keyboard focus are untouched. [A changed digit](../tests/Groundfly.Windows.Tests/ScreenCaptureTests.cs) still requires review.

### Voice on Windows

[Edge to Notepad, 25 seconds](v0.1.0/Edge-Notepad-Native.mp4) · [Four edits, 22 seconds](v0.1.0/Notepad-Native.mp4) · [Edge job](https://github.com/Wimen/groundfly/actions/runs/49970317674/job/154026687204) · [Editing job](https://github.com/Wimen/groundfly/actions/runs/49970321635/job/154026699594)

Each session used one live Qwen 3.8 connection with the default detector and four synthetic Mandarin requests. No step needed a click to confirm. Both tests ran the Windows client through the integration harness at the release revision. The packaged launch and UI checks ran separately. The tests uploaded checked app surfaces only. Normal desktop sharing includes all displays.

Times below are milliseconds from the end of the phrase. Connection setup is excluded. The first proposal drew an arrow without changing the app. For each of the other seven requests, Windows or an independent browser observer verified the result.

| Task | Proposal | Visible arrow or preview | Verified result |
| --- | ---: | ---: | ---: |
| Mark H8 in Edge | 1,469 | 1,753 | Arrow only |
| Place the first stone at H8 | 1,914 | 2,116 | 3,031 |
| Bring Notepad forward | 1,439 | 1,460 | 1,991 |
| Type the opening heading | 1,457 | 1,630 | 2,165 |
| Write a new title | 1,815 | 2,003 | 2,553 |
| Add a line | 1,397 | 1,558 | 2,070 |
| Replace a time | 1,619 | 1,763 | 2,270 |
| Append a reminder | 1,357 | 1,533 | 2,092 |

In the [correction trial](https://github.com/Wimen/groundfly/actions/runs/49970500890/job/154027308715) a continuous 150 Hz tone played at −35.9 dBFS RMS. Permission to send the old title ended 170 ms after the second clip began, 49 ms from its first audible block and before the second server speech event. The field was still blank. The replacement appeared in preview after 1,525 ms and passed readback after 2,212 ms. Only one edit reached the application. Qwen reported 11,454, 13,011 and 5,814 tokens for the three sessions.

The recorder captured 480 samples of Edge and Notepad and 599 of the separate editing session. The real bar and markers were composited at their measured positions. The recorder kept the last unobscured Edge image behind Notepad. The videos preserve the speaker offsets and waiting time. The 1080p editions add a Mandarin sidebar. Neither video is a recording of the entire desktop.

These trials cover a small set of tasks. They cannot predict a physical microphone, varied accents, mixed-DPI hardware, consumer Windows 11 Notepad variants or arbitrary Office documents. The live results apply to Qwen. MOSS still requires approval per edit.

## Earlier development tests

The older preview numbers below identify internal test records. Groundfly 0.1.0 is the first distribution release.

## 0.4.0-preview.6

[Source](https://github.com/Wimen/groundfly/commit/74d08f4ab3b8748c215fcea36ed2d96a581df42d) passed 923 Core checks. Its first hosted desktop verification exposed the issues described above. The [Edge and Notepad trial](https://github.com/Wimen/groundfly/actions/runs/49964900026) and [correction over a steady tone](https://github.com/Wimen/groundfly/actions/runs/49965913879) passed with live Qwen. These measurements are separate from the release runs.

## 0.4.0-preview.5

| Revision | What ran | What it establishes |
| --- | --- | --- |
| [`bbf2421`](https://github.com/Wimen/groundfly/commit/bbf2421812a9640f19ae5e3169d63aaf33392dad) | [Windows job](https://github.com/Wimen/groundfly/actions/runs/49884032228/job/153727028520) | 730 core checks, 14 comparison tests, packaged startup and real Notepad readback. Two synthetic corrections used a scripted provider. In quiet and over a continuous hum, the client withdrew the first preview before the second speech notification and entered only the revised title. |
| Same earlier revision | [Edge job](https://github.com/Wimen/groundfly/actions/runs/49884032228/job/153727028149) | The public Gomoku page and Notepad ran with local commands and scripted responses. The four-turn replay pointed at H8, played there, switched windows and wrote text. No provider key was used. |
| [`4e2c0b6`](https://github.com/Wimen/groundfly/commit/4e2c0b672e78c27ff1d063bc47a9dc6538a08d29) | Local Release build and Windows package | The solution compiled without warnings. All 743 core checks passed twice, once against the build output and once using the assembly extracted from the packaged EXE. All 14 comparison tests passed. The [requested Windows run](https://github.com/Wimen/groundfly/actions/runs/49887464368) stopped before any job step ran. |

[Main commit `b34b4b1`](https://github.com/Wimen/groundfly/commit/b34b4b1fee1bec627e65dda5d0f9e87f6e881d97) has the same application, tests, scripts and workflow files as `4e2c0b6`. Its [push job](https://github.com/Wimen/groundfly/actions/runs/49892100393) also stopped before the first step. The new [replay program](measure-preview.cs) produced the same counts on a clean checkout and on the extracted assembly.

The [changes since the earlier run](https://github.com/Wimen/groundfly/compare/bbf2421812a9640f19ae5e3169d63aaf33392dad...4e2c0b672e78c27ff1d063bc47a9dc6538a08d29) affect how Qwen and MOSS handle speech events that arrive after cancellation. They also add a [Windows regression case](../tests/Groundfly.Windows.Tests/DelayedFocusTests.cs). The Windows client source was unchanged. The earlier package bundled .NET 10.0.15 and this one bundles .NET 10.0.16. Both contain the same 391 component names. The ZIP was downloaded again from its separate private branch and checked against the local SHA-256.

## 0.4.0-preview.4

### Fourth preview

[Source 84e5d60](https://github.com/Wimen/groundfly/commit/84e5d60e4c1a1b18a2edfd5f2247de7692090932) · [Windows build](https://github.com/Wimen/groundfly/actions/runs/49874517322) · [Four-turn performance and failures](qwen-continuation.md)

The [Windows candidate](https://github.com/Wimen/groundfly/actions/runs/49872311419/job/153685553834) exercised the foreground input path, offline corrections, native controls, WPF layout and a packaged launch. The [browser job](https://github.com/Wimen/groundfly/actions/runs/49872311419/job/153685554316) verified a local game on the live website and voice-event replays in Edge and Notepad. These jobs use no model keys. The separate live model runs use synthetic Mandarin speech and only the verified test windows.

The main build completed 691 core checks, 14 measurement tests and the MOSS usage examples. The mixed-DPI hardware transition requires physical displays with different scaling and was skipped. Simulated placement checks include negative screen coordinates and different scale factors. The run does not prove microphone quality on a laptop, consumer Windows 11 Notepad compatibility or operation in desktop Word or Excel.

### What the recordings establish

[Four edits](Groundfly-Notepad-Native.mp4) use one previously blank Notepad document. [A second session](Groundfly-Edge-Notepad-Native.mp4) crosses from a public Gomoku board to Notepad. Both use real Qwen tool proposals in the desktop test harness. [The report](qwen-continuation.md) separates unrecorded controls, failed attempts and results on the earlier builds.

### Earlier recordings

[The 26-second handoff](Groundfly-Handoff-Native.mp4) follows one Qwen connection from a real website into classic Notepad. The [captioned version](Groundfly-Handoff.mp4) uses the same timeline. The [six-session report](qwen-handoff.md) gives per-turn measurements, the scope of the synthetic media and a second run without recording.

[The 29.7-second Qwen recording](Groundfly-Qwen-Windows.mp4) shows actual model responses to synthetic speech. The [run log and timestamps](qwen-desktop.md) include all eight attempts behind those examples. The [animated meeting preview](qwen-meeting.gif) shows the original timing from 1.40 s until the state readback and stops before the scripted Preview button check.

[Watch the 47.5-second walkthrough](Groundfly-Windows.mp4) or inspect each capture separately. The chapters start at 0:00, 0:13.25 and 0:29.97. The [recording run](https://github.com/Wimen/groundfly/actions/runs/49772447909) produced 357 meeting frames, 486 desktop frames and 398 browser frames, with zero dropped samples reported by the recorder. The longest gaps were 92, 82 and 103 ms. Those three fixtures passed. The same run missed an unrelated popup marker at its 1,550 ms traversal limit. The export preserves the source timestamps. Repeated video frames fill the intervals between samples. The meeting track uses the original WAV aligned to its capture offset.

| Recording | Input | Verification |
| --- | --- | --- |
| [Meeting](demo.mp4) · [short preview](demo.gif) | Synthetic Mandarin speech and scripted service events in a continuous session. | A read-only outline, a field edit and a checkbox change in a separate WPF process. This clip cannot measure cloud latency. |
| [Notepad and a second app](notepad.mp4) · [three labels](groundfly-windows.png) | Local commands entered by a test script in the packaged app on a hosted Windows desktop. | The first proposed time is withdrawn. The new text is read back in the system Notepad. Another application receives three labels and no edits. An explicit command returns to Notepad. |
| [Edge and a public Gomoku board](gomoku.mp4) | Local commands, a new browser profile and same-device play on [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/). | Two arrows, a withdrawn move, ten accepted moves and refusal of an occupied cell. [An independent observer](../tests/browser/gomoku.py) checks the page history. The [desktop driver](../tests/Groundfly.Windows.Tests/BrowserTests.cs) uses the real board and native input. |

The earlier [66-second walkthrough](https://github.com/Wimen/groundfly/blob/ca18cf2f47160e06894b734f80dc455f691186d7/docs/Groundfly-Windows.mp4) and [paired Qwen and MOSS recording](model-comparison.mp4) used earlier builds and different confirmation timings. [Earlier timings](realtime-comparison.md) preserve their original protocol.

### Reproducible Windows evidence

The [third preview browser check](https://github.com/Wimen/groundfly/actions/runs/49801097774/job/153433178439) played ten moves, pointed and played in a two-turn replay, then followed four requests into Notepad. The [recorded rehearsal](https://github.com/Wimen/groundfly/actions/runs/49801056962/job/153433036972) repeated the last task on another hosted desktop. Both used simulated model events. The maximum duration error across the four synthetic phrases was 15 ms and 60 ms respectively.

An [earlier recording](https://github.com/Wimen/groundfly/actions/runs/49799850970) passed application checks despite replaying a 3.2-second clip in under a second after a dispatcher stall. Exclude it from timing comparisons. Each utterance now starts its own pacing clock, with the recorder yielding to input and application work. The [handoff and draft tests](../tests/Groundfly.Windows.Tests/VerifiedExchange.cs) check the timing of capture and transport separately. Either a final-block deviation over 120 ms or a 40 ms block missing its scheduled start by over 240 ms fails the test. The offline draft rehearsal briefly occupies the WPF thread for 29–43 ms per simulated draw, matching the software rendering times seen on a hosted Windows run. Live tests never inject those delays. These limits measure the replay before network transit. They give no estimate of the physical microphone or server latency.

The [first preview candidate](https://github.com/Wimen/groundfly/actions/runs/49776837100) passed the Windows suite and the independent Edge game check. Its [Windows log](https://github.com/Wimen/groundfly/actions/runs/49776837100/job/153349546944) includes 559 cross-platform checks, a verified WinForms edit and checkbox change, a lost-peer simulation with no second toggle, and a no-caption Notepad replay. Three partial instructions located the intended popup control in 647, 655 and 621 ms. Packaging for distribution uses the subsequent successful push build on `main`.

The [second preview candidate](https://github.com/Wimen/groundfly/actions/runs/49785799524/job/153380396883) covered four board arrows, a cancelled move, a refusal to play white first and ten verified moves. In a second Edge match the same voice connection pointed at H8, left the board empty, then played one black stone at H8. The browser history showed exactly one move. These two spoken phrases used **replayed model events**. The second phrase named the center again. This check does not establish pronoun resolution or playing strength.

The [desktop follow run](https://github.com/Wimen/groundfly/actions/runs/49787878949/job/153387582154) passed 595 core checks. Two missing foreground reads did not inherit a speech target. A live change of foreground application withdrew the old preview in 66 ms in that run. The packaged app verified a Notepad edit and switched back automatically after a manual app change. Its [Edge run](https://github.com/Wimen/groundfly/actions/runs/49787878949/job/153387582773) also passed both board checks using local commands and replayed replies.

Earlier development runs below preserve both successes and failed checks.

- **Browser.** Across [40 local moves](board-timings.csv) on four development builds the median command-to-readback time was 1,205 ms. The nearest-rank 95th percentile was 1,350 ms. The [fourth run](https://github.com/Wimen/groundfly/actions/runs/49776837100/job/153349546428) again verified exactly ten dispatches without a confirmation prompt. All four exercised the same ten coordinates, so the results measure repeatability on one supported site. [First direct run](https://github.com/Wimen/groundfly/actions/runs/49763518941) and [repeat](https://github.com/Wimen/groundfly/actions/runs/49766531450) each verified `H8 I8 G7 I9 I7 H7 J6 G9 H6 G6` with ten dispatches and no confirmation prompts. In the [recorded run](https://github.com/Wimen/groundfly/actions/runs/49772447909/job/153334398822), G7 and H8 arrows took 504 and 318 ms. Each accepted move took 1,063–1,281 ms from the start of the local command to Groundfly's readback. This includes a 135 ms harness pause and the 430 ms preview. The independent checks follow that clock. No model chose the ten moves.
- **Interruption and app changes.** [Hosted replay](https://github.com/Wimen/groundfly/actions/runs/49769092138) withdrew pending actions, switched to a new Notepad process, verified new pixels and completed a subsequent edit with Notepad retaining focus. A separate no-caption test verified one proposal, no approvals, one dispatch and one successful receipt in a new blank document. That development run also exposed a failure resolving a spoken ordinal and an audio backlog during recording. [Control selection](../tests/Groundfly.Windows.Tests/ControlSnapshotTests.cs) and [audio scheduling](../tests/Groundfly.Tests/FrameTimingTests.cs) have dedicated regression checks.
- **Crowded applications.** [Popup test](https://github.com/Wimen/groundfly/actions/runs/49774452191/job/153341276166) found the two eligible “保存” controls among 200 background buttons. The scoped query visited eight nodes in 639 ms, compared with 211 nodes in 961 ms for the full control table. Three early markers matched the intended control. That run also found a separate checkbox whose application had changed despite an uncertain receipt. [The follow-up check](../tests/Groundfly.Windows.Tests/DesktopDispatchTests.cs) simulates a lost automation peer and verifies that recovery never toggles twice.
- **Window capture.** A [dedicated comparison](https://github.com/Wimen/groundfly/actions/runs/49772447909/job/153334398281) read 20 of 20 digits with each method, including ten updates under another window. On that host, PrintWindow took 77.94 ms for its first verified image and 47.89 ms median from subsequent update submission to readback. Windows Graphics Capture took 346.33 ms and 21.45 ms respectively. The [standalone probe](../tests/Groundfly.Capture.Probe) does not change the shipping capture path. The result applies to this test window at 96 DPI.

## Offline checks

Use .NET 10, PowerShell 7 and Python 3 on an interactive Windows x64 desktop. Leave the test windows in the foreground and avoid moving the pointer. [The script](../scripts/test-windows.ps1) publishes the self-contained build under `artifacts/app`. The first command below runs the platform-independent suite alone.

```powershell
dotnet run --project tests/Groundfly.Tests -c Release
./scripts/test-windows.ps1
```

| Suite | Main assertions |
| --- | --- |
| `Groundfly.Tests` | Grammar, bounded plans, tool identity, interruption, provisional labels, PCM scheduling, delayed frames, codecs, task revisions, acknowledgments and partial outcomes. |
| `--offline`, `--correction`, `--chart-workspace` | Chart pixels, a revised color, numeric edits, simulated Excel interop and detachment after cancellation. |
| `--dispatch-checks` | Delayed lookup with a changed or missing input timestamp, a retired screen revision, cancellation before and after dispatch, a fresh manual action, checkbox readback and partial key delivery. Uses fake input and a simulated clock. |
| `--window-task-checks` | Rendering and restyling annotations, synthetic client geometry, scope and consent for both providers, changed pixels, search results, key fallbacks and narrow layouts. No window needs to be shown. |
| `--window-task-images` | A separate WPF form chooses a color after the first transition. Three client JPEGs go to a scripted planner. UI Automation reads the newly visible field. The form changes its own state. |
| `--window-task` | On an interactive desktop the same fixture requires two confirmations and two native dispatches. Changing the pixels and changing only the title during approval must each prevent a third dispatch. This also runs in the hosted offline suite. |
| `--desktop` | A separate WinForms app, focus, native input, ambiguous controls, old approvals, busy providers and verified results. |
| `--speech-vision`, `--speech-move`, `--speech-switch` | A randomly named target, movement and a change in which control is blue. The last case changes a visual target within one window. |
| `--day`, `--guide` | Schedule and quantity changes, read-only marks, collision checks, fresh lookups, provisional labels without captions and retirement after corrections. |
| `--practice`, `--dual`, `--redirect`, `--redirect-twice`, `--cancel-plan` | Simulated provider calls, corrections before approval, the final text, the checkbox, optional review and F8 without dropping the connection. |
| Hosted desktop runs | The default packaged launcher, persistent floating control, foreground changes, real Notepad, the voice replay, the exact executable digest and `--notepad-voice`. |

The [Windows workflow](../.github/workflows/windows.yml) has three optional checks on a hosted desktop. The default push job avoids the public site. None of these checks uses a model key.

- `browser` runs the public same-device game in Edge, a two-turn voice replay and a four-turn replay across Edge and Notepad. The site needs network access.
- `handoff_only` runs the four-turn replay and records its test windows. An [earlier run with differently sized windows](https://github.com/Wimen/groundfly/actions/runs/49795935742) exposed a stale bounds check. The [fixed run](https://github.com/Wimen/groundfly/actions/runs/49796713756/job/153417988515) verified four receipts and three dispatches without a confirmation. The first arrow made no move. See [how we fixed the issue](open-skydive.md#what-happens-when-windows-changes-focus-mid-sentence).
- `capture_probe` measures Windows Graphics Capture on a dedicated test window.

### Reproduce the window task tests

Use a source build of this branch. The v0.1.0 release measurements above apply to the published build. These tests use scripted replies and synthetic data. The last command needs an unlocked interactive Windows desktop. Keep the test bar in the foreground.

```powershell
dotnet run --project tests/Groundfly.Tests -c Release
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --dispatch-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-images
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task
```

[Protocol tests](../tests/Groundfly.Tests/WindowTaskTests.cs) replay Qwen and MOSS tools, including a randomly named field that first appears after a verified change. [Windows checks](../tests/Groundfly.Windows.Tests/WindowTaskChecks.cs) cover consent and stale targets. The [cross-process fixture](../tests/Groundfly.Windows.Tests/WindowTaskScenario.cs) reports the actual checkbox count, edit count and whether the other field stayed empty. Only the interactive test exercises the native dispatch path. The last two approvals must stop without a write. The fixture checks that the second change affects only the title and leaves the client JPEG unchanged. These tests make no claims about live model accuracy.

## Four-turn voice checks

See [continuous editing](desktop-editing.md) for the exact spoken phrases and log measurements. The `draft` test expects a verified dispatch on all four turns. The `handoff` test requires a read-only guide in Edge followed by one stone, one foreground transfer and one verified entry in Notepad. Both start with an offline rehearsal. The independent browser check reads the public site's visible move list.

## Optional live checks

The [Qwen workflow](../.github/workflows/voice.yml) and the [comparison workflow](../.github/workflows/compare.yml) require manual dispatch on `main` and billing consent. Use the relevant repository secret, `DASHSCOPE_API_KEY` or `MOSS_API_KEY`. The optional `DASHSCOPE_BASE_URL` variable selects the dedicated Beijing endpoint. No workspace ID is needed. Optional decision review requires the dedicated endpoint and DashScope key even when MOSS handles speech.

| Comparison scenario | Live input and required result |
| --- | --- |
| `notepad` | One Qwen utterance and an isolated blank Notepad client. One verified insertion and receipt, without a manual confirmation or additional caption service. |
| `draft` | Dictate a title and a new line, replace the last segment, then append a suffix. Require one verified dispatch per turn, four receipts, no approvals and a stable stop position in this fixture. |
| `pause` | Add 280 ms of quiet at a clause boundary in the meeting request. Require one server start and commit, two edits, one receipt and no premature preview. |
| `direct` | Qwen hears the meeting instruction. Require both edits to verify with the normal short previews, no manual approvals and no decision review. |
| `gomoku` | Two Qwen requests using a cropped empty board and two synthetic phrases. First point to the center without clicking. Then place a single stone and verify the page history. A local game check runs before using the key. |
| `board-conversation` | The same two Qwen phrases in one connection. Verify an arrow, an empty page history, then one black stone, one dispatch and the Pointed and Done receipts. An offline two-turn rehearsal runs before using the provider. |
| `handoff` | One Qwen connection and four spoken requests across Edge and a fresh system Notepad. Verify a center arrow, a black stone, a unique foreground switch and a note. The observer checks web history before the switch. The driver checks the destination and exact editor text. Only checked game crops and a blank editor client may be uploaded. |
| `meeting`, `dual` | Verify the title, checkbox and rendered preview. Manual confirmation is simulated. The dual case adds up to four Bailian review calls per provider. |
| `redirect`, `repeat` | One or two spoken corrections before approval. Only the final title may be written. |
| `vision`, `move`, `switch` | Read a randomized visual label, follow a moving target or find a new blue control while speech is in progress. Check the visible marker and zero edits. |
| `guide` | A typed request and an image. Require three labels and zero writes. |

The first seven scenarios require Qwen. For `meeting`, `direct`, `pause`, `redirect` and `repeat`, an optional `qwen_vad` experiment compares [speech detection](https://help.aliyun.com/zh/model-studio/client-events) on the same synthetic fixture. Each dispatch uses just one detector. The shipping detector in continuous Qwen 3.8 desktop sessions requests `semantic_vad_ec` with 680 ms of end silence. Choose `semantic` for the [earlier default](qwen-corrections.md), `semantic_ec` for the same detector without an explicit silence duration or `server` to try `server_vad`. This setting only affects the requested comparison.

A paired run uses the providers in sequence. It can still attempt the second service after a first-service failure. Check [provider availability and earlier failures](voice-trials.md) before choosing it. The browser job saves a screenshot of the verified public board. With `record_fixture`, supported tasks can additionally save frames of the designated meeting or Notepad client, or the two test windows for `handoff`. The recorder adds the test bar and markers at their measured positions. The recording contains no full-desktop capture. The `verified-handoff` artifact contains timestamped PNGs and audio offsets for the four fixed WAVs. It is retained for three days. Text logs report fixed event names, counters, per-response token usage where available, timing and error categories. Negative token counts indicate that the service omitted the field. A socket write time cannot establish which image a model saw.

Fifteen [WAV fixtures](../tests/Groundfly.Windows.Tests) use offline [MeloTTS](https://huggingface.co/csukuangfj/vits-melo-tts-zh_en) synthesis through sherpa-onnx and 16 kHz mono PCM. The fixture loader checks hashes before playback. The files stay outside the distributed app.

## Manual acceptance on a Windows PC

1. Launch the app as a standard user. Open a blank unsaved note. Press **Ctrl+Alt+G**, type `输入 项目复盘` and press **Enter**. Check the four characters. Use **Shift+Enter** for a manual preview. Change a pending command and confirm the old text never appears.
2. Open a second app. Try `切回记事本`. During a desktop voice share, change apps again before an edit begins. The old mark should disappear. **F8** skips an utterance. **Esc** stops the share. Check any action already sent to Windows.
3. For the [three-label request in Chinese](../README.zh-CN.md#在真实应用里试试), launch `.\Groundfly.exe --practice` in addition to the normal floating control. Verify that the labels avoid the controls and the app stays unchanged.
4. On a PC with Microsoft Simplified Chinese Speech Recognition, hold **F9** in the focused command field. Check the transcribed text, release behavior and handling of background noise. This local feature requires an installed recognizer.
5. Repeat across DPI settings and monitor layouts. Check caption legibility, keyboard focus, hotkeys and recovery after a microphone change.

Hosted runs cover Windows Server with synthetic audio. A physical microphone, acoustic interruption, a consumer Windows desktop, mixed-DPI hardware, Word and installed Excel still need device-specific testing.

### Additional examples

Run `.\Groundfly.exe --day` for the [calendar and grocery example](day.mp4). The [Skydive film](https://player.vimeo.com/video/1255049710?h=7dc4f241f3) inspired the tasks. A typeset recipe stands in for the camera. Nothing is purchased.

Run `.\Groundfly.exe --examples` for the developer examples, including the [chart](chart.gif) and [editable Excel export](editable-chart.xlsx). On a PC with Excel, choose **图表与 Excel**, then **联动 Excel**. Create the unsaved sample and try `C7=280`, `C7=260`, `改成柱状图，图例放到底部` and `保留柱状图，图例移到右边`. Check C7, C12, the chart and the legend. Use **结束联动** before saving. The example cannot attach to an existing workbook.

## Packaging a release

Leave the two optional numeric IDs blank to build and test. To retain a verified package beyond artifact expiry, supply an existing private draft ID and a successful Windows source run ID. The attachment job checks the repository, workflow, commit, tag, version in START.txt, ZIP digest, file names and executable checksum. It cannot publish a release or replace an asset. It is the only Windows job with release write permission.
