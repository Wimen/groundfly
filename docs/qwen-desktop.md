# What happened on a live Windows desktop

[Watch the three voice clips](Groundfly-Qwen-Windows.mp4) · [Edge to Notepad](qwen-handoff.md) · [Twenty later trials](qwen-corrections.md) · [Windows validation](validation.md) · [Provider comparison](voice-trials.md) · [中文使用说明](../README.zh-CN.md)

Eight runs at [c6a2d27](https://github.com/Wimen/groundfly/commit/c6a2d277397c0a80ebf0ce7a1495b30d0e99dd0b) connected to Qwen3.8-Omni-Flash-Realtime on hosted Windows. The recordings show a blank system Notepad document and a separate meeting form. Each test sent synthetic Mandarin and images of its designated surface. Decision review was off. The timings below start at the end of the relevant utterance, excluding silence added to the last audio packet.

[![Qwen outlines a meeting title, enters the requested text and checks the agenda box](qwen-meeting.gif)](Groundfly-Qwen-Windows.mp4)

## Reading the video

| Start | Task | What to watch |
| --- | --- | --- |
| 0:00 | [Notepad](https://github.com/Wimen/groundfly/actions/runs/49778510968) | Listen for “请输入项目复盘”. No caption service was enabled. One preview appeared at 1.56 s. One keyboard dispatch led to a verified insertion at 2.87 s. |
| 0:06.88 | [Title and checkbox](https://github.com/Wimen/groundfly/actions/runs/49778971527) | With captions enabled the title outline appeared 2.15 s **before** speech ended. The first editable preview appeared at 1.64 s. The text was verified at 2.71 s and the checkbox at 4.30 s. |
| 0:17.95 | [Spoken correction](https://github.com/Wimen/groundfly/actions/runs/49780327036) | The old preview disappeared before it could type. The replacement appeared at 1.80 s after the second phrase. A test script approved the new preview. Only `测试会议` appeared, verified at 3.51 s. |

The first two tasks used the normal 430 ms preview and required no approval. The correction test used the comparison policy with an 850 ms minimum review time. Opening the meeting application's own Preview button is a separate scripted check after the voice task. Both meeting clips end before that check.

The clips preserve the original timing of the client area and Groundfly overlays. Annotations in the left column of the video are editorial. The original WAVs start at the offsets in the capture manifests. The recorder collected 183, 335 and 361 frames, reporting zero, zero and three dropped samples. The 60 fps export repeats captured frames to fill the time between samples. The four decoded utterances each have a correlation above 0.99 with their source at the recorded offset.

## The other five attempts

The film selects successful runs. The three failed attempts all stopped before a model-driven edit.

| Task | Result |
| --- | --- |
| [Correction, first attempt](https://github.com/Wimen/groundfly/actions/runs/49779773937) | The old preview was revoked. The next response contained no tool call. The field remained empty. |
| [Two corrections](https://github.com/Wimen/groundfly/actions/runs/49780322233) | The first correction also returned no tool call. The test required a new visible preview before the second correction, so it stopped with an empty field. |
| [Moving color cue](https://github.com/Wimen/groundfly/actions/runs/49779768536) | The blue target changed while the request was being spoken. The provider named the new control and returned a point inside it. A visible circle appeared at 1.98 s. No clicks were made. |
| [Gomoku, first attempt](https://github.com/Wimen/groundfly/actions/runs/49778977259) | The first proposal failed the arrow and center check. No model-driven click reached the page. That build could not tell us which part of the check failed. |
| [Gomoku, second attempt](https://github.com/Wimen/groundfly/actions/runs/49779778803) | A correct arrow appeared, followed by one black stone at H8 in a local two-player game on a public page in Edge. Groundfly verified the pixels and a separate browser observer verified the [move history](qwen-board.png). |

The local client withdrew the old action 49–102 ms after the first audible block in all three correction attempts. In the two unsuccessful attempts the provider began a response, then ended it in 35 and 23 ms without tool arguments. The earlier logs did not distinguish an empty result, a text response and a failed response. The local client had already sent an updated image in both attempts. These observations do not identify a cause.

Each of the two successful board requests opened its own connection and received only a verified crop of the empty game board. From the start of each test case, including connection and speech, it took 7.92 s to display the arrow and 7.57 s to verify the move. The [separate continuous-session test](../tests/Groundfly.Windows.Tests/BrowserConversation.cs) measures two requests on one socket. The second phrase names the center again. That check does not test resolving a pronoun or choosing a winning move.

## Limits

The sample is too small to estimate overall reliability. This is a Windows Server test with clean digital audio, a classic editor and a fixed browser game. A laptop microphone, Microsoft 365, a consumer Windows 11 desktop and multiple physical displays can all change the result. The provider does not report which frame informed a proposal. Partial tool arguments are visible in the service logs as events. No trial here isolates their effect on speed.
