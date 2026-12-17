# Comparing realtime models on Windows

The rebuilt 0.1.0 desktop app uses Qwen only. MOSS remains available in the [comparison workflow](../.github/workflows/compare.yml). The [key selector](dock-setup-moss.png), [review settings](settings-moss-review.png) and [review confirmation](share-moss-review.png) illustrate earlier builds.

**Use Qwen3.8-Omni Flash Realtime for the meeting demo.** It showed the first valid edit preview in 1.34–1.38 seconds in three earlier paired trials. MOSS-Live 1.1 took 3.98–6.97 seconds. MOSS remains useful for continuous video and corrections. In the two-correction test, only MOSS completed the final edit.

[The Windows voice recording](Groundfly-Qwen-Windows.mp4) and [its eight Qwen tests](qwen-desktop.md) include the short automatic preview and a real Windows text editor. See [twenty additional Qwen trials](qwen-corrections.md) for changes to speech detection and corrections. The historical paired trials below use a different approval policy.

[Fourth preview results](qwen-continuation.md) use the current Qwen desktop path and include the unsuccessful runs. The MOSS results here describe earlier sessions.

## What the clocks measure

A Windows runner played synthetic Mandarin speech to Groundfly. In the meeting task the harness approved each edit after at least 850 ms of preview. It verified a title and checkbox in a separate application, then opened that application's preview to check the rendered result.

Times are milliseconds from the end of the relevant speech clip, excluding trailing padding. An **early outline** had to mark the correct field for at least 150 ms. **Preview** records the first valid proposed edit shown on screen. Optional review could still be running. **Readback** records verification of the last requested edit, before the separate rendering check.

The logs predate separate timers for confirmation availability and native dispatch. Both remain unknown. These tests exclude physical microphones and human reaction time.

## Earlier paired meeting trials

Each row used one machine, one client revision and the same 3.820-second clip for both providers. Qwen ran first. All six attempts passed. Times show first preview / final readback.

| Run and client | Bailian review | Qwen | MOSS |
| --- | --- | --- | --- |
| [49719704449 · bbae946](https://github.com/Wimen/groundfly/actions/runs/49719704449) | On | 1,377 / 4,976 | 3,979 / 8,260 |
| [49721024130 · 4d2026a](https://github.com/Wimen/groundfly/actions/runs/49721024130) | Off | 1,338 / 3,876 | 6,965 / 9,622 |
| [49722297065 · 12dd852](https://github.com/Wimen/groundfly/actions/runs/49722297065) | On | 1,347 / 5,038 | 6,037 / 9,734 |

The [raw timings](https://github.com/Wimen/groundfly/blob/ca18cf2f47160e06894b734f80dc455f691186d7/docs/meeting-timings.csv) show where the final pair diverged. After preview, both edits took 3,691 ms for Qwen and 3,697 ms for MOSS. Almost the entire gap appeared before preview. Provider order, transport and client changes limit causal conclusions.

## December 16, 2026 follow-up

The 15 job logs contain **17 provider attempts, 11 verified and 6 failed**. MOSS completed 10 of 15 attempts and Qwen completed 1 of 2. Counts include a connection refusal and exclude offline replays. Only two jobs tested both providers, so the totals cannot establish relative reliability.

| Scenario | Qwen verified / attempted | MOSS verified / attempted | Observed failures |
| --- | --- | --- | --- |
| Meeting without extra review | — | 6 / 10 | Three timeouts and one connection refusal |
| Meeting with extra review | — | 1 / 1 | None |
| One spoken correction | — | 1 / 2 | Unexpected initial proposal |
| Two spoken corrections | 0 / 1 | 1 / 1 | Qwen returned no replacement tool call |
| Blue target changed | 1 / 1 | 1 / 1 | None |

### MOSS meeting runs

The [first unreviewed run](https://github.com/Wimen/groundfly/actions/runs/49733701784) reached preview / readback in 3,964 / 6,229 ms. The [recorded run](https://github.com/Wimen/groundfly/actions/runs/49734761555) took 4,488 / 7,063 ms. Its tool proposal arrived at 4,440 ms, leaving 48 ms for local processing to preview. The logs cannot separate network time from inference.

A separate [reviewed run](https://github.com/Wimen/groundfly/actions/runs/49734007013) took 4,028 / 7,562 ms. Bailian checked the two edits and made two further checks around the sample application's preview button. These runs used different conditions, so their differences cannot establish a version speedup.

The other eight attempts used local approval without extra review. Compare each short-prompt variant against `concise` to isolate the intended setting change. Successful cells show preview / readback in ms.

| Requested profile | Prompt, turn preset, tool mode | First attempt | Second attempt |
| --- | --- | --- | --- |
| shipping | Standard, eager, async effect | [5,616 / 7,860](https://github.com/Wimen/groundfly/actions/runs/49739535473) | [Unbound tool, timeout](https://github.com/Wimen/groundfly/actions/runs/49740568644) |
| concise | Short, eager, async effect | [Title only, timeout](https://github.com/Wimen/groundfly/actions/runs/49739539091) | [Unbound tool, timeout](https://github.com/Wimen/groundfly/actions/runs/49740564847) |
| normal | Short, normal, async effect | [5,061 / 7,346](https://github.com/Wimen/groundfly/actions/runs/49739928758) | [4,831 / 7,049](https://github.com/Wimen/groundfly/actions/runs/49741051794) |
| sync | Short, eager, synchronous | [5,157 / 7,338](https://github.com/Wimen/groundfly/actions/runs/49739933298) | [Connection refused](https://github.com/Wimen/groundfly/actions/runs/49741047703) |

Seven of ten meetings without extra review reached a correct preview. Across those seven the median outline appeared 762 ms before speech ended and the median preview appeared 5,061 ms afterward. Median final readback was 7,200.5 ms across six completions.

The partial run reached preview at 9,179 ms and verified only the title. Twice the client rejected a tool it could not tie to the active request. Two successful trials with `normal` are too few to justify changing the default.

### Corrections and moving targets

In the [first single-correction run](https://github.com/Wimen/groundfly/actions/runs/49734010729), MOSS proposed guidance instead of text entry. The fixture rejected it with zero approvals and zero verified edits. In the [next run](https://github.com/Wimen/groundfly/actions/runs/49734765338), local permission ended 174 ms after the correction clip began. The old preview disappeared at 183 ms. The replacement appeared 3,662 ms after that clip ended and the new title was verified at 4,788 ms.

The [two-correction run](https://github.com/Wimen/groundfly/actions/runs/49737537089) measured permission withdrawal from each replacement clip's start and recovery from its end. Qwen withdrew permission in 164 ms, left the field blank and returned no tool call for the correction. MOSS withdrew permission in 171 and 168 ms, recovered in 4,024 and 3,786 ms and verified only the final title at 4,916 ms.

In the [target switch](https://github.com/Wimen/groundfly/actions/runs/49737532942), the original button stayed visible as a gray decoy. Both providers correctly marked the new blue target, Qwen at 1,856 ms and MOSS at 4,198 ms. Neither clicked.

## Why MOSS testing stopped

The [last connection attempt](https://github.com/Wimen/groundfly/actions/runs/49741047703) returned `BillingOrLimit` before the requested `sync` profile could run. The adapter groups HTTP 402 and 429 under this category. The log cannot distinguish payment, quota, concurrency or rate limits. No further MOSS sessions were started. The second normal-preset session was already running and finished afterward.

Nine of the 15 MOSS attempts yielded final usage receipts in these logs. Those receipts reported 7.520 seconds of audio, 121.259 seconds of video and zero web searches. Missing receipts leave the total cost and cost per verified task unknown. The elapsed socket timer includes connection setup.

## Reproduce the counts

Save one comparison job log per file. Run `python scripts/compare_trials.py first.log second.log` and match each source number to the input order. The parser ignores offline replays. It groups results by task, provider, Qwen speech detector and MOSS study. Missing settings form their own group. When the client reports matched replies, the parser distinguishes empty responses, text without a tool and invalid proposals. Delayed transport packets alone cannot establish a missing operation. A verified edit task requires every expected preview and readback plus the final scenario check. New numbered logs also require a successful provider exit marker. Missing times stay null.
