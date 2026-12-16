# Windows validation

[Download the private preview](https://github.com/Wimen/groundfly/releases/tag/untagged-df9a65dce33e62bb3600) · [Live provider results](realtime-comparison.md) · [Windows workflow](../.github/workflows/windows.yml) · [Earlier previews](https://github.com/Wimen/groundfly/blob/12dd852c2696cac0640c48c846fd65db3bdfe3e6/docs/validation.md)

## 0.3.0-preview.1 · December 16, 2026

The [Windows Server 2025 run](https://github.com/Wimen/groundfly/actions/runs/49721925132) built [12dd852](https://github.com/Wimen/groundfly/commit/12dd852c2696cac0640c48c846fd65db3bdfe3e6), passed 436 cross-platform checks and completed the Windows suites below. The [archive job](https://github.com/Wimen/groundfly/actions/runs/49722845607) attached that exact ZIP to a private draft. The build uses .NET 10, WPF and a self-contained Windows x64 executable. It is unsigned.

| Asset from that build | SHA-256 |
| --- | --- |
| [Groundfly-0.3.0-preview.1-win-x64.zip](https://github.com/Wimen/groundfly/releases/download/untagged-df9a65dce33e62bb3600/Groundfly-0.3.0-preview.1-win-x64.zip) | `c8158a98ae5f871fa20030280d8b383857b3a0751bc6e157bda2d8b9520f425f` |
| Groundfly.exe | `4c2e20159bfb2368ded735d0567730a8924243481d3a068a1fa1bfdd39e9dda6` |

From the download folder in PowerShell, check the first result against the table. After extracting the four files, run the second command from the extracted folder. The ZIP also contains `START.txt`, `NOTICES.txt` and `SHA256SUMS.txt`. New builds can have different hashes.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\Groundfly-0.3.0-preview.1-win-x64.zip
Get-FileHash -Algorithm SHA256 -LiteralPath .\Groundfly.exe
```

### What the recordings establish

| Recording | Inputs and checks |
| --- | --- |
| [66-second Windows walkthrough](Groundfly-Windows.mp4) | Chapters start at 0:00 (offline meeting replay), 0:16 (packaged app and Notepad), 0:34 (live Qwen correction) and 0:47 (live MOSS with decision review). Captions identify each source. |
| [Desktop and microphone control](demo.mp4) | A real WPF bar follows scripted events and a synthetic meeting clip. The practice application is a separate process. The title, checkbox and rendered preview are verified. |
| [Real Notepad and another app](notepad.mp4) | The packaged dock previews Thursday, then Friday. The test checks for an empty document before approval and the exact revised Unicode string afterward. The second window receives three passive marks and zero edits. |
| [Calendar and grocery list](day.mp4) | An offline script moves a sample appointment and writes four quantities from the generated recipe. The fixture checks that the superseded purchase note is absent. |
| [Live Qwen and MOSS](model-comparison.mp4) | Same synthetic clip, two sequential runs, aligned at the first PCM block. The shorter Qwen clip holds its labeled final frame. The audio track plays once. Both sides use the actual services. |
| [Chart](chart.gif) and [export](editable-chart.xlsx) | WPF edits change the data, series format and legend. The exported file contains C7 = 260, `C12 = SUM(C5:C10)`, a cached total of 1,371 and an editable chart with its legend at the right. |

The desktop and Notepad footage comes from an isolated GitHub-hosted Windows session. The cloud test recorder captures the fictional meeting client area and its WPF overlays. MP4s use the recorded frame timestamps, with the same synthetic WAVs aligned to the audio offsets. Event logs provide the numerical timings. None of these recordings measures a physical microphone or a person's response time.

The examples adapt the calendar and grocery tasks in the [Skydive product film](https://player.vimeo.com/video/1255049710?h=7dc4f241f3) at 00:07–00:30 and a chart example from the [published help page](https://help.openai.com/en/articles/20001745-using-skydive-on-your-mac). Groundfly uses a typeset recipe in a sample window. It has no camera path and makes no purchases.

## Offline checks

On an interactive Windows x64 desktop, use .NET 10 and PowerShell 7. Leave the test windows in the foreground and avoid moving the pointer. The [test script](../scripts/test-windows.ps1) runs local fixtures, builds the package and places it under `artifacts/app`.

```powershell
./scripts/test-windows.ps1
```

For the platform-independent suite alone, use `dotnet run --project tests/Groundfly.Tests -c Release`. No paid provider is required for these checks.

| Suite | Assertions |
| --- | --- |
| `Groundfly.Tests` | Grammar, constrained plans, endpoint and credential separation, interrupts, codecs, turn identity, task revisions, duplicate calls, argument digests, acknowledgments and partial outcomes. |
| `--desktop` | A separate WinForms process exercises the picker, compact dialogs, key setup, consent, named controls, navigation, stale targets, ambiguous choices, blocked dispatches and late approvals. |
| `--speech-vision`, `--speech-move` | Identify a randomized blue button. Check the selected window, decoded frames and visible marker. Swap controls during a preview to ensure old approval cannot follow the new control. |
| `--day`, `--guide` | Verify the day change and four random amounts, read-only labels, collision checks, fresh control lookups, correction and removal of incomplete guidance. |
| `--practice`, `--dual` | Simulate speech and decisions, check the two edits in the other process, then use the Preview button and inspect the note. |
| `--redirect`, `--cancel-plan` | Supersede an unconfirmed edit or take the F8 path. Verify the first value never appeared and the next turn can proceed. |
| `--offline`, `--correction` | Replay synthetic chart audio and scripted replies, check rendered pixels, revoke the orange preview and commit only the blue correction. Also exercise VP8 keyframes and decoded colors. |
| `--chart-workspace` | Numeric corrections, compact UI, mock Excel interop, and detachment after failed verification or cancellation. |
| `--tour`, `--floating`, `--spoken-tour`, `--notepad` | Hosted desktop fixtures exercise the packaged launcher, persistent dock, setup and cancellation, real Notepad, passive annotations and the offline voice walkthrough. |
| Packaged executable | Start the default launcher. Run `--smoke-test`, inspect the chart and downloaded sample, and verify the executable's digest stayed unchanged. |

## Optional live checks

The [single-provider workflow](../.github/workflows/voice.yml) uses Qwen. The [comparison workflow](../.github/workflows/compare.yml) runs Qwen 3.8 in Beijing, MOSS-Live 1.1, or both in sequence. Both workflows require an explicit manual request on `main` and billing consent. Run them only with authorization for the selected services and fixtures. An offline failure blocks the live fixture. A Qwen failure in a paired run can still be followed by the separately authorized MOSS attempt.

- Configure the matching repository secrets `DASHSCOPE_API_KEY` and/or `MOSS_API_KEY`. For the tested Beijing route set the repository variable `DASHSCOPE_BASE_URL` to the dedicated console URL. No workspace ID is needed. MOSS with `dual` also requires the DashScope key and dedicated URL.
- A selected provider gets one connection per run. Qwen uses a 14-second test deadline, 20 seconds for `dual`. MOSS uses an 18-second socket limit, 23 seconds for `dual` or 28 seconds for `redirect`. Review requests have separate limits. The comparison workflow allows up to four review calls per selected provider for `dual`.
- Optional recordings are limited to the synthetic meeting client area and overlays in `meeting`, `redirect` and `dual`. The test sends synthetic speech, fictional window images and tool results to the approved service. It has no reason to upload a person's documents, microphone or desktop. Structured logs use counts, durations, fixed event names and redacted diagnostics.

| Scenario | Live check |
| --- | --- |
| `practice` or `meeting` | With partial captions available, log the early mark, confirm two steps, inspect the actual meeting fields and check the receipt. |
| `dual` | Add a Bailian review before each edit and check a separate Preview gesture with before and after review. [Paired timing breakdown](realtime-comparison.md) |
| `redirect` | Start a second spoken title before approval. Require a blank field after cancellation and exactly one verified replacement. |
| `guide` | Typed request plus image. Check three named controls, three separate labels and zero writes. [Qwen result](https://github.com/Wimen/groundfly/actions/runs/49722401801) |
| `day` | Typed request plus image. Verify the schedule change and all four generated quantities read from the window. [Qwen result](https://github.com/Wimen/groundfly/actions/runs/49722363150) |
| `chart` / `correction` | Ask for orange bars. In the correction task, interrupt before commit and require only the blue change. [Qwen result](https://github.com/Wimen/groundfly/actions/runs/49722435924) |
| `desktop-text` | Use a typed prompt and isolated WinForms window to verify the proposed text and checkbox state. |
| `vision` | In the Qwen workflow, identify the randomized blue button from typed input and verify the confirmed click. In the comparison workflow, use speech and require a read-only circle with the exact label. |
| `move` | Reposition and rename a button during the spoken request. Inspect the transmitted layouts, exact name and marker with zero writes. [Paired result](https://github.com/Wimen/groundfly/actions/runs/49720107382) |

The six Mandarin [WAV fixtures](../tests/Groundfly.Windows.Tests) use offline [MeloTTS](https://huggingface.co/csukuangfj/vits-melo-tts-zh_en) synthesis through sherpa-onnx and 16 kHz mono PCM. The fixture code checks their hashes before playback. The audio files stay out of the distributed app.

## Manual acceptance on a Windows PC

| Exercise | Pass condition |
| --- | --- |
| Start as a standard user, enter floating mode, move the orb between monitors and open Notepad. | The bar remains legible at the actual display scale. Voice opens review or setup. Cancelling returns to typing. |
| In a fresh unsaved note, preview two different local entries. Approve only the second. | Exactly the revised text is present. No stale preview can write the first. |
| In a fresh practice note, try the [three-label command](../README.md#try-a-real-edit). Move the window or switch apps before approving an edit. | Labels stay clear of the targets. The old approval cannot act on a different app or moved control. |
| Check microphone access and the sharing preview. On an approved share, try a short correction, F8 and Esc. | Pending work stops. F8 preserves listening. Esc ends sharing. Inspect any action already issued to Windows. |
| Change the microphone, noise level, monitor scale and target app. | Measure endpoint latency and recognition independently. These conditions are outside the hosted test coverage. |

The packaged build was exercised on hosted Windows Server. Consumer Windows, acoustic performance, desktop Word and installed Excel still need device-specific acceptance.

### Optional check on a PC with desktop Microsoft Excel

To try the release manually, open **图表与 Excel**, click **联动 Excel**, then confirm creation of the unsaved sample. Return to Groundfly. Try `C7=280`, `C7=260`, `改成柱状图，图例放到底部` and `保留柱状图，图例移到右边`. Check C7, C12, the chart and legend in Excel. Select **结束联动** before saving. The example cannot be attached to an existing workbook.

For a development check on a licensed Windows desktop, run `dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --excel-installed`. This explicit test creates a new workbook in a fresh Excel process, verifies each update through COM and leaves the unsaved workbook visible. It also changes the series to orange. No API key is used.

## Private preview archives

Leave the two optional numeric IDs blank to build and test the current revision. To keep a previously verified package beyond artifact expiry, the Windows workflow can attach an existing successful run to a matching private preview draft. Supply both the source run ID and the existing draft release ID. This manual path checks the repository, workflow, commit, ZIP digest, expected file names and executable checksum. It does not check out or run the archive. It cannot publish a release or replace an existing asset. Only this explicit attachment job requests write access to releases. Normal push builds retain read-only permissions.
