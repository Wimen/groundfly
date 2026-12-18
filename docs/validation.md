# Windows validation

[Current candidate](#current-windows-build) · [Checks to run](#offline-checks) · [PC walkthrough](#manual-acceptance-on-a-windows-pc) · [Gomoku recording](#one-invitation-on-the-public-board) · [Earlier downloads and hashes](#earlier-windows-downloads)

## Current Windows build

**Groundfly 0.1.0 (WebRTC) is a voice-only Windows x64 candidate.** The earlier 0.1.0 download used a different transport. Identify this rebuild by its installer checksum. Clicking the wing opens setup or starts a Qwen 3.8 Omni session over [WebRTC](../src/Groundfly.Windows/Media/DesktopMedia.cs). The app has no text launcher or WebSocket fallback.

| Check | Evidence for this candidate |
| --- | --- |
| Core and build | Core and Python tests passed. The Windows app and test driver compiled on Linux. |
| Media and task loop | Passed in Chromium with real audio, video and control messages. A scripted peer supplied model replies. One connection carried the wait, edit, verification and next spoken request. The remote side decoded the changed title and sent audio after the task ended. |
| UI compatibility | The Windows build opened in Wine. Setup with synthetic values, the wing, profile controls and exit were exercised. The task UI also returned to listening twice in a harness with simulated display exclusion and unlocked desktop checks. These checks do not establish Windows device support. |
| Windows runtime | Pending. The installer, WebView2 host, microphone, app switching, monitors with different scaling and Office need a Windows run. |
| Live Qwen | Pending. All live model timings below come from earlier WebSocket builds. |

## Offline checks

On PowerShell 7.4 or later, run [test-rtc.ps1](../scripts/test-rtc.ps1) after restoring the .NET projects and installing the browser dependencies. Its default checks are local. Alternatively, run the individual commands below from the repository root with the .NET 10 SDK and Python 3. The browser tests require Playwright and Edge on Windows or Chromium on Linux. No provider key is needed.

```powershell
dotnet run --project tests/Groundfly.Tests -c Release
python -B -m unittest discover -s tests -p 'test_*.py'
python tests/browser/accessibility.py
python tests/browser/webrtc.py
python tests/browser/webrtc.py --native
python tests/browser/webrtc.py --native-task
python tests/browser/webrtc.py --native-return
python tests/browser/webrtc.py --continuation
```

The [browser driver](../tests/browser/webrtc.py) loads the [production peer](../src/Groundfly.Windows/Media/peer.js). The default cases cover media, playback, malformed frames, backpressure and disconnects. For browsers that block direct connections, use a local TCP TURN relay with `--relay-port` and `RTC_TEST_RELAY`.

- `--native` runs the [C# conversation](../tests/Groundfly.Tests/RtcLoopback.cs) through Chromium. A pipe stands in for WebView2.
- `--native-task` waits for a simulated user to open a draft. Playwright enters the proposed text and reads it back. The receiving peer checks that text appears in the decoded video. The test requires three decisions, four receipts and a clean close.
- `--native-return` uses a second synthetic voice request on the original tracks after restoring ordinary tools. The remote peer must decode a fresh random target and confirm that spoken output resumes. A wrong image and a disabled playback gate both fail the test.
- `--continuation` generates a new button code after the first tool receipt. It checks both text and tool replies, and rejects a stale code, missing tool, timeout or second utterance. An encoder acknowledgement cannot establish what a model saw.

### Reproduce the window task tests

Use an unlocked, disposable Windows desktop with PowerShell 7.4 and the Evergreen WebView2 Runtime. Keep the test windows in front.

```powershell
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --rtc-host
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --accessibility-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --dispatch-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-images
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task
```

[`--rtc-host`](../tests/Groundfly.Windows.Tests/RtcHostTests.cs) checks local offers, shared pixels, cancellation and profile cleanup without signaling a provider. [The accessibility fixture](../tests/Groundfly.Windows.Tests/ChromiumAccessibilityTests.cs) checks foreground ownership and requests for the renderer subtree. Its simulated Windows control is separate from the CDP test against a real Chromium browser. The dispatch and window checks cover stale input and annotations. In the [form fixture](../tests/Groundfly.Windows.Tests/WindowTaskScenario.cs), `--window-task-images` lets the child form update itself. `--window-task` requires actual Windows input and rejects a changed target before dispatch.

### Published app and test host

The [Windows workflow](../.github/workflows/windows.yml) runs [test-windows.ps1](../scripts/test-windows.ps1) on a disposable desktop.

| Entry point | What the test exercises |
| --- | --- |
| [`--wing-smoke`](../tests/Groundfly.Windows.Tests/WingSmoke.cs) | The driver launches the published `Groundfly.exe` with no arguments. It checks setup, hotkeys, the permission or microphone-help screen, and exit. It never grants access or calls a model. |
| `--floating`, `--fixture-text-size`, `--fixture-office` | A [development host](../tests/Groundfly.Windows.Tests/TypedFixture.cs) accepts typed requests under a temporary profile. Tests exercise Notepad handoff, Settings readback and restoration, or saved Writer and Calc documents. The published app rejects `--typed-fixture`. |

Select `installer_only` for setup, reinstall and removal. The `match_only` job needs internet access to reach public boards. With a successful main build as `source_run`, it checks the downloaded wing, then runs typed board and text-size tests on the development host. See [Office validation](office-validation.md) for LibreOffice, Word and Excel.

## Optional live checks

The explicit PowerShell switch `./scripts/test-rtc.ps1 -QwenContinuation` runs the local checks first. It requires a correct fresh label and a second tool invocation from the provider.

These [WebRTC probes](../tests/browser/webrtc.py) use provider quota. For an authorized test, set `DASHSCOPE_API_KEY` and the dedicated Beijing HTTPS `DASHSCOPE_BASE_URL`. Each probe uses synthetic media in one session capped at 30 seconds.

- `python tests/browser/webrtc.py --qwen` checks the provider media connection.
- `python tests/browser/webrtc.py --qwen-continuation` checks a new on-screen code after a tool result, without more speech. A correct text reply can satisfy `freshVideo`. Require `desktopFollowUp` for a second completed tool call.

### Optional live Qwen window probe

For the older WebSocket path, select `window-task` and Qwen in [Model comparison](../.github/workflows/compare.yml), with recording off. An [earlier live form run](https://github.com/Wimen/groundfly/actions/runs/50016184228/job/154177785435) recorded three decisions and two receipts. [Native input](https://github.com/Wimen/groundfly/actions/runs/50016185208/job/154177780502) was tested separately. See [voice trials](voice-trials.md) for the other comparison scenarios.

## Manual acceptance on a Windows PC

1. Install as a standard user with a fresh profile. Click the wing or press **Ctrl+Alt+G**. Setup should ask for a Beijing API key and workspace API host or Base URL.
2. Decline the first permission request and check that the wing returns to idle. Approve on the next attempt. Once **正在听** appears, ask to open the browser, open Notepad and type a title. Check focus and the exact text.
3. Ask for a marker on each monitor and check alignment at different display scales. During an edit preview, move the pointer or press **F8**. Confirm the pending edit stops. Check any input already delivered.
4. Ask to increase Windows text size. Cancel the first preview. Try again, approve and restore the original value. If Windows denies access, expect guidance and no change.
5. Invite Groundfly to play Gomoku. Wait for the opening prompt, play black and check that only one white stone follows. Interrupt the next preview by voice, resume and verify a fresh proposal before any click.
6. Complete a continuous task. Wait for the ordinary listening surface to return. Ask for an arrow on a different window. Verify the aim, a single microphone indicator and working F8 and Esc. If spoken replies are enabled, listen for echo and interrupt one reply.
7. Press **Esc** to end the session. Click the microphone again with the same account and displays. Check that consent is remembered. Revoke it in Settings and confirm the next start asks again. Exit from the wing menu and verify the app stays closed.

## Earlier Windows evidence

The live Qwen trials used WebSockets, synthetic speech or typed goals and controlled test images. The [full run archive](https://github.com/Wimen/groundfly/blob/8b59ca69ea8779e05205aaffe5c4f627df529211/docs/validation.md) preserves the per-turn timings, failures and job links.

### Opening apps by voice

[One three-turn session](https://github.com/Wimen/groundfly/actions/runs/50048465693/job/154288479813) opened Edge, opened Notepad and wrote a heading. Windows verified the results 2.74, 2.23 and 2.02 seconds after the corresponding utterances. The first two images were synthetic. The final one showed the verified blank editor.

### Voice on Windows

[Edge to Notepad](v0.1.0/Edge-Notepad-Native.mp4) · [Four edits](v0.1.0/Notepad-Native.mp4) · [Edge log](https://github.com/Wimen/groundfly/actions/runs/49999614235/job/154122460588) · [Editing log](https://github.com/Wimen/groundfly/actions/runs/49999655366/job/154122597171)

Each [earlier 0.1.0](#groundfly-010) recording used one connection and four synthetic Mandarin requests. The median delay from speech end to a mark or preview was **1.71 seconds** across eight turns. Seven actions reached verified readback in a median **2.18 seconds**. Both videos preserve the waits and combine test windows with overlays at their measured positions. The Edge clip shows one requested move.

### Spoken correction

In [one correction over background noise](https://github.com/Wimen/groundfly/actions/runs/49999725085/job/154122830000), the client cancelled the pending edit 34 ms after the first audible correction block. Only the replacement reached the editor.

### Windows setup and system text

The [installer run](https://github.com/Wimen/groundfly/actions/runs/50067905941/job/154355393771) verified install, payload hashes, shortcuts, exit, reinstall and removal. The [Settings test](https://github.com/Wimen/groundfly/actions/runs/50049686499/job/154292636156) checked the slider and persisted value at [100%](windows-text-100.png), [120%](windows-text-120.png) and [110% after Restore](windows-text-110-restored.png), then returned to 100%. A [live spoken request](https://github.com/Wimen/groundfly/actions/runs/50047864320/job/154286443698) increased text to 110%. [Manual takeover](https://github.com/Wimen/groundfly/actions/runs/50046398967/job/154281439841) preserved the user's pending change.

### One invitation on the public board

[Watch the game](Gomoku-Match.mp4) · [Opening invitation](gomoku-invitation.png) · [Move preview](gomoku-before.png) · [Verified stone](gomoku-checked.png) · [Source 2111c1e](https://github.com/Wimen/groundfly/commit/2111c1ea3c34dded2cdc0c852744368da8005db0)

**Qwen chose each white move.** In the spoken trial, one invitation started a separate visual planning session. An [independent test player](../tests/browser/collaboration.py) played black at random and checked the site's move history. The Windows client supplied board images and visible facts, validated proposals and clicked.

| Earlier live trial | White moves | Median black click to white receipt |
| --- | --- | ---: |
| [Spoken invitation from the desktop](https://github.com/Wimen/groundfly/actions/runs/50070939736/job/154368341805) | H8 H7 H6 H5 H9 | 3.45 s |
| [Typed invitation on a second open site](https://github.com/Wimen/groundfly/actions/runs/50070933098/job/154365967800) | L12 K12 K13 L13 M12 N12 O12 | 3.64 s |

The silent 40.6-second recording starts at the empty board. It omits the 14.60 seconds from speech ending to the opening prompt, including browser launch and navigation. The app checked the first four white stones against the pixels. A dialog blocked the final grid check, so the app used the site's move list. On the second site the app confirmed only the winner at the end. The observer verified every move independently.

The [older installer build 2a5524a](#earlier-windows-downloads) [finished on the default page](https://github.com/Wimen/groundfly/actions/runs/50068110551/job/154356128081) but [missed the result on the second site](https://github.com/Wimen/groundfly/actions/runs/50067909359/job/154355415529). The two games above used newer source. Its [full Windows suite](https://github.com/Wimen/groundfly/actions/runs/50070936312/job/154365963328) timed out during a foreground switch, so that run produced no installer.

In the [pause and resume trial](https://github.com/Wimen/groundfly/actions/runs/50070945699/job/154366021317), speech interrupted the first preview before any click. After resume Qwen proposed the same square from a fresh image. Only that second proposal produced a click.

#### What the board image contributes

[With client-supplied board facts withheld](https://github.com/Wimen/groundfly/actions/runs/50064827612/attempts/2), three proposals failed validation after four white moves. Play stopped. A [run with facts](https://github.com/Wimen/groundfly/actions/runs/50064831946/job/154344738204) finished, but the openings differed. These games cannot isolate the effect of the extra context.

#### Where the wait went

Across [three earlier games](https://github.com/Wimen/groundfly/blob/8b59ca69ea8779e05205aaffe5c4f627df529211/docs/validation.md#earlier-timing-sample), ten replies on an existing visual connection took a median 3.45 seconds. Six that required a new visual connection took 5.47 seconds. Both measurements include preview and readback.

### Remembering a previous screen

In a [Notepad trial](https://github.com/Wimen/groundfly/actions/runs/50038193278/job/154253205371) and [repeat](https://github.com/Wimen/groundfly/actions/runs/50040676909/job/154261732578), Qwen saw random digits, waited for the editor to clear and wrote them backwards. The prompt contained neither the digits nor the answer.

### Tracking a changed button

When a target [moved and changed name](https://github.com/Wimen/groundfly/actions/runs/50045209660/job/154277361315) or [another button turned blue](https://github.com/Wimen/groundfly/actions/runs/50044039770/job/154273313984), Windows verified the final circle and zero clicks.

#### Late movement with unchanged labels

In [three late swaps](https://github.com/Wimen/groundfly/blob/8b59ca69ea8779e05205aaffe5c4f627df529211/docs/validation.md#late-movement-with-unchanged-labels), Qwen returned three correct labels and three stale or misplaced points. Windows UI Automation matched the name and placed all three circles correctly.

#### When the original screen returns

An [offline regression](../tests/Groundfly.Tests/LiveIntentTests.cs) changes a window from A to B and back to A while a proposal is pending. The observed intermediate change invalidates automatic approval.

### Short decisions

In an [eight-case comparison](https://github.com/Wimen/groundfly/actions/runs/50040681455/job/154261748446), Qwen scored 8/8, the separate decision model 7/8 and Qwen with a veto 8/8. The extra call took a median 445 ms. These were synthetic questions with no desktop input.

## Earlier Windows downloads

Both unsigned builds reported 0.1.0. Check a file with `Get-FileHash .\Groundfly.exe -Algorithm SHA256` and compare it with the matching row. GitHub Actions artifacts require sign-in and expire.

[Installer ZIP](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123817329) · [Portable ZIP](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123668770) · [Source 2a5524a](https://github.com/Wimen/groundfly/commit/2a5524a18a6a67a7308cbdec0d0754ce8f25f8da) · [Build log](https://github.com/Wimen/groundfly/actions/runs/50067905941/job/154355393771)

| File from 2a5524a | SHA-256 |
| --- | --- |
| Groundfly-Setup-win-x64.zip | `d4a4cf739500e89e7d74944eb175020d5b1e418686093440a7f553bd3fd295e3` |
| Groundfly-Setup.exe | `c22a5f78da7d438c88f3bd750c021117f419f8b5a2c25983fad8b9899645f593` |
| Groundfly-win-x64.zip | `f5ea1365fb540147af54953c22d9e9737c0745e64425a6d829ad0fc9a4f3ff79` |
| Groundfly.exe | `241cac4268b7a97f022b92069748c68c538f25bd46f29e176ff423db4c9b9b3f` |

### Groundfly 0.1.0

[Release ZIP](https://github.com/Wimen/groundfly/releases/download/v0.1.0/Groundfly-0.1.0-win-x64.zip) · [Release notes](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) · [Source b4b3b70](https://github.com/Wimen/groundfly/commit/b4b3b70de6f0ff50727bc5cdfba5d2bcdd368026) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/49999591558)

| File from b4b3b70 | SHA-256 |
| --- | --- |
| Groundfly-0.1.0-win-x64.zip | `2fae478a678a9cae8d1820fa32fd7700c6a57ce072704f4c4b868f9af6cee7fd` |
| Groundfly.exe | `916c9f67fcd01e3781058c0e0e1c941364e55e6c75da585b602fb0b6f7e036ce` |
