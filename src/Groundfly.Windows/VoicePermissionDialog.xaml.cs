using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace Groundfly.Windows;

// This first-use prompt needs only the display count. Screen capture and
// microphone access belong to the caller after an explicit grant.
internal partial class VoicePermissionDialog : Window
{
    internal Permission ModeChoice => Mode.SelectedIndex switch
    {
        1 => Permission.Guide,
        2 => Permission.Preview,
        _ => Permission.Ask
    };

    internal VoicePermissionDialog(Window owner, int displayCount, bool moss)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(displayCount);
        InitializeComponent();
        Owner = owner;
        DialogLayout.Fit(this);
        Scope.Text = displayCount == 1 ? "查看整个桌面" : "查看整个桌面，含扩展屏";
        const string revoke = "可在设置中撤销桌面协作授权。";
        RememberNote.ToolTip = revoke;
        AutomationProperties.SetHelpText(Approve, RememberNote.Text + revoke);
        if (moss) Mode.Items.RemoveAt(2);
        Mode.SelectionChanged += (_, _) =>
        {
            Explanation.Text = ModeChoice switch
            {
                Permission.Guide => "只在屏幕上标注和解释，不会替你操作。",
                Permission.Preview => "常用操作预览后自动执行，其他操作先问你。",
                _ => "可直接标注，每次操作前都会等你确认。"
            };
            AutomationProperties.SetHelpText(Mode, Explanation.Text);
        };
        Mode.SelectedIndex = moss ? 0 : 2;
        // Scrolling the whole dialog must not change a permission by accident.
        Mode.PreviewMouseWheel += (_, e) =>
        {
            if (Mode.IsDropDownOpen) return;
            e.Handled = true;
            if (e.Delta > 0) Body.LineUp();
            else if (e.Delta < 0) Body.LineDown();
        };
        ContentRendered += (_, _) => Approve.IsEnabled = Scope.IsVisible && Scope.ActualHeight > 0 &&
            RememberNote.IsVisible && RememberNote.ActualHeight > 0;
    }

    void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Allow(object sender, RoutedEventArgs e)
    {
        if (IsActive && IsVisible && Approve.IsEnabled && Mode.SelectedIndex >= 0 && !Mode.IsDropDownOpen)
            DialogResult = true;
    }
}
