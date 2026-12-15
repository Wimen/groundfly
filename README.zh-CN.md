# Groundfly

[English](README.md) · **简体中文** · [下载 Windows 版](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) · [技术架构](docs/architecture.md) · [验证范围](docs/validation.md)

Groundfly 是一个 Windows 桌面助手预览版，交互参考 [OpenAI Skydive 的公开演示](https://openai.com/index/meet-skydive/)。选中一个应用后，你可以用语音或文字提出要求。助手会标出目标，逐步操作。你可以随时改口或停止。

Windows 客户端负责窗口采集、麦克风、标注、执行和复核。百炼 Qwen Omni Realtime 负责理解语音、图像和自然语言指令。离线时也能用固定格式的文字命令。

![Windows 测试机上的 Groundfly 主窗口](docs/home.png)

## 第一次使用

1. 登录有仓库权限的 GitHub 账号，进入[已通过的 Windows 构建](https://github.com/Wimen/groundfly/actions/workflows/windows.yml)。在页面底部下载 **Groundfly-win-x64**。
2. 解压后打开 `Groundfly.exe`。程序自带运行时，无需安装 .NET 或使用管理员权限。预览版尚未做代码签名，请确认来源，核对包内 `SHA256SUMS.txt`，按设备安全策略运行。发布包另附第三方许可说明。
3. 点击**打开练习窗口**。在“会议便笺”中按 **Ctrl+Alt+G**。也可以在主窗口点击“刷新”，选中要操作的应用后点击“开始协作”。
4. 输入 `圈出 预览` 并按 Enter，看助手能否找到按钮。再依次输入 `输入 产品周会`、`点击 显示议程`、`点击 预览`，每一步核对蓝框和操作内容，再点“确认执行”。练习窗口关闭后不保存内容。

![在独立的会议便笺窗口完成输入和勾选](docs/practice.jpg)

按 **Esc**、点击**停止**或再按一次 **Ctrl+Alt+G** 可结束协作。切出窗口也会停止。已经执行的修改会保留。某些程序在操作后会接管焦点，这时可以再按快捷键唤起助手。

## 悬浮指令栏

![Windows 实际测试中的指令栏](docs/command-bar.png)

| 入口 | 行为 |
| --- | --- |
| 本地 | 使用固定语法，不截图、不开麦、不联网。 |
| 看屏发送 | 确认后仅发送文字和一张窗口截图，不开麦。 |
| 说一句 | 发送确认过的一张截图和一句语音，最多 25 秒。 |
| 连续语音 | 共享麦克风和选定窗口的变化，最长 60 秒，每秒最多一张图。重新开口可以打断待执行的操作。 |
| 标准速度 | 依次切换标准、慢速和快速，调整自动操作前的预览时长。 |
| 确认执行 | 每次只确认当前一步。 |

Enter 优先匹配本地语法。其他文字在已配置百炼时会打开共享预览。按 Ctrl+Enter 可以直接进入看屏预览。在语音过程中编辑文字会停止原会话，新的文字请求会用最新截图开始下一轮。

| 本地输入示例 | 实际效果 |
| --- | --- |
| `指出 预览`、`圈出 预览`、`指向 预览` | 用方框、圆圈或箭头标注，不会点击。 |
| `点击 显示议程`、`click Preview` | 按控件原名查找按钮、复选框等可操作控件。 |
| `输入 你好`、`type Hello` | 在唯一可写的空白输入框中填入文字。已有内容的框会受到保护。 |
| `向下滚动`、`scroll up` | 滚动可用视图。没有合适的滚动接口时，先确认再用翻页键。 |
| `按键 ctrl+f`、`key tab` | 从[固定的按键清单](src/Groundfly.Core/DesktopCommand.cs)中选择一个操作。 |

## 接入百炼

主窗口点击**百炼设置**，填写完整的 API Key。控制台列表中的星号掩码不能用于连接。使用默认的 `qwen3.8-omni-flash-realtime` 时，建议从百炼 API Key 页面复制**左侧按量付费 Base URL**，以 `/compatible-mode/v1` 结尾。程序会识别地域并生成实时接口地址，无需另填空间 ID，也不用手写 WebSocket 地址。留空会使用地域公共地址，部分模型可能不支持。

本次设置只保存在进程内，退出后清除。GitHub 上的密钥只供手动实测使用，下载包里没有密钥。也可以在启动前设置以下环境变量。

| 环境变量 | 填写内容 |
| --- | --- |
| `DASHSCOPE_API_KEY` | 完整的百炼密钥 |
| `DASHSCOPE_BASE_URL` | 对应地域的控制台 Base URL |
| `GROUNDFLY_REGION` | 可选，`cn` 为北京，`sg` 为新加坡 |
| `GROUNDFLY_MODEL` | 可选，默认 3.8，也可用 `qwen3.5-omni-flash-realtime` |

在练习窗口点击“连续语音”，核对画面并同意共享。等到显示“正在听”，说“会议主题输入项目复盘，然后勾选显示议程”。一次最多提议五步。默认每个修改都需要确认。在共享弹窗中，可以仅对本次会话允许自动填空、切换复选框和滚动。自动预览时移动鼠标会取消待执行步骤。按钮点击和快捷键仍需确认。

## 练习中途改口

点击“打开图表示例”，选择“连续协作”并同意共享示例图表。先说“请把图表改成橙色的柱状图”。看到橙色边框时立即说“改成蓝色的柱状图”。示例图表可自动完成修改。也可以完全离线，用按钮或文字练习打断。

![Windows 图表示例界面](docs/groundfly-windows.png)

## 使用边界

- 云端调用可能产生费用。先检查截图，避开密码、付款页面和敏感内容。连续模式中，窗口内随后出现的画面也会上传。密码框禁止写入，但截图不会自动脱敏。
- 每次仅操作一个选中的窗口。常规 Windows 控件支持较好。自绘画布可按模型估计的位置标注，坐标本身不能触发点击。高权限、受保护或部分硬件加速的窗口可能无法采集或操作。
- 请在操作时看着屏幕。点击按钮或发送按键后，仍需检查应用中的实际效果。程序遇到错误就停止，不会自动重试。
- 模型完成本轮解析后才会执行步骤。语音交互的反馈形式是屏幕文字和标注。目前没有合成语音播报。

## 开发和测试

Windows 上使用 .NET 10 SDK 和 PowerShell 7 运行 `./scripts/test-windows.ps1`，构建产物位于 `artifacts/app`。跨平台核心测试用 `dotnet run --project tests/Groundfly.Tests -c Release`。常规构建不读取百炼密钥。[手动实测](https://github.com/Wimen/groundfly/actions/workflows/voice.yml)需要显式允许计费，可参考[验证说明](docs/validation.md)和[百炼官方接入文档](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access)。
