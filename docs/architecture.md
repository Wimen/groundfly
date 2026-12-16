# How Groundfly runs on Windows

[English](../README.md) · [简体中文](../README.zh-CN.md) · [Mermaid source](flow.mmd) · [Live test evidence](realtime-comparison.md)

The floating bar owns one window. The provider receives the approved media and can propose a plan. Only the local Windows client can dispatch an action. Blue nodes run in the cloud.

```mermaid
flowchart TB
    W["Selected Windows app<br/>Floating bar or Ctrl+Alt+G"]
    W -->|"Local command"| P
    W -->|"Review sharing"| S["Connect one provider"]
    S --> Q["Qwen 3.8 Omni<br/>PCM + JPEG"]
    S --> M["MOSS-Live 1.1<br/>PCM + VP8"]
    Q --> R["Check turn and call IDs<br/>Reject stale replies"]
    M --> R
    R -.->|"Caption only"| C["Read-only hint"]
    R -->|"Complete proposal"| P["Check plan and access<br/>Find the target control"]
    P -->|"Guide"| G["WPF overlay<br/>Labels, arrows and circles"]
    P -->|"Change"| A["Preview the change<br/>Check approval"]
    P -.->|"Opt in per share"| D["Bailian decision-model<br/>Review a specific step"]
    D -.->|"Review or stop"| A
    A --> E["Recheck focus and target<br/>Act once and verify"]
    E -->|"Next step"| P
    I["New speech, F8 or Esc"] -.->|"Revoke pending work"| A
    classDef cloud fill:#e4efff,stroke:#2765bc,color:#142e56
    classDef local fill:#f2f6f8,stroke:#8291a0,color:#122b43
    classDef interrupt fill:#fff3de,stroke:#bd7f22,color:#614113
    class Q,M,D cloud
    class W,S,R,P,A,E,G,C local
    class I interrupt
```

## What happens when you speak

1. [The dock](../src/Groundfly.Windows/FloatingDock.xaml.cs) stays out of the foreground until invoked. The active bar locks onto a handle and process. The user reviews the window, destination, permissions and optional services in [the sharing dialog](../src/Groundfly.Windows/ShareDialog.xaml.cs). The voice session lasts at most 60 seconds, including connection setup.
2. [WindowFrame](../src/Groundfly.Windows/WindowFrame.cs) asks that window to paint its client area with `PrintWindow`. There is no desktop fallback. It bounds the JPEG to 1280 × 900 and 194,560 bytes. Protected windows, GPU surfaces and applications without accessible controls can fail. Window pixels may include sensitive content even when editing a password field is blocked.
3. [ProviderSession](../src/Groundfly.Windows/ProviderSession.cs) opens one WebSocket. Both paths stream PCM16 mono at 16 kHz. The audio reader, screen loop and incoming events progress independently. Each socket serializes sends. A bounded queue of 25 normal 40 ms blocks prevents an unbounded audio backlog. Upload and local execution share revocable permission.
4. When enabled, partial text can select one read-only UI Automation (UIA) target. [SpeechCue](../src/Groundfly.Core/SpeechCue.cs) checks visible names, revisions and negation. [DesktopCaptions](../src/Groundfly.Windows/DesktopCaptions.cs) coalesces changes for 95 ms. An unverified hint expires within 700 ms after speech commit. During longer waits a fresh lookup must match the same runtime ID, bounds and window in each interval. The total extension is capped at eight seconds. A new instruction, loss of focus or ambiguous result removes the hint.
5. Only a complete desktop `propose_steps` proposal can reach the [plan decoder](../src/Groundfly.Core/DesktopCommand.cs). A fresh lookup may keep the same outline on screen. The hint supplies no command, confirmation or permission. The [overlay](../src/Groundfly.Windows/GuideLayer.cs) draws up to five simultaneous marks with labels and [a virtual pointer](../src/Groundfly.Windows/PointerTrail.cs) in click-through WPF windows. Moving that pointer does not move the system cursor.

## The two realtime paths

| | Qwen 3.8 Omni Flash Realtime | MOSS-Live 1.1 |
| --- | --- | --- |
| Session | [LiveConversation](../src/Groundfly.Core/LiveConversation.cs) with semantic VAD | [MossLive](../src/Groundfly.Core/MossLive.cs) with server speech events |
| Live visuals | [LiveCapture](../src/Groundfly.Core/LiveCapture.cs) samples the selected desktop window about four times per second locally. At most one JPEG per second goes to Qwen. Refresh once after speech starts even if a quiet lead-in already contained the same image. During a pending proposal local observation continues and image upload waits. | [MossMedia](../src/Groundfly.Core/MossMedia.cs) negotiates tagged binary transport. [MossVideo](../src/Groundfly.Windows/MossVideo.cs) encodes independent VP8 frames, up to 960 px on the long edge, 5 fps and 1,200 kb/s subject to negotiation. Unchanged frames generally refresh once per second. |
| Captions | Optional Qwen ASR. Replace the display with the stable prefix and revisable suffix. ASR can incur an additional charge. | The live model supplies the current full transcript. Never append the stable prefix twice. An explicit revision invalidates the previous proposal. |
| Tool identity | Bind the response to the input, compare final arguments and completed tool output, consume each call ID once. Tool summaries cannot authorize another step. | Bind the completed user turn to a non-backchannel speech reply by `run_id`. The tool's `response_id` is separate. [MossCalls](../src/Groundfly.Core/MossCalls.cs) tracks call IDs, task revisions and argument digests. Reject unbound proposals while a cancelled inference could still emit its first call. |
| Results | Send the actual outcome. A summary can never turn an unverified dispatch into success. | Echo a local outcome as a function output and track the matching server acknowledgment. An explicit server revocation suppresses late results. A complete async proposal can arrive without a second tool summary. A digest validates content, never user intent. Desktop edits always require individual approval. |

The negotiated rate is a ceiling. A client send log cannot establish which pixels the provider used. The Windows UI displays replies as text. It does not play provider speech.

Typed cloud requests and the single-utterance shortcut use one approved image. The microphone stays closed for text. A single utterance has a 25-second limit. A further decision review only runs if separately authorized. MOSS text and one-shot behavior is experimental. Spoken prose cannot be parsed into an edit. Local commands require no provider.

## Optional decision review

[One decision client](../src/Groundfly.Core/BailianDecider.cs) serves both realtime adapters. The default is off. Enabling it also authorizes DashScope to receive the selected window images and request context even if MOSS handles speech. The client uses the configured DashScope credential and the dedicated HTTPS endpoint ending in `/compatible-mode/v1/systemone`. At most eight requests are allowed per share with a three-second timeout each.

| Stage | Input | Allowed effect |
| --- | --- | --- |
| Resolve a mark | One image and two to eight named alternatives | Select a numbered candidate or decline. The client checks the same elements again after the reply. |
| Before a change | One current image, the proposed step and available request or final transcript | Flag risk, incomplete intent or an obsolete plan. A missing or uncertain result prevents automatic execution. |
| After an uncertain gesture | Images taken before and after a normally returned invocation or navigation | Check for visible evidence of the requested effect. Never retry the gesture. |

The [decision schema](../src/Groundfly.Core/Decision.cs) has no executable action field. Scores are local heuristics. Permission and identity checks always apply. For a reviewed step, a material image change invalidates its approval and forces fresh manual review once. A second change stops the plan.

## Interruptions and partial work

[SpeechOnset](../src/Groundfly.Core/LiveCapture.cs) uses about 80 ms of above-threshold audio. It can withdraw pending work independently of a slow network send. F8 withdraws a live turn and keeps the microphone available. Esc ends the share. Rejected and obsolete steps stay retired.

[DesktopDispatch](../src/Groundfly.Windows/DesktopDispatch.cs) arbitrates cancellation at the last point before a native call. A cancelled lookup cannot claim a later operation. A call already handed to Windows cannot be recalled. A blocked provider retains the dispatch slot even if the bar closes. The client records uncertain or partially completed plans, stops subsequent steps and requires fresh review. No automatic rollback is implied.

## Isolated examples

The offline day walkthrough starts an independent child and keeps the launcher in the foreground until the bar is ready. Only this child receives the example-specific local commands. UI Automation reads the randomized recipe label and sets the requested checkbox state. A superseded write stays behind a blocked approval until cancelled. The normal cloud path receives the window image and user input, with no ingredient key. The chart workspace exports a new macro-free Excel workbook from the same series as the preview.

### Monthly data and optional desktop Excel

A [month edit](../src/Groundfly.Core/MonthlySeries.cs) has an index from 1 to 6 and a count from 0 to 9,999. The local parser maps C5:C10 to these six indices. The provider tool can only propose the numeric month and count. A read-only hint has no count. The client refuses combined numeric and format changes in one request. A correction invalidates the old preview before the next change. Both the [native chart package](../src/Groundfly.Core/ChartWorkbook.cs) and the WPF plot read the same immutable series.

On explicit request, [ExcelSample](../src/Groundfly.Windows/ExcelSample.cs) starts desktop Excel on a dedicated single-threaded apartment. It refuses a visible or nonempty instance. [Workbooks.Add](https://learn.microsoft.com/en-us/office/vba/api/excel.workbooks.add) creates a new unsaved workbook from a generated, local .xlsx. The temporary template contains only the sample. No path comes from a model or user command. The controller displays the same data in a smaller window. The optional cloud chart path captures this WPF chart area only.

[ExcelChartTarget](../src/Groundfly.Windows/ExcelChartTarget.cs) holds the original workbook, sheet and embedded chart. Before each update it checks identity, unsaved state, sample values, sum formula, plotted series, chart type, legend and color. Updates target fixed numeric cells or known chart properties. Readback validates the outcome. No active-window lookup, keystroke fallback, save, automatic retry or undo is used. A partial remote edit cannot be rolled back. A cancelled or unverified write disconnects the link. Standard offline CI uses a test double and never starts desktop Excel.

## Windows execution

[HomeWindow](../src/Groundfly.Windows/HomeWindow.xaml.cs) registers Ctrl+Alt+G and lists visible application windows. [DesktopBar](../src/Groundfly.Windows/DesktopBar.xaml.cs) attaches to one handle and process. [DesktopPlan](../src/Groundfly.Core/DesktopCommand.cs) validates one to five steps with a closed set of actions and keys. The tool has no command interpreter or shell. [DesktopExecution](../src/Groundfly.Windows/DesktopExecution.cs) resolves each step afresh. The preview is a non-activating click-through overlay, which can draw a rectangle, an ellipse or an arrow.

[DesktopTarget](../src/Groundfly.Windows/DesktopTarget.cs) queries UI Automation on worker threads. The client rejects ambiguous, disabled, offscreen and password controls. It rechecks the foreground, process, window geometry, accessible element runtime ID, bounds and state before dispatch. If a provider brings its selected window to the foreground after an edit, the client can retain that target only while the Windows last-input timestamp stays unchanged and WPF still considers the bar active. Other applications cannot inherit this permission. A missing edit label can offer a single blank field for **manual** approval. Coordinates alone can draw a hint. An actionable click needs a named control.

Value, toggle, selection, expand and scroll operations can be read back through UIA. A verified value or checkbox allows the next lookup after posted UI work drains. Other gestures retain a settling interval. The preview choices for authorized simple actions are 430, 850 and 1,500 ms. Button invocations and navigation still need confirmation. An issued shortcut alone cannot prove its application-level effect.

## Design references

| Reference | Applied here |
| --- | --- |
| [OpenAI's Skydive announcement](https://openai.com/index/meet-skydive/) | Speak or type over an app, preview actions, point without invoking, stop and change direction. |
| [Qwen Live Harness session](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/realtime/realtime-session.ts) and [connection settings](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/config.ts#L149-L150) | One authenticated WebSocket carries PCM, images, tool calls and results. A single key authenticates with the selected regional endpoint. |
| [OpenSky turns](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/realtime.js) and [pointing](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/pointing.js) | Fresh observations, visible target markers and cancelling pending work on interruption. |
| [Freefall planner](https://github.com/walidboulanouar/freefall/blob/736c8378bb37fabd003f4554ce3ec6a4c71f6af8/src/freefall/brain/loop.py), [decider](https://github.com/walidboulanouar/freefall/blob/736c8378bb37fabd003f4554ce3ec6a4c71f6af8/src/freefall/decide/base.py) and [drawing layer](https://github.com/walidboulanouar/freefall/blob/736c8378bb37fabd003f4554ce3ec6a4c71f6af8/app/Sources/FreefallClient/UI/DrawOverlay.swift) | The planner stream and the serial dispatcher serve different roles. A second model answers limited questions. The visual layer has an independent lifetime. Groundfly waits for a complete typed plan before changing an app. |
| [Qwen Realtime](https://help.aliyun.com/zh/model-studio/realtime) and [MOSS Live reference](https://platform.moss.cn/docs/reference/moss-live/) | The two services have different media, turn boundaries and tool events. Each has its own adapter. |

The Windows implementation uses documented application and provider interfaces. Skydive is a product reference. Its unpublished service internals cannot be established from a client demonstration.

See [Windows validation](validation.md) for fixtures and release checks.
