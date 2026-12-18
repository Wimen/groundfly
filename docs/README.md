# Groundfly 0.2.0 for Windows

[English guide](../README.md) · [简体中文](../README.zh-CN.md) · [Installation](../installer/README.md) · [Bundled instructions](START.txt)

Groundfly takes spoken requests through Qwen 3.8 Omni over WebRTC. You need a microphone and the Microsoft Edge WebView2 Runtime.

1. Click the wing and enter the API Key and API Host from the same Beijing workspace. The host field also accepts its workspace ID or Base URL.
2. Click the wing again and review desktop and microphone access.
3. When the bar says **正在听**, say “Open Notepad.” Wait for the editor, then say “Type Project review.”

## Controls

<img src="v0.2.0/hover.png" alt="Configured wing on hover showing the microphone, settings and exit" width="330">

| Action | How |
| --- | --- |
| Start voice collaboration | Click the wing or press **Ctrl+Alt+G**. The shortcut closes an active session. |
| Open settings while idle | Right-click the wing and choose **设置**, or press **Ctrl+Alt+Shift+G**. |
| Review options for one session | Hover over the wing, then hold **Shift** and click the microphone. |
| Interrupt a request | Press **F8** to skip a turn. During an ongoing voice task, it pauses the task. [How to resume](microphone-interruptions.md) |
| End collaboration | Press **Esc** or use the stop control on the bar. |
| Quit Groundfly | Right-click the wing and choose **退出 Groundfly**. |

If another app owns a shortcut, use the wing or the controls on the bar.

## Implementation and checks

- [Windows architecture](architecture.md) and [implementation review](architecture-review.md) explain how the model proposes actions and Windows checks the results.
- [Windows validation](validation.md) separates current results, checks still to run and earlier measurements.
- [Office validation](office-validation.md) covers the LibreOffice test harness and manual Word and Excel checks.
- The [guide to spoken corrections](microphone-interruptions.md) explains preview timing and local audio tests.
- [Third-party notices](THIRD-PARTY-NOTICES.txt)

## Earlier builds and research

These guides and recordings include earlier interfaces and development tests. Typed commands, provider comparisons and WebSocket sessions are outside the 0.2.0 Windows app.

- [Earlier Windows results](validation.md#earlier-windows-evidence) · [Document editing](desktop-editing.md) · [Windows automation](windows-automation.md) · [Gomoku recording](Gomoku-Match.mp4)
- [Provider comparisons](voice-trials.md) · [Skydive design notes](skydive-notes.md) · [Streaming a two-step request](open-skydive.md)
