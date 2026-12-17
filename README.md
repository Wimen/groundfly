<p align="center"><img src="docs/icon.png" width="70" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>Control Windows apps by voice or text from one floating bar.</strong></p>
<p align="center">
  <a href="#get-started">Download for Windows x64</a> ·
  <a href="docs/v0.1.0/Edge-Notepad-Native.mp4">25-second demo (Mandarin)</a> ·
  <a href="docs/architecture.md">Architecture</a> ·
  <a href="README.zh-CN.md">Simplified Chinese</a>
</p>

Mark the center of a Gomoku board in Edge, place a stone, then switch to Notepad to record the move. Groundfly follows the active app. Press **F8** to skip a voice request or **Esc** to stop sharing.

The Windows interface is in Simplified Chinese. You can try the **English text commands** below without an API key.

<details>
<summary>Watch two Windows sessions with Qwen 3.8 (Mandarin audio)</summary>

<p align="center"><a href="docs/v0.1.0/Edge-Notepad-Native.mp4"><img src="docs/v0.1.0/Edge-Notepad.gif" width="780" alt="An arrow marks H8 in Edge. A black stone appears. Groundfly brings Notepad forward and types a heading."></a></p>

| Task | Original recording | With Mandarin captions |
| --- | --- | --- |
| Point, play, switch apps and type a heading | [Edge to Notepad · 25s](docs/v0.1.0/Edge-Notepad-Native.mp4) | [1080p](docs/v0.1.0/Edge-Notepad.mp4) |
| Write a note, change the time and add a reminder | [Four edits · 22s](docs/v0.1.0/Notepad-Native.mp4) | [1080p](docs/v0.1.0/Notepad.mp4) |

These two recordings use Groundfly 0.1.0 and live Qwen 3.8 on hosted Windows. Each keeps one connection open for four synthetic Mandarin requests. The test shared only the test apps and preserved the time between instructions. Neither session needed a click to confirm a step.

The median delay from the end of speech was **1.69 s** to a visible arrow or preview across eight turns and **2.17 s** to readback across seven actions. [Timings and limits](docs/validation.md#voice-on-windows) · [Try the four edits](docs/desktop-editing.md#try-one-document)

**Earlier recordings**

- [Edge to Notepad](docs/Groundfly-Handoff-Native.mp4) · [GIF](docs/Groundfly-Handoff-Native.gif) · [Six sessions](docs/qwen-handoff.md)
- [Notepad and form corrections](docs/Groundfly-Qwen-Windows.mp4) used live Qwen responses and one scripted approval. [All eight runs](docs/qwen-desktop.md)
- [App switching and Gomoku](docs/Groundfly-Windows.mp4) used scripted meeting events and local commands for [Notepad](docs/notepad.mp4) and [Edge](docs/gomoku.mp4).

</details>

## Get started

[**Download Groundfly 0.1.0 for Windows x64**](https://github.com/Wimen/groundfly/releases/download/v0.1.0/Groundfly-0.1.0-win-x64.zip) · [Release notes](https://github.com/Wimen/groundfly/releases/tag/v0.1.0)

Sign in with repository access. The ZIP includes .NET. The executable is unsigned.

1. Extract the ZIP, check the [file hashes](docs/validation.md) and run **Groundfly.exe** as a standard user.
2. Open a blank document in classic Notepad. Click the floating wing or press **Ctrl+Alt+G**.
3. Enter `type Project review` in the bar and press **Enter**. Groundfly outlines the editor, types the heading and checks the result.

## Try it in an app

**Try a screen note.** Enter each command separately in the bar. No key is needed. The note stays above the app and leaves the document untouched.

```text
screen note I can hear you
mark larger
mark red
mark text Ready for review
mark top_right
mark clear
```

**Continue in Notepad.** Keep the bar open and wait for each edit to appear before entering the next command.

| Command | Result |
| --- | --- |
| `new line Friday at 3 pm` | Add a second line below the heading. |
| `replace last Thursday at 10 am` | Change the meeting time and keep the heading. |
| `append , Room 4` | Add the room after the time, including the comma. |

You should see two lines in Notepad.

~~~text
Project review
Thursday at 10 am, Room 4
~~~

Groundfly can revise only the text it wrote and verified in the same editor. Switching apps or changing that text yourself ends the sequence. [Editor compatibility and limits](docs/desktop-editing.md)

**Navigate and annotate.** Use the names that the current app exposes to Windows accessibility tools.

| Command | Result |
| --- | --- |
| `switch to Notepad` | Bring an open Notepad window forward. Choose one if several match. |
| `arrow Save` or `circle Export` | Mark a control without activating it. |
| `scroll down` | Move down the page. A keyboard fallback asks first. |
| `key ctrl+f` | Preview the Find shortcut for approval. |

On a form with controls named Name, Email and Save, this command displays three numbered instructions at once. It leaves the form unchanged.

`guide Name:Start here; Email:Use work email; arrow Save:Finish here`

Use `mark 2 red`, `mark 2 text Enter your work email` and `mark 2 left` to revise the second label. After `mark 1 clear`, the second label still responds to 2. Labels avoid the bar and nearby controls. Changing a label never moves its target.

**Try the board from the recording.** Open [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/) in Edge or Chrome. Choose local two-player mode and keep the entire 15 × 15 board visible. On an empty board, enter `arrow H8` to mark the center. Check the arrow, then enter `click H8` to play the first black stone.

Groundfly checks the stone’s color and position against the visible grid. The board adapter supports local play on this specific page. [Watch the move](docs/gomoku.mp4) · [View the screenshot](docs/gomoku.png) · [Results for 40 moves](docs/validation.md#reproducible-windows-evidence)

### Let the next step depend on what appears

**Feature branch builds only.** Open a form, type a goal such as `Show the details and enter Friday in the field matching the new color`, then press **Ctrl+Shift+Enter** or select **分步** beside Send. Review the single window and the provider. Choose **开始分步** to begin.

Groundfly shows one proposed action at a time. Confirm it and wait for a check mark. Windows reads the result before the assistant sends an updated window image to decide what to do next. Press **Esc** to stop. Changes already sent to the app may remain.

The microphone stays off. The selected provider receives the goal, verified step labels and up to five images of that window in 60 seconds. Each request can incur charges. The limit is four actions. A changed window title, an image change during approval, an uncertain result or a repeated target stops the task. Even an app adding a mark for unsaved changes to its title can end the session. [Scope and limits](docs/architecture.md#window-tasks)

## Start a conversation

**Live sharing includes every display, the microphone and visible notifications for up to 60 seconds.** Close sensitive content first. The wing captures nothing while idle. Providers may charge for usage.

1. Click the gear or press **Ctrl+Alt+Shift+G** from standby. [Choose a provider](docs/dock-setup.png), paste its key and click the blue button at the bottom.
2. Hover over the wing and click the microphone. Check the [desktop preview](docs/share-desktop.png), provider and permissions. The second permission option limits the model to guidance. Click the blue microphone button to start.
3. With Notepad open behind Edge, ask Groundfly to switch to Notepad. Wait for the editor to come forward before dictating a heading. If Windows blocks the switch, select the app on the taskbar.

While listening, the bar shows a single status line. Hover over the status or sharing timer to check the capture scope and permissions. The countdown and stop control stay visible. A switch retires the old request, even if you return to the original window. Wait for a fresh view before issuing a new request.

Groundfly shows text and marks on screen. Check the target app to confirm an edit. This preview has no spoken playback.

| Provider | Setup | Behavior |
| --- | --- | --- |
| **Qwen 3.8 Omni** · default | DashScope API key. No workspace ID required. | Up to one JPEG per second. [Quick previews](docs/voice-trials.md) for supported actions. Optional speech recognition adds early captions and may cost extra. |
| **MOSS-Live 1.1** · experimental | [MOSS API key](docs/dock-setup-moss.png) | Up to five VP8 frames per second, with built-in transcripts. Each app edit needs approval. |

Either model can propose actions. The optional Bailian **decision-model** reviews proposals from either provider. It is off by default. Enabling it requires a DashScope key and a dedicated Base URL, and sends requests, steps and selected app images to Bailian. Groundfly never switches providers automatically.

<details>
<summary>Windows controls and troubleshooting (Simplified Chinese interface)</summary>

<p align="center">
  <img src="docs/dock-new.png" height="70" alt="First launch with a configuration button">
  &nbsp;&nbsp;<img src="docs/dock-mini.png" height="70" alt="Configured wing at rest">
  &nbsp;&nbsp;<img src="docs/dock-hover.png" height="70" alt="Settings and Voice on hover">
</p>

From left to right, the wing shows first launch, standby and hover. Click the wing to type or the gear to configure voice.

- If [voice disconnects](docs/dock-retry.png), click the microphone to reconnect. Hover over the wing to see the last error.
- If [microphone data stops](docs/dock-microphone.png), check the Windows input device and microphone permissions. Sharing ends after about three seconds without audio packets.
- For [spoken corrections](docs/microphone-interruptions.md#is-the-preview-long-enough), try **0.85 s** in [settings](docs/settings-qwen.png). The default preview is 0.43 s. The maximum is 1.5 s. This setting lasts until you exit.
- Learn how the client detects [speech over background noise](docs/microphone-interruptions.md). [Qwen correction tests](docs/qwen-corrections.md) describe the original issue.

</details>

<details>
<summary>Keys and endpoints</summary>

Paste an unmasked key in Settings. Remembering a profile is optional and uses Windows current-user encryption. To use a dedicated DashScope endpoint, copy the HTTPS pay-as-you-go Base URL ending in `/compatible-mode/v1`. Match its region to the key.

| Environment variable | Purpose |
| --- | --- |
| `GROUNDFLY_PROVIDER` | `qwen` or `moss`. Qwen is the default unless only a MOSS key is present. |
| `DASHSCOPE_API_KEY` | Qwen or optional Bailian review |
| `DASHSCOPE_BASE_URL` | Optional dedicated URL. The public endpoint may have different model access. |
| `GROUNDFLY_REGION` | `cn` for Beijing or `sg` for Singapore |
| `GROUNDFLY_MODEL` | `qwen3.8-omni-flash-realtime` by default. The adapter also accepts `qwen3.5-omni-flash-realtime`. |
| `MOSS_API_KEY` | MOSS-Live 1.1 |

[Qwen WebSocket guide](https://www.alibabacloud.com/help/en/model-studio/omni-realtime-websocket-access) · [MOSS Live API (Chinese)](https://platform.moss.cn/docs/reference/moss-live/)

</details>

## Stay in control

| Gesture | Effect |
| --- | --- |
| **Ctrl+Alt+G** / **Ctrl+Alt+Shift+G** | Toggle the bar / open settings from standby |
| **Enter** / **Shift+Enter** | Submit / preview a local action for manual confirmation |
| Hold **F9** in the bar | Dictate a short local command for up to 8 seconds. Requires a compatible Microsoft Mandarin SAPI engine. Unrecognized speech stays editable. |
| **Ctrl+Enter** / **Ctrl+Shift+Space** | Review one image with text / one image with up to 25 seconds of speech |
| **Ctrl+Shift+Enter** | Preview a [window task](#let-the-next-step-depend-on-what-appears) with manual confirmation at each step |
| **F8** / **Esc** | Skip the current live request / end sharing and return to standby |

Speak again or press **F8** to interrupt a pending action. If a shortcut is busy, use the button on the bar. With Qwen captions or MOSS transcription, “please stop” can cancel a pending turn. A correction can cancel the first request without issuing a replacement. Repeat the new instruction if needed. **Stopping cannot undo an action already sent to Windows.**

Local commands and Qwen preview mode can fill an empty field, continue a verified edit, toggle a checkbox, scroll, switch to a unique window or play a verified move after a short preview. Move the pointer to interrupt. Generic buttons, shortcuts and uncertain targets require review.

## Architecture

The realtime model processes the shared screen and microphone audio and proposes actions. The Windows client finds each target, draws the overlay and verifies the result. An [early outline](docs/open-skydive.md) is a visual hint. Changing apps cancels the old preview and drops queued images of the previous app.

Groundfly relies on Windows accessibility information and native input. Elevated apps, protected windows, complex editors and custom canvases may be inaccessible.

[Implementation](docs/architecture.md) · [Mermaid source](docs/flow.mmd) · [Windows diagram in Chinese](docs/windows-flow.zh-CN.png) · [Automation references](docs/windows-automation.md)

## Build and inspect

Use .NET 10 and PowerShell 7 on Windows x64. Run `./scripts/test-windows.ps1` to build, test and publish to `artifacts/app`. Run `dotnet run --project tests/Groundfly.Tests -c Release` for cross-platform checks. Push builds need no model credentials.

[Windows evidence](docs/validation.md) · [Skydive reports](docs/skydive-notes.md) · [OpenDive research and proposed tests](docs/skydive-notes.md#what-opendive-found-in-skydive) · [Notices](docs/THIRD-PARTY-NOTICES.txt)

Groundfly is an independent Windows app inspired by [Skydive](https://openai.com/index/meet-skydive/) and its [launch demonstration](https://www.youtube.com/watch?v=suIHOhNhgao). Related projects include [OpenDive](https://github.com/wenfengwang/opendive), [Freefall](https://github.com/walidboulanouar/freefall), [OpenSky](https://github.com/saadkamal/opensky), [Open Skydive](docs/open-skydive.md) and [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness).
