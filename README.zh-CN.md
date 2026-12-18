<p align="center"><img src="docs/icon.png" width="62" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>看得到屏幕，听得懂你正在说什么。你可以随时接手。</strong></p>
<p align="center">
  <a href="#第一次使用">第一次使用</a> ·
  <a href="README.md">English</a> ·
  <a href="docs/windows-flow.zh-CN.png">技术架构图</a> ·
  <a href="docs/validation.md">验证记录</a>
</p>

**0.2.0 · Windows x64 体验候选版**。桌面顶部只留一个翼标。点开后直接说话，可以在不同应用之间切换，也可以让 Groundfly 只画箭头，把操作留给你。

## 第一次使用

1. 退出旧版，在 [Releases](https://github.com/Wimen/groundfly/releases) 中找到 **0.2.0** 的 Windows 安装包。解压后双击 `Groundfly-Setup.exe`，用普通用户安装。安装包内置 .NET，尚未做代码签名。语音需要 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 点翼标或按 **Ctrl+Alt+G**。在[百炼北京控制台](https://bailian.console.aliyun.com/cn-beijing/)复制 **API Key**。点开页面顶部的业务空间，复制同一空间的 **API Host**。第二栏也接受业务空间 ID 或兼容模式的 Base URL，三者填一个即可。
3. 想下次直接用，勾选「在本机加密保存」。点「完成配置」，再点翼标。如果 Windows 禁用了麦克风，请按引导允许桌面应用访问麦克风。
4. 首次使用时，选择操作方式，点「允许并开始」。看到「正在听」，试着说「打开记事本」。等空白页出现再说「输入项目复盘」，看预览和实际输入是否一致。

<p align="center">
  <img src="docs/v0.2.0/welcome.png" alt="首次使用的简短说明" width="350">
  <img src="docs/v0.2.0/setup.png" alt="填写 API Key 和业务空间地址" width="365">
</p>
<p align="center"><sub>界面来自兼容环境中运行的 Groundfly Windows 程序。</sub></p>

## 试着和它一起做一件事

| 你可以这样说 | 观察什么 |
| --- | --- |
| 「用箭头指出搜索框，先别点。」 | 只显示标注。可以继续要求改文字、移动标注或清掉它。 |
| 「打开浏览器。」接着说「切回记事本。」 | 检查前台是不是你要的应用。切换窗口会使旧预览失效。 |
| 「帮我写个标题，等我说好了再继续。」 | 进入持续任务并明确交接后，暂停看屏，保留麦克风。说「继续」时重新看当前画面。 |
| 「等我勾选这项以后，再看下一步。」 | 持续观察画面。发现变化后重新判断，不能把一次光标闪烁当作完成。 |
| 「把 Windows 系统文字放大一点。」 | 在应用前核对设置，试完可点「还原」。 |

这些是可以尝试的说法。模型能否一次理解、目标能否定位，取决于当前画面和应用的无障碍支持。需要连续做多步时，选「预览后自动点击或输入」。也可以选「点击或输入前先问我」或「只做指引，不操作」。遇到需要你亲自点击的按钮，按提示接手。

| 操作 | 作用 |
| --- | --- |
| 点翼标或按 **Ctrl+Alt+G** | 已配置并授权时直接开始 |
| **F8** | 跳过当前请求，持续任务中暂停并等待交接 |
| **Esc** | 结束本次协作。已经发出的操作可能仍然生效 |
| 右键翼标 | 进入设置、重看快速上手或彻底退出 |

设置中可选慢、正常、快三档，默认正常。戴耳机时可以开启「语音回答」。持续执行任务时用屏幕提示反馈，仍可说话打断。

授权后，麦克风声音、桌面画面和任务上下文会发往你配置的 Qwen 服务。其他显示器和通知也可能入画，建议先关掉敏感内容。可在设置里撤销授权。闲置时会自动停止，新会话不会自动重放结果不明的操作。

## 技术与验证

这版使用 Qwen 3.8 Omni。声音和桌面视频走 WebRTC 的两条媒体轨道，动作指令与回执走数据通道。Windows 无障碍接口补充控件名称、状态和位置。操作前核对焦点，操作后回读结果。

[中文验收说明](docs/review.zh-CN.md) · [中文架构图](docs/windows-flow.zh-CN.png) · [Mermaid 源码](docs/windows-flow.zh-CN.mmd) · [实现对照](docs/architecture-review.md) · [Windows 验证边界](docs/validation.md#current-windows-build) · [Office 验收](docs/office-validation.md)

[跨应用操作](docs/v0.1.0/Edge-Notepad-Native.mp4)、[编辑便签](docs/v0.1.0/Notepad-Native.mp4) 和 [五子棋](docs/Gomoku-Match.mp4) 是旧版录像。棋局由模型选择落点，对手由测试程序模拟，落子核验依赖受支持的棋盘。这些录像不能用来判断新版实时链路的速度或成功率。
