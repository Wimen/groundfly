# Groundfly

用于验证实时桌面协作的 Windows 11 x64 原型。用中文调整图表，观察目标高亮、分步执行、用户中断和结果检查。**默认离线运行，免管理员权限。** 控制范围只包括自带图表窗口的六个按钮。

![Windows 云端测试中的 Groundfly 图表窗口](docs/groundfly-windows.png)

上图来自 [Windows 自动测试](https://github.com/Wimen/groundfly/actions/runs/49506622298)，使用示例数据。测试在旧操作提交前发出新的底部图例指令，最终保留橙色柱状图。

## 试用

在 [Windows validation](https://github.com/Wimen/groundfly/actions/workflows/windows.yml) 选择最新成功的 main 构建，在 Artifacts 下载 `Groundfly-win-x64`。解压整个 ZIP，启动 `Groundfly.exe`。这是未签名的自包含开发版，不用另装 .NET。下载需要该私有仓库的访问权限，构建产物保留 7 天。

1. 点「指出柱状图在哪里」。目标高亮，图表保持不变。
2. 点「改成柱状图，图例放右边」。两步之间会有短暂的预览。
3. 在「右侧」高亮期间点「等等，图例放到底部」。之前未完成的步骤应取消。
4. 在输入框输入「图例放右边，改成橙色」按 Enter。在第二步预览时试试 Esc、停止按钮或切换窗口。
5. 已完成的动作不会自动撤回。点「恢复初始图表」重新开始。

文字输入采用本地词表。支持折线图、柱状图、右侧、底部、蓝色、橙色和位置查询。未知命令或冲突值会被拒绝。图例位置、颜色和图表类型可以组合。

## 可选语音

从 [阿里云百炼](https://help.aliyun.com/zh/model-studio/realtime) 获取有权调用 `qwen3.8-omni-flash-realtime` 的业务空间 ID 及相同地域的 API Key。按控制台的模型可用地域选择地址。请勿把密钥写入代码、仓库、聊天或 CI 日志。

在解压目录内使用 PowerShell 7。以下配置只在当前进程和启动的应用中可用。

```powershell
$env:DASHSCOPE_WORKSPACE_ID = Read-Host "Workspace ID"
$env:GROUNDFLY_REGION = "cn" # 北京 cn，新加坡 sg
$env:DASHSCOPE_API_KEY = Read-Host "DashScope API Key" -MaskInput
try {
    Start-Process -FilePath .\Groundfly.exe
} finally {
    Remove-Item Env:DASHSCOPE_API_KEY
}
```

点「语音指令」并同意本次运行的提示。等显示「正在收音」后说一句「把图表改成柱状图，颜色改成橙色」。语音模式会将麦克风音频、一张示例图表 JPEG 和执行结果状态发送到所选百炼业务空间，可能产生 API 费用。每次点击只开一轮会话，25 秒超时。语音结束后停止采音，执行过程中使用 Esc、停止按钮或新文字指令接管。尚未实现连续免唤醒对话。环境变量适用于单人开发，分发版应改用短期凭据。

## 构建与验收

安装 .NET 10 SDK 后，在仓库根目录执行以下命令。

```powershell
dotnet build -c Release
dotnet run --project tests/Groundfly.Tests -c Release
```

Windows 下运行 `./scripts/test-windows.ps1` 可复现完整 CI。它启动真实 WPF 窗口，测试控件事件、停止与改口，检查截图中是否绘制了橙色柱，最后发布 x64 应用。测试图表和窗口截图只在 `--smoke-test` 模式生成。CI 不访问麦克风、不配置云端密钥。WebSocket 协议通过模拟事件验证，真实模型质量、网络时延和麦克风权限需要单独实测。

## 设计边界

- 单一 .NET 进程负责会话和 WPF，便于 Windows 打包。见 [设计与协议](docs/architecture.md)。
- 通过 WPF AutomationId 在本窗口中重新查找并核对按钮，触发同步控件事件，读取图表状态检查结果。当前不向其他进程注入输入，不采集整个桌面。
- 将来接入第三方窗口时，需单独实现用户选窗、Windows.Graphics.Capture、进程与窗口校验、UI Automation 定位及操作后视觉验证。
