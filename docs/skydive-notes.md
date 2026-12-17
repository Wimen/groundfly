# What the Skydive reports change for Groundfly

[Windows architecture](architecture.md) · [Window switching](windows-automation.md) · [Validation](validation.md)

A search box makes the difference between sending an action and seeing its effect unusually clear. After typing a query, Windows can report the right text while a previous suggestion is still clickable. Groundfly needs a fresh observation before the next click. Higher video throughput alone cannot resolve this race.

## What the evidence supports

| Source | What it establishes | What remains open |
| --- | --- | --- |
| [OpenAI’s launch article](https://openai.com/index/meet-skydive/) | Desktop video continues during actions. Voice reaches the model as audio tokens. The interaction can overlap perception, user speech and execution. | Server frame selection, the effective visual token rate, the KV cache implementation and how much a particular action depends on a given frame. |
| [OpenAI’s Mac guide](https://help.openai.com/en/articles/20001745-using-skydive-on-your-mac) | Mouse or keyboard input can pause activity. The assistant can resume. Stop ends the current task. | How a specific app acknowledges a partial action and whether subsequent work may resume. |
| [System card, section 10.4.2](https://deploymentsafety.openai.com/gpt-6-1-terra/skydive) | A fast first check can escalate a proposed action to a second reasoning system. | The implementation is separate from the optional Bailian decision model in Groundfly. The Windows demo runs without it. |
| Client analysis in the two technical reports | The reported macOS components suggest native screen capture, media transport, system events, app-specific integration and an independently drawn overlay. These are useful boundaries for a Windows port. | The exact codec settings, frame metadata, streamed command grammar, receipt names and persistence scheme are implementation hypotheses. The [linked secondary analysis](https://zhuanlan.zhihu.com/p/2116253018836448549) could not be independently retrieved during this review. |

Read the published speedups with their denominators. OpenAI’s 17× and 26× compare response to new visual information in a single-click task at two service tiers. The separate OSWorld 2.1 result is about 11 minutes to about 2 minutes per task. Neither figure predicts performance with Qwen or MOSS. The report’s 345 ms search timeline illustrates how to measure a delay. It is not an observed benchmark.

## What OpenDive found in Skydive

[OpenDive's launch walkthrough](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/docs/research/skydive-ux.md) collects 13 screenshots from the [OpenAI broadcast](https://www.youtube.com/watch?v=suIHOhNhgao). The last column suggests Windows tests based on those scenes.

| Visible in the broadcast | Groundfly today | Test to run |
| --- | --- | --- |
| [02:17](https://www.youtube.com/watch?v=suIHOhNhgao&t=137s) to [02:23](https://www.youtube.com/watch?v=suIHOhNhgao&t=143s) · The same reply becomes larger and red. | [ScreenNote](../src/Groundfly.Windows/ScreenNote.cs) keeps its ID while the user changes its style, text or position. | Run the [continuous note scenario](../tests/Groundfly.Windows.Tests/DrawingSessionTests.cs). The note should grow, change color and move without creating a document edit. |
| [06:50](https://www.youtube.com/watch?v=suIHOhNhgao&t=410s) to [07:03](https://www.youtube.com/watch?v=suIHOhNhgao&t=423s) · A video search ends on the person wearing sunglasses. | A new utterance can withdraw a pending preview. The earlier proposal may still arrive late. | On the [Gomoku board](qwen-handoff.md#try-it-on-windows), change H8 to J8 before dispatch. Deliver the H8 proposal late. Verify a single stone at J8 and an empty H8. |
| [09:24](https://www.youtube.com/watch?v=suIHOhNhgao&t=564s) to [10:27](https://www.youtube.com/watch?v=suIHOhNhgao&t=627s) · A design proposal remains beside the artboard. The revised clock appears beside three checked items. | [GuideLayer](../src/Groundfly.Windows/GuideLayer.cs) draws multiple numbered marks. It has no persistent checklist. | Keep a three-step guide visible while editing a form. Mark each step complete only after reading back the result. Leave an unverified step open. |

### When a proposed action becomes stale

OpenDive's [static analysis of the Mac client](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/docs/research/skydive-teardown.md) reports an update ID, phases (`begin`, `delta`, `ready`, `cancelled`), a preview and `input_video_capture_ntp_ms`. Its [media analysis](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/docs/research/skydive-media-path.md) revises an earlier account of local text parsing. The v1 decoder accepts structured updates. The authors infer where parsing occurs from the installed files. They did not inspect live traffic.

Groundfly can [time the latest frame it sent](../src/Groundfly.Core/LiveCapture.cs). Neither provider adapter identifies the exact frame the model used. If the user changes apps between a hint and a click, the client must discard the hint and recheck the target in the new foreground. A recent socket write alone cannot establish that the old action still applies.

### What OpenDive implements

The public macOS code at [`f78268a`](https://github.com/wenfengwang/opendive/tree/f78268a3ad07d1299f60fea0d160c58f53ea95d0) illustrates three design choices.

- [LiveDrawing](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/macos/Sources/OpenDiveCore/Live/LiveDrawing.swift#L298-L374) keeps drawings until they are cleared. A label ID lets a later instruction change its text, position, color or style without replacing the whole scene.
- [LiveCommands](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/macos/Sources/OpenDiveCore/Live/LiveCommands.swift#L138-L150) passes completed input commands to the executor only when they reach `ready`.
- [LiveActionGate](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/macos/Sources/OpenDiveCore/Live/LiveActionGate.swift#L38-L46) blocks input while the user has control. With a capture timestamp it also rejects commands based on a view from before the user released control or the display changed. Pointer presses get an extra check against drawing changes. A missing timestamp skips these time comparisons.

OpenDive's [correction experiment](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/docs/research/realtime-experiments.md) rejected eight superseded answers on a simulated desktop. Six trials opened the intended app and two stopped. For a Windows comparison, count stale actions, correct replacements and deliberate stops separately. Verify the actual application state after each trial.

## Preview 6 implementation

| Design | Groundfly implementation | Boundary |
| --- | --- | --- |
| Staged intent | [Begin, delta, ready and terminal states](../src/Groundfly.Core/LiveIntent.cs) share a local ID. A provisional target can appear before a complete proposal. | The adapters synthesize these stages from public provider events. Incomplete arguments cannot authorize input. |
| View associated with an action | [Capture evidence](../src/Groundfly.Core/ScreenTimeline.cs) freezes at the utterance boundary. Each resolved match adds its own local lookup time. | The timestamp comes from the client. A later upload cannot supply a missing earlier frame. |
| Editable drawings | [Individual label identities](../src/Groundfly.Core/AnnotationScene.cs) survive editing and removing neighbors. [The host](../src/Groundfly.Windows/DesktopAnnotations.cs) rechecks referenced controls. | The active group belongs to one foreground target and one session. |
| User intervention | [Foreground tracking](../src/Groundfly.Windows/DesktopFocus.cs) and the [dispatch gate](../src/Groundfly.Windows/DesktopDispatch.cs) retire a request even during lookup. | The user must issue a new instruction. The client never resumes an interrupted write on its own. |

See [release validation](validation.md#groundfly-010) for the distinction between protocol replay and native Windows execution.

## Earlier work

1. **Separate a field readback from a list refresh.** [ResultGate](../src/Groundfly.Windows/ResultGate.cs) records the identities of matching suggestions before an eligible search field is filled. A subsequent click needs a new identity, a stable target on two observations, and a final lookup in the same application. [AutocompleteTests](../tests/Groundfly.Windows.Tests/AutocompleteTests.cs) keeps an old, identically named button at the same position, replaces it late, leaves it unchanged or cancels before a late replacement. A provider that reuses an identity can cause a conservative stop. A new identity alone cannot prove the semantic relevance of a result.
2. **Measure how old a view can be.** [FrameTiming](../src/Groundfly.Core/LiveCapture.cs) uses one monotonic clock for capture, transport encoding, waiting for the shared sender and socket completion. [PracticeTests](../tests/Groundfly.Windows.Tests/PracticeTests.cs) records the age of the most recently reported, fully sent frame at preview and dispatch. A sample can be missing if reporting is late. The number is local and cannot identify a frame consumed by the model.
3. **Keep obsolete work off the wire.** A live image waiting for the sender expires after one local sampling interval. Started socket writes, approved single images and audio keep their normal lifetime. A live connection takes a fresh first frame after setup. The consent thumbnail can be several seconds old.
4. **Let the user change direction.** Partial speech can point early. A completed request can start a short, cancellable preview while audio continues. A changed command, a new utterance, a focus change or F8 can retire pending work. Once Windows has received an action, its result can be uncertain. The client never retries it automatically.
5. **Use the desktop as context.** The initial screen has a small floating control. An active desktop share follows the user across windows. A switch is its own step. The next request uses the new foreground app. [GuideLayer](../src/Groundfly.Windows/GuideLayer.cs) can draw text, arrows and grouped targets without writing to the application.

## What to measure next

For each interaction, time the end of speech, first stable hint, complete proposal, visible preview, dispatch and visible effect separately. Record whether the user corrected the command and whether the app accepted exactly one action. A fast wrong click counts as a failed task. Report paired tests with identical inputs, settings and approval delays.

Long-lived task memory and incremental execution of incomplete tool arguments are outside this demo. Qwen’s local observation and cloud upload rates differ. MOSS negotiates a faster video path but took longer to propose an edit in the [paired voice trials](voice-trials.md). No claim of parity with Skydive follows from the similarity of the client components.
