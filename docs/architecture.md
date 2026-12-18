# Windows voice architecture

**Groundfly 0.1.0** keeps one WebRTC connection for speech, video and task decisions. Qwen interprets the microphone and screen, proposes actions and chooses when to wait. Windows owns consent, overlays, targeting and the last check before input. During a visual wait, a changed control or a separate read of a published frame can supply missing evidence.

[English Mermaid source](flow.mmd) · [中文架构图](windows-flow.zh-CN.png) · [中文 Mermaid](windows-flow.zh-CN.mmd) · [Code index](architecture-review.md) · [Validation](validation.md)

## From speech to a Windows action

1. The [wing and shortcut](../src/Groundfly.Windows/DesktopHost.cs) open the voice surface. Windows checks the microphone, interactive desktop, monitor layout and saved grant. The user chooses where to work by bringing an app forward. A new window retires the previous target.
2. [Native signaling](../src/Groundfly.Core/QwenRtcSignaling.cs) exchanges a complete SDP offer for an answer over HTTPS. A [private WebView2 instance](../src/Groundfly.Windows/Media/RtcHost.cs) owns the WebRTC peer. The renderer gets SDP, audio, pixels and session events. The API key stays in native code.
3. An audio worker and a screen producer run independently. Local speech onset may stop a preview before server VAD reports a new utterance. The client binds the speech turn to a foreground window, a local screen revision and a capture timeline. A later frame cannot authorize a stale target.
4. A single [event reader](../src/Groundfly.Core/LiveConversation.cs) matches responses and tool calls. Argument fragments can show a provisional marker or a draft. A complete, matching response is required before an action reaches Windows.
5. The [Windows executor](../src/Groundfly.Windows/DesktopDispatch.cs) rechecks the foreground, target, input tick and revision before claiming a single dispatch. [Progress](../src/Groundfly.Core/DesktopProgress.cs) distinguishes submitted actions from changes verified by readback. A cancelled, already issued write may still take effect.
6. A tool receipt travels on the original DataChannel. A continued task waits for a fresh local frame and outbound encoding progress before requesting another decision. On clean completion the client restores ordinary tools on that same peer and waits for acknowledgment before returning to listening.

```mermaid
sequenceDiagram
    participant U as User
    participant W as Windows host
    participant P as WebView2 peer
    participant Q as Qwen Omni
    U->>W: Start voice and grant access
    P->>W: Offer after ICE gathering
    W->>Q: HTTPS POST authenticated offer
    Q-->>W: SDP answer
    W->>P: Answer without credentials
    Q-->>P: session.created
    P->>Q: session.update on that channel
    Q-->>P: session.updated
    par Microphone
        W->>P: PCM blocks
        P->>Q: Audio RTP
    and Desktop
        W->>P: Monitor composition and pixels
        P->>Q: Video RTP
    end
    Q-->>P: Tool arguments and final response
    P-->>W: DataChannel events
    alt A newer utterance or takeover intervenes
        W->>W: Withdraw remaining input and recheck
    else The target is still current and authorized
        W->>W: Preview, dispatch once and verify
    end
    opt Ongoing task needs another observation
        W->>W: Check the visible change and foreground
        opt No unique control explains the change
            W->>Q: One published frame over a short WebSocket
            Q-->>W: Read-only description
        end
    end
    W->>P: Outcome and any fresh observation
    P->>Q: function_call_output
    opt Further observation required
        P->>Q: response.create
    end
```

## Realtime adapters

| Plane | Contract |
| --- | --- |
| Signaling | POST `https://{workspace}.cn-beijing.maas.aliyuncs.com/api/v1/webrtc/realtime?model=qwen3.8-omni-flash-realtime`. Use a bearer key and `application/sdp`. The native host checks the endpoint, answer and negotiated media sections. |
| Audio | Native mono 16 kHz PCM enters the [peer](../src/Groundfly.Windows/Media/peer.js). WebRTC prefers Opus. Optional downlink audio is gated on the current reply and silenced at interruption. The external audio source lacks browser microphone echo cancellation. |
| Video | [GDI capture](../src/Groundfly.Windows/DesktopScreen.cs) and [monitor composition](../src/Groundfly.Windows/LiveDisplayView.cs) produce desktop pixels for a shared buffer. The sender prefers H.264 with VP8 fallback and a 2 fps target. Actual throughput depends on negotiation and congestion. The active display is enlarged and the other displays stay visible as thumbnails. |
| Control | One selected DataChannel carries Qwen events. The first `session.updated` unlocks the tracks. The first local PCM submission completes before desktop video starts. The desktop defaults to semantic VAD. Further tool updates keep the negotiated media and VAD unchanged. |
| Timing | Local capture times, screen revisions and sender statistics constrain stale decisions. The application has no server acknowledgment of which frame the model selected, custom H.264 SEI, forced keyframe or hardware encoder guarantee. |

[Desktop video](../src/Groundfly.Windows/Media/RtcSurface.cs) keeps the full field of view and scales the WebRTC copy to at most 307,200 pixels. Chromium adapts bitrate within the two-frame-per-second budget. Local change detection and a separate read-only view retain the original capture. A [1024 × 768 trial](https://github.com/Wimen/groundfly/actions/runs/50255347468) hit a frame length limit of 262144. [Reducing only the transport copy](https://github.com/Wimen/groundfly/actions/runs/50255073175) let the same microphone sample open Notepad. These client settings cannot guarantee the encoded size of every frame.

The WebRTC peer never sends manual audio or image buffer commits. A failed peer closes the session. The optional [connection check](../src/Groundfly.Core/QwenConnectionCheck.cs) opens a disposable peer with a built-in Mandarin clip and a random five-digit challenge. The dialog requires a completed, matching answer before it reports success. It opens no microphone, captures no screen and cannot run tools. It tests model access at that moment. It cannot establish device access or future service availability.

After a brief desktop stall the native microphone can send two 40 ms blocks in 40 ms. If the track runs more than 80 ms ahead, the peer delays the next audio acknowledgement. This leaves control events, stop and screen updates independent. A stalled writer or a track more than 320 ms ahead still terminates the peer. Native code also rejects microphone blocks that are a second old. Neither side drops words to catch up.

The [Qwen WebRTC guide](https://help.aliyun.com/zh/model-studio/omni-realtime-webrtc-access) describes the dedicated workspace host, signaling and DataChannel. The [WebRTC example](https://help.aliyun.com/zh/model-studio/best-practice-webrtc-omni-realtime) covers media order and video cadence. [Client events](https://help.aliyun.com/zh/model-studio/client-events) and [server events](https://help.aliyun.com/zh/model-studio/server-events) define tool output and continuation.

## Accessibility and pixels

[Windows UI Automation](../src/Groundfly.Windows/DesktopTarget.cs) helps match labels, control types, focus, bounds and enabled state. A [scoped Chromium request](../src/Groundfly.Windows/ChromiumAccessibility.cs) asks the authorized foreground root and at most one visible renderer for accessibility support. A single [worker](../src/Groundfly.Windows/AccessibilityWarmup.cs) bounds the optional call. A fresh lookup reacquires the authorized root. A blocked provider can outlive the wait, so the client refuses to queue more warm-ups.

The [comparison test](../tests/browser/accessibility.py) uses CDP in a separate browser over a private pipe. It checks labels, focus, disabled state and checkbox changes. A label painted only into a canvas has no matching child control. Ordinary installed browsers need no debug port, extension or restart. Website and Electron support varies. Groundfly never turns a missing accessible target into an arbitrary click.

[Windows UIA threading](https://learn.microsoft.com/windows/win32/winauto/uiauto-threading) · [Windows object requests](https://learn.microsoft.com/windows/win32/winauto/wm-getobject) · [Electron accessibility](https://www.electronjs.org/docs/latest/tutorial/accessibility)

## Commands available to the model

| Family | Product behavior |
| --- | --- |
| Mouse and control actions | Locate an enabled control, point, select supported actions, scroll, toggle or request a reviewed click. Opening apps and activating unique windows use Windows-specific adapters. No general drag or unrestricted coordinate click. |
| Keyboard | A small set of supported keys. No general hold, arbitrary chord or persistent key-down state. |
| Editing | Fill an eligible empty editor. Append, start a line or replace the latest owned suffix after verifying its identity and caret. The streamed draft is a preview. |
| Waiting and checking | `wait` looks for a meaningful change. `await_user` suspends observation until explicit handback. The host can veto a stale or unsupported action. |
| Overlays | A click-through [WPF layer](../src/Groundfly.Windows/GuideLayer.cs) draws outlines, circles, arrows and editable notes. No freehand ink or modification of document pixels. |

Groundfly uses JSON function calls. [Intent tracking](../src/Groundfly.Core/LiveIntent.cs) represents provisional, incremental, complete and cancelled states locally. Incremental write-through could alter autosave or trigger suggestions, so a partial draft has no write authority.

### Notes during a task

An ordinary voice turn and an ongoing task share `point`, `screen_note` and `annotation`. [Persistent notes](../src/Groundfly.Windows/AnchoredNotes.cs) follow a foreground surface independently of the next click preview. Up to five lines can be appended and edited. Changing the window, title or client geometry retires the notes. These overlays pass mouse input through and are excluded from screen sharing.

An ongoing task returns `Displayed` for a local mark. It can request another decision on unchanged pixels without certifying an edit. The overlay path has no input authority. [Protocol tests](../tests/Groundfly.Tests/CollaborationDrawingTests.cs) cover updates, rejection and handoff. This separation is also visible in [Joyride's label and command handling](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/session.mjs#L197-L215). Groundfly uses its own Qwen tool schema and Windows renderer.

### What streams before a write

Each [utterance](../src/Groundfly.Core/LiveIntent.cs) owns one ID. A detected start creates `Begin`. Zero or more `Delta` messages can change the provisional display. Speech end seals the local frame. A complete, matched plan may reach `Ready`. A live intent can be cancelled before completion. Later deltas cannot revive it.

A [text draft](../src/Groundfly.Core/DraftPreview.cs) has its own begin, delta and ready phases. Only a bounded sample of an eligible first text step appears in the [status line](../src/Groundfly.Windows/DesktopDraftPreview.cs). Losing focus, changing the target, withdrawing the request or receiving inconsistent final arguments clears it. A ready preview carries no dispatch authority.

[Per-step receipts](../src/Groundfly.Core/DesktopProgress.cs) record proposed, dispatched, verified, already satisfied and uncertain states. For a two-step request, a verified title followed by a cancelled checkbox remains a single verified write. See the [state](../tests/Groundfly.Tests/LiveIntentTests.cs), [draft](../tests/Groundfly.Tests/DraftPreviewTests.cs) and [receipt tests](../tests/Groundfly.Tests/DesktopReceiptTests.cs).

A WebRTC utterance normally receives `input_audio_buffer.committed`. The client also accepts a matching `conversation.item.created` for a single user audio part after speech stops. Repeated acknowledgements cannot dispatch twice. If a reply arrives with neither acknowledgement, the client drops it and asks for a fresh utterance. See [input event ordering](../tests/Groundfly.Tests/TrackInputTests.cs).

### Native text fields and the Windows taskbar

A [Windows replay](https://github.com/Wimen/groundfly/actions/runs/50231080685) reproduced an extra confirmation when the only changed pixels were below the desktop work area. Groundfly still sends the complete desktop. The [local check](../src/Groundfly.Windows/EditorSurface.cs) can also bind a single untargeted text insertion to an empty, focused native editor. It requires a single display with a verified Windows taskbar and an exact hash of all unscaled work area pixels, the editor identity, input timestamp and window geometry. Every observation since the bound frame must agree. A lost focus, a changed pixel inside the work area, a missing observation digest or a changed input timestamp invalidates this evidence. Coordinates, search fields, multiple steps and other displays keep their full-screen checks.

A spoken request to open an application or switch to a named window has no screen coordinates. [Window selection](../src/Groundfly.Windows/DesktopSwitch.cs) asks the user to choose between duplicate matches. Before activating a unique match, [Windows dispatch](../src/Groundfly.Windows/WindowCatalog.cs) checks the window identity, current desktop, foreground and user input again. A clock update alone cannot redirect the switch. Expired turns are discarded.

## Ongoing tasks

[Task tools](../src/Groundfly.Core/TaskTools.cs) constrain the current goal. The [track planner](../src/Groundfly.Core/QwenTrackPlanner.cs) switches the tool vocabulary on the original connection. Spoken controls use `control_task`. A spoken question can use `answer_user` on the development branch. Only a fresh visual decision uses `propose_steps` within the active task. A valid response must have one owner. An ambiguous response cannot release a pending edit.

### Continuing without another utterance

The [RTC comparison](https://github.com/Wimen/groundfly/actions/runs/50241349325) found that a silent `response.create` could use the previous visible label even after the encoder sent eleven new frames. The API provides no per-decision video receipt. Groundfly therefore adds explicit evidence to the pending tool result when a task needs to inspect a change.

1. During `wait`, Windows compares the foreground client area locally. It ignores caret blinks, waits for input and pixels to settle, then waits for a new accepted video frame. An unchanged view costs no further inference. An explicit `await_user` pauses sampling and publication until the user hands back control.
2. [ChangedControl](../src/Groundfly.Windows/ChangedControl.cs) can identify one visible button whose label changed or a checkbox whose label or checked state changed. Both samples must match the same control, bounds and window. Only the relevant visible label and state can enter the receipt. The full accessibility tree stays local.
3. Without that match, [TaskScreenReader](../src/Groundfly.Windows/TaskScreenReader.cs) reuses the buffer already accepted by the video sender. The local window comparison image stays on the PC. A [read-only request](../src/Groundfly.Core/QwenImageObserver.cs) on a short [Qwen WebSocket](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) uses the same model, key and workspace. It commits 200 ms of zero PCM and one JPEG, then asks about the current task. It has no tools, microphone input or prior conversation. This extra request can add latency and model usage.
4. The planner attaches a bounded `current_view` with its frame number and source to the original tool result. The RTC session chooses whether to act, wait again or finish. A handback, rejected proposal or navigation can also require a fresh view. A verified text edit or toggle already has a local readback.
5. A takeover cancels an outstanding read. If the view changes before receipt, the controller discards that description and samples again with the pending call. Repeated changes, missing evidence and uncertain input cause a pause or stop. A late reply cannot authorize a write.

### Intervention and progress

When a user says “Continue” or revises the goal, the latest accepted control call owns the next observation. A direct button press during a requested wait keeps the pending call. If the user speaks first, the button waits for the new directive. A confirmed pause can be resumed by button or speech. A stale directive cannot release a newer hold. [Handoff tests](../tests/Groundfly.Tests/TrackTaskTests.cs) check the call IDs, frames and revision data.

A task records verified action kinds, explicit handbacks, already satisfied states, waits and the current revision in memory. The host can decline an unsafe operation or require a human to click. A manual handback never increments the count of verified writes. When local target checks are available, a changed image alone cannot authorize repeating the last verified text edit. An explicit revision can request it again. A new foreground application during a task invalidates the old draft and requires explicit resumption.

The listening window expires after 60 seconds without accepted speech. Its five-minute ceiling does not restart on return from a task. A separately approved task has up to 180 seconds, 36 planning turns and 16 verified actions. The next ordinary turn requires an acknowledged tool reset, quiet audio and a still valid grant. A clean text-only continuation can return to listening with a request to speak again. An ambiguous reply, disconnect or uncertain operation cannot silently resume the task. No durable notebook, background task queue or automatic replay survives a disconnected session.

The 0.1.0 installer treats a visual position as guidance. [The client](../src/Groundfly.Windows/CollaborationView.cs) projects the cue onto the foreground surface, rejects gutters and secondary thumbnails, and waits for the user to click and hand back control.

### Current development branch

The following changes are available on the development branch. The v0.1.0 release page still points to the earlier build.

[The voice strip](../src/Groundfly.Windows/DesktopVoice.cs) enters its listening state after the microphone has produced samples and the client has submitted a frame for the current display. A user who speaks early still sees an acknowledgment. If no image was available when the request ended, the client skips the action. A later frame cannot authorize an earlier request. This local readiness check cannot confirm which picture the model inspected.

* [Task voice](../src/Groundfly.Core/TaskVoice.cs) accepts `answer_user` with a short reply or a screen note. This call cannot change the goal or issue input. During a visual wait the client places either reply beside the active view when space permits, keeps one visible copy and exposes it to screen readers. It observes a new baseline after the answer and needs a subsequent change before requesting another step. Restoring a browser gesture listener requires the same foreground renderer. A retry also requires an unchanged view and input tick. An explicit pause stays paused. Ending the task keeps the call open for a new request once the tool reset is acknowledged. Ending sharing closes the call.
* [Browser search](../src/Groundfly.Windows/TaskBrowser.cs) previews words drawn from the model's transcription of the latest request. The browser and search provider receive the query. The host verifies the native address bar, opens a separate tab and returns visible headings in `search_results` with temporary IDs. The model can choose a row or scroll down at most twice. The preview shows the destination domain. Windows checks the tab, document, link, complete URL, bounds and input state before invocation. An unverified redirect hands control back.
* [Page controls](../src/Groundfly.Windows/TaskPage.cs) become available after an exact, stable landing. The model receives up to 12 temporary IDs with visible labels, roles, option groups and selection state. It can request `open_link` or `choose_option`. The user confirms each one. Windows then reads the document again. A changed tab, URL, document, item, geometry, foreground or selection invalidates the proposal. [Links](../src/Groundfly.Windows/BrowserPage.cs) require a native same-host destination. [Option selection](../src/Groundfly.Windows/BrowserOption.cs) needs the complete visible group. A collapsed menu can expose only its current selection. In that case the person chooses the mode and hands the page back.
* [Visual input](../src/Groundfly.Windows/VisualClick.cs) can bind a single previewed click to a foreground Edge or Chrome canvas. Accessibility checks, the display projection and pixel comparisons must agree. A local change yields `Dispatched`. The model must still determine the effect. [A handoff](../src/Groundfly.Windows/CanvasHandoff.cs) needs a paired gesture in that canvas and stable visual evidence before another autonomous click. An early response can trigger one recheck of a conflicting wait. The client never selects replacement coordinates. See the [turn-taking trial](validation.md#turn-taking-on-a-live-page).

[Media ordering](../src/Groundfly.Core/LiveCapture.cs) matters between turns. After speech ends or an audio buffer is committed, the desktop client requires 160 ms of microphone samples from the new buffer. Quiet samples count. It holds new video submissions until the matching reply drains or a new utterance takes over. The microphone, control channel and local screen sampling continue. A capture that started during the reply is discarded. This cannot recall an RTP packet already in flight.

An active [task](../src/Groundfly.Core/QwenTrackPlanner.cs) uses its own response IDs. It requests a fresh frame and checks encoder progress **before** sending a receipt and requesting the next step. While that request is outstanding, further video submissions wait. A full user hold also pauses screen observation. Neither a successful write nor an outbound RTP counter proves that the provider used a particular frame.

Once the host has bound a canvas and observed a change, [the read-only observer](../src/Groundfly.Core/QwenImageObserver.cs) can describe visible marks and open positions on regularly spaced surfaces. It gets the current published image without a list of past clicks or any tool. The planner on the original peer still owns target selection. Neither component receives test-page records or a game engine's choice.

[Local checks](../src/Groundfly.Windows/VisualChange.cs) compare two stable images with the preceding view. The client uses the bounds of a compact changed patch to veto a conflicting aim. The rejection identifies the model's own proposed point so the planner can avoid repeating it. The patch stays local, requires the same surface and expires with the task. It cannot authorize input, shift a target or identify what the edit means. On repeated conflicts before delivery the client can pause video and ask the user to take over. A new observation follows explicit handback. If a click has already gone out and the host cannot verify its effect, the client stops instead of repeating it.

After a navigation, Edge can return a disabled parent from the previous renderer in its UI Automation tree. [Canvas binding](../src/Groundfly.Windows/BrowserCanvas.cs) reads the element type and current owner from IAccessible2. It allows a detached parent only directly above an enabled document, when the old window is hidden and the unique live renderer, native hit and viewport agree. The renderer is part of the identity checked again before input and after a participant gesture. A disabled web control or overlapping element still prevents automatic dispatch.

When several Edge tabs report visible documents, [the viewport check](../src/Groundfly.Windows/BrowserViewport.cs) compares child windows with the foreground client. Nine native hit tests across the content area must identify the same renderer. A center hit in UI Automation must have exactly one matching outer document. The host rejects a split surface, an overlapping control covering the click or an uncertain document. A result number never grants input after a participant switches tabs. On explicit handback, the app retires the old search and observes the new page.

A tool receipt with an observation names `propose_steps` in `next_tool`. This is a hint inside the application's result data. The public [client event schema](https://help.aliyun.com/zh/model-studio/client-events) leaves tool selection to the model. A terminal acknowledgment asks for no further decision. When the user releases an explicit hold, `hold_released` records only that change of control. The planner must still check whether the requested work is visible. A visual turn can use `wait` without requiring another spoken handback.

On a verified search page, an empty `search_results` array means no headings are visible. A document outside the search has no array. If the model replies with only text during a search or a monitored continuation after a settled step, the [planner](../src/Groundfly.Core/QwenTrackPlanner.cs) can pause video and keep the microphone available. It never converts prose to input. With no pending tool ID to answer, a fresh spoken control must own the next receipt. The observer reads the page again and asks for another choice if link identity or order changed. A partial tool, duplicate event or conflicting response cannot grant a click. An uncertain dispatch cannot use this recovery path. Each reply consumes the task budget.

[Voice recovery tests](../tests/Groundfly.Tests/SpokenChoiceTests.cs) cover a missing tool after a page opens, text on consecutive turns, an explicit hold, a visual wait and a user ending the task. A [position handback](../tests/Groundfly.Tests/PositionHandoffTests.cs) has different semantics. The original proposal was explicitly withheld and its tool still exists. The user can click Continue or speak. Speech replaces the pending call ID, while the next observation retains `previous=Rejected`. Neither path replays the withheld click.

The [speech listener](../src/Groundfly.Core/TaskVoice.cs) accepts either a `control_task` directive or a display-only `answer_user` call during an active task. If a spoken correction receives only prose or a misplaced `propose_steps` call, the task stays paused and asks the user to repeat. A manual pause supersedes a late control. After a valid revision, the planner sees the current page again before choosing a result.

[Opening and switching apps](../src/Groundfly.Windows/DesktopSwitch.cs) share a [list of installed product names](../src/Groundfly.Windows/InstalledApps.cs). Windows checks the application identity of a matching window. Only an explicit open request can create a process. If more than one window matches, the choice stays with the user.

A named browser request can reuse a verified foreground window. After one request to Windows, [activation](../src/Groundfly.Windows/WindowCatalog.cs) samples the same window and process twice. The title may change only when a unique browser was requested by name. A window selected from a list or by its caption still needs the original title. A different foreground window, a new input event or a disabled owner stops the operation.

A [landing check](../src/Groundfly.Windows/BrowserLanding.cs) looks for a stable document and visible signs of a browser error or verification screen. An unresolved navigation retains the pending operation. The user can take over and explicitly resume in the same browser. The app observes again before considering another action. When the task ends, the voice strip waits for confirmation that the normal tools are available before inviting another request.

### What the Android reference establishes

[Joyride](https://github.com/fundotinc/joyride/tree/d30f86292e4580c4727d304abb671d8a27bccb26) is an unofficial Android client. It shows how a client can handle the protocol. It cannot establish the number of backend models or the behavior of the official desktop app. Its [next two revisions](https://github.com/fundotinc/joyride/compare/d30f86292e4580c4727d304abb671d8a27bccb26...866734f6b32d6aefb258a7bd912795cda7bc5e1e) changed account guidance and build packaging. The runtime and tests stayed the same. All 118 Node tests passed locally with simulated events. This check did not use a device or an OpenAI session.

| Client behavior | Joyride | Groundfly |
| --- | --- | --- |
| Voice and display | [WebRTC tracks and data channel](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/service/src/inc/fun/joyride/skydive/SkydivePeer.kt#L134-L149) | WebRTC for live media and Qwen events. A separate, read-only request can check a changed image. |
| Target identity | [Capture timestamp in H.264](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/service/src/inc/fun/joyride/skydive/SkydiveVideo.kt#L7-L25) echoed by its peer | Local screen revision, capture time, foreground and effect checks. No per-action timestamp echo is assumed. |
| Commands | [Separate command and label events](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/session.mjs#L196-L215). [Provisional fragments](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/commands.mjs#L174-L232) wait for a ready body. | Tool argument fragments can drive a preview. Only a completed, validated proposal can enter the input path. |
| Voice handoff | [Stop a turn or disconnect](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/commands.mjs#L349-L360). [Clear old frame references and request a new observation](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/android.mjs#L401-L428). | Stop a turn, end a task or end sharing. Reacquire the current view after human intervention. |
| Moving content | [Pointer down, motion and release](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/android.mjs#L316-L354) share a bounded gesture. | A local mark can move. Groundfly cannot yet drag an object inside another app. |
| Network loss | [Wait for ICE recovery on the same peer](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/session.mjs#L72-L94), with no replay of the instruction. | The current [peer](../src/Groundfly.Windows/Media/peer.js) closes on disconnection. Starting again creates a new call. |

The [Android benchmark](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/docs/benchmark.md#L15-L22) reports 65–68 ms median frame age at 30 fps in local loopback. For speech and actions, compare the [Windows measurements](validation.md#live-voice-and-app-identity) from the last spoken audio block to verified foreground activation.

## Optional decision review

The Qwen realtime model owns planning and action selection. An explicitly enabled [decision review](../src/Groundfly.Windows/DesktopReview.cs) can add a short check on eligible ordinary actions. This separate HTTPS service has no input authority. A reviewed session cannot silently transfer into automatic multi-step control.

## Testing

The [Windows test harness](validation.md#reproduce-the-window-task-tests) exercises local input and focus. The [fresh-video probe](validation.md#optional-live-checks) checks whether the provider can identify a target that appeared after a tool receipt. Each check covers a different part of the session.
