# Windows architecture

[English](../README.md) · [简体中文](../README.zh-CN.md) · [Mermaid source](flow.mmd)

Groundfly runs as a standard Windows user. The WPF client owns the selected window, visual overlay, input devices, consent and execution. Qwen Omni Realtime interprets cloud requests and proposes steps. A simple local grammar also works offline. There is no Groundfly application server.

```mermaid
flowchart TB
    Window["Choose one Windows app<br/>Ctrl+Alt+G or window picker"]
    Window -->|Speak or type| Review["Review the window image<br/>and approve sharing"]
    Window -->|Literal command| Local["Parse offline"]
    Review -->|Voice or text + image| Cloud["Alibaba Cloud<br/>Qwen Omni Realtime"]
    Cloud -.->|Optional speech captions| Hint["Find one named control<br/>Read-only hint until commit"]
    Cloud -->|Completed proposal| Plan["Validate the response<br/>and up to 5 steps"]
    Plan --> Target["Locate one control<br/>Highlight and explain"]
    Local --> Target
    Target --> Gate["Wait for confirmation<br/>or approved automation"]
    Stop["Esc, F8, new speech<br/>or mouse takeover"] -.->|Cancel| Gate
    Gate --> Execute["Recheck identity and state<br/>Apply one step"]
    Execute --> App["Read the result<br/>from the selected app"]
    App -.->|Next step| Target
    classDef remote fill:#DCEBFF,stroke:#2969DB,color:#102D56,stroke-width:2px
    class Cloud remote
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
| Local command | Parse a literal command on the client. No microphone or image required. | A visual hint, a rejected command or a confirmed change. The dedicated day exercise also has a local two-step command. |
| 看屏发送 | After review, send 200 ms of generated silence to initialize image input, the screenshot, an explicit commit and a typed user item. Request one response. The microphone stays closed. | Disconnect before the user reviews the plan. |
| 说一句 | After review, subscribe to audio and send one JPEG. Qwen semantic VAD commits the utterance and starts the response. | Stop capture at speech end and disconnect after the plan. |
| 连续语音 | Up to 60 seconds on one connection. A bounded sender transmits PCM. Up to four local observations per second, with one changed JPEG upload per second at most. Re-arm the next turn with a current frame. | Stop, interruption of the session, disconnect, target loss or timeout. A fresh utterance cancels pending work within the session. |
| Chart practice | The same one-shot or continuous voice protocol, with a separate `chart_goal` tool for chart format or one monthly count. | WPF verifies chart state before returning an outcome. |

## Media and turn ownership

[DashScopeOptions](../src/Groundfly.Core/DashScopeOptions.cs) validates the console Base URL and selected region. Only an allowlisted host and a fixed Realtime path are used. The key goes in a Bearer header. [Alibaba's WebSocket documentation](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) describes the dedicated endpoint for Qwen 3.8. A separate workspace ID field is unnecessary.

[WindowFrame](../src/Groundfly.Windows/WindowFrame.cs) asks only the selected window to paint its client area with PrintWindow. The result is resized to fit within 1280 × 900 and encoded as JPEG at most 190 KiB. If an application refuses capture, the client does not switch to recording the entire desktop. An application may still return missing or black content. Check the preview. The password-control check applies to actions. It does not redact pixels in shared screenshots.

[LiveMedia](../src/Groundfly.Core/LiveCapture.cs) uses a single serialized sender. Audio is 16 kHz, mono, signed little-endian PCM in 40 ms blocks. The first audio block precedes the image. A buffer version prevents an old capture from crossing a commit. The client defers the next image during generation and rechecks permission after capture. A local energy detector can revoke pending work when it hears about 80 ms of sound. It neither transcribes nor decides the requested action. Noise can also trigger it.

[LiveConversation](../src/Groundfly.Core/LiveConversation.cs) owns protocol state. Each new VAD item invalidates stale work. A tool proposal is usable only if the completed response matches the response ID, call ID, tool name and full set of arguments. Repeated call IDs and stale responses cannot run a second action. A completed tool can request a text summary. A summary cannot start more work. The client stops on provider errors and never reconnects or replays automatically.

The desktop reader and network sender have independent lifetimes within one session. A bounded queue holds 25 microphone blocks. A full queue stops the session to avoid losing a word. Local observations continue during model generation. The client drops unsent images, keeping no history of private frames. Each subsequent send checks foreground, selected window, audio version and image interval again. Chart practice retains the one-second sampler.

When opted in, Qwen ASR transcription events provide a stable prefix plus a revisable suffix. The client replaces the caption for the active VAD item and clears it at commit. [SpeechCue](../src/Groundfly.Core/SpeechCue.cs) can only produce a named Point. The marker has no approval button, expires on revision and cannot be used for a subsequent click. The full model response is still required for changes. F8 cancels the current plan and keeps the connection open. Esc stops the session. Reported response token counts do not measure account balance.

## Isolated examples

The offline day walkthrough starts an independent child and keeps the launcher in the foreground until the bar is ready. Only this child receives the example-specific local commands. UI Automation reads the randomized recipe label and sets the requested checkbox state. A superseded write stays behind a blocked approval until cancelled. The normal cloud path receives the window image and user input, with no ingredient key. The chart workspace exports a new macro-free Excel workbook from the same series as the preview.

### Monthly data and optional desktop Excel

A [month edit](../src/Groundfly.Core/MonthlySeries.cs) has an index from 1 to 6 and a count from 0 to 9,999. The local parser maps C5:C10 to these six indices. The provider tool can only propose the numeric month and count. A read-only hint has no count. The client refuses combined numeric and format changes in one request. A correction invalidates the old preview before the next change. Both the [native chart package](../src/Groundfly.Core/ChartWorkbook.cs) and the WPF plot read the same immutable series.

On explicit request, [ExcelSample](../src/Groundfly.Windows/ExcelSample.cs) starts desktop Excel on a dedicated single-threaded apartment. It refuses a visible or nonempty instance. [Workbooks.Add](https://learn.microsoft.com/en-us/office/vba/api/excel.workbooks.add) creates a new unsaved workbook from a generated, local .xlsx. The temporary template contains only the sample. No path comes from a model or user command. The controller displays the same data in a smaller window. The optional cloud chart path captures this WPF chart area only.

[ExcelChartTarget](../src/Groundfly.Windows/ExcelChartTarget.cs) holds the original workbook, sheet and embedded chart. Before each update it checks identity, unsaved state, sample values, sum formula, plotted series, chart type, legend and color. Updates target fixed numeric cells or known chart properties. Readback validates the outcome. No active-window lookup, keystroke fallback, save, automatic retry or undo is used. A partial remote edit cannot be rolled back. A cancelled or unverified write disconnects the link. Standard offline CI uses a test double and never starts desktop Excel.

## Windows execution

[HomeWindow](../src/Groundfly.Windows/HomeWindow.xaml.cs) registers Ctrl+Alt+G and lists visible application windows. [DesktopBar](../src/Groundfly.Windows/DesktopBar.xaml.cs) attaches to one handle and process. [DesktopPlan](../src/Groundfly.Core/DesktopCommand.cs) validates one to five steps with a closed set of actions and keys. The tool has no command interpreter or shell. [DesktopExecution](../src/Groundfly.Windows/DesktopExecution.cs) resolves each step afresh. The preview is a non-activating click-through overlay, which can draw a rectangle, an ellipse or an arrow.

[DesktopTarget](../src/Groundfly.Windows/DesktopTarget.cs) queries UI Automation on worker threads. The client rejects ambiguous, disabled, offscreen and password controls. It rechecks the foreground, process, window geometry, accessible element runtime ID, bounds and state before dispatch. If a provider brings its selected window to the foreground after an edit, the client can retain that target only while the Windows last-input timestamp stays unchanged and WPF still considers the bar active. Other applications cannot inherit this permission. A missing edit label can offer a single blank field for **manual** approval. Coordinates alone can draw a hint. An actionable click needs a named control.

Some actions expose verifiable results through Value, Toggle, SelectionItem, ExpandCollapse and Scroll patterns. A button invocation or a keystroke can only report dispatch. The selected app owns the subsequent effect. Navigation keys are restricted to a fixed list and require explicit approval. A window can change between the final check and dispatch, so a person should watch the operation. Stopping prevents pending actions and cannot retract work already handed to another app.

## Validation

See [the test guide](validation.md) for the Windows checks, synthetic inputs and the limits of the evidence.
