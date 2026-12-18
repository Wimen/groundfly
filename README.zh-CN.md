<p align="center"><img src="docs/icon.png" width="62" alt=""></p>
<h1 align="center">Groundfly</h1>
<p align="center"><strong>说出想做的事，在 Windows 桌面上看下一步。</strong></p>
<p align="center">
  <a href="https://github.com/Wimen/groundfly/releases/tag/v0.1.0">下载 Windows 版</a> ·
  <a href="README.md">English</a> ·
  <a href="docs/review.zh-CN.md">技术说明</a> ·
  <a href="docs/validation.md">验证记录</a>
</p>

**Groundfly 0.1.0** 在桌面顶部保留一个翼标。点开后直接说话，让它指出按钮、打开应用或编辑便签。可以先看预览，随时改口或接手。

**开发分支 Windows 原速实测** · [下到一半问胜率，119 秒](docs/voice/voice-aside.mp4) · [没等提示就落子，142 秒](docs/voice/voice-early-turns.mp4) · [定位失败时请求接手，109 秒](docs/voice/voice-handback.mp4)

第一段录像的 01:11，用户问双方胜率。Groundfly 在棋盘旁写下回答，等黑棋落下后继续走白棋，用户不用重复任务。三次实测都使用合成语音。模拟用户选站、设置双人模式并执黑，Omni 决定白棋落点。正式发布的 0.1.0 仍由你点击画布。[测试条件和用时](docs/validation.md#a-spoken-question-during-visual-waiting)

<p align="center">
  <img src="docs/voice/listening.png" alt="正在听" width="365">
  <img src="docs/voice/preview.png" alt="即将输入标题的预览" width="365">
</p>
<p align="center"><sub>Windows 悬浮条的聆听与预览状态，使用示例内容。</sub></p>

## 第一次使用

准备好 64 位 Windows 10（内部版本 19041 及以上）或 Windows 11 电脑、麦克风、[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 和能调用 Qwen 3.8 Omni 实时模型的百炼北京业务空间。

1. 从 [Releases](https://github.com/Wimen/groundfly/releases/tag/v0.1.0) 下载 `Groundfly-Setup-0.1.0-win-x64.zip`，核对发布页上的 SHA-256。先退出旧版，解压后双击 `Groundfly-Setup.exe`，用普通用户安装。安装包内置 .NET，尚未做代码签名。
2. 点翼标或按 **Ctrl+Alt+G**。从[百炼北京控制台](https://bailian.console.aliyun.com/cn-beijing/)复制同一业务空间的 **API Key** 和 **API Host**。第二栏也可以填业务空间 ID 或兼容模式的 Base URL，三选一即可。
3. 点「测试连接」。看到绿色的「连接正常，模型可用。」就表示收到了有效回复。测试使用内置语音样本，不开麦、不共享桌面。
4. 想下次直接使用，勾选「在本机加密保存」。点「完成配置」，再点翼标。首次使用时选择操作方式，点「允许并开始」。如果 Windows 禁用了麦克风，按引导允许桌面应用访问麦克风。
5. 看到「正在听」，说「打开记事本」。等空白文档出现，再说「输入项目复盘」，核对预览和实际输入。

<p align="center">
  <img src="docs/voice/welcome.png" alt="翼标和首次使用说明" width="322">
  <img src="docs/voice/setup.png" alt="填写密钥和业务空间地址" width="365">
</p>

## 可以试试

| 你说 | 看看效果 |
| --- | --- |
| 「用箭头指出搜索框，先别点。」 | 在应用上显示标注。可以继续要求移动或清除标注。 |
| 「打开浏览器。」接着说「切回记事本。」 | 核对前台应用，切换窗口后旧预览会失效。 |
| 「等会议编号出现，把编号填入会议主题。」 | 进入等待后，保持当前窗口在前台。编号出现时可以不说话，核对输入预览。 |
| 「帮我写个标题，等我说继续。」 | 持续任务交给你时，麦克风保持开启。说「继续」后重新查看当前画面。 |
| 「把 Windows 系统文字放大一点。」 | 应用前先核对设置，试完点「还原」。 |

你可以选「只做指引，不操作」「点击或输入前先问我」或「预览后自动点击或输入」。要让它连续做多步，请选第三项。模型理解和应用的无障碍支持都会影响结果。有些自绘按钮需要你亲自点。

## 打断、设置和退出

| 操作 | 作用 |
| --- | --- |
| 点翼标或按 **Ctrl+Alt+G** | 配置并授权后直接开始 |
| **F8** | 跳过当前请求，持续任务中暂停 |
| **Esc** | 结束本次协作。已经发出的操作可能仍然生效 |
| 右键翼标 | 打开设置、重看快速上手或选择「退出 Groundfly」 |

设置里可以调整预览速度，默认「正常」。想多留一点反应时间就选「慢」。开启「语音回答」时建议戴耳机。

授权后，麦克风声音、桌面画面和任务上下文会发往配置的 Qwen 服务。其他显示器和通知也可能入画，建议开始前关掉敏感内容。可以在设置里撤销授权。

## 技术与验证

声音和桌面视频通过 WebRTC 分轨传输，指令与回执走数据通道。持续任务需要核对新画面时，Windows 优先读取发生变化的可见控件，无法确认时通过独立 WebSocket 请同一模型读一帧已共享的画面。下一步由原会话决定。客户端核对焦点、定位控件、绘制标注并回读结果。

[中文技术说明](docs/review.zh-CN.md) · [架构图](docs/windows-flow.zh-CN.png) · [Mermaid 源码](docs/windows-flow.zh-CN.mmd) · [验证范围](docs/validation.md#released-windows-build) · [Office 验收](docs/office-validation.md)
