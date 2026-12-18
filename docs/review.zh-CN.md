# Groundfly 0.1.0 技术验收说明

[安装和使用](../README.zh-CN.md) · [矢量架构图](windows-flow.zh-CN.svg) · [Mermaid 源码](windows-flow.zh-CN.mmd) · [代码索引](architecture-review.md) · [验证范围与方法](validation.md)

![Groundfly Windows 客户端与 Qwen 的双工协作](windows-flow.zh-CN.png)

图中蓝色区域是云端模型。Windows 本地处理采集、标注、控件定位、输入和结果核对。WebView2 运行独立的 WebRTC 连接，麦克风与桌面视频分轨传输，指令和回执走数据通道。每次只对已经核对过的目标执行一次操作。

## Windows 客户端的能力与边界

下面按声音、画面和操作的传递过程，列出 0.1.0 可以在客户端核对的能力。

| 环节 | 当前实现 | 仍有的差距 |
| --- | --- | --- |
| 主程序与本地执行 | 一个 Windows 程序管理悬浮条、授权、快捷键。媒体组件在独立线程和 WebView2 进程中运行。 | 退出主程序后，桌面协作随之停止。 |
| 声音与画面 | 持续采集麦克风并合成多屏桌面，主操作屏放大。WebRTC 优先协商 Opus 和 H.264，也可用 VP8。 | 视频目标每秒 2 帧。没有自定义 SEI、主动请求关键帧或硬件编码保证。 |
| 动作与标注 | 收到参数片段就能预览文字和标记。WPF 透明层绘制箭头、圆、方框和便签，支持后续调整。 | 使用 Qwen 工具协议。输入文字前等待完整指令。尚无通用拖拽、任意长按或自由笔迹。 |
| 用户接管 | 新语音、F8 或焦点变化可淘汰旧指令。普通持续任务换窗后先暂停。继续时重新获取画面。区分已发出、已验证和结果未知。 | 客户端掌握本地画面时序，无法确定模型实际选了哪一帧。已发出的操作可能生效，结果不明就停。 |
| 任务上下文 | 同一连接保留目标、修正指令、已核对步骤和交接次数。任务结束后，工具配置恢复成功且没有相互冲突的语音时，可以接着对话。 | 当前上下文在内存中。断开后没有持久任务队列或跨会话工作笔记。 |
| Windows 无障碍 | 对符合条件的 Chromium 和 Electron 前台窗口主动请求无障碍信息，再读控件树。用于定位、判断状态和回读。 | 部分自绘内容只提供像素。CDP 用于独立测试浏览器，日常使用无须开调试端口。 |

## 从 Joyride 可以核对什么

[Joyride 的 35 秒演示](https://github.com/fundotinc/joyride/tree/866734f6b32d6aefb258a7bd912795cda7bc5e1e#readme)里，用户只启动一次，随后连续要求拍照、打开 Instagram、选刚才的照片、写字、加贴纸。约 24 秒，用户又要求把刚才写的字挪好看点，画面中的文字随之移动。这里要区分两种操作。

* **给人看的提示**可以随时更新、清除，无须点击应用。Groundfly 在透明层显示这种文字。
* **改动应用里的对象**需要重新找到对象，再执行手势。[Joyride 的拖动](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/android.mjs#L316-L354)把按下、移动和释放绑定到同一手势，超时或接管就终止。Groundfly 还没有通用拖动能力。

[Joyride 的会话处理](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/session.mjs#L196-L215)把动作批次和标注更新分开接收。[指令缓冲区](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/commands.mjs#L174-L232)先保存分片，等完整的 `ready` 到达再允许输入。语音模式下，[结束这一轮和挂断](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/runtime/skydive/commands.mjs#L349-L360)也分别处理。这份 Android 客户端代码能说明它怎样消费消息，无法证明官方客户端的全部行为或云端采用了几个模型。

在 Groundfly 开发分支中，用户可以说「在这里留一句说明」而不触发鼠标，也可以只结束当前任务，接着发起下一件事。[这段 142 秒的实测](voice/voice-early-turns.mp4)里，用户有两次没等提示就落子。助手都接着下了，到终局报出结果后，仍在同一连接上收音。[七次应手](validation.md#playing-through-early-replies)的中位用时是 7.10 秒，其中一次因落点冲突重新判断，用了近 13 秒。测试参与者负责选站和设置双人模式。正式版 0.1.0 仍需要用户自己点击画布。

[另一局 119 秒的原速录像](voice/voice-aside.mp4)记录了用户中途提问的过程。00:47，棋盘右侧出现「你先下黑棋，我等你落子。」01:11，模拟用户问双方胜率。模型在问题结束后 1.72 秒给出回答，旁注写着「目前无法判断双方的实时胜率。」这句回答没有触发点击或新计划。随后用户落子，Omni 继续下白棋。网站判黑胜后，Groundfly 回到语音协作。四次应手的中位用时为 7.61 秒。[同一版也有只回文字而停住的情况](validation.md#a-spoken-question-during-visual-waiting)。目前需要用户选站并设置双人模式。

Joyride 在 [H.264 中写入采集时间](https://github.com/fundotinc/joyride/blob/d30f86292e4580c4727d304abb671d8a27bccb26/kernel/service/src/inc/fun/joyride/skydive/SkydiveVideo.kt#L7-L25)，用服务端返回的时间核对具体画面。Qwen 的公开工具调用协议没有承诺逐动作回传这个时间。Groundfly 在用户接管后丢弃旧提议，重新取图、核对前台和本地变化。仅凭视频持续发送，不能推断模型已经看见刚才的操作。

## 增量指令与执行回执

语音请求、草稿和实际输入分开记录。Qwen 在数据通道上发送工具参数片段，Groundfly 把它们映射到本地状态。一次语音可能提出多步操作。

| 层级 | 状态变化 | 边界 |
| --- | --- | --- |
| [整句意图](../src/Groundfly.Core/LiveIntent.cs) | `Begin` → 零次或多次 `Delta` → `Ready` → `Completed`。在活动阶段可转为 `Cancelled`。 | 起点绑定语音轮次和桌面版本，语音结束时锁定当时可用的画面。较新的画面不能替旧指令补授权。 |
| [文字预览](../src/Groundfly.Core/DraftPreview.cs) | `Begin` → `Delta` → `Ready`。改口、错配或撤销会清掉预览。 | 只展示通过检查的首步文字片段，位置在[悬浮条状态行](../src/Groundfly.Windows/DesktopDraftPreview.cs)。此处的 Ready 仅表示预览参数已齐。 |
| [每一步的结果](../src/Groundfly.Core/DesktopProgress.cs) | `Proposed` → `Dispatched` → `Verified` 或 `Unknown`。已满足记为 `Satisfied`。 | 只有匹配的完整指令通过当前窗口检查后才能申请执行。已发出不等于成功，未知结果不自动重试。 |

例如，用户说「输入项目复盘，再勾选显示议程」。模型生成文字期间，悬浮条可以先显示「项目…」。这时改口，原草稿会消失，不会把半句话写进文档。如果标题已经写入且核验成功，在勾选前接管，第一步保留，第二步取消，回执区分两者。

[意图状态用例](../tests/Groundfly.Tests/LiveIntentTests.cs) · [草稿分片与撤回用例](../tests/Groundfly.Tests/DraftPreviewTests.cs) · [部分执行回执用例](../tests/Groundfly.Tests/DesktopReceiptTests.cs)

## 实测结果与验收边界

**测试连接。** 在设置里点击「测试连接」，程序使用内置语音和随机测试码验证 [Qwen 的实际回复](https://github.com/Wimen/groundfly/actions/runs/50241445232)。测试不开麦、不共享桌面。通过后仍需在实际协作中核对麦克风权限和采集效果。

**连接是否真的双工。** 保持同一连接，播放合成语音并更新桌面。接收端要能解码画面，看到真实输入后的文字，音频包仍在流动，工具回执能够对应原始调用。此项可用本地 Chromium 和脚本对端重复验证。

**模型是否能看到新画面。** 首次操作后生成随机编号，不把编号写进回执。[再说一句时](https://github.com/Wimen/groundfly/actions/runs/50221595562)，模型读对了新编号并调用工具。用户保持安静时，[更新工具](https://github.com/Wimen/groundfly/actions/runs/50221870244)和[切换语音检测模式](https://github.com/Wimen/groundfly/actions/runs/50222289628)两次都返回了旧编号。持续送出视频不代表模型每次推理都采用最新画面。

**安静时能否继续。** 持续任务等待画面变化时，客户端优先核对可见控件。无法确认时，通过独立 WebSocket 请同一模型只读一帧已经共享的画面。原 WebRTC 会话收到带画面编号的观察结果后决定下一步。用户主动要求「等我说继续」时暂停看屏，保持听音。

两次实测都只说一句话，等模型决定等待之后才显示随机六位数。[可见按钮](https://github.com/Wimen/groundfly/actions/runs/50245562624)出现后 2.88 秒核实写入，[纯画面数字](https://github.com/Wimen/groundfly/actions/runs/50244091536)出现后 5.19 秒核实写入。两次均只写入一次。这里记录的是独立测试窗口的单次结果，不能推断任意网站都能持续协作。

**Windows 操作是否可靠。** [同一连接上的两轮实测](https://github.com/Wimen/groundfly/actions/runs/50223006823)使用合成语音、真实 Qwen 服务和独立的 Windows 测试窗口。第一句结束后 1.69 秒显示预览，2.89 秒核实文字已写入，第二句结束后 1.53 秒圈出新出现的随机按钮。这是单次记录，不含建立连接的时间。实体麦克风、扬声器回声、多台物理屏幕的混合缩放和 Microsoft Office 仍需实机验证。

**用户交还控制权后能否继续。** [真实模型持续任务](https://github.com/Wimen/groundfly/actions/runs/50225348944)在同一条连接上完成了「填入标题 → 等我说继续 → 结束任务」。本地实际写入一次，独立核对一次。等待期间没有提交新画面，麦克风继续发送音频。听到「继续」后，客户端把新观察和进度一起回复给本轮语音调用，避免沿用旧指令。

**结束一个任务后能否接着说。** [三轮实测](https://github.com/Wimen/groundfly/actions/runs/50227130479)在前两句之后恢复了普通桌面工具。第三句说完约 2 秒，新生成的按钮被圈出。整个过程只启动一次音频输入、写入一次标题。实测固定采集独立窗口，未测试实体麦克风和跨屏切换。

**从语音到实际操作。** [打开浏览器](https://github.com/Wimen/groundfly/actions/runs/50228821602)时，合成语音结束后 1.86 秒显示预览，4.02 秒确认新开的 Edge 窗口在前台。操作只执行一次，连接继续传输音频。[放大系统文字](https://github.com/Wimen/groundfly/actions/runs/50228825424)时，Qwen 给出调大指令后，语音连接关闭，由 Windows 客户端接手。预览没有改动设置，模拟点击一次「应用」后，滑块和保存值均为 110%，最后核实已还原至 100%。这两次实测向模型发送了合成语音和无提示背景图，未发送真实设置页面。

**真实记事本输入。** [语音听写](https://github.com/Wimen/groundfly/actions/runs/50230220553)只发送空白文档的固定画面和合成语音，1.79 秒显示预览，2.76 秒核实「项目复盘」和光标位置。用户接手时，[十次离线复验](https://github.com/Wimen/groundfly/actions/runs/50229394547)均保留了用户输入。单屏下，如果只有系统任务栏画面变化，客户端会额外核对整个工作区、前台编辑器和输入记录。只有向空白原生编辑器直接输入的一步指令可以使用这份证据。

**离线应用验证。** [Edge 和记事本](https://github.com/Wimen/groundfly/actions/runs/50223571548)、[系统文字从 100% 调到 110%、120% 再逐步还原](https://github.com/Wimen/groundfly/actions/runs/50227200215)和 [LibreOffice 文档、表格的格式保存](https://github.com/Wimen/groundfly/actions/runs/50223981438)在 Windows 上通过。这里使用回放或测试指令，未验证真人对这些应用发出语音时的模型表现。

## 如何解释演示结果

持续任务使用同一套动作定义。模型可以在画面上指出一个位置，用户点击后说「继续」，客户端再检查当前界面。已移除按特定网站识别棋盘、推算轮次和执行落子的代码。这个版本不能独立完成一整局网页对弈。
