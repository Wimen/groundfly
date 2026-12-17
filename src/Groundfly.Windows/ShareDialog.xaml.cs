using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using Groundfly.Core;

namespace Groundfly.Windows;

internal enum Permission { Ask, Guide, Preview }

public partial class ShareDialog : Window
{
    internal Permission ModeChoice => Mode.SelectedIndex switch
        { 1 => Permission.Guide, 2 => Permission.Preview, _ => Permission.Ask };

    internal ShareDialog(Window owner, WindowFrame frame, string app, string region, string model, ShareMode mode,
        bool dedicated, bool moss = false)
    {
        if (mode == ShareMode.Steps && (frame.Screen != null || frame.Scope == null))
            throw new InvalidOperationException("A window task requires a client preview");
        InitializeComponent();
        Owner = owner;
        DialogLayout.Fit(this);
        // MOSS edits always require explicit step-by-step approval.
        if (moss) Mode.Items.RemoveAt(2);
        else if (frame.Screen != null) Mode.SelectedIndex = 2;
        string destination = moss ? "MOSS " : "百炼";
        string location = region == "cn" ? "北京" : "新加坡";
        string service = model switch
        {
            DashScopeWire.DefaultModel => "Qwen 3.8 Omni",
            DashScopeWire.EarlierModel => "Qwen 3.5 Omni",
            _ => model
        };
        Service.Text = moss ? "MOSS · MOSS-Live 1.1" : $"百炼（{location}） · {service}";
        Service.ToolTip = moss ? "MOSS-Live 1.1" : model;
        Snapshot.Source = frame.Preview;
        if (mode == ShareMode.Steps)
        {
            dedicated = false;
            Heading.Text = "分步处理这个窗口？";
            Scope.Text = "仅此窗口 · 麦克风关闭";
            AppName.Text = app;
            AppName.ToolTip = app;
            ScopeNote.Text = "切换应用或按 Esc 即结束。";
            Summary.Text = $"{destination}将收到你的文字目标、已核对的步骤和这个窗口的画面。每步核对后会再发一张新图，可能包含新出现的内容。最多 {WindowTask.MaxImages} 张，最长 {WindowTask.Seconds} 秒，按次请求可能增加费用。";
            Mode.Visibility = More.Visibility = Visibility.Collapsed;
        }
        else if (frame.Screen is { } screen)
        {
            Heading.Text = mode switch
            {
                ShareMode.Text => "发送桌面画面和文字？",
                ShareMode.Once => "发送桌面画面和一句语音？",
                _ => "共享整个桌面和麦克风？"
            };
            Scope.Text = $"整个桌面 · {screen.Count} 块屏幕";
            AppName.Text = "包括其他应用和通知。";
            ScopeNote.Text = mode == ShareMode.Live ? "点右侧按钮或按 Esc（如可用）结束共享。" : "仅发送这一帧桌面画面。";
            Summary.Text = mode switch
            {
                ShareMode.Text => $"{destination}将收到预览中的桌面画面和你输入的文字。麦克风保持关闭。",
                ShareMode.Once => $"{destination}将收到预览中的桌面画面和接下来的一句语音，最长 25 秒。按 Esc 可停止。",
                _ => $"{destination}将收到麦克风声音、桌面画面和操作结果，每秒最多 {(moss ? 5 : 1)} 帧，最长 60 秒。切换应用后仍会共享后续画面，其中可能含有敏感信息。"
            };
        }
        else
        {
            Heading.Text = mode == ShareMode.Text ? "发送这张窗口截图？" : "共享这个窗口和麦克风？";
            Scope.Text = "仅此窗口";
            AppName.Text = app;
            AppName.ToolTip = app;
            ScopeNote.Text = mode == ShareMode.Live ? "按 Esc 随时结束。" : "仅发送这一张窗口截图。";
            Summary.Text = mode switch
            {
                ShareMode.Text => $"{destination}将收到这一张窗口截图和输入的文字。麦克风保持关闭。",
                ShareMode.Once => $"{destination}将收到这一张窗口截图和接下来的一句语音，最长 25 秒。",
                _ => $"{destination}将收到麦克风音频、操作结果和这个窗口的画面。每秒最多 {(moss ? 5 : 1)} 张，最长 60 秒。后续画面可能含有敏感信息。"
            };
        }
        AutomationProperties.SetName(Snapshot, "共享预览 · " + Scope.Text);
        Approve.Content = mode switch
        {
            ShareMode.Steps => "开始分步", ShareMode.Text => "发送",
            ShareMode.Once => "说一句", _ => "开始语音"
        };
        if (mode is ShareMode.Text or ShareMode.Steps) Approve.ContentTemplate = null;
        AutomationProperties.SetName(Approve, (string)Approve.Content);
        LiveOptions.Visibility = mode == ShareMode.Live ? Visibility.Visible : Visibility.Collapsed;
        More.Header = mode == ShareMode.Live ? "字幕与决策复核" : "决策复核";
        CaptionNote.Text = moss ? "使用 MOSS 内置字幕。说完前只标位置，不会修改窗口。"
            : "另用百炼 Qwen ASR 转写语音，可能额外计费。说完前只标位置。";
        AutomationProperties.SetHelpText(PartialSpeech, CaptionNote.Text);
        DecisionOptIn.IsEnabled = dedicated;
        DecisionNote.Text = dedicated
            ? $"另向百炼（{location}）发送请求或字幕、步骤和候选位置，画面仅限当前应用窗口。60 秒内最多 8 次，每次 1 至 2 张图，单独计费。"
            : "如需复核，请在「模型设置」中填写百炼 API Key 和专属 Base URL。";
        AutomationProperties.SetHelpText(DecisionOptIn, DecisionNote.Text);
        DecisionOptIn.Checked += (_, _) => ShowRecipients();
        DecisionOptIn.Unchecked += (_, _) => ShowRecipients();
        More.Expanded += (_, _) => Dispatcher.InvokeAsync(Body.ScrollToBottom, DispatcherPriority.Loaded);
        Mode.SelectionChanged += (_, _) => Describe();
        ShowRecipients();
        if (mode == ShareMode.Steps)
            Explanation.Text = $"每一步都等你确认，最多 {WindowTask.MaxSteps} 步。仅在当前窗口填空、勾选、点击或滚动。无法核对时停止，已执行的操作不会撤销。";
        else Describe();

        SizeChanged += (_, _) =>
        {
            if (MaxWidth >= 424 && Width >= 424) return;
            Options.Margin = new Thickness(16,14,16,14);
            Footer.Padding = new Thickness(16,12,16,14);
        };
        // Opening the dialog and pressing Enter never grant access. Only
        // enable the explicit action after the actual preview has rendered.
        ContentRendered += (_, _) => Approve.IsEnabled = Snapshot.Source != null &&
            Snapshot.ActualWidth > 0 && Snapshot.ActualHeight > 0 && Scope.IsVisible;

        void ShowRecipients()
        {
            Recipients.Text = !dedicated || DecisionOptIn.IsChecked != true
                ? moss ? "发送至 MOSS，可能产生费用" : "发送至百炼，可能产生费用"
                : moss ? "发送至 MOSS 和百炼，复核单独计费" : "发送至百炼，复核单独计费";
        }
    }

    void Describe() => Explanation.Text = ModeChoice switch
    {
        Permission.Guide => "只在屏幕上标注和解释。不会点击、输入、滚动或按键。",
        Permission.Preview => "填空、续写或改上一句、勾选、滚动、切到唯一窗口及落子会在预览后执行。其他操作先询问。",
        _ => "可以直接标出位置。每次修改前先预览，等你确认。"
    };

    void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Dismiss(object sender, RoutedEventArgs e) => DialogResult = false;

    void Allow(object sender, RoutedEventArgs e)
    {
        if (Approve.IsEnabled && IsActive && IsVisible && Mode.SelectedIndex >= 0) DialogResult = true;
    }
}
