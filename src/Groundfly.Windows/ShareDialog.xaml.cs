using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Groundfly.Windows;

internal enum Permission { Ask, Guide, Preview }

public partial class ShareDialog : Window
{
    internal Permission ModeChoice => Mode.SelectedIndex switch
        { 1 => Permission.Guide, 2 => Permission.Preview, _ => Permission.Ask };

    internal ShareDialog(Window owner, WindowFrame frame, string app, string region, string model, ShareMode mode,
        bool dedicated, bool moss = false)
    {
        InitializeComponent();
        Owner = owner;
        DialogLayout.Fit(this);
        // MOSS supplies separate turn, response and task identifiers. Keep
        // desktop writes under explicit step-by-step review in this preview.
        if (moss) Mode.Items.RemoveAt(2);
        string destination = moss ? "MOSS " : "百炼";
        string location = region == "cn" ? "北京" : "新加坡";
        Heading.Text = mode == ShareMode.Text ? "发送这张窗口截图？" : "共享这个窗口和麦克风？";
        Summary.Text = mode switch
        {
            ShareMode.Text => $"{destination}将收到这一张窗口截图和输入的文字。麦克风保持关闭。",
            ShareMode.Once => $"{destination}将收到这一张窗口截图和接下来的一句语音，最长 25 秒。",
            _ => $"{destination}将收到麦克风音频、操作结果和这个窗口的画面。每秒最多 {(moss ? 5 : 1)} 张，最长 60 秒。按 Esc 随时结束。"
        };
        Snapshot.Source = frame.Preview;
        AppName.Text = app;
        AppName.ToolTip = app;
        Service.Text = moss ? "MOSS-Live 1.1" : $"百炼（{location}）  {model}";
        Approve.Content = mode switch { ShareMode.Text => "发送", ShareMode.Once => "说一句", _ => "开始语音" };
        LiveOptions.Visibility = mode == ShareMode.Live ? Visibility.Visible : Visibility.Collapsed;
        More.Header = mode == ShareMode.Live ? "字幕与决策复核" : "决策复核";
        CaptionNote.Text = moss ? "使用 MOSS 内置字幕。说完前只标位置，不会修改窗口。"
            : "另用百炼 Qwen ASR 转写语音，可能额外计费。说完前只标位置。";
        AutomationProperties.SetHelpText(PartialSpeech, CaptionNote.Text);
        DecisionOptIn.IsEnabled = dedicated;
        DecisionNote.Text = dedicated
            ? $"另向百炼（{location}）发送此窗口的后续截图、请求或字幕、步骤和候选位置，单独计费。60 秒内最多 8 次，每次 1 至 2 张图。"
            : "如需复核，请在「模型设置」中填写百炼 API Key 和专属 Base URL。";
        AutomationProperties.SetHelpText(DecisionOptIn, DecisionNote.Text);
        DecisionOptIn.Checked += (_, _) => ShowRecipients();
        DecisionOptIn.Unchecked += (_, _) => ShowRecipients();
        More.Expanded += (_, _) => Dispatcher.InvokeAsync(Body.ScrollToBottom, DispatcherPriority.Loaded);
        Mode.SelectionChanged += (_, _) => Describe();
        ShowRecipients();
        Describe();

        // The recipient and the extra charge remain visible even if the advanced
        // options are collapsed again. Sharing always requires an explicit action.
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
        Permission.Preview => "允许预览后填写空白框、切换复选框和滚动。点击按钮和快捷键仍会先问你。",
        _ => "只标注时直接显示。改动前显示目标，等你确认。"
    };

    void Allow(object sender, RoutedEventArgs e) => DialogResult = true;
}
