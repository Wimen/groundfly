<p align="center"><img src="docs/icon.png" width="70" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>Control Windows apps by voice or text from one floating bar.</strong></p>
<p align="center">
  <a href="#get-started">Download for Windows x64</a> ·
  <a href="docs/Gomoku-Match.mp4">Watch a full game</a> ·
  <a href="docs/v0.1.0/Edge-Notepad-Native.mp4">Voice demo</a> ·
  <a href="docs/architecture.md">Architecture</a> ·
  <a href="README.zh-CN.md">Simplified Chinese</a>
</p>

Ask Groundfly to play Gomoku. It opens Edge, sets up the board and invites you to play black. After your move, it marks the point it wants and names it beside the board. You can pause by voice during a spoken game or press **Esc** to end it.

<p align="center"><a href="docs/Gomoku-Match.mp4"><img src="docs/gomoku-move.png" width="740" alt="Edge shows four white stones in a row. Before clicking, Groundfly marks H9 and names it beside the board."></a></p>
<p align="center"><a href="docs/Gomoku-Match.mp4">Watch the 41-second recording</a> · <a href="docs/gomoku-invitation.png">Opening prompt</a> · <a href="docs/validation.md#one-invitation-on-the-public-board">How we tested it</a></p>

[Play from the desktop or start on an open board](#let-groundfly-wait-for-you) with Qwen 3.8 Omni. To try Groundfly without a key, open Notepad, write a heading or change the Windows text size. The interface is in Simplified Chinese and accepts the English text commands below.

<details>
<summary>Watch two Windows sessions with Qwen 3.8 (Mandarin audio)</summary>

<p align="center"><a href="docs/v0.1.0/Edge-Notepad-Native.mp4"><img src="docs/v0.1.0/Edge-Notepad.gif" width="780" alt="An arrow marks H8 in Edge. A black stone appears. Groundfly brings Notepad forward and types a heading."></a></p>

| Task | Original recording | With Mandarin captions |
| --- | --- | --- |
| Point, play, switch apps and type a heading | [Edge to Notepad · 23.6s](docs/v0.1.0/Edge-Notepad-Native.mp4) | [1080p](docs/v0.1.0/Edge-Notepad.mp4) |
| Write a note, change the time and add a reminder | [Four edits · 22.5s](docs/v0.1.0/Notepad-Native.mp4) | [1080p](docs/v0.1.0/Notepad.mp4) |

These two recordings use the [0.1.0 release code](https://github.com/Wimen/groundfly/commit/b4b3b70de6f0ff50727bc5cdfba5d2bcdd368026) and live Qwen 3.8 on hosted Windows. Each keeps one connection open for four synthetic Mandarin requests. The recorder captured the test windows and the Groundfly overlays at their measured positions. Both sessions preserve the pauses between requests and run without manual step approvals. The [Windows integration harness](docs/validation.md#voice-on-windows) sent only the test app surfaces.

The median delay from the end of speech was **1.71 s** to a visible arrow or preview across eight turns and **2.18 s** to readback across seven actions. [Timings and limits](docs/validation.md#voice-on-windows) · [Try the four edits](docs/desktop-editing.md#try-one-document)

</details>

## Get started

[**Download the Windows x64 installer**](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123817329) · [Portable ZIP](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123668770) · [File hashes and tests](docs/validation.md#current-windows-build)

**For the installer demo, start from the desktop.** The download includes voice interruption and the default board. The recording shows a newer build that displays the confirmed cell immediately and recognizes the result on a second site.

Sign in to GitHub with repository access. Both downloads contain the same unsigned app with .NET included. Quit any earlier copy first. These build links expire on January 16, 2027. [Find the latest successful build](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess) if you need a newer copy.

1. Extract the installer ZIP, run **Groundfly-Setup.exe** and choose [Install](docs/windows-setup.png), then [Finish](docs/windows-ready.png). The wing appears on your desktop. Setup adds a Start menu entry for your account. It does not start Groundfly at sign-in. For the portable ZIP, extract it to a new folder and run **Groundfly.exe**.
2. Click the wing or press **Ctrl+Alt+G**. Enter `open Notepad` and press **Enter**. If Windows restores an old document, make a blank one first.
3. Bring the bar back, enter `type Project review` and press **Enter**. Groundfly outlines the editor, types the heading and checks the result.

[Quick Start](docs/quick-start.png) appears next to the wing at first launch. Right-click the wing to reopen it.

**Quit Groundfly** by hovering over the wing and clicking [**×**](docs/dock-new-hover.png). Right-clicking the wing also opens the exit menu. **Esc** ends sharing and returns to standby. Opening the app twice leaves one wing.

## Try it in an app

**Open a browser.** Type `open browser`, `open Edge`, `open Chrome` or `open Firefox`. Groundfly reuses a matching window or starts the app, then checks which window came forward. If several match, choose one. `switch to Edge` only looks for an existing window.

Try `open Calculator`, `open Paint`, `open File Explorer` or a locally installed Word, Excel or PowerPoint. Some other apps work by exact Start menu name and require confirmation. [Supported installations and limits](docs/windows-automation.md#opening-an-application)

**Change the Windows text size.** Enter `increase Windows text size`. Review the current value and the proposed increase in Settings. Choose **Apply** or press **Esc** to leave it unchanged. Choose [Restore](docs/text-size-restore.png) on the result to return to the previous value. No key is needed. If Groundfly cannot reach the slider, follow the instructions in Windows Settings. [Preview](docs/text-size.png) · [Before and after](docs/validation.md#windows-setup-and-system-text) · [Supported settings](docs/windows-automation.md#windows-text-size)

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

For these [single moves](docs/v0.1.0/Edge-Notepad-Native.mp4), Groundfly supports the linked page in local two-player mode. It finds the intersections on screen and checks the color and position of the new stone.

### Let Groundfly wait for you

Configure Qwen and choose a starting point.

- **From the desktop**, enter `play gomoku` and approve the preview. Groundfly can open Edge, visit [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/) and select local play.
- **On an open board (latest source)**, select local two-player mode in Edge or Chrome and enter `play gomoku here`. Groundfly stays on that page. We also tested [this second board](https://mountmyj.github.io/gomoku/). The full 15 × 15 wood grid and a supported mode selector must be visible.

Wait for the invitation beside the board, then play black. Qwen chooses each white move. Move the pointer during a preview to pause. **Continue** requests a fresh look. A click already sent to the browser cannot be recalled.

**Voice stays on after a spoken invitation.** Use automatic preview with extra review off. In the [synthetic Mandarin voice test](https://github.com/Wimen/groundfly/actions/runs/50070945699/job/154366021317), Groundfly withdrew the first preview, looked again after resume and stopped with one white stone on the board. A typed game leaves the microphone off. **Esc** or **×** ends either session.

The [silent recording](docs/Gomoku-Match.mp4) begins on the empty board. In this run, setup took 14.6 seconds from the end of the spoken invitation to the first prompt. An independent test player chose random black moves. The median time from a black click to a confirmed white reply was 3.45 seconds in [this game](https://github.com/Wimen/groundfly/actions/runs/50070939736/job/154368341805). [See which moves were checked from pixels and which needed the website's result](docs/validation.md#one-invitation-on-the-public-board).

The same [task loop](docs/architecture.md#ongoing-tasks) can watch an editor. In a blank Notepad window try `collaborate Wait for me to enter four digits. Remember them. When I clear them, type them in reverse order and check the result.`

### Let the next step depend on what appears

Open a form and type a goal such as `Show the details and enter Friday in the date field that appears`. Press **Ctrl+Shift+Enter** or use the step-by-step button beside Send. Review the window preview and confirm to start.

Groundfly shows one proposed action at a time. Confirm it and wait for a check mark. Windows reads the result before the assistant sends an updated window image to decide what to do next. Press **Esc** to stop. Changes already sent to the app may remain.

Each task uses one Qwen connection for up to 60 seconds, including review time. The microphone stays off. Qwen receives the goal, verified steps and up to five images of the selected window. Earlier images remain in the same conversation. Each request can incur charges. A new task needs a new preview even if you have granted voice access.

The limit is four actions. A changed title, a changed image during approval, a lost connection, an uncertain result or a repeated target stops the task. Even an unsaved indicator in the window title can end the session. Groundfly never retries a submitted action automatically. [Scope and limits](docs/architecture.md#window-tasks)

## Start a conversation

**Live chat shares every display, visible notifications and the microphone for up to one minute.** A spoken task can then run for up to three minutes with the microphone and task images. Close sensitive content first. The wing captures nothing while idle. DashScope may charge for usage.

1. Click the gear or press **Ctrl+Alt+Shift+G** from standby. Paste a DashScope API key for Qwen in [Settings](docs/dock-setup.png) and click the blue button.
2. Hover over the wing and click the microphone. If Windows needs microphone access, follow the prompt and click the microphone again. On first use, check [microphone, screen and desktop controls](docs/share-desktop.png) and approve. The blue action label also lets you choose guidance only or ask before each step.
3. Say “Open the browser.” Wait for it to come forward, then say “Open Notepad.” Once a blank editor is in front, dictate a heading. Use the taskbar if Windows blocks a switch. [See the three-turn test](docs/validation.md#opening-apps-by-voice)

**Next time, click the microphone once.** Groundfly remembers the mode for the same Windows account, provider endpoint, key and display layout. Key storage is optional. **Shift-click** the microphone for one session with different options. Captions and secondary review stay off on a quick start. [Revoke access in Settings](docs/settings-voice-grant.png) to see the first-use prompt again. Text with a screenshot and single-utterance sharing still ask each time.

While listening, the bar shows a single status line. Hover over the status to check the capture scope and permissions. The bar warns you near the end of the session. The stop control stays visible. A switch retires the old request, even if you return to the original window. Wait for a fresh view before issuing a new request.

Groundfly shows text and marks on screen. Check the target app to confirm an edit. It does not speak replies aloud.

**Qwen 3.8 Omni** uses one DashScope key. No workspace ID is required. The client sends up to one JPEG per second. Captions and the Bailian **decision-model** are optional. Review requires a dedicated Base URL and sends requests, steps and selected app images to Bailian.

<details>
<summary>Windows controls and troubleshooting (Simplified Chinese interface)</summary>

<p align="center">
  <img src="docs/dock-new.png" height="70" alt="First launch with a configuration button">
  &nbsp;&nbsp;<img src="docs/dock-mini.png" height="70" alt="Configured wing at rest">
  &nbsp;&nbsp;<img src="docs/dock-hover.png" height="70" alt="Settings, microphone and exit on hover">
</p>

From left to right, the wing shows first launch, standby and hover. Click the wing to type or the gear to configure voice.

- If [voice disconnects](docs/dock-retry.png), click the microphone to reconnect. Hover over the wing to see the last error.
- If Windows blocks the microphone, use [Open system settings](docs/microphone-denied.png). Enable microphone access for desktop apps. If [no microphone is found](docs/microphone-missing.png), check **System → Sound → Input**. Return and click the microphone again when ready.
- If [microphone data stops](docs/dock-microphone.png), check the Windows input device and microphone permissions. Sharing ends after about three seconds without audio packets.
- For [spoken corrections](docs/microphone-interruptions.md#is-the-preview-long-enough), choose **Normal** in [settings](docs/settings-qwen.png). The three options are Slow, Normal and Fast. Fast is the default. Slower modes give you more time to interrupt a preview. This choice lasts until you exit.
- Learn how the client detects [speech over background noise](docs/microphone-interruptions.md). See the [correction test](docs/validation.md#spoken-correction) for timing and limitations.

</details>

<details>
<summary>Keys and endpoints</summary>

Paste an unmasked key in Settings. Remembering a profile is optional and uses Windows current-user encryption. To use a dedicated DashScope endpoint, copy the HTTPS pay-as-you-go Base URL ending in `/compatible-mode/v1`. Match its region to the key.

| Environment variable | Purpose |
| --- | --- |
| `DASHSCOPE_API_KEY` | Qwen or optional Bailian review |
| `DASHSCOPE_BASE_URL` | Optional dedicated URL. The public endpoint may have different model access. |
| `GROUNDFLY_REGION` | `cn` for Beijing or `sg` for Singapore |
| `GROUNDFLY_MODEL` | `qwen3.8-omni-flash-realtime` by default. The adapter also accepts `qwen3.5-omni-flash-realtime`. |

[Qwen WebSocket guide](https://www.alibabacloud.com/help/en/model-studio/omni-realtime-websocket-access)

</details>

## Stay in control

| Gesture | Effect |
| --- | --- |
| **Ctrl+Alt+G** / **Ctrl+Alt+Shift+G** | Toggle the bar / open settings from standby |
| **Shift + microphone** / **×** on the wing | Adjust voice options once / quit the app |
| **Enter** / **Shift+Enter** | Submit / preview a local action for manual confirmation |
| Hold **F9** in the bar | Dictate a short local command for up to 8 seconds. Requires a compatible Microsoft Mandarin SAPI engine. Unrecognized speech stays editable. |
| **Ctrl+Enter** / **Ctrl+Shift+Space** | Review one image with text / one image with up to 25 seconds of speech |
| **Ctrl+Shift+Enter** | Preview a [window task](#let-the-next-step-depend-on-what-appears) with manual confirmation at each step |
| **F8** / **Esc** | Skip a request in live chat / end sharing and return to standby |

In live chat, speak again or press **F8** to interrupt a pending action. If a shortcut is busy, use the button on the bar. With Qwen captions, “please stop” can cancel a pending turn. A correction can cancel the first request without issuing a replacement. Repeat the new instruction if needed. **Stopping cannot undo an action already sent to Windows.**

Local commands and Qwen preview mode can fill an empty field, continue a verified edit, toggle a checkbox, scroll, switch to a unique window or play a verified move after a short preview. Move the pointer to interrupt. Generic buttons, shortcuts and uncertain targets require review.

## Architecture

The realtime model processes the shared screen and microphone audio and proposes actions. The Windows client finds each target, draws the overlay and verifies the result. An [early outline](docs/architecture.md#from-speech-to-a-windows-action) is a visual hint. Changing apps cancels the old preview and drops queued images of the previous app.

Groundfly relies on Windows accessibility information and native input. Elevated apps, protected windows, complex editors and custom canvases may be inaccessible.

[Implementation](docs/architecture.md) · [Mermaid source](docs/flow.mmd) · [Windows diagram in Chinese](docs/windows-flow.zh-CN.png) · [Windows automation](docs/windows-automation.md)

## Build and inspect

Desktop voice uses Qwen only. The MOSS adapter remains available for [developer comparisons](docs/voice-trials.md). Users upgrading from an active MOSS profile must enter a DashScope key in Settings.

Use .NET 10 and PowerShell 7 on Windows x64. Run `./scripts/test-windows.ps1` to build, test and publish to `artifacts/app`. Run `dotnet run --project tests/Groundfly.Tests -c Release` for cross-platform checks. Push builds need no model credentials.

[Documentation](docs/README.md) · [Windows validation](docs/validation.md) · [Skydive research](docs/skydive-notes.md) · [Notices](docs/THIRD-PARTY-NOTICES.txt)

Groundfly is an independent Windows app inspired by [Skydive](https://openai.com/index/meet-skydive/) and its [launch demonstration](https://www.youtube.com/watch?v=suIHOhNhgao). Related projects include [OpenDive](https://github.com/wenfengwang/opendive), [Freefall](https://github.com/walidboulanouar/freefall), [OpenSky](https://github.com/saadkamal/opensky), [Open Skydive](https://github.com/Valen-Team/open-skydive) and [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness).
