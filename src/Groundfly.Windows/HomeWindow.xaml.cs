using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class HomeWindow : Window
{
    const int DesktopKey = 0x4746;
    DesktopBar? bar;
    MainWindow? chart;
    internal sealed record Choice(nint Handle, int Pid, string Title);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, nint data);
    delegate bool EnumProc(nint hwnd, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder title, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int key, out int value, int length);

    public HomeWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => EnableDesktop();
        Loaded += (_, _) => RefreshWindows();
        Activated += (_, _) => UpdateConnection();
        Closing += (_, _) => { bar?.Close(); chart?.Close(); };
    }

    void UpdateConnection()
    {
        var options = CloudProfile.Current(out _)?.Options;
        Connection.Text = options == null ? "离线可用" :
            $"已配置 · {(options.Region == "cn" ? "北京" : "新加坡")} · {(options.Dedicated ? "专属地址" : "公共地址")}";
    }

    void Settings(object sender, RoutedEventArgs e)
    {
        if (new ConnectionDialog { Owner = this }.ShowDialog() == true)
        {
            UpdateConnection();
            Notice.Text = "设置仅在本次运行中生效。开始共享后才会连接百炼。";
        }
    }

    void RefreshList(object sender, RoutedEventArgs e) => RefreshWindows();

    internal void RefreshWindows()
    {
        var windows = new List<Choice>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || (GetStyle(hwnd, -20) & 0x80) != 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid <= 0 || pid == Environment.ProcessId) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(201);
            if (GetWindowText(hwnd, title, title.Capacity) == 0 || !GetWindowRect(hwnd, out var bounds) ||
                bounds.Right - bounds.Left < 100 || bounds.Bottom - bounds.Top < 80) return true;
            windows.Add(new(hwnd, pid, title.ToString()));
            return true;
        }, 0);
        WindowsList.ItemsSource = windows;
        WindowsList.SelectedIndex = windows.Count > 0 ? 0 : -1;
        StartButton.IsEnabled = windows.Count > 0;
        if (windows.Count == 0) Notice.Text = "还没有可选窗口。先打开练习窗口或其他应用，再按快捷键。";
    }

    void SelectWindow(object sender, SelectionChangedEventArgs e)
    {
        if (StartButton != null) StartButton.IsEnabled = WindowsList.SelectedItem is Choice;
    }

    void Start(object sender, RoutedEventArgs e)
    {
        if (WindowsList.SelectedItem is Choice choice) StartSession(choice.Handle, choice.Pid);
    }

    internal DesktopBar? StartSession(nint selected, int? pid = null)
    {
        if (bar != null) { bar.Close(); return null; }
        try
        {
            var target = new DesktopTarget(selected);
            if (pid != null && (target.Pid != pid || (GetForegroundWindow() != selected && !SetForegroundWindow(selected))))
                throw new InvalidOperationException();
            bar = new DesktopBar(target);
            bar.Closed += (_, _) => bar = null;
            bar.Show();
            bar.Activate();
            return bar;
        }
        catch
        {
            bar?.Close();
            bar = null;
            Notice.Text = "无法在这个窗口启动。请切到要操作的应用，再按 Ctrl+Alt+G。";
            return null;
        }
    }

    void EnableDesktop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!RegisterHotKey(hwnd, DesktopKey, 0x4003, 0x47))
        {
            DesktopHint.Text = "Ctrl+Alt+G 已被占用，请在下方选择一个已打开的窗口。";
            return;
        }
        HwndSource.FromHwnd(hwnd).AddHook(OnHotKey);
        Closing += (_, _) => UnregisterHotKey(hwnd, DesktopKey);
    }

    nint OnHotKey(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0312 || wParam != DesktopKey || !IsEnabled) return 0;
        handled = true;
        StartSession(GetForegroundWindow());
        return 0;
    }

    void Practice(object sender, RoutedEventArgs e)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Groundfly.dll"));
            start.ArgumentList.Add("--practice");
            start.Environment.Remove("DASHSCOPE_API_KEY");
            start.Environment.Remove("DASHSCOPE_BASE_URL");
            Process.Start(start)?.Dispose();
            Notice.Text = "在练习窗口按 Ctrl+Alt+G，输入「指出 预览」后按 Enter。";
        }
        catch (Exception) { Notice.Text = "无法打开练习窗口，请尝试图表示例。"; }
    }

    void Chart(object sender, RoutedEventArgs e)
    {
        if (chart == null)
        {
            chart = new MainWindow(false);
            chart.Closed += (_, _) => { chart = null; UpdateConnection(); };
            chart.Show();
        }
        if (chart.WindowState == WindowState.Minimized) chart.WindowState = WindowState.Normal;
        chart.Activate();
    }
}
