# When the desktop can respond before a plan is ready

[Architecture](architecture.md) · [Windows evidence](validation.md) · [中文使用说明](../README.zh-CN.md)

A request such as “会议主题输入项目复盘，然后勾选显示议程” has two targets. The assistant can outline the title while it waits to learn the second step. The confirmation clock starts only after the complete plan arrives and the application is checked again.

## Three decisions for Groundfly

| Observation in [Open Skydive at e190698](https://github.com/Valen-Team/open-skydive/tree/e190698383e95af9b708a418b5d2f1f11eaff3cb) | Windows behavior | How to check |
| --- | --- | --- |
| [Provisional speech](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex-preview.mjs#L9-L42) can identify a local target. The [action parser](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/action-stream.mjs#L7-L58) waits for a complete object. | Groundfly can already mark a spoken label from an optional caption. With Qwen, [ProposalHint](../src/Groundfly.Core/ProposalHint.cs) can also extract the first complete step while arguments are streaming. The display gets only a name and shape. It never receives proposed text to type, coordinates or a note from this path. | [Protocol tests](../tests/Groundfly.Tests/ProposalHintTests.cs) split a quoted brace across packets, change call IDs, cancel with F8 and delay the final response. [DayTests](../tests/Groundfly.Windows.Tests/DayTests.cs) checks a visible mark with no enabled confirmation or changed checkbox. |
| [Local speech onset](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex.mjs#L81-L108) can interrupt a plan before transcription catches up. | A local audio detector and F8 can withdraw pending work while the socket is busy. [DesktopCaptions](../src/Groundfly.Windows/DesktopCaptions.cs) can retain matching outline pixels across a fresh lookup. A new utterance cannot inherit the previous action. | [Conversation tests](../tests/Groundfly.Tests/ConversationTests.cs) block the sender. [Desktop follow tests](../tests/Groundfly.Windows.Tests/DesktopFollowTests.cs) change applications while a plan is pending. |
| The [visual stream](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/visual-stream.mjs#L69-L161) qualifies a frame by capture start time and focus. | Groundfly samples a local revision before capture. Adoption of a different foreground app, native dispatch and provider return each advance it. Both media paths recheck after encoding and when the sender becomes available. A stale frame gives way to a fresh sample at the provider's permitted rate. | [Frame tests](../tests/Groundfly.Tests/FrameTimingTests.cs) cover blocked sends, a change during capture and A → B → A with identical pixels. [Dispatch tests](../tests/Groundfly.Windows.Tests/DesktopDispatchTests.cs) cover a provider that returns after cancellation. |

The [Bailian event reference](https://help.aliyun.com/zh/model-studio/server-events) defines `response.function_call_arguments.delta` and `.done`. Groundfly binds fragments to one active response, item, call and output slot. A marker can also start at `.done` if the service sends no fragments. It may never appear if the final reply arrives immediately, the control is ambiguous or the target is an unnamed editor. The [full response check](../src/Groundfly.Core/RealtimeResponse.cs) still requires matching complete arguments and a single completed call.

Discarding a queued image cannot retract bytes already sent or force a provider to use a specific frame. Windows target verification therefore uses the current application. Screen revision changes do not expand the source of a one-image request.

## Should the demo use a second model by default?

The [upstream measurements](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/docs/performance.md#L81-L99) use Linux, Chrome, synthetic English speech and automated approval of expected clicks. The tasks are three filter changes in TodoMVC and three page changes in Chrome settings. Timing begins with the first audible packet. The medians use successful attempts only.

| Upstream configuration | Completed | First click, median | Third action verified, median | Median requests per success |
| --- | ---: | ---: | ---: | ---: |
| DeepSeek Flash and internal Valen 4B | 10/10 | 2.91 s | 5.89 s | 15 |
| DeepSeek Flash alone | 9/10 | 3.23 s | 6.00 s | 3 |

In the last four alternating pairs, each mode won twice. The sample is too small to attribute the 0.11 s difference to the extra model. Groundfly keeps Qwen as its default. MOSS uses its own realtime protocol. Either can opt into a limited Bailian review. That review checks proposals, while Open Skydive's [dual mode](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/dual-brain.mjs#L286-L365) can overlap routing, localization and assessment with planning.

Our [voice trials](voice-trials.md) usually start the latency clock at the end of speech. Comparing the two tables directly would include speaking time on one side alone. No Valen service, runtime or source code is required by Groundfly.
