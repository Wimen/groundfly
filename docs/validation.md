# Windows validation

[Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess) · [Realtime trials](voice-trials.md) · [Architecture](architecture.md) · [0.3 archive](https://github.com/Wimen/groundfly/blob/d01ff8bdc51373a76289b347be54851873321d37/docs/validation.md)

## 0.4.0-preview.6

[Download the Windows x64 test build](https://github.com/Wimen/groundfly/raw/refs/heads/groundfly/preview-6-win-x64/Groundfly-0.4.0-preview.6-win-x64.zip) · [ZIP and executable digests](https://github.com/Wimen/groundfly/tree/groundfly/preview-6-win-x64#checksums) · [Previous Windows demo](#040-preview4)

This unsigned, self-contained package targets Windows x64. It was built on Linux. The recording at the top of the README uses preview 4. **Windows startup, WPF rendering, microphone behavior and real provider latency are unverified for this exact package.**

| Check | Result |
| --- | --- |
| Release build | The solution compiled without warnings or errors. |
| Core and protocol tests | 923 checks passed. [Eight consecutive turns](../tests/Groundfly.Tests/LiveDrawingTests.cs) through each adapter covered a note, its edits, clearing, a two-control guide and a numbered caption change. Both transports used scripted events. |
| Interruption | The [production dispatch gate](../src/Groundfly.Windows/DesktopDispatch.cs) ran with a simulated native call. During a delayed lookup, two foreground revisions retired the original action. The [test](../tests/Groundfly.Tests/LiveIntentTests.cs) counted zero old calls, one valid call after a fresh observation and zero duplicate calls. [MOSS first-turn tests](../tests/Groundfly.Tests/MossFocusTests.cs) covered late speech events, ambiguous sounds and pressing F8 before the server responded. |
| Model comparison tools | All 14 comparison tests and the MOSS usage examples passed. No provider credits were consumed for these checks. |
| Windows cases awaiting execution | [Live note editing](../tests/Groundfly.Windows.Tests/DrawingSessionTests.cs), [rendering at 150%](../tests/Groundfly.Windows.Tests/MarkStyleTests.cs), [switching applications](../tests/Groundfly.Windows.Tests/DesktopFollowTests.cs) and [replacing a tab](../tests/Groundfly.Windows.Tests/ForegroundGuardTests.cs) compiled. |

To check the download, compare both SHA-256 values with the [separate build record](https://github.com/Wimen/groundfly/tree/groundfly/preview-6-win-x64#checksums). The record includes the full source revision embedded in the executable. Run [verify-windows.ps1](../scripts/verify-windows.ps1) with the folder, executable digest, revision and `-AllowUnsignedPreview` if using PowerShell 7.

For a quick manual check, open a blank document. Type `screen note Ready`, `mark larger`, `mark red`, `mark bottom_left` and `mark clear` in the bar. The note should change on screen while the document stays blank. Then start a voice share in guidance mode. Ask to display a note and revise its text. Press F8 and ask for another color. The cleared note should stay gone.

## 0.4.0-preview.5

[Download test ZIP](https://github.com/Wimen/groundfly/raw/4107d89bb08bd13e7a0f04e4ecb6b35d5f9cc2ba/Groundfly-0.4.0-preview.5-win-x64.zip) · [GitHub file page](https://github.com/Wimen/groundfly/blob/4107d89bb08bd13e7a0f04e4ecb6b35d5f9cc2ba/Groundfly-0.4.0-preview.5-win-x64.zip) · [Verify the package](#verify-the-test-build) · [Local speech measurements](microphone-interruptions.md)

**For a live presentation, use [preview 4](#040-preview4).** The test ZIP above was built for Windows x64 on Linux. Its core tests passed. Windows startup, the new F8 case and real model tests are pending for this exact package. Sign in with repository access to download this file. The [private drafts](https://github.com/Wimen/groundfly/releases) require write access.

| Revision | What ran | What it establishes |
| --- | --- | --- |
| [`bbf2421`](https://github.com/Wimen/groundfly/commit/bbf2421812a9640f19ae5e3169d63aaf33392dad) | [Windows job](https://github.com/Wimen/groundfly/actions/runs/49884032228/job/153727028520) | 730 core checks, 14 comparison tests, packaged startup and real Notepad readback. Two synthetic corrections used a scripted provider. In quiet and over a continuous hum, the client withdrew the first preview before the second speech notification and entered only the revised title. |
| Same earlier revision | [Edge job](https://github.com/Wimen/groundfly/actions/runs/49884032228/job/153727028149) | The public Gomoku page and Notepad ran with local commands and scripted responses. The four-turn replay pointed at H8, played there, switched windows and wrote text. No provider key was used. |
| [`4e2c0b6`](https://github.com/Wimen/groundfly/commit/4e2c0b672e78c27ff1d063bc47a9dc6538a08d29) | Local Release build and [Windows package](https://github.com/Wimen/groundfly/blob/4107d89bb08bd13e7a0f04e4ecb6b35d5f9cc2ba/Groundfly-0.4.0-preview.5-win-x64.zip) | The solution compiled without warnings. All 743 core checks passed twice, once against the build output and once using the assembly extracted from the packaged EXE. All 14 comparison tests passed. The [requested Windows run](https://github.com/Wimen/groundfly/actions/runs/49887464368) stopped before any job step ran. |

[Main commit `b34b4b1`](https://github.com/Wimen/groundfly/commit/b34b4b1fee1bec627e65dda5d0f9e87f6e881d97) has the same application, tests, scripts and workflow files as `4e2c0b6`. Its [push job](https://github.com/Wimen/groundfly/actions/runs/49892100393) also stopped before the first step. The new [replay program](measure-preview.cs) produced the same counts on a clean checkout and on the extracted assembly.

The [changes since the earlier run](https://github.com/Wimen/groundfly/compare/bbf2421812a9640f19ae5e3169d63aaf33392dad...4e2c0b672e78c27ff1d063bc47a9dc6538a08d29) affect how Qwen and MOSS handle speech events that arrive after cancellation. They also add a [Windows regression case](../tests/Groundfly.Windows.Tests/DelayedFocusTests.cs). The Windows client source was unchanged. The earlier package bundled .NET 10.0.15 and this one bundles .NET 10.0.16. Both contain the same 391 component names. The ZIP was downloaded again from its separate private branch and checked against the local SHA-256.

### Verify the test build

| File | SHA-256 |
| --- | --- |
| `Groundfly-0.4.0-preview.5-win-x64.zip` | `9e8d92ced081f0b84a0c931e26edde980875551825725e1d1cf921f63a3f4199` |
| `Groundfly.exe` | `abff8496751b056141e0385d9ebd37eeb530e7d615ead446948d8f00437adb26` |

The x64 preview is unsigned. Extract it first. From a trusted checkout, use PowerShell 7 and adjust the folder to match your machine.

```powershell
$exeHash = 'abff8496751b056141e0385d9ebd37eeb530e7d615ead446948d8f00437adb26'
$revision = '4e2c0b672e78c27ff1d063bc47a9dc6538a08d29'
./scripts/verify-windows.ps1 -Folder "C:\Groundfly" -ExpectedSha256 $exeHash -Commit $revision -AllowUnsignedPreview
```

## 0.4.0-preview.4

[Download the verified Windows x64 archive](https://github.com/Wimen/groundfly/releases/download/untagged-8724dacc52ed160da087/Groundfly-0.4.0-preview.4-win-x64.zip) from the [private draft](https://github.com/Wimen/groundfly/releases/tag/untagged-8724dacc52ed160da087) with repository write access. This archive was built from [`84e5d60`](https://github.com/Wimen/groundfly/commit/84e5d60e4c1a1b18a2edfd5f2247de7692090932). A later build of `main` may contain the same source files with a different revision embedded in the binary. Use the hashes for the build you downloaded. The [private release drafts](https://github.com/Wimen/groundfly/releases) also list the exact source run and SHA-256 values for the archived builds. Each ZIP contains `Groundfly.exe`, `START.txt`, `SHA256SUMS.txt` and `NOTICES.txt`. The build is self-contained for Windows x64 and unsigned. Check the executable from the extracted directory in PowerShell.

```powershell
$expected = ((Get-Content -LiteralPath .\SHA256SUMS.txt -Raw) -split '\s+')[0]
if ((Get-FileHash -LiteralPath .\Groundfly.exe -Algorithm SHA256).Hash -ne $expected) {
    throw "Executable checksum mismatch"
}
.\Groundfly.exe
```

To compare the executable against an independent release entry, run the [verification script](../scripts/verify-windows.ps1) from a trusted checkout in PowerShell 7 on Windows. Use the **executable** hash from the release entry or the Windows build log. The ZIP has a different hash.

```powershell
# For the archive linked above
$publishedExeHash = "59b0c43562980cb6d0174804d2fc9c83aa501fa38ccb665dfed6105e4c4eabbd"
./scripts/verify-windows.ps1 -Folder "C:\Groundfly" -ExpectedSha256 $publishedExeHash -Commit "84e5d60" -AllowUnsignedPreview
```

The script checks the x64 header, product, version, package manifest and Authenticode status. CI also checks the source revision. Preview builds are unsigned. A matching digest establishes byte equality with the supplied reference. It cannot certify a publisher.

### Fourth preview

[Source 84e5d60](https://github.com/Wimen/groundfly/commit/84e5d60e4c1a1b18a2edfd5f2247de7692090932) · [Windows build](https://github.com/Wimen/groundfly/actions/runs/49874517322) · [Private draft and hashes](https://github.com/Wimen/groundfly/releases/tag/untagged-8724dacc52ed160da087) · [Four-turn performance and failures](qwen-continuation.md)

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
| `--desktop` | A separate WinForms app, focus, native input, ambiguous controls, old approvals, busy providers and verified results. |
| `--speech-vision`, `--speech-move`, `--speech-switch` | A randomly named target, movement and a change in which control is blue. The last case changes a visual target within one window. |
| `--day`, `--guide` | Schedule and quantity changes, read-only marks, collision checks, fresh lookups, provisional labels without captions and retirement after corrections. |
| `--practice`, `--dual`, `--redirect`, `--redirect-twice`, `--cancel-plan` | Simulated provider calls, corrections before approval, the final text, the checkbox, optional review and F8 without dropping the connection. |
| Hosted desktop runs | The default packaged launcher, persistent floating control, foreground changes, real Notepad, the voice replay, the exact executable digest and `--notepad-voice`. |

The [Windows workflow](../.github/workflows/windows.yml) has three optional checks on a hosted desktop. The default push job avoids the public site. None of these checks uses a model key.

- `browser` runs the public same-device game in Edge, a two-turn voice replay and a four-turn replay across Edge and Notepad. The site needs network access.
- `handoff_only` runs the four-turn replay and records its test windows. An [earlier run with differently sized windows](https://github.com/Wimen/groundfly/actions/runs/49795935742) exposed a stale bounds check. The [fixed run](https://github.com/Wimen/groundfly/actions/runs/49796713756/job/153417988515) verified four receipts and three dispatches without a confirmation. The first arrow made no move. See [how we fixed the issue](open-skydive.md#what-happens-when-windows-changes-focus-mid-sentence).
- `capture_probe` measures Windows Graphics Capture on a dedicated test window.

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

## Private preview archives

Leave the two optional numeric IDs blank to build and test. To retain a verified package beyond artifact expiry, supply an existing private draft ID and a successful Windows source run ID. The attachment job checks the repository, workflow, commit, ZIP digest, file names and executable checksum. It cannot publish a release or replace an asset. It is the only Windows job with release write permission.
