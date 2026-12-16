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

## What changed in this build

1. **Separate a field readback from a list refresh.** [ResultGate](../src/Groundfly.Windows/ResultGate.cs) records the identities of matching suggestions before an eligible search field is filled. A subsequent click needs a new identity, a stable target on two observations, and a final lookup in the same application. [AutocompleteTests](../tests/Groundfly.Windows.Tests/AutocompleteTests.cs) keeps an old, identically named button at the same position, replaces it late, leaves it unchanged or cancels before a late replacement. A provider that reuses an identity can cause a conservative stop. A new identity alone cannot prove the semantic relevance of a result.
2. **Measure how old a view can be.** [FrameTiming](../src/Groundfly.Core/LiveCapture.cs) uses one monotonic clock for capture, transport encoding, waiting for the shared sender and socket completion. [PracticeTests](../tests/Groundfly.Windows.Tests/PracticeTests.cs) records the age of the most recently reported, fully sent frame at preview and dispatch. A sample can be missing if reporting is late. The number is local and cannot identify a frame consumed by the model.
3. **Keep obsolete work off the wire.** A live image waiting for the sender expires after one local sampling interval. Started socket writes, approved single images and audio keep their normal lifetime. A live connection takes a fresh first frame after setup. The consent thumbnail can be several seconds old.
4. **Let the user change direction.** Partial speech can point early. A completed request can start a short, cancellable preview while audio continues. A changed command, a new utterance, a focus change or F8 can retire pending work. Once Windows has received an action, its result can be uncertain. The client never retries it automatically.
5. **Use the desktop as context.** The initial screen has a small floating control. An active desktop share follows the user across windows. A switch is its own step. The next request uses the new foreground app. [GuideLayer](../src/Groundfly.Windows/GuideLayer.cs) can draw text, arrows and grouped targets without writing to the application.

## What to measure next

For each interaction, time the end of speech, first stable hint, complete proposal, visible preview, dispatch and visible effect separately. Record whether the user corrected the command and whether the app accepted exactly one action. A fast wrong click counts as a failed task. Report paired tests with identical inputs, settings and approval delays.

Long-lived task memory and incremental execution of incomplete tool arguments are outside this demo. Qwen’s local observation and cloud upload rates differ. MOSS negotiates a faster video path but took longer to propose an edit in the [paired voice trials](voice-trials.md). No claim of parity with Skydive follows from the similarity of the client components.
