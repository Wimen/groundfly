# Validation guide

[README](../README.md) · [Architecture](architecture.md) · [Windows workflow](../.github/workflows/windows.yml)

## Preview 0.1.0 · December 15, 2026

The [Windows build](https://github.com/Wimen/groundfly/actions/runs/49523320962) at [06e287e](https://github.com/Wimen/groundfly/commit/06e287ea8c891b461816039f07dd73b4eed96556) passed the core checks, launcher, standalone meeting-note window, chart, WinForms and Notepad tests. An [independent build of the same source](https://github.com/Wimen/groundfly/actions/runs/49522745749) produced the same executable digest.

`Groundfly.exe` SHA-256 is `4c81931a1693a7e683c538e4f136fc5246970bacd73efbe3bb36564ac21687ba`.

Selected runs used synthetic inputs with Qwen 3.8 Omni Flash Realtime in the Beijing region. The following observations are single measurements on hosted Windows runners. They are sensitive to network latency and model behavior.

| Check | What the test observed |
| --- | --- |
| [Visual target](https://github.com/Wimen/groundfly/actions/runs/49521548809) | The model read an unpredictable button label from a JPEG. The connection lasted 2.8 s. A separate application confirmed the correct click 4.45 s after starting the request. |
| [Meeting note](https://github.com/Wimen/groundfly/actions/runs/49522744532) | Four window frames and one synthetic utterance. First visible preview 1.71 s after the last spoken input block. The editor reported both the new subject and the checkbox change after 4.22 s. The app then rendered the expected result when the test invoked Preview locally. |
| [Spoken correction](https://github.com/Wimen/groundfly/actions/runs/49523300323) | New voice input revoked a pending write after 171 ms. The model returned a revised plan. The external app received exactly one write, with the revised title. The 171 ms interval measures local revocation, not time to understand a sentence. |
| [Chart correction](https://github.com/Wimen/groundfly/actions/runs/49516144747) | A corrected request revoked the orange preview after 143 ms. Only the blue bar chart was committed. |
| [Typed two-step plan](https://github.com/Wimen/groundfly/actions/runs/49517064296) | An earlier two-step test confirmed the text in a single empty field and the checkbox change in a WinForms process. The test used the unique field directly. The current product asks for manual review if the proposed field label does not match. |

Earlier live trials exposed [a missing second proposal](https://github.com/Wimen/groundfly/actions/runs/49514949234), [an unusable typed plan](https://github.com/Wimen/groundfly/actions/runs/49516573156) and [an unclassified provider error](https://github.com/Wimen/groundfly/actions/runs/49518863674). Subsequent trials passed after changes to prompting, plan structure and the timing of screen updates. The precise cause of the provider error is unknown. No microphone hardware or private user documents were used.

The image below comes from the corresponding **offline** packaged-app replay. The displayed title reflects only the corrected request.

![Meeting note after spoken correction](revised.jpg)

## What runs without cloud access

The normal build has no DashScope credentials and never opens a microphone. Run `./scripts/test-windows.ps1` on a Windows x64 desktop using PowerShell 7 and the .NET 10 SDK. Keep the desktop available to the isolated test windows while they run.

| Suite | Evidence |
| --- | --- |
| Groundfly.Tests | Grammar, constrained plans, endpoint validation, turn and call IDs, tool receipts, interruption, protocol failures and capture cancellation. Runs on Linux as well. |
| --offline | Synthetic Mandarin audio and a rendered WPF chart with scripted model replies. Checks chart state and rendered orange pixels. |
| --correction | Two utterances on a simulated connection. Checks the first preview is revoked before it clicks, then verifies only blue bars are committed. |
| --desktop | Starts a separate test-owned WinForms process. Exercises the window picker, screenshot review, named controls, invalid targets, multiple confirmations, navigation keys and a randomized button. |
| --practice | Starts the distributed app's practice window as a separate process. Replays a synthetic meeting request, checks the edit and checkbox state, and invokes Preview locally to verify rendered text and agenda visibility. |
| --redirect | Revoke a pending text entry on a second utterance and verify the external app only displayed the corrected title. |
| --notepad | GitHub-hosted Windows runner only. Opens a fresh unsaved Notepad document and checks literal Unicode input independently through accessibility APIs. |
| Packaged executable | Starts and closes the default launcher, starts the x64 binary with --smoke-test, verifies the WPF chart behavior, saves test-only images and checks that its SHA-256 did not change. |

## Optional live tests

The [manual live workflow](../.github/workflows/voice.yml) only runs from main when explicitly authorized. Configure the repository secret `DASHSCOPE_API_KEY` and the repository variable `DASHSCOPE_BASE_URL` with the console Base URL for the same region. Choose the intended model and region. No workspace ID is required. Each manual run performs its offline checks first, then opens at most one 14-second live connection. An offline failure prevents that live call. API charges may apply.

| Scenario | Input and assertion |
| --- | --- |
| chart | Synthetic request for orange bars, one chart image, two edits and a checked tool receipt. |
| correction | A second spoken request arrives during the orange preview. Only the corrected blue bar chart may be committed. |
| desktop-text | A typed request plus the isolated WinForms image. Confirm the exact proposed text and checkbox and check the target application's state after each edit. |
| practice | One continuous desktop connection with synthetic audio and changing meeting-note images. Verify the two real control changes and the tool receipt. The independent Preview check happens after disconnecting. |
| redirect | Start a second spoken title during the first preview. Require a cancellation receipt, exactly one change and independent verification of the revised title in the other process. |
| vision | A generic request identifies the only blue button. Its randomly assigned four digits exist only in the image sent to Qwen. Require the exact visible label, then confirm the test button and verify its effect. |

The test harness never uploads a user's microphone, files or full desktop. Test-owned screenshots are limited to synthetic windows. Diagnostic output uses fixed event names, counts, time stamps, error categories and an allowlist of schema field names. It excludes raw model text, argument values, secrets, provider messages and endpoint names.

The five audio files are synthetic test fixtures. Mandarin speech was generated offline with [MeloTTS](https://huggingface.co/csukuangfj/vits-melo-tts-zh_en) through sherpa-onnx and resampled to 16 kHz mono PCM. Their SHA-256 digests are checked before playback. They are not included in Groundfly.exe.

## Manual acceptance on a Windows PC

Check the global shortcut and microphone input on the intended machine. Compare a high-DPI monitor with a standard one if available. Check the window preview before consenting. Cancel a proposed edit, move the target window, and switch to a different application. Verify the original control remains unchanged in each case. Test microphone permissions, acoustic noise, and app-specific UI Automation support separately. Cloud-hosted synthetic tests cannot measure these factors.

## Private preview archives

Leave the two optional numeric IDs blank to build and test the current revision. To keep a previously verified package beyond artifact expiry, the Windows workflow can attach an existing successful run to a matching private preview draft. Supply both the source run ID and the existing draft release ID. This manual path checks the repository, workflow, commit, ZIP digest, expected file names and executable checksum. It does not check out or run the archive. It cannot publish a release or replace an existing asset. Only this explicit attachment job requests write access to releases. Normal push builds retain read-only permissions.
