# Windows validation

[Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess) · [Realtime trials](voice-trials.md) · [Architecture](architecture.md) · [Manual checks](#manual-acceptance-on-a-windows-pc)

## Groundfly 0.1.0

[Download Windows x64](https://github.com/Wimen/groundfly/releases/download/v0.1.0/Groundfly-0.1.0-win-x64.zip) · [Release](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) · [Source](https://github.com/Wimen/groundfly/commit/b4b3b70de6f0ff50727bc5cdfba5d2bcdd368026) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/49999591558)

The rebuilt ZIP replaces the first 0.1.0 package under the same name. Exit the earlier copy before extracting this ZIP to a new folder. Check the file hashes below to distinguish them. The download from the updated release matched the [Windows build artifact](https://github.com/Wimen/groundfly/actions/runs/49999591558/artifacts/17091616854) byte for byte.

The release contains a self-contained Windows x64 executable, `START.txt`, `SHA256SUMS.txt` and `NOTICES.txt`. No separate runtime is needed. The executable is unsigned. A matching SHA-256 identifies this build. It does not certify a publisher.

| File | SHA-256 |
| --- | --- |
| Groundfly-0.1.0-win-x64.zip | `2fae478a678a9cae8d1820fa32fd7700c6a57ce072704f4c4b868f9af6cee7fd` |
| Groundfly.exe | `916c9f67fcd01e3781058c0e0e1c941364e55e6c75da585b602fb0b6f7e036ce` |

To verify both files in PowerShell 7, put the ZIP and its extracted folder in the current directory. Use the folder name below or adjust the path.

~~~powershell
$zip = 'Groundfly-0.1.0-win-x64.zip'
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '2fae478a678a9cae8d1820fa32fd7700c6a57ce072704f4c4b868f9af6cee7fd') { throw 'Wrong ZIP' }
$folder = 'Groundfly-0.1.0-win-x64'
if ((Get-FileHash (Join-Path $folder 'Groundfly.exe') -Algorithm SHA256).Hash -ne '916c9f67fcd01e3781058c0e0e1c941364e55e6c75da585b602fb0b6f7e036ce') { throw 'Wrong EXE' }
~~~

The [verification script](../scripts/verify-windows.ps1) also checks the PE header, product name, version, full revision, package manifest and Authenticode result. From a trusted checkout, pass `-Folder`, `-ExpectedSha256` with the **executable** digest, `-Commit b4b3b70de6f0ff50727bc5cdfba5d2bcdd368026` and `-AllowUnsignedRelease`. The default requires a valid signature.

### Windows acceptance

- The hosted runner passed 950 Core checks, 14 comparison tests and the offline MOSS usage examples. The Core tests also ran against the assembly extracted from this ZIP.
- Windows detected the resident dock **1380 ms** after launching the packaged executable without test flags. The test polls every 100 ms. The application closed normally. The [portable UI test](../tests/Groundfly.Windows.Tests/FloatingTests.cs) dismissed and reopened Quick Start, checked the single-key settings, verified a missing-device prompt, exercised typed Notepad commands, quit using the hover control and relaunched explicitly. It checked that a duplicate launch did not add another dock, both hotkeys were released and the app stayed closed for the two-second observation window.
- [Desktop grants](../tests/Groundfly.Windows.Tests/VoiceGrantTests.cs) were checked in separate Windows processes with isolated current-user storage. A new account key, endpoint or display layout required fresh approval. Revocation left the saved key intact. The runner had no input device. The [microphone checks](../tests/Groundfly.Windows.Tests/MicrophoneAccessTests.cs) also exercised simulated denials and device errors.
- The portable binary rejected all four test entry points. Inspection found no example windows, practice workbook, test hooks or test assemblies in the 391 bundled items. Only the development build contains those example windows.
- Full-desktop replay withdrew the old preview **62 ms** after an application switch. Changing tabs in the same window required a fresh request. A delayed response after F8 produced no edit. A simulated provider overlap left a retry notice without stealing the keyboard.
- [Native rendering](../tests/Groundfly.Windows.Tests/DrawingSessionTests.cs) edited the same screen note and kept it cleared after F8. [Guidance](../tests/Groundfly.Windows.Tests/SpokenVision.cs) accepted only four display operations. Target movement and replacement were tested with scripted provider events.
- The runner had one display. The test for moving between physical monitors with different scaling was skipped. The rendering tests covered 100% and 150% scaling.

### Opening apps by voice

A [single Qwen connection](https://github.com/Wimen/groundfly/actions/runs/50000164707/job/154124257607) on a fresh hosted Windows desktop received three synthetic Mandarin requests. Edge and Notepad were real processes. The first two images supplied to the model were synthetic so that the test did not send the runner desktop or browser profile. The final request used the checked blank editor. Windows verified both foreground transitions, the exact text and the caret. No action required a manual approval.

All times below are milliseconds from the end of each spoken request. Connection setup is excluded.

| Task | Proposal | Preview | Verified result |
| --- | ---: | ---: | ---: |
| Open the default browser (Edge) | 1,479 | 1,514 | 2,707 |
| Open Notepad | 1,628 | 1,642 | 2,251 |
| Type the project title | 1,790 | 1,865 | 2,330 |

The [first attempt](https://github.com/Wimen/groundfly/actions/runs/49999609063/job/154122445302) opened Edge. The test stopped during the next request after a 255 ms delay on the first speech block. The read-to-dequeue interval was 222 ms and the final block was 4 ms late. The test kept the 240 ms peak and 120 ms end-of-clip limits. A [second attempt](https://github.com/Wimen/groundfly/actions/runs/50000164707/job/154124257607) on the same revision completed all three turns with a 143 ms peak. A [third independent run](https://github.com/Wimen/groundfly/actions/runs/50000584313/job/154125625031) also finished all three steps. Peak delay was 207 ms. It verified Edge, Notepad and the text after 3,036, 2,406 and 2,380 ms respectively. This small sample leaves startup contention as a risk.

### Voice on Windows

[Edge to Notepad, 23.6 seconds](v0.1.0/Edge-Notepad-Native.mp4) · [Four edits, 22.5 seconds](v0.1.0/Notepad-Native.mp4) · [Edge job](https://github.com/Wimen/groundfly/actions/runs/49999614235/job/154122460588) · [Editing job](https://github.com/Wimen/groundfly/actions/runs/49999655366/job/154122597171)

Each recording used one live Qwen 3.8 connection and four synthetic Mandarin requests with the default speech detector. The Windows integration harness ran at the release revision. No step required manual approval. The tests sent only the verified app surfaces. The portable executable and user interface were tested separately. Normal desktop sharing includes all displays.

These measurements use the same time origin as the launch test. Across the eight recorded turns the median time to an arrow or preview was 1,706 ms. Across the seven actions the median time to a verified result was 2,179 ms. The recordings exclude the launch and correction tests. The board test checks one requested move. It does not exercise autonomous play.

| Task | Proposal | Visible arrow or preview | Verified result |
| --- | ---: | ---: | ---: |
| Mark H8 in Edge | 1,458 | 1,760 | Arrow only |
| Place one black stone at H8 | 1,467 | 1,721 | 2,518 |
| Bring Notepad forward | 1,489 | 1,507 | 2,036 |
| Type the opening heading | 1,374 | 1,525 | 2,061 |
| Write a new title | 2,276 | 2,435 | 2,922 |
| Add a line | 1,427 | 1,585 | 2,088 |
| Replace a time | 1,564 | 1,691 | 2,179 |
| Append a reminder | 1,865 | 2,013 | 2,534 |

The recorder captured 632 frames of Edge and Notepad and 647 for the editing session. The actual floating bar and marks are composited at their measured positions. Notepad appears over the last unobscured Edge frame. The two videos retain the original audio offsets and waits. The 1080p editions add a Mandarin sidebar. The clips cover just the test windows.

### Spoken correction

In the [correction trial](https://github.com/Wimen/groundfly/actions/runs/49999725085/job/154122830000) a continuous 150 Hz tone played at −35.9 dBFS RMS. The old edit lost permission 164 ms after the correction began, 34 ms after its first audible block. The field was still empty. The replacement preview appeared 1,679 ms after speech ended. Readback completed at 2,405 ms. The app received only the corrected edit. Qwen reported 11,956 tokens for Edge to Notepad, 13,431 for editing and 6,024 for the correction.

The checks use hosted Windows. Physical microphone capture, personal accents, multiple monitors at different scaling factors, consumer Windows 11 Notepad and installed Office apps remain unverified. MOSS is limited to development comparisons.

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
| `--window-task-checks` | Rendering and restyling annotations, synthetic client geometry, Qwen-only consent and separation from one-shot requests, changed pixels, search results, key fallbacks and narrow layouts. No window needs to be shown. |
| `--window-task-images` | A separate WPF form chooses a color after the first transition. Three client JPEGs go to one scripted Qwen session. Two verified tool results precede the next images. UI Automation reads the newly visible field. The form changes its own state. |
| `--window-task` | On an interactive desktop the same fixture requires two confirmations and two native dispatches. A disconnect, changed pixels or a changed title during review must each prevent a third dispatch. This also runs in the hosted offline suite. |
| `--desktop` | A separate WinForms app, focus, native input, ambiguous controls, old approvals, busy providers and verified results. |
| `--speech-vision`, `--speech-move`, `--speech-switch` | A randomly named target, movement and a change in which control is blue. The last case changes a visual target within one window. |
| `--day`, `--guide` | Schedule and quantity changes, read-only marks, collision checks, fresh lookups, provisional labels without captions and retirement after corrections. |
| `--practice`, `--dual`, `--redirect`, `--redirect-twice`, `--cancel-plan` | Simulated provider calls, corrections before approval, the final text, the checkbox, optional review and F8 without dropping the connection. |
| `--launch` | Replay opening Edge, starting Notepad and writing text, then verify the editor and caret on an isolated Windows host. |
| Hosted desktop runs | The default packaged launcher, persistent floating control, foreground changes, real Notepad, the voice replay, the exact executable digest and `--notepad-voice`. |

The [Windows workflow](../.github/workflows/windows.yml) has three optional checks on a hosted desktop. The default push job avoids the public site. None of these checks uses a model key.

- `browser` runs the public same-device game in Edge, a two-turn voice replay and a four-turn replay across Edge and Notepad. The site needs network access.
- `handoff_only` runs the four-turn replay and records its test windows. It checks that a [foreground change](windows-automation.md#display-layout-and-focus) uses the destination window’s bounds.
- `capture_probe` measures Windows Graphics Capture on a dedicated test window.

### Reproduce the window task tests

Build the tests from source. The v0.1.0 release measurements above apply to the published build. These tests use scripted replies and synthetic data. The last command needs an unlocked interactive Windows desktop. Keep the test bar in the foreground.

```powershell
dotnet run --project tests/Groundfly.Tests -c Release
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --dispatch-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-images
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task
```

[Protocol tests](../tests/Groundfly.Tests/WindowTaskTests.cs) exercise five Qwen decisions with one connection, one configuration, four verified receipts and no extra summary. They also cover repeated identifiers, late replies, cancellation and a stalled provider. MOSS remains a separate offline comparison. [Windows checks](../tests/Groundfly.Windows.Tests/WindowTaskChecks.cs) cover consent and stale targets. The [cross-process fixture](../tests/Groundfly.Windows.Tests/WindowTaskScenario.cs) reports the actual checkbox and edit counts and verifies that the other field stayed empty. Only the interactive test exercises native dispatch. The title-only case checks that the client JPEG stayed identical.

### Optional live Qwen window probe

In [Model comparison](../.github/workflows/compare.yml) select `window-task`, Qwen, the shipping detector and no recording. The workflow replays the same form offline before passing the provider key to the live step. Check the log for three images, three decisions and two receipts. The interactive `--window-task` test above verifies native input separately.

Run `dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-qwen` only with an authorized `DASHSCOPE_API_KEY`. This command can incur charges. The test sends a fixed goal and synthetic client images of its own child form. It never captures the desktop or microphone. The child updates its own controls through the test pipe. Qwen must reveal the form, choose the field matching a random color, and finish when the panel turns green.

The probe timestamps connection start, connection open, session readiness, each frame, tool proposal and receipt. It reports provider token counts when available. A successful trial requires one connection, three responses and two verified results. The offline replay verifies the protocol and counts. It cannot measure live service latency or accuracy.

[A live Windows probe](https://github.com/Wimen/groundfly/actions/runs/50016184228/job/154177785435) completed the check, fill and finish sequence in one Qwen connection. The [native dispatch run](https://github.com/Wimen/groundfly/actions/runs/50016185208/job/154177780502) is separate.

## One invitation on the public board

Choose `match_only` in [Windows validation](../.github/workflows/windows.yml) for a keyboard opening. The hosted test presses Escape during an opening preview and checks that the board stayed empty. It then starts a fresh match with one typed instruction. A separate [Playwright observer](../tests/browser/gomoku.py) sets up local two-player mode on the [public site](https://playgomokuonline.com/zh-hans/play/) and plays black. It sends no coordinates or requests to the [Windows client](../tests/Groundfly.Windows.Tests/BrowserMatch.cs) during play. It checks the site's full numbered move history, computes the winning line independently and compares the result dialog with the client's decision. The client must have one mouse dispatch per reply, no approvals and no extra move after the game ends.

[The 31-second recording](Gomoku-Match.mp4) retains all 693 source frames at their original timestamps before encoding at 30 fps. It shows the hosted browser and floating bar with one typed invitation, without audio. [The hosted Edge run](https://github.com/Wimen/groundfly/actions/runs/50018109659/job/154184310476) stopped a black opening preview with Escape. In the next game, the test player won as black at E5 on move 19. Groundfly issued nine white clicks, waited after each, and stopped without replying to the winning move. Time from each simulated human click to the corresponding receipt ranged from 1.13 to 1.52 seconds, with a median of 1.33 seconds. These are nine local replies on one runner. They exclude speech and connection setup.

Choose `gomoku-match` in the Qwen workflow for a second opening. After the typed rehearsal, one synthetic Mandarin clip asks to play as black. Only the verified empty board crop and synthetic audio go to Qwen. The microphone device is not used. The optional recorder reads the isolated Edge window and the actual Groundfly overlays at their measured positions. The published 0.1.0 ZIP predates this match mode.

## Four-turn voice checks

See [continuous editing](desktop-editing.md) for the exact spoken phrases and log measurements. The `draft` test expects a verified dispatch on all four turns. The `handoff` test requires a read-only guide in Edge followed by one stone, one foreground transfer and one verified entry in Notepad. Both start with an offline rehearsal. The independent browser check reads the public site's visible move list.

## Optional live checks

The [Qwen workflow](../.github/workflows/voice.yml) and the [comparison workflow](../.github/workflows/compare.yml) require manual dispatch on `main` and billing consent. Use the relevant repository secret, `DASHSCOPE_API_KEY` or `MOSS_API_KEY`. The optional `DASHSCOPE_BASE_URL` variable selects the dedicated Beijing endpoint. No workspace ID is needed. Optional decision review requires the dedicated endpoint and DashScope key even when MOSS handles speech.

| Comparison scenario | Live input and required result |
| --- | --- |
| `launch` | A single Qwen conversation opens a disposable Edge instance from the desktop, opens a fresh system Notepad, then types and verifies a title. The first two images are synthetic. Only the blank Notepad client is eligible for the third turn. No recording. |
| `notepad` | One Qwen utterance and an isolated blank Notepad client. One verified insertion and receipt, without a manual confirmation or additional caption service. |
| `draft` | Dictate a title and a new line, replace the last segment, then append a suffix. Require one verified dispatch per turn, four receipts, no approvals and a stable stop position in this fixture. |
| `pause` | Add 280 ms of quiet at a clause boundary in the meeting request. Require one server start and commit, two edits, one receipt and no premature preview. |
| `direct` | Qwen hears the meeting instruction. Require both edits to verify with the normal short previews, no manual approvals and no decision review. |
| `gomoku` | Two Qwen requests using a cropped empty board and two synthetic phrases. First point to the center without clicking. Then place a single stone and verify the page history. A local game check runs before using the key. |
| `gomoku-match` | [Play to a result after one invitation](#one-invitation-on-the-public-board). Verify turns independently of the Windows client. |
| `board-conversation` | The same two Qwen phrases in one connection. Verify an arrow, an empty page history, then one black stone, one dispatch and the Pointed and Done receipts. An offline two-turn rehearsal runs before using the provider. |
| `handoff` | One Qwen connection and four spoken requests across Edge and a fresh system Notepad. Verify a center arrow, a black stone, a unique foreground switch and a note. The observer checks web history before the switch. The driver checks the destination and exact editor text. Only checked game crops and a blank editor client may be uploaded. |
| `meeting`, `dual` | Verify the title, checkbox and rendered preview. Manual confirmation is simulated. The dual case adds up to four Bailian review calls per provider. |
| `redirect`, `repeat` | One or two spoken corrections before approval. Only the final title may be written. |
| `redirect-quiet`, `redirect-ambient` | Interrupt a pending edit in quiet or over a steady tone. Only the corrected title can be written. Both use Qwen with the shipping detector and recording disabled. |
| `vision`, `move`, `switch` | Read a randomized visual label, follow a moving target or find a new blue control while speech is in progress. Check the visible marker and zero edits. |
| `guide` | A typed request and an image. Require three labels and zero writes. |

For provider restrictions, alternate speech detectors, recording options and log analysis, see [running voice trials](voice-trials.md). The [browser job](../.github/workflows/compare.yml) also saves the verified public board. Local desktop sharing covers all displays. The workflow limits what it sends to controlled test images.

The sixteen [baseline WAV fixtures](../tests/Groundfly.Windows.Tests) and two [app launch requests](../tests/Groundfly.Windows.Tests/LaunchAudio) use offline [MeloTTS](https://huggingface.co/csukuangfj/vits-melo-tts-zh_en) synthesis through sherpa-onnx and 16 kHz mono PCM. The fixture loader checks hashes before playback. The files stay outside the distributed app.

## Manual acceptance on a Windows PC

1. Launch the app as a standard user. Dismiss Quick Start, right-click the wing to reopen it and then click the wing. Try `open browser` and `open Notepad` one at a time. Open a blank unsaved note. Press **Ctrl+Alt+G**, type `输入 项目复盘` and press **Enter**. Check the four characters. Use **Shift+Enter** for a manual preview. Change a pending command and confirm the old text never appears.
2. Open a second app. Try `切回记事本`. During a desktop voice share, change apps again before an edit begins. The old mark should disappear. **F8** skips an utterance. **Esc** stops the share. Check any action already sent to Windows.
3. For the [three-label request in Chinese](../README.zh-CN.md#在真实应用里试试), use `dotnet run --project src/Groundfly.Windows -c Release -- --practice` from a source checkout alongside the portable app. Verify that the labels avoid the controls and the app stays unchanged.
4. On a PC with Microsoft Simplified Chinese Speech Recognition, hold **F9** in the focused command field. Check the transcribed text, release behavior and handling of background noise. This local feature requires an installed recognizer.
5. Set up voice with a DashScope key. Check the first microphone tap, end with Esc and tap again. Revoke the grant from Settings, then check that the next call asks again. Hover over the wing and click × to exit.
6. Repeat across DPI settings and monitor layouts. Check caption legibility, keyboard focus, hotkeys and recovery after a microphone change.

Hosted runs cover Windows Server with synthetic audio. A physical microphone, acoustic interruption, a consumer Windows desktop, mixed-DPI hardware, Word and installed Excel still need device-specific testing.

### Developer fixtures

The portable app omits the examples. To open a fixture, use a source checkout with the .NET 10 SDK. Run one of these commands from the repository root.

~~~powershell
dotnet run --project src/Groundfly.Windows -c Release -- --practice
dotnet run --project src/Groundfly.Windows -c Release -- --day
dotnet run --project src/Groundfly.Windows -c Release -- --examples
~~~

The first opens the test form, the second opens a schedule and grocery exercise and the third opens the example gallery. [The Excel fixture](architecture.md#monthly-data-and-optional-desktop-excel) creates a new unsaved sample. It cannot attach to an existing workbook.

## Packaging a release

Leave the two optional numeric IDs blank to build and test. To retain a verified package beyond artifact expiry, supply an existing private draft ID and a successful Windows source run ID. The attachment job checks the repository, workflow, commit, tag, version in START.txt, ZIP digest, file names and executable checksum. It cannot publish a release or replace an asset. It is the only Windows job with release write permission.
