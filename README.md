# Groundfly

**English** · [简体中文](README.zh-CN.md) · [Windows builds](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) · [Architecture](docs/architecture.md) · [Validation](docs/validation.md)

Groundfly is an independent Windows desktop assistant inspired by [OpenAI's Skydive demo](https://openai.com/index/meet-skydive/). Pick one window, ask by voice or text, then watch the target light up. Speak again to interrupt. The Chinese interface supports local commands and optional Qwen Omni Realtime sessions.

![Recorded Windows walkthrough with scripted instructions](docs/demo.gif)

## Run the Windows preview

1. Sign in to GitHub. If you have write access, download **Groundfly-0.2.0-preview.1-win-x64.zip** from the [private preview](https://github.com/Wimen/groundfly/releases/tag/untagged-9ff3793879160ef79755). You can also download **Groundfly-win-x64** from a recent successful [Windows validation](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) run. Extract the ZIP.
2. The preview is unsigned. Verify the source and the digest in `SHA256SUMS.txt`, then start **Groundfly.exe** as a standard Windows x64 user. The .NET runtime is included.
3. Select **一键离线演示**. Leave the pointer still for about 12 seconds. Groundfly circles a design review, moves it to tomorrow, cancels a pending purchase note and fills a new ingredient list. The example uses scripted instructions, local accessibility data and real changes in another process. It never opens a microphone, calls a model, changes a real calendar or places an order.

[Watch the Windows recording (MP4)](docs/demo.mp4) · [See the window picker](docs/home.png) · [Download the sample workbook](docs/editable-chart.xlsx)

## Try the tasks yourself

| Entry | What to do | Expected result |
| --- | --- | --- |
| 日程与食谱 | Press Enter with the prefilled example and review each change. Try `把创意评审移回今天` to undo the date change. | The blue appointment moves across columns. Check the list against the four ingredients. Quantities vary with every new example. |
| 日程与食谱 with Qwen | Choose 看屏发送 for the prefilled request, or choose 连续语音 and speak after consent. | The model gets the practice window image. It must read the values, which the prompt does not supply. |
| 图表与 Excel | Select the first three prompts, then **导出 Excel**. | Groundfly shows the chart controls, switches to columns with a bottom legend and moves the legend right. The saved .xlsx contains an editable chart linked to C5:C10. |
| 会议便笺 | Press Ctrl+Alt+G over the sample. Enter `圈出 预览`, `输入 产品周会`, `勾选 显示议程` and `点击 预览` one at a time. | Review the outline and confirm changes. Preview displays the title and agenda. Closing the sample discards its data. |

The calendar and recipe examples adapt the [product film](https://player.vimeo.com/video/1255049710?h=7dc4f241f3) at 00:07–00:30. Groundfly reads a typed recipe shown in the sample window. The film shows a handwritten recipe through the camera. The [published help example](https://help.openai.com/en/articles/20001745-using-skydive-on-your-mac) inspired the chart sequence. Excel export writes a new workbook. It does not operate a running copy of Microsoft Excel.

To use another app, press **Ctrl+Alt+G** over it, or select it in the launcher and click **开始协作**. Stop with **Esc**, **停止**, or the same shortcut. Switching away ends sharing. Completed edits remain. A target that takes focus after an invocation can close the command bar. Use the shortcut to open a new session.

## Command bar

![Command bar during a Windows automation check](docs/command-bar.png)

| Control | What it does |
| --- | --- |
| 本地 | Look up a literal local command. Does not capture the window or open the microphone. |
| 看屏发送 | Send a typed request and one reviewed screenshot to Qwen. The microphone stays off. |
| 说一句 | Share one reviewed screenshot and one spoken request, up to 25 seconds. |
| 连续语音 | Share microphone audio and the changing selected window for up to 60 seconds. Speak again or press F8 to cancel pending work and keep listening. |
| 标准速度 | Cycle through standard, slow and fast preview times. This only changes the local pause before an automatic action. |
| 确认执行 | Approve the current step after checking its text and target. |

Enter recognizes local syntax first. Other requests open the cloud sharing review if configured. Ctrl+Enter always takes the review path. Editing while speaking ends the voice request. A subsequent typed request starts a new model turn with a fresh image.

| Local examples | Behavior |
| --- | --- |
| `point Preview`, `圈出 预览`, `arrow File` | Draw a box, ellipse or arrow. No click. |
| `check 显示议程`, `取消勾选 显示议程` | Request a specific checkbox state. Repeating a fulfilled request leaves the control unchanged. |
| `click Preview`, `点击 显示议程` | Resolve the exact accessible name of a supported control. |
| `type Hello`, `输入 你好` | Offer a single blank writable field for review. Existing text is protected. |
| `scroll down`, `向上滚动` | Scroll one view, or offer Page Down or Page Up when no scroll pattern is available. |
| `key ctrl+f`, `按键 tab` | Preview a navigation or formatting shortcut from the [fixed list](src/Groundfly.Core/DesktopCommand.cs). |

## Connect Qwen

Open **百炼设置** and paste the complete DashScope API key. For `qwen3.8-omni-flash-realtime`, also paste the **left** pay-as-you-go Base URL from the console API Key page, ending in `/compatible-mode/v1`. This supplies the dedicated endpoint. The region is detected from this URL. No workspace ID or hand-written WebSocket address is needed. Leaving the URL blank selects the regional public address, which may be unavailable for this model.

The app keeps UI settings in memory until exit. The downloaded build contains no GitHub secrets. The optional startup environment variables are `DASHSCOPE_API_KEY`, `DASHSCOPE_BASE_URL`, `GROUNDFLY_REGION` (cn or sg) and `GROUNDFLY_MODEL` (default 3.8 or `qwen3.5-omni-flash-realtime`). See [the official connection guide](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access).

Start continuous speech in 会议便笺, review the image, wait for **正在听**, then say “会议主题输入项目复盘，然后勾选显示议程”. The model can propose up to five steps. By default every change waits for review. The sharing dialog offers opt-in automatic entry into blank fields, checkbox toggles and supported scrolling. Moving the mouse during an automatic preview cancels the pending work. Buttons and shortcuts always wait for confirmation.

For partial captions and early pointing, opt in to **实时字幕和提前定位**. This enables Qwen ASR inside the same realtime connection and may cost extra. The app still sends speech directly to Omni. A changing caption can only highlight a unique matching control, never write or click. In continuous mode the bar shows microphone level, local captures, uploaded frames and the sum of reported response token counts when available. The billing console is authoritative.

## Try spoken corrections

Open **图表与 Excel**. Select **连续协作** and approve sharing the example chart. Ask for an orange bar chart with “请把图表改成橙色的柱状图”. While the first change is highlighted, say “改成蓝色的柱状图”. Chart changes run automatically within this example. The buttons and local text field also work offline.

![Sample chart rendered during a Windows smoke test](docs/groundfly-windows.png)

## Boundaries

- Cloud calls may incur fees. Check the preview for private data. In continuous mode, new content in the same window may also be sent. The app excludes password fields from editing. It cannot redact sensitive pixels in images.
- Each desktop session targets one selected window. The client samples locally up to four times per second and sends JPEGs at most once per second. Uploads pause while the model generates an action proposal. Standard accessible controls work best. Unsupported canvases can be marked by approximate coordinates. Coordinates alone cannot trigger a click. Elevated windows, protected content, complex editors and some GPU-rendered surfaces may fail.
- Watch each step. A confirmation can affect real application data. No automatic retry runs on failure. A dispatched key or button does not prove the app produced the desired result.
- The client can point during speech. Changes require a complete, validated model proposal. The model responds in text and on-screen markers.

## Build

On Windows with .NET 10 and PowerShell 7, run `./scripts/test-windows.ps1`. The script builds, validates and publishes the self-contained executable under `artifacts/app`. Platform-independent tests run with `dotnet run --project tests/Groundfly.Tests -c Release`. Normal CI has no provider keys. The [manual live check](https://github.com/Wimen/groundfly/actions/workflows/voice.yml) requires explicit billing consent. See [test scope](docs/validation.md).
