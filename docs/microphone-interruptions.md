# Interrupting a voice request

[Windows controls](README.md#controls) · [English guide](../README.md) · [简体中文](../README.zh-CN.md) · [Windows checks](validation.md)

**If a preview looks wrong, press F8.** Groundfly can stop pending work, but Windows may already have delivered a click or keystroke. If a title changed before you interrupted a checkbox preview, the new title stays in place.

| Situation | What to do |
| --- | --- |
| A pending voice request or edit | Press **F8** or click **跳过本轮** when shown. The microphone stays available for your next request. |
| An ongoing task with a microphone indicator | Press **F8** or say “Pause.” While paused, the microphone keeps listening. Say “Continue,” give a correction or click **继续**. Groundfly checks the screen again before proceeding. |
| You want to end the session | Press **Esc** or use the stop control. To quit the app, right-click the wing and choose **退出 Groundfly**. |

You can also speak over a preview. The [local detector](../src/Groundfly.Core/SpeechOnset.cs) looks for sustained sound in 10 ms slices. The [microphone reader](../src/Groundfly.Core/LiveCapture.cs) can withdraw a pending action before Qwen finishes recognizing the correction. Quiet speech may arrive too late, and sustained noise can also interrupt a turn. If spoken replies are enabled, headphones help keep the microphone from picking up the speaker.

## Is the preview long enough?

While idle, press **Ctrl+Alt+Shift+G** to open settings. Under **操作速度**, choose **Slow** for more time to intervene. **Normal** is the default. Groundfly saves the [speed preference](../src/Groundfly.Windows/PacePreference.cs) separately from the API key. Changing speed never skips a required confirmation.

For actions you allow to run automatically, the [preview timer](../src/Groundfly.Core/PreviewTiming.cs) gives you a chance to interrupt. The last two columns count corrections detected before the **edit** deadline in an offline replay.

| Speed | Open or switch app | Edit | Original volume | Volume reduced by 24 dB |
| --- | ---: | ---: | ---: | ---: |
| Slow (慢) | 1,500 ms | 1,500 ms | 88/88 | 85/88 |
| Normal (正常) | 650 ms | 850 ms | 88/88 | 71/88 |
| Fast (快) | 430 ms | 430 ms | 0/88 | 0/88 |

Each correction began 350 ms into the preview. At Fast, only 80 ms remained. The [replay](measure-preview.cs) used 22 synthetic Mandarin clips at four positions within a 40 ms audio block, with background noise at −36 dBFS and seed `20261216`. It measures local detection only. Human reaction time, microphone buffering, rendering and WebRTC latency are outside the test.

## What happens after an interruption?

In 0.2.0, [Qwen 3.8 Omni receives audio and video over WebRTC](../src/Groundfly.Windows/Media/DesktopMedia.cs). A [task pause](../src/Groundfly.Core/TaskVoice.cs) invalidates the previous observation. A late reply cannot resume a newer pause. A [desktop receipt](../src/Groundfly.Core/DesktopProgress.cs) distinguishes issued steps from verified changes. If the session ends unexpectedly, check the document before clicking the wing to start again.

To reproduce the replay and run the offline tests, use the .NET 10 SDK from the repository root. No key or microphone is required.

```sh
dotnet run --file docs/measure-preview.cs
dotnet run --project tests/Groundfly.Tests -c Release
```

The [earlier live correction trial](validation.md#spoken-correction) used a WebSocket build. See [current validation](validation.md#current-windows-build) for the status of 0.2.0.
