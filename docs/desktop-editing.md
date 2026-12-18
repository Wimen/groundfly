# Continue a note without retyping it

> **Earlier engineering notes.** For the 0.2.0 voice app, see the [current architecture](architecture.md) and [validation record](validation.md#current-windows-build).

[Setup](../README.md#get-started) · [中文说明](../README.zh-CN.md) · [Windows checks](validation.md) · [Window focus](windows-automation.md#what-happens-when-the-active-app-changes)

[Watch the continuous session](v0.1.0/Notepad-Native.mp4) · [1080p with Mandarin captions](v0.1.0/Notepad.mp4) · [Per-turn results and limits](validation.md#voice-on-windows)

## Try one document

Open an empty classic Notepad window. Click the wing and enter one instruction at a time. Keep the same bar open. The text commands run locally. For voice, click the microphone. Allow desktop collaboration on first use and wait for the listening indicator. Wait for the previous line to appear before asking for the next change.

| Action | Type in the floating bar | Spoken test input | Expected document after the edit |
| --- | --- | --- | --- |
| Write a heading | `输入 项目复盘` | 请帮我输入项目复盘。 | 项目复盘 |
| Add a line | `另起一行 周五下午开会` | 请帮我换行，输入周五下午开会。 | 项目复盘<br>周五下午开会 |
| Correct the time | `上一句改成 周四上午开会` | 把第二行的内容改成周四上午开会。 | 项目复盘<br>周四上午开会 |
| Extend the line | `追加 请准时参加` | 现在请在末尾追加请准时参加。 | 项目复盘<br>周四上午开会请准时参加 |

The test asks for literal text. To include punctuation locally, type `追加 ，请准时参加。` instead for the last step. “上一句” means the last segment Groundfly wrote, including an appended suffix. Groundfly does not address arbitrary sentences or line numbers in an existing document.

## How a continuation is resolved

1. The model can propose `type` for an empty field or one of `new_line`, `append` and `replace_last` for the last verified edit. A continuation must stand alone and accepts only a literal. [The decoder](../src/Groundfly.Core/DesktopCommand.cs) rejects coordinates, target names and additional steps on a continuation. A local request reaches the same Windows executor.
2. [Editor lookup](../src/Groundfly.Windows/DesktopEditing.cs) counts eligible editors before testing emptiness. When a form has two writable fields, filling the first does not make the second an implicit destination. A labelled request must identify one editor. A missing label can offer a single alternative for manual review.
3. A successful readback creates one in-memory [draft](../src/Groundfly.Core/TextDraft.cs) for that bar. It holds the generated text and the beginning of the last segment. Limits are 256 UTF-16 units per segment and 2,048 for the document, including line breaks. No history of other documents is collected.
4. Each subsequent write rechecks the process, window, geometry, automation identity, exact text and method. An app switch, lost editor or detected text mismatch retires the draft. Restoring the same content after a rejected continuation does not restore permission. A withdrawn preview or an identical replacement leaves the verified draft intact.
5. For a supported [native editor](../src/Groundfly.Windows/ClassicEdit.cs) the caret must still be at the end and there must be no selection. Windows receives only the suffix change. Native offsets can count a CRLF as one or two units. Groundfly verifies the resulting text and collapsed selection. It never retries an uncertain delivery.

A missing Windows reply does not trigger a second write. If the native control may have timed out, Groundfly checks its identity, focus, complete text, caret and undo state again. Only the expected result can complete the turn. [Two delayed-reply cases](../tests/Groundfly.Windows.Tests/NativeEditingTests.cs) cover a control that wrote the text and one that ignored it.

**Scope.** A writable UI Automation `ValuePattern` field can support appending and correcting the last segment by setting the full verified value. It cannot guarantee native undo or selection behavior. New lines require a compatible native multiline editor. The system Rich Edit fixture runs in explicit plain-text mode. Installed versions of Windows 11 Notepad may expose different controls or rich-text modes. Each must pass its own capability checks. This feature has no Word object model integration.

**Limits.** A user edit that happens and is undone between observations may be invisible. Applications can also reuse an automation peer. A new input timestamp during a live request can trigger review even if the pointer only moved slightly. Stop sharing before doing unrelated work.

## What moves on screen

The blue pointer can move to a verified insertion point. The red stop control should stay under the user's pointer as the next edit appears. On a short left-aligned draft, [the bar](../src/Groundfly.Windows/BarPlacement.cs) protects the existing lines, the proposed suffix and the nearby pointer. For an uncertain caret, a complex layout or overlapping text, it takes more space to keep the edit visible. These bounds are used only for presentation.

<p><img src="layout-preview.png" alt="A short edit proposal in the wide bar." width="460"> &nbsp; <img src="layout-preview-narrow.png" alt="The same proposal wraps beside a stable stop control." width="305"></p>

A live session ends if microphone callbacks stop. A quiet room is fine. A missing device callback brings the user back to the wing with an input-device hint. The command bar still accepts local text.

<p><img src="dock-retry.png" alt="Voice session ended. Use the microphone to retry." width="192"> &nbsp; <img src="dock-microphone.png" alt="Check the microphone input device." width="192"> &nbsp; <img src="compact-review.png" alt="Review the text in the compact composer." width="320"></p>

## Reproduce the check

The [draft scenario](../tests/Groundfly.Windows.Tests/NotepadDraft.cs) uses one bar and an actual unsaved Notepad document in a new process on a GitHub-hosted Windows machine. It requires four correct actions, one dispatch per action and zero approvals. After each change a separate lookup checks the native child, UI Automation identity, exact document, selection and foreground. The next utterance waits for the receipt and independent check.

[The exchange](../tests/Groundfly.Windows.Tests/VerifiedExchange.cs) checks all four synthetic WAV hashes, each PCM block and each uploaded client image. It rejects different live proposals before they can reach Windows. Only the offline rehearsal generates scripted tool arguments. A live run receives the provider's own answer. Test images contain only the verified document client. Normal desktop sharing sends the entire approved desktop.

- The Windows workflow runs the hosted rehearsal with no cloud key, plus [native controls](../tests/Groundfly.Windows.Tests/NativeEditingTests.cs), [two WPF fields](../tests/Groundfly.Windows.Tests/EditorGuardTests.cs) and [foreground changes](../tests/Groundfly.Windows.Tests/ForegroundGuardTests.cs).
- The optional [model comparison](../.github/workflows/compare.yml) uses `scenario=draft`, `provider=qwen` and the shipping detector on `main`. It requires the billing opt-in and `DASHSCOPE_API_KEY`. The live test starts only after the rehearsal passes. Recordings are kept only after verification.

### Compare four-turn sessions

Save the raw job logs from the draft and handoff jobs as UTF-8. Use the job containing the live connection, with its timestamps and sequence numbers. Run `python scripts/compare_trials.py handoff.log draft.log`. The report ignores the preceding rehearsal and does not echo request text, file paths or other raw log lines.

The per-turn report keeps maximum block deviation from the replay clock at capture (`capture_slip_ms`) and, for newer traces, just before transport (`transport_slip_ms`). Either a block deviation over 240 ms or a final deviation over 120 ms invalidates a timing comparison.

For each turn `proposal_ms` ends at the complete tool proposal and `preview_ms` ends at the on-screen preview or arrow. `dispatch_ms` and `readback_ms` exist only for actual input. These clocks share a starting point at the unpadded end of that speech segment. `after_receipt_ms` measures from sending the tool result to the test observing the completed turn, including any requested summary. It excludes the extra foreground and document check before starting the next clip.

Compare like scenarios and separate recorded runs from unrecorded ones. `reported_tokens` adds usage fields in the received responses. It cannot establish a bill or a permanent free quota.
