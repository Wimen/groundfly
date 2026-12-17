# Speaking over a pending edit

[Windows checks](validation.md) · [Per-clip measurements](onset-measurements.csv) · [中文复查](review.zh-CN.md) · [Release verification](validation.md#groundfly-010)

Say “不对，会议主题改成测试会议” while an earlier title is still in preview. Groundfly can cancel that pending change when it hears a new sound. Windows cannot recall input an app has already received. For a dependable way to skip the current request, press **F8**. To give yourself more time, select **0.85 s** or **1.5 s** in settings. The default preview lasts **0.43 s**.

## What changed in preview 5

In [preview 4](https://github.com/Wimen/groundfly/blob/84e5d60e4c1a1b18a2edfd5f2247de7692090932/src/Groundfly.Core/LiveCapture.cs#L146), the local detector needed 200 ms below its threshold to register a second sound. A steady hum could hold it open after the first 80 ms. The microphone kept sending audio to the provider, but the local interrupt could miss a correction until the server detected it.

The [new detector](../src/Groundfly.Core/SpeechOnset.cs) looks for 480 ms of stable background in 10 ms slices. A short spike can be at most 60 ms, and all spikes together can occupy at most 180 ms outside those stable samples. Longer disruptions reset the estimate. The next rise has to clear the background by a factor of 1.6 for 80 ms. A low tone whose volume alone changes can be rejected using the change in adjacent samples relative to signal level.

This affects local cancellation and the focus snapshot. The [capture loop](../src/Groundfly.Core/LiveCapture.cs) still streams the original PCM. Only a provider can propose an action from a voice request. The same local detector runs with Qwen and MOSS. MOSS edits still require confirmation.

## F8 before the server recognizes speech

With two sounds waiting for recognition, skipping just the next notification can revive the second cancelled request. A separate MOSS case occurred when a local sound started a new turn after an earlier receipt. F8 cancelled it, but a delayed start could admit the old tool even when it supplied a run ID. Both cases came from scripted event orderings. They do not establish that a production provider sent those sequences.

Qwen now compares each usable start time with the amount of audio captured when F8 was pressed. It preserves the next application’s focus through a late commit. After overlapping unconfirmed sounds, a missing or unusable time can end the share and require a new session. MOSS waits for completion of the locally cancelled input, then retires the turn and any valid run ID. If the server never acknowledges that input, Groundfly can skip the first fresh request and ask the user to repeat it.

The [13 scripted cases](../tests/Groundfly.Tests/DelayedSpeechTests.cs) include two presses, reordered starts, a merged utterance and the next valid request. The [Windows regression](../tests/Groundfly.Windows.Tests/DelayedFocusTests.cs) sends the F8 window message to the bar while Notepad has focus. It expects zero old previews, writes or receipts after both delayed requests. This Windows case compiled and is awaiting a Windows run.

## How often the detector fired

The same 35 synthetic Mandarin clips passed through both implementations. Each replay used 16 kHz mono PCM16 in 40 ms blocks with two seconds of background before the clip. These are local measurements without a network, a physical microphone or an app. All times start at the first 10 ms of the **original** clip above 0.006 RMS and end at the first subsequent block that reported an onset.

| Background RMS | Voice gain | Preview 4 detected | Preview 5 detected | Within 300 ms in preview 5 | Median / max among detections |
| --- | --- | ---: | ---: | ---: | ---: |
| Quiet | original | 35/35 | 35/35 | 35/35 | 100 / 180 ms |
| Noise at −38 dBFS | original | 0/35 | 35/35 | 35/35 | 140 / 230 ms |
| Noise at −36 dBFS | original | 0/35 | 35/35 | 35/35 | 160 / 240 ms |
| Noise at −32 dBFS | original | 0/35 | 35/35 | 35/35 | 180 / 270 ms |
| 150 Hz tone at −36 dBFS | original | 0/35 | 35/35 | 35/35 | 160 / 270 ms |
| Noise at −38 dBFS with taps | original | 0/35 | 35/35 | 35/35 | 140 / 230 ms |
| Noise at −36 dBFS | −12 dB | 0/35 | 35/35 | 30/35 | 210 / 380 ms |
| Noise at −36 dBFS | −24 dB | 0/35 | 8/35 | 0/35 | 965 / 2,520 ms |

**A late detection can miss the preview.** The 300 ms column gives a sense of that risk. It excludes the time a person needs to notice the preview and begin speaking. At the quietest voice setting, no detection would have beaten a fresh 430 ms preview. For hands-free use, speak close to the mic. Use the longer preview for unfamiliar apps.

The [372 paired measurements](onset-measurements.csv) include the 15 clips in the repository, 20 additional clips and 92 more waveforms replayed only for the tap condition. In that extra set, preview 4 detected 0/92 subsequent starts and preview 5 detected 92/92 within 300 ms, with a median of 120 ms. All sets use synthetic speech. Repeating waveforms, a single synthetic voice and a shared noise sequence limit what the counts establish. The extra WAVs are identified by digest and are outside the checkout.

- `v4_pre` and `v5_pre` count starts before speech. The onset of the noise itself still triggers once in each louder condition. A new sound can cancel a preview even if nobody spoke.
- `v4_after` and `v5_after` count onsets after speech began. One phrase can have several peaks or pauses. Both versions saw multiple starts on 9 of 35 quiet clips. These events cannot authorize another edit.
- `v4_first_ms` and `v5_first_ms` are empty for a miss. The quiet reference rounds to digital silence. The noise was generated from uniform random samples. The tap condition adds decaying bursts 5–25 ms long, spaced about 70–160 ms apart.
- An additional check used 22 synthetic backgrounds with no speech, 12 variations each, two levels and three packet sizes. After the first two seconds the candidate reported a sound in 1 of 1,584 replays, on a falling background with 80 ms packets. These correlated simulations helped reject more sensitive settings. They cannot predict false stops in an office.

## Is the preview long enough?

**Choose Normal to demonstrate spoken corrections.** The three settings use 1.5 seconds for Slow, 0.85 for Normal and 0.43 for Fast. Normal adds 420 ms to the configured wait for each automatic step. The default 0.43 seconds suits faster tasks. If you need to approve a change yourself, select **每一步都问我**. The [pace control](settings-qwen.png) is in Settings after setup. It applies to the current process.

The first recording asks for a meeting title. A simulated preview starts 1,600 ms after the clip ends, rounded up to a 10 ms boundary. A second recording starts at a chosen delay relative to the preview. The table counts how often a 40 ms block reports a new onset **strictly before** each deadline. The second voice starts at the first 10 ms slice above 0.006 RMS in the unattenuated clip. The background is uniform random noise at −36 dBFS. The same background continues through the first request, the wait and the correction.

| Second voice after preview | Voice gain | 430 ms | 850 ms | 1,500 ms |
| ---: | ---: | ---: | ---: | ---: |
| 150 ms | original | 60/60 | 60/60 | 60/60 |
| 250 ms | original | 43/60 | 60/60 | 60/60 |
| 350 ms | original | 0/60 | 60/60 | 60/60 |
| 550 ms | original | 0/60 | 60/60 | 60/60 |
| 550 ms | −12 dB | 0/60 | 52/60 | 60/60 |
| 250 ms | −24 dB | 0/60 | 0/60 | 1/60 |

Each row uses the same 15 shipped clips at four offsets within a 40 ms block. Both voices receive the stated gain. The default noise seed is `20261216`. The [full results](preview-window.csv) use the core assemblies extracted from the two Windows packages. Under this noise, preview 4 did not detect the new onset before any of the three deadlines. In quiet, both builds gave identical results, including 56/60 at 250 ms and 12/60 at 350 ms with the shortest preview.

We also ran seeds 1 through 12. At original gain and 250 ms, preview 5 detected 39–44 of 60 in time per seed at 430 ms, or 505/720 overall. All 720 met the 850 ms deadline. At 350 ms the counts were 0/720 and 720/720. A soft voice still matters. At −24 dB and 250 ms, only 59/720 beat even 1,500 ms.

**These are simulated audio deadlines.** The delays are fixed inputs. No human reaction time was measured. Replaying the same synthetic voice does not give a user success rate. A detection still has to reach the client before it dispatches input. Rendering, device buffering and provider timing are outside this test.

To run the [same detector replay](measure-preview.cs) on the checked-out source, use .NET 10 from the repository root. It uses no API key. The second command changes the noise seed.

```sh
dotnet run --file docs/measure-preview.cs
dotnet run --file docs/measure-preview.cs -- 1
```

## Reproduce the checks

Run `dotnet run --project tests/Groundfly.Tests -c Release` with .NET 10. [SpeechOnsetTests](../tests/Groundfly.Tests/SpeechOnsetTests.cs) covers the 15 checked-in clips, three packet sizes and three steady noise levels, plus short taps, repeated clicks, falling noise, same-tone gain and two successive interruptions. [LiveBoundaryTests](../tests/Groundfly.Tests/LiveBoundaryTests.cs) checks a delayed server notification after F8. [ConversationTests](../tests/Groundfly.Tests/ConversationTests.cs) and [MossLiveTests](../tests/Groundfly.Tests/MossLiveTests.cs) exercise blocked sends using scripted provider events. These tests need no API key.

On an interactive Windows desktop, build `Groundfly.slnx` in Release, then run the two cases separately.

```powershell
dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --redirect-quiet
dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --redirect-ambient
```

The [Windows fixture](../tests/Groundfly.Windows.Tests/PracticeTests.cs) sends the same two recordings into a practice window. Both start with one second of background. The ambient case adds a continuous 150 Hz tone at −35.9 dBFS, including the wait for the first preview. The mock withholds its second speech notification until Groundfly has revoked the old preview. The test reads the external field while it should still be empty, expects one automatic edit and verifies the revised title in the app’s own preview. Offline playback is accelerated, so **its log times do not measure live latency**.

[Windows candidate before the last F8 changes](https://github.com/Wimen/groundfly/actions/runs/49884032228/job/153727028520) · [Edge and Notepad regression](https://github.com/Wimen/groundfly/actions/runs/49884032228/job/153727028149)

The [live workflow](../.github/workflows/compare.yml) offers `redirect-quiet` and `redirect-ambient` on main. It uses a real Qwen connection, paced synthetic audio and a controlled practice window. These cases require billing consent and keep recording off. The scenarios use the same source clips. The [0.1.0 ambient run](https://github.com/Wimen/groundfly/actions/runs/49970500890) verified a single revised title with live Qwen. The [verification log](validation.md#040-preview5) distinguishes the Windows candidate from the final cross-compiled test package. The earlier [four-turn recordings](qwen-continuation.md) are from preview 4.
