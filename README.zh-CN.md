<p align="center"><img src="docs/icon.png" width="70" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>在 Windows 上，边说边看，随时切换应用。</strong></p>
<p align="center">
  <a href="README.md">English</a> ·
  <a href="#第一次使用">下载 Windows x64 版</a> ·
  <a href="docs/Groundfly-Edge-Notepad-Native.mp4">跨应用实录</a> ·
  <a href="docs/Groundfly-Edge-Notepad.mp4">1080p 中文指令版</a> ·
  <a href="docs/windows-flow.zh-CN.png">技术架构图</a>
</p>

“先别下，指一下棋盘正中心。”看清位置，再让它落子。接着说“切到记事本”，等窗口切过来，再说“请输入开局记录”。同一条悬浮条跟着你切换应用，启动时不用选窗口。

<p align="center"><a href="docs/Groundfly-Edge-Notepad-Native.mp4"><img src="docs/Groundfly-Edge-Notepad-Native.gif" width="780" alt="Edge 上的蓝色箭头指出 H8，接着落一颗黑子。浮条留在桌面上，切到记事本后输入开局记录。"></a></p>

[**看带声音的原速实录**](docs/Groundfly-Edge-Notepad-Native.mp4) · [1080p 中文指令版](docs/Groundfly-Edge-Notepad.mp4) · [实测耗时与失败记录](docs/qwen-continuation.md)

还可以在同一份记事本里连续改稿。先写“项目复盘”，另起一行写“周五下午开会”，把时间改成“周四上午”，最后追加“请准时参加”。[看四轮改稿实录](docs/Groundfly-Notepad-Native.mp4) · [中文指令版](docs/Groundfly-Notepad.mp4) · [自己试一遍](docs/desktop-editing.md#try-one-document) · [体验复查与当前限制](docs/review.zh-CN.md)

两段录像来自第 4 个预览版，均在云端 Windows 上使用真实 Qwen 3.8。每段保持一次连接，四句合成中文语音，保留等待时间，无需逐步点击确认。测试只发送核对过的应用画面。日常使用时，开启桌面共享会发送整个桌面。

两段实录加上两次不录屏的对照，共 16 轮。从说完到出现箭头或预览，中位数 **1.62 秒**。其中 14 次实际操作，从说完到核对完成的中位数 **2.13 秒**。[查看分段计时](docs/review.zh-CN.md#说完后时间花在哪里)

浮条会显示 Windows 核对过的结果。“仅回答，未操作”表示模型只回了文字。等应用完成变化，再说下一句。说话期间按 **F8** 可跳过本轮，按 **Esc** 结束共享。

<details>
<summary>更多演示</summary>

[上一版跨应用演示](docs/Groundfly-Handoff-Native.mp4) · [上一版动图](docs/Groundfly-Handoff-Native.gif) · [当时的六次测试](docs/qwen-handoff.md)

[记事本、连续操作与改口](docs/Groundfly-Qwen-Windows.mp4)使用真实 Qwen。改口一段由测试脚本确认新标题。[查看八次测试记录](docs/qwen-desktop.md)。

[跨应用与五子棋](docs/Groundfly-Windows.mp4)按原速播放。会议便笺使用预设模型事件，[记事本](docs/notepad.mp4)和 [Edge 网页](docs/gomoku.mp4)使用本机指令。

</details>

## 第一次使用

登录 GitHub 后，按用途选择 Windows x64 压缩包。

| 下载 | 适合做什么 | 验证情况 |
| --- | --- | --- |
| [第 4 版 · 演示](https://github.com/Wimen/groundfly/releases/download/untagged-8724dacc52ed160da087/Groundfly-0.4.0-preview.4-win-x64.zip) | 复现上面的录像。需要仓库写入权限。 | [已通过 Windows 启动和真实 Qwen 联调](docs/validation.md#040-preview4) |
| [0.4.0-preview.5 · 测试](https://github.com/Wimen/groundfly/raw/4107d89bb08bd13e7a0f04e4ecb6b35d5f9cc2ba/Groundfly-0.4.0-preview.5-win-x64.zip) | 试试底噪下改口和 F8 取消。需要仓库读取权限。 | [核心检查通过，最终包的 Windows 测试待完成](docs/validation.md#040-preview5) |

1. 解压 ZIP，按[对应版本的校验值](docs/validation.md)核对文件。用普通账户运行 **Groundfly.exe**。两版均包含 .NET，尚未签名，请遵循设备管理要求。
2. 打开空白记事本，点桌面上的翼标或按 **Ctrl+Alt+G**。在浮条中输入 `输入 项目复盘`，按 **Enter**。蓝框会标出编辑区，随后写入“项目复盘”并核对结果。这条指令无需密钥。

<p align="center">
  <img src="docs/dock-new.png" height="70" alt="首次启动，翼标旁有配置按钮">
  &nbsp;&nbsp;<img src="docs/dock-mini.png" height="70" alt="配置后待机只显示翼标">
  &nbsp;&nbsp;<img src="docs/dock-hover.png" height="70" alt="悬停后显示设置和麦克风">
</p>

## 在真实应用里试试

| 想做什么 | 在浮条输入 | 应该看到什么 |
| --- | --- | --- |
| 接着写刚才的笔记 | `另起一行 周五下午开会`，再输入 `上一句改成 周四上午开会` | 保留标题，只改刚写的那一段。在经典记事本的同一个浮条里试试[连续四次编辑](docs/desktop-editing.md)。 |
| 切回刚才的笔记 | `切回记事本` | 恢复已打开的记事本。如果同时开了多个匹配窗口，会列出来让你选。 |
| 标注同名按钮 | `指一下第二个保存，旁边写上先保存草稿` | 找到第二个可识别的“保存”，旁边出现箭头和注释。 |
| 临时改口 | `换成上面那个` | 如果前一个标注仍然有效，箭头会移到上方的同名控件。 |
| 一次讲解几个位置 | `指引 会议主题：先填名称；显示议程：按需勾选；指向 预览：最后查看` | 在[会议便笺示例](docs/validation.md)中，同时出现三个带编号的标记。 |
| 翻页后接着往下 | `向下翻`，再输入 `再往下一点` | 在同一个滚动区域继续翻页。需要模拟键盘时会先询问。 |

**浏览器五子棋**　用 Edge 或 Chrome 打开[在线五子棋](https://playgomokuonline.com/zh-hans/play/)，选择 **与朋友对战**，让 15×15 棋盘完整出现在屏幕上。先试 `在棋盘左上角画个箭头`，再试 `指一下棋盘正中央，旁边写上改到这里`。在空棋盘输入 `在棋盘正中央落一颗黑子` 或 `落子 H8`，就会下第一手。Groundfly 根据屏幕画面定位交点，点击后核对新增棋子的颜色和位置。目前只适配这个网页的本机双人场景。四次[本机指令测试](docs/validation.md#reproducible-windows-evidence)共走了 40 手，全部核对成功。从输入指令到确认落子，中位耗时为 1.21 秒，包含预览时间。

<p align="center"><a href="docs/gomoku.mp4"><img src="docs/gomoku.png" width="720" alt="Groundfly 在真实 Edge 网页里用箭头和文字标出五子棋交点。"></a></p>

### 根据窗口变化分步操作

**仅限本分支构建。** 打开一个表单，在浮条里写下目标，例如“展开详情，在新出现的日期框里填入周五”。点发送按钮旁的 **分步**，或按 **Ctrl+Shift+Enter**。核对窗口预览和接收方，点 **开始分步**。

每次只显示下一步。你点确认后，Windows 核对结果并在清单上打勾，再把更新后的窗口画面交给模型判断下一步。按 **Esc** 可随时结束，已经发出的操作可能仍会生效。

麦克风保持关闭。所选服务会收到文字目标、已核对的步骤和这个窗口的画面，60 秒内最多 5 张，最多操作 4 步，多次请求可能增加费用。等待确认时画面变化、目标重复或结果无法核对时会停止。[查看适用范围和限制](docs/architecture.md#window-tasks)

## 开启实时语音

点翼标旁的 **配置**，进入[模型设置](docs/dock-setup.png)。配置完成后，待机只显示翼标。把鼠标移上去，点麦克风，查看[桌面共享预览](docs/share-desktop.png)，再点 **开始语音**。会话中可以自由切换应用。比如，先打开空白记事本，再切到 Edge。说“请帮我切换到记事本”，等编辑器回到前台，再说“请输入开局记录”。两句话之间不用点浮条。如果 Windows 拒绝切换，从任务栏选择记事本即可。

打开会议便笺时试着说“会议主题输入项目复盘，然后勾选显示议程”。打开 **实时字幕与提前定位**，说话时就可能看到蓝框。关闭字幕后，Qwen 在返回第一个完整步骤时仍能尝试[标出目标](docs/open-skydive.md)。

**临时改口**时，第 5 个预览版能在[持续底噪和短促敲击声](docs/review.zh-CN.md#有底噪时能否改口)中重新检测到说话声，尝试撤掉待执行的预览。轻声说话仍可能漏检。按 **F8** 可跳过本轮，快捷键被占用时可点浮条上的“跳过本轮”。操作一旦发给应用，改口无法将它撤回。

要[演示语音改口](docs/review.zh-CN.md#预览应该留多久)，配置完成后在[设置](docs/settings-qwen.png)里选 **标准 0.85 秒**。默认 0.43 秒，最长 1.5 秒，退出程序后恢复默认值。如果翼标提示[语音已中断](docs/dock-retry.png)，点麦克风重新开始。

如果翼标提示 [**没收到麦克风数据**](docs/dock-microphone.png)，请检查 Windows 默认输入设备和麦克风权限。连续约 3 秒没有收到音频包时，Groundfly 会停止共享。安静不说话也有音频包，可以正常等待。错过提示时，把鼠标停在翼标上即可再看。

| 模型 | 需要配置 | 适合什么场景 |
| --- | --- | --- |
| **Qwen 3.8 Omni**，默认 | 百炼 API Key 即可。可选填专属 Base URL，无需工作空间 ID。 | [同机对照](docs/voice-trials.md)中，操作预览出现得更快。新版根据[改口测试](docs/qwen-corrections.md)调整了语音检测。开启实时字幕会另用转写服务，可能额外收费。 |
| **MOSS-Live 1.1**，实验性 | [MOSS API Key](docs/dock-setup-moss.png) | 内置字幕、连续改口和更高频的视频输入。每次修改仍需确认。 |

两者都可以理解音视频、生成操作步骤。**百炼 decision-model** 是两者共用的可选复核服务，默认关闭。开启后需要百炼密钥和专属 Base URL，也会将请求、步骤和当前应用画面发给百炼。某个平台不可用时，Groundfly 不会自动换到另一个平台。

<details>
<summary>密钥和服务地址</summary>

在设置里粘贴完整密钥。默认只保留到退出。勾选“在本机记住配置”后，密钥会用当前 Windows 账户加密保存。如果使用专属域名，请复制百炼控制台左侧按量付费的 HTTPS 地址，路径以 `/compatible-mode/v1` 结尾，地域与密钥一致。

| 环境变量 | 用途 |
| --- | --- |
| `GROUNDFLY_PROVIDER` | `qwen` 或 `moss`。只提供 MOSS 密钥时使用 MOSS，其余情况默认 Qwen。 |
| `DASHSCOPE_API_KEY` | Qwen 和可选的百炼复核 |
| `DASHSCOPE_BASE_URL` | 可选的专属地址。公共地址可用的模型可能不同。 |
| `GROUNDFLY_REGION` | 北京用 `cn`，新加坡用 `sg` |
| `GROUNDFLY_MODEL` | 默认 `qwen3.8-omni-flash-realtime`，适配器也接受 `qwen3.5-omni-flash-realtime`。 |
| `MOSS_API_KEY` | MOSS-Live 1.1 |

[百炼实时接口](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) · [MOSS Live 接口](https://platform.moss.cn/docs/reference/moss-live/)

</details>

## 随时接管

| 快捷键 | 作用 |
| --- | --- |
| **Ctrl+Alt+G** / **Ctrl+Alt+Shift+G** | 唤出或收起浮条 / 从待机状态打开设置 |
| **Enter** / **Shift+Enter** | 提交指令 / 只预览本机操作，等你确认 |
| 在浮条中按住 **F9** | 本机听写，最长 8 秒。需要兼容的微软简体中文 SAPI 引擎。未识别为短指令的文字保留在输入框。 |
| **Ctrl+Enter** / **Ctrl+Shift+Space** | 预览一张桌面画面和文字 / 预览一张画面并说一句，最长 25 秒 |
| **Ctrl+Shift+Enter** | 预览[单窗口分步任务](#根据窗口变化分步操作)，每一步都等你确认 |
| **F8** / **Esc** | 跳过本轮并继续听 / 停止共享并收起浮条 |

需要打断时，直接说下一句或按 **F8**。如果快捷键被占用，浮条会提示用哪个按钮跳过或停止。开启实时字幕的 Qwen 和带原生转写的 MOSS 收到单独一句“先停一下”时，可以撤下本轮待执行操作。如果一句话停在“点击收藏，改成……”这类改口上，也会尝试暂停，等你重新说完整指令。转写可能迟到，已发出的操作仍需在应用里核对。改口有时只能停下旧动作，收不到新动作时请再说一次。

待机时不采集屏幕和声音。**实时共享包括所有显示器和通知**，单次最长 60 秒。请先关闭敏感内容，云服务可能按量计费。Qwen 每秒最多接收一张 JPEG，MOSS 最高接收每秒五帧的 VP8 视频。回复用文字和屏幕标记呈现，目前没有语音播报。

本机直接指令和 Qwen 的桌面预览模式可以填写空白框、续写或改刚才写的内容、切换复选框、滚动、切到唯一匹配的应用或落一手棋。默认预览 0.43 秒，预览时修改指令或移动鼠标可以打断。普通按钮、快捷键和不确定的目标仍会要求确认。选择 **只做指引** 时，模型只能解释和标注。已发给应用的操作无法靠停止会话撤回。

Groundfly 使用 Windows 辅助功能接口和有限的原生操作。管理员窗口、受保护界面、复杂编辑器和自绘画布可能无法操作。这是一个独立开发的 Windows 预览版，参考了 [Skydive](https://openai.com/index/meet-skydive/)、[Freefall](https://github.com/walidboulanouar/freefall)、[OpenSky](https://github.com/saadkamal/opensky)、[Open Skydive](docs/open-skydive.md) 和 [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness)。

## 技术架构

云端模型理解语音和画面，返回候选操作。Windows 客户端用当前前台应用重新定位目标，负责标注、操作和结果回读。提前出现的蓝框只用于指引。切到另一个应用时，客户端会撤下旧预览，丢弃还在排队的旧画面。

[![Groundfly Windows 实时桌面协作架构](docs/windows-flow.zh-CN.png)](docs/windows-flow.zh-CN.png)

[高清 PNG](docs/windows-flow.zh-CN.png) · [矢量图](docs/windows-flow.zh-CN.svg) · [Mermaid 源码](docs/windows-flow.zh-CN.mmd) · [实现细节](docs/architecture.md) · [Open Skydive 对照分析](docs/open-skydive.md)

## 构建与验证

Windows x64 需要 .NET 10 和 PowerShell 7。运行 `./scripts/test-windows.ps1` 完成构建和测试，输出位于 `artifacts/app`。跨平台核心测试用 `dotnet run --project tests/Groundfly.Tests -c Release`。常规提交测试不使用模型密钥。

也可以从[成功的 Windows 构建](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess)下载 **Groundfly-win-x64**。构建产物可能来自其他提交，请按对应任务里的版本和哈希核对。

[Windows 验收记录](docs/validation.md) · [Skydive 技术报告核对](docs/skydive-notes.md) · [Windows 自动化参考](docs/windows-automation.md) · [Mermaid 源码](docs/flow.mmd) · [第三方许可](docs/THIRD-PARTY-NOTICES.txt)
