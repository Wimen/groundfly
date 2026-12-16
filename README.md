<p align="center"><img src="docs/icon.png" width="70" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>A voice and text assistant that stays with you across Windows apps.</strong></p>
<p align="center">
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="#get-started">Download for Windows x64</a> ·
  <a href="docs/Groundfly-Edge-Notepad-Native.mp4">Edge to Notepad</a> ·
  <a href="docs/Groundfly-Edge-Notepad.mp4">Captioned version</a> ·
  <a href="docs/architecture.md">Architecture</a>
</p>

Ask Groundfly to point to the center of a Gomoku board in Edge. Check the arrow before asking it to play. Then ask it to switch to Notepad and dictate a title. The same floating control follows the active app. There is no window picker at startup.

<p align="center"><a href="docs/Groundfly-Edge-Notepad-Native.mp4"><img src="docs/Groundfly-Edge-Notepad-Native.gif" width="780" alt="An arrow points to H8 in Edge. A black stone appears. The bar stays on screen as Notepad opens in front and receives the dictated title."></a></p>

[**Watch with sound**](docs/Groundfly-Edge-Notepad-Native.mp4) · [1080p with Mandarin captions](docs/Groundfly-Edge-Notepad.mp4) · [Measurements and failed runs](docs/qwen-continuation.md)

In Notepad, dictate a heading, add a line and change Friday afternoon to Thursday morning. Append a reminder without retyping the note. [Watch the four edits](docs/Groundfly-Notepad-Native.mp4) · [With Mandarin captions](docs/Groundfly-Notepad.mp4) · [Try the same phrases](docs/desktop-editing.md#try-one-document)

Both recordings are from preview 4. Each uses one live Qwen 3.8 connection on hosted Windows. You hear four synthetic Mandarin requests at their original pace, with all wait time preserved. No step needs a manual approval after setup in these sessions. The tests send only verified app images. Desktop sharing in the app covers the entire desktop.

Across these recordings and two repeats, the [median time from speech end to a preview](docs/qwen-continuation.md#what-a-user-can-expect) was **1.62 seconds** for 16 requests. For the 14 desktop changes, the median from speech end to verified readback was **2.13 seconds**. This small sample excludes connection time.

The floating bar shows the verified result as soon as Windows confirms it. “仅回答，未操作” means the model replied without taking action. Wait for the app to update before the next request. Press **F8** to skip the current request or **Esc** to stop sharing.

<details>
<summary>More recordings</summary>

[Previous handoff recording](docs/Groundfly-Handoff-Native.mp4) · [Previous animation](docs/Groundfly-Handoff-Native.gif) · [Six earlier sessions](docs/qwen-handoff.md)

[Notepad, two form edits and a correction](docs/Groundfly-Qwen-Windows.mp4) use live Qwen responses. The correction includes one scripted approval. [See all eight runs.](docs/qwen-desktop.md)

[App switching and Gomoku](docs/Groundfly-Windows.mp4) uses scripted events for the meeting and local commands for [Notepad](docs/notepad.mp4) and [Edge](docs/gomoku.mp4).

</details>

## Get started

**For the recorded demo**, use [preview 4](docs/validation.md#040-preview4). It passed Windows startup and live Qwen checks.

**For testing corrections and F8**, try [preview 5](docs/validation.md#040-preview5). Its core checks passed. Windows startup and live voice checks on this exact build are pending.

1. Sign in with repository access. [Download the Windows x64 ZIP for 0.4.0-preview.5](https://github.com/Wimen/groundfly/raw/4107d89bb08bd13e7a0f04e4ecb6b35d5f9cc2ba/Groundfly-0.4.0-preview.5-win-x64.zip) or use the download icon on the [GitHub file page](https://github.com/Wimen/groundfly/blob/4107d89bb08bd13e7a0f04e4ecb6b35d5f9cc2ba/Groundfly-0.4.0-preview.5-win-x64.zip). The [private draft](https://github.com/Wimen/groundfly/releases/tag/untagged-6d4784f9009a2aa67887) needs write access. The **Groundfly-win-x64** artifact in a [recent build](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess) may come from another commit.
2. Extract the ZIP. Check `SHA256SUMS.txt` and run **Groundfly.exe** as a standard user. The unsigned x64 build includes .NET. Follow your device policy.
3. Click the wing or press **Ctrl+Alt+G**. The interface is in Chinese. Type `输入 项目复盘` over a blank Notepad document and press **Enter**. The assistant outlines the editor, writes the four characters and reads back the result. This command needs no key.

<p align="center">
  <img src="docs/dock-new.png" height="70" alt="First launch with a configuration button">
  &nbsp;&nbsp;<img src="docs/dock-mini.png" height="70" alt="Configured wing at rest">
  &nbsp;&nbsp;<img src="docs/dock-hover.png" height="70" alt="Settings and Voice on hover">
</p>

## Try it in an app

| What you want | What to enter | What happens |
| --- | --- | --- |
| Continue a new note | `另起一行 周五下午开会`, then `上一句改成 周四上午开会` | Keep the heading. Change only the last segment Groundfly wrote. [Try four turns](docs/desktop-editing.md) in a compatible multiline editor. |
| Go back to a note | `切回记事本` | Groundfly restores a matching open window. If there are several, choose one locally. |
| Explain a form | `指一下第二个保存，旁边写上先保存草稿` | An arrow and a short label appear beside the second accessible Save control. |
| Correct the pointer | `换成上面那个` | The mark moves to the preceding matching control if the reference is still valid. |
| Show a sequence | `指引 会议主题：先填名称；显示议程：按需勾选；指向 预览：最后查看` | Three numbered marks appear together on the [sample meeting form](docs/validation.md). |
| Navigate a page | `向下翻`, then `再往下一点` | A verified scroll can be repeated on the same container. A keyboard fallback asks first. |

**Try the browser demo.** Open [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/) in Edge or Chrome. Choose **与朋友对战** for local play and keep the entire 15×15 board visible. Try `在棋盘左上角画个箭头` to mark the top left, then `指一下棋盘正中央，旁边写上改到这里` to annotate the center. Play the first black stone with `在棋盘正中央落一颗黑子` or `落子 H8`. Groundfly measures the grid from the visible pixels and checks the color and position of the new stone. This adapter supports that specific page. All [40 local test moves](docs/validation.md#reproducible-windows-evidence) were verified, with a median of 1.21 s from command to readback including the preview.

<p align="center"><a href="docs/gomoku.mp4"><img src="docs/gomoku.png" width="720" alt="Groundfly points to a named intersection on the public 15 by 15 board in Edge."></a></p>

## Start a conversation

Click **配置** to [set up a model](docs/dock-setup.png). Once configured, the wing collapses. Hover to reveal settings and the microphone. Click the microphone, check the [desktop preview](docs/share-desktop.png) and click **开始语音**. You can switch apps while the session stays open. With Notepad open behind Edge, say “请帮我切换到记事本”. Wait for the editor to come forward and say “请输入开局记录”. Leave the keyboard focus in the app. If Windows refuses activation, use the taskbar to select it. Say “会议主题输入项目复盘，然后勾选显示议程” over the meeting form. Enable live captions to see an outline while you speak. With captions off, Qwen may still [outline a named control](docs/open-skydive.md) as the first complete step arrives.

**Correcting a request** · Preview 5 can pick up a new utterance over [steady background noise and short taps](docs/microphone-interruptions.md). A correction can stop a pending edit. Once Windows has accepted the edit, check the result before asking for another change. For very quiet speech, use **F8** to skip the current turn. When the shortcut is unavailable, click **跳过本轮** on the bar.

For [spoken corrections](docs/microphone-interruptions.md#is-the-preview-long-enough), try **0.85 s** in [settings](docs/settings-qwen.png) after setup. The default is 0.43 s. The longest wait is 1.5 s. This preference lasts until you exit. If the wing shows [语音已中断](docs/dock-retry.png), click the microphone to start again.

If the wing shows [**没收到麦克风数据**](docs/dock-microphone.png), check the Windows input device and microphone permissions. Groundfly stops sharing after about three seconds without audio packets. A quiet room still produces packets. Hover over the wing to read a recent failure again.

| Model | Setup | When to choose it |
| --- | --- | --- |
| **Qwen 3.8 Omni** · default | A DashScope API key. A matching dedicated Base URL is optional. No workspace ID. | Quick edit previews in the [paired tests](docs/voice-trials.md). [Correction tests](docs/qwen-corrections.md) informed the new speech detector. Optional ASR enables early captions and can cost extra. |
| **MOSS-Live 1.1** · experimental | A [MOSS API key](docs/dock-setup-moss.png). | Built-in transcripts, corrections and a faster video feed. Each change needs confirmation. |

Both models understand the screen and audio and can propose actions. **Bailian decision-model** is a separate, optional review for either model. It is off by default and needs a DashScope key and a dedicated Base URL. Enabling it also shares requests, steps and selected app images with Bailian. There is no automatic provider fallback.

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

[Qwen WebSocket guide](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) · [MOSS Live API](https://platform.moss.cn/docs/reference/moss-live/)

</details>

## Stay in control

| Gesture | Effect |
| --- | --- |
| **Ctrl+Alt+G** / **Ctrl+Alt+Shift+G** | Toggle the bar / open settings from standby |
| **Enter** / **Shift+Enter** | Submit / preview a local action for manual confirmation |
| Hold **F9** in the bar | Dictate a short local command for up to 8 seconds. Requires a compatible Microsoft Mandarin SAPI engine. Unrecognized speech stays editable. |
| **Ctrl+Enter** / **Ctrl+Shift+Space** | Review one image with text / one image with up to 25 seconds of speech |
| **F8** / **Esc** | Skip the current live request / end sharing and return to standby |

Speak again or press **F8** to interrupt. If another app owns a shortcut, the control shows a clickable alternative. With Qwen captions enabled or MOSS native transcription, a complete “先停一下” or “please stop” can withdraw a pending turn. Transcripts can arrive late. A correction may stop the first action without producing a replacement. In that case, give the new instruction again.

The wing captures nothing while idle. **Live desktop sharing includes all displays and notifications** for up to 60 seconds. Close sensitive content first. Providers can charge for usage. Qwen receives up to one JPEG per second. MOSS negotiates up to five VP8 frames per second. Responses appear as text and on-screen marks. Voice playback is unavailable.

Direct local commands and Qwen desktop preview mode can fill an empty field, [continue the last verified edit](docs/desktop-editing.md), change a checkbox, scroll, switch to a unique app or play a verified move after a short preview. The default is 430 ms. Change the text or move the pointer to interrupt the preview. Generic buttons, shortcuts and uncertain targets require review. **只做指引** limits model output to guidance. Stopping cannot undo a dispatched action.

Groundfly uses Windows accessibility information and a limited set of native inputs. Elevated apps, protected windows, complex editors and many custom canvases can be inaccessible. This is an independent preview inspired by [Skydive](https://openai.com/index/meet-skydive/), [Freefall](https://github.com/walidboulanouar/freefall), [OpenSky](https://github.com/saadkamal/opensky), [Open Skydive](docs/open-skydive.md) and [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness).

## Architecture

The realtime model receives the shared pixels and microphone audio, then proposes actions. The Windows client locates each target in the foreground app, draws feedback and verifies the result. An early outline has no permission to edit. Switching apps withdraws the old preview and discards queued images of the old foreground.

[Implementation](docs/architecture.md) · [Windows diagram in Chinese](docs/windows-flow.zh-CN.png) · [What we learned from Open Skydive](docs/open-skydive.md)

## Build and inspect

Use .NET 10 and PowerShell 7 on Windows x64. Run `./scripts/test-windows.ps1` to build, test and publish to `artifacts/app`. Run `dotnet run --project tests/Groundfly.Tests -c Release` for cross-platform checks. Push builds need no model credentials.

[Windows evidence](docs/validation.md) · [Skydive reports](docs/skydive-notes.md) · [Automation references](docs/windows-automation.md) · [Mermaid source](docs/flow.mmd) · [Notices](docs/THIRD-PARTY-NOTICES.txt)
