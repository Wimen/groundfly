# How Groundfly runs on Windows

[English](../README.md) · [简体中文](../README.zh-CN.md) · [Mermaid source](flow.mmd) · [中文架构图](windows-flow.zh-CN.png) · [矢量图](windows-flow.zh-CN.svg) · [中文 Mermaid](windows-flow.zh-CN.mmd) · [Windows automation](windows-automation.md) · [Skydive evidence](skydive-notes.md) · [Live tests](voice-trials.md)

Qwen Omni understands speech and screen content and can propose a sequence of actions. Windows owns the actual input devices, verifies the active application and draws the overlay. The optional decision model can flag a step for review. It has no input channel into Windows.

```mermaid
flowchart TB
    W["Floating control on Windows<br/>Open over any app"]
    W -->|"Type or hold F9"| L["Recognize a short command locally"]
    W -->|"Approve once, then click the mic"| S["Share microphone and screen"]
    S --> Q["Qwen Omni<br/>PCM and JPEG"]
    Q --> T["Match the turn and tool call"]
    T -.->|"Caption or first Qwen step"| H["Read-only hint"]
    T -->|"Complete proposal"| P["Check the plan and active app"]
    L --> P
    P -->|"Guidance"| G["Draw arrows, notes and outlines"]
    H --> G
    P -->|"App change"| F["Resolve an app or window<br/>Check the Windows foreground"]
    P -->|"Edit"| A["Locate the control<br/>Show a cancellable preview"]
    A --> E["Check again, act once and read back"]
    A -.->|"Optional"| D["Bailian decision-model<br/>Review or stop a step"]
    F -->|"Fresh context"| W
    E -->|"Next permitted step"| P
    I["New speech, F8 or a focus change"] -.->|"Withdraw pending work"| P
    classDef cloud fill:#e7f0ff,stroke:#3970bb,color:#123b70
    classDef local fill:#f7f8fa,stroke:#8694a6,color:#122b43
    classDef interrupt fill:#fff4e0,stroke:#a76721,color:#693808
    class Q,D cloud
    class W,L,S,T,H,P,G,A,F,E local
    class I interrupt
```

## From the floating control to a turn

1. [DesktopHost](../src/Groundfly.Windows/DesktopHost.cs) starts a non-activating wing with a dismissible [first-use guide](../src/Groundfly.Windows/QuickStartWindow.xaml.cs). Reopen the guide from the wing menu. Its local acknowledgment is independent of the voice grant. It registers hotkeys, waits for deliberate input and opens settings only on request. Hovering shows settings, a microphone when configured and a quit button. [App](../src/Groundfly.Windows/App.xaml.cs) keeps one resident instance per Windows user and session. Quitting releases both hotkeys. There is no app picker at startup.
2. [Local commands](../src/Groundfly.Windows/LocalCommands.cs) resolve a small set of complete phrases before any cloud request. Holding F9 while the bar has focus uses the optional Microsoft Mandarin [SAPI recognizer](../src/Groundfly.Windows/PushSpeech.cs). It accepts one high-confidence phrase on release. A miss never starts a network session. In a live session, the microphone continues streaming under the existing grant.
3. [VoicePermissionDialog](../src/Groundfly.Windows/VoicePermissionDialog.xaml.cs) asks for desktop and microphone access before capturing any screen pixels for a live call. The microphone preflight takes priority. With an unavailable input device the app shows the relevant help and stops. [ShareDialog](../src/Groundfly.Windows/ShareDialog.xaml.cs) handles one-time options and the preview for a single image. [VoiceGrant](../src/Groundfly.Windows/VoiceGrant.cs) saves only the chosen action mode under current-user DPAPI. Reopening with the same provider endpoint, key and display layout can start live sharing on a microphone click. A Shift-click changes options for one session. Captions and extra decision review require a separate opt-in each time. Text with an image and single-utterance sessions always ask first. [DesktopScreen](../src/Groundfly.Windows/DesktopScreen.cs) captures all connected displays, preserves negative origins and gaps, excludes the assistant surfaces and checks the monitor layout. Changing the active application keeps an authorized live desktop session open. A display-layout change ends the grant. A client-only example uses [WindowFrame](../src/Groundfly.Windows/WindowFrame.cs) and PrintWindow. Failure of either source stops that request.
4. [ProviderSession](../src/Groundfly.Windows/ProviderSession.cs) opens the selected WebSocket. Microphone input is mono PCM16 at 16 kHz. Capture, upload and model events have separate work loops. Early speech can highlight a visible control without granting a click. The app accepts complete proposals only through the [action schema](../src/Groundfly.Core/DesktopPlanner.cs).
5. [DesktopExecution](../src/Groundfly.Windows/DesktopExecution.cs) checks the plan, current grant and application. A new turn can revoke an approval before dispatch. The app looks up each target again, submits once and reports the observed result. An uncertain result stops further writes.

### Microphone and slow controls

Before a voice connection, [MicrophoneAccess](../src/Groundfly.Windows/MicrophoneAccess.cs) checks the Windows device and desktop-app switches and the available input count. If access is denied or no device is present, [MicrophoneHelp](../src/Groundfly.Windows/MicrophoneHelp.xaml.cs) can open the relevant Windows settings page on request. Changing a system setting never starts a call.

[The input adapter](../src/Groundfly.Windows/DeviceCapture.cs) opens the Windows [wave mapper](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveinopen) at the beginning of a session instead of assuming device zero is the preferred microphone. Windows selects an input that supports 16 kHz, mono, 16-bit PCM. This does not select a specific communications headset or follow a hot swap. End sharing and reconnect to resolve the device again.

[NAudio 3.3](https://github.com/naudio/NAudio/blob/v3.3.0/src/NAudio.WinMM/WaveIn.cs) dispatches WinMM events on a dedicated recording thread. The adapter still requests three 40 ms buffers. Increasing the buffer count would not fix delayed scheduling in the separate [replay producer](../tests/Groundfly.Windows.Tests/VerifiedExchange.cs). The timer for sample age begins when the managed callback receives a block. It cannot measure latency or a dropout inside the hardware driver. The Windows tests exercise repeated opening of an invalid device ID without ever selecting a working input. They cannot establish physical capture quality.

[Editor lookup](../src/Groundfly.Windows/LocalCommands.cs) checks the deadline again after the dispatcher resumes. An expired lookup cannot create a preview or cause a retry in a different field. The bar distinguishes a slow application from a missing field and does not replace an explicit cancellation with a timeout warning. A timeout after a completed step directs the user to check the existing changes.

## Realtime adapters

[Desktop configuration](../src/Groundfly.Windows/CloudProfile.cs) enables Qwen only. A previously active MOSS profile cannot open a desktop session or repurpose an old review credential. The [comparison harness](../.github/workflows/compare.yml) retains MOSS for protocol and performance studies. The MOSS notes on this page apply to those experiments.

| | Qwen 3.8 Omni Flash Realtime | MOSS-Live 1.1 |
| --- | --- | --- |
| Session | [LiveConversation](../src/Groundfly.Core/LiveConversation.cs) with [semantic VAD EC with 680 ms of requested silence on Qwen 3.8](voice-trials.md#speech-detection) and semantic VAD on 3.5 | [MossLive](../src/Groundfly.Core/MossLive.cs) with server speech events |
| Live visuals | [LiveCapture](../src/Groundfly.Core/LiveCapture.cs) samples the approved source about four times per second locally. At most one JPEG per second goes to Qwen. Refresh once after speech starts even if a quiet lead-in already contained the same image. During a pending proposal local observation continues and image upload waits. | [MossMedia](../src/Groundfly.Core/MossMedia.cs) negotiates tagged binary transport. [MossVideo](../src/Groundfly.Windows/MossVideo.cs) encodes independent VP8 frames, up to 960 px on the long edge, 5 fps and 1,200 kb/s subject to negotiation. Unchanged frames generally refresh once per second. |
| Captions | Optional Qwen ASR. Replace the display with the stable prefix and revisable suffix. ASR can incur an additional charge. | The live model supplies the current full transcript. Never append the stable prefix twice. An explicit revision invalidates the previous proposal. |
| Tool identity | Bind the response to the input, compare final arguments and completed tool output, consume each call ID once. Tool summaries cannot authorize another step. | Bind the completed user turn to a non-backchannel speech reply by `run_id`. The tool's `response_id` is separate. [MossCalls](../src/Groundfly.Core/MossCalls.cs) tracks call IDs, task revisions and argument digests. After a cancellation or overlapping reply, an unbound call cannot borrow a newer turn. Check the explicit run binding before review. |
| Results | Send the actual outcome. A verified desktop change ends locally after the function result. A guide can still request a summary. | Echo a local outcome as a function output and track the matching server acknowledgment. An explicit server revocation suppresses late results. A complete async proposal can arrive without a second tool summary. A digest validates content, never user intent. Desktop edits always require individual approval. |

Qwen's first complete streamed step can supply a named [read-only target](open-skydive.md) even with transcription off. A field outline can survive a successful second lookup of the same control. Neither the partial message nor the marker can dispatch input. Very short responses may finish before an early mark appears.

Every live session takes its first sample after connection. On a continuous desktop share with a real microphone, a new frame yields immediately if audio or a receipt holds the socket. The next sample uses a new capture. A backlog of at least two queued microphone blocks also defers replaceable images. A single approved still is exempt. Other continuous sources can wait up to one sampling interval. A foreground change or an issued native action invalidates queued captures for both providers. [DesktopDispatch](../src/Groundfly.Windows/DesktopDispatch.cs) advances the revision again when the native call returns, including after a cancelled wait. Audio, a single approved image and a write already in progress keep their normal lifetime. The optional frame observer records only local monotonic timestamps. These separate screenshot creation, encoding, sender contention and socket writes. [Measurement limits](skydive-notes.md)

The negotiated rate is a ceiling. A client send log cannot establish which pixels the provider used. The Windows UI displays replies as text. It does not play provider speech.

Ordinary typed cloud requests and the single-utterance shortcut use one approved image. The microphone stays closed for text. A single utterance has a 25-second limit. A further decision review only runs if separately authorized. MOSS text and one-shot behavior is experimental. Spoken prose cannot be parsed into an edit. Local commands require no provider.

## Window tasks

**Ctrl+Shift+Enter** opens a separate consent dialog for one typed goal in one window. A voice grant or a one-image approval cannot start a task. [WindowTask](../src/Groundfly.Core/WindowTask.cs) gives Qwen at most five requests and Windows at most four actions, all within 60 seconds of approval. The fifth request can only end the task. The microphone, optional decision service, automatic actions and foreground following stay off.

1. [The Windows client](../src/Groundfly.Windows/WindowTaskSession.cs) uses the approved client image. It checks the handle, process start, client and outer rectangles, DPI, foreground, and availability of the input surface. The desktop dock also uses this window-only path for tasks. Capture failure ends the request. A local window title hash detects a tab switch even with identical client pixels. Any change to the title, including an unsaved indicator, requires fresh consent. Neither the title nor its hash is included in the task message.
2. [QwenWindowSession](../src/Groundfly.Core/QwenWindowSession.cs) opens one WebSocket after the approved window is rechecked. It configures manual mode once. Each round sends digital silence for the image buffer, one fresh JPEG and a JSON message with the goal, verified labels and remaining budget. Labels may include entered text. Qwen can reference earlier images from this task. Each inference can incur charges.
3. Only a new observation in the same task with a verified local result can answer the previous `call_id` with `function_call_output`. The client requests one response after the new input, without a separate summary. A single reader stays active during approval. A disconnect, unexpected proposal or reused input, response or tool ID stops the task. The client closes the socket at task end.
4. The paired `propose_steps` events must agree on one step. A task accepts filling a blank field, checking or unchecking a box, clicking a named control or scrolling through UI Automation. The decoder refuses coordinates, board moves, keyboard shortcuts, opening or switching apps and multi-step proposals. Only the task decoder accepts `finish` with `done` or `blocked`. A finish signal cannot add a check mark.
5. [The executor](../src/Groundfly.Windows/DesktopExecution.cs) shows the exact resolved control and waits for manual confirmation. The image must still match the observation after planning and after confirmation. The usual target identity and state checks run again. The dispatch gate checks the observed revision at the last claim, as it does for live voice. A missing field label cannot fall back to a different blank field. The task rejects repeated controls and suggestions whose connection to a previous edit cannot be verified.
6. A check mark requires a dispatched action with a verified receipt. After readback, two matching local images must show a change before the next upload. Animation and caret changes can cause a conservative stop. An ordinary button invocation without a verifiable outcome stops the task. There is no automatic retry or rollback. Closing the bar clears the in-memory list.

The [offline tests](validation.md#offline-checks) separate provider protocol checks, window image tests and actual dispatch. The [current build](validation.md#current-windows-build) includes this feature. Run the checks from source.

## Commands available to the model

A live Qwen desktop session exposes [one tool](../src/Groundfly.Core/DesktopPlanner.cs) called `propose_steps`. Its JSON arguments can contain one to five steps. The [decoder](../src/Groundfly.Core/DesktopCommand.cs) checks each step and which combinations can appear together.

The published ZIP has 15 live actions. Current builds also offer `collaborate` and `text_size` in live control mode, for 17 in all. Live guidance allows only `point`, `explain`, `screen_note` and `annotation`. A one-shot request excludes `screen_note`, `annotation`, `collaborate` and `text_size`, leaving 13 actions in regular mode and two in guidance mode.

The [window task](#window-tasks) has a separate list. Qwen chooses one of `type`, `check`, `uncheck`, `click`, `scroll` or `finish` per image. A `blocked` result ends the task. A new event cannot resume it.

| Purpose | Actions in live desktop mode | Execution boundary |
| --- | --- | --- |
| Controls and scrolling | `click`, `check`, `uncheck`, `scroll` | Windows resolves a control, a vertical scroll area or a supported board intersection. A coordinate alone cannot authorize a click. The virtual pointer only illustrates a target. General mouse movement and dragging are unavailable. |
| Keyboard | `key` | The [14 allowed inputs](../src/Groundfly.Core/DesktopCommand.cs#L51-L54) include navigation keys and a few chords. Windows pairs key-down and key-up. The model cannot hold a key across steps. |
| Text | `type`, `append`, `new_line`, `replace_last` | An initial write needs an eligible empty field. Continuing a [draft](desktop-editing.md) requires its verified editor and contents. One text step accepts up to 256 UTF-16 units. |
| Apps | `open_app`, `switch` | Either action occupies a whole plan. [Windows](windows-automation.md) verifies the foreground before the next request. |
| Visual guidance and replies | `point`, `screen_note`, `annotation`, `explain` | Outlines, circles, arrows, labels and notes are drawn on a separate WPF layer. Standalone line segments and freehand strokes are unavailable. |
| Windows text size | `text_size` | A standalone request opens the system slider. Only a separate click on **Apply** can change the setting. [Details](windows-automation.md#windows-text-size) |
| Ongoing tasks | `collaborate` | One goal starts a new model conversation. Each action depends on a fresh observation. |
| Waiting and inspection | Separate task mode | The client can [wait for refreshed results](../src/Groundfly.Windows/ResultGate.cs) and verify changes. An external event alone cannot start a new intent. |

## From speech to a Windows action

[LiveIntent](../src/Groundfly.Core/LiveIntent.cs) tracks one utterance. While the WebSocket streams JSON argument fragments, a caption or [the first complete step](../src/Groundfly.Core/ProposalHint.cs) can identify a target. [A two-step example](open-skydive.md#one-utterance-two-steps) shows what appears on screen. Only [the complete tool response](../src/Groundfly.Core/LiveConversation.cs) can enter `Ready` and proceed to local checks. No partial text is typed during generation. Cancellation stops pending work. Changes already delivered to another application can persist.

At the input boundary, [ScreenTimeline](../src/Groundfly.Core/ScreenTimeline.cs) records the local sequence, capture and send times and desktop revision for the last available upload. It uses a hash of the source JPEG to compare observations, including before VP8 encoding. An identical local sample can refresh the observation time without changing the transmission timestamp. Neither API identifies the frame the model consumed.

- A missing upload, changed desktop revision or observation older than 2.5 seconds at the boundary stops the proposal. A reply that takes more than 12 seconds after that boundary also expires. These are client limits.
- A different image on the same desktop can require a fresh local lookup and explicit review. If the picture changes and returns while a reply is pending, the original proposal still needs review. A new request can bind the latest local observation. [Tests](../tests/Groundfly.Tests/LiveIntentTests.cs) cover both uploaded changes and ones visible only on the client. Small animations count as changes. For a blinking cursor in a classic Windows text box, [ClassicEdit](../src/Groundfly.Windows/ClassicEdit.cs) checks that the same focused editor owns the same visible caret before and after desktop capture. [DesktopScreen](../src/Groundfly.Windows/DesktopScreen.cs) removes just the narrow black caret on white from the capture copy. This leaves the visible cursor and the document untouched. An approximate point without a verifiable target is withdrawn.
- Each live match records the original frame and a separate local lookup time and revision. After a verified edit, the next step resolves against the updated controls. [DesktopDispatch](../src/Groundfly.Windows/DesktopDispatch.cs) checks and advances the expected revision atomically at the final input claim.
- F8 and foreground changes retire old work. A new request needs an upload for the new revision. A short trip to another application can invalidate a request even if the original app is back on top when the event arrives.

## Editable annotations

[AnnotationScene](../src/Groundfly.Core/AnnotationScene.cs) owns the last standalone note or a group of up to five marks. IDs stay local. The spoken number addresses a member of that group and does not change when a neighbor is removed. A new group replaces the previous group.

[DesktopAnnotations](../src/Groundfly.Windows/DesktopAnnotations.cs) keeps an independent note visible while the user speaks. It hides anchored guides during a new utterance, retains their reference for up to 12 seconds and rechecks UI Automation identity or board state before drawing again. Approximate coordinates cannot be restored. When switching from typing to voice in the same bar, the app hides completed marks before capturing the consent image. Their local references can survive that handoff for up to 12 seconds. A free note can return on a live desktop after capture exclusion is active. Changing applications, closing the bar or ending live voice clears the reference.

Use `screen_note` for literal text up to 80 UTF-16 units. Use `annotation` for a single display update. Optional `mark` selects a visible number. A text update takes `value: "text"` and a separate `text` string, limited to 36 units on a control. A caption can move to a preferred side while its arrow stays attached to the original target. A crowded layout may choose a safer position. These two operations cannot share a plan with an app action. Qwen returns the display result locally without requesting another summary. Ordinary pointing still allows an explanation.

## Optional decision review

[One decision client](../src/Groundfly.Core/BailianDecider.cs) serves both realtime adapters. The default is off. Enabling it also authorizes DashScope to receive images from the current application and request context even if MOSS handles speech. The client uses the configured DashScope credential and the dedicated HTTPS endpoint ending in `/compatible-mode/v1/systemone`. At most eight requests are allowed per share with a three-second timeout each.

| Stage | Input | Allowed effect |
| --- | --- | --- |
| Resolve a mark | One image and two to eight named alternatives | Select a numbered candidate or decline. The client checks the same elements again after the reply. |
| Before a change | One current image, the proposed step and available request or final transcript | Flag risk, incomplete intent or an obsolete plan. A missing or uncertain result prevents automatic execution. |
| After an uncertain gesture | Images taken before and after a normally returned invocation or navigation | Check for visible evidence of the requested effect. Never retry the gesture. |

The [decision schema](../src/Groundfly.Core/Decision.cs) has no executable action field. Scores are local heuristics. Permission and identity checks always apply. For a reviewed step, a material image change invalidates its approval and forces fresh manual review once. A second change stops the plan.

## Interruptions and partial work

[SpeechOnset](../src/Groundfly.Core/SpeechOnset.cs) uses about 80 ms of above-threshold audio. The [microphone reader](../src/Groundfly.Core/LiveCapture.cs) can withdraw pending work independently of a slow network send. With a steady background, the detector can [recognize another onset](microphone-interruptions.md) even when short taps break up the quiet interval. It leaves the audio sent to the provider unchanged. F8 withdraws a live turn and keeps the microphone available. Esc ends the share. Rejected and obsolete steps stay retired.

F8 can arrive after local speech and before the server identifies a turn. [PcmStream](../src/Groundfly.Core/LiveCapture.cs) records the captured sample count. [Qwen](../src/Groundfly.Core/LiveConversation.cs) discards starts before that point, protects a newer focus snapshot from an older commit and asks for a restart if overlapping unconfirmed starts lack a usable time. This can interrupt a later request. The [tests](../tests/Groundfly.Tests/DelayedSpeechTests.cs) vary both the event order and the number of key presses.

[MOSS](../src/Groundfly.Core/MossLive.cs) has a different clock. If F8 cancels a local onset before server acknowledgement, a late speech-start message cannot begin a new turn. The client waits for input completion and retires both the turn and any attached run ID. If the cancelled input never completes, the first new request may be skipped. Edits always require confirmation in this mode.

A complete standalone request such as “先停一下” can also close the pending turn. [SpeechCue](../src/Groundfly.Core/SpeechCue.cs) accepts the final transcript for that utterance only. Qwen needs live captions enabled. Continuous MOSS receives native transcripts. A partial “停” may become “停止播放” or dictated text, so the caption itself can neither dispatch a command nor veto a turn until it is final. The independent acoustic interrupt still runs.

A final Mandarin transcript can end just after a correction marker, as in “点击收藏，改为…”. Groundfly can discard a pending action when a known click, checkbox, window switch, scroll or key command is followed by a clause separator and just “改成”, “改为”, “换成” or “换为”. The user can repeat the complete request. The rule deliberately excludes dictation, provisional captions and finished corrections. Qwen needs the optional caption stream for this additional check. A late transcript cannot reverse a dispatched action. [Recorded event sequences](../tests/Groundfly.Tests/SpokenTakeoverTests.cs)

[LiveConversation](../src/Groundfly.Core/LiveConversation.cs) associates a Qwen response with either a new request or a summary. The [test observer](../tests/Groundfly.Windows.Tests/PracticeTrace.cs) consumes only matched replies. An empty correction, an explanation, an invalid proposal and a post-action summary have different outcomes. A failed correction leaves the microphone open. There is no automatic repeat of the previous operation or provider request.

[DesktopDispatch](../src/Groundfly.Windows/DesktopDispatch.cs) arbitrates cancellation at the last point before a native call. A cancelled lookup cannot claim a later operation. A call already handed to Windows cannot be recalled. A blocked provider retains the dispatch slot even if the bar closes. The client records uncertain or partially completed plans, stops subsequent steps and requires fresh review. No automatic rollback is implied.

### Latency and turn ownership

An 80 ms local voice onset records the foreground and last Windows input timestamp. Server VAD starts the actual Qwen turn. Old focus candidates expire after 1.5 seconds or an inconsistent audio offset. A deliberate skip is tracked separately. When a second sound arrives before a delayed voice start, only a valid audio offset after the skip can distinguish it from the cancelled request. With no usable time the client drops that ambiguous turn. This can cost a repeat when the original sound was noise. A later input can change an automatic write into a review even when the same window stays in front. If two commits precede both response IDs, the client drains both responses without acting. A two-second deadline bounds that recovery.

For live automatic steps, [the bar](../src/Groundfly.Windows/DesktopBar.xaml.cs) keeps the input time from preview even when the bar owns the foreground. It checks for takeover during preview and [the worker](../src/Groundfly.Windows/DesktopDispatch.cs) checks again after resolving the target. A changed or unreadable timestamp blocks the pending action. This covers keys and the mouse wheel with a stationary pointer. Only the timestamp is compared. A manual approval starts without that guard, so the confirmation click itself is allowed. An action that has already been issued can still take effect.

[MicrophoneInput](../src/Groundfly.Core/MicrophoneInput.cs) timestamps real device callbacks. Samples more than one second old across capture and transport queues stop the session. The limit applies before writing a block to the socket. It cannot measure the provider's own buffering. The device monitor distinguishes silent PCM from missing callbacks. If the first nonempty packet never arrives or callbacks stop for about three seconds, the session ends with local device guidance. In a passive desktop session the [wing](../src/Groundfly.Windows/FloatingDock.xaml.cs) shows the reason without stealing focus. The verified board and note replays feed a synthetic clock into the same queue and pace the socket through the same code.

For a live desktop share, Qwen and MOSS read and send microphone blocks on workers. The [Windows process](../src/Groundfly.Windows/AudioWorkers.cs) requests a minimum of six workers for desktop speech when the runtime permits it. Higher minimums, I/O limits and maximums stay unchanged. Waveform updates are coalesced on the WPF dispatcher. A busy dispatcher may omit a visual sample. PCM delivery keeps its own clock. Qwen samples native foreground identity and the last input timestamp before remote voice detection. F8 can retire this candidate while the native read is in flight. The returned callback checks the original session and current target again on the UI thread. After each wait for the shared socket, Windows checks the session, overlay visibility, interactive desktop and approved monitor geometry again. Losing the session stops audio. The sender does not read WPF objects. A window share keeps its foreground checks on the original dispatcher. Both providers serialize audio, frame and tool messages on their respective sockets. The [worker tests](../tests/Groundfly.Tests/MicrophoneInputTests.cs) check delivery under dispatcher pressure and revocation while a write is in flight.

After a verified edit or app switch in a live Qwen desktop session the client writes its function result to the session and keeps the native readback visible. Avoiding a second generation frees the next response slot for speech. The distinction is visible in the [test trace](../tests/Groundfly.Windows.Tests/PracticeTrace.cs) as `LocalReceipt` versus a model `Summary`. Guides and answers can still display generated language. A text-only answer in this session is labelled “仅回答，未操作”. It cannot advance a tool or establish that a window changed.

For Qwen desktop requests, [the tool configuration](../src/Groundfly.Core/DesktopPlanner.cs) sets `temperature` to 0.1 and leaves `top_p` unspecified. The [Realtime client protocol](https://help.aliyun.com/zh/model-studio/client-events) exposes sampling controls. Tool selection is still up to the model. After a successful local operation the receipt adds `turn_complete: true` alongside `outcome: Done`. No labels, application names or document text are added to the receipt. The desktop instructions distinguish an independent request from a summary. Both providers continue to use the same strict action decoder.

## Execution and guidance

The shared action set includes pointing, explaining, typing into an eligible field, [continuing a verified draft](desktop-editing.md), clicking a named control, changing checkbox state, scrolling, a restricted set of keys, app launch and switching to an existing window. Cloud suggestions cannot run arbitrary code. A coordinate supplied by a model may place a visual hint. A coordinate alone cannot dispatch a click.

- A direct command or a Qwen desktop request in preview mode can proceed after a cancellable 430 ms preview by default. The permitted set covers empty fields, supported checkbox changes, UI Automation scrolls, one verified board move, opening a supported application or switching to a unique window. The manual path remains available with Shift+Enter for local commands. Ambiguous destinations and experimental MOSS requests require explicit approval. Generic buttons and key sequences still require review.
- [Opening an application](windows-automation.md#opening-an-application) and switching to an existing window each require a single-step plan. The next action starts with the new app’s pixels and a new lookup.
- [UI Automation](../src/Groundfly.Windows/DesktopTarget.cs) rechecks identity, geometry, visibility, enabled state and the role of each target. An initial write requires a supported empty field. Later edits require the same verified draft. A verified scroll can anchor “再往下一点” for twelve seconds if the same container is still at the verified position. The preview reports a full page when that is the actual step.
- For a recognized search box followed by a result click, [ResultGate](../src/Groundfly.Windows/ResultGate.cs) records matching UI Automation identities before the edit. It requires a fresh and stable identity after the edit. Reused rows can lead to a stop. Explicit search buttons are not treated as suggestions.
- [GuideLayer](../src/Groundfly.Windows/GuideLayer.cs) draws click-through labels and arrows. The client places labels away from controls, the floating bar and other marks, using a compact fallback if space is tight. The virtual pointer never drives the physical mouse.
- [BoardPoint](../src/Groundfly.Core/BoardPoint.cs) converts explicit local requests for the center, four corners and four edge midpoints into a row and column. A requested stone color travels with the address. The check applies when the local parser or the model includes a color. [BoardPage](../src/Groundfly.Windows/BoardPage.cs) verifies the browser, document, origin and viewport. [IntersectionGrid](../src/Groundfly.Core/IntersectionGrid.cs) estimates a single 15×15 board and all stones from client pixels. [BoardMove](../src/Groundfly.Windows/BoardMove.cs) allows one click at a named empty intersection. It checks foreground ownership, modifiers, user input and the unchanged board immediately before dispatch. A successful result requires exactly one additional stone at the expected cell, of the expected color. An ambiguous outcome never triggers a retry.

### Ongoing tasks

A single invitation starts the [Windows task view](../src/Groundfly.Windows/DesktopCollaboration.cs). A typed goal has its own preview and keeps the microphone off. In automatic preview mode with additional review off, a spoken invitation keeps the original Qwen audio connection. [LiveConversation](../src/Groundfly.Core/LiveConversation.cs) stops uploading desktop images on that connection and limits its tool to [control_task](../src/Groundfly.Core/TaskVoice.cs). A separate Qwen conversation sees the task window. Both use the configured key.

Speech onset holds a pending gesture locally, before cloud recognition. Pause keeps that hold. Continue asks for a new observation. A revision carries the user's words to the planner. Ending the task cancels both streams. A late response cannot release a newer hold. Moving the pointer during a move preview also pauses. Once Windows receives a click, cancellation cannot recall it.

The [task loop](../src/Groundfly.Core/Collaboration.cs) sends the goal, latest image, visible facts and preceding receipt. Qwen chooses one action per observation. It can request `wait`, `finish`, `blocked`, `open_app`, `visit`, `select`, `click`, `type`, `check`, `uncheck` or `scroll`. During a wait the client samples locally. Unchanged observations consume no model turns. The task ends after at most three minutes, 36 proposals or 16 issued actions, including browser setup.

#### How a board move is checked

| Stage | Evidence and behavior |
| --- | --- |
| Find the board | The built-in route opens [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/) in Simplified Chinese and checks local play, 15 × 15 and Renju off. On an [already open page](../src/Groundfly.Windows/ExistingBoard.cs), the user selects local two-player mode. An accessible selected radio button or menu, a visible wood grid and a stable HTTPS document are required. This route cannot navigate or change modes. |
| Observe | [CollaborationView](../src/Groundfly.Windows/CollaborationView.cs) derives the model's JPEG and the [225 intersections](../src/Groundfly.Core/IntersectionGrid.cs) from one capture. It sends the board with its coordinate margin and lists the occupied points by color. Setup and result images show the page viewport. The built-in route reads the turn label. On the other route, equal counts mean black to play and one extra black means white. |
| Choose and preview | Qwen decides when to wait, which empty cell to play and when to finish. [BoardTurn](../src/Groundfly.Core/BoardTurn.cs) checks the side, turn, cell and any visible result. An unissued contradiction earns up to two fresh attempts. The check never scores positions or calculates a winner. The [caption](../src/Groundfly.Windows/TaskCue.cs) appears in a clear margin or stays in the bar. A move preview lasts at least 1.05 seconds. |
| Click | [BoardMove](../src/Groundfly.Windows/BoardMove.cs) rereads the tab, viewport, grid and input state. It issues one Windows gesture at the point computed from the current grid. The model supplies a cell name. |
| Read back | A `Pixels` receipt requires [exactly one change](../src/Groundfly.Core/BoardPoint.cs) at the proposed cell in the correct color and a matching page. Groundfly shows that cell immediately. An uncertain click halts the task without retrying it. |
| Finish | If a modal hides the last stone, `MoveList` requires the result and a [complete numbered history](../src/Groundfly.Core/BoardHistory.cs) extending the previous board by that move. On an already open board a matching `ResultOnly` receipt establishes the winner alone. It permits a final read and no further clicks. Equivalent complete result labels must agree on the side or draw. |

The [independent observer](validation.md#one-invitation-on-the-public-board) checks the website's actual history in tests. Its state and random black moves are unavailable to the planner.

Two earlier hosted runs rejected a ninth image before the server committed it. This observation does not establish a provider limit. When an image describes the complete state, the [visual session](../src/Groundfly.Core/QwenWindowSession.cs) can change connections after six images or after five if a board move was just confirmed. It settles the last receipt, verifies its echoed call ID and retires the reader before opening the next socket. The new session gets the goal, previous action and outcome, side, visible facts and a fresh image. Tasks that need earlier images, such as recalling digits after a document is cleared, keep their original connection. The audio connection remains open throughout a spoken task.

### Drawing over the active app

<p align="center">
  <img src="annotations-light.png" width="47%" alt="Numbered outline, circle and arrow on a light meeting form">
  <img src="annotations-dark.png" width="47%" alt="The same marks over a dark form">
</p>

These [WPF rendering tests](../tests/Groundfly.Windows.Tests/AnnotationTests.cs) compare contrast, spacing and marker placement on synthetic surfaces. The [Edge and Notepad recording](v0.1.0/Edge-Notepad-Native.mp4) shows these marks at their measured positions over the test windows. A click-through window draws the marks independently of the receiving app. Its pointer can travel between controls without moving the user's cursor. A real board move uses a separate native click.

## Isolated examples

The [single-file build](../src/Groundfly.Windows/Groundfly.Windows.csproj) omits the gallery, practice windows, chart workspace and application launch test hooks. It rejects all command-line arguments. The development host still supports `--examples` from a source checkout. Its offline day walkthrough starts an independent child and keeps the launcher in the foreground until the bar is ready. Only this child receives the example-specific local commands. UI Automation reads the randomized recipe label and sets the requested checkbox state. A superseded write stays behind a blocked approval until cancelled. The normal cloud path receives the window image and user input, with no ingredient key. The chart workspace exports a new macro-free Excel workbook from the same series as the preview.

### Monthly data and optional desktop Excel

A [month edit](../src/Groundfly.Core/MonthlySeries.cs) has an index from 1 to 6 and a count from 0 to 9,999. The local parser maps C5:C10 to these six indices. The provider tool can only propose the numeric month and count. A read-only hint has no count. The client refuses combined numeric and format changes in one request. A correction invalidates the old preview before the next change. Both the [native chart package](../src/Groundfly.Core/ChartWorkbook.cs) and the WPF plot read the same immutable series.

On explicit request, [ExcelSample](../src/Groundfly.Windows/ExcelSample.cs) starts desktop Excel on a dedicated single-threaded apartment. It refuses a visible or nonempty instance. [Workbooks.Add](https://learn.microsoft.com/en-us/office/vba/api/excel.workbooks.add) creates a new unsaved workbook from a generated, local .xlsx. The temporary template contains only the sample. No path comes from a model or user command. The controller displays the same data in a smaller window. The optional cloud chart path captures this WPF chart area only.

[ExcelChartTarget](../src/Groundfly.Windows/ExcelChartTarget.cs) holds the original workbook, sheet and embedded chart. Before each update it checks identity, unsaved state, sample values, sum formula, plotted series, chart type, legend and color. Updates target fixed numeric cells or known chart properties. Readback validates the outcome. No active-window lookup, keystroke fallback, save, automatic retry or undo is used. A partial remote edit cannot be rolled back. A cancelled or unverified write disconnects the link. Standard offline CI uses a test double and never starts desktop Excel.

## Design references

| Reference | Applied here |
| --- | --- |
| [OpenAI's Skydive announcement](https://openai.com/index/meet-skydive/) | Speak or type over an app, preview actions, point without invoking, stop and change direction. |
| [Qwen Live Harness session](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/realtime/realtime-session.ts) and [connection settings](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/config.ts#L149-L150) | One authenticated WebSocket carries PCM, images, tool calls and results. A single key authenticates with the selected regional endpoint. |
| [OpenSky turns](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/realtime.js) and [pointing](https://github.com/saadkamal/opensky/blob/647fc0ca4ef5788a09e205302eed31bd5a32a4dc/app/pointing.js) | Fresh observations, visible target markers and cancelling pending work on interruption. |
| [Freefall planner](https://github.com/walidboulanouar/freefall/blob/736c8378bb37fabd003f4554ce3ec6a4c71f6af8/src/freefall/brain/loop.py), [decider](https://github.com/walidboulanouar/freefall/blob/736c8378bb37fabd003f4554ce3ec6a4c71f6af8/src/freefall/decide/base.py) and [drawing layer](https://github.com/walidboulanouar/freefall/blob/736c8378bb37fabd003f4554ce3ec6a4c71f6af8/app/Sources/FreefallClient/UI/DrawOverlay.swift) | The planner stream and the serial dispatcher serve different roles. A second model answers limited questions. The visual layer has an independent lifetime. Ordinary commands wait for a complete plan. Window tasks observe the result after each verified action before requesting the next one. |
| [Open Skydive](open-skydive.md) | Draw a provisional target while the rest of a plan arrives. Invalidate buffered frames as the desktop changes. Measure verified results separately from early feedback. |
| [Windows automation](windows-automation.md) | Foreground verification, per-layer control lookup and physical client geometry. |
| [Qwen Realtime](https://help.aliyun.com/zh/model-studio/realtime) and [MOSS Live reference](https://platform.moss.cn/docs/reference/moss-live/) | The two services have different media, turn boundaries and tool events. Each has its own adapter. |

The Windows implementation uses documented application and provider interfaces. Skydive is a product reference. Its unpublished service internals cannot be established from a client demonstration.

See [Windows validation](validation.md) for fixtures and release checks.
