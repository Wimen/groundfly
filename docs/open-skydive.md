# When the desktop can respond before a plan is ready

[Architecture](architecture.md) · [Windows evidence](validation.md) · [中文使用说明](../README.zh-CN.md)

A request such as “会议主题输入项目复盘，然后勾选显示议程” has two targets. The assistant can outline the title while it waits to learn the second step. The confirmation clock starts only after the complete plan arrives and the application is checked again.

## Decisions for Groundfly

| Observation in [Open Skydive at e190698](https://github.com/Valen-Team/open-skydive/tree/e190698383e95af9b708a418b5d2f1f11eaff3cb) | Windows behavior | How to check |
| --- | --- | --- |
| [Provisional speech](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex-preview.mjs#L9-L42) can identify a local target. The [action parser](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/action-stream.mjs#L7-L58) waits for a complete object. | Groundfly can already mark a spoken label from an optional caption. With Qwen, [ProposalHint](../src/Groundfly.Core/ProposalHint.cs) can also extract the first complete step while arguments are streaming. The display gets only a name and shape. It never receives proposed text to type, coordinates or a note from this path. | [Protocol tests](../tests/Groundfly.Tests/ProposalHintTests.cs) split a quoted brace across packets, change call IDs, cancel with F8 and delay the final response. [DayTests](../tests/Groundfly.Windows.Tests/DayTests.cs) checks a visible mark with no enabled confirmation or changed checkbox. |
| [Local speech onset](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex.mjs#L81-L108) can interrupt a plan before transcription catches up. | A local audio detector and F8 can withdraw pending work while the socket is busy. [DesktopCaptions](../src/Groundfly.Windows/DesktopCaptions.cs) can retain matching outline pixels across a fresh lookup. A new utterance cannot inherit the previous action. | [Conversation tests](../tests/Groundfly.Tests/ConversationTests.cs) block the sender. [Desktop follow tests](../tests/Groundfly.Windows.Tests/DesktopFollowTests.cs) change applications while a plan is pending. |
| The [visual stream](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/visual-stream.mjs#L69-L161) qualifies a frame by capture start time and focus. | Groundfly samples a local revision before capture. Adoption of a different foreground app, native dispatch and provider return each advance it. Both media paths recheck after encoding and when the sender becomes available. A stale frame gives way to a fresh sample at the provider's permitted rate. | [Frame tests](../tests/Groundfly.Tests/FrameTimingTests.cs) cover blocked sends, a change during capture and A → B → A with identical pixels. [Dispatch tests](../tests/Groundfly.Windows.Tests/DesktopDispatchTests.cs) cover a provider that returns after cancellation. |

The [standalone speech controls](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/duplex.mjs#L7-L15) illustrate an important distinction. “Please stop” can cancel a turn. “Click Cancel” names a control. Groundfly applies a [small local vocabulary](../src/Groundfly.Core/SpeechCue.cs) only to the final transcript for a matching live turn. A standalone stop withdraws pending work while keeping the session open. The [offline tests](../tests/Groundfly.Tests/SpokenTakeoverTests.cs) cover late finals, revised prefixes, stale service replies and the next independent utterance. This behavior needs Qwen captions or MOSS native transcription.

The [Bailian event reference](https://help.aliyun.com/zh/model-studio/server-events) defines `response.function_call_arguments.delta` and `.done`. Groundfly binds fragments to one active response, item, call and output slot. A marker can also start at `.done` if the service sends no fragments. It may never appear if the final reply arrives immediately, the control is ambiguous or the target is an unnamed editor. The [full response check](../src/Groundfly.Core/RealtimeResponse.cs) still requires matching complete arguments and a single completed call.

Discarding a queued image cannot retract bytes already sent or force a provider to use a specific frame. Windows target verification therefore uses the current application. Screen revision changes do not expand the source of a one-image request.

## What happens when Windows changes focus mid-sentence?

In the [later Open Skydive voice flow](https://github.com/Valen-Team/open-skydive/blob/cc2df15feb91a208e3a26856192dd4387dd3fad4/desktop/voice-flow.mjs#L124-L139), two failed focus lookups cannot prove that the same window stayed active. It [rechecks the window before issuing the first step](https://github.com/Valen-Team/open-skydive/blob/cc2df15feb91a208e3a26856192dd4387dd3fad4/desktop/voice-flow.mjs#L477-L485).

During a desktop share, Windows can briefly report no foreground window. The floating control still remembers the last application for display. [Groundfly checks the current owner at speech onset](../src/Groundfly.Windows/DesktopFocus.cs), then [checks the target again when the plan arrives](../src/Groundfly.Windows/DesktopVoice.cs). A sentence that began during a gap stays unbound even if the old app returns. The user can repeat it in the intended app without reconnecting. The [Windows test](../tests/Groundfly.Windows.Tests/DesktopFollowTests.cs) covers missing, different and matching window handles and a live foreground switch.

Two other implementation details are useful for comparison. [OpenSky](https://github.com/saadkamal/opensky/blob/240d406e90fb819e9612e1f90a62f24d7d65193c/app/pointing.js#L59-L95) reuses a local OCR worker for labels and drops cancelled reads. Groundfly currently prefers Windows accessibility identifiers for edits. [Freefall’s macOS popover](https://github.com/walidboulanouar/freefall/blob/6066e577444ff92e4ec599dcc36925b476e09cd6/app/Sources/FreefallApp/PopoverView.swift) keeps the command surface on the monitor. Our [floating control](../src/Groundfly.Windows/FloatingDock.xaml.cs) and [command bar](../src/Groundfly.Windows/DesktopBar.xaml.cs) already constrain the visible card when the user moves it. Physical mixed-DPI monitors still need testing.

## Should the demo use a second model by default?

The [upstream measurements](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/docs/performance.md#L81-L99) use Linux, Chrome, synthetic English speech and automated approval of expected clicks. The tasks are three filter changes in TodoMVC and three page changes in Chrome settings. Timing begins with the first audible packet. The medians use successful attempts only.

| Upstream configuration | Completed | First click, median | Third action verified, median | Median requests per success |
| --- | ---: | ---: | ---: | ---: |
| DeepSeek Flash and internal Valen 4B | 10/10 | 2.91 s | 5.89 s | 15 |
| DeepSeek Flash alone | 9/10 | 3.23 s | 6.00 s | 3 |

In the last four alternating pairs, each mode won twice. The sample is too small to attribute the 0.11 s difference to the extra model. Groundfly keeps Qwen as its default. MOSS uses its own realtime protocol. Either can opt into a limited Bailian review. That review checks proposals, while Open Skydive's [dual mode](https://github.com/Valen-Team/open-skydive/blob/e190698383e95af9b708a418b5d2f1f11eaff3cb/desktop/dual-brain.mjs#L286-L365) can overlap routing, localization and assessment with planning.

Our [desktop checks with Qwen](qwen-desktop.md) and [voice trials](voice-trials.md) usually start the latency clock at the end of speech. Comparing the two tables directly would include speaking time on one side alone. No Valen service, runtime or source code is required by Groundfly.
