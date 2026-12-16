<p align="center"><img src="docs/icon.png" width="72" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>在你正在用的 Windows 窗口上说话、看指引、随时改口。</strong></p>
<p align="center">
  <a href="README.md">English</a> ·
  <a href="https://github.com/Wimen/groundfly/releases/download/untagged-df9a65dce33e62bb3600/Groundfly-0.3.0-preview.1-win-x64.zip">下载 Windows x64 版</a> ·
  <a href="docs/Groundfly-Windows.mp4">看 66 秒桌面演示</a> ·
  <a href="docs/model-comparison.mp4">看 Qwen 和 MOSS 原速对照</a>
</p>

打开一个窗口，点浮标打字，点麦克风说话。问“在哪儿”，Groundfly 会在界面上圈出位置。请它代填表单，先看蓝框和拟写入的内容。临时改主意，直接再说一句。

Groundfly 是独立开发的 Windows 桌面助手，交互参考 [Skydive 公开演示](https://openai.com/index/meet-skydive/)、[Freefall](https://github.com/walidboulanouar/freefall)、[OpenSky](https://github.com/saadkamal/opensky) 和 [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness)。固定指令可离线使用，实时语音可选 **Qwen 3.8 Omni** 或 **MOSS-Live 1.1**。

<p align="center"><a href="docs/demo.mp4"><img src="docs/demo.gif" width="790" alt="Windows 录屏。悬浮窗在说话期间提前圈出会议主题，预览后填写并勾选议程。"></a></p>

*这段桌面录屏使用合成语音和模拟的模型事件。[听原声](docs/demo.mp4) · [看两家真实云端模型完成同一任务](docs/model-comparison.mp4)*

## 第一次打开

1. 登录 GitHub。对仓库有写入权限的账号可以从[私有预览版](https://github.com/Wimen/groundfly/releases/tag/untagged-df9a65dce33e62bb3600)下载 **Groundfly-0.3.0-preview.1-win-x64.zip**。只读账号可以在[最近通过的 Windows 构建](https://github.com/Wimen/groundfly/actions/workflows/windows.yml)中下载 **Groundfly-win-x64**。
2. 核对[预览包哈希](docs/validation.md)，解压并检查包内的 `SHA256SUMS.txt`。按设备安全策略打开 **Groundfly.exe**。预览版暂未签名，自带 .NET，无需管理员权限。
3. 在[首页](docs/home.png)点 **一键离线演示**，暂时松开鼠标。助手会把创意评审移到明天，撤下尚未提交的购买备注，再按随机配方填入四项食材。指令由本地脚本给出，修改发生在独立的练习窗口。全程不联网、不开麦，不会动真实日历或下单。[看原速录屏](docs/day.mp4)

## 亲自试一次改口

先打开 **会议便笺**，在便笺上按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>G</kbd>。如果快捷键被占用，在首页选中窗口，点 **开始协作**。逐行输入以下指令，每次按 Enter。

| 输入 | 看什么 |
| --- | --- |
| `圈出 预览` | 预览按钮被圈出，按钮本身没有被点击。 |
| `输入 项目复盘` | 看到蓝框后先别确认。把指令换成 `输入 测试会议`，再确认新标题。 |
| `勾选 显示议程` | 确认后复选框打勾。重复同一句，已勾选的状态会保留。 |
| `点击 预览` | 确认后右侧便笺应显示“测试会议”和议程。 |

只想指路，可以在新便笺里一次粘贴下面这行。三个标注会同时出现，整个过程不点击、不填写。

```text
指引 会议主题：先填写会议名称；显示议程：按需勾选；指向 预览：最后查看效果
```

[![在 Windows 桌面上同时标出输入框、勾选项和预览按钮，后方保留记事本。](docs/groundfly-windows.png)](docs/notepad.mp4)

[看真实记事本改稿和跨窗口标注](docs/notepad.mp4) · [看已填写的便笺](docs/practice.jpg)

## 保留桌面浮标

在首页点 **进入悬浮模式**。拖动浮标换位置，轻点浮标打字，点麦克风进入共享预览，右键返回首页。待机时不开麦、不截屏。需要你批准操作时，输入栏会换成操作内容和一个确认按钮。

<p align="center"><img src="docs/command-bar.png" width="430" alt="确认前检查将要填入的文字"></p>

| 操作 | 效果 |
| --- | --- |
| **Ctrl+Alt+G** | 选定前台窗口。切到其他应用后重新唤起。 |
| **Enter** | 优先执行固定的本地指令。其他表达会进入云端共享预览。 |
| **Ctrl+Enter** | 审核后发送一句文字和一张窗口截图，麦克风保持关闭。 |
| **Ctrl+Shift+Space** | 共享一张确认过的截图，说一句话，最长 25 秒。 |
| **麦克风** | 确认后进入连续语音，最长 60 秒。云端会收到麦克风声音、所选窗口的后续画面和操作结果。 |
| **重新开口或 F8** | 在连续语音里撤销本轮待执行的操作，继续听下一句。 |
| **Esc** | 收起协作栏并结束共享。已交给应用的操作可能已经生效，请核对实际结果。 |

离线还可以试 `指出 预览`、`指向 预览`、`取消勾选 显示议程`、`向下滚动`、`按键 ctrl+f`。换到其他软件时，请使用实际控件名。输入文字仅适用于空白框。

## 打开实时语音

首页点 **模型设置**，选一家实时模型。界面中填写的密钥仅在本次运行期间保留。安装包不含 GitHub 密钥，连接失败也不会自动切到另一家。

| | Qwen 3.8 Omni Flash Realtime | MOSS-Live 1.1 |
| --- | --- | --- |
| 配置 | [填百炼 API Key](docs/settings-qwen.png)。建议从百炼 API Key 页复制**左侧按量付费 Base URL**，以 `/compatible-mode/v1` 结尾，自动匹配地域。无需空间 ID。 | 填 [MOSS API Key](https://platform.moss.cn/app/api-keys/)，无需网址。[查看可选复核配置](docs/settings-moss-review.png) |
| 窗口画面 | 每秒最多一张 JPEG。开始说话后即使画面没动也会补传一次。 | 协商后使用 VP8 视频，每秒最多五帧。静止画面会降低频率。 |
| 提前标注 | 可选百炼 Qwen ASR，可能额外计费。 | 使用 MOSS 自带转写。 |
| 桌面修改 | 默认逐步确认。可单独允许填空、切换复选框和支持的滚动在预览后执行。 | 实验功能。每步修改都要确认。推荐先试连续语音，图文请求有时只得到文字解释。 |

**推荐演示顺序**

1. 打开新便笺，按 **Ctrl+Alt+G**，点麦克风。[确认画面和接收方](docs/share.png)，保留 **每一步都问我**。只需要标注时选[只做指引](docs/guide-options.png)。
2. 展开 **字幕与决策复核**，勾选 **实时字幕和提前定位**。点 **开始语音**，等浮标显示 **正在听**，说“会议主题输入项目复盘，然后勾选显示议程”。观察还没说完时蓝框能否先出现，再看正式预览，逐步确认。
3. 换一张空白便笺，说“请输入项目复盘”。等到预览，先别确认，接着说“等等，输入测试会议”。只确认新标题。对照[百炼实测](docs/interrupt-qwen.mp4)、[MOSS 实测](docs/interrupt-moss.mp4)和[最终便笺](docs/revised.jpg)。

两种实时模型共用一套**可选的百炼复核**服务 `decision-model`，默认关闭。勾选后，百炼也会收到窗口截图、请求或字幕、候选位置和拟执行的步骤。使用 MOSS 时，[弹窗会同时列出 MOSS 和百炼](docs/share-moss-review.png)。复核需要百炼密钥和专属 Base URL，会增加等待时间，可能单独计费。复核结果不能代替用户授权。

<details>
<summary>用环境变量启动</summary>

| 变量 | 填写内容 |
| --- | --- |
| `GROUNDFLY_PROVIDER` | `qwen` 或 `moss`。默认 Qwen，仅提供 MOSS 密钥时自动选 MOSS。 |
| `DASHSCOPE_API_KEY` | 百炼完整密钥，供 Qwen 或可选复核使用。 |
| `DASHSCOPE_BASE_URL` | 对应地域的专属 HTTPS 地址。留空使用地域公共地址，部分模型可能无法访问。 |
| `GROUNDFLY_REGION` | 可选。`cn` 为北京，`sg` 为新加坡，与 Base URL 保持一致。 |
| `GROUNDFLY_MODEL` | 默认 `qwen3.8-omni-flash-realtime`，兼容 `qwen3.5-omni-flash-realtime`。 |
| `MOSS_API_KEY` | MOSS 完整密钥。 |

[百炼接入说明](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) · [MOSS Live 接口](https://platform.moss.cn/docs/reference/moss-live/)

</details>

## 两种模型实测

同一台云端 Windows 主机，分别播放同一句合成语音，打开百炼复核，程序在每一步预览至少 0.85 秒后代为确认。

| 一组配对实测 | 比说完提前多久标出目标 | 说完到首次预览 | 说完到两步回读完成 |
| --- | ---: | ---: | ---: |
| Qwen | 2.10 秒 | 1.35 秒 | 5.04 秒 |
| MOSS | 0.68 秒 | 6.04 秒 | 9.73 秒 |

**第一次演示建议用 Qwen**。这组记录里，预览后的复核、确认和回读分别用了 3.691 秒和 3.697 秒。差距集中在首次预览之前。单次记录无法预测长期表现。[看 18.5 秒原速对照](docs/model-comparison.mp4) · [查阅各次结果、失败记录和计时方法](docs/realtime-comparison.md)

## 编辑图表和 Excel 月报

打开 **图表与 Excel**，依次试 `改成柱状图，图例放到底部`、`图例移到右边`、`C7=280`、`C7=260`。点 **导出 Excel**。打开[可编辑样表](docs/editable-chart.xlsx)，三月应为 260，合计为 1371，图表数据引用 C5 到 C10。导出不需要安装 Office。

[![更改图表类型、图例位置和三月数据](docs/chart.gif)](docs/editable-chart.xlsx)

还可以点 **连续协作**，确认共享图表区，说“请把图表改成橙色的柱状图”。高亮时改口“改成蓝色的柱状图”。图表练习会自动应用变更。开启 Excel 联动后，示例工作簿也会同步变化。

**联动 Excel** 是实验功能，需桌面版 Microsoft Excel。它只新建一份未保存的示例，无法连接已有工作簿。编辑或另存前先点 **结束联动**。云端主机没有安装 Office，已验证实际导出的文件和模拟联动。[查看装有 Excel 的电脑上的验收步骤](docs/validation.md#optional-check-on-a-pc-with-desktop-microsoft-excel)

## 与 Skydive 公开演示对照

| 能力 | 当前 Windows 版 |
| --- | --- |
| 持续看屏 | 只共享选定窗口。Qwen 在提案待处理时暂缓上传，MOSS 使用协商后的编码视频。后续显示的隐私内容也可能被发送。 |
| 原生语音 | 16 kHz 单声道音频直传实时模型。回复显示为文字和标注，暂时没有语音播报。 |
| 边听边做 | 说话时可以先定位。等待确认期间可继续接收语音，修改需等完整提案通过检查。 |
| 屏幕标注 | 本地 WPF 叠层可同时显示最多五个框、圈、箭头或短标签，虚拟指针不会接管系统鼠标。 |
| 实时干预 | 开口打断、F8 跳过、Esc 退出。自动预览期间移动鼠标可取消待办。已派发的操作无法保证撤回。 |

建议先用标准 Windows 控件。坐标可以帮助标注，点击需要匹配到具名控件。自绘界面、管理员窗口和复杂编辑器可能无法识别。密码框禁止写入，共享画面中的敏感信息仍需自己核对。

## 开发与验证

Windows x64 上使用 .NET 10 和 PowerShell 7，运行 `./scripts/test-windows.ps1`。构建产物在 `artifacts/app`。跨平台核心测试使用 `dotnet run --project tests/Groundfly.Tests -c Release`。常规 CI 不读取模型密钥。

[技术架构与参考项目](docs/architecture.md) · [Mermaid 源码](docs/flow.mmd) · [验收步骤](docs/validation.md) · [第三方组件说明](docs/THIRD-PARTY-NOTICES.txt)
