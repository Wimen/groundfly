# Groundfly

**English** · [简体中文](README.zh-CN.md) · [Architecture](docs/architecture.md) · [Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml)

Groundfly is a Windows desktop assistant prototype. It can point to a control in another application, preview an action, and let you change your mind before it runs.

The goal is the interaction shown in [OpenAI’s Skydive demo](https://openai.com/index/meet-skydive/). You should be able to talk while working in a real app, see exactly what the assistant is about to do, interrupt it, and continue from the current screen. The prototype has two modes. Each accepts local text and can optionally take one voice command.

| Mode | What works | Current boundary |
| --- | --- | --- |
| Desktop | A floating command bar, on-screen highlights, confirmed clicks and text entry | One selected window. Actions require Windows UI Automation support and explicit confirmation. |
| Chart | A multi-step edit that you can interrupt, with an optional Qwen Realtime voice path | Built-in sample data and six controls. One spoken request per connection. |

## Try it on Windows 11 x64

Open a successful [Windows validation run](https://github.com/Wimen/groundfly/actions/workflows/windows.yml), download **Groundfly-win-x64**, extract the entire ZIP, and launch `Groundfly.exe`. The development build is unsigned and self-contained. No administrator privileges or API key are needed for the offline demo. GitHub keeps each build for seven days.

### Point at a control in another app

Leave Groundfly running. Switch to an ordinary desktop app and press **Ctrl+Alt+G**. The command bar attaches to that foreground window. It shows the process name. The UI is in Chinese and the bar accepts English and Chinese verbs.

![The floating command bar during a Windows integration test](docs/command-bar.png)

| Type in the bar | Press Enter to preview |
| --- | --- |
| `point File` or `指出 文件` | Highlight the control with that exact accessible name. Use the label from your app. |
| `click Preview` or `点击 预览` | Find one enabled button or checkbox. Click **确认执行** to invoke it. |
| `type Hello` or `输入 你好` | Find one empty, writable, non-password text box. Click **确认执行** to fill it. |

Only confirm a button you recognize. It can have real effects in the selected app. Editing the command discards the preview. **Esc**, the shortcut again, or switching focus closes the bar. A committed action cannot be undone by stopping. Text commands run locally. Some apps take focus after a click. Press the shortcut again to give the next command.

### Interrupt a chart edit

![Groundfly sample chart after a correction in the Windows smoke test](docs/groundfly-windows.png)

1. Click **指出柱状图在哪里**. The bar-chart button is highlighted and the chart stays unchanged.
2. Click **改成柱状图，图例放右边** to switch to bars and move the legend right.
3. While the right-hand legend option is highlighted, click **等等，图例放到底部**. The chart keeps the bars and the pending legend move is cancelled.
4. Try **Esc** during the next edit. Use **恢复初始图表** to reset the sample.

The chart's offline parser accepts a small Chinese vocabulary covering chart type, legend placement and color.

## Optional voice test

Open **百炼设置** in the main window. Paste the complete API key and the left-hand **Base URL** shown on the DashScope API Key page. The URL should start with `https://` and end in `/compatible-mode/v1`. Groundfly derives the region and builds the Realtime WebSocket URL. A masked key or an Anthropic address will be rejected. Settings entered here last until the app exits. Saving them makes no network request.

For [GitHub Actions](https://github.com/Wimen/groundfly/actions/workflows/voice.yml) or environment-based setup, use these names. Keep credentials out of code, chat and workflow inputs.

| Setting | Value | GitHub location |
| --- | --- | --- |
| `DASHSCOPE_API_KEY` | Full key for the selected region | [Repository secret](https://github.com/Wimen/groundfly/settings/secrets/actions/new) |
| `DASHSCOPE_BASE_URL` | Dedicated console Base URL, recommended for 3.8 | [Repository variable](https://github.com/Wimen/groundfly/settings/variables/actions/new) |

With a key alone the app uses the [Qwen Live Harness public endpoint](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/config.ts#L149-L150). The [current WebSocket guide](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) specifies a dedicated endpoint for `qwen3.8-omni-flash-realtime`. The console URL supplies the workspace prefix. The app does not ask for a separate workspace ID. Optional overrides are `GROUNDFLY_REGION` (cn or sg) and `GROUNDFLY_MODEL` (3.8 by default or `qwen3.5-omni-flash-realtime`). No automatic fallback or cross-region retries.

- **Desktop.** Click **语音** in the floating bar. Inspect the exact window image before approving upload. Cancel if it contains private data or looks blank. Once listening starts, ask “请指出预览按钮”. The model can propose one target or draft. Review the blue outline and text before confirming any change.
- **Chart.** Click **语音指令** and review the consent prompt. Wait for **正在收音**, then say “请把图表改成橙色的柱状图”. A valid chart edit can run automatically inside the sample.

Each opt-in voice request sends microphone audio, one JPEG and the tool outcome to DashScope. The desktop JPEG covers the selected window’s client area. The chart JPEG covers only the sample board. API charges may apply. Each connection times out after 25 seconds. Neither mode supports continuous spoken interruption yet.

## Build and test

With the .NET 10 SDK and PowerShell 7 on Windows, run `./scripts/test-windows.ps1`. It compiles the solution, runs the offline tests and creates a self-contained x64 build in `artifacts/app`. For the platform-independent checks, run `dotnet run --project tests/Groundfly.Tests -c Release`.

Normal CI uses synthetic speech and simulated server events. The [live check](https://github.com/Wimen/groundfly/actions/workflows/voice.yml) requires a manual dispatch on main, the billing checkbox and one repository secret named `DASHSCOPE_API_KEY`. It sends a fixed synthetic phrase and the sample board once, without opening a microphone. See [test scope and design references](docs/architecture.md).
