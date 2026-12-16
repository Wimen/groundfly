using System.Windows;

namespace Groundfly.Windows;

internal enum Permission { Ask, Guide, Preview }

public partial class ShareDialog : Window
{
    internal Permission ModeChoice => Mode.SelectedIndex switch
        { 1 => Permission.Guide, 2 => Permission.Preview, _ => Permission.Ask };

    internal ShareDialog(Window owner, WindowFrame frame, string app, string region, string model, ShareMode mode, bool dedicated)
    {
        InitializeComponent();
        Owner = owner;
        MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 32);
        Heading.Text = mode == ShareMode.Text ? "发送这张窗口截图？" : "共享这个窗口和麦克风？";
        Summary.Text = mode switch
        {
            ShareMode.Text => "将这一张截图和输入的文字发送至百炼。麦克风保持关闭。",
            ShareMode.Once => "将这一张截图和接下来的一句语音发送至百炼，最长 25 秒。",
            _ => "将麦克风、操作结果和本窗口后续画面发送至百炼。每秒最多一张，最长 60 秒。按 Esc 随时结束。"
        };
        Snapshot.Source = frame.Preview;
        Service.Text = $"{app}   ·   百炼{(region == "cn" ? "北京" : "新加坡")}   ·   {model}";
        Approve.Content = mode switch { ShareMode.Text => "发送", ShareMode.Once => "说一句", _ => "开始语音" };
        LiveOptions.Visibility = mode == ShareMode.Live ? Visibility.Visible : Visibility.Collapsed;
        More.Header = mode == ShareMode.Live ? "字幕与决策复核" : "决策复核";
        DecisionOptIn.IsEnabled = dedicated;
        DecisionNote.Text = dedicated ?
            "单独计费。另发此窗口后续截图、请求或字幕、步骤和候选位置。最长 60 秒，最多 8 次，每次 1 至 2 张图。" :
            "复核需在百炼设置中填写专属 Base URL。基础功能仅需要 API Key。";
        Mode.SelectionChanged += (_,_) => Describe();
        Describe();
    }

    void Describe() => Explanation.Text = ModeChoice switch
    {
        Permission.Guide => "只在屏幕上标注和解释。不会点击、输入、滚动或按键。",
        Permission.Preview => "允许预览后填写空白框、切换复选框和滚动。点击按钮和快捷键仍会先问你。",
        _ => "只标注时直接显示。改动前显示目标，等你确认。"
    };

    void Allow(object sender, RoutedEventArgs e) => DialogResult = true;
}
