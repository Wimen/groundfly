<p align="center"><img src="docs/icon.png" width="62" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>A voice assistant that sees your Windows desktop and works alongside you.</strong></p>
<p align="center">
  <a href="#get-started">Get started</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="docs/architecture.md">Architecture</a> ·
  <a href="docs/validation.md">Test results</a>
</p>

Open a blank note. Ask Groundfly to write a heading, wait while you add a paragraph, then help with the next step. You can interrupt a preview, switch apps or ask for an arrow instead of a click. A small wing at the top of the desktop is the only launcher.

**0.2.0 · Windows x64 candidate** · The new voice path uses Qwen 3.8 Omni over WebRTC. The desktop UI is in Simplified Chinese. [Verification status](docs/validation.md#current-windows-build) distinguishes local media tests, Windows testing and live model results.

## Get started

1. Under [Releases](https://github.com/Wimen/groundfly/releases), choose the **0.2.0** Windows x64 package if available. Exit any earlier copy. Extract the ZIP and run `Groundfly-Setup.exe` as a standard user. The unsigned installer includes .NET. Voice also requires the [Evergreen WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).
2. Click the wing or press **Ctrl+Alt+G**. Paste the **API Key** and **API Host** from the same [Qwen Beijing workspace](https://bailian.console.aliyun.com/cn-beijing/). The second field also accepts a workspace ID or the compatible Base URL. The model is `qwen3.8-omni-flash-realtime`.
3. Select **在本机加密保存** to remember the settings under your Windows account, or leave it off to keep the key in memory. Click **完成配置**, then click the wing and grant desktop collaboration. If Windows blocks the microphone, enable microphone access for desktop apps and retry.
4. Wait for **正在听**. Say “Open Notepad.” Once the empty document is visible, say “Type Project review.” Watch the preview and check the actual document.

<p align="center">
  <img src="docs/v0.2.0/welcome.png" alt="First launch with the wing and a short voice guide" width="350">
  <img src="docs/v0.2.0/setup.png" alt="First-run credentials for a Beijing workspace" width="365">
</p>
<p align="center"><sub>First launch and setup from the Windows app running under Wine.</sub></p>

## Try it in an app

| Say | What to look for |
| --- | --- |
| “Show me where the search box is. Don’t click.” | A label, ring or arrow appears above the app. Ask to move or remove it. |
| “Open the browser.” Then “Switch back to Notepad.” | Groundfly checks which app came to the foreground. A switch retires the previous preview. |
| “Write a title. Wait for me to say I’m ready before continuing.” | In a continuous task, capture pauses at an explicit handoff. The mic stays open. Say “Continue” to get a fresh observation. |
| “Watch for the checkbox to change.” | A visual wait keeps observing. A change prompts a new decision. |
| “Make the Windows text a little bigger.” | Review the system setting before applying it. Use **还原** to restore it. |

The model chooses the tool. These examples are prompts, not scripted demonstrations. For multi-step collaboration, select **预览后自动点击或输入** at consent. The other modes ask before edits or provide guidance only. Arbitrary buttons can still require your help. A custom canvas may have no accessible controls.

| Control | Effect |
| --- | --- |
| Wing or **Ctrl+Alt+G** | Start voice with the saved grant. Setup opens if needed. |
| **F8** | Skip the current request. During a continued task it pauses the task. |
| **Esc** | End the current collaboration. Already issued edits may remain. |
| Right-click the wing | Open settings, revisit the short guide or exit the app. |

**Settings** offers three preview speeds. Normal is the default. Enable spoken responses under **语音回答** if you use headphones. During a continued task Groundfly uses visual cues and keeps the microphone listening for corrections.

**Sharing** starts after authorization. The microphone, desktop video and task context go to the configured Qwen service. Other monitors, notifications and visible document content can be included. Close sensitive windows first. Revoke the remembered grant in settings. An idle session ends automatically. A new connection never replays an uncertain edit.

## How it works

Windows captures the screen and microphone. A dedicated WebView2 peer carries audio and video on separate RTP tracks and exchanges events on a DataChannel. Qwen interprets speech and video, chooses a tool and decides when to wait. The Windows client checks the foreground app, matches native controls, draws guidance, applies an authorized action once and verifies the result.

[Technical walkthrough](docs/architecture.md) · [Architecture comparison](docs/architecture-review.md) · [Mermaid](docs/flow.mmd) · [Windows automation](docs/windows-automation.md)

<details>
<summary>Earlier Windows recordings and their limits</summary>

[Edge to Notepad](docs/v0.1.0/Edge-Notepad-Native.mp4) · [Editing a note](docs/v0.1.0/Notepad-Native.mp4) · [Gomoku recording](docs/Gomoku-Match.mp4)

These recordings predate the WebRTC client. The [board trial](docs/validation.md#one-invitation-on-the-public-board) used a tested website and a simulated opponent. Its model chose moves. Site-specific evidence checked the result. The recording starts on the board and omits launch time. It offers no performance estimate for 0.2.0.
</details>

## Build and inspect

Use .NET 10. On a disposable Windows x64 desktop with PowerShell 7, run `./scripts/test-windows.ps1` to exercise the desktop and publish the app. The development host includes typed scenarios for deterministic testing. The single-file product launches by voice only.

```sh
dotnet run --project tests/Groundfly.Tests -c Release
python -B -m unittest discover -s tests
```

[RTC checks](docs/validation.md#offline-checks) · [Office checks](docs/office-validation.md) · [Documentation](docs/README.md) · [Notices](docs/THIRD-PARTY-NOTICES.txt)

Groundfly is an independent Windows project inspired by [Skydive](https://openai.com/index/meet-skydive/) and its [launch demo](https://www.youtube.com/watch?v=suIHOhNhgao). Related work includes [OpenDive](https://github.com/wenfengwang/opendive), [Freefall](https://github.com/walidboulanouar/freefall), [OpenSky](https://github.com/saadkamal/opensky), [Open Skydive](https://github.com/Valen-Team/open-skydive), [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness) and [Windows MCP](https://github.com/CursorTouch/Windows-MCP).
