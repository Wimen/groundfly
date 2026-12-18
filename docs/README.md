# Groundfly 0.1.0 for Windows

[Get started](../README.md#get-started) · [简体中文](../README.zh-CN.md) · [Installation and removal](../installer/README.md)

## Controls

<img src="voice/hover.png" alt="Voice, settings and exit controls on the expanded wing" width="228">

| Action | How |
| --- | --- |
| Start listening | Click the wing or press **Ctrl+Alt+G**. The shortcut closes an active session. |
| Open settings while idle | Right-click the wing and choose **设置**, or press **Ctrl+Alt+Shift+G**. |
| Test model access | Use **测试连接** during setup or in settings. A built-in voice sample checks for a fresh answer without using your microphone or screen. |
| Review the current session options | Hover over the wing, then hold **Shift** and click the microphone. |
| Interrupt a request | Press **F8**. During an ongoing task, say “Continue” or click **继续** when ready. |
| End collaboration | Press **Esc** or use the stop control. |
| Quit Groundfly | Right-click the wing and choose **退出 Groundfly**. |

Use the wing if another application owns a shortcut. You can drag the wing to move it.

## First permission

<img src="voice/permission.png" alt="Desktop collaboration permission with a choice of guidance, confirmation or preview" width="410">

Your first session asks for microphone access, desktop sharing and the action mode. Choose guidance to keep clicks and input in your hands. Revoke permission from settings. Groundfly asks again when the scope changes.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Setup keeps opening | Use a key and host from the same Beijing workspace. Select **在本机加密保存** to keep the settings after exit. |
| The microphone is unavailable | In Windows Settings, open **Privacy & security → Microphone** and allow desktop apps. Check the input device under **System → Sound**. |
| Voice cannot connect | Try **测试连接**. Check the WebView2 Runtime, internet connection and access to `qwen3.8-omni-flash-realtime`. The check tests inference only. Device and sharing permissions are checked when you start. |
| An ongoing task is waiting | Keep the same app in front. A visible change can trigger a new check. If the bar asks you to continue, speak or click **继续**. An explicit pause keeps the microphone on and stops new screen observations. |
| A preview disappears | A new utterance, manual input or focus change can interrupt it. Check the actual document before repeating an edit. For more time select **慢** under **操作速度**. |
| A control cannot be clicked | Bring the app forward and use a visible, enabled control. If the app draws its own controls, ask for guidance and complete the click yourself. |

For spoken replies, enable **语音回答**. Headphones reduce the chance that the microphone picks up the reply. To remove a saved key, clear it in settings before uninstalling.

## For developers

[Architecture](architecture.md) · [中文技术说明](review.zh-CN.md) · [Validation](validation.md) · [Office checks](office-validation.md) · [Portable build instructions](START.txt) · [Third-party notices](THIRD-PARTY-NOTICES.txt)
