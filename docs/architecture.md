# Windows architecture

[English](../README.md) · [简体中文](../README.zh-CN.md) · [Mermaid source](flow.mmd)

Groundfly runs as a standard Windows user. The WPF client owns the selected window, visual overlay, input devices, consent and execution. Qwen Omni Realtime interprets cloud requests and proposes steps. A simple local grammar also works offline. There is no Groundfly application server.

```mermaid
flowchart LR
    subgraph PC["Windows · Groundfly"]
      direction TB
      W["Select one window<br/>Ctrl+Alt+G or picker"]
      R["Review sharing<br/>text, one request or continuous audio"]
      A["PCM microphone frames<br/>JPEG client area"]
      P["Validate response and ordered steps"]
      H["Highlight + explain<br/>check focus and state"]
      X["Confirm each change<br/>or opt in to limited automation"]
      I["Esc, new speech or takeover"]
      W --> R --> A
      W -->|Offline command| H
      P --> H --> X
      I -.->|Cancel pending steps| X
    end
    subgraph Cloud["Alibaba Cloud · DashScope"]
      Q["Qwen Omni Realtime<br/>speech, vision, planning"]
    end
    subgraph App["Selected application"]
      T["Accessible controls<br/>and current window content"]
    end
    A -->|WebSocket over TLS| Q
    Q -->|Tool proposal or text| P
    X -->|UI Automation or approved navigation key| T
    T -->|Read back state| H
    T -->|Next changed frame| A
    X -->|Outcome in continuous sessions| Q
```

## Design references

| Reference | Applied here |
| --- | --- |
| [OpenAI's Skydive announcement](https://openai.com/index/meet-skydive/) | Speak or type over an app, preview actions, point without invoking, stop and change direction. |
| [Qwen Live Harness session](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/realtime/realtime-session.ts) and [connection settings](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/config.ts#L149-L150) | One authenticated WebSocket carries PCM, images, tool calls and results. A single key authenticates with the selected regional endpoint. |
| [Opensky turns](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/realtime.js) and [pointing](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/pointing.js) | Fresh observations, visible target markers and cancelling pending work on interruption. |
| User-supplied architectural analysis | Separate local observation, execution and overlay from remote inference. Private service behavior remains unverified. |

This is an independent C# implementation. It uses public Windows and DashScope interfaces. It does not call OpenAI private endpoints or embed the referenced applications.

## Request paths

| Entry | Network and input | End condition |
| --- | --- | --- |
| Local command | Parse a literal command on the client. No microphone or image required. | A visual hint, a rejected command or one confirmed change. |
| 看屏发送 | After review, send 200 ms of generated silence to initialize image input, the screenshot, an explicit commit and a typed user item. Request one response. The microphone stays closed. | Disconnect before the user reviews the plan. |
| 说一句 | After review, subscribe to audio and send one JPEG. Qwen semantic VAD commits the utterance and starts the response. | Stop capture at speech end and disconnect after the plan. |
| 连续语音 | Up to 60 seconds on one connection. Microphone audio continues, and a changed window is sampled up to once per second. Re-send a current frame for the next turn. | Stop, interruption of the session, disconnect, target loss or timeout. A fresh utterance cancels pending work within the session. |
| Chart practice | The same one-shot or continuous voice protocol, with a separate `chart_goal` tool for six controls. | WPF verifies chart state before returning an outcome. |

## Media and turn ownership

[DashScopeOptions](../src/Groundfly.Core/DashScopeOptions.cs) validates the console Base URL and selected region. Only an allowlisted host and a fixed Realtime path are used. The key goes in a Bearer header. [Alibaba's WebSocket documentation](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) describes the dedicated endpoint for Qwen 3.8. A separate workspace ID field is unnecessary.

[WindowFrame](../src/Groundfly.Windows/WindowFrame.cs) asks only the selected window to paint its client area with PrintWindow. The result is resized to fit within 1280 × 900 and encoded as JPEG at most 190 KiB. If an application refuses capture, the client does not switch to recording the entire desktop. An application may still return missing or black content. Check the preview. The password-control check applies to actions. It does not redact pixels in shared screenshots.

[LiveMedia](../src/Groundfly.Core/LiveCapture.cs) uses a single serialized sender. Audio is 16 kHz, mono, signed little-endian PCM in 40 ms blocks. The first audio block precedes the image. A buffer version prevents an old capture from crossing a commit. The client defers the next image during generation and rechecks permission after capture. A local energy detector can revoke pending work when it hears about 80 ms of sound. It neither transcribes nor decides the requested action. Noise can also trigger it.

[LiveConversation](../src/Groundfly.Core/LiveConversation.cs) owns protocol state. Each new VAD item invalidates stale work. A tool proposal is usable only if the completed response matches the response ID, call ID, tool name and full set of arguments. Repeated call IDs and stale responses cannot run a second action. A completed tool can request a text summary. A summary cannot start more work. The client stops on provider errors and never reconnects or replays automatically.

## Windows execution

[HomeWindow](../src/Groundfly.Windows/HomeWindow.xaml.cs) registers Ctrl+Alt+G and lists visible application windows. [DesktopBar](../src/Groundfly.Windows/DesktopBar.xaml.cs) attaches to one handle and process. [DesktopPlan](../src/Groundfly.Core/DesktopCommand.cs) validates one to five steps with a closed set of actions and keys. The tool has no command interpreter or shell. [DesktopExecution](../src/Groundfly.Windows/DesktopExecution.cs) resolves each step afresh. The preview is a non-activating click-through overlay, which can draw a rectangle, an ellipse or an arrow.

[DesktopTarget](../src/Groundfly.Windows/DesktopTarget.cs) queries UI Automation on worker threads. The client rejects ambiguous, disabled, offscreen and password controls. It rechecks the foreground, process, window geometry, accessible element runtime ID, bounds and state before dispatch. If a provider brings its selected window to the foreground after an edit, the client can retain that target only while the Windows last-input timestamp stays unchanged and WPF still considers the bar active. Other applications cannot inherit this permission. A missing edit label can offer a single blank field for **manual** approval. Coordinates alone can draw a hint. An actionable click needs a named control.

Some actions expose verifiable results through Value, Toggle, SelectionItem, ExpandCollapse and Scroll patterns. A button invocation or a keystroke can only report dispatch. The selected app owns the subsequent effect. Navigation keys are restricted to a fixed list and require explicit approval. A window can change between the final check and dispatch, so a person should watch the operation. Stopping prevents pending actions and cannot retract work already handed to another app.

## Validation

See [the test guide](validation.md) for the Windows checks, synthetic inputs and the limits of the evidence.
