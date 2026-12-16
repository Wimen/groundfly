# Four voice turns on Windows in preview 4

[Notepad recording](Groundfly-Notepad-Native.mp4) · [Edge to Notepad recording](Groundfly-Edge-Notepad-Native.mp4) · [Try the note](desktop-editing.md) · [Try the board](qwen-handoff.md#try-it-on-windows) · [Timing data](qwen-four-turn.csv) · [Windows validation](validation.md)

The [captioned note](Groundfly-Notepad.mp4) and [captioned handoff](Groundfly-Edge-Notepad.mp4) add the four Mandarin phrases beside the original screen. The [per-turn CSV](qwen-four-turn.csv) includes completed and partial sessions.

## What changed

Groundfly can keep writing in a plain-text editor it filled. It verifies the result before continuing. The Windows client sends Qwen the tool result on each turn. For a verified edit or app switch the client shows its own result without requesting a second model response. A guide can still get a model explanation.

Two independent tasks exercise one continuous Qwen 3.8 Omni connection each.

- **Notepad** receives a title, a second line, a correction and a suffix. Each turn checks the complete text through Windows UI Automation, the native control and the caret. The [four phrases and expected text](desktop-editing.md#try-one-document) are public to repository readers.
- **Edge to Notepad** starts on the [Play Gomoku Online](https://playgomokuonline.com/zh-hans/play/) two-player board. The first request only points. The second adds one black stone at H8. The third brings the existing Notepad window forward. The fourth writes `开局记录`. The observer checks the website history separately. This narrow test does not measure strategy or arbitrary web automation.

Both tasks use synthetic Mandarin speech, a real Windows Server desktop, an actual Qwen socket and fresh media from the test windows. The four-turn tests reject an unexpected action before input. No fallback supplies a missing model proposal. The [live test driver](../tests/Groundfly.Windows.Tests/VerifiedExchange.cs) checks the outgoing PCM and JPEG bytes. Only the approved test crops reach Qwen. The app's desktop sharing mode transmits the approved desktop, which can include other apps and notifications. A human speaking into a physical microphone can get different results.

[Preview 4 results](#what-a-user-can-expect) · [When each change appeared](#when-the-effect-first-appeared) · [Development failures](#what-failed-during-development) · [Usage](#development-attempts-and-usage) · [中文体验复查](review.zh-CN.md)

## Measurements

The table includes completed sessions. The [per-turn CSV](qwen-four-turn.csv) also includes partial traces. The failure list below records failed and interrupted tests that did not produce complete measurements.

Times in milliseconds start at the end of each unpadded voice clip. The two latency columns show **median / slowest** within a session. The preview time includes all four requests. It starts at the last sample of the clip and ends when the client exposes a preview, before the compositor necessarily draws that frame. Readback includes only the four note edits or three desktop changes. Waiting after a receipt is the **sum** for those changes, including the final one. It ends at the test's turn check, before preparing the next phrase. Reported tokens include all responses that provided usage. They do not establish a price.

| Run | Task | Arrow or preview | Verified readback | Wait after receipts | Responses with usage | Tokens |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| [Preview 3](https://github.com/Wimen/groundfly/actions/runs/49802043928) | Edge → Notepad · recorded | 1,625 / 1,989 | 2,000 / 2,660 | 2,166 | 8 | 15,941 |
| [Preview 3](https://github.com/Wimen/groundfly/actions/runs/49802692962) | Edge → Notepad · unrecorded | 1,934 / 2,344 | 2,673 / 3,046 | 2,126 | 8 | 16,058 |
| [9131ced](https://github.com/Wimen/groundfly/actions/runs/49829862860) | Note · unrecorded | 1,809 / 2,018 | 2,273 / 2,500 | 107 | 4 | 11,803 |
| [9131ced](https://github.com/Wimen/groundfly/actions/runs/49830433173) | Edge → Notepad · unrecorded | 1,426 / 1,786 | 1,839 / 2,455 | 44 | 5 | 9,846 |
| [5829f8a](https://github.com/Wimen/groundfly/actions/runs/49834777668) | Edge → Notepad · recorded | 1,766 / 2,076 | 2,330 / 2,912 | 105 | 5 | 9,887 |
| [5829f8a](https://github.com/Wimen/groundfly/actions/runs/49835957275) | Edge → Notepad · unrecorded | 1,448 / 1,756 | 1,754 / 2,391 | 32 | 5 | 9,899 |
| [5829f8a](https://github.com/Wimen/groundfly/actions/runs/49836307949) | Note · recorded | 1,960 / 2,581 | 2,536 / 3,193 | 116 | 4 | 11,824 |
| [4d200bc](https://github.com/Wimen/groundfly/actions/runs/49850002746) | Edge → Notepad · recorded | 1,708 / 2,030 | 2,172 / 2,875 | 147 | 5 | 10,407 |
| [4d200bc](https://github.com/Wimen/groundfly/actions/runs/49850008069) | Note · recorded | 1,668 / 1,832 | 2,233 / 2,399 | 215 | 4 | 12,195 |
| [4d200bc](https://github.com/Wimen/groundfly/actions/runs/49850321637) | Note · unrecorded | 1,559 / 1,749 | 2,016 / 2,217 | 96 | 4 | 12,195 |
| [4d200bc](https://github.com/Wimen/groundfly/actions/runs/49850327986) | Edge → Notepad · unrecorded | 1,597 / 2,059 | 2,056 / 2,736 | 35 | 5 | 10,434 |
| [b7d50fe](https://github.com/Wimen/groundfly/actions/runs/49854336764) | Note · recorded | 1,470 / 1,569 | 1,976 / 2,104 | 141 | 4 | 12,195 |
| [b7d50fe](https://github.com/Wimen/groundfly/actions/runs/49854343995) | Edge → Notepad · recorded | 1,596 / 1,838 | 2,145 / 2,685 | 78 | 5 | 10,411 |
| [6724da3](https://github.com/Wimen/groundfly/actions/runs/49859693391) | Edge → Notepad · recorded | 1,548 / 2,022 | 2,071 / 2,758 | 68 | 5 | 10,434 |
| [917efda](https://github.com/Wimen/groundfly/actions/runs/49862778257) | Edge → Notepad · recorded | 1,670 / 1,971 | 2,193 / 2,822 | 189 | 5 | 10,292 |
| [917efda](https://github.com/Wimen/groundfly/actions/runs/49862783523) | Note · recorded | 1,742 / 1,791 | 2,322 / 2,337 | 228 | 4 | 12,195 |
| [917efda](https://github.com/Wimen/groundfly/actions/runs/49862812635) | Edge → Notepad · unrecorded | 1,534 / 1,793 | 1,875 / 2,471 | 59 | 5 | 10,438 |
| [917efda](https://github.com/Wimen/groundfly/actions/runs/49862818165) | Note · unrecorded | 1,548 / 1,624 | 2,004 / 2,101 | 75 | 4 | 12,195 |
| [Preview 4](https://github.com/Wimen/groundfly/actions/runs/49874581720) | Edge → Notepad · recorded | 1,581 / 1,968 | 1,962 / 2,752 | 116 | 5 | 10,434 |
| [Preview 4](https://github.com/Wimen/groundfly/actions/runs/49874585668) | Note · recorded | 1,750 / 1,775 | 2,314 / 2,357 | 269 | 4 | 12,195 |
| [Preview 4](https://github.com/Wimen/groundfly/actions/runs/49875128943) | Note · unrecorded | 1,574 / 2,170 | 2,030 / 2,624 | 67 | 4 | 12,195 |
| [Preview 4](https://github.com/Wimen/groundfly/actions/runs/49875132326) | Edge → Notepad · unrecorded | 1,520 / 1,772 | 1,905 / 2,414 | 35 | 5 | 10,474 |

## What a user can expect

The [preview 4 build](https://github.com/Wimen/groundfly/commit/84e5d60e4c1a1b18a2edfd5f2247de7692090932) completed two recorded and two unrecorded sessions. The four repeats produced **16 indications or previews** and **14 verified changes**. The two requests to point at H8 intentionally left the board unchanged. There were no manual approvals after setup. Four clean sessions cannot establish how often another user will succeed.

| Last four sessions | Requests | Median arrow or preview | Changes | Median verified readback | Worst audio transport deviation |
| --- | ---: | ---: | ---: | ---: | ---: |
| With recording | 8 | 1,720 ms | 7 | 2,305 ms | 66 ms |
| Without recording | 8 | 1,570.5 ms | 7 | 1,965 ms | 34 ms |
| All four | 16 | 1,624 ms | 14 | 2,127.5 ms | 66 ms |

The first arrow or preview took between 1,250 and 2,170 ms. The longest verified change took 2,752 ms. The recorded sessions ran on different hosts from the unrecorded ones. The transport column measures the largest delay of any 40 ms block relative to its scheduled send. The maximum deviation for the final block of each phrase was 29 ms. Recording can compete with live audio and screen rendering. These figures come from synthetic input.

### Where the wait went

In the recorded handoff, the total wait following the three completed changes fell from **2,166 to 116 ms**. In the unrecorded handoff it fell from **2,126 to 35 ms**. The client no longer requests a follow-up response after each verified change. A read-only arrow may still get an explanation. The recorded handoff reported 10,434 tokens versus 15,941 in preview 3. The unrecorded handoff reported 10,474 versus 16,058. Frame counts and response lengths can affect usage. The reduction in reported tokens cannot predict the change in price.

This improvement happens **after** the verification step. On the two recorded handoffs the time to the first visible arrow went from 1,777 to 1,718 ms. A single pair of recordings does not establish a change in response time. The speed of the first effect remains the main limitation.

### Where the first response is delayed

The [per-request timestamps](qwen-endpoints.csv) let us split the wait into five intervals. These are local observations of the service events. The first two intervals include transport and scheduling. They cannot isolate model inference time. Each median is independent, so adding the column will not give the median for the whole task.

| Interval | Samples | Median | Maximum |
| --- | ---: | ---: | ---: |
| End of speech to input commit event | 16 | 854 ms | 938 ms |
| Commit event to full tool proposal | 16 | 631 ms | 1,445 ms |
| Full proposal to arrow or preview | 16 | 129.5 ms | 309 ms |
| Preview to dispatch, including time to interrupt | 14 | 470.5 ms | 610 ms |
| Dispatch to verified readback | 14 | 48.5 ms | 174 ms |

On the slowest [unrecorded append](https://github.com/Wimen/groundfly/actions/runs/49875128943), the commit event arrived 694 ms after speech ended. The proposal took a further 1,445 ms. The preview followed 31 ms later. The long wait in that request preceded local rendering.

## Comparing two builds with different silence intervals

These eight connections repeat the same four phrases for each task. The 800 ms runs use build `4d200bc`. The 680 ms runs use preview 4. Each setting has two note sessions and two browser sessions, with one capture on and one off in each task. They use separate hosted machines. The service reports the active silence duration in its session event. The [pairwise data](qwen-endpoints.csv) use the unpadded speech end for the first four timing columns below. The last column starts at the input commit. Times show the median and the maximum in milliseconds. Only changes to the desktop can yield a readback.

| Reported silence | Input commit | Full proposal | Arrow or preview | Verified change | Commit to preview |
| --- | ---: | ---: | ---: | ---: | ---: |
| 800 ms | 873 / 981 | 1,490 / 1,929 | 1,613.5 / 2,059 | 2,128.5 / 2,875 | 826 / 1,127 |
| 680 ms | 854 / 938 | 1,483 / 2,139 | 1,624 / 2,170 | 2,127.5 / 2,752 | 795.5 / 1,476 |

The median arrow or preview was 10.5 ms later with the 680 ms build. Its median verified readback was 1 ms earlier. Across matching requests the shorter setting produced an earlier preview in 9 of 16 cases and an earlier readback in 9 of 14. The hosts, audio scheduling and service response can all affect the result. We kept 680 ms because it handled the extra break in the test below. The lowest interval tried split that request.

## Could a speaker pause between the two edits?

The [pause check](../tests/Groundfly.Windows.Tests/PracticeTests.cs) inserts seven 40 ms blocks of digital silence 2,040 ms into the same recording used in the direct meeting test. This adds 280 ms to the existing gap. It does not set the total pause to 280 ms. The title and checkbox must be verified in order, with one speech start, one commit, one tool result and no human approval. A read-only cue can appear before speech ends. A write preview must wait. Only the live section of each log counts.

| Session and reported silence | Speech starts | Commits | Response starts | First preview | Both edits verified |
| --- | ---: | ---: | ---: | ---: | ---: |
| [Run 49854312117 · 800 ms](https://github.com/Wimen/groundfly/actions/runs/49854312117) | 1 | 1 | 1 | 1,627 ms | 3,077 ms |
| [Run 49854305392 · 520 ms](https://github.com/Wimen/groundfly/actions/runs/49854305392) | 2 | 2 | 1 | — | Failed |
| [Run 49854998802 · 520 ms](https://github.com/Wimen/groundfly/actions/runs/49854998802) | 2 | 2 | 1 | — | Failed |
| [Run 49859681063 · 680 ms](https://github.com/Wimen/groundfly/actions/runs/49859681063) | 1 | 1 | 1 | 1,535 ms | 3,039 ms |
| [Run 49860676920 · 680 ms](https://github.com/Wimen/groundfly/actions/runs/49860676920) | 1 | 1 | 1 | 1,558 ms | 3,126 ms |

On the [520 ms build](https://github.com/Wimen/groundfly/commit/b7d50fe70fc777ae2c0b73c7299587ea618c262b), both four-turn recordings passed. The [same meeting without the extra break](https://github.com/Wimen/groundfly/actions/runs/49855005637) finished in 2,833 ms. Adding the break failed twice. Each session received two commits and only one response start. Qwen proposed both steps. Groundfly could not establish which request owned the reply and issued neither edit. The original logs say “no action receipt.” The [measurement tool](../scripts/compare_trials.py) now recognizes the two commits even in those earlier logs.

When two responses are still expected, the client discards both distinct IDs. If the remaining reply never arrives it stops sharing after two seconds and shows a retry hint. If another utterance starts before the earlier one even commits, it cannot determine the owner and ends the share immediately. The [uncommitted start and orphan commit](../tests/Groundfly.Tests/LiveBoundaryTests.cs) are defensive replays. The live pause trials only showed two completed inputs with a single reply.

## When the effect first appeared

These are observations on the source frames, before video encoding. Time starts at the end of each unpadded speech clip on the Windows test clock. For comparison, the [frame data](qwen-visible.csv) also give the end of the audio track in the recording. The two clocks can differ slightly because a spoken fixture arrives in 40 ms blocks. Each first observation can trail an actual paint by up to a sampling gap or include a delayed client capture. It can also precede the independent readback.

| Recording | Visible changes in order (ms) | Largest sampling gap at those changes | Stop control |
| --- | ---: | ---: | --- |
| [Preview 3](https://github.com/Wimen/groundfly/actions/runs/49802043928) · Edge → Notepad | 1,777 / 2,570 / 1,985 / 2,053 | 211 ms | 10 moves, 8 px max, 539/594 frames |
| [5829f8a](https://github.com/Wimen/groundfly/actions/runs/49834777668) · Edge → Notepad | 1,825 / 2,768 / 2,063 / 2,387 | 222 ms | 0 moves, 0 px max, 405/445 frames |
| [5829f8a](https://github.com/Wimen/groundfly/actions/runs/49836307949) · Note | 2,816 / 2,335 / 3,224 / 2,380 | 174 ms | 8 moves, 88 px max, 546/574 frames |
| [4d200bc](https://github.com/Wimen/groundfly/actions/runs/49850002746) · Edge → Notepad | 1,871 / 2,833 / 2,016 / 2,237 | 238 ms | 0 moves, 0 px max, 420/467 frames |
| [4d200bc](https://github.com/Wimen/groundfly/actions/runs/49850008069) · Note | 2,468 / 2,099 / 2,345 / 2,169 | 81 ms | 0 moves, 0 px max, 496/523 frames |
| [b7d50fe](https://github.com/Wimen/groundfly/actions/runs/49854343995) · Edge → Notepad | 1,655 / 2,572 / 1,838 / 2,207 | 204 ms | 0 moves, 0 px max, 415/462 frames |
| [b7d50fe](https://github.com/Wimen/groundfly/actions/runs/49854336764) · Note | 2,121 / 1,978 / 2,019 / 2,011 | 119 ms | 0 moves, 0 px max, 480/507 frames |
| [6724da3](https://github.com/Wimen/groundfly/actions/runs/49859693391) · Edge → Notepad | 1,700 / 2,710 / 1,963 / 2,125 | 215 ms | 0 moves, 0 px max, 454/501 frames |
| [917efda](https://github.com/Wimen/groundfly/actions/runs/49862778257) · Edge → Notepad | 1,918 / 2,683 / 2,230 / 2,155 | 264 ms | 0 moves, 0 px max, 404/453 frames |
| [917efda](https://github.com/Wimen/groundfly/actions/runs/49862783523) · Note | 2,366 / 2,127 / 2,373 / 2,341 | 81 ms | 0 moves, 0 px max, 504/532 frames |
| [Preview 4](https://github.com/Wimen/groundfly/actions/runs/49874581720) · Edge → Notepad | 1,718 / 2,677 / 2,033 / 1,965 | 241 ms | 0 moves, 0 px max, 402/444 frames |
| [Preview 4](https://github.com/Wimen/groundfly/actions/runs/49874585668) · Note | 2,382 / 2,200 / 2,401 / 2,309 | 85 ms | 0 moves, 0 px max, 518/542 frames |

**Edge to Notepad** measures the first visible blue mark at the center, the stone, the Notepad window and the new text. **Note** measures ink in the heading, ink in the second line, changed characters and the suffix. Windows independently verifies the actual text and a browser observer reads the page history. The visual check only detects when those regions change.

For the stop control we counted its center in unscaled source images while the red icon was present. The denominator includes frames before or after sharing. Movement is the largest vertical displacement from the initial center. The bar can still move to avoid obstructing a different target.

## Corrections and visual guidance

Each row is one live Qwen connection on [6724da3](https://github.com/Wimen/groundfly/commit/6724da33bad209caee02754c51603da229af5e5e). This is the 680 ms build before the microphone worker adjustment. These fixtures use supplied audio and controlled windows. These comparisons use the same synthetic phrases and acceptance criteria as preview 3. They ran on different hosts. For a correction, the cancellation time starts at the first audible block of the new phrase. The edit time starts at the end of its last phrase. For the button task the final time is the read-only marker.

| Task | Outcome | First preview (ms) | Cancellation (ms) | Last effect (ms) | Approvals | Previous last effect (ms) |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| [Two meeting edits](https://github.com/Wimen/groundfly/actions/runs/49860683176) | Passed | 1,318 | — | 2,853 | 0 | [3,841](https://github.com/Wimen/groundfly/actions/runs/49802768909) |
| [One correction](https://github.com/Wimen/groundfly/actions/runs/49860688520) | Passed | 1,606 | 40 | 2,260 | 0 | [2,409](https://github.com/Wimen/groundfly/actions/runs/49802131537) |
| [Two corrections](https://github.com/Wimen/groundfly/actions/runs/49861167256) | Passed | 1,650 | 48 / 48 | 2,972 | 1 | [3,065](https://github.com/Wimen/groundfly/actions/runs/49802127026) |
| [Moving blue target](https://github.com/Wimen/groundfly/actions/runs/49861173904) | Passed | — | — | 1,522 | — | [1,637](https://github.com/Wimen/groundfly/actions/runs/49802773223) |

In the two-correction test the driver approves the final title once, as in the earlier run. A cancellation revokes permission for a pending step. It cannot undo a write already sent. The blue target changes while the fixture speaks. Only the distinct new control is correct, with no action dispatched.

A separate [move test](https://github.com/Wimen/groundfly/actions/runs/49861179092) kept the same button and moved it. The circle appeared on the new center 1,794 ms after speech ended. The [three-target test](https://github.com/Wimen/groundfly/actions/runs/49861293171) used typed instructions and a screen image. All three names matched and each center was within one logical pixel of its target. All three labels appeared. Neither test requested a write.

For context, the earlier [meeting](https://github.com/Wimen/groundfly/actions/runs/49850835047), [one correction](https://github.com/Wimen/groundfly/actions/runs/49851046463), [two corrections](https://github.com/Wimen/groundfly/actions/runs/49850840447) and [changed button](https://github.com/Wimen/groundfly/actions/runs/49851052014) checks on `4d200bc` took 3,165, 2,254, 2,872 and 1,739 ms respectively to reach the final effect. The settings and the Windows hosts differed. There is no uniform improvement across tasks.

## What is running in Windows

[Preview 4 source](https://github.com/Wimen/groundfly/commit/84e5d60e4c1a1b18a2edfd5f2247de7692090932) and its [candidate](https://github.com/Wimen/groundfly/commit/becb036acc716f7358786cd8dbc0c5f8d3237c3d) have identical trees. This release requests 680 ms of end silence for Qwen 3.8 continuous desktop use. That interval, the overlapping-turn guards and the retry message first shipped to the private main branch in [6724da3](https://github.com/Wimen/groundfly/commit/6724da33bad209caee02754c51603da229af5e5e). [Build 4d200bc](https://github.com/Wimen/groundfly/commit/4d200bcab5f5101fc15daee34e0fea61469292be) and the [private candidate](https://github.com/Wimen/groundfly/commit/ac72abe24ab5eb108073eb0961d81bdb637b535f) have the same Git tree. [Preview 3](https://github.com/Wimen/groundfly/commit/e7aac90dbf836c37090f5b21d2c31200e6dfae21) is the earlier control. [9131ced](https://github.com/Wimen/groundfly/commit/9131cedb14cebe3bcd3c455c59d60404aac78f18) added continuation and local receipts. [5829f8a](https://github.com/Wimen/groundfly/commit/5829f8ab78c3ba30f726045ac18e104633c2dc74) moved socket writes off WPF. [8df2052](https://github.com/Wimen/groundfly/commit/8df2052b40471bd2fa0ed25dae84929d4253499d) also moved desktop microphone reads and local speech detection off the dispatcher.

The [final candidate on Windows](https://github.com/Wimen/groundfly/actions/runs/49872311419/job/153685553834) passed 691 core checks, 14 Python tests and the Windows integration suites. The [main build](https://github.com/Wimen/groundfly/actions/runs/49874517322) supplies the downloadable archive. On the candidate, the 211-element accessibility scan completed in 746 ms. The wider grid yielded a useful prefix on its first read. At 1,551 ms the reader had visited 508 elements and retained 128 distinct names and 96 rectangles. It rejected both selection requests against the incomplete result. In the [main build](https://github.com/Wimen/groundfly/actions/runs/49874517322/job/153693388328) the smaller scan finished in 403 ms and the wider one reached the 768-element limit in 1,251 ms with the same label and rectangle counts. Absolute timings on different hosts are not a controlled comparison.

The final replay included 289 simulated draws and 289 samples of the stop control, with zero vertical displacement. Nine 40 ms audio blocks reached the local transport while WPF was busy for 360 ms. Seven arrived during three concurrent 260 ms worker waits. The largest sender deviation over four turns was 74 ms. The [separate Edge replay](https://github.com/Wimen/groundfly/actions/runs/49872311419/job/153685554316) verified ten real moves, followed by a two-turn and a four-turn session with simulated responses. The arrow and note retired together on the next utterance. The latter session peaked at 25 ms sender deviation. Two attempts to open a deliberately invalid WinMM device produced a device hint. None of these checks exercised a physical microphone.

The Windows process now requests at least six pool workers when starting a desktop microphone stream on a runtime with a lower minimum and sufficient capacity. It preserves the I/O and maximum limits and does not reserve CPU cores. In the earlier WaveInEvent implementation the recording callback could occupy a worker throughout the session. The current client uses the dedicated WinMM recording thread in NAudio 3.3.0. It still requests three buffers of 40 ms each. Blocking screen and accessibility calls can delay audio processing on small hosts. The controlled [worker stress test](../tests/Groundfly.Windows.Tests/NotepadDraft.cs) addresses this type of delay. It does not prevent a device callback or a network write from stalling.

Build 4d200bc clarifies the tool receipt and how to treat a new request. It sets the [Qwen desktop temperature](https://help.aliyun.com/zh/model-studio/client-events) to 0.1, gives examples of an app switch and a single-step new line, and asks for literal edits. The examples do not include the target app, written phrases or board position in these fixtures. The service still chooses whether to call a tool. These changes were tested together. The trials do not isolate any one prompt or sampling adjustment.

The [first Windows worker stress test](https://github.com/Wimen/groundfly/actions/runs/49861105099/job/153645832931) injected 284 simulated draw delays. During a separate 360 ms pause on the UI thread the offline transport accepted nine 40 ms audio blocks. During three overlapping 260 ms worker waits it accepted seven blocks. The host reported two logical CPUs and a minimum of six workers. Peak sender deviation across the four utterances was 64 ms. All 285 samples of the stop control stayed at its original screen position. The test used an ordinary WPF bar, a real Notepad process and an in-process socket substitute. This test used the earlier microphone backend. No deliberate UI pause was injected during a live call.

### A separate typed form request

In the [two-step form check](https://github.com/Wimen/groundfly/actions/runs/49874590261/job/153693669194), Qwen received one typed request and a verified image of a WinForms fixture. It returned `type` followed by `check`. Starting just before the model connection, the driver saw the plan at 3,204 ms, the fill preview at 3,958 ms and the checkbox preview at 4,700 ms. At 5,381 ms the independent edit checks and a fresh query for the checked state had finished. The driver confirmed each step. This timing includes connection and approval. It is separate from the four-turn speech tables.

### Foreground and interruption checks

The [same-window takeover test](../tests/Groundfly.Windows.Tests/ForegroundGuardTests.cs) changed the visible document with an End key while the delayed answer was pending. The window handle, caption label on the field and geometry stayed the same. The new document was left blank until a fresh request. With Esc and F8 held by another window, the tester clicked the fallback button to skip the old proposal and later aborted a separate request before server voice detection. A [core regression](../tests/Groundfly.Tests/MicrophoneInputTests.cs) also sends F8 while focus is being read, before the result can be published.

The [duplicate-window check](../tests/Groundfly.Windows.Tests/WindowCatalogTests.cs) made a second window with the same title eligible during an automatic switch preview. Groundfly saw the ambiguity before dispatch. Selecting a window and confirming it manually still activated the chosen window once. The tests also cover an F8 cancellation just before an unlabelled speech event and incomplete Mandarin corrections in [Qwen and MOSS event replays](../tests/Groundfly.Tests/SpokenTakeoverTests.cs). No extra transcription service is turned on automatically.

The [browser rehearsal on that candidate](https://github.com/Wimen/groundfly/actions/runs/49861105099/job/153645832297) independently checked ten local moves and a two-turn and four-turn voice replay. The latter two used simulated model events. The last replay also verified that the arrow and its explanation left together on local speech onset, before the delayed second server event. The peak sender deviation for that replay was 33 ms. The first table identifies the separate sessions that used the cloud service.

## Development attempts and usage

[One row per requested trial](qwen-trials.csv) identifies the commit and workflow run, including failures. Each run ID maps to `https://github.com/Wimen/groundfly/actions/runs/<run>`. The [turn data](qwen-four-turn.csv) cover the four-request sessions, with two additional preview 3 controls. The earlier builds used different prompts, voice detection and scheduling.

| Preview 4 development task | Live passes | Live failures | Stopped before a model call |
| --- | ---: | ---: | ---: |
| Four edits in Notepad | 9 | 6 | 1 |
| Edge to Notepad | 11 | 2 | 0 |
| Pause within a two-step request | 3 | 2 | 1 |
| Typed request to fill a form | 1 | 1 | 0 |
| Other meeting, correction and guidance tasks | 11 | 0 | 0 |
| **Total** | **35** | **11** | **2** |

The 48 requested jobs span 8 builds and include deliberate stress tests. Dividing those outcomes would not estimate the reliability of the final executable. Of the 48 jobs, 46 reached Qwen and reported usage for 136 responses, including replies before failed assertions. The available records total 315,052 input and 6,089 output tokens. The four final voice sessions used 45,298 of the 321,141 reported tokens. These are provider response counters. They exclude separate transcription charges and cancelled replies with no counters. No live MOSS traffic was added for this review.

## What failed during development

- [First recorded note](https://github.com/Wimen/groundfly/actions/runs/49829024288) reached one verified edit. During the second phrase, capture was within 22 ms of the intended clock but a block reached the sender 376 ms late. The last block was 220 ms late. The test stopped before dispatching the second edit. Both limits remained unchanged at 240 ms for any block and 120 ms for the last one.
- [Native editor check](https://github.com/Wimen/groundfly/actions/runs/49829004444) saw text in a Rich Edit control while the write result was uncertain. The original log cannot prove the precise cause. The regression test now forces a late reply on two separate invocations. One applies the suffix, one discards it. Each receives a single write request. The caller accepts only the verified update. A retry could duplicate the suffix.
- [Another recorded note](https://github.com/Wimen/groundfly/actions/runs/49834703665) passed two turns. On turn three the returned tool arguments did not decode into a permitted plan. The largest transport deviation for that turn was 50 ms. The trace omits raw arguments and cannot identify the exact invalid field. The prompt now distinguishes ordinary control coordinates from text edits, and the observer reports a fixed failure category. The accepted action schema and exact document assertions stayed the same.
- [Cold offline rehearsal](https://github.com/Wimen/groundfly/actions/runs/49835951011) stopped before using the API key. A block reached the sender 310 ms late even with only 16 ms maximum capture deviation and 17 ms final deviation. Moving only the socket writer off WPF still left microphone dequeueing and local onset detection on the dispatcher.
- [Earlier candidate](https://github.com/Wimen/groundfly/actions/runs/49839682186) finished its browser checks but its Windows suite was superseded by a new candidate during the second phrase. It does not count as a full Windows pass.

- After microphone reads moved off WPF, the [next recorded note](https://github.com/Wimen/groundfly/actions/runs/49844376497) stopped during phrase three. Capture deviation reached 95 ms. The sender peaked at 284 ms and finished 221 ms late. The [unrecorded attempt](https://github.com/Wimen/groundfly/actions/runs/49844657201) failed the number of steps on phrase two. A valid new line with text takes exactly one step. The trace does not tell us which steps the model proposed.
- Both the [recorded handoff](https://github.com/Wimen/groundfly/actions/runs/49844381953) and [unrecorded handoff](https://github.com/Wimen/groundfly/actions/runs/49844663117) on that revision ended at the third request. Qwen produced a text message after the user asked to switch. No switch command reached Windows. The tests rejected both sessions. The client now identifies a text-only answer, so it cannot be mistaken for a locally verified change.

- A [keyless Edge replay](https://github.com/Wimen/groundfly/actions/runs/49857652947/job/153633622114) stalled on its first phrase. The largest sender deviation was 369 ms. Its last block was 224 ms late. The largest capture deviation was 216 ms. An [independent recording](https://github.com/Wimen/groundfly/actions/runs/49858866397/job/153637905023) on the same revision peaked at 44 ms and a [full rerun](https://github.com/Wimen/groundfly/actions/runs/49857652947/job/153640473749) also passed. Neither used a model.
- The [first note at 680 ms](https://github.com/Wimen/groundfly/actions/runs/49859699821) completed one request. During phrase two the worst packet reached the sender 907 ms late. Its measured time from read to dequeue was 826 ms. The last packet was 880 ms late. The separate [pause trial](https://github.com/Wimen/groundfly/actions/runs/49859687395) hit the one-second age limit in the independent microphone unit check. That job never accessed a provider.

- The [second recorded note at 680 ms](https://github.com/Wimen/groundfly/actions/runs/49861613504) completed three edits. The last phrase drifted 152 ms at capture and its last block reached the sender 567 ms late. That packet spent 339 ms from read to dequeue. Both notes ran on the build before the Windows worker adjustment. Their timing failures cannot be used to infer model speed.

- On [917efda, first Windows attempt](https://github.com/Wimen/groundfly/actions/runs/49862762076/job/153651725760), the two-step WinForms test reached its five-second control lookup limit before any preview or write. The time from the test process reporting a visible window to the launcher reporting a floating bar was already 17.64 s. The [same-tree candidate](https://github.com/Wimen/groundfly/actions/runs/49861105099/job/153645832931) took 0.77 s for that interval. That difference does not identify which part of the system stalled.
- The [second attempt](https://github.com/Wimen/groundfly/actions/runs/49862762076/job/153660299594) verified both edits at 1,667 ms, then failed the offline Notepad replay under worker contention. Capture deviation reached 304 ms. The worst sender deviation was 322 ms on packet 11 of phrase three. That packet was 12 ms late at capture, spent 176 ms between read and dequeue and 133 ms in pacing. The last packet was only 8 ms late. These are separate measurements. Raising the worker minimum cannot eliminate host stalls.
- The offline part of the [dedicated form test](https://github.com/Wimen/groundfly/actions/runs/49865470629) verified the two controls at 1,380 ms. In the live section, the model proposed `type` and `check`. The old test required `click` for a checkbox even though the product asks for `check`. The log retained string lengths, so it cannot establish the exact target or value. The live check rejected the plan before dispatch. The [new assertion](../tests/Groundfly.Tests/PlanTests.cs) requires the exact input name and text. Both forms of the second action must refer to the same checkbox. The [Windows observer](../tests/Groundfly.Windows.Tests/DesktopTests.cs) checks for an empty field, an unchecked box, exactly two matching previews and a persistent checked state after the second external readback.
- A [Windows control scan](https://github.com/Wimen/groundfly/actions/runs/49869770411/job/153676546083) completed the 211-element window in 991 ms. When another 900 text elements appeared, two successive reads hit the 1,550 ms label deadline during enumeration. They returned no labels at 1,580 and 1,626 ms and could not resolve a numbered target. The [reader](../src/Groundfly.Windows/ControlReader.cs) now starts with the first sibling instead of counting the full unfiltered layer. The [revised test](../tests/Groundfly.Windows.Tests/ControlSnapshotTests.cs) requires names and geometry on the first read of the wide grid. It also checks that *both* a numbered request and an exact name fail on an incomplete table. The deadline and node limit have not changed.

The microphone and network fixes address different sources of contention. Desktop frames now yield to a queue of two or more microphone packets. An already started write must finish. The recording harness moved PNG compression and file output onto a dedicated thread, and moved synchronous logging away from the last capture callback. The new observer measures the handoff at peak deviation, including queue time, pacing, preparation, waiting for the socket and checking permission. Earlier logs do not establish a single cause. All original timing limits remain in force.

## How to interpret a recording

The recording samples the verified test windows and composites the actual WPF elements because the product excludes its own overlays from capture. The audio is the fixture PCM aligned to the recording clock. No model audio track was added. The native MP4 holds each observed image until the next capture. Both exports include chapter marks. The 1080p export adds the synthetic spoken phrases on the left. Its Notepad view trims the 8 px window-capture margin on the sides and bottom. The native clip preserves the entire captured rectangle. These captions do not come from live transcription. The source frame rate varies. A preview timestamp can precede visible pixels, and a Windows readback can precede the next paint.

Timings are sensitive to network location, sampling and the Windows host. They cover the requested turns after connection. They do not include setup, sound-card start, natural pauses between requests, a human approval, cold model selection or time spent choosing a target. No physical microphone trial, long desktop session, arbitrary app test or new MOSS comparison is included here. The [earlier provider comparison](voice-trials.md) and [MOSS limits](realtime-comparison.md) remain separate.

### Recalculate the timings

From the repository root, run this snippet in Python 3. It uses the checked-in CSVs and does not connect to a service. Each of the two recordings and their unrecorded repeats has four verified turns. The pointing requests have no readback time.

```python
import csv
from statistics import median

with open("docs/qwen-four-turn.csv", encoding="utf-8", newline="") as f:
    rows = [r for r in csv.DictReader(f)
            if r["release_stage"] == "final" and r["status"] == "verified"]
assert len(rows) == 16
for key in ("preview_ms", "readback_ms", "transport_slip_ms"):
    samples = [int(r[key]) for r in rows if r[key]]
    print(key, len(samples), median(samples), max(samples))

for mode in ("1", "0"):
    changes = [r for r in rows if r["recorded"] == mode
               and r["scenario"] == "handoff" and r["readback_ms"]]
    assert len(changes) == 3
    print("recorded", mode, "wait after changes in ms",
          sum(int(r["after_receipt_ms"]) for r in changes))
```
