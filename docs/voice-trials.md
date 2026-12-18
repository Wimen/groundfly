# Running Qwen and MOSS trials on Windows

> **Earlier engineering notes.** For the 0.2.0 voice app, see the [current architecture](architecture.md) and [validation record](validation.md#current-windows-build).

[Windows validation](validation.md) · [Scenarios](validation.md#optional-live-checks) · [Architecture](architecture.md#realtime-adapters)

The desktop app uses Qwen. MOSS-Live 1.1 is available only in development comparisons. The [release recordings](validation.md#voice-on-windows) use Qwen, synthetic Mandarin speech and isolated test windows.

## Choose a test

Use [Windows validation](../.github/workflows/windows.yml) for offline rehearsals. It does not require provider credentials. Live jobs are manual, run on `main` and require billing consent. Check the selected account and region before running one.

| Test | Workflow settings |
| --- | --- |
| Verify a spoken app launch | [Model comparison](../.github/workflows/compare.yml) with `provider=qwen`, `scenario=launch`, `qwen_vad=shipping` and recording off. |
| Test a typed goal on a changing form | Select Qwen and [`window-task`](validation.md#optional-live-qwen-window-probe). Keep the detector at its default and recording off. The form updates its own controls. |
| Record a release scenario | Select Qwen and `draft` for four Notepad edits or `handoff` for the board and Notepad. Enable `record_fixture`. |
| Play a complete game | Select Qwen with [`gomoku-match`](validation.md#one-invitation-on-the-public-board). Enable recording for the board segment. Choose `gomoku-existing` for a second, already open board or `gomoku-voice` for pause, resume and stop. |
| Interrupt a pending edit | Use Qwen with `redirect-quiet` or `redirect-ambient`. Keep the shipping detector and recording off. See [interruption tests](microphone-interruptions.md). |
| Compare adapters | Select `both` for a shared scenario such as `meeting`. The two providers run in sequence. The second can run even if the first fails. |
| Check one Qwen model or region | Use [Live voice check](../.github/workflows/voice.yml) to select the region, model and test case. |

The comparison workflow uses the Beijing Qwen endpoint and the `DASHSCOPE_API_KEY` repository secret. A dedicated `DASHSCOPE_BASE_URL` is optional for standard Qwen sessions. MOSS uses `MOSS_API_KEY`. The `dual` scenario needs the dedicated DashScope endpoint and key for decision review, including on a MOSS run.

## Speech detection

Qwen 3.8 desktop conversations request `semantic_vad_ec` with 680 ms of end silence. Select `shipping` to reproduce that configuration. Only Qwen `meeting`, `direct`, `pause`, `redirect` and `repeat` support changing the detector for a comparison. The [configuration](../src/Groundfly.Core/DesktopPlanner.cs) maps `semantic` to `semantic_vad`, `semantic_ec` to the service's default EC timing and `server` to `server_vad`. The setting applies to that test run.

## Read the logs

For voice tests, save one UTF-8 job log per file, retaining timestamps and sequence numbers. Run the [comparison script](../scripts/compare_trials.py) from the repository root. For a typed window task, read the per-image and receipt times in the job log directly.

~~~sh
python scripts/compare_trials.py handoff.log draft.log
~~~

The report identifies files by input order and skips the offline rehearsal. Compare runs of the same scenario, detector, provider and recording setting. Keep failed attempts alongside successes. A missing measurement stays null. Reported token usage may be incomplete.

- **Proposal** ends when the client has the complete tool request. An early outline can appear before speech ends.
- **Preview** ends when the marker or proposed operation becomes visible.
- **Readback** ends when Windows verifies the actual result. A marker alone has no edit to verify.
- **Correction** measures withdrawal from the start of the replacement clip and separately from its first audible block.

The first three clocks start at the unpadded end of speech. A send timestamp cannot establish which pixels the model used. [Four-turn measurements](desktop-editing.md#compare-four-turn-sessions) include replay timing limits. Tests omit human reaction time and physical microphone capture.

The recorder combines the designated test surfaces and overlay at their measured positions. A normal desktop session shares all displays. The [release results](validation.md#voice-on-windows) link to recordings retained in this repository.
