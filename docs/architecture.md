# Windows architecture

[English](../README.md) · [简体中文](../README.zh-CN.md)

Groundfly is an independent C# and WPF implementation. One desktop process hosts the UI and action controller. Windows UI Automation (UIA) exposes controls in the selected external process. Both modes can opt into a single remote voice turn. Local text commands need no remote service.

```mermaid
flowchart TB
    subgraph Desktop["Local desktop session"]
        Hot["Ctrl+Alt+G"] --> Win["Remember foreground window and process"]
        Win --> Bar["Floating command bar"]
        Bar -->|Local text| Find["Find one visible UIA control"]
        Bar -->|Optional voice| Review["Review a single window image"]
        Review -->|Consent, JPEG and audio| VoiceModel["Qwen Omni Realtime"]
        VoiceModel -->|desktop_preview| Find
        Find --> Ring["Show a click-through highlight"]
        Ring -->|User confirms a change| Guard["Check focus, identity, bounds and state again"]
        Guard --> Action["Invoke button, toggle checkbox or fill empty field"]
        Action --> Read["Check the result where UIA exposes it"]
        User["Edit, Esc or focus change"] --> Cancel["Discard pending target"]
    end
    subgraph Chart["Chart sandbox"]
        Text["Chinese text"] --> Parse["Local command parser"]
        Parse --> Loop["Preview one change and check the current goal"]
        Voice["Microphone and one chart JPEG"] -->|Explicit opt-in| Cloud["Qwen Omni Realtime"]
        Cloud -->|Validated chart_goal| Loop
        Loop --> WPF["Resolve a WPF control and verify chart state"]
        WPF -->|Voice session only| Cloud
    end
```

## What the references contributed

| Source | Design choice in Groundfly | Remaining work |
| --- | --- | --- |
| [OpenAI’s product demonstration](https://openai.com/index/meet-skydive/) | Distinguish pointing from acting. Let the user change direction during a task. | Start an action during an utterance, accept spoken corrections and continue from the new screen. |
| [Qwen Live Harness session](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/realtime/realtime-session.ts) and [configuration](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/config.ts#L149-L150) | A WebSocket conversation carries microphone frames, an image, a typed tool call and a tool result. The client accepts one key and a console Base URL or a regional default. | Keep a session open across multiple turns and track the current screen as it changes. |
| [Opensky turn handling](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/realtime.js) and [pointing](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/pointing.js) | A new chart command invalidates outstanding steps. A desktop target must be unique and visible. | Detect pointer takeover during longer actions and locate controls in custom canvases. |
| Supplied Skydive analysis | Separate the local overlay and execution checks from model inference. | The original service internals are unverified. The prototype uses public interfaces. |

The two repositories are design references. Neither runs as a dependency. The Windows client contains no original Skydive code, assets or private service calls.

## Desktop commands

[DesktopBar](../src/Groundfly.Windows/DesktopBar.xaml.cs) registers a global shortcut. The shortcut records the foreground window handle and process ID before the command bar takes focus. A second press closes the bar. No microphone or screen capture starts.

[DesktopTarget](../src/Groundfly.Windows/DesktopTarget.cs) queries descendants of that window on a worker thread. It excludes off-screen, disabled and password controls. A text edit requires exactly one empty writable field that supports ValuePattern. Button and checkbox actions require an exact accessible name. Pointing never enables confirmation.

The highlight uses a transparent, non-activating WPF window in screen pixels. Editing the command, losing focus or closing the bar cancels the pending request. Before committing, the controller checks the window, control runtime ID, position and state again. UIA calls already dispatched to another process cannot be revoked. A button invocation only confirms dispatch. The user must inspect its effect. Value and checkbox operations also read back state.

## Desktop voice preview

[WindowFrame](../src/Groundfly.Windows/WindowFrame.cs) asks the selected app to draw its client area with PrintWindow. Hardware-accelerated or protected surfaces may appear blank. There is no fallback to full desktop capture. The user reviews the actual compressed JPEG before opening a microphone or a connection. Images stay in memory.

[DesktopVoice](../src/Groundfly.Windows/DesktopVoice.cs) offers the model a single tool called `desktop_preview`. Its output must resolve to one point, click or text draft. The model receives the preview outcome. It cannot confirm the operation. A change to the draft, a focus change or a cancelled session invalidates the pending request.

## Chart voice protocol

1. [DashScopeWire](../src/Groundfly.Core/QwenTurn.cs) accepts a key and allowlisted region and model. It sends a Bearer header over TLS. The [official WebSocket guide](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) specifies a dedicated host for 3.8, while the reference harness uses the regional host. Use the console Base URL for 3.8. [DashScopeOptions](../src/Groundfly.Core/DashScopeOptions.cs) validates the entire URL, extracts only the approved host, and constructs the fixed Realtime path. No workspace ID is stored separately.
2. After `session.created`, the client requests text output, `semantic_vad` and a single tool called `chart_goal`. Audio starts after `session.updated`. Each 40 ms frame contains 16 kHz mono PCM signed 16-bit little endian. The first frame precedes one chart JPEG of at most 190 KiB.
3. On speech stop or commit, audio capture stops. Server VAD owns the first response. Sending a second commit or an initial client response request would risk duplicate work.
4. The client waits for a completed response and matches its response ID, call ID, name and arguments with the completed argument event. It rejects inconsistent or multiple calls. The tool only accepts chart type, color, legend placement and point or apply mode.
5. [ControlLoop](../src/Groundfly.Core/ControlLoop.cs) checks the active command version, focus, cancellation and chart state after each preview. A new command invalidates the previous version. A successful edit remains in place if a later step is interrupted.
6. The client returns a tool outcome and requests one follow-up. Follow-up calls cannot perform more actions. A lost connection never triggers an automatic replay.

See the [Realtime guide](https://help.aliyun.com/zh/model-studio/realtime), [client events](https://help.aliyun.com/zh/model-studio/client-events), [server events](https://help.aliyun.com/zh/model-studio/server-events) and [function calling](https://help.aliyun.com/zh/model-studio/qwen-function-calling#rt02realtime01).

## Test evidence

| Check | What it establishes |
| --- | --- |
| Core tests | Parser behavior, stale and duplicate actions, focus loss, invalid tool arguments, cancellation and lost receipts |
| Windows desktop integration | A separate WinForms process supplies a window JPEG and receives UIA operations. A simulated voice tool must leave the target button untouched until manual confirmation. The test rejects duplicate labels, a password field, a changed command, a moved window and overwriting existing text. |
| Chart smoke test | WPF events change the chart. A correction cancels the previous step. A pixel check verifies the rendered orange bars. |
| Offline audio replay | The [synthetic phrase](../tests/Groundfly.Windows.Tests/orange-bar.wav) passes through the PCM sender. A simulated server supplies the intended goal. The test checks two WPF changes, the rendered result and the receipt. It cannot measure speech recognition. |
| Optional live check | A manual, billable run replaces the simulated server with DashScope. It uses the same fixed phrase, without opening a microphone. |

The 2.36-second Mandarin fixture “请把图表改成橙色的柱状图” was synthesized offline with [MeloTTS](https://huggingface.co/csukuangfj/vits-melo-tts-zh_en) via sherpa-onnx and resampled to 16 kHz. Only this test audio is stored in the repository.

## Next demonstration

In an ordinary Windows editor, ask the assistant to point at a control. Ask it to edit the document, then interrupt by voice while the next action is pending. The old action must stay cancelled. The assistant must inspect the updated window before continuing. Measure time to the first visible highlight, time to stop after interruption, and whether an obsolete action ever commits. This requires continuous audio, updated screen observations, cross-turn cancellation and testing with a live model and microphone.
