# Groundfly Windows 体验与实测

[安装和第一次使用](../README.zh-CN.md#第一次使用) · [快速上手](quick-start.png) · [构建与文件校验](validation.md#current-windows-build)

安装完成后，点桌面上的翼标或按 **Ctrl+Alt+G**。输入「打开记事本」，按回车。第一次用语音时，在配置里填写 Qwen 的 API Key，再点麦克风确认[桌面协作权限](share-desktop.png)。授权有效时，之后点麦克风就能开始。

**F8** 跳过本轮，**Esc** 结束协作，鼠标移到翼标上点 **×** 完全退出。

## 可以怎样体验

| 场景 | 体验方式 | 这次检查了什么 |
| --- | --- | --- |
| 调整系统文字 | 输入「把系统字体放大」。先按 Esc 取消，再试一次并点「应用」。 | [下载包实测](https://github.com/Wimen/groundfly/actions/runs/50049686499/job/154292636156)核对了设置页滑块和 Windows 保存的数值。 |
| 一句话开局 | 说「打开浏览器，陪我下一盘五子棋，我先手」。等[先手提示](gomoku-invitation.png)出现后下黑棋。 | [原速实录](Gomoku-Match.mp4)中，白棋在[落子前](gomoku-move.png)标出 I15。网站显示胜负后，模型结束任务。 |
| 让它等你 | 在空白记事本里，按[示例](../README.zh-CN.md#让-groundfly-等你操作)让它记住四位数字，等你清空后倒序写回。 | [两轮实测](validation.md#remembering-a-previous-screen)里，模型只能从画面看到数字。分别等了两次，各写入一次。 |
| 打开应用 | 依次说「打开浏览器」「打开记事本」，在空白页说「输入项目复盘」。 | [三轮实测](validation.md#opening-apps-by-voice)检查了 Edge 和记事本是否在前台，以及最后的文字和光标位置。 |
| 连续改稿 | 写标题、另起一行、改时间，再追加提醒。 | [此前的实录](v0.1.0/Notepad-Native.mp4)展示了如何继续修改同一编辑区里由 Groundfly 写入并核对过的内容。 |
| 临时改口 | 趁预览还在，说出修正后的指令。 | [带底噪的实测](validation.md#spoken-correction)中，客户端在收到第二句话首个可听音频块后 34 毫秒取消了原计划，文档只写入新标题。 |

## 调大以后能还原到多少

[应用前](text-size.png)先看当前值和目标值。按 Esc 取消时，系统文字大小保持不变。连续放大两次后点[还原](text-size-restore.png)，会回到上一次的 110%。要回到最初的大小，再输入「把系统字体恢复到100%」，把数字换成你原先的值。

| Windows 初始值 100% | 两次放大后 120% | 点一次还原后 110% |
| --- | --- | --- |
| [![调整前](windows-text-100.png)](windows-text-100.png) | [![第二次放大](windows-text-120.png)](windows-text-120.png) | [![还原后](windows-text-110-restored.png)](windows-text-110-restored.png) |

如果浮条显示「请手动调整文字大小」，直接在 Windows 设置里拖动滑块，点系统的「应用」即可。无需以管理员身份重新启动 Groundfly。

[安装后的首次使用](https://github.com/Wimen/groundfly/actions/runs/50049686499/job/154292636156)在普通账户下完成。向导点「完成」后，测试程序在刚启动的 Groundfly 中输入「打开记事本」，记事本随即出现在前台。接着输入「把系统字体放大」。这台主机上的设置窗口权限更高，Groundfly 无法操作滑块，约 2.35 秒后给出手动调整提示，系统值仍为 100%。上面的三张截图来自同一程序与系统设置权限一致时的另一轮测试。

[语音测试](https://github.com/Wimen/groundfly/actions/runs/50047864320/job/154286443698)用合成普通话和中性测试图。说完后 1.79 秒收到调大字号的建议，2.51 秒时确认预览已显示，包含测试程序主动等待的 380 毫秒。模拟点击一次「应用」后，约 0.72 秒读到了新的系统值。测试结束时恢复到 100%。

## 五子棋目前能做到哪一步

[三局实测](validation.md#one-invitation-on-the-public-board)从未打开浏览器的桌面开始。Omni 选择打开 Edge、访问[在线五子棋](https://playgomokuonline.com/zh-hans/play/)、进入双人模式，随后决定等待、落子和结束。Windows 客户端识别当前回合和已占位置，把这些信息和棋盘图一起交给模型。独立测试程序随机下黑棋，16 手白棋全部由 Omni 选点。三局都是网站判定白胜，不能据此判断对真人的棋力。

[新版这一局](https://github.com/Wimen/groundfly/actions/runs/50047942178/job/154286694955)中，Omni 先下 H8、I8、J8、K8，最后在 G8 连成五子。黑棋点击到白棋核对完成的中位数为 **3.56 秒**。三局合计的中位数约为 **3.8 秒**。沿用连接的 10 手都在 4 秒以内，切换视觉连接的 6 手都超过了 5 秒。落子预览至少保留 1.05 秒，方便你阅读或接管。[分段耗时](validation.md#where-the-wait-went)

这段[44 秒实录](Gomoku-Match.mp4)从空棋盘开始，保留实际等待时间，没有声音。开局时的语音、浏览器启动和导航见[测试日志](https://github.com/Wimen/groundfly/actions/runs/50038183513/job/154253171779)。开局后麦克风关闭，任务最多持续三分钟。仅适配上述网页的 15×15 本机双人棋盘。白棋预览时移动鼠标会暂停，点「继续」会重新查看棋盘。按 Esc 结束。切换到别的应用也会中止。

## 说话时目标换了位置

[早期三轮实测](validation.md#tracking-a-changed-button)用同一句录音，让 Omni 圈出蓝色按钮。按钮不动、移到另一处、另一个按钮变蓝，三次都圈中了当时的目标，没有点击。说完到标注出现分别用了 2.33、1.53 和 1.85 秒。后两轮中，客户端在录音结束前约 2.7 秒就发出了变化后的画面。

[新版三轮实测](validation.md#late-movement-with-unchanged-labels)把换位推迟到录音结束前约 1.2 秒，按钮的名字和颜色都保持不变。Omni 三次都读对了名称，三次给的坐标都落在新按钮外，其中两次落在旧位置。Windows 按名称重新查找控件后，三次都圈对了。同一版本另测了三次静止按钮，模型两次只给名称，一次同时给出准确坐标。三次标注都正确。

这说明核对标注时要把模型给的位置和客户端实际画的位置分开看。游戏画布这类界面往往没有独立控件名称，不能假定有同样的纠正能力。[与 Skydive-Research 的对照](skydive-notes.md#what-skydive-research-adds)

另外修正了一种容易忽略的情况。说完话后，如果窗口内容短暂变化又恢复原样，旧指令仍需确认。重新发出的指令可以按当前画面处理。[离线回归测试](validation.md#when-the-original-screen-returns)覆盖了中间画面只在本机出现和已经传到云端两种情况。

## 预览应该留多久

在[设置](settings-qwen.png)中选择 **正常**，给自己留出改口时间。默认是 **快**，需要更多时间可以选 **慢**。语音太轻、环境太吵时，建议直接按 **F8**。已经发给应用的操作无法撤回。[本地打断测试](microphone-interruptions.md#is-the-preview-long-enough)说明了各档位的差异。

## 实测限制

测试分别在云端 Windows 上执行。安装验收使用普通账户，下载包测试模拟真实键鼠输入。模型联调使用各次日志对应版本的集成测试程序、合成语音和指定测试画面。日常开启桌面语音时会共享所有显示器。

还没有验证实体麦克风、不同缩放比例的双屏、个人电脑上的新版 Windows 11 记事本及 Office。八个[短判断样例](validation.md#short-decisions)只能说明这些特定输入的表现。
