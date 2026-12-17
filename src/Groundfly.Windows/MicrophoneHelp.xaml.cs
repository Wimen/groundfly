using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Windows;
using System.Windows.Input;
using Groundfly.Core;

namespace Groundfly.Windows;

internal partial class MicrophoneHelp : Window
{
    const string PrivacyPage = "ms-settings:privacy-microphone";
    const string SoundPage = "ms-settings:sound";
    readonly Action<string> launch;
    readonly string target;

    static string PathFor(string page) => page == SoundPage ? "系统  ›  声音  ›  输入"
        : OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            ? "隐私和安全性  ›  麦克风" : "隐私  ›  麦克风";

    internal MicrophoneHelp(MicrophoneIssue issue, Action<string>? launchSettings = null)
    {
        InitializeComponent();
        DialogLayout.Fit(this);
        launch = launchSettings ?? (page => Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose());
        target = issue == MicrophoneIssue.Denied ? PrivacyPage : SoundPage;
        Location.Text = "设置  ›  " + PathFor(target);
        if (issue == MicrophoneIssue.Unavailable) PrivacyLine.Visibility = Visibility.Visible;
        (Heading.Text, Advice.Text) = issue switch
        {
            MicrophoneIssue.Denied => ("需要麦克风权限",
                "请开启麦克风访问权限，并允许桌面应用访问麦克风。如果开关由组织管理，请联系管理员。"),
            MicrophoneIssue.Missing => ("未检测到麦克风",
                "请连接麦克风，并在声音设置中选择输入设备。"),
            MicrophoneIssue.Busy => ("麦克风正被占用",
                "请关闭独占麦克风的应用，或切换到其他输入设备。"),
            MicrophoneIssue.Unavailable => ("麦克风暂时不可用",
                "请在声音设置中测试麦克风，或切换输入设备。"),
            _ => throw new ArgumentOutOfRangeException(nameof(issue))
        };
        Title = "Groundfly · " + Heading.Text;
    }

    void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void OpenSettings(object sender, RoutedEventArgs e) => Launch(target);

    void OpenPrivacy(object sender, RoutedEventArgs e) => Launch(PrivacyPage);

    void Launch(string page)
    {
        try { launch(page); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException
            or SecurityException or UnauthorizedAccessException)
        {
            Fallback.Text = "无法自动打开。请按 Win + I，前往「" + PathFor(page) + "」。";
            Fallback.Visibility = Visibility.Visible;
            Dismiss.Content = "知道了";
            Fallback.BringIntoView();
            return;
        }
        // Closing this dialog never authorizes or resumes a session.
        Close();
    }
}
