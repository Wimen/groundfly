using Groundfly.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace Groundfly.Windows;

internal enum Permission { Ask, Guide, Preview }

public partial class ShareDialog : Window
{
    internal Permission ModeChoice => Mode.SelectedIndex switch
        { 1 => Permission.Guide, 2 => Permission.Preview, _ => Permission.Ask };
    internal bool MayContinue { get; private set; }

    internal ShareDialog(Window owner, WindowFrame frame, string app, ShareMode mode,
        bool dedicated, bool moss = false)
    {
        bool request = mode == ShareMode.Request && frame.Screen != null && !moss;
        // Start with the one-image disclosure. Only the explicit desktop
        // preview choice below may add observations to this single request.
        if (mode == ShareMode.Request) mode = ShareMode.Text;
        bool steps = mode == ShareMode.Steps;
        if (steps && (moss || frame.Screen != null || frame.Scope == null))
            throw new InvalidOperationException("Window tasks require Qwen and a client preview");
        bool ongoing = mode == ShareMode.Continuous;
        if (steps || ongoing) dedicated = false;
        InitializeComponent();
        Owner = owner;
        DialogLayout.Fit(this);
        // MOSS edits always require explicit step-by-step approval.
        if (moss) Mode.Items.RemoveAt(2);
        else if (frame.Screen != null) Mode.SelectedIndex = 2;
        bool live = mode == ShareMode.Live;
        bool desktop = frame.Screen != null;
        Details.Text = "以下选择仅用于本次协作。";
        Snapshot.Source = frame.Preview;
        if (frame.Screen is { } screen)
        {
            Heading.Text = mode switch
            {
                ShareMode.Continuous => "开始持续协作？",
                ShareMode.Text => "发送桌面画面和文字？",
                ShareMode.Once => "发送桌面画面和一句语音？",
                _ => "本次桌面协作"
            };
            Scope.Text = screen.Count == 1 ? "桌面画面" : "桌面画面（含扩展屏）";
            AppName.Text = live ? "切换应用后仍会共享，包括通知。" : "截图包含其他应用和通知。";
        }
        else
        {
            Heading.Text = mode switch
            {
                ShareMode.Continuous => "开始持续协作？",
                ShareMode.Steps => "分步处理这个窗口？",
                ShareMode.Text => "发送窗口截图和文字？",
                ShareMode.Once => "发送窗口截图和一句语音？",
                _ => "共享这个窗口和麦克风？"
            };
            Scope.Text = steps ? "仅此窗口 · 麦克风关闭" : "仅此窗口";
            AppName.Text = app;
            AppName.ToolTip = app;
            AppName.MaxHeight = 42;
        }
        Summary.Text = mode switch
        {
            ShareMode.Steps => "每一步都等你确认。完成后，Groundfly 会查看更新后的窗口，再提出下一步。",
            ShareMode.Continuous => "Groundfly 会根据画面变化继续任务，轮到你时会停下等待。麦克风关闭。",
            ShareMode.Text => "发送这张截图和文字。麦克风保持关闭。",
            ShareMode.Once => "发送这张截图和你接下来的一句语音。",
            _ => "使用麦克风并共享屏幕。按 Esc 随时结束。"
        };
        ScopeNote.Text = mode switch
        {
            ShareMode.Steps => "切换应用或按 Esc 即结束。",
            ShareMode.Continuous => "切到其他应用或按 Esc 即结束。",
            ShareMode.Text => "仅发送预览中的这一张截图。",
            ShareMode.Once => "按 Esc 取消",
            _ => "也可以点浮条右侧结束"
        };
        AutomationProperties.SetName(Snapshot, "共享预览 · " + Scope.Text);
        Approve.Content = mode switch
        {
            ShareMode.Continuous => "开始协作",
            ShareMode.Steps => "开始分步",
            ShareMode.Text => "发送",
            ShareMode.Once => "说一句",
            _ => "开始语音"
        };
        if (steps || ongoing || mode == ShareMode.Text) Approve.ContentTemplate = null;
        AutomationProperties.SetName(Approve, (string)Approve.Content);
        LiveOptions.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        CaptionNote.Text = moss ? "边说边显示字幕和目标位置。" : "另行转写语音，在说完前标出目标。";
        AutomationProperties.SetHelpText(PartialSpeech, CaptionNote.Text);
        DecisionOptIn.IsEnabled = dedicated;
        ReviewOptions.Visibility = dedicated ? Visibility.Visible : Visibility.Collapsed;
        More.Visibility = live || dedicated ? Visibility.Visible : Visibility.Collapsed;
        DecisionNote.Text = "复核本次请求、操作步骤和当前应用画面。";
        AutomationProperties.SetHelpText(DecisionOptIn, DecisionNote.Text);
        DecisionOptIn.Checked += (_, _) => ShowRecipients();
        DecisionOptIn.Unchecked += (_, _) => ShowRecipients();
        PartialSpeech.Checked += (_, _) => ShowRecipients();
        PartialSpeech.Unchecked += (_, _) => ShowRecipients();
        More.Expanded += (_, _) => Dispatcher.InvokeAsync(Body.ScrollToBottom, DispatcherPriority.Loaded);
        if (ongoing)
        {
            Mode.Visibility = Visibility.Collapsed;
            Recipients.Text = "";
            Explanation.Text = "操作前会先预览，随后自动执行。已完成的修改会保留。";
        }
        else if (steps)
        {
            Mode.Visibility = Visibility.Collapsed;
            Recipients.Text = "";
            Explanation.Text = $"可以填空、勾选、点击或滚动，最多 {WindowTask.MaxSteps} 步。停止后保留已完成的修改。";
        }
        else
        {
            Mode.SelectionChanged += (_, _) => ShowRecipients();
            ShowRecipients();
        }

        SizeChanged += (_, _) =>
        {
            if (MaxWidth >= 424 && Width >= 424) return;
            Options.Margin = new Thickness(16,0,16,10);
            Footer.Padding = new Thickness(16,12,16,14);
        };
        // Opening the dialog and pressing Enter never grant access. Only
        // enable the explicit action after the actual preview has rendered.
        ContentRendered += (_, _) => Approve.IsEnabled = Snapshot.Source != null &&
            Snapshot.ActualWidth > 0 && Snapshot.ActualHeight > 0 && Scope.IsVisible;

        void ShowRecipients()
        {
            // Keep any additional requests visible even after collapsing the details.
            bool captions = live && PartialSpeech.IsChecked == true;
            bool review = dedicated && DecisionOptIn.IsChecked == true;
            if (request)
            {
                MayContinue=ModeChoice==Permission.Preview && !review;
                Heading.Text=MayContinue ? "允许处理这次请求？" : "发送桌面画面和文字？";
                Summary.Text=MayContinue
                    ? "发送文字和下方截图。若需持续协作，会查看当前窗口和你要求打开的应用，直到任务结束。"
                    : "发送这张截图和文字。麦克风保持关闭。";
                ScopeNote.Text=MayContinue ? "麦克风关闭 · 按 Esc 结束" :
                    review ? "操作时会复核应用画面" : "仅发送预览中的这一张截图。";
                Approve.Content=MayContinue ? "允许并开始" : "发送";
                AutomationProperties.SetName(Approve,(string)Approve.Content);
            }
            else if (mode==ShareMode.Text)
                ScopeNote.Text=review ? "操作时会复核应用画面" : "仅发送预览中的这一张截图。";
            Describe(desktop);
            Recipients.Text = (captions, review) switch
            {
                (true, true) => "字幕和操作复核已开启",
                (false, true) => "操作复核已开启",
                (true, false) => "实时字幕已开启",
                _ => ""
            };
        }
    }

    void Describe(bool desktop) => Explanation.Text = ModeChoice switch
    {
        Permission.Guide => "只标注和解释，不会点击、输入、滚动或按键。",
        Permission.Preview when MayContinue => "操作前会先预览，随后自动执行。停止后保留已完成的修改。",
        Permission.Preview when desktop => "可打开常用应用和编辑内容。其他操作先问你。",
        Permission.Preview => "可在这个窗口里填空、改稿、勾选、滚动或落子。其余先问你。",
        _ => "可以直接标注。每次操作前都等你确认。"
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
