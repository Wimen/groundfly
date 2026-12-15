# Groundfly

[English](README.md) · **简体中文** · [技术架构](docs/architecture.md) · [Windows 构建](https://github.com/Wimen/groundfly/actions/workflows/windows.yml)

Groundfly 是一个 Windows 桌面助手原型。你可以让它在另一个应用里指出控件、预览操作，执行前随时改口。

目标是复现 [Skydive 发布演示](https://openai.com/index/meet-skydive/)里的协作体验。用户在真实应用里边看边说，助手在屏幕上标出目标、动手操作。用户中途改主意，助手就从当前画面接着做。现阶段分两条路径验证。

| 模式 | 已实现 | 当前范围 |
| --- | --- | --- |
| 桌面 | 悬浮指令栏、屏幕高亮、确认后点击或输入 | 一次选一个窗口，要求应用支持 Windows UI Automation，修改前需手动确认 |
| 图表 | 多步改图、打断、改口，另有可选的 Qwen 实时语音接入 | 自带图表和六个控件，每次连接接收一句语音 |

## Windows 11 x64 试用

在 [Windows validation](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) 打开一次成功的构建，下载 **Groundfly-win-x64**。解压整个 ZIP，运行 `Groundfly.exe`。这是未签名的自包含开发版，离线试用免管理员权限、免 API Key。构建产物保留 7 天。

### 在其他应用里指出控件

保持 Groundfly 运行，切换到目标应用，按 **Ctrl+Alt+G**。指令栏显示所选窗口的进程名。按 Enter 定位，先看蓝框，再决定是否执行。

![Windows 跨进程测试中的悬浮指令栏](docs/command-bar.png)

| 指令示例 | 预期结果 |
| --- | --- |
| `指出 文件` 或 `point File` | 按应用中控件的无障碍名称精确匹配，只标出位置。 |
| `点击 预览` 或 `click Preview` | 找到唯一可用的按钮或复选框。点击「确认执行」后触发。 |
| `输入 你好` 或 `type Hello` | 定位唯一的空白可写输入框，排除密码框。点击「确认执行」后填入。 |

请先确认目标按钮的实际作用。修改指令会清除旧预览，按 Esc、再按快捷键或切换窗口可退出。已经执行的动作不会自动撤回。文字模式全程在本机运行。部分应用执行后会接管焦点，按快捷键可再次唤出指令栏。

### 在图表里打断操作

![Windows 自动测试里改口后的图表](docs/groundfly-windows.png)

1. 点「指出柱状图在哪里」，观察高亮，图表保持不变。
2. 点「改成柱状图，图例放右边」。
3. 在「右侧」高亮时点「等等，图例放到底部」。已经改好的柱状图保留，原先移到右侧的动作取消。
4. 也可以在下次操作中按 Esc 停止。点「恢复初始图表」重新开始。

图表的离线文字指令使用固定词表，支持折线图和柱状图、图例位置、蓝色和橙色。

## 可选语音测试

应用只要求填写 `DASHSCOPE_API_KEY`。在解压目录中打开 PowerShell 7，执行以下命令。不要把密钥写入代码、聊天或日志。

```powershell
$env:DASHSCOPE_API_KEY = Read-Host "DashScope API key" -MaskInput
try {
    Start-Process -FilePath .\Groundfly.exe
} finally {
    Remove-Item Env:DASHSCOPE_API_KEY
}
```

默认沿用 [Qwen Live Harness](https://github.com/QwenLM/Qwen-Live-Harness/blob/b2d17b8706b226ff7792683ecd8f050f18f9752e/packages/qwen-live-harness/src/config.ts#L149-L150) 的北京公共地址和 `qwen3.8-omni-flash-realtime`。新加坡密钥需在启动前设置 `$env:GROUNDFLY_REGION = "sg"`。[百炼 WebSocket 文档](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access) 对 3.8 标明了专属地址要求，公共地址尚未通过真实连接验证。也可在启动前明确设置 `$env:GROUNDFLY_MODEL = "qwen3.5-omni-flash-realtime"`，选择支持公共地址的旧型号。应用不会自行切换模型或地域。

- **桌面模式**。点悬浮栏的「语音」，查看实际要发出的窗口截图。如果画面包含隐私信息或是空白，请取消。确认后等到开始收音，再说“请指出预览按钮”。模型只能提出一个预览。请核对蓝框和指令内容，再确认是否执行。
- **图表模式**。点「语音指令」，阅读并确认提示。显示「正在收音」后说“请把图表改成橙色的柱状图”。在自带示例内，合法指令会自动执行。

每次语音请求会把麦克风音频、一张 JPEG 和工具结果发给百炼，可能产生费用。桌面模式只截取所选窗口的客户区，图表模式只截取示例图表。单次会话最长 25 秒，目前还不能连续听取语音改口。

## 构建和测试

Windows 下使用 .NET 10 SDK 和 PowerShell 7 执行 `./scripts/test-windows.ps1`。脚本会编译、运行离线测试，并在 `artifacts/app` 下生成 x64 应用。跨平台核心检查可单独执行 `dotnet run --project tests/Groundfly.Tests -c Release`。

日常构建使用合成语音和模拟服务端事件。[真实模型测试](https://github.com/Wimen/groundfly/actions/workflows/voice.yml) 需要在 main 手动触发、勾选计费确认，并在仓库 Secrets 中设置 `DASHSCOPE_API_KEY`。它只发送一条合成语音和示例图表，不打开麦克风。测试范围和参考实现见[技术架构](docs/architecture.md)。
