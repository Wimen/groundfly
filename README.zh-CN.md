<p align="center"><img src="docs/icon.png" width="70" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>在 Windows 上，边说边看，随时切换应用。</strong></p>
<p align="center">
  <a href="README.md">English</a> ·
  <a href="#第一次使用">下载 Windows x64 版</a> ·
  <a href="docs/v0.1.0/Edge-Notepad-Native.mp4">跨应用实录</a> ·
  <a href="docs/Gomoku-Match.mp4">五子棋实录</a> ·
  <a href="docs/windows-flow.zh-CN.png">技术架构图</a>
</p>

“打开浏览器，陪我下一盘五子棋，我先手。”

Groundfly 打开 Edge，在棋盘旁写下“你先下黑，我执白”。你下完一手，它会先圈出准备下的位置，再落子。语音开局后，随时可以说“先等等”。按 **Esc** 结束。

<p align="center"><a href="docs/Gomoku-Match.mp4"><img src="docs/gomoku-move.png" width="740" alt="白棋已有四子相连，Groundfly 先在棋盘上圈出 H9，在旁边写下“我下 H9”，此时尚未落子。"></a></p>
<p align="center"><a href="docs/Gomoku-Match.mp4">原速实录 · 41 秒</a> · <a href="docs/gomoku-invitation.png">开局提示</a> · <a href="docs/review.zh-CN.md">实测与限制</a></p>

配好 Qwen 后，可以[从桌面开局，也可以在已打开的棋盘上对弈](#让-groundfly-等你操作)。想先试试悬浮条，直接输入「打开记事本」或「把系统字体放大」就行，不需要密钥。

<details>
<summary>更多实录 · 从 Edge 切到记事本，连续四轮改稿</summary>

先说“指一下棋盘正中心”，看清位置后再让它落子。接着说“切到记事本”，等窗口切过来，再说“请输入开局记录”。[看带声音的原速实录](docs/v0.1.0/Edge-Notepad-Native.mp4) · [1080p 中文指令版](docs/v0.1.0/Edge-Notepad.mp4)

也可以在同一份记事本里连续改稿。先写“项目复盘”，另起一行写“周五下午开会”，把时间改成“周四上午”，最后追加“请准时参加”。[看四轮改稿实录](docs/v0.1.0/Notepad-Native.mp4) · [中文指令版](docs/v0.1.0/Notepad.mp4) · [自己试一遍](docs/desktop-editing.md#try-one-document)

这两段用[较早的构建](https://github.com/Wimen/groundfly/commit/b4b3b70de6f0ff50727bc5cdfba5d2bcdd368026)在云端 Windows 录制。每段用一条真实 Qwen 连接，连续听四句合成普通话。只记录指定窗口和浮条，保留了实际等待时间。[逐句计时与测试条件](docs/validation.md#voice-on-windows)

</details>

## 第一次使用

[**下载 Windows x64 安装包**](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123817329) · [免安装包](https://github.com/Wimen/groundfly/actions/runs/50067905941/artifacts/17123668770) · [文件校验与验收](docs/validation.md#current-windows-build)

**安装包建议从桌面开局。** 下载版支持默认棋盘对弈、语音暂停、继续和结束。上方实录使用更新的源码，增加了落子后立即显示坐标，并修复了第二个网站的终局识别。

请登录有仓库访问权限的 GitHub 账号。两个包里的程序相同，已内置 .NET，尚未签名。更新前先退出旧版。链接于 2027 年 1 月 16 日到期，之后可查看[最新通过的 Windows 构建](https://github.com/Wimen/groundfly/actions/workflows/windows.yml?query=branch%3Amain+event%3Apush+is%3Asuccess)。

1. 解压安装包，双击 **Groundfly-Setup.exe**，点[安装](docs/windows-setup.png)，再点[完成](docs/windows-ready.png)。桌面上会出现翼标。程序只安装到当前账户，默认不创建桌面快捷方式，也不会开机自启。以后从「开始」菜单打开。使用免安装包时，解压到新目录，双击 **Groundfly.exe**。
2. 点桌面上的翼标或按 **Ctrl+Alt+G**，输入 `打开浏览器` 并按 **Enter**。等浏览器出现在前台，再唤出浮条输入 `打开记事本`。这两步都无需密钥。
3. 如果记事本恢复了上次的文档，先新建空白页。再次唤出浮条，输入 `输入 项目复盘` 并按 **Enter**，查看文字是否写进了编辑区。

第一次启动会在翼标旁显示[快速上手](docs/quick-start.png)。关掉后，右键翼标选 **快速上手** 就能再看。

**完全退出**时，把鼠标移到翼标上，点最右边的 [**×**](docs/dock-new-hover.png)。也可右键翼标选择 **退出 Groundfly**。按 **Esc** 会结束共享并收起浮条，程序仍在待机。重复双击只会保留一份翼标。

<p align="center">
  <img src="docs/dock-new.png" height="70" alt="首次启动，翼标旁有配置按钮">
  &nbsp;&nbsp;<img src="docs/dock-mini.png" height="70" alt="配置后待机只显示翼标">
  &nbsp;&nbsp;<img src="docs/dock-hover.png" height="70" alt="悬停后显示设置、麦克风和退出">
</p>

## 在真实应用里试试

**调整系统文字大小**　在浮条输入 `把系统字体放大`，无需密钥。Windows 会打开「辅助功能 → 文字大小」。如果原来是 100%，浮条会显示 **100% → 110%**。点 **应用** 后才会调整，按 **Esc** 则保留原值。改好后，点浮条上的 [**还原**](docs/text-size-restore.png) 就能回到原先的比例。收起浮条后，也可以输入 `把系统字体恢复到100%`，将数字换成你的原值。支持 100% 至 150%，只调整当前账户的系统文字。如提示手动调整，请在系统设置中拖动滑块并点「应用」。[查看实际提示](docs/text-size.png) · [查看 Windows 调整前后对比](docs/review.zh-CN.md#调大以后能还原到多少)

**打开或切换应用。** `打开浏览器` 会优先使用受支持的默认浏览器，也可以说 `打开 Edge`、`打开 Chrome` 或 `打开火狐浏览器`。有匹配的窗口就切过去，有多个先让你选，没有才启动。`切到浏览器` 只找已打开的窗口。

也可以试 `打开计算器`、`打开画图`、`打开文件资源管理器`，或已安装的 Word、Excel 和 PowerPoint。部分其他应用可通过开始菜单的完整名称找到，启动前需要确认。[支持范围](docs/windows-automation.md#opening-an-application)

**再试屏幕便签。** 点翼标，在浮条逐句输入下面的指令，每句按一次 Enter。无需密钥。文字浮在应用上方，文档内容保持不变。

```text
屏幕便签 听得见
放大一点
改成红色
改成「准备好了」
移到右上角
清掉
```

连续语音也能提出这些请求。语音效果取决于模型，下面的文字命令可以直接在本机使用。

| 想做什么 | 在浮条输入 | 应该看到什么 |
| --- | --- | --- |
| 接着写刚才的笔记 | `另起一行 周五下午开会`，再输入 `上一句改成 周四上午开会` | 保留标题，只改刚写的那一段。在经典记事本的同一个浮条里试试[连续四次编辑](docs/desktop-editing.md)。 |
| 切回刚才的笔记 | `切回记事本` | 恢复已打开的记事本。如果同时开了多个匹配窗口，会列出来让你选。 |
| 标注同名按钮 | `指一下第二个保存，旁边写上先保存草稿` | 找到第二个可识别的“保存”，旁边出现箭头和注释。 |
| 临时改口 | `换成上面那个` | 如果前一个标注仍然有效，箭头会移到上方的同名控件。 |
| 一次讲解几个位置 | `指引 会议主题：先填名称；显示议程：按需勾选；指向 预览：最后查看` | 表单上能找到这三个控件时，同时显示三条带编号的指引。 |
| 翻页后接着往下 | `向下翻`，再输入 `再往下一点` | 在同一个滚动区域继续翻页。需要模拟键盘时会先询问。 |

试着对一组指引说“把第二个标注改成红色”“第二个改成「按需开启」”“第二个移到左边”。用 `把第一个清掉` 移除第一条后，第二条依然是 ②。说明文字会避让悬浮条和控件，箭头仍指向原来的目标。

**浏览器五子棋**　用 Edge 或 Chrome 打开[在线五子棋](https://playgomokuonline.com/zh-hans/play/)，选择 **与朋友对战**，让 15×15 棋盘完整出现在屏幕上。先试 `在棋盘左上角画个箭头`，再试 `指一下棋盘正中央，旁边写上改到这里`。在空棋盘输入 `在棋盘正中央落一颗黑子` 或 `落子 H8`，就会下第一手。Groundfly 根据屏幕画面定位交点，点击后核对新增棋子的颜色和位置。这种指定坐标的单步操作目前只适配这个网页的本机双人模式。[看指定位置落一子的实录](docs/v0.1.0/Edge-Notepad-Native.mp4)。

### 让 Groundfly 等你操作

**从桌面开局**　点麦克风，说「打开浏览器，陪我下一盘五子棋，我先手」。保留默认的「预览后自动点击或输入」。如果之前改了模式，按住 Shift 点麦克风，选「预览后执行」，关闭「操作复核」。Groundfly 会打开 Edge，进入[在线五子棋](https://playgomokuonline.com/zh-hans/play/)，选择「与朋友对战」。也可以在浮条输入同一句话，按 Enter 预览。

**在当前页对弈（最新源码）**　用 Edge 或 Chrome 打开[另一个实测棋盘](https://mountmyj.github.io/gomoku/)，选「双人对弈」。让木色 15×15 棋盘和模式选项完整可见，在浮条输入 `就在这个棋盘上陪我下一盘五子棋，我先手`。看不清棋盘或无法确认模式时，Groundfly 会停留在原页。

**你下黑棋**　等棋盘旁出现提示再下第一手。Qwen 自己选白棋位置。Groundfly 在落子前先圈出交点，写明准备下在哪里。预览期间移动鼠标可以暂停，点「继续」会重新看盘。已经发出的点击无法撤回。

**语音开局，麦克风保持开启。** 可以说「先等等」「继续」「结束这局」。[语音打断实测](https://github.com/Wimen/groundfly/actions/runs/50070945699/job/154366021317)中，第一手白棋的预览被撤下，继续后才落子，结束后没有追加点击。打字开局不启用麦克风。按 **Esc** 或点 **×** 都能结束对局。

[41 秒原速实录](docs/Gomoku-Match.mp4)从空棋盘开始，无声。这次从说完邀请到看到先手提示用了 14.6 秒。独立测试程序随机下黑棋，Qwen 选择每手白棋。[这局](https://github.com/Wimen/groundfly/actions/runs/50070939736/job/154368341805)从黑棋落下到白棋核对完成的中位数约 3.45 秒。[查看落子核对方式和测试边界](docs/validation.md#one-invitation-on-the-public-board)。

还可以打开空白记事本，输入 `持续协作 等我输入四位数字，记住它，等我清空后倒序填回来，核对后结束`。看到提示后，先在记事本里输入数字，等它看完提示你清空，再清空文档。

### 根据窗口变化分步操作

打开一个表单，在浮条里写下目标，例如“展开详情，在新出现的日期框里填入周五”。点发送按钮旁的 **分步**，或按 **Ctrl+Shift+Enter**。核对窗口预览，点 **开始分步**。

每次只显示下一步。你点确认后，Windows 核对结果并在清单上打勾，再把更新后的窗口画面交给模型判断下一步。按 **Esc** 可随时结束，已经发出的操作可能仍会生效。

每个分步任务只连接一次 Qwen，等待确认时保持连接，麦克风全程关闭。百炼会收到文字目标、已核对的步骤和窗口画面，并可参考本次任务中先前的画面。每次新任务都要重新预览，与桌面语音授权相互独立。

从授权起最多 60 秒、5 张图、4 步操作。每轮请求都可能计费。窗口标题变化、等待确认时画面变化、目标重复、连接中断或结果无法核对时会停止。应用在标题上加了未保存标记，也会触发停止。已发出的操作不会自动重试。[查看适用范围和限制](docs/architecture.md#window-tasks)

## 开启实时语音

1. 点翼标旁的 **配置**，在[设置](docs/dock-setup.png)里填入 Qwen 的百炼 API Key，点 **完成配置**。配置完成后，待机只显示翼标。
2. 把鼠标移到翼标上，点麦克风。如果 Windows 提示麦克风权限或设备问题，按引导设置后再点一次。第一次会看到[桌面协作授权](docs/share-desktop.png)。确认麦克风、屏幕和桌面操作权限，点 **允许并开始**。点蓝色的操作说明可以改成只做指引或逐步确认。
3. 看到“正在听”，说“请帮我打开浏览器”。等浏览器来到前台，说“请帮我打开记事本”。确认当前是空白页，再说“请输入项目复盘”。每次等上一步完成，两句话之间不用点浮条。[查看三轮测试](docs/validation.md#opening-apps-by-voice)

**以后点一下麦克风就开始。** 授权和操作方式会保存在当前 Windows 账户下。更换服务地址、密钥或屏幕布局后会重新询问。按住 **Shift** 点麦克风可临时改选操作方式、字幕或额外复核，后两项不会自动沿用。在[设置](docs/settings-voice-grant.png)里点 **撤销授权** 可恢复首次询问。带截图的文字请求和单句语音仍会单独询问。

听音时，状态行只显示“正在听”。鼠标移到状态文字或“共享中”上可以查看共享范围和权限。最后十秒会提示“即将结束”。结束按钮始终可见。切换应用会撤下旧请求，即使切回原窗口也不会恢复。等新画面就绪后再说下一句。

打开 **实时字幕与提前定位** 后，说话时就可能看到蓝框。关闭字幕后，Qwen 在返回第一个完整步骤时仍能尝试[标出目标](docs/open-skydive.md#one-utterance-two-steps)。

**临时改口**时，趁预览还在，直接说出新的要求。Groundfly 检测到说话声后会尝试取消原来的操作。[有底噪时也能打断](docs/review.zh-CN.md#可以怎样体验)，但声音太轻可能漏检。按 **F8** 或点浮条上的“跳过本轮”也能取消预览。已经发给应用的操作无法撤回。

要[演示语音改口](docs/review.zh-CN.md#预览应该留多久)，配置完成后在[设置](docs/settings-qwen.png)的「操作速度」里选 **正常**。需要更多时间可以选 **慢**。退出后恢复默认的 **快**。如果翼标提示[语音已中断](docs/dock-retry.png)，点麦克风重新开始。

遇到[麦克风权限提示](docs/microphone-denied.png)，点 **打开系统设置**，允许麦克风访问并开启“允许桌面应用访问麦克风”。如果[没有检测到麦克风](docs/microphone-missing.png)，到 **系统 → 声音 → 输入** 检查设备。设置好后回来再点一次麦克风。

如果翼标提示 [**没收到麦克风数据**](docs/dock-microphone.png)，请检查 Windows 默认输入设备和麦克风权限。连续约 3 秒没有收到音频包时，Groundfly 会停止共享。安静不说话也有音频包，可以正常等待。错过提示时，把鼠标停在翼标上即可再看。

桌面语音使用 **Qwen 3.8 Omni**。只需一把百炼密钥，无需工作空间 ID。实时字幕和操作复核默认关闭。启用复核需配置专属 Base URL，百炼的决策模型会收到请求、操作步骤和当前应用画面。

<details>
<summary>密钥和服务地址</summary>

在设置里粘贴完整密钥。默认只保留到退出。勾选“在本机记住配置”后，密钥会用当前 Windows 账户加密保存。如果使用专属域名，请复制百炼控制台左侧按量付费的 HTTPS 地址，路径以 `/compatible-mode/v1` 结尾，地域与密钥一致。

| 环境变量 | 用途 |
| --- | --- |
| `DASHSCOPE_API_KEY` | Qwen 和可选的百炼复核 |
| `DASHSCOPE_BASE_URL` | 可选的专属地址。公共地址可用的模型可能不同。 |
| `GROUNDFLY_REGION` | 北京用 `cn`，新加坡用 `sg` |
| `GROUNDFLY_MODEL` | 默认 `qwen3.8-omni-flash-realtime`，适配器也接受 `qwen3.5-omni-flash-realtime`。 |

[百炼实时接口](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access)

</details>

## 随时接管

| 快捷键 | 作用 |
| --- | --- |
| **Ctrl+Alt+G** / **Ctrl+Alt+Shift+G** | 唤出或收起浮条 / 从待机状态打开设置 |
| **Shift + 点麦克风** / 翼标旁的 **×** | 仅调整本次协作选项 / 完全退出程序 |
| **Enter** / **Shift+Enter** | 提交指令 / 只预览本机操作，等你确认 |
| 在浮条中按住 **F9** | 本机听写，最长 8 秒。需要兼容的微软简体中文 SAPI 引擎。未识别为短指令的文字保留在输入框。 |
| **Ctrl+Enter** / **Ctrl+Shift+Space** | 预览一张桌面画面和文字 / 预览一张画面并说一句，最长 25 秒 |
| **Ctrl+Shift+Enter** | 预览[单窗口分步任务](#根据窗口变化分步操作)，每一步都等你确认 |
| **F8** / **Esc** | 跳过普通语音对话的本轮请求 / 停止共享并收起浮条 |

在普通语音对话中，直接说下一句或按 **F8** 可以打断。如果快捷键被占用，浮条会提示用哪个按钮跳过或停止。开启实时字幕后，Qwen 收到单独一句“先停一下”时，可以撤下本轮待执行操作。如果一句话停在“点击收藏，改成……”这类改口上，也会尝试暂停，等你重新说完整指令。转写可能迟到，已发出的操作仍需在应用里核对。改口有时只能停下旧动作，收不到新动作时请再说一次。

待机时不采集屏幕和声音。**普通语音对话会共享所有显示器、可见通知和麦克风声音**，单次最长一分钟。开始持续协作后，麦克风继续开启，按任务需要发送新画面，任务最多持续三分钟。请先关闭敏感内容。云服务可能按量计费。回复用文字和屏幕标记呈现，目前没有语音播报。

本机直接指令和 Qwen 的桌面预览模式可以填写空白框、续写或改刚才写的内容、切换复选框、滚动、打开常用应用、切到唯一匹配的窗口或落一手棋。预览时修改指令或移动鼠标可以打断。普通按钮、快捷键和不确定的目标仍会要求确认。选择 **只做指引** 时，模型只能解释和标注。已发给应用的操作无法靠停止会话撤回。

Groundfly 使用 Windows 辅助功能接口和有限的原生操作。管理员窗口、受保护界面、复杂编辑器和自绘画布可能无法操作。这是一个独立开发的 Windows 应用，参考了 [Skydive](https://openai.com/index/meet-skydive/)、[Freefall](https://github.com/walidboulanouar/freefall)、[OpenSky](https://github.com/saadkamal/opensky)、[Open Skydive](https://github.com/Valen-Team/open-skydive) 和 [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness)。

## 技术架构

云端模型理解语音和画面，返回候选操作。Windows 客户端用当前前台应用重新定位目标，负责标注、操作和结果回读。提前出现的蓝框只用于指引。切到另一个应用时，客户端会撤下旧预览，丢弃还在排队的旧画面。

[![Groundfly Windows 实时桌面协作架构](docs/windows-flow.zh-CN.png)](docs/windows-flow.zh-CN.png)

[高清 PNG](docs/windows-flow.zh-CN.png) · [矢量图](docs/windows-flow.zh-CN.svg) · [Mermaid 源码](docs/windows-flow.zh-CN.mmd) · [实现细节](docs/architecture.md) · [实时交互设计](docs/open-skydive.md#one-utterance-two-steps)

## 构建与验证

桌面版只提供 Qwen。MOSS 适配器保留在[开发对照测试](docs/voice-trials.md)中。原来选择 MOSS 的用户需在新版设置里填写百炼密钥。

Windows x64 需要 .NET 10 和 PowerShell 7。运行 `./scripts/test-windows.ps1` 完成构建和测试，输出位于 `artifacts/app`。跨平台核心测试用 `dotnet run --project tests/Groundfly.Tests -c Release`。常规提交测试不使用模型密钥。

[文档目录](docs/README.md) · [Windows 验收记录](docs/validation.md) · [Skydive 技术报告核对](docs/skydive-notes.md) · [Windows 自动化](docs/windows-automation.md) · [英文 Mermaid 源码](docs/flow.mmd) · [第三方许可](docs/THIRD-PARTY-NOTICES.txt)
