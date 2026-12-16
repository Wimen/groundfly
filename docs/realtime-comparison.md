# Qwen and MOSS on a Windows desktop

These are historical trials with explicit step approval. See [later voice trials](voice-trials.md) and [current Windows checks](validation.md) for the newer desktop behavior and test limits.

[Watch the comparison](model-comparison.mp4) · [Download the six paired observations](meeting-timings.csv) · [Test setup](validation.md) · [Architecture](architecture.md) · [简体中文](../README.zh-CN.md)

**For a live demonstration, start with Qwen 3.8 Omni.** Both services completed the two-step meeting request, followed a moving button and accepted a spoken correction in separate tests. Qwen reached the first actionable preview sooner in each of the three paired runs below. MOSS-Live 1.1 remains an experimental speech option. Its text path can answer without issuing a tool call.

## Where the time went

The [preview build](https://github.com/Wimen/groundfly/commit/12dd852c2696cac0640c48c846fd65db3bdfe3e6) ran both providers sequentially on one hosted Windows machine with the same test window, synthetic speech, captions, step confirmations and optional Bailian review. The request was “会议主题输入项目复盘，然后勾选显示议程” (enter “Project review” in the title, then check “Show agenda”).

The clock starts at the end of the 3.820-second speech clip, excluding trailing padding. Each column is a separate run. Negative times occurred while speech was still playing.

| Event in [run 49722297065](https://github.com/Wimen/groundfly/actions/runs/49722297065) | Qwen | MOSS |
| --- | ---: | ---: |
| First correct outline, visible for at least 150 ms | −2,098 ms | −682 ms |
| First actionable preview | 1,347 ms | 6,037 ms |
| Title verified in the other process | 3,426 ms | 8,312 ms |
| Checkbox preview | 3,729 ms | 8,513 ms |
| Both edits verified | **5,038 ms** | **9,734 ms** |
| Elapsed from first preview to both checks | 3,691 ms | 3,697 ms |
| Window frames sent during the session | 5 | 14 |

The difference at first preview was **4,690 ms**. The difference at the second readback was **4,696 ms**. In this pair, almost the entire gap had appeared before the first decision check started. This includes speech endpoint detection, the network, inference, tool assembly and local target lookup. No server-side trace separates those costs.

[An earlier Qwen recording](https://github.com/Wimen/groundfly/actions/runs/49705419316/job/153112728661) took 1,320 ms to preview and 4,235 ms to finish. The remaining 2,915 ms represented 69% of the wait. This is why the tests measure both the proposal and the actual state of the window.

### Confirmation and review

The fixture held each proposed edit for at least 850 ms before approving it. Review could run during that interval. On the preview build, two checks before the title and checkbox took 1,653 and 538 ms for Qwen, 1,813 and 774 ms for MOSS. Adding the individual timings would double-count overlap. A person may take longer to confirm.

After the speech session ended, the fixture independently pressed the sample's **预览** button and checked the resulting note. This added one review before the gesture and one comparison of the before and after images, for four Bailian calls per provider. The table ends at the second edit, before this separate check.

| Paired run | Review | Qwen preview / both verified | MOSS preview / both verified |
| --- | --- | ---: | ---: |
| [bbae946](https://github.com/Wimen/groundfly/actions/runs/49719704449) | On | 1,377 / 4,976 ms | 3,979 / 8,260 ms |
| [4d2026a](https://github.com/Wimen/groundfly/actions/runs/49721024130) | Off | 1,338 / 3,876 ms | 6,965 / 9,622 ms |
| [12dd852](https://github.com/Wimen/groundfly/actions/runs/49722297065) | On | 1,347 / 5,038 ms | 6,037 / 9,734 ms |

Each row used a different client revision. Qwen ran first in each pair. Network conditions, provider load, vision transport, ASR and client code varied. These runs cannot isolate the effect of review, frame rate or model choice. No P50, P95, comparative cost or reliability claim follows from these samples.

## Did the outline disappear?

A [Qwen recording](https://github.com/Wimen/groundfly/actions/runs/49716618186) exposed a seven-millisecond flash that an event-only check would have counted as a successful early hint. The test now requires the correct target to remain visible for at least 150 ms. A later [MOSS run](https://github.com/Wimen/groundfly/actions/runs/49721024130) showed a 2,071 ms gap between removing the hint and showing a formal preview.

The client now renews a hint only while a fresh lookup agrees on the window, accessible control and bounds. A lookup must succeed within each 700 ms interval. Renewal is capped at eight seconds. A revised or ambiguous instruction clears the hint. A formal proposal resolves the target independently and obtains its own approval.

In the [final pair](https://github.com/Wimen/groundfly/actions/runs/49722297065), the original overlay window remained present through the new lookup for both providers. Qwen held the initial hint for 3,443 ms and MOSS for 6,716 ms. The application logged 2 and 3 ms from handoff to preview. These are event timestamps. The recording samples frames more slowly and cannot resolve a 2 ms display interval.

## Can a second sentence stop a pending change?

In [the correction pair](https://github.com/Wimen/groundfly/actions/runs/49719005854), the fixture said “请输入项目复盘”, withheld the first approval, then started “等等，输入测试会议”. It checked that the field was still empty after the old preview disappeared. Both sessions returned two outcomes and produced exactly one verified edit, `测试会议`.

| Provider | Old preview observed gone from start of second clip | New preview from end of second clip | New title verified from end of second clip |
| --- | ---: | ---: | ---: |
| [Qwen recording](interrupt-qwen.mp4) | 224 ms | 1,702 ms | 2,927 ms |
| [MOSS recording](interrupt-moss.mp4) | 205 ms | 3,481 ms | 4,748 ms |

The first column includes leading silence and polling. A [later Qwen test](https://github.com/Wimen/groundfly/actions/runs/49721439444) separately instrumented the withdrawal of local dispatch permission. It occurred 170 ms after the correction clip began and 34 ms after the first above-threshold PCM block arrived. The observer saw the old preview gone after 200 ms. These timers measure different events. A physical microphone, room noise and human speech were outside this test. A native operation already issued may finish.

## Can the model follow a moving target?

The [moving-button test](https://github.com/Wimen/groundfly/actions/runs/49720107382) played a generic spoken request to circle the blue button and include its letters and digits. At about half a second into speech, the test window changed the button's position **and** its random four-digit label. The instruction contained neither the digits nor the coordinates. The fixture decoded the outgoing frames to check that both layouts had been sent.

| Observation | Qwen | MOSS |
| --- | ---: | ---: |
| Frames with original / new layout | 1 / 2 | 1 / 7 |
| First new frame sent before speech ended | 2,791 ms | 3,199 ms |
| Visible annotation after speech ended | 1,537 ms | 3,844 ms |
| Exact new label and raw point inside moved button | Yes | Yes |
| Writes or clicks | 0 | 0 |

Windows independently resolved the name and placed the circle. A separate offline swap test rejected a confirmation for a control that had moved. Delivery to a socket alone cannot prove which frame the provider used.

**Static windows exposed a different failure.** Earlier attempts included [an incomplete label](https://github.com/Wimen/groundfly/actions/runs/49716536780), [an unexpected field](https://github.com/Wimen/groundfly/actions/runs/49718295267) and [an incorrect target](https://github.com/Wimen/groundfly/actions/runs/49719010876). In [one trace](https://github.com/Wimen/groundfly/actions/runs/49721434480) the only image before the proposal was sent during the quiet lead-in. The client now refreshes a static frame after speech begins while respecting the one-image-per-second limit. Two subsequent attempts produced exact names and raw points inside the button, with [1,601 ms](https://github.com/Wimen/groundfly/actions/runs/49721924849) and [1,444 ms](https://github.com/Wimen/groundfly/actions/runs/49722013001) to the visible annotation. Neither clicked.

## MOSS trial record

Twelve MOSS connections used **163.703 seconds** of measured socket time. No automatic retry was enabled. Each line is an attempt against the then-current client. Seven completed all assertions and five exposed a failure or timeout. The scenarios and client versions changed, so this count cannot predict production success or billed duration.

| Run | Scenario | Socket time | Outcome |
| --- | --- | ---: | --- |
| [49711449602](https://github.com/Wimen/groundfly/actions/runs/49711449602) | Typed guidance | 16.758 s | Timed out waiting for a usable tool proposal. |
| [49712631987](https://github.com/Wimen/groundfly/actions/runs/49712631987) | Typed guidance | 5.878 s | A reply completed without a structured plan. |
| [49714663342](https://github.com/Wimen/groundfly/actions/runs/49714663342) | Meeting | 16.777 s | The adapter waited for an optional tool summary. No successful completion. |
| [49715511638](https://github.com/Wimen/groundfly/actions/runs/49715511638) | Meeting | 14.356 s | Both changes verified after the adapter fix. |
| [49716536780](https://github.com/Wimen/groundfly/actions/runs/49716536780) | Static vision | 10.079 s | MOSS read and marked the correct button. The Qwen side failed. |
| [49716992080](https://github.com/Wimen/groundfly/actions/runs/49716992080) | Correction | 8.902 s | Old edit withdrawn, field blank, cancellation exchange failed. |
| [49718185015](https://github.com/Wimen/groundfly/actions/runs/49718185015) | Correction | 16.812 s | Cancellation acknowledged, timed out before replacement, no edit. |
| [49719005854](https://github.com/Wimen/groundfly/actions/runs/49719005854) | Correction | 15.654 s | Only the replacement title was written. |
| [49719704449](https://github.com/Wimen/groundfly/actions/runs/49719704449) | Meeting with review | 14.689 s | Two verified edits and four separate review calls. |
| [49720107382](https://github.com/Wimen/groundfly/actions/runs/49720107382) | Moving button | 11.126 s | Exact new name and point, no writes. |
| [49721024130](https://github.com/Wimen/groundfly/actions/runs/49721024130) | Meeting | 16.256 s | Two verified edits. A gap remained in the visual hint. |
| [49722297065](https://github.com/Wimen/groundfly/actions/runs/49722297065) | Meeting with review | 16.416 s | Both edits and all reviews passed. The hint stayed visible through lookup. |

### Interpretation and limits

MOSS handles live audio and video. Both providers use the same local target checks, overlays, cancellation and Windows dispatcher. A MOSS async tool can complete without a second summary. The adapter validates the speech turn, tool arguments, task revision and call ID. If a late result cannot be distinguished from a cancelled inference, the client refuses the proposal. An unstructured answer has no authority to act.

The current build uses negotiated VP8 with a ceiling of five frames per second. These runs did not compare fixed 1 and 4 fps modes, H.264, physical microphones or consumer-network latency. A fair performance study would freeze the client, alternate provider order, repeat each condition, count failures and uncertain writes, and reconcile costs against the provider consoles.

[Reproduction steps and scope](validation.md) · [Provider and execution details](architecture.md)
