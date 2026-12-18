# Desktop editing checks

The published app accepts voice requests. The Windows validation job launches that exact binary with no arguments. Its separate `--wing-smoke` driver checks the wing, setup and microphone permission paths.

[Windows validation with LibreOffice 26.8.3](https://github.com/Wimen/groundfly/actions/runs/50223981438) passed the Writer and Calc checks on disposable documents. Microsoft Word and Excel still need a separate run.

The deterministic tests below use a separate command bar built only for development. They test local action delivery, handoff and readback on live applications. They do not measure speech recognition or model quality. The driver launches only the test host beside it, gives it a disposable profile and deletes that profile after the run. A published build rejects `--typed-fixture`.

Run these tests on a disposable hosted Windows validation worker. They send real mouse and keyboard input. No API keys, clipboard access, Office macros or Office automation APIs are needed.

## Notepad

The regular Windows validation script runs `--floating`. The test corrects a pending title, verifies the text and requests an automatic append. Pointer movement must stop it before dispatch. The simulated user clicks Notepad and types a room name. A new, confirmed Home command must put the caret at the beginning without changing the user's text. The test reads the editor through UI Automation and checks the native selection. The next window switch requires review because Windows cannot verify the effect of Home in every app. A later unambiguous switch can proceed after preview. Both must preserve the document.

## LibreOffice Writer and Calc

Run the following command in a separate `Windows validation` job with .NET 10. The machine needs a Windows x64 LibreOffice installation in Program Files or a single administrative extraction under `$env:RUNNER_TEMP\GroundflyOffice`. The test requires both Writer and Calc. It fails if either cannot be exercised.

```powershell
./scripts/test-office.ps1
```

The script builds the test project and runs `--fixture-office`. Each application uses a fresh profile and a generated file with no existing formatting. The simulated user selects text in Writer or focuses A1 in Calc, enters `按键 ctrl+b` in the test command bar, confirms it and saves the test document. Groundfly issues the formatting shortcut once. The harness inspects the saved OpenDocument XML independently.

| Application | Required evidence |
| --- | --- |
| Writer | The complete original title is bold and all its characters remain intact. |
| Calc | A1 is bold. B1 remains plain. Both original values survive. |

A key delivery notice alone cannot pass the checks. Microsoft Office compatibility requires a separate trial.

## Manual voice check in Microsoft Office

In a new Word document, type a short heading above a second line and select only the heading. Open the published Groundfly app and start voice collaboration from the wing. Complete setup and approve microphone access if prompted. Ask Groundfly to make the selected text bold and confirm any preview. Check that only the heading is bold. Save the test copy yourself, reopen it and verify both lines.

Repeat in a new Excel workbook with values in A1 and B1, selecting only A1. Record the application version, what Groundfly heard, the proposed action and whether focus, selection and formatting survived. Keep personal documents off the desktop during the trial.
