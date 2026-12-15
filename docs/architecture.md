# Windows 原型的事件与执行路径

```mermaid
flowchart LR
  T[本地中文命令] --> P[目标校验]
  W[示例窗口] -->|仅图表 JPEG| Q[Qwen Omni Realtime]
  M[显式启用的麦克风] -->|PCM| Q
  Q -->|chart_goal| P
  P --> H[定位并预览控件]
  H --> C[检查版本、焦点和当前状态]
  U[Esc、失焦或新指令] -->|旧任务失效| C
  C -->|允许| W
  W --> V[核对图表状态]
  V -->|语音工具回执| Q
```

## 百炼 WebSocket

1. 只允许业务空间 ID 和固定地域构造域名。连接使用加密 WebSocket 和 Bearer 凭据。默认北京，支持按控制台配置新加坡域名。
2. 收到 `session.created` 才发 `session.update`。会话使用 `semantic_vad`、文本输出和单个函数 `chart_goal`。等 `session.updated` 确认后才打开麦克风。
3. 16 kHz、16-bit、单声道、小端裸 PCM，40 ms 分帧。先发送音频，再发送一张仅含示例面板的 JPEG，原始图片限制 190 KiB。队列有容量上限。
4. 服务端检测语音结束并提交缓冲区。收到 `speech_stopped` 或 `committed` 就停止录音。VAD 自动产生首次响应，客户端不额外发 `input_audio_buffer.commit` 或首次 `response.create`。
5. `response.function_call_arguments.done` 只缓存完整参数。等待 `response.done`，交叉核对 response_id、call_id、工具名、完成状态和参数。拒绝多调用、冲突、未知字段或缺失参数。仅允许图表类型、颜色、图例和预览模式。
6. 执行器在 WPF UI 线程串行工作。预览延时为 850 ms，便于演示打断。每次提交前检查任务版本、取消状态、窗口焦点和当前图表，再查找目标控件。每个任务只接收一次。中断只阻止后续步骤。
7. 用 `conversation.item.create` 发送 `function_call_output`，再发一次 `response.create` 请求文字续答。续答不允许再次操作。连接中断后不重放已经执行的动作。

## 参考资料

- [阿里云实时模型与 VAD](https://help.aliyun.com/zh/model-studio/realtime)
- [百炼 WebSocket 接入](https://help.aliyun.com/zh/model-studio/omni-realtime-websocket-access)、[客户端事件](https://help.aliyun.com/zh/model-studio/client-events)、[服务端事件](https://help.aliyun.com/zh/model-studio/server-events)、[工具调用](https://help.aliyun.com/zh/model-studio/qwen-function-calling#rt02realtime01)
- [Qwen-Live-Harness](https://github.com/QwenLM/Qwen-Live-Harness) 的实时会话设计、[Opensky](https://github.com/saadkamal/opensky) 的操作中断设计和 [Skydive 产品介绍](https://openai.com/index/meet-skydive/)

Groundfly 为独立 Windows 原型，未使用原产品的私有端点、二进制文件或资源。
