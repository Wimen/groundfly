<p align="center"><img src="docs/icon.png" width="62" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>Ask by voice. See the next step on your Windows desktop.</strong></p>
<p align="center">
  <a href="https://github.com/Wimen/groundfly/releases/tag/v0.1.0">Download for Windows</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="docs/architecture.md">Architecture</a> ·
  <a href="docs/validation.md">Validation</a>
</p>

**Groundfly 0.1.0** adds a small wing at the top of your desktop. Ask it to mark a control, open an app or edit a note. Watch the preview, interrupt a request or take over at any point. The interface is in Simplified Chinese.

**Windows recordings from the development branch** · [Find a site · 46 s](docs/voice/voice-search.mp4) · [Select a page and take turns · 109 s](docs/voice/voice-handback.mp4) · [Finish a game on an open board · 77 s](docs/voice/turn-taking.mp4)

The 109-second recording follows one live session from “Open the browser” to two white moves by Omni. A simulated user picks the site and plays black. The assistant then asks for help after repeated targeting errors. The completed game starts on a prepared board in a separate run. All three recordings preserve elapsed time and use synthetic speech. The 0.1.0 installer still leaves canvas clicks to you. [Timings and limitations](docs/validation.md#one-session-from-launch-to-a-position-handoff)

<p align="center">
  <img src="docs/voice/listening.png" alt="Listening for a voice request" width="365">
  <img src="docs/voice/preview.png" alt="Preview before entering a title" width="365">
</p>
<p align="center"><sub>Listening and preview states rendered on Windows with sample content.</sub></p>

## Get started

You need 64-bit Windows 10 (build 19041 or later) or Windows 11, a microphone, the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) and access to Qwen 3.8 Omni Realtime in Beijing.

1. Download `Groundfly-Setup-0.1.0-win-x64.zip` from [Releases](https://github.com/Wimen/groundfly/releases/tag/v0.1.0). Check the ZIP against the published SHA-256. Exit any running copy, extract the ZIP and run `Groundfly-Setup.exe` as a standard user. The unsigned installer includes .NET.
2. Click the wing or press **Ctrl+Alt+G**. Paste the **API Key** and **API Host** from the same [Beijing workspace](https://bailian.console.aliyun.com/cn-beijing/). The host field also accepts the workspace ID or compatible Base URL.
3. Click **测试连接** to test a real model response with a short built-in voice sample. The check leaves your microphone and screen off. A green **连接正常，模型可用。** confirms the response.
4. To remember the key under your Windows account, select **在本机加密保存**. Click **完成配置**, then click the wing again. Review desktop and microphone access. If Windows blocks recording, allow desktop apps to use the microphone.
5. When the bar says **正在听**, say “Open Notepad.” In a blank document, say “Type Project review.” Compare the proposed edit with the result.

<p align="center">
  <img src="docs/voice/welcome.png" alt="Groundfly wing and first-run guide" width="322">
  <img src="docs/voice/setup.png" alt="Setup with API key and workspace address" width="365">
</p>

## Working together

| Try saying | What to check |
| --- | --- |
| “Point to the search box. Don’t click.” | An arrow or label should appear over the app. Ask to move or remove it. |
| “Open the browser.” Then “Switch back to Notepad.” | Each switch should bring the requested app forward and clear the previous preview. |
| “Wait for the meeting number to appear, then enter it in the subject field.” | During a visual wait, the foreground app can change without another voice request. Check the number in the preview. |
| “Write a title, then wait for me to say continue.” | During an explicit handoff the mic stays open. Say “Continue” to trigger a fresh look at the screen. |
| “Make the Windows text a little bigger.” | Check the setting before confirming. Choose **还原** to restore the original value. |

Choose guidance only, confirmation before edits, or **预览后自动点击或输入** for automatic previewed actions and ongoing tasks. Availability depends on what Qwen recognizes and what the app exposes through Windows accessibility. You may need to click a custom control yourself.

**F8** skips a request or pauses an ongoing task. **Esc** ends collaboration. To quit the app, right-click the wing and choose **退出 Groundfly**. Already delivered edits can remain after you interrupt.

After permission is granted, Qwen receives microphone audio, desktop video and task context. Other displays and notifications can be visible. Close sensitive content before starting. You can revoke access in settings.

[Controls and troubleshooting](docs/README.md) · [Installation and removal](installer/README.md)

## Development

Qwen interprets speech and desktop video over WebRTC. When an ongoing task needs a fresh view, Windows can identify a changed control or ask Qwen to read one published frame over a separate WebSocket. The original session chooses the next action. Windows checks the active window, draws guidance and verifies the result. See the [architecture](docs/architecture.md), [Mermaid diagram](docs/flow.mmd) and [verification limits](docs/validation.md#released-windows-build).

Run the local checks from the repository root with .NET 10 and Python 3.

```sh
dotnet run --project tests/Groundfly.Tests -c Release
python -B -m unittest discover -s tests -p 'test_*.py'
```

[WebRTC and Windows tests](docs/validation.md#offline-checks) · [Office checks](docs/office-validation.md) · [Third-party notices](docs/THIRD-PARTY-NOTICES.txt)

Groundfly is an independent project inspired by [Skydive](https://openai.com/index/meet-skydive/). Related work includes [Freefall](https://github.com/walidboulanouar/freefall), [OpenSky](https://github.com/saadkamal/opensky), [Joyride](https://github.com/fundotinc/joyride), [OpenDive](https://github.com/wenfengwang/opendive), [Open Skydive](https://github.com/Valen-Team/open-skydive), [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness) and [Windows MCP](https://github.com/CursorTouch/Windows-MCP).
