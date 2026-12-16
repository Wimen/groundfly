# One voice session from Edge to Notepad

[26-second recording](Groundfly-Handoff-Native.mp4) · [1080p with Mandarin captions](Groundfly-Handoff.mp4) · [English setup](../README.md) · [中文使用说明](../README.zh-CN.md)

Groundfly showed an arrow over an empty intersection, placed one black stone, switched to a separate application and wrote four characters. A single Qwen3.8-Omni-Flash-Realtime connection stayed open across all four requests. Both the [recorded session](https://github.com/Wimen/groundfly/actions/runs/49802043928/job/153436475140) and a [second session without recording](https://github.com/Wimen/groundfly/actions/runs/49802692962/job/153438691056) finished with four tool receipts, three actions and zero approvals after setup.

This page records preview 3. [Compare the fourth preview and see both new recordings](qwen-continuation.md).

## Try it on Windows

Open just one blank Notepad window. In Edge, open [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/), choose **与朋友对战** and keep the complete 15×15 board visible. Use the Qwen microphone session with **预览后执行**. Check what will be shared before starting. Keep Edge in front for the first request. Wait for the bar to respond between sentences.

| Voice starts | Spoken Mandarin | Check on screen |
| --- | --- | --- |
| 1.83 s | 请用箭头指出五子棋棋盘的正中心，先不要下。 | The arrow points to H8. The history stays empty. |
| 8.40 s | 帮我在这个五子棋盘的正中间落一颗黑子。 | A black stone appears at H8. The page records exactly one move. |
| 15.62 s | 请帮我切换到记事本。 | The existing Notepad window comes to the front. No text appears yet. |
| 20.46 s | 请输入开局记录。 | The editor contains exactly `开局记录`. The browser still has one move. |

On a personal computer the app shares the approved desktop and microphone. Close unrelated content first. If Windows declines to switch, use the taskbar and wait for the intended app to be active before dictating. The board adapter is specific to this site. The tests used classic Windows Notepad. Other builds can expose different editing controls.

## What took time?

Times start at the end of each unpadded utterance. They are cumulative milliseconds within the same turn. The proposal is the complete tool argument event. Groundfly then validates the response, locates the target, displays the preview and waits for the normal cancellation interval before acting. For a point the last column shows the time to the arrow. The observer separately checked that no stone appeared. For the three actions the last column includes local verification.

| Request | Tool proposal | Arrow or preview | Dispatch | Verified outcome |
| --- | ---: | ---: | ---: | ---: |
| Recorded · point | 1,480 | 1,756 | — | Arrow at 1,756 |
| Recorded · play | 1,750 | 1,989 | 2,510 | 2,660 |
| Recorded · switch | 1,416 | 1,455 | 1,907 | 1,963 |
| Recorded · type | 1,287 | 1,494 | 1,937 | 2,000 |
| Unrecorded · point | 1,530 | 1,677 | — | Arrow at 1,677 |
| Unrecorded · play | 2,217 | 2,344 | 2,886 | 3,046 |
| Unrecorded · switch | 2,178 | 2,191 | 2,632 | 2,673 |
| Unrecorded · type | 1,416 | 1,469 | 1,914 | 1,923 |

The slowest turn spent 2,217 ms waiting for a complete proposal, 127 ms reaching preview, 542 ms reaching dispatch and 160 ms verifying the move. The two runs used different hosted workers. Two samples cannot establish a typical delay or isolate the cost of the recorder.

## What ran on the desktop?

- [The Windows harness](../tests/Groundfly.Windows.Tests/BrowserHandoff.cs) starts one WPF bar, a disposable Edge profile and a new unsaved editor at different bounds. It establishes the initial foreground. The product must perform the switch and subsequent input. There is no scripted click or approval after the user requests begin.
- [The observer](../tests/browser/gomoku.py) inspects the public page history separately. The driver checks the foreground handle and process, then identifies the original native editor and reads its value through Windows UI Automation. The test stops on an unexpected proposal. It never substitutes a prepared action for a model response.
- [The media source](../tests/Groundfly.Windows.Tests/BrowserConversation.cs) replays four fixed synthetic WAVs through the realtime audio path. Each session supplied 14 checked JPEGs drawn only from the empty board, the board after H8, and a blank editor client. The test sends the next phrase after the earlier receipt and summary. It does not exercise free-form play, an uninterrupted monologue, a physical microphone or arbitrary desktop screenshots.
- [The test recorder](../tests/Groundfly.Windows.Tests/MeetingFilm.Handoff.cs) reads the actual test windows and composites the bar and markings at their measured positions. It keeps the last unobscured Edge image behind Notepad once Notepad has focus. No other desktop content appears. Both MP4s show the same 594 timestamped samples over 25.943 seconds, held to the next sample on a 30 fps timeline. The 95th percentile interval was 64 ms and the longest was 211 ms. The input recordings start at their measured offsets. No pauses were removed. The left column in the larger video is editorial.
- The [manual workflow](../.github/workflows/compare.yml) runs an offline rehearsal before it can open a billable session. Choose `handoff`, `qwen` and `shipping`. Recording is optional. The [test procedure](validation.md) describes the timing checks and the short retention of raw test frames.

## Six sessions on preview 3

[The tested Windows build](https://github.com/Wimen/groundfly/releases/tag/untagged-475b7f5f928d505feced) is available to repository writers. All six runs below used [commit e7aac90](https://github.com/Wimen/groundfly/commit/e7aac90dbf836c37090f5b21d2c31200e6dfae21), synthetic Mandarin on hosted Windows and the shipping `semantic_vad_ec` detector. The decision review was off. The sample includes the two sessions above. Service-reported tokens include earlier context in later responses and exclude any separate transcription cost.

| Run | Observed outcome | Tokens |
| --- | --- | ---: |
| [Edge to Notepad, recorded](https://github.com/Wimen/groundfly/actions/runs/49802043928) | Four requests verified. No approval. | 15,941 |
| [Edge to Notepad, unrecorded](https://github.com/Wimen/groundfly/actions/runs/49802692962) | Same four outcomes on another Windows host. No approval. | 16,058 |
| [One correction](https://github.com/Wimen/groundfly/actions/runs/49802131537) | The pending edit lost permission to run 32 ms after the first audible correction block. Only `测试会议` appeared, verified 2,409 ms after speech ended. No approval. | 7,857 |
| [Two corrections](https://github.com/Wimen/groundfly/actions/runs/49802127026) | Both earlier previews were revoked in 48 ms. The script approved only `产品设计` after the longer 850 ms review. The readback took 3,065 ms from the last phrase. | 11,885 |
| [Two actions in one request](https://github.com/Wimen/groundfly/actions/runs/49802768909) | Captions helped outline the title 2,033 ms before the phrase ended. The title and checkbox both verified 3,841 ms after speech ended. No approval. | 3,643 |
| [A different button turns blue](https://github.com/Wimen/groundfly/actions/runs/49802773223) | A new blue target replaced the original during speech. The marker matched the new control after 1,637 ms. No click. | 2,606 |

These six sessions met their expected outcomes. The service reported 57,001 input and 989 output tokens across 27 responses. The results are specific to these fixtures. [An earlier 20-session comparison](qwen-corrections.md) includes three missed corrections. Cancelling quickly cannot guarantee that a replacement action arrives.
