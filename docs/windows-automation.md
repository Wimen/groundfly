# Opening apps and switching windows

> **Earlier engineering notes.** For the 0.1.0 voice app, see the [current architecture](architecture.md) and [validation record](validation.md#current-windows-build).

[Architecture](architecture.md) · [Windows tests](validation.md) · [中文使用说明](../README.zh-CN.md)

Use `open browser` to start a supported browser or bring an existing instance forward. Use `switch to Edge` to find an existing window. Once the destination is in front, give the next instruction. The [three-request voice check](validation.md#opening-apps-by-voice) covers opening the default browser, opening Notepad and writing a title.

## Windows text size

Try `increase Windows text size`, `decrease Windows text size` or `set Windows text size to 125%` in the bar. These explicit [local requests](../src/Groundfly.Core/TextSizeRequest.cs) need no provider key. A live Qwen desktop session can also propose the single `text_size` operation. This ends microphone capture and opens a local review. The optional reviewer and guidance-only mode do not authorize that handoff.

1. Groundfly opens **Settings → Accessibility → Text size** through the Windows Settings URI. It checks the Settings process, visible text-size slider and matching Apply button. Pending or ambiguous changes stop the operation.
2. The [floating prompt](../src/Groundfly.Windows/DesktopTextSize.cs) shows the current and requested percentages. Press **Esc** to dismiss it without moving the slider. Only a deliberate click on **Apply** proceeds, even in automatic preview mode.
3. The [Windows adapter](../src/Groundfly.Windows/SystemTextSize.cs) checks the same controls again, sets the slider through UI Automation and invokes the system Apply button once. It reads back both the slider and Windows' stored text scale. Groundfly never writes the registry. An uncertain result prompts you to inspect Settings.

If Windows opens Settings but does not expose the text-size controls, the bar shows which way to drag the slider. This can happen if Settings is running with higher privileges. Use the Windows slider and its own **Apply** button, or press **Esc** to close the instructions. Groundfly does not request elevation or send a click in this state.

The range is 100–150%. A relative adjustment is ten percentage points, with a minimum of 100%. Windows may redraw applications briefly. The setting affects the whole user account. After a verified change, choose [Restore](text-size-restore.png) to return to the previous supported percentage. The offer belongs to that result only. If you move the slider yourself first, Groundfly leaves your new preview intact. Once you dismiss the bar, enter the original percentage to restore it. Browser zoom, monitor scaling and font sizes inside documents are separate.

## What happens when the active app changes

1. **Follow the user.** The [floating control](../src/Groundfly.Windows/DesktopHost.cs) opens over the foreground app. A live desktop share listens for foreground events and checks the active window every 100 ms as a fallback. [DesktopFocus](../src/Groundfly.Windows/DesktopFocus.cs) retires the old preview and its control vocabulary. An individual window share cannot expand into a desktop share.
2. **Find an open app.** A complete local request or a single model step can name an app. [WindowCatalog](../src/Groundfly.Windows/WindowCatalog.cs) enumerates eligible windows on demand. Names such as 记事本, Edge, Word or Excel have app and window-class checks. Multiple matches open a local picker. The list stays out of tool results. Visible titles elsewhere on the desktop can still appear in shared pixels.
3. **Resolve the destination.** With a single match, a local command from the active bar or a Qwen desktop proposal in preview mode can switch after a short cancellable delay. During desktop sharing, the user can leave the original app in front. [DesktopSwitch](../src/Groundfly.Windows/DesktopSwitch.cs) checks whether it still holds focus, whether new input occurred since speech began and whether the destination is still unique before sending one activation request. This check also applies when the bar itself owns keyboard focus. If another matching window appears during preview, no automatic activation is issued. [The Windows test](../tests/Groundfly.Windows.Tests/WindowCatalogTests.cs) also checks that an explicit user selection and confirmation still work. A manual request or an ambiguous name needs confirmation. A stale press, an edited request or a cancelled turn cannot confirm another proposal. Guidance-only mode rejects switching.
4. **Verify the result.** The client rechecks the handle, PID, process creation time and availability. It restores a minimized target when appropriate and verifies the actual foreground. If Windows refuses activation, Groundfly prompts the user to select the app on the taskbar. A missing or unverified destination stops the sequence. This action cannot launch executables, start a shell or change virtual desktops.

## Opening an application

[Windows MCP](https://github.com/CursorTouch/Windows-MCP/blob/b4733e65edf49b401cb3dd507e6a8ef1daa4284d/src/windows_mcp/desktop/service.py#L501-L570) looks up installed apps in the Start menu and [checks the foreground after launch](https://github.com/CursorTouch/Windows-MCP/blob/b4733e65edf49b401cb3dd507e6a8ef1daa4284d/src/windows_mcp/desktop/service.py#L712-L768). Groundfly implements these ideas locally. It does not require an MCP server.

A complete typed request or a single `open_app` proposal names an application. A separate `switch` request can only activate an existing window. Neither accepts a path, URL, command-line arguments or a second step. The guidance-only tool schema excludes app launch.

| Request | Local resolution |
| --- | --- |
| `open browser` | [BrowserLaunch](../src/Groundfly.Windows/BrowserLaunch.cs) prefers the Windows HTTPS association among recognized Edge, Chrome and Firefox installations. If that association is unsupported, the first recognized installation wins in that order. A new browser opens at `about:blank`. |
| Notepad, Calculator, Paint or File Explorer | [InstalledApps](../src/Groundfly.Windows/InstalledApps.cs) checks known Windows paths or package identities. |
| Word, Excel or PowerPoint | Check common local Office paths, then try an exact Start menu entry. Office sign-in and first-run dialogs can block the foreground check. |
| Other installed applications | Look up an exact display name in AppsFolder or the Start menu. A unique supported package or a local program under Program Files can be offered for confirmation. Links with arguments, ambiguous names and many per-user installs are unsupported. |

[DesktopSwitch](../src/Groundfly.Windows/DesktopSwitch.cs) prefers an existing matching window. More than one match opens a picker. Immediately before a launch it checks the installation again and verifies that no matching window appeared during preview. For supported applications, a change in unrelated pixels during the countdown cannot redirect a named launch. A different turn, local revision, foreground, title, user input or expired observation can still stop it. Coordinate and control operations retain their own image checks.

After dispatch, [WindowCatalog](../src/Groundfly.Windows/WindowCatalog.cs) requires a matching foreground window. If Windows refuses activation or a first-run dialog appears, check the taskbar before trying again. The client never automatically retries an uncertain launch. The next request uses fresh context from the new foreground app.

## Why a button name is insufficient

A menu and the window behind it can both say “保存”. [ControlReader](../src/Groundfly.Windows/ControlReader.cs) reads a bounded UI Automation tree. [ControlSnapshot](../src/Groundfly.Windows/ControlSnapshot.cs) ranks the active layer and preserves the container, control identity, client origin and DPI. It keeps separate budgets for spoken names and rectangles used to place labels. The local vocabulary excludes password subtrees and editable values. The client does not upload the table.

“第二个保存” can produce a read-only mark when the list is complete and the reading order is unambiguous. “换成上面那个” rechecks the original mark before using the closest valid row. The reference lasts up to twelve seconds. A separate modal window blocks the owner, even when both belong to one process. Writes always query the target again.

For “弹窗里的第二个保存”, the reader asks Windows to skip background controls that cannot contain a dialog. It collects the visible candidates inside the popup and considers a button with its template text one control. Each ordinal or adjacent request and its recheck use the same scope. The [crowded-window check](../tests/Groundfly.Windows.Tests/ControlSnapshotTests.cs) puts 200 buttons behind a popup containing visible, disabled and hidden duplicates.

An accessibility event wakes a pending lookup. The event cannot authorize input. When an app emits no events, a bounded timer permits a fresh read. An uncertain result stops the plan. A partial keyboard gesture releases only keys the client actually pressed.

## Display layout and focus

[Layout checks](../tests/Groundfly.Windows.Tests/ScreenCaptureTests.cs) cover a display to the left, a gap between screens and a changed monitor identity or rectangle even if the bounding box stays the same. [Capture](../src/Groundfly.Windows/DesktopScreen.cs) rechecks geometry before and after copying pixels. A bare model coordinate is for a read-only mark. A [stone](../src/Groundfly.Windows/BoardMove.cs) requires the same recognized board, foreground browser, target at the pixel and a fresh occupancy check. This coverage still leaves actual multi-display hardware to test.

Groundfly binds client-only [frames](../src/Groundfly.Windows/WindowFrame.cs) to physical client bounds, DPI and process identity. It checks for an active interactive session and a usable input surface before dispatch. A capture failure stops that request. It never expands a window-only share to the desktop.

During a desktop share, Windows can briefly report no foreground window. The floating control still remembers the last application for display. [Groundfly checks the current owner at speech onset](../src/Groundfly.Windows/DesktopFocus.cs), then [checks the target again when the plan arrives](../src/Groundfly.Windows/DesktopVoice.cs). A sentence that began during a gap stays unbound even if the old app returns. The user can repeat it in the intended app without reconnecting. The [Windows test](../tests/Groundfly.Windows.Tests/DesktopFollowTests.cs) covers missing, different and matching window handles and a live foreground switch.

The [floating bar](../src/Groundfly.Windows/DesktopBar.xaml.cs) checks its current target on every tick. The [Edge to Notepad test](../tests/Groundfly.Windows.Tests/BrowserHandoff.cs) uses windows with different bounds, verifies the new foreground and reads back the editor contents independently.

## Confirming a change

For a supported text field, the client sends one UI Automation value change or one [native replacement](../src/Groundfly.Windows/ClassicEdit.cs). Press **F8** before dispatch to stop a pending live edit. Once Windows has received the request, the app can still finish the edit. See [continuing a verified draft](desktop-editing.md) for caret and text checks.

A checkbox can activate a different native window during dispatch or temporarily lose its automation peer. [ToggleReceipt](../src/Groundfly.Windows/ToggleReceipt.cs) rechecks the original control after an uncertain return. A match requires the same process and window, control identity, bounds and expected state. No retry path sends a second toggle.
