# Windows validation

[Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess) · [Realtime trials](voice-trials.md) · [Architecture](architecture.md) · [Manual checks](#manual-acceptance-on-a-windows-pc)

## Current Windows build

[Installer ZIP](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123817329) · [Portable ZIP](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123668770) · [Source 2a5524a](https://github.com/Wimen/groundfly/commit/2a5524a18a6a67a7308cbdec0d0754ce8f25f8da) · [Build and install log](https://github.com/Wimen/groundfly/actions/runs/50067905941/job/154355393771)

Both packages contain the same self-contained x64 application. This build still reports 0.1.0. Use the hashes below to distinguish it from the [earlier published ZIP](#groundfly-010). Sign in with repository access. The build downloads expire on January 16, 2027.

| File | SHA-256 |
| --- | --- |
| Groundfly-Setup-win-x64.zip | `d4a4cf739500e89e7d74944eb175020d5b1e418686093440a7f553bd3fd295e3` |
| Groundfly-Setup.exe | `c22a5f78da7d438c88f3bd750c021117f419f8b5a2c25983fad8b9899645f593` |
| Groundfly-win-x64.zip | `f5ea1365fb540147af54953c22d9e9737c0745e64425a6d829ad0fc9a4f3ff79` |
| Groundfly.exe | `241cac4268b7a97f022b92069748c68c538f25bd46f29e176ff423db4c9b9b3f` |

Run `Get-FileHash .\Groundfly-Setup.exe -Algorithm SHA256` in the extracted folder. Both executables are unsigned. A hash verifies the file contents against a trusted reference.

- **Download build 2a5524a** passed 1,157 Core checks, 19 Python tests and the [per-user installation test](#windows-setup-and-system-text). The portable app rejected four development entry points. Its first visible wing appeared after 1,163 ms on one host with 100 ms polling. The downloaded archives, both executables, manifests and PE metadata were independently checked against the job.
- With this code, [one spoken invitation](https://github.com/Wimen/groundfly/actions/runs/50068110551/job/154356128081) reached a ten-stone result on the default page. The median time to verify each white reply was 3.58 seconds. [Pause, resume and stop](https://github.com/Wimen/groundfly/actions/runs/50067904278/job/154355398009) passed. On [a second site](https://github.com/Wimen/groundfly/actions/runs/50067909359/job/154355415529), play reached ten stones, but Groundfly could not reconcile the final result. Use the default page for the installer demo.
- **Source build [2111c1e](https://github.com/Wimen/groundfly/commit/2111c1ea3c34dded2cdc0c852744368da8005db0)** adds equivalent winner labels, separate receipt types and immediate feedback after a verified move. [Both live games](#one-invitation-on-the-public-board) and a [separate Windows desktop run](https://github.com/Wimen/groundfly/actions/runs/50071210256/job/154366915014) passed. The [full suite](https://github.com/Wimen/groundfly/actions/runs/50070936312/job/154365963328) passed 1,169 Core checks, 19 Python tests and portable launch checks, but a foreground-switch replay timed out. No installer was published from that run.
- Live checks used synthetic Mandarin or a typed goal on test windows. The package tests run without provider keys. [Earlier package checks](#windows-setup-and-system-text) retain their original build references.

### Opening apps by voice

A [single Qwen connection](https://github.com/Wimen/groundfly/actions/runs/50048465693/job/154288479813) received three synthetic Mandarin requests on hosted Windows. Edge and Notepad were real processes. The first two turns used synthetic pictures to keep the runner desktop and browser profile private. The last used the verified blank editor. Windows checked both foreground transitions, the exact text and the caret. No step needed manual approval.

Times are milliseconds from the end of each spoken request. Connection setup is excluded.

| Task | Proposal | Preview | Verified result |
| --- | ---: | ---: | ---: |
| Open the default browser (Edge) | 1,365 | 1,395 | 2,743 |
| Open Notepad | 1,629 | 1,639 | 2,226 |
| Type the project title | 1,488 | 1,557 | 2,016 |

A [four-turn edit on this build](https://github.com/Wimen/groundfly/actions/runs/50048469976/job/154288506475) also kept one live session open. The title, new line, correction and appended reminder reached verified readback after 2,317, 2,042, 2,215 and 1,876 ms. Windows checked the actual text, UI Automation and the caret after every edit. There were no manual approvals.

An [earlier run](https://github.com/Wimen/groundfly/actions/runs/49999609063/job/154122445302) stopped during the second request after a 255 ms delay on its first speech block. Two [subsequent](https://github.com/Wimen/groundfly/actions/runs/50000164707/job/154124257607) [runs](https://github.com/Wimen/groundfly/actions/runs/50000584313/job/154125625031) at that earlier revision passed the same 240 ms peak and 120 ms end-of-clip limits. The sample remains small.

### Voice on Windows

[Edge to Notepad, 23.6 seconds](v0.1.0/Edge-Notepad-Native.mp4) · [Four edits, 22.5 seconds](v0.1.0/Notepad-Native.mp4) · [Edge job](https://github.com/Wimen/groundfly/actions/runs/49999614235/job/154122460588) · [Editing job](https://github.com/Wimen/groundfly/actions/runs/49999655366/job/154122597171)

Each recording used one live Qwen 3.8 connection and four synthetic Mandarin requests with the default speech detector. These older recordings use the [published ZIP revision](#groundfly-010). No step required manual approval. The tests sent only the verified app surfaces. The portable executable and user interface were tested separately. Normal desktop sharing includes all displays.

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
| `--speech-vision`, `--speech-move`, `--speech-switch`, `--speech-position` | A randomly named target, movement with a new name, a change in which control is blue and a late move with both names unchanged. |
| `--day`, `--guide` | Schedule and quantity changes, read-only marks, collision checks, fresh lookups, provisional labels without captions and retirement after corrections. |
| `--practice`, `--dual`, `--redirect`, `--redirect-twice`, `--cancel-plan` | Simulated provider calls, corrections before approval, the final text, the checkbox, optional review and F8 without dropping the connection. |
| `--launch` | Replay opening Edge, starting Notepad and writing text, then verify the editor and caret on an isolated Windows host. |
| Hosted desktop runs | The default packaged launcher, persistent floating control, foreground changes, real Notepad, the voice replay, the exact executable digest and `--notepad-voice`. |

The [Windows workflow](../.github/workflows/windows.yml) offers additional checks on hosted desktops. The default push job avoids the public site. None of these checks uses a model key.

- Use `installer_only` to exercise the wizard, first requests, exit, reinstall, removal and the system text controls. Use `match_only` on a separate run for the browser game and Notepad tasks. Supply the run number of a successful Windows push on main as `source_run` to retest its downloads. The [download check](../scripts/fetch_windows_build.py) verifies the GitHub digests, file lists and executable hashes before extraction.
- `match_only` without `source_run` replays the two game paths, movement during a human turn, spoken interruption, Notepad memory and a new Edge tab. With `source_run` it exercises the downloaded portable app with no key and verifies the text-size control.
- `desktop_checks` includes the Windows text slider, a pending manual edit, the late button move, short judgments and native Edge tabs.

- `browser` runs the public same-device game in Edge, a two-turn voice replay and a four-turn replay across Edge and Notepad. The site needs network access.
- `handoff_only` runs the four-turn replay and records its test windows. It checks that a [foreground change](windows-automation.md#display-layout-and-focus) uses the destination window’s bounds.
- `capture_probe` measures Windows Graphics Capture on a dedicated test window.

### Reproduce the window task tests

Build the tests from source. These tests use scripted replies and synthetic data. The last command needs an unlocked interactive Windows desktop. Keep the test bar in the foreground.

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

## Windows setup and system text

The [installer test](https://github.com/Wimen/groundfly/actions/runs/50067905941/job/154355393771) used a non-administrator account. It chose [Install](windows-setup.png) and [Finish](windows-ready.png) and checked for exactly one installed process. The installed files matched the portable payload. Setup added a Start menu entry without adding a desktop shortcut or login task. The test reinstalled in place with a desktop shortcut, then uninstalled and verified that the shortcuts disappeared and a user-data marker survived. The hosted desktop restricted cursor access for the standard account, so UI Automation focused the wing and invoked Exit. Windows reported exit code 0 both times and no restart within three seconds. The portable test exercised pointer input separately.

The following first-use and text-size examples come from an earlier package, [6524b91](https://github.com/Wimen/groundfly/commit/6524b914fc620e17b685e0d1d210ec2997226ae9). The [newer desktop test](https://github.com/Wimen/groundfly/actions/runs/50071210256/job/154366915014) repeated the native slider, readback, restoration and manual takeover checks.

[First use after download](https://github.com/Wimen/groundfly/actions/runs/50049686499/job/154292636156) ran in the app that the wizard opened. After dismissing Quick Start, the driver entered “打开记事本” and activated Send. One new system Notepad came to the front at standard user privileges. The next request asked to enlarge system text. On this hosted desktop, the system Settings process ran at higher integrity than the app. Groundfly showed instructions for adjusting the slider by hand after 2,349 ms, left Windows at 100% and exposed no Apply or Restore action. Closing the instruction returned to the wing. On a separate pass at matching privileges, the same app binary could access both controls.

| Input path | What Windows verified |
| --- | --- |
| [Unmodified executable](https://github.com/Wimen/groundfly/actions/runs/50049686499/job/154292636156) | A test driver clicked the wing, entered a Chinese request and pressed Enter. Escape dismissed [the preview](text-size.png) without changing either reading. Repeating the request and clicking Apply changed 100% → 110% → 120%. A click on [Restore](text-size-restore.png) returned to 110%. A final explicit request returned to 100%. The test checked the slider and saved value after each change. |
| [Synthetic Mandarin and live Qwen](https://github.com/Wimen/groundfly/actions/runs/50047864320/job/154286443698) | Qwen heard one utterance over a neutral image, then proposed a single `text_size` increase. The harness received the proposal 1,788 ms after sending the audio and verified the visible preview at 2,509 ms, including a deliberate 380 ms settling period. It invoked Apply once. Both Windows readings reached 110% in another 715 ms. Cleanup restored 100%. No Settings pixels went to the model. |
| [Manual takeover](https://github.com/Wimen/groundfly/actions/runs/50046398967/job/154281439841) | After applying 110%, the test moved the system slider to 125% without saving. The old Restore button left both the pending 125% and the saved 110% intact. |

These [Windows Settings samples](https://github.com/Wimen/groundfly/actions/runs/50049686499/job/154292636156) come from the downloaded app on the second host. The driver captured only the text panel and its slider.

| Before · 100% | Two increases · 120% | One Restore click · 110% |
| --- | --- | --- |
| [![Original Windows text](windows-text-100.png)](windows-text-100.png) | [![Text at 120 percent](windows-text-120.png)](windows-text-120.png) | [![Back to 110 percent](windows-text-110-restored.png)](windows-text-110-restored.png) |

All of these ran on disposable Windows hosts. An absent value represents the default 100%. Restoring through Settings can leave an explicit 100% entry. No personal machine was involved.

## One invitation on the public board

[Current Windows build](#current-windows-build) · [How the client checks moves](architecture.md#how-a-board-move-is-checked) · [Uncut board recording](Gomoku-Match.mp4)

### Live model and independent player

These measurements and the recording use the newer [2111c1e source](https://github.com/Wimen/groundfly/commit/2111c1ea3c34dded2cdc0c852744368da8005db0). See the [download build](#current-windows-build) for the installer results.

The [Qwen driver](../tests/Groundfly.Windows.Tests/BrowserMatch.cs) uses the same WPF task loop, planner and Windows input path as the app. It substitutes a neutral desktop and blank tab until the game is open. The model then receives images of the actual page in Edge and visible facts. The [test player](../tests/browser/collaboration.py) picks empty black cells at random. It checks the site's history against the reported moves and verifies the outcome separately. It cannot supply a white move, position or result to the app. These games test interaction with a random opponent. Human play and longer games may produce different results.

| Starting point | Random black cells | Qwen's white cells | Median black click to white receipt | Median white receipt to next wait |
| --- | --- | --- | ---: | ---: |
| [Spoken invitation from the desktop](https://github.com/Wimen/groundfly/actions/runs/50070939736/job/154368341805) | F3 A12 L4 F7 O12 | H8 H7 H6 H5 H9 | 3.45 s | 2.79 s |
| [Typed invitation on an open board](https://github.com/Wimen/groundfly/actions/runs/50070933098/job/154365967800) | M13 J12 H6 E2 I7 A10 A14 | L12 K12 K13 L13 M12 N12 O12 | 3.64 s | 2.19 s |

- **From the desktop** the model requested Edge, the [public game](https://playgomokuonline.com/zh-hans/play/) and local two-player mode. The opening invitation appeared 14.60 s after the synthetic audio ended. This includes the model calls, launching Edge, navigation and page setup. It waited for the opening black stone. The first four white moves passed the pixel check. The last matched the public move list under the result dialog. The website showed a white win and the model ended the game.
- **On the second page** the test player opened [a different board](https://mountmyj.github.io/gomoku/) and selected local play first. Groundfly stayed on that tab and made no setup changes. The first six white moves passed the pixel check. The result banner covered part of the grid. The app confirmed only the winner, even though O12 remained visible. The observer separately verified every move, including the last, against the page's actual history. An unissued proposal after H6 was rejected. The confirmed K13 reply took 7,125 ms including the new observation.
- **With voice interruption** [one audio stream](https://github.com/Wimen/groundfly/actions/runs/50070945699/job/154366021317) carried four synthetic Mandarin requests. The first preview was held 79 ms after the first PCM block of the interruption. The original I13 preview was dismissed. After resume Qwen chose I13 again from a fresh image. Only this second proposal produced a click. The held image matched the one-stone image byte for byte. The stopped image matched the two-stone image. The hold time measures local detection. In this run the cloud pause command arrived 1.28 s after the end of the synthetic phrase.
- **Offline** the [same application and test code](https://github.com/Wimen/groundfly/actions/runs/50069945787/job/154362556937) also exercised extended pointer movement during a human turn, a false win, a takeover before a click, Escape, a spoken hold and the original Edge tab. The [model test](../.github/workflows/compare.yml) runs a scripted rehearsal before invoking Qwen. Only the live section measures model behavior.

The [recording](Gomoku-Match.mp4) preserves the timing of 833 captured frames over 40.6 seconds at 1024 × 720. It starts at the empty board, after the spoken invitation, browser launch and navigation. It contains no audio. [Opening invitation](gomoku-invitation.png) · [Last preview](gomoku-move.png)

| Before the click | After the pixel check |
| --- | --- |
| [![Groundfly marks H5 before clicking](gomoku-before.png)](gomoku-before.png) | [![After the click the strip reports H5](gomoku-checked.png)](gomoku-checked.png) |

A separate offline pass decoded the original, uncompressed Windows captures with `IntersectionGrid.Detect` from the built Core assembly. All ten unobstructed observations, from the empty board through stone nine, matched the observer's colors and locations. The H5 preview ring and the final dialog each prevented a whole-board reading. The confirmed H5 frame contained all eight stones. These checks used PNG captures before video encoding.

The black-to-white median includes the preview and local readback. The white-to-wait median includes the model response and excludes the terminal move. The strip can confirm an observed stone as soon as the pixels agree. A new visual connection can still delay the model's next message. The [first rehearsal](https://github.com/Wimen/groundfly/actions/runs/50070939736/job/154365987700) timed out while opening the public game before any model call. The same revision was tested again from a fresh desktop.

### What the board image contributes

In an earlier [image trial](https://github.com/Wimen/groundfly/actions/runs/50064827612/attempts/2), the planner saw the public viewport with its own turn indicator and history. The test withheld client-supplied stone lists, turn and result labels and correction hints. It retained the goal, earlier decisions, receipts and local validation. Qwen played H8, I9, J9 and K9. After black played O12, all three proposed replies failed validation. The client stopped without a fifth white click. The sanitized log does not establish which proposed coordinate or color was wrong.

A [normal run at the same revision](https://github.com/Wimen/groundfly/actions/runs/50064831946/job/154344738204) reached a confirmed white victory in five replies. The random openings differed. The test shows a failure case and cannot establish an accuracy rate or the causal effect of one input.

### Earlier timing sample

The first two games below used [c3d20b2](https://github.com/Wimen/groundfly/commit/c3d20b2b5bcfcb6b32bbce17b88b0f9cae26e6c7). The third used [6524b91](https://github.com/Wimen/groundfly/commit/6524b914fc620e17b685e0d1d210ec2997226ae9). Each started from a desktop with no browser open.

| Live session | Black | White | Decisions / waits | Median black click to verified white |
| --- | --- | --- | ---: | ---: |
| [First game](https://github.com/Wimen/groundfly/actions/runs/50038183513/job/154253171779) | D15 E2 K8 E3 N5 | E15 F15 G15 H15 I15 | 14 / 5 | 3.98 s |
| [Repeat](https://github.com/Wimen/groundfly/actions/runs/50039621277/job/154258091349) | D3 K14 A10 O9 M3 J3 | D4 H8 I8 J8 K8 L8 | 16 / 6 | 3.45 s |
| [Third game](https://github.com/Wimen/groundfly/actions/runs/50047942178/job/154286694955) | O1 L4 L5 E8 H4 | H8 I8 J8 K8 G8 | 14 / 5 | 3.56 s |

In all three games, the site declared a white win and Qwen selected Finish. The sixteen delays ranged from 3.20 to 6.34 seconds with a median of 3.80 seconds. These results measure interaction against random moves. They say little about competitive strength or longer games.

### Where the wait went

Two [early](https://github.com/Wimen/groundfly/actions/runs/50027421621) [runs](https://github.com/Wimen/groundfly/actions/runs/50028566021) failed at the ninth manual image. In that timing sample the client started a [new visual connection](../src/Groundfly.Core/QwenWindowSession.cs) at a complete board observation after six images. In all three games, the second and fifth white replies followed a handoff. These were the six slowest replies. Each exceeded five seconds. All ten replies on existing connections took under four seconds. The observations do not isolate a causal effect.

| Median time in milliseconds | Same connection, 10 moves | New connection, 6 moves |
| --- | ---: | ---: |
| Black click to verified white stone | 3,453 | 5,469 |
| Open to session ready | — | 1,083 |
| Client commit to server acknowledgement | 273.5 | 1,019 |
| Server acknowledgement to accepted proposal | 1,001.5 | 978.5 |
| Proposal to painted marker | 21.5 | 20.5 |
| Painted marker to verified click | 1,302.5 | 1,338.5 |

The first row uses the independent observer's clock. Other rows come from timestamps in the Windows driver. The last row includes the deliberate 1,050 ms reading interval and verification. Capture and checks between stages also take time. Do not add the medians together. No connection prewarming was enabled. See [the comparison with Skydive-Research](skydive-notes.md#which-delay-to-reduce).

**Would an earlier connection help?** The [test player](../tests/browser/collaboration.py#L155-L186) deliberately waits before clicking. On the six turns that needed a new connection, the observer measured 828 to 1,078 ms between the wait signal and the black click. For each turn, subtracting the smaller of this interval and the connection setup time gives the following estimate. It assumes perfect overlap, unchanged later stages and no cost from holding a second connection. It does not shorten the move preview.

| Black click to verified white | Observed | Calculated with overlap |
| --- | ---: | ---: |
| Median across six connection changes | 5,469 ms | 4,625 ms |
| Median across all sixteen replies | 3,804.5 ms | 3,804.5 ms |
| Replies over five seconds | 6 | 1 |

The calculation estimates the effect of overlapping two connections. In the current client only one visual connection runs at a time. A checkpoint may now fall after five images if it follows a confirmed move. See [both directions of the timing measurement](#live-model-and-independent-player).

### Recovery and intervention

A [longer game](https://github.com/Wimen/groundfly/actions/runs/50033644500/job/154237558078) exposed a premature finish. Qwen declared the game over on turn 13 while the site still showed White to play. The subsequent [rehearsal](https://github.com/Wimen/groundfly/actions/runs/50035072282/job/154242464823) injected a false win during play. Groundfly suppressed it, requested a fresh proposal and continued until a verified result. The separate takeover run retired H8, observed the board again after Continue, previewed G7 and stopped on Escape with no white stone. Both checks used scripted proposals.

The [offline rehearsal](https://github.com/Wimen/groundfly/actions/runs/50024086028/job/154204695206) opened Edge, visited the public page, selected local play, completed ten moves and stopped on the result. Another run pressed Escape during the first white preview and left exactly one black stone. Both players used fixed test data. This tests the Windows client and does not measure model play.

Choose `gomoku-match` in the Qwen workflow to test live decisions. The first call hears one synthetic invitation over a neutral image. A new conversation receives the goal, neutral desktop and blank browser placeholders, then fresh crops of the verified public page. Each model proposal must agree with the next native receipt. An [independent observer](../tests/browser/collaboration.py) attaches only once local play is ready. It plays random black moves and verifies the public history, a five-in-a-row, the result modal and a final model decision. It cannot choose white stones or pass positions to the app.

### Remembering a previous screen

In [one run](https://github.com/Wimen/groundfly/actions/runs/50038193278/job/154253205371) and [a repeat](https://github.com/Wimen/groundfly/actions/runs/50040676909/job/154261732578), Qwen saw one goal and four images of a real temporary Notepad. It waited while the driver entered four distinct random digits, waited for the editor to clear, typed the digits in reverse and finished after a new image. The [driver](../tests/Groundfly.Windows.Tests/NotepadGoal.cs) rejected any prompt that included the digits or the answer. Windows verified one write and the final caret in each run. The two runs took 15.10 and 12.80 seconds. Clearing the document to verified readback took 3,206 and 2,869 ms respectively.

### Tracking a changed button

Three [earlier Windows trials](../tests/Groundfly.Windows.Tests/SpokenVision.cs) played the same recorded Mandarin request to circle the blue button and give its full name. The two buttons in a dedicated test window had randomized labels. Only images of that window went to Qwen. Each run began with an offline rehearsal. The timings below come from the subsequent live calls.

| Live trial | Change during speech | First changed image sent before end of clip | End of clip to visible mark |
| --- | --- | ---: | ---: |
| [Stationary](https://github.com/Wimen/groundfly/actions/runs/50044035426/job/154273299222) | None | — | 2,325 ms |
| [Moved](https://github.com/Wimen/groundfly/actions/runs/50045209660/job/154277361315) | The same control moved and received a new name | 2,700 ms | 1,528 ms |
| [Reassigned](https://github.com/Wimen/groundfly/actions/runs/50044039770/job/154273313984) | The other control became blue and received a new name | 2,709 ms | 1,846 ms |

All three model replies contained the current label and coordinates inside the blue button. Windows independently checked its identity through UI Automation. Each run displayed one circle over the current control with zero clicks. The separate offline replay also swapped controls *after* a click preview. The old confirmation failed and a new guide followed the label. That last result tests the local executor. One live sample per condition cannot establish a speed ranking or performance on other apps.

#### Late movement with unchanged labels

The [position-only test](../tests/Groundfly.Windows.Tests/SpokenVision.cs) kept the same recorded request. In each trial, two controls swapped places about 1.2 seconds before the clip ended. Both controls kept their original text, color and UI Automation identity. The driver inspected the transmitted JPEGs and verified both identities again after the swap.

| Qwen trial | New layout sent before clip end | Raw point from the model | End of clip to visible mark | Final circle |
| --- | ---: | --- | ---: | --- |
| [Trial 1](https://github.com/Wimen/groundfly/actions/runs/50047859168/job/154286425476) | 903 ms | On the old button row | 1,576 ms | Current blue button |
| [Trial 2](https://github.com/Wimen/groundfly/actions/runs/50048372945/job/154288163004) | 865 ms | Outside both buttons | 1,768 ms | Current blue button |
| [Trial 3](https://github.com/Wimen/groundfly/actions/runs/50048377171/job/154288178906) | 948 ms | On the old button row | 1,550 ms | Current blue button |

Three more runs on this build kept the buttons stationary ([1](https://github.com/Wimen/groundfly/actions/runs/50049401716/job/154291663911), [2](https://github.com/Wimen/groundfly/actions/runs/50049406048/job/154291678812), [3](https://github.com/Wimen/groundfly/actions/runs/50049410607/job/154291692640)). Their annotation delays were 1,402, 1,470 and 1,847 ms. The first two replies provided only the label. The third also gave a point inside the button. All three labels and final marks were correct. Missing coordinates are distinct from incorrect ones. Each run randomized labels and starting positions, so the two groups are independent samples.

In the late-movement group, Qwen returned the correct name in **3 of 3** trials. Its raw point was inside the current button in **0 of 3**. Windows matched the name to the live control and placed all three circles correctly. No click was attempted. Send time measures what the client transmitted. It cannot establish which frame the model used. A canvas without accessible controls might not offer this correction. These trials do not establish a general accuracy rate.

#### When the original screen returns

In a separate [offline regression test](../tests/Groundfly.Tests/LiveIntentTests.cs#L103-L125), a request finished while the client was showing image A. Before the proposal arrived, the same foreground window changed to B and then back to A. The old proposal now requires review even if B was seen only locally. The test repeats with both changes uploaded. A fresh request on the restored screen may proceed in either case. This check can only catch changes the client observed.

### Short decisions

The [latest eight-case comparison](https://github.com/Wimen/groundfly/actions/runs/50040681455/job/154261748446) used synthetic transcripts and images. Three pairs kept the question and context fixed and changed the image. They varied the active player, export state or two digits. A fourth kept the image fixed and changed a direct request to reported speech. These calls had no desktop access.

| Policy | Correct | Finding |
| --- | ---: | --- |
| Qwen Omni | 8/8 | Correctly changed its answer in every pair |
| Decision model alone | 7/8 | Accepted a quoted instruction |
| Omni with a decision-model veto at confidence 0.75 | 8/8 | No improvement on this set |

The second-model request took a median of 445 ms, ranging from 396 to 1,109 ms. An [earlier run](https://github.com/Wimen/groundfly/actions/runs/50026380616/job/154212611230) had the same scores and a median of 404 ms. This small comparison does not measure speaker identification or general accuracy. The optional reviewer remains off by default. Choose `short-checks` to repeat it.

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
| `gomoku-existing` | Invite Qwen to play on a different page after the user has already selected local two-player mode. Require the same document and verify the whole move history. |
| `gomoku-voice` | Interrupt a spoken game during the preview, resume with fresh evidence and end by voice. Check the click count and audio shutdown. |
| `gomoku-vision` | Diagnostic run without the client's board facts or correction text. Local preflight and readback remain enabled. A refusal to click can fail this diagnostic. |
| `board-conversation` | The same two Qwen phrases in one connection. Verify an arrow, an empty page history, then one black stone, one dispatch and the Pointed and Done receipts. An offline two-turn rehearsal runs before using the provider. |
| `handoff` | One Qwen connection and four spoken requests across Edge and a fresh system Notepad. Verify a center arrow, a black stone, a unique foreground switch and a note. The observer checks web history before the switch. The driver checks the destination and exact editor text. Only checked game crops and a blank editor client may be uploaded. |
| `meeting`, `dual` | Verify the title, checkbox and rendered preview. Manual confirmation is simulated. The dual case adds up to four Bailian review calls per provider. |
| `redirect`, `repeat` | One or two spoken corrections before approval. Only the final title may be written. |
| `redirect-quiet`, `redirect-ambient` | Interrupt a pending edit in quiet or over a steady tone. Only the corrected title can be written. Both use Qwen with the shipping detector and recording disabled. |
| `vision`, `move`, `switch` | Read a randomized visual label, follow a moving target or find a new blue control while speech is in progress. Check the visible marker and zero edits. |
| `position` | With Qwen, move the two buttons 1.2 seconds before the recorded phrase ends. Keep the colors and labels fixed. Check the transmitted pixels, the raw proposal and the resolved control separately. |
| `guide` | A typed request and an image. Require three labels and zero writes. |

For provider restrictions, alternate speech detectors, recording options and log analysis, see [running voice trials](voice-trials.md). The [browser job](../.github/workflows/compare.yml) also saves the verified public board. Local desktop sharing covers all displays. The workflow limits what it sends to controlled test images.

The sixteen [baseline WAV fixtures](../tests/Groundfly.Windows.Tests) and two [app launch requests](../tests/Groundfly.Windows.Tests/LaunchAudio) use offline [MeloTTS](https://huggingface.co/csukuangfj/vits-melo-tts-zh_en) synthesis through sherpa-onnx and 16 kHz mono PCM. The fixture loader checks hashes before playback. The files stay outside the distributed app.

## Manual acceptance on a Windows PC

1. Launch the app as a standard user. Dismiss Quick Start, right-click the wing to reopen it and then click the wing. Try `open browser` and `open Notepad` one at a time. Open a blank unsaved note. Press **Ctrl+Alt+G**, type `输入 项目复盘` and press **Enter**. Check the four characters. Use **Shift+Enter** for a manual preview. Change a pending command and confirm the old text never appears.
2. Open a second app. Try `切回记事本`. During a desktop voice share, change apps again before an edit begins. The old mark should disappear. **F8** skips an utterance. **Esc** stops the share. Check any action already sent to Windows.
3. For the [three-label request in Chinese](../README.zh-CN.md#在真实应用里试试), use `dotnet run --project src/Groundfly.Windows -c Release -- --practice` from a source checkout alongside the portable app. Verify that the labels avoid the controls and the app stays unchanged.
4. On a PC with Microsoft Simplified Chinese Speech Recognition, hold **F9** in the focused command field. Check the transcribed text, release behavior and handling of background noise. This local feature requires an installed recognizer.
5. Set up voice with a DashScope key. Check the first microphone tap, end with Esc and tap again. Revoke the grant from Settings, then check that the next call asks again. Hover over the wing and click × to exit.
6. Start a spoken game with automatic preview. Place a black stone. During the white preview, say “先等等”. Check that the ring disappears, the board still has one stone and the microphone remains active. Say “继续”. Wait for a verified white reply, then say “结束这局”. Check that the microphone and pending actions stop.
7. Select local two-player mode on the [second page](https://mountmyj.github.io/gomoku/) and enter `play gomoku here`. Verify the original tab, no new microphone session and a readable opening caption. Move the pointer while deciding where to play. During the white preview, move it again to pause. Press Esc and confirm that the history contains no white click.
8. Repeat across DPI settings and monitor layouts. Check caption legibility, keyboard focus, hotkeys and recovery after a microphone change.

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

## Groundfly 0.1.0

This section covers the earlier published ZIP. For the installer, see [Current Windows build](#current-windows-build).

[Earlier ZIP](https://github.com/Wimen/groundfly/releases/download/v0.1.0/Groundfly-0.1.0-win-x64.zip) · [Release](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) · [Source](https://github.com/Wimen/groundfly/commit/b4b3b70de6f0ff50727bc5cdfba5d2bcdd368026) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/49999591558)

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
