# Skydive interaction design and Windows implementation

> **Earlier engineering notes.** For the 0.2.0 voice app, see the [current architecture](architecture.md) and [validation record](validation.md#current-windows-build).

[Windows architecture](architecture.md) · [Window switching](windows-automation.md) · [Validation](validation.md)

A search box makes the difference between sending an action and seeing its effect unusually clear. After typing a query, Windows can report the right text while a previous suggestion is still clickable. Groundfly needs a fresh observation before the next click. Higher video throughput alone cannot resolve this race.

## What the evidence supports

| Source | What it establishes | What remains open |
| --- | --- | --- |
| [OpenAI’s launch article](https://openai.com/index/meet-skydive/) | Desktop video continues during actions. Voice reaches the model as audio tokens. The interaction can overlap perception, user speech and execution. | Server frame selection, the effective visual token rate, the KV cache implementation and how much a particular action depends on a given frame. |
| [OpenAI’s Mac guide](https://help.openai.com/en/articles/20001745-using-skydive-on-your-mac) | Mouse or keyboard input can pause activity. The assistant can resume. Stop ends the current task. | How a specific app acknowledges a partial action and whether subsequent work may resume. |
| [System card, section 10.4.2](https://deploymentsafety.openai.com/gpt-6-1-terra/skydive) | A fast first check can escalate a proposed action to a second reasoning system. | The implementation is separate from the optional Bailian decision model in Groundfly. The Windows demo runs without it. |
| Client analysis in the technical reports | The reported macOS components suggest native screen capture, media transport, system events, app-specific integration and an independently drawn overlay. These are useful boundaries for a Windows port. | The exact codec settings, frame metadata, streamed command grammar, receipt names and persistence scheme are implementation hypotheses. The [linked secondary analysis](https://zhuanlan.zhihu.com/p/2116253018836448549) could not be independently retrieved during this review. |

Read the published speedups with their denominators. OpenAI’s 17× and 26× compare response to new visual information in a single-click task at two service tiers. The separate OSWorld 2.1 result is about 11 minutes to about 2 minutes per task. Neither figure predicts performance with Qwen or MOSS. The report’s 345 ms search timeline illustrates how to measure a delay. It is not an observed benchmark.

## What OpenDive found in Skydive

[OpenDive's launch walkthrough](https://github.com/wenfengwang/opendive/blob/f78268a3ad07d1299f60fea0d160c58f53ea95d0/docs/research/skydive-ux.md) collects 13 screenshots from the [OpenAI broadcast](https://www.youtube.com/watch?v=suIHOhNhgao). The last column suggests Windows tests based on those scenes.

| Visible in the broadcast | Groundfly today | Test to run |
| --- | --- | --- |
| [02:17](https://www.youtube.com/watch?v=suIHOhNhgao&t=137s) to [02:23](https://www.youtube.com/watch?v=suIHOhNhgao&t=143s) · The same reply becomes larger and red. | [ScreenNote](../src/Groundfly.Windows/ScreenNote.cs) keeps its ID while the user changes its style, text or position. | Run the [continuous note scenario](../tests/Groundfly.Windows.Tests/DrawingSessionTests.cs). The note should grow, change color and move without creating a document edit. |
| [06:50](https://www.youtube.com/watch?v=suIHOhNhgao&t=410s) to [07:03](https://www.youtube.com/watch?v=suIHOhNhgao&t=423s) · A video search ends on the person wearing sunglasses. | A new utterance can withdraw a pending preview. The earlier proposal may still arrive late. | On the [Gomoku board](../README.md#try-it-in-an-app), change H8 to J8 before dispatch. Deliver the H8 proposal late. Verify a single stone at J8 and an empty H8. |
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

## Groundfly 0.1.0

| Design | Groundfly implementation | Boundary |
| --- | --- | --- |
| Staged intent | [Begin, delta, ready and terminal states](../src/Groundfly.Core/LiveIntent.cs) share a local ID. A provisional target can appear before a complete proposal. | The adapters synthesize these stages from public provider events. Incomplete arguments cannot authorize input. |
| View associated with an action | [Capture evidence](../src/Groundfly.Core/ScreenTimeline.cs) freezes at the utterance boundary. Each resolved match adds its own local lookup time. | The timestamp comes from the client. A later upload cannot supply a missing earlier frame. |
| Editable drawings | [Individual label identities](../src/Groundfly.Core/AnnotationScene.cs) survive editing and removing neighbors. [The host](../src/Groundfly.Windows/DesktopAnnotations.cs) rechecks referenced controls. | The active group belongs to one foreground target and one session. |
| User intervention | [Foreground tracking](../src/Groundfly.Windows/DesktopFocus.cs) and the [dispatch gate](../src/Groundfly.Windows/DesktopDispatch.cs) retire a request even during lookup. | An interrupted voice edit needs a new request. For a board preview that never issued a click, Continue asks the model again with a fresh observation. |

See [release validation](validation.md#groundfly-010) for the distinction between protocol replay and native Windows execution. See [the two-step example](open-skydive.md#one-utterance-two-steps) for how early feedback works during a voice request.

## What Skydive-Research adds

[Skydive-Research, revision 3bf7737](https://github.com/leezhuuuuu/Skydive-Research/tree/3bf7737aed07f5311fb63a82eecd0b18ce322088) separates official material, Mac observations and proposals for a clean-room implementation. It contains design notes and example Swift and Go snippets. Its [experiments directory](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/experiments/README.md) lists planned experiments. The repository does not supply a Windows client, measurements from those experiments or access to the production inference engine.

The [blueprint](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/04-clean-room-replication/system-blueprint.md#L10-L11) attributes 85% of the perceived difference to engineering and 15% to the model. It gives no controlled comparison for that split. Its latency ranges are targets for proposed configurations. Use the [Windows measurements](validation.md#where-the-wait-went) to prioritize work here.

Three ideas are useful to Groundfly.

| Idea | Evidence in Groundfly | Next test |
| --- | --- | --- |
| [Change only one input](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/05-experiments/minimal-algorithm-unit.md#L77-L87) | In the [paired checks](validation.md#short-decisions) the question stayed fixed while a turn indicator, export status or two digits changed. Qwen changed its answer in all three pairs. The independent [Notepad test](validation.md#remembering-a-previous-screen) also required a value visible only in a previous frame. | The [late movement test](validation.md#late-movement-with-unchanged-labels) kept names and colors fixed. Repeat with varying lead times and compare controls with and without accessibility metadata. |
| [Reject old work after takeover](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/04-clean-room-replication/protocol-and-sei-spec.md#L121-L136) | A [local frame timeline](../src/Groundfly.Core/ScreenTimeline.cs) tracks captures and completed uploads. [Board previews](../src/Groundfly.Windows/DesktopCollaboration.cs) also check recent input. After a takeover, the old target disappears. Continue starts a fresh observation. [The board replay](validation.md#one-invitation-on-the-public-board) exercised this path. A separate [speech regression test](validation.md#when-the-original-screen-returns) covers a window that changes and then looks identical again. | Deliver an old proposal after the user changes the active monitor and returns. Require the old action to stay cancelled, even if the screen looks identical. |
| [Ask for a clearer view only when needed](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/02-architecture/model-and-inference.md#L15-L34) | Groundfly currently [fits the image](../src/Groundfly.Windows/WindowFrame.cs) within 1,280 × 900 pixels and a JPEG byte limit. Fine print on a second display can shrink. The hosted runner had one display. | Compare identical tasks with small numbers at different DPI settings. Send a fresh detail image from the authorized surface only on ambiguity. Check transcription and target identity as well as bytes and delay. |

**Why check the raw location?** In [three trials](validation.md#late-movement-with-unchanged-labels), the user saw three correct circles. The raw model point missed the current button in all three. Windows resolved the correct name against the live control tree. Scoring the final screenshot alone would credit the model for work the client did. Keep the original point, the local match and the final outcome separate when measuring visual accuracy. No clicks were attempted in these trials.

A few boundaries matter when adapting the examples. The [reference executor](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/04-clean-room-replication/reference-algorithms.md#L193-L250) checks the capture time only if present. The snippet increments an interruption counter but does not compare that counter again when an awaited write returns. Groundfly keeps partial arguments in the preview and checks a complete command before changing another app. A missing timestamp is no proof of freshness. The [server-side discussion](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/02-architecture/model-and-inference.md#L101-L108) also leaves frame selection and context compression open. Qwen receives JPEG and PCM over its public WebSocket API. Mac codec metadata, token budgets and global keyboard redirection have no direct equivalent in this client.

### Checking a visual budget

Keep the dimensions of the winning grid when adapting the [example scaler](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/04-clean-room-replication/reference-algorithms.md#L28-L47). A 3,440 × 1,440 desktop with 32-pixel tiles, a 2,048-tile budget and no padding exposes a rounding edge case. The selected grid fits 70 columns and 29 rows. In binary64, `1440 * (928 / 1440)` evaluates to `928.0000000000001`. Rounding up to an even height produces 930 pixels and an extra tile row.

| Calculation | Width × height | Tile count |
| --- | ---: | ---: |
| Floating-point scale followed by rounding up | 2,218 × 930 | 2,100 |
| Clamp the even output to the chosen grid | 2,218 × 928 | 2,030 |

A minimal calculation for the last rounding step follows. Both dimensions are positive and neither axis needs upscaling.

```python
from math import ceil

width, height = 3440, 1440
budget, patch = 2048, 32
scale, cols, rows = max(
    (min(c * patch / width, r * patch / height), c, r)
    for c in range(1, 256)
    for r in (min(budget // c, 255),)
)
w, h = (2 * ceil(n * scale / 2) for n in (width, height))
assert (cols, rows, w, h) == (70, 29, 2218, 930)
assert ceil(w / patch) * ceil(h / patch) == 2100
w, h = min(w, cols * patch), min(h, rows * patch)
assert ceil(w / patch) * ceil(h / patch) == 2030
```

Python and C++ reproductions agreed on this input. The calculation concerns the example formula only. Groundfly uses a JPEG size limit, and the production Skydive implementation was outside the test.

## Which delay to reduce

[Three Windows games](validation.md#one-invitation-on-the-public-board) showed the longest pauses when the visual session changed. The median from a full proposal to the painted move was 21.5 ms. Preparing the next connection took a median of 1.08 s across six handoffs. The [timing calculation](validation.md#where-the-wait-went) estimated how much of those pauses came from reconnecting. The [current implementation](architecture.md#ongoing-tasks) prefers a new visual session after a confirmed move. That can shift a delay to the next invitation to play. Measure both directions and preserve the time to read a preview.

The proposed [elapsed time credit](https://github.com/leezhuuuuu/Skydive-Research/blob/3bf7737aed07f5311fb63a82eecd0b18ce322088/docs/04-clean-room-replication/protocol-and-sei-spec.md#L133-L136) subtracts transport and inference time from an explicit delay requested by the model. A [Groundfly wait](../src/Groundfly.Core/Collaboration.cs#L202-L225) polls for new evidence. The [white move preview](../src/Groundfly.Windows/DesktopCollaboration.cs#L439-L456) gives the user time to read a visible message and intervene. Neither should be shortened by time spent on an invisible network request.

A requested single move and an ongoing game exercise different paths. The [earlier recording](validation.md#voice-on-windows) shows how to point and play on request. The [current build](validation.md#current-windows-build) lets Qwen choose whether to wait, act or stop on a recognized board. The client can acknowledge a visible stone immediately while Qwen considers the next turn. See [how the task loop works](architecture.md#ongoing-tasks).
