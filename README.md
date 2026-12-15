# Groundfly

一个 Windows 桌面协作原型。用中文操作自带的示例图表，先高亮目标控件，再逐步修改和检查结果。所有点击仅限当前演示窗口的六个按钮。无需管理员权限。

### 快速体验

在 Windows 11 x64 安装 .NET 10 SDK，在仓库根目录运行以下命令。

```powershell
dotnet run --project src/Groundfly.Windows -c Release
```

1. 点击「指出柱状图在哪里」看高亮，此时图表不会改变。
2. 按 Enter 执行输入框中的三步指令。
3. 在「右侧」高亮时点击「等等，图例放到底部」，检查旧任务的其余操作是否已取消。
4. 用 Esc、停止按钮或切换窗口打断执行。已完成的修改可以通过「恢复初始图表」重置。

### 开发验证

```powershell
dotnet build -c Release
dotnet run --project tests/Groundfly.Tests -c Release
```

本项目为独立实现。原型用固定词表解析中文指令，通过 WPF 自动化标识找到本窗口控件，调用控件事件，再检查图表的状态。当前未接管第三方程序或发送全局键鼠事件。
