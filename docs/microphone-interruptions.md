# Speaking over a pending edit

[Windows checks](validation.md) · [Live correction](validation.md#spoken-correction) · [中文说明](review.zh-CN.md)

Speak again while an earlier title is still in preview, or press **F8** to skip the request. Use **Esc** to end sharing. Once Windows delivers input, cancellation cannot recall it. For more time to react, select **Normal** or **Slow** under [operation speed](settings-qwen.png).

## How a pending request stops

The [detector](../src/Groundfly.Core/SpeechOnset.cs) estimates stable background sound. A sustained rise can trigger local cancellation before the provider recognizes a new utterance. [Microphone capture](../src/Groundfly.Core/LiveCapture.cs) continues to stream the original audio. A new sound can also stop a preview when nobody spoke.

Qwen compares a usable speech start time with the audio already captured at the last skip. When overlapping sounds cannot be matched reliably, Groundfly can end the share and ask for a fresh session. [Delayed speech tests](../tests/Groundfly.Tests/DelayedSpeechTests.cs) cover repeated skips, reordered starts and merged utterances. The [Windows test](../tests/Groundfly.Windows.Tests/DelayedFocusTests.cs) checks that delayed requests do not revive a cancelled edit.

In the [Qwen correction test](validation.md#spoken-correction), the app withdrew permission for the old edit 34 ms after the first audible block of the correction. This is a single paced replay on hosted Windows. It does not measure microphone capture or how long someone takes to notice a preview.

## Is the preview long enough?

Fast is the default. Use Normal to demonstrate spoken corrections. With a steady background and the second voice arriving 350 ms after a preview appeared, the local detector met the Fast deadline in 0 of 60 replays. It met the Normal deadline in all 60. Very soft speech can be missed even at Slow.

| Background | Voice gain | Second voice starts after preview | Fast (430 ms) | Normal (850 ms) | Slow (1,500 ms) |
| --- | --- | ---: | ---: | ---: | ---: |
| Quiet | Original | 250 ms | 56/60 | 60/60 | 60/60 |
| Noise | Original | 250 ms | 43/60 | 60/60 | 60/60 |
| Noise | Original | 350 ms | 0/60 | 60/60 | 60/60 |
| Noise | −12 dB | 250 ms | 27/60 | 60/60 | 60/60 |
| Noise | −24 dB | 250 ms | 0/60 | 0/60 | 1/60 |

The [offline replay](measure-preview.cs) uses 15 synthetic Mandarin recordings at four offsets in a 40 ms audio block, with the default noise seed `20261216` and noise at −36 dBFS. The table counts detections strictly before each deadline. The delays are fixed inputs. No human reaction time, device buffering, UI rendering or network delay is included.

Run from the repository root with .NET 10. The second command changes the noise seed.

~~~sh
dotnet run --file docs/measure-preview.cs
dotnet run --file docs/measure-preview.cs -- 1
~~~

## Reproduce the checks

Run `dotnet run --project tests/Groundfly.Tests -c Release` with .NET 10. [SpeechOnsetTests](../tests/Groundfly.Tests/SpeechOnsetTests.cs) covers the 15 checked-in clips, three packet sizes and three steady noise levels, plus short taps, repeated clicks, falling noise, same-tone gain and two successive interruptions. [LiveBoundaryTests](../tests/Groundfly.Tests/LiveBoundaryTests.cs) checks a delayed server notification after F8. [ConversationTests](../tests/Groundfly.Tests/ConversationTests.cs) and [MossLiveTests](../tests/Groundfly.Tests/MossLiveTests.cs) exercise blocked sends using scripted provider events. These tests need no API key.

On an interactive Windows desktop, build `Groundfly.slnx` in Release, then run the two cases separately.

```powershell
dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --redirect-quiet
dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --redirect-ambient
```

The [Windows fixture](../tests/Groundfly.Windows.Tests/PracticeTests.cs) sends the same two recordings into a practice window. Both start with one second of background. The ambient case adds a continuous 150 Hz tone at −35.9 dBFS, including the wait for the first preview. The mock withholds its second speech notification until Groundfly has revoked the old preview. The test reads the external field while it should still be empty, expects one automatic edit and verifies the revised title in the app’s own preview. Offline playback is accelerated, so **its log times do not measure live latency**.

The [live workflow](../.github/workflows/compare.yml) offers the same two scenarios with a Qwen connection. They require billing consent and recording disabled. See [the workflow guide](voice-trials.md).
