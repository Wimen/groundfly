# Validation guide

[README](../README.md) · [Architecture](architecture.md) · [Windows workflow](../.github/workflows/windows.yml)

## What runs without cloud access

The normal build has no DashScope credentials and never opens a microphone. Run `./scripts/test-windows.ps1` on a Windows x64 desktop using PowerShell 7 and the .NET 10 SDK. Keep the desktop available to the isolated test windows while they run.

| Suite | Evidence |
| --- | --- |
| Groundfly.Tests | Grammar, constrained plans, endpoint validation, turn and call IDs, tool receipts, interruption, protocol failures and capture cancellation. Runs on Linux as well. |
| --offline | Synthetic Mandarin audio and a rendered WPF chart with scripted model replies. Checks chart state and rendered orange pixels. |
| --correction | Two utterances on a simulated connection. Checks the first preview is revoked before it clicks, then verifies only blue bars are committed. |
| --desktop | Starts a separate test-owned WinForms process. Exercises the window picker, screenshot review, named controls, invalid targets, multiple confirmations, navigation keys and a randomized button. |
| --practice | Starts the distributed app's practice window as a separate process. Replays a synthetic meeting request, checks the edit and checkbox state, and invokes Preview locally to verify rendered text and agenda visibility. |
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
