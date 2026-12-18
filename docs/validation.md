# Groundfly validation

[Offline checks](#offline-checks) · [Windows walkthrough](#manual-acceptance-on-a-windows-pc) · [Live Qwen checks](#optional-live-checks) · [Office checks](office-validation.md)

## Released Windows build

Groundfly [0.1.0](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) uses Qwen 3.8 Omni over WebRTC and requires WebView2. Match the installer ZIP to SHA-256 `f6329d12d6b4dc024d18f191e0b2ad8fc2c34ecbeae4588b1d80f9beacd70912`. The checks below include earlier integration tests. The browser and canvas recordings further down use development builds.

| Check | Evidence and limits |
| --- | --- |
| Build | [Release validation](https://github.com/Wimen/groundfly/actions/runs/50259493174) ran 1,756 Core checks and Windows tests. [Fresh setup](https://github.com/Wimen/groundfly/actions/runs/50261290393) and an [in-place update](https://github.com/Wimen/groundfly/actions/runs/50261455225) ran under standard accounts. |
| Release media and actions | [Test connection](https://github.com/Wimen/groundfly/actions/runs/50259564417) checked a live response. [Edge, Notepad and Edge again](https://github.com/Wimen/groundfly/actions/runs/50260258382) ran on a single connection. A new code appeared after speech in two trials. The verified edits took [2.95 s with accessibility](https://github.com/Wimen/groundfly/actions/runs/50259612098) and [6.45 s with an extra read-only image request](https://github.com/Wimen/groundfly/actions/runs/50259798680). |
| Local WebRTC | 21 Chromium tests passed against a scripted peer. One connection carried a wait, edit, verification and another spoken request. The receiver decoded the changed title and heard audio after the task. [Accessibility checks](../tests/browser/accessibility.py) also ran against Chromium. |
| Native Windows | [Windows validation](https://github.com/Wimen/groundfly/actions/runs/50225665085) covered both SDP directions, cancellation, shared pixels, rejected payloads and temporary profile cleanup. |
| Live Qwen, two spoken turns | [Windows trial](https://github.com/Wimen/groundfly/actions/runs/50223006823) used synthetic speech and a disposable WPF window. On the same connection, the first request wrote one title and verified it via UI Automation. After a random target appeared, the second request circled it without another edit. |
| Live Qwen, explicit handback | [Continuous task](https://github.com/Wimen/groundfly/actions/runs/50225348944) made one verified edit, paused video capture while microphone packets continued, then finished on a new observation after a spoken resume. Three proposals, one write and four matched tool results on one peer. |
| A new request after task completion | [Three spoken turns](https://github.com/Wimen/groundfly/actions/runs/50227130479) checked one microphone start, one write and one acknowledgement of the desktop tool reset. The next request circled a new target on the same connection. [A second run](https://github.com/Wimen/groundfly/actions/runs/50227651345) verified the same sequence in another Windows session. The isolated host kept the test window as its capture source. |
| Spoken browser launch | [Qwen and Edge](https://github.com/Wimen/groundfly/actions/runs/50228821602) used synthetic speech and a neutral picture. The preview appeared 1.86 s after the last audio block. Windows confirmed a new foreground Edge window at 4.02 s. The same connection carried one receipt and more microphone packets. |
| Spoken text size change | [Qwen and Windows Settings](https://github.com/Wimen/groundfly/actions/runs/50228825424) used synthetic speech and a neutral picture. The voice session closed before Settings opened. Preview left the saved size unchanged. One simulated approval changed 100% to 110%. Both the slider and saved setting were checked, then the original size was restored. |
| Spoken Notepad edit | [One Qwen request](https://github.com/Wimen/groundfly/actions/runs/50230220553) used synthetic speech and a fixed view of the blank editor. Preview appeared after 1.79 s. The exact title and caret were verified after 2.76 s. [Ten offline handoffs](https://github.com/Wimen/groundfly/actions/runs/50229394547) also checked user edits and stale previews. |
| Offline Windows interaction | [Edge and Notepad](https://github.com/Wimen/groundfly/actions/runs/50223571548) used replayed input. [System text size](https://github.com/Wimen/groundfly/actions/runs/50227200215) changed from 100% to 110%, then 120%, 110% and 100% with physical approvals. [LibreOffice](https://github.com/Wimen/groundfly/actions/runs/50223981438) verified the saved Writer and Calc files. These checks exercise Windows independently of live model calls. |
| Clock change and intervention | In [a delayed, offline desktop replay](https://github.com/Wimen/groundfly/actions/runs/50231921304), the system taskbar changed during a spoken edit. One preview, one write, no confirmation. In the [counterexample](https://github.com/Wimen/groundfly/actions/runs/50232340581), a small change in the work area required review. F8 left the original document empty and returned a stopped receipt. Expired commands are discarded. |
| Video alone, baseline | [A second utterance](https://github.com/Wimen/groundfly/actions/runs/50221595562) elicited the new random code. [Refreshing tools](https://github.com/Wimen/groundfly/actions/runs/50221870244) and [changing VAD](https://github.com/Wimen/groundfly/actions/runs/50222289628) without speech both produced the old code. Those two checks **failed**. Encoder progress cannot establish which pixels a provider used. |
| Test connection | [Windows settings and a live Qwen reply](https://github.com/Wimen/groundfly/actions/runs/50241445232) verified a fresh challenge using embedded speech. The test does not open the microphone or share the desktop. |
| Silent continuation, visible button | [Windows UI Automation](https://github.com/Wimen/groundfly/actions/runs/50245562624) identified a changed visible button. The original session proposed the new six-digit number in 1.87 s and the edit was verified in 2.88 s. |
| Silent continuation, drawn text | [A read-only image request](https://github.com/Wimen/groundfly/actions/runs/50244091536) supplied the new number from a shared frame. The original session proposed it in 4.13 s and the edit was verified in 5.19 s. Both timings start when the number appeared. Each trial used one utterance and verified exactly one write. These are single runs. |
| Still manual | A physical microphone and speakers, room echo, multiple physical displays with different scaling and Microsoft Word or Excel require separate trials. |

The native two-turn trial measured **1.69 s to preview**, **2.89 s to verified text** and **1.53 s to the second marker** from the last audio block of each request. These are individual observations after connection. This test uses the application’s media, planner, preview, input and readback components. It supplies synthetic audio and the window of a dedicated child process, so it does not exercise a headset or record a whole desktop.

## Live voice and app identity

[Windows validation for c7dc494](https://github.com/Wimen/groundfly/actions/runs/50347298318) passed 1,966 Core checks, the desktop tests and a standard-user installation. The installed app opened its voice strip, exposed settings and exited without restarting. The test also checked in-place installation, shortcut cleanup and uninstallation while retaining user data. This unsigned development build shares the release version number. Its installer ZIP has SHA-256 `eff594a88da18f96d46738e3f67cbb4586f1528d77573172664fd76da95cc676`. The enclosed `Groundfly-Setup.exe` has SHA-256 `fdbc5d63b715ed3e19a1be28be0a5d3a9fd17c769c8f23ffa4a487f9fa90b241`.

These checks use a development build on isolated Windows runners. Each trial injects three synthetic utterances into the microphone path on one WebRTC connection. Time starts at the last spoken audio block and ends at the local foreground receipt. The test verifies the window handle, process ID, process start time and new frames after each turn. It does not test acoustic echo or a physical microphone.

| Test | First request | Second request | Third request |
| --- | --- | --- | --- |
| [Media change alone](https://github.com/Wimen/groundfly/actions/runs/50345555611) | Edge 2.94 s | Notepad 2.52 s | Original Edge 2.59 s |
| [Editor first](https://github.com/Wimen/groundfly/actions/runs/50347351382) | Notepad 2.70 s | Edge 3.50 s | Original Notepad 2.58 s |
| [Browser first](https://github.com/Wimen/groundfly/actions/runs/50347692463) | Edge 2.68 s | Notepad 3.24 s | Original Edge 2.58 s |

The [initial reverse trial](https://github.com/Wimen/groundfly/actions/runs/50346049738) stopped in the test driver. The third proposal used `switch` and an unrecognized name. No third input was issued. The driver never logs captions, so we cannot recover the exact original value. In the editor-first rerun, Omni switched back using a Chinese alias. In the browser-first rerun, it issued three open requests and the last one reused the original Edge window. [The browser suite](https://github.com/Wimen/groundfly/actions/runs/50347303388) separately checks several aliases and ensures a missing window cannot turn a switch into a launch.

### A tool can arrive before a media error

In [a failed launch](https://github.com/Wimen/groundfly/actions/runs/50344647075), a new frame was submitted between the speech commit and the end of the reply. The driver saw an `OpenApp` proposal at 17,185 ms and recorded `image_precedes_audio` at 17,193 ms. There was no native input. [A second launch](https://github.com/Wimen/groundfly/actions/runs/50340305939) and [a task continuation](https://github.com/Wimen/groundfly/actions/runs/50340771468) also failed with this error. A local timestamp cannot establish when the remote service received the two tracks.

[The publication checks](../tests/Groundfly.Tests/QwenTrackTests.cs) verify that audio and local observation continue during inference. A pending response temporarily prevents new desktop video submissions. The first eligible frame after the response must come from a new capture. Control messages and interruption remain independent. The app still stops on a provider error. [The desktop suite](https://github.com/Wimen/groundfly/actions/runs/50347308925) checks startup with the first microphone samples and a current frame, manual cancellation and native Windows text size changes with restoration.

### Page controls after landing

[The live-page read](https://github.com/Wimen/groundfly/actions/runs/50344331834) checked the first viewport of two public pages three times each in a fresh Edge profile. Each home page read found two eligible links to the play page. On the play page Edge exposed four combo boxes, but there were no eligible alternative values. A link to the page cannot establish the game mode. This probe used no credentials, automation port or clicks.

[The native interaction suite](https://github.com/Wimen/groundfly/actions/runs/50342871246) used an isolated page. It confirmed a link, restored Edge focus and checked the destination. F8, speech and closing the bar each revoked a pending approval. [A diagnostic comparison](https://github.com/Wimen/groundfly/actions/runs/50342384574) reproduced a changing native tab caption with an unchanged document title. The client now checks the tab ID, document ID, document title and full URL separately.

## Finding a site by voice

**Development build** · [46-second recording](voice/voice-search.mp4) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/50280868013) · [Source used in this trial](https://github.com/Wimen/groundfly/tree/1ea42db9cd0787ab0fd411c46b56239d4ca9f932/src)

The first synthetic request was “Open the browser.” The second asked for a two-player Gomoku site and specified who would play each color. The isolated Windows desktop started with no running Edge window. Both utterances used the same connected WebRTC peer. The test launched a clean browser profile, limited the public sites it would accept and checked the final document independently. It supplied no destination, result number or query to the planner.

| Milestone | Time from the end of the relevant utterance |
| --- | ---: |
| Edge launch preview | 1.95 s |
| Foreground Edge verified | 4.23 s |
| Second request, search proposed | 4.44 s |
| Search verified | 10.96 s |
| Scroll verified after a layout change invalidated an earlier proposal | 18.16 s |
| Omni proposed the second visible heading | 20.66 s |
| Two independent reads confirmed the selected page | 33.38 s |

The recording shows the actual WPF surfaces over a neutral background until Edge appears, then the browser window and the same surfaces. It preserves the measured audio offsets and all waits. Only temporary search address parameters are masked. Media setup precedes the recording. SHA-256 `be141db380cc909476f643d6b6daaf7ba18ca2eb8c06d14730824f97221ec28c`.

**Failures matter.** In [one shorter request](https://github.com/Wimen/groundfly/actions/runs/50278820781) and [its repeat](https://github.com/Wimen/groundfly/actions/runs/50279558990), the model answered in text without issuing the selection tool. No page was opened. Later code separates result titles from instructions and can keep the task for a spoken choice. [Scripted RTC checks](../tests/Groundfly.Tests/SpokenChoiceTests.cs) cover corrections, repeated omissions, reordered choices, conflicting events and ending the task.

The recorded run ended at `wuziqi.xuecan.net`. That board uses HTML elements outside the tested single-canvas path. The completed game below starts on a different site. Neither recording shows automated discovery followed by a full game.

### Letting the user choose

In [a three-turn run](https://github.com/Wimen/groundfly/actions/runs/50290083590) the same RTC peer and microphone stayed open. Times below start at the end of each synthetic utterance.

| Request | Observed behavior |
| --- | --- |
| Open the browser | Edge came to the foreground in 4.04 s. |
| Search for two-player Gomoku and let me choose | Omni scrolled once, received four visible titles and waited at 12.40 s. No result opened. |
| Open the first one | The app read the results again. Omni requested `r1` at 4.12 s. The independent observer confirmed the address and subject twice by 7.72 s. |

The original trial driver logged the second-turn permission check before applying the spoken third-turn grant. The final receipts and independent document reads establish what happened. [An earlier attempt](https://github.com/Wimen/groundfly/actions/runs/50289707093) ended with a provider image error before dispatch. [Two](https://github.com/Wimen/groundfly/actions/runs/50285753917) [other trials](https://github.com/Wimen/groundfly/actions/runs/50286123062) reached a matching address without the expected title. A [separate read-only check](https://github.com/Wimen/groundfly/actions/runs/50287144025) found a verification screen. A matching URL alone cannot prove the requested page is usable.

[Windows checks](https://github.com/Wimen/groundfly/actions/runs/50291602658) cover interstitials, empty viewports and a return to the same browser after focus changes. On [a page with overlapping canvases](https://github.com/Wimen/groundfly/actions/runs/50277609531), Windows accessibility did not establish which surface accepted input. The read-only probe found no eligible input target in 20 samples. Reaching that page does not establish that an automatic game can start.

## Playing through early replies

[Watch the 142-second recording](voice/voice-early-turns.mp4) · [Live Windows run](https://github.com/Wimen/groundfly/actions/runs/50347389998) · [Test driver](https://github.com/Wimen/groundfly/blob/0963ff89189f74cd90778da55f6c6580b47b20c9/tests/Groundfly.Windows.Tests/WebTrial.cs#L294-L307) · [Application source](https://github.com/Wimen/groundfly/tree/c7dc4945197c8bc0e7fa82d6e03476f46bde0c4a/src)

**Can a user play before the assistant invites them again?** In this trial the simulated user released the next black stone 1.03 s and 1.14 s after the observer saw the first and third white moves. Groundfly accepted both early turns, rechecked the changed board and kept playing. Seven white moves took a median **7.10 s** from black release to first appearance in the site history. This is one complete game on one website.

| Recording | What happened |
| --- | --- |
| 00:00 | The first synthetic request asked to open the browser. Edge reached the foreground 3.74 s after speech ended. |
| 00:07 | The second request asked to search for Gomoku, let the user pick a site and play white. Groundfly verified the search in 6.54 s and handed control to the user. |
| 00:22 | The test participant chose a visible Bing result and set up local play on [Play Gomoku Online](https://playgomokuonline.com/zh-hans/). During this hold, the microphone remained open and no screen frames were published. |
| 00:31 | The third and final request said the board was ready. About nine seconds later a note beside the board invited black to start. No further speech prompted play. |
| 02:20 | The website declared black the winner. The bar reported the result. The original peer stayed open, the microphone remained active and the runner observed four more video frames. |

| Black (native test input) | White (Omni tool call) | Black release to white observed |
| --- | --- | --- |
| H8 | I6 | 6.11 s |
| G8, early | I8 | 7.76 s |
| F8 | G7 | 12.99 s |
| J8, early | K7 | 6.70 s |
| H7 | J5 | 6.95 s |
| H9 | K4 | 7.71 s |
| H6 | M7 | 7.10 s |
| H10 | Black won | 15 moves |

On the third reply Groundfly withheld an overlapping target. A fresh model decision chose a different point. The delay is visible in the recording. A separate [trial with a retry limit](https://github.com/Wimen/groundfly/actions/runs/50345095108) stopped after two white moves when the next target still conflicted. In [another run](https://github.com/Wimen/groundfly/actions/runs/50344060472), a text reply without an action left the assistant waiting. The client never turns that prose into a click.

The driver supplied the user side of the interaction. Black used a fixed priority list, skipping occupied cells. A separate observer read the website history to verify each move. Neither supplied positions or rules to Groundfly. The original WebRTC session chose white. A read-only Qwen image request could describe a changed board, without receiving the move list or any input tools. Descriptions can miss a stone. Successful turn-taking does not measure playing strength or demonstrate autonomous site setup.

The Windows runner and the development build share the same `src` tree, `bdab87a1b41e5a07ee33a65037debae515f23d7c`. The driver injects synthetic speech into the microphone path. This is a recording of Edge and Groundfly over a neutral background with 912 timed samples (median interval 160 ms, maximum 355 ms). The audio starts at 0.350, 7.469 and 31.069 s. The video preserves elapsed time and masks the temporary query string in the address bar. SHA-256 `05820f366a0c7ac12dee611b6c4feac51fd2ce08251732dd9fd0f4c041fbd0d3`.

## A spoken question during visual waiting

The development build [ecc8baa](https://github.com/Wimen/groundfly/commit/ecc8baacf11fcf955ff2630dbd034d7e5bdd7080) passed [1,982 Core checks and installation](https://github.com/Wimen/groundfly/actions/runs/50363281320), [Edge and Notepad checks](https://github.com/Wimen/groundfly/actions/runs/50363286210) and [Windows Settings, overlays and voice handback](https://github.com/Wimen/groundfly/actions/runs/50363291237). The three workflows use offline replies. Setup ran as a standard user and covered first launch, exit without restart, in-place reinstallation and uninstall. The [unsigned installer artifact](https://github.com/Wimen/groundfly/actions/runs/50363281320/artifacts/17257965618) requires GitHub sign-in and is scheduled to expire on 17 January 2027. The release tag is unchanged.

| File | SHA-256 |
| --- | --- |
| Groundfly-Setup-win-x64.zip | `84d57f9ca8193e93b69f3d12c20c3aeae6c830ce036de616c8fd1337c9bb4da9` |
| Groundfly-Setup.exe | `3f14434977dc970904d8a89888cb178f42f5423e365d7f17b74964851db8be87` |

**What should a side question do?** A question can add text next to a shared window without editing the app or giving the assistant an extra turn. In [the Windows client](../src/Groundfly.Windows/DesktopCollaboration.cs), the same answer remains available to screen readers. If the margin loses space the strip shows the answer. A pause stays paused. A visual wait takes a new baseline and waits for a subsequent change.

The four utterances in these live trials asked to open the browser, search and let the user choose a site, resume after the board opened, and write the current winning chances next to it. The driver fed synthetic Mandarin into one microphone path. It selected a visible public result and chose two-player mode while screen transmission was held. The test participant played black. The original Qwen WebRTC peer chose white. A separate observer read the site's move history only for validation.

[Watch all 119 seconds](voice/voice-aside.mp4) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/50363836597) · [Driver](https://github.com/Wimen/groundfly/blob/38f2d72a2a4cb0a629c5860c66e550ab1c7bca22/tests/Groundfly.Windows.Tests/WebTrial.cs) · [Product code](https://github.com/Wimen/groundfly/tree/ecc8baacf11fcf955ff2630dbd034d7e5bdd7080/src)

| Time | Evidence from one session |
| --- | --- |
| 00:00 | The first request opened Edge. Foreground activation was confirmed 4.31 s after the final speech block. |
| 00:08 | The second request started a search. The model called `await_user`. The participant opened the result and set up the board. Video publication paused and the microphone stayed open. |
| 00:36 | The user handed back control. At 00:47 a margin note invited black to start. |
| 01:11 | After two white moves, the user asked about the odds. The `answer_user` call arrived 1.72 s after the question ended. At 01:16 a single note beside the board said the chances could not be determined. The driver checked the note, the accessible caption, zero extra plans and zero new input attempts before releasing black. |
| 01:20–01:59 | The user played twice more and Omni responded without another utterance. On the fourth reply a proposed point was withheld. A new proposal landed on G7. Black then won. Groundfly reported the result, continued listening and published four more frames on the same connection. |

| Black release | White observed in site history | Elapsed |
| --- | --- | --- |
| H8 | I6 | 7.38 s |
| G8 | I7 | 6.96 s |
| I8, after the question | J9 | 7.84 s |
| F8 | G7, after a conflicting proposal | 13.02 s |
| J8 | Black won | 9 moves |

The four responses took a median **7.61 s**. This trial measures turn-taking on one site. The website reported the verdict. A physical room microphone, playing strength and arbitrary website setup are outside this check. The earlier [run on the same app code](https://github.com/Wimen/groundfly/actions/runs/50363173162) stopped before play when the model returned only text. Both trials used `src` tree `c23beb70f0dc1e2298ca7af8cd4ef2cf20bfee9e`.

The foreground recording preserves elapsed time over a neutral background, with temporary query parameters masked. It has 763 timed samples (median gap 158 ms, longest gap 422 ms). Synthetic voice clips start at 0.368, 8.168, 36.538 and 71.487 s. The recording does not measure the model's incoming frame rate. SHA-256 `996a45ff30392116bc800725f2488806b8e46f87194a3c7b16c2ae55b8356d31`.

### What failed during development

* [An early trial](https://github.com/Wimen/groundfly/actions/runs/50351400067) treated the question as a revision and produced unsupported percentages. The new `answer_user` schema only accepts text and a display choice. It has no input fields. A prompt asks the model to decline an estimate without evidence. That prompt cannot guarantee factual replies.
* [Asking before the first move](https://github.com/Wimen/groundfly/actions/runs/50356229510) worked through the website's verdict, but the text appeared twice. [Asking after two white moves](https://github.com/Wimen/groundfly/actions/runs/50358689141) exposed a missing listener after the browser renderer could not be resolved. The bar now stays compact when a note is visible. The listener can retry against an unchanged foreground view and input tick.
* [A later game](https://github.com/Wimen/groundfly/actions/runs/50361993849) recovered the listener and displayed one answer. The reader then reported occupied G8 as an open position. The next three proposals overlapped existing content. Windows withheld all three. A rejection now identifies the model's own rejected position, without revealing the participant's pointer or suggesting a replacement.
* [A different search](https://github.com/Wimen/groundfly/actions/runs/50362653875) proposed choosing a result the user had reserved. The driver rejected that proposal before dispatch. These trials show that tool use and placement remain variable.

## A full game after the user selects a site

[Watch from the first spoken request to the return to listening, 157 s](voice/voice-turns.mp4) · [Windows trial](https://github.com/Wimen/groundfly/actions/runs/50332711448) · [Driver](https://github.com/Wimen/groundfly/blob/cebda137a02ad865a7197fa0235c1bd2fb452863/tests/Groundfly.Windows.Tests/WebTrial.cs)

Three synthetic requests opened Edge, searched the web with site choice reserved for the user, and continued after the user set up local play. A test participant chose a visible heading on a public search page and changed the game mode. The assistant sent no video frames during that hold. At 00:44 a short invitation appeared beside the board. After that the participant and Omni took turns without another utterance.

| Black (native test input) | White (Qwen Omni) | Black release to white in site history |
| --- | --- | --- |
| H8 | J7 | 6.72 s |
| G8 | J8 | 7.12 s |
| I8 | J9 | 6.94 s |
| F8 | G9 | 7.25 s |
| H7 | L8 | 6.88 s |
| H9 | L9 | 7.11 s |
| H6 | L11 | 6.99 s |
| H10 | The site and the assistant reported a black win | Game over after 15 moves |

All seven white moves came from Omni tool calls. A separate observer read site history and verified the outcome. Black followed a fixed priority list and skipped occupied positions. No moves, rules or site records were supplied to the app by the test. This run used the same app source as the next two recordings. The updated driver supplied the outer microphone lifetime and required the peer to resume sending media after the verdict. It observed four new video frames on the original connection with no microphone restart. This driver used injected speech and an isolated Edge profile, without a physical microphone or a fresh installation.

Median time to observe white was 6.99 s. The next invitation took a further 5.33 s after local dispatch readback. Across board decisions from frame four onward, a fresh observation took a median 3.95 s and the planner responded in another 0.98 s. The participant waited for each invitation. These are separate measurements, not a guarantee for users who play immediately.

The recording preserves the elapsed time of 1,012 desktop samples (median gap 160 ms, maximum 282 ms). It shows Edge and Groundfly on a neutral background, with the three synthetic inputs at their measured offsets. Only temporary search tracking parameters are masked. SHA-256 `fcbdd8883bd9391902c61bd9d78911f7986267cd9b73f4e9c43c4f1ccc51b4ff`.

### An earlier run that stopped listening

[Watch the uncut 145 s session](voice/voice-game.mp4) · [Windows trial](https://github.com/Wimen/groundfly/actions/runs/50330898214) · [Driver](https://github.com/Wimen/groundfly/blob/a108058ac3cdec97144b67a596ecd1302c32f345/tests/Groundfly.Windows.Tests/WebTrial.cs) · [Test participant](https://github.com/Wimen/groundfly/blob/a108058ac3cdec97144b67a596ecd1302c32f345/tests/browser/user_handoff.py)

The user explicitly asked to choose the site. Three synthetic requests shared one RTC peer. Edge came to the foreground 4.25 s after the first request. Groundfly verified a web search 8.79 s after the second and paused for the user. A test participant scrolled the results, selected a visible heading for a reviewed site and opened a two-player board. The mic stayed open and no video frames were sent during the hold. After “I opened the board, continue,” the first on-screen invitation appeared in 8.10 s. Play continued without further speech.

| Black played by the test participant | White chosen by Omni | From black release to white visible in site history |
| --- | --- | --- |
| H8 | H7 | 6.32 s |
| G8 | G7 | 18.12 s |
| I8 | I7 | 19.15 s |
| F8 | D7 | 13.62 s |
| J8 | Groundfly reported black won | The site confirmed nine moves |

Black followed a fixed script using native input. The separate site observer checked moves and the outcome. Neither supplied moves or game state to Groundfly. The app withheld five overlapping or repeated proposals before delivery. Median response time was 15.87 s across four white moves. This shows a completed game on one site with help during setup. Other runs stalled.

**The workflow failed after the verdict.** The runner checked for a still-open microphone after the completed task. This driver invoked the desktop session directly, bypassing the outer voice owner that enables a return to listening. The final recording shows the game result but cannot establish that another request could start.

The export combines Edge and the WPF bar on a neutral background with the original synthetic inputs aligned to the capture clock. The 927 samples have a median interval of 158 ms and a maximum gap of 824 ms. The export masks the search URL's tracking parameters. There are no cuts, added narration or speed changes.

Recording SHA-256 `cab9d8322d8584e1f31367477f6fbe6f36554bccc9d3d104734bd87a78647952`. The app source tree is `7ff1ae36c4a51898c80cd0fa0678aaca33b42d38`, the same as in the next trial.

## One session from launch to a position handoff

**Incomplete game** · [109-second recording](voice/voice-handback.mp4) · [Windows run](https://github.com/Wimen/groundfly/actions/runs/50329180693) · [App](https://github.com/Wimen/groundfly/tree/bcc5c91706bf5413a24c4a16ec17194c9ef43978/src) · [Driver](https://github.com/Wimen/groundfly/blob/9be0d741740dd42ba8b3f5a9582ef8a5267f5a8f/tests/Groundfly.Windows.Tests/WebTrial.cs) · [Simulated participant](https://github.com/Wimen/groundfly/blob/9be0d741740dd42ba8b3f5a9582ef8a5267f5a8f/tests/browser/user_handoff.py)

Three synthetic utterances went through the same microphone stream and WebRTC peer. The second asked the assistant to search, leave site selection to the user and then play white. The test participant scrolled the real search page, chose a visible heading for a previously reviewed site and set up a two-player game. Groundfly sent zero video frames during that hold. A third utterance handed back control. The participant used native mouse input for black. An independent observer read site history. The app received no site records or suggested moves from the test.

| Event | Measured result |
| --- | --- |
| “Open the browser” | Foreground Edge verified 4.04 s after speech |
| Search for Gomoku | Search verified after 9.16 s, explicit handback requested after 12.72 s |
| “I opened the board, continue” | Model chose visual waiting after 6.73 s |
| Black H8 | White I7 observed 7.64 s after release |
| Black G8 | One repeated position withheld, then white J7 observed after 13.76 s |
| Black I8 | Three conflicting proposals withheld. No third white input. Video paused and the microphone stayed open. |

The test required an independent site verdict and an assistant finish. It failed. The last prompt in the recording asks the user to take over. [Offline checks](../tests/Groundfly.Tests/PositionHandoffTests.cs) cover spoken resumption after this position hold. The recording ends before a person takes over and cannot confirm live recovery.

In [a prior session](https://github.com/Wimen/groundfly/actions/runs/50326081528), Omni invited the user to move but selected an explicit voice hold. In [another](https://github.com/Wimen/groundfly/actions/runs/50327696391), the model returned text without the requested action. The updated receipt identifies the end of an explicit hold and the tool expected next. The provider still decides which action to propose. A [spoken choice test](../tests/Groundfly.Tests/SpokenChoiceTests.cs) verifies that a clean text omission on a monitored page can keep the task open for a new voice instruction.

This view combines Edge and WPF on a neutral background with the three input clips at their recorded offsets. The source has 699 desktop samples with a median interval of 158 ms. The export holds each sample for its original duration, masks the search provider's tracking parameters and keeps the original audio timeline. No filler narration, cuts or speed changes. This is a synthetic microphone test on a hosted Windows desktop. It does not assess physical headset quality.

Recording SHA-256 `76eb860ec348ffd3e422eff5828683317899449a33f8e9cddca7cb1b12bdfafe`. The driver and the app share source tree `7ff1ae36c4a51898c80cd0fa0678aaca33b42d38`.

## Turn-taking on a live page

**Development branch after 0.1.0** · [77-second Windows recording](voice/turn-taking.mp4) · [Hosted run and event log](https://github.com/Wimen/groundfly/actions/runs/50307876536) · [Application source](../src)

An isolated Windows VM opened [a public two-player board](https://playgomokuonline.com/zh-hans/play/) in Edge before the recording started. One synthetic microphone request asked to play black first and let the assistant play white. No further spoken turns followed. The recording combines the actual Edge and WPF surfaces with the input audio at its measured offset. It preserves elapsed time and excludes the rest of the runner desktop.

The test participant played five predetermined black moves with native mouse input. A separate observer read the site's history and verdict. It provided neither move choices nor board state to Groundfly. Omni chose the white positions. Windows checked the target and sent four clicks. All four appeared in the site's history.

| Black | White | Time from black mouse release to observed white move |
| --- | --- | --- |
| H8 | F1 | 6.56 s |
| G8 | F3 | 10.05 s |
| I8 | F4 | 12.09 s |
| F8 | E5 | 6.72 s |
| J8 | Game over | Black won |

At 8.83 s the assistant drew a short invitation beside the board. Black played G8 less than a second after F1 appeared. The planner initially proposed waiting. Groundfly checked the intervening gesture and requested another observation. At 43.42 s the model tried to click the position it had just used for F3. The client withheld that click. Omni chose a new position at 48.86 s. The site recorded F4.

Median response time across the four moves was 8.38 s. White missed a four-in-a-row threat. The site reported a black win and the planner issued `finish` at 76.47 s. This trial demonstrates turn-taking on one page. It does not establish playing strength, physical microphone performance or continuous play from an arbitrary search result.

Recording SHA-256 `eb86611cbe28ae5c523d40d57696bc62eebeae2f932560fcb85d8b616c1091c2`. The [recording driver](https://github.com/Wimen/groundfly/tree/99732bec6a7dbb1a90dbcc679bfedb340885386b/tests) used application source tree `16fbefcb61cc6636f5169ca22310c8142159557c`. In [an earlier run](https://github.com/Wimen/groundfly/actions/runs/50297081988), the same black opening drew I7, E7, K7 and C7 from Omni with a median response time of 7.26 s. Both games ended in a black win.

### Voice continuity

In [a four-utterance Windows trial](https://github.com/Wimen/groundfly/actions/runs/50293955963), the assistant waited, showed an independent note and ended just the task. On the same peer it then circled a new random target 1.60 s after speech ended. The test window verified zero clicks and writes.

<p>
  <img src="voice/task-caption.png" width="45%" alt="A short date reminder placed in the header of the test window">
  <img src="voice/fresh-target.png" width="45%" alt="A new label circled after the task ended and the reminder disappeared">
</p>

[A separate browser trial](https://github.com/Wimen/groundfly/actions/runs/50293933859) lost its peer to `audio_backlog` after Edge launched. The original peer used the same error for excess queued audio and a blocked encoder. The trace cannot distinguish these causes. A [local WebRTC replay](../tests/browser/webrtc.js) reproduced the first failure using the microphone's catch-up rate. The regression check compares every byte and timestamp across 24 blocks. Separate checks cover a stalled writer, immediate stop with a pending acknowledgement and a sender that ignores backpressure.

[A third spoken request](https://github.com/Wimen/groundfly/actions/runs/50298197509) reached Omni but received the wrong tool during an active task. The task waited without telling the person why. The revised voice path requests a repeat in this case. [The next trial](https://github.com/Wimen/groundfly/actions/runs/50299823905) accepted the revision but the test driver vetoed a destination outside its reviewed list. Neither trial opened the requested page.

In [a later three-utterance trial](https://github.com/Wimen/groundfly/actions/runs/50301305363), the driver inserted one 422 ms sender stall after launching Edge. The second request explicitly asked for a two-player website. One WebRTC peer and one microphone stream lasted through all three turns. The stall simulates a local delay, not a network outage.

| From the end of each request | Observed result |
| --- | --- |
| Open the browser | Edge verified after 4.34 s |
| Search for a two-player Gomoku website and let me choose | Search verified after 8.07 s. Three visible titles were offered by 10.74 s. |
| Open the first one | After a fresh read, Omni chose the first title at 4.08 s. Two independent checks confirmed the address and subject by 8.42 s. |

The destination was the [layered board](https://gomoku.plyyard.com/zh/board/) discussed above. This test stopped after navigation. It does not establish that the browser could deliver a move on this board.

### Window reuse and replay timing

[An offline browser replay](https://github.com/Wimen/groundfly/actions/runs/50299794848) wrote the note but could not confirm a switch back to Edge. The Windows host now observes the same foreground browser twice while allowing its tab title to finish loading. This addresses a race. The original log did not isolate a cause. [Browser checks](https://github.com/Wimen/groundfly/actions/runs/50303227684) and [desktop checks](https://github.com/Wimen/groundfly/actions/runs/50303232036) passed on the revised build.

Two offline runs missed audio timing limits on the second utterance, with peak slips of [329 ms](https://github.com/Wimen/groundfly/actions/runs/50296828135) and [551 ms](https://github.com/Wimen/groundfly/actions/runs/50299803540). [Six isolated replays](https://github.com/Wimen/groundfly/actions/runs/50300993218) and [a complete desktop rerun](https://github.com/Wimen/groundfly/actions/runs/50301524881) did not reproduce the latter failure. On the revised build, the three peak slips were 18, 17 and 16 ms. The transport threshold remains 240 ms, with a 120 ms limit for the final block. The replay now separates time to enter the test driver from validation inside it. These measurements do not include model inference.

### Checking a drawing after a page changes

In [four clean launches of Edge](https://github.com/Wimen/groundfly/actions/runs/50306442277), three page changes left a disabled, hidden parent in the UI Automation tree. The visible canvas was not recognized even after five more samples over 3.5 seconds. [A second inspection](https://github.com/Wimen/groundfly/actions/runs/50307122173) matched the canvas owner reported by IAccessible2 to the current native renderer.

In [four tests of the fix](https://github.com/Wimen/groundfly/actions/runs/50307567688), the same point on a single canvas was eligible in all four instances. Adding a transparent second canvas at the exact same position prevented input in all four. WPF marked the point and showed a request to take over. A page change alone did not resume the task. A scripted resume caused a new observation, with no input claims or pointer movement. This [isolated test](../tests/Groundfly.Windows.Tests/BrowserHandback.cs) uses local HTML responses and scripted tool decisions in a real Edge window.

[Two follow-up runs](https://github.com/Wimen/groundfly/actions/runs/50308166998) also checked a disabled button. On the layered page the fixture changed the canvas from blue to green. After a scripted voice resume, the planner received the new color. The test issued no pointer input.

## Offline checks

Use the .NET 10 SDK, Python 3 and Playwright with Edge on Windows or Chromium on Linux. After restoring dependencies, run [test-rtc.ps1](../scripts/test-rtc.ps1) with PowerShell 7.4 or later for the local media suite. The following commands run individual checks from the repository root. They require no provider key.

```powershell
dotnet run --project tests/Groundfly.Tests -c Release
python -B -m unittest discover -s tests -p 'test_*.py'
python tests/browser/accessibility.py
python tests/browser/webrtc.py
python tests/browser/webrtc.py --native
python tests/browser/webrtc.py --native-task
python tests/browser/webrtc.py --native-return
python tests/browser/webrtc.py --continuation
```

The [browser driver](../tests/browser/webrtc.py) loads the [production peer](../src/Groundfly.Windows/Media/peer.js). The default cases cover media, playback, malformed frames, backpressure and disconnects. For browsers that block direct connections, use a local TCP TURN relay with `--relay-port` and `RTC_TEST_RELAY`.

- `--native` runs the [C# conversation](../tests/Groundfly.Tests/RtcLoopback.cs) through Chromium. A pipe stands in for WebView2.
- `--native-task` waits for a simulated user to open a draft. Playwright enters the proposed text and reads it back. The receiving peer checks that text appears in the decoded video. The test requires three decisions, four receipts and a clean close.
- `--native-return` uses a second synthetic voice request on the original tracks after restoring ordinary tools. The remote peer must decode a fresh random target and confirm that spoken output resumes. A wrong image and a disabled playback gate both fail the test.
- `--continuation` generates a new button code after the first tool receipt. It checks both text and tool replies, and rejects a stale code, missing tool, timeout or second utterance. An encoder acknowledgement cannot establish what a model saw.

The [speech onset diagnostic](measure-preview.cs) replays synthetic Mandarin clips with different noise levels. Run `dotnet run --file docs/measure-preview.cs` to check local interruption timing. This excludes microphone hardware, user reaction time and cloud latency.

### Reproduce the window task tests

Use an unlocked, disposable Windows desktop with PowerShell 7.4 and the Evergreen WebView2 Runtime. Keep the test windows in front.

```powershell
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --rtc-host
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --accessibility-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --dispatch-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-checks
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task-images
dotnet run --project tests/Groundfly.Windows.Tests -c Release -- --window-task
```

[`--rtc-host`](../tests/Groundfly.Windows.Tests/RtcHostTests.cs) checks local offers, shared pixels, cancellation and profile cleanup without signaling a provider. [The accessibility fixture](../tests/Groundfly.Windows.Tests/ChromiumAccessibilityTests.cs) checks foreground ownership and requests for the renderer subtree. Its simulated Windows control is separate from the CDP test against a real Chromium browser. The dispatch and window checks cover stale input and annotations. In the [form fixture](../tests/Groundfly.Windows.Tests/WindowTaskScenario.cs), `--window-task-images` lets the child form update itself. `--window-task` requires actual Windows input and rejects a changed target before dispatch.

### Published app and test host

The [Windows workflow](../.github/workflows/windows.yml) runs [test-windows.ps1](../scripts/test-windows.ps1) on a disposable desktop.

| Entry point | What the test exercises |
| --- | --- |
| [`--wing-smoke`](../tests/Groundfly.Windows.Tests/WingSmoke.cs) | The driver launches the published `Groundfly.exe` with no arguments. It checks setup, hotkeys, the permission or microphone-help screen, and exit. It never grants access or calls a model. |
| `--floating`, `--fixture-text-size`, `--fixture-office` | A [development host](../tests/Groundfly.Windows.Tests/TypedFixture.cs) accepts typed requests under a temporary profile. Tests exercise Notepad handoff, Settings readback and restoration, or saved Writer and Calc documents. The published app rejects `--typed-fixture`. |

Select `installer_only` for setup, reinstall and removal. See [Office validation](office-validation.md) for LibreOffice, Word and Excel.

## Optional live checks

The main-only [Native WebRTC voice check](../.github/workflows/native-voice.yml) requires explicit approval, a `DASHSCOPE_API_KEY` repository secret and a `DASHSCOPE_BASE_URL` variable or secret for the same Beijing workspace. [The driver](../tests/Groundfly.Windows.Tests/RtcAcceptance.cs) uses one session with a 55-second limit. It rejects arbitrary edits and reports only event categories, counts and timing. A model or UI failure fails the check, with no automatic retry.

Select `silent=control` or `silent=video` for the [single-utterance trial](../tests/Groundfly.Windows.Tests/RtcAcceptanceSilent.cs). A random number appears only after the assistant has chosen to wait. The control variant requires a verified visible label. The video variant draws the number without an accessible label and allows one read-only image request. Both require an exact edit and independent readback before returning to listening.

The default trial requires a verified edit followed by a circle on a newly generated target. Select `task` to check [explicit handback](../tests/Groundfly.Windows.Tests/RtcAcceptanceTask.cs) and an additional request after the task finishes. That trial checks the tool call ID for each tool result, counts microphone and video writes across the pause, and reads the text back independently. The test window and synthetic audio live in the test project only.

In [one trial](https://github.com/Wimen/groundfly/actions/runs/50226606270) a reply arrived without a buffer commit. The client made no edit and stayed busy. [Input tests](../tests/Groundfly.Tests/TrackInputTests.cs) now cover a matching user audio item as independent evidence, late commits and recovery when both acknowledgements are absent. The missing-commit cases use scripted events.

The explicit PowerShell switch `./scripts/test-rtc.ps1 -QwenContinuation` runs the local checks first. It requires a correct fresh label and a second tool invocation from the provider.

These [WebRTC probes](../tests/browser/webrtc.py) use provider quota. For an authorized test, set `DASHSCOPE_API_KEY` and the dedicated Beijing HTTPS `DASHSCOPE_BASE_URL`. Each probe uses synthetic media in one session capped at 30 seconds.

- `python tests/browser/webrtc.py --qwen` checks the provider media connection.
- `python tests/browser/webrtc.py --qwen-continuation` checks a new on-screen code after a tool result, without more speech. Use `--second-speech` to compare a separate spoken turn on the same peer, or `--refresh-tools` to update instructions before the silent turn. Each run uses its own random labels. A correct text reply can satisfy `freshVideo`. Require `desktopFollowUp` for a second completed tool call.

## Manual acceptance on a Windows PC

1. Install as a standard user with a fresh profile. Click the wing or press **Ctrl+Alt+G**. Setup should ask for a Beijing API key and workspace API host or Base URL.
2. Decline the first permission request and check that the wing returns to idle. Approve on the next attempt. Once **正在听** appears, ask to open the browser, open Notepad and type a title. Check focus and the exact text.
3. Ask for a marker on each monitor and check alignment at different display scales. During an edit preview, move the pointer or press **F8**. Confirm the pending edit stops. Check any input already delivered.
4. Ask to increase Windows text size. Cancel the first preview. Try again, approve and restore the original value. If Windows denies access, expect guidance and no change.
5. Ask Groundfly to wait while you add a line to a draft. Check that it stays idle until the requested handback. Say “Continue” and verify the next action respects your edit.
6. Complete a continuous task. Wait for the ordinary listening surface to return. Ask for an arrow on a different window. Verify the aim, a single microphone indicator and working F8 and Esc. If spoken replies are enabled, listen for echo and interrupt one reply.
7. Press **Esc** to end the session. Click the microphone again with the same account and displays. Check that consent is remembered. Revoke it in Settings and confirm the next start asks again. Exit from the wing menu and verify the app stays closed.
