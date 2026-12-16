<p align="center"><img src="docs/icon.png" width="72" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>Talk to a Windows app. See the next step. Change your mind mid-sentence.</strong></p>
<p align="center">
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="https://github.com/Wimen/groundfly/releases/download/untagged-df9a65dce33e62bb3600/Groundfly-0.3.0-preview.1-win-x64.zip">Download for Windows x64</a> ·
  <a href="docs/Groundfly-Windows.mp4">Watch the 66-second demo</a> ·
  <a href="docs/model-comparison.mp4">Qwen vs MOSS</a>
</p>

Groundfly puts a small voice and text control above the app you're using. Ask it to point out a button, explain a form or fill in a blank field. You can see where it intends to act, interrupt a pending change, and check the result in the app.

This independent Windows preview draws on [Skydive](https://openai.com/index/meet-skydive/), [Freefall](https://github.com/walidboulanouar/freefall), [OpenSky](https://github.com/saadkamal/opensky) and [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness). The interface is in Chinese. Local commands work offline. Live speech uses **Qwen 3.8 Omni** or **MOSS-Live 1.1**.

<p align="center"><a href="docs/demo.mp4"><img src="docs/demo.gif" width="790" alt="The floating Windows control highlights the title while speech is still arriving, fills it, checks the agenda and previews the note."></a></p>

*Windows desktop recording with synthetic speech and scripted model events. [Play with sound](docs/demo.mp4) · [Watch the two live services at original speed](docs/model-comparison.mp4)*

## Get started

1. Sign in to GitHub. Download [Groundfly 0.3.0-preview.1](https://github.com/Wimen/groundfly/releases/tag/untagged-df9a65dce33e62bb3600) from the private draft if you have write access. Readers can download **Groundfly-win-x64** from a recent successful [Windows build](https://github.com/Wimen/groundfly/actions/workflows/windows.yml).
2. Extract the ZIP. Check the [archive hash](docs/validation.md) for the draft and the bundled `SHA256SUMS.txt`. Run **Groundfly.exe** as a standard user on Windows x64. The unsigned preview includes .NET. Follow your device policy.
3. On [the home screen](docs/home.png), choose **一键离线演示** and leave the pointer still. Groundfly moves a design review to tomorrow, withdraws a pending purchase note, then copies four randomized ingredients into a list. This local script operates a separate practice window. It uses no key, network or microphone. [Watch the walkthrough](docs/day.mp4).

### Try a real edit

Open **会议便笺** (meeting note). Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>G</kbd> over the sample, or choose the window on Home and click **开始协作**. Type one line at a time and press Enter.

| Try | Look for |
| --- | --- |
| `圈出 预览` | An outline around Preview. The button stays untouched. |
| `输入 项目复盘` | A proposed title. Before confirming, replace the command with `输入 测试会议`. Confirm the new title only. |
| `勾选 显示议程` | Check the target and approve. Repeating the command leaves the box checked. |
| `点击 预览` | Confirm the button. Check that the note shows only the revised title and the agenda. |

To guide someone through a form without editing it, try this local command in a fresh sample. The three marks below are drawn simultaneously.

```text
指引 会议主题：先填写会议名称；显示议程：按需勾选；指向 预览：最后查看效果
```

[![Three numbered annotations on a Windows sample, with Notepad still visible behind it](docs/groundfly-windows.png)](docs/notepad.mp4)

[Watch a correction in real Notepad and guidance in a second window](docs/notepad.mp4) · [Try the English command syntax](src/Groundfly.Core/DesktopCommand.cs)

## Keep the control on screen

Click **进入悬浮模式**. Drag the orb to move it. Tap it to type, tap the microphone to review voice sharing, or right-click to return home. Standby leaves capture and the microphone off. During approval, the command replaces the input and one **确认** button appears.

<p align="center"><img src="docs/command-bar.png" width="430" alt="Groundfly awaiting approval for a text entry"></p>

| Control | Behavior |
| --- | --- |
| **Ctrl+Alt+G** | Attach to the foreground app. Reopen over a different app to select it. |
| **Enter** | Run a recognized local command. Other requests open the cloud review. |
| **Ctrl+Enter** | Review a typed request and one window image. The microphone stays off. |
| **Ctrl+Shift+Space** | Share one reviewed image and one spoken request, up to 25 seconds. |
| **Microphone** | Review a continuous share of the selected window, voice and results, up to 60 seconds. |
| **New speech / F8** | Withdraw pending work in a continuous turn and keep listening. |
| **Esc** | Close the bar and end the share. An action already handed to Windows may have taken effect. |

Local commands also include `arrow File`, `type Hello`, `check Show agenda`, `scroll down` and `key ctrl+f`. Use the control's accessible name in the target app's language. Text entry needs a blank field. Switching away ends the current share.

## Connect a voice model

Choose **模型设置** on Home. Pick one provider per share. Settings entered in the app last until exit. The ZIP contains no keys, and no provider takes over automatically.

| | Qwen 3.8 Omni Flash Realtime | MOSS-Live 1.1 |
| --- | --- | --- |
| Setup | [Enter a DashScope key](docs/settings-qwen.png). The tested Beijing setup also uses the **left** Base URL on the API Key page, ending in `/compatible-mode/v1`. Region is detected. No workspace ID is needed. | Enter a [MOSS key](https://platform.moss.cn/app/api-keys/). The app selects the service address. [Optional review settings](docs/settings-moss-review.png) |
| Live window | Up to 1 JPEG/s. The client refreshes the image after speech starts. | Negotiated VP8 video, up to 5 frames/s. Static scenes use fewer frames. |
| Early pointing | Optional Qwen ASR can incur extra charges. | Uses built-in transcripts. |
| Desktop changes | Ask for each step by default. Optional timed previews for blank fields, checkbox changes and supported scrolling. | Experimental. Each desktop change needs approval. Use continuous speech first. Typed requests can return prose without actions. |

1. Open a fresh meeting note, press **Ctrl+Alt+G** and click the microphone. Check the [window and recipient](docs/share.png). Keep **每一步都问我** to review changes or pick [只做指引](docs/guide-options.png) for guidance only.
2. Expand **字幕与决策复核** and enable **实时字幕和提前定位** for early pointing. Click **开始语音**, wait for **正在听**, then say “会议主题输入项目复盘，然后勾选显示议程”. A blue outline can appear as you speak. Approve each proposed edit after checking it.
3. In a new note, say “请输入项目复盘”. At the preview, withhold approval and say “等等，输入测试会议”. Only approve the new title. Watch the [Qwen](docs/interrupt-qwen.mp4) and [MOSS](docs/interrupt-moss.mp4) correction runs.

**Optional second opinion.** Both providers can use the same Bailian `decision-model`. It is off by default. Enabling it for a share also sends images, request details and proposed steps to Bailian, including when MOSS handles speech. It requires a DashScope key and dedicated Base URL. [The dialog names both recipients](docs/share-moss-review.png). Review may add time and charges. It cannot grant permission or click a control.

<details>
<summary>Startup environment and service endpoints</summary>

| Variable | Value |
| --- | --- |
| `GROUNDFLY_PROVIDER` | `qwen` or `moss`. Defaults to Qwen unless only a MOSS key is available. |
| `DASHSCOPE_API_KEY` | Full DashScope key for Qwen or optional review. |
| `DASHSCOPE_BASE_URL` | Dedicated HTTPS Base URL from the matching console. A blank value uses the regional public endpoint, which may lack model access. |
| `GROUNDFLY_REGION` | Optional `cn` (Beijing) or `sg` (Singapore). Match the Base URL. |
| `GROUNDFLY_MODEL` | Defaults to `qwen3.8-omni-flash-realtime`. The Qwen adapter also accepts `qwen3.5-omni-flash-realtime`. |
| `MOSS_API_KEY` | Full MOSS key for the MOSS adapter. |

[Qwen connection guide](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) · [MOSS Live API](https://platform.moss.cn/docs/reference/moss-live/)

</details>

## What we tested

On one hosted Windows machine, both live services received the same synthetic meeting instruction in separate runs. Each used Bailian review and scripted confirmations. Time includes the preview, review, confirmation and Windows readback.

| One paired run | Correct outline before speech ended | First preview after speech | Both edits verified after speech |
| --- | ---: | ---: | ---: |
| Qwen | 2.10 s | 1.35 s | 5.04 s |
| MOSS | 0.68 s | 6.04 s | 9.73 s |

Start with Qwen for the demo. These individual observations do not predict performance on another network. [See the recording](docs/model-comparison.mp4) and [read the test conditions, earlier failures and timing breakdown](docs/realtime-comparison.md).

### Edit a monthly chart

Open **图表与 Excel**. Try `改成柱状图，图例放到底部`, `图例移到右边`, `C7=280` and `C7=260`. Click **导出 Excel**. The [editable workbook](docs/editable-chart.xlsx) contains March at 260, a total of 1,371 and a chart linked to C5:C10. Export works without Office.

[![The Windows sample changes chart type, legend placement and March data](docs/chart.gif)](docs/editable-chart.xlsx)

To test a spoken correction, select **连续协作**, review the chart share, and ask for “请把图表改成橙色的柱状图”. While it is highlighted, say “改成蓝色的柱状图”. This practice workspace applies changes automatically, including to a linked sample.

The separate **联动 Excel** experiment creates one new, unsaved sample in desktop Excel. It cannot attach to an existing workbook. Choose **结束联动** before saving or editing directly in Excel. The hosted machine had no Office installation. The export and a simulated workbook passed the tests. [Checks for a PC with Excel](docs/validation.md#optional-check-on-a-pc-with-desktop-microsoft-excel)

## Scope and privacy

- **One window.** Continuous sharing can expose later content in that window. Review it for private data. Blocking password controls cannot redact sensitive pixels. Cloud services can charge for usage.
- **Concurrent feedback.** The app streams 16 kHz speech directly and can highlight a control while listening. It waits for a complete proposal before changing anything. Voice replies appear as text. There is no spoken playback.
- **Local control.** Windows UI Automation checks focus and control identity. Coordinates can guide a marker. A click needs a named control. Protected surfaces, elevated apps, complex editors and custom canvases may fail.
- **Intervention.** Moving the mouse during automatic preview can cancel a pending step. Button presses and shortcuts require approval. Check interrupted work in the target app. Groundfly never automatically retries an uncertain write.

## Build and inspect

Use .NET 10 and PowerShell 7 on Windows x64. `./scripts/test-windows.ps1` builds and tests the app, then publishes under `artifacts/app`. Run the cross-platform checks with `dotnet run --project tests/Groundfly.Tests -c Release`. Normal CI uses no model credentials.

[Architecture and design references](docs/architecture.md) · [Mermaid source](docs/flow.mmd) · [Reproduce the tests](docs/validation.md) · [Third-party notices](docs/THIRD-PARTY-NOTICES.txt)
