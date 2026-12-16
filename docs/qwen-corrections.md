# When the user changes their mind

[English](../README.md) · [简体中文](../README.zh-CN.md) · [Earlier recordings](qwen-desktop.md) · [Test procedure](validation.md)

A quick stop and a successful correction are two separate outcomes. In three attempts the local client cancelled the old action and the model replied with text. No replacement operation arrived. The field stayed empty in every case.

**Preview 3 uses `semantic_vad_ec` for continuous Qwen 3.8 desktop sessions.** It completed every correction in this small sample and avoided the slowest response seen with `server_vad`. [Bailian documents](https://help.aliyun.com/zh/model-studio/client-events) more sensitive speech and interruption detection for this setting. The [client](../src/Groundfly.Core/DesktopPlanner.cs) checks the actual connected model. Qwen 3.5, single requests, the chart example and MOSS keep their prior behavior.

The [six follow-up sessions on preview 3](qwen-handoff.md) exercised this default, including an automatic correction and two corrections with one final approval. They are separate from the study below.

The fourth preview keeps semantic VAD EC and requests 680 ms of silence. See [the timing comparison, an inserted pause and follow-up corrections](qwen-continuation.md).

## How we compared the options

Twenty hosted Windows sessions at [preview 2, commit 79da1ed](https://github.com/Wimen/groundfly/commit/79da1ed20442eff1fa4a8f84cdb89edbb33ed5f8) used Qwen3.8-Omni-Flash-Realtime, synthetic Mandarin and isolated app images. Seventeen met all the task checks. The first seventeen runs appear in the [private release notes](https://github.com/Wimen/groundfly/releases/tag/untagged-29d2c570027bc817673d). The last three repeated the title-and-checkbox task with two detector settings. The earlier default was `semantic_vad`.

The timers below start at the end of each unpadded audio clip, except for revocation measured from the first audible block of a correction. Each detector ran on different hosted workers. There was no separate decision review. The [comparison script](../scripts/compare_trials.py) separates the settings and counts a text-only reply as a missed operation on these edit requests. An explanation can be a valid response to other questions.

## Does speech detection affect a correction?

In the next nine tests the second utterance interrupted a pending preview. The test approved only a validated replacement after at least 850 ms of review. All used the same two recordings and model on separate Windows runners. Each link covers one connection.

| Qwen speech detector | Verified | Individual runs | Time to verified edit in successful runs |
| --- | --- | --- | --- |
| `semantic_vad` | 1/3 | [text only](https://github.com/Wimen/groundfly/actions/runs/49789681450) · [verified](https://github.com/Wimen/groundfly/actions/runs/49790529641) · [text only](https://github.com/Wimen/groundfly/actions/runs/49790969038) | 3047 ms |
| `semantic_vad_ec` | 3/3 | [verified](https://github.com/Wimen/groundfly/actions/runs/49789993822) · [verified](https://github.com/Wimen/groundfly/actions/runs/49790520507) · [verified](https://github.com/Wimen/groundfly/actions/runs/49790973674) | 2925 ms, 2882 ms, 2855 ms |
| `server_vad` | 3/3 | [verified](https://github.com/Wimen/groundfly/actions/runs/49789998527) · [verified](https://github.com/Wimen/groundfly/actions/runs/49790525273) · [verified](https://github.com/Wimen/groundfly/actions/runs/49790964804) | 3116 ms, 3006 ms, 5551 ms |

The first action lost permission to dispatch 31–50 ms after the first audible block of the replacement. The failed requests left the field empty. In the slowest case the preview took 4,433 ms, including 64 ms after the tool arrived. Three attempts per detector cannot establish a reliable lead.

## Two consecutive corrections

The test waited for a new preview before playing each correction. Only the final title could be approved.

| Detector | Old dispatch withdrawn from audible speech onset | Result |
| --- | --- | --- |
| [semantic_vad](https://github.com/Wimen/groundfly/actions/runs/49789685375) | 32 / 32 ms | The last response contained text without a tool call. The field stayed empty. |
| [semantic_vad_ec](https://github.com/Wimen/groundfly/actions/runs/49791059616) | 32 / 33 ms | Only the final title appeared after one scripted approval. Readback took 2963 ms after the last utterance. |
| [server_vad](https://github.com/Wimen/groundfly/actions/runs/49791063877) | 32 / 32 ms | Only the final title appeared after one scripted approval. Readback took 2928 ms after the last utterance. |

## Does ordinary dictation get slower?

The user says “会议主题输入项目复盘，然后勾选显示议程”. Captions are enabled. Groundfly outlines the title before the end of speech, then fills the empty field and checks the box. Both edits use the normal 430 ms preview. All four sessions verified both values with zero approvals.

| Setting and run | Outline before speech ended | First preview | Both edits verified |
| --- | ---: | ---: | ---: |
| [Semantic, first](https://github.com/Wimen/groundfly/actions/runs/49789272066) | 2,165 ms | 1,879 ms | 3,367 ms |
| [Semantic, second](https://github.com/Wimen/groundfly/actions/runs/49791690277) | 2,118 ms | 1,415 ms | 2,833 ms |
| [Semantic EC, first](https://github.com/Wimen/groundfly/actions/runs/49791684796) | 1,881 ms | 1,559 ms | 2,960 ms |
| [Semantic EC, second](https://github.com/Wimen/groundfly/actions/runs/49791696278) | 2,239 ms | 1,889 ms | 3,466 ms |

This sample cannot establish a speed improvement on an uninterrupted task. We chose the new setting for recovery after a correction.

## Four other tests on the earlier default

| Task | What the check observed |
| --- | --- |
| [Notepad](https://github.com/Wimen/groundfly/actions/runs/49789267488) | A blank Windows document showed a preview at 1.57 s and the verified text at 2.13 s. No captions or approvals. |
| [Moving blue target](https://github.com/Wimen/groundfly/actions/runs/49789689516) | A different control became blue during speech. The guide marked the new target at 1.68 s and made no clicks. |
| [Two requests on one Edge board](https://github.com/Wimen/groundfly/actions/runs/49789246702) | On one connection, an arrow appeared at H8 after 1.71 s. The page still showed zero moves. After the second request the preview appeared at 2.22 s and the black stone was verified at 2.97 s. One native click, zero approvals. Both phrases named the center. The [board capture](https://github.com/Wimen/groundfly/blob/79da1ed20442eff1fa4a8f84cdb89edbb33ed5f8/docs/qwen-board.png) matches the new run byte for byte. |
| [One correction with automatic preview](https://github.com/Wimen/groundfly/actions/runs/49790002910) | The old dispatch was withdrawn 48 ms after audible input began. Only the new title appeared, with a preview at 1.64 s and readback at 2.33 s. No manual approval. |

## Limits

The 20 sessions logged 55 responses with 128,152 input and 2,240 output tokens. These totals exclude any separate caption service and do not determine the billed amount. No physical microphone, speech in background noise or acoustic echo was tested. The browser test used a fixed pair of phrases and a verified crop of the empty board. It does not test resolving “put it there” or choosing a winning move.
