# When the desktop can respond before a plan is ready

> **Earlier engineering notes.** For the 0.1.0 voice app, see the [current architecture](architecture.md) and [validation record](validation.md#current-windows-build).

[Available commands](architecture.md#commands-available-to-the-model) · [Skydive and OpenDive](skydive-notes.md) · [Windows validation](validation.md)

A request such as “会议主题输入项目复盘，然后勾选显示议程” has two targets. The assistant can outline the title while it waits to learn the second step. The confirmation clock starts only after the complete plan arrives and the application is checked again.

## One utterance, two steps

The [Qwen session](../src/Groundfly.Core/LiveConversation.cs) receives one tool call over a WebSocket. Groundfly tracks its progress with a [local intent](../src/Groundfly.Core/LiveIntent.cs). A single utterance can contain several requested actions. The progress events apply to the utterance as a whole.

| Stage | What the app knows | What the user can see |
| --- | --- | --- |
| `Begin` | A new utterance has started. The target may still be unknown. | The previous preview can disappear. |
| `Delta` | A caption changed or the client extracted a named target from the first complete step. Some requests have no such update. | An outline can appear around the meeting title. The field and checkbox are unchanged. |
| `Ready` | The complete proposal passed the first checks. Windows still needs to resolve targets and check each step. | The title can enter preview. A later checkbox change depends on the result of the first step. |
| `Completed` or `Cancelled` | The intent has ended. The [Windows executor](../src/Groundfly.Windows/DesktopExecution.cs) reports the outcome. | A new request can stop a pending check. A title already written may remain. |

In 0.1.0, no fragment of a proposed title reaches the editor during generation. Additional [draft edits](desktop-editing.md) are separate commands. A streamed target speeds up feedback without committing partial text.

## Decisions for Groundfly

| Observation in [Open Skydive at e190698](https://github.com/Valen-Team/open-skydive/tree/e190698383e95af9b708a418b5d2f1f11eaff3cb) | Windows behavior | How to check |
| --- | --- | --- |
| [Provisional speech](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex-preview.mjs#L9-L42) can identify a local target. The [action parser](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/action-stream.mjs#L7-L58) waits for a complete object. | Groundfly can already mark a spoken label from an optional caption. With Qwen, [ProposalHint](../src/Groundfly.Core/ProposalHint.cs) can also extract the first complete step while arguments are streaming. The display gets only a name and shape. It never receives proposed text to type, coordinates or a note from this path. | [Protocol tests](../tests/Groundfly.Tests/ProposalHintTests.cs) split a quoted brace across packets, change call IDs, cancel with F8 and delay the final response. [DayTests](../tests/Groundfly.Windows.Tests/DayTests.cs) checks a visible mark with no enabled confirmation or changed checkbox. |
| [Local speech onset](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex.mjs#L81-L108) can interrupt a plan before transcription catches up. | A local audio detector and F8 can withdraw pending work while the socket is busy. [DesktopCaptions](../src/Groundfly.Windows/DesktopCaptions.cs) can retain matching outline pixels across a fresh lookup. A new utterance cannot inherit the previous action. | [Conversation tests](../tests/Groundfly.Tests/ConversationTests.cs) block the sender. [Desktop follow tests](../tests/Groundfly.Windows.Tests/DesktopFollowTests.cs) change applications while a plan is pending. |
| The [visual stream](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/visual-stream.mjs#L69-L161) qualifies a frame by capture start time and focus. | Groundfly samples a local revision before capture. Adoption of a different foreground app, native dispatch and provider return each advance it. Both media paths recheck after encoding and when the sender becomes available. A stale frame gives way to a fresh sample at the provider's permitted rate. | [Frame tests](../tests/Groundfly.Tests/FrameTimingTests.cs) cover blocked sends, a change during capture and A → B → A with identical pixels. [Dispatch tests](../tests/Groundfly.Windows.Tests/DesktopDispatchTests.cs) cover a provider that returns after cancellation. |

The [Bailian event reference](https://help.aliyun.com/zh/model-studio/server-events) defines `response.function_call_arguments.delta` and `.done`. Groundfly binds fragments to one active response, item, call and output slot. A marker can also start at `.done` if the service sends no fragments. It may never appear if the final reply arrives immediately, the control is ambiguous or the target is an unnamed editor. The [full response check](../src/Groundfly.Core/RealtimeResponse.cs) still requires matching complete arguments and a single completed call.

Open Skydive’s [dual mode](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/dual-brain.mjs#L286-L365) can split routing, localization and planning between models. Groundfly uses Qwen to propose steps and an optional [reviewer](architecture.md#optional-decision-review) to check a narrow question. Only the desktop client dispatches input.
