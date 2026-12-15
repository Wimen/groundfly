# Groundfly

**English** · [简体中文](README.zh-CN.md) · [Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) · [Architecture](docs/architecture.md) · [Validation](docs/validation.md)

Groundfly is a Windows desktop assistant inspired by [OpenAI's Skydive demonstration](https://openai.com/index/meet-skydive/). Select an app, speak or type a request, and watch the next control light up. Interrupt a pending operation by speaking again, editing the command, or pressing Esc.

The WPF app runs on Windows x64. A small set of literal commands works offline. Optional cloud features use Qwen Omni Realtime for speech, vision and planning. The interface is in Chinese.

![Groundfly window picker on the Windows test machine](docs/home.png)

## First run

1. Open a successful [Windows validation](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) run and download **Groundfly-win-x64**. Sign in to GitHub with repository access.
2. Extract the ZIP. The unsigned preview includes `Groundfly.exe`, `START.txt` and `SHA256SUMS.txt`. Release packages also include third-party notices. Check its source and digest before running it. Follow your device's application policies. No separate .NET install or administrator access is required.
3. Start `Groundfly.exe`. Select **打开练习窗口** to open a disposable meeting note in a separate process. On that window, press **Ctrl+Alt+G**. You can also select a visible window on the home screen and click **开始协作**.
4. Type `圈出 预览` and press Enter. Then try `输入 产品周会`, `点击 显示议程` and `点击 预览` separately. Check each outlined target and click **确认执行** for each change. The practice app never saves its contents.

![Meeting note after confirmed edits and preview in a Windows test](docs/practice.jpg)

**Stop** with Esc, the stop button or Ctrl+Alt+G again. Switching away cancels the session. Some applications take the focus after a click, which can close the bar. Use the shortcut again if needed. Stopping preserves completed edits.

## Command bar

![Command bar during a Windows automation check](docs/command-bar.png)

| Control | What it does |
| --- | --- |
| 本地 | Look up a literal local command. Does not capture the window or open the microphone. |
| 看屏发送 | Send a typed request and one reviewed screenshot to Qwen. The microphone stays off. |
| 说一句 | Share one reviewed screenshot and one spoken request, up to 25 seconds. |
| 连续语音 | Share microphone audio and the changing selected window for up to 60 seconds. Speak again to interrupt a pending step. |
| 标准速度 | Cycle through standard, slow and fast preview times. This only changes the local pause before an automatic action. |
| 确认执行 | Approve the current step after checking its text and target. |

Enter recognizes local syntax first. Other requests open the cloud sharing review if configured. Ctrl+Enter always takes the review path. Editing while speaking ends the voice request. A subsequent typed request starts a new model turn with a fresh image.

| Local examples | Behavior |
| --- | --- |
| `point Preview`, `圈出 预览`, `arrow File` | Draw a box, ellipse or arrow. No click. |
| `click Preview`, `点击 显示议程` | Resolve the exact accessible name of a supported control. |
| `type Hello`, `输入 你好` | Offer a single blank writable field for review. Existing text is protected. |
| `scroll down`, `向上滚动` | Scroll one view, or offer Page Down or Page Up when no scroll pattern is available. |
| `key ctrl+f`, `按键 tab` | Preview a navigation or formatting shortcut from the [fixed list](src/Groundfly.Core/DesktopCommand.cs). |

## Connect Qwen

Open **百炼设置** and paste the complete DashScope API key. For `qwen3.8-omni-flash-realtime`, also paste the **left** pay-as-you-go Base URL from the console API Key page, ending in `/compatible-mode/v1`. This supplies the dedicated endpoint. The region is detected from this URL. No workspace ID or hand-written WebSocket address is needed. Leaving the URL blank selects the regional public address, which may be unavailable for this model.

The app keeps UI settings in memory until exit. The downloaded build contains no GitHub secrets. The optional startup environment variables are `DASHSCOPE_API_KEY`, `DASHSCOPE_BASE_URL`, `GROUNDFLY_REGION` (cn or sg) and `GROUNDFLY_MODEL` (default 3.8 or `qwen3.5-omni-flash-realtime`). See [the official connection guide](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access).

Start continuous speech in the practice window, review the image, wait for **正在听**, then say “会议主题输入项目复盘，然后勾选显示议程”. The model can propose up to five steps. By default every change waits for review. The sharing dialog offers opt-in automatic entry into blank fields, checkbox toggles and supported scrolling. Moving the mouse during an automatic preview cancels the pending work. Buttons and shortcuts always wait for confirmation.

## Try spoken corrections

Open **打开图表示例**. Select **连续协作** and approve sharing the example chart. Ask for an orange bar chart with “请把图表改成橙色的柱状图”. While the first change is highlighted, say “改成蓝色的柱状图”. Chart changes run automatically within this example. The buttons and local text field also work offline.

![Sample chart rendered during a Windows smoke test](docs/groundfly-windows.png)

## Boundaries

- Cloud calls may incur fees. Check the preview for private data. In continuous mode, new content in the same window may also be sent. The app excludes password fields from editing. It cannot redact sensitive pixels in images.
- Each session targets one selected window. Standard accessible controls work best. Unsupported canvases can be marked by approximate coordinates. Coordinates alone cannot trigger a click. Elevated windows, protected content, complex editors and some GPU-rendered surfaces may fail.
- Watch each step. A confirmation can affect real application data. No automatic retry runs on failure. A dispatched key or button does not prove the app produced the desired result.
- The client waits for completed model proposals. It does not begin executing a sentence while it is still being spoken. The model responds in text and on-screen markers.

## Build

On Windows with .NET 10 and PowerShell 7, run `./scripts/test-windows.ps1`. The script builds, validates and publishes the self-contained executable under `artifacts/app`. Platform-independent tests run with `dotnet run --project tests/Groundfly.Tests -c Release`. Normal CI has no provider keys. The [manual live check](https://github.com/Wimen/groundfly/actions/workflows/voice.yml) requires explicit billing consent. See [test scope](docs/validation.md).
