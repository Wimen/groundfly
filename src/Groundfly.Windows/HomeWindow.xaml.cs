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
    const string IdleNotice = "本地指令可离线使用。共享前可先检查窗口画面。";
    const string NoWindows = "没有可选窗口。打开其他应用后刷新，或试试下方的离线练习。";
    readonly DesktopDispatch dispatch = new();
    DesktopBar? bar;
    FloatingDock? dock;
    bool floating;
    MainWindow? chart;
    internal sealed record Choice(nint Handle, int Pid, string Title);

    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, nint data);
    delegate bool EnumProc(nint hwnd, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder title, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int key, out int value, int length);

    public HomeWindow()
    {
        InitializeComponent();
        Notice.Text = IdleNotice;
        PointerMotion.IsChecked = PointerTrail.Animated;
        PointerMotion.IsEnabled = !SystemParameters.HighContrast;
        PointerMotion.Checked += (_,_) => PointerTrail.MotionPreference = true;
        PointerMotion.Unchecked += (_,_) => PointerTrail.MotionPreference = false;
        Pace.SelectionChanged += (_,_) => DesktopBar.PreviewMs = Pace.SelectedIndex switch
            { 1 => 1500, 2 => 430, _ => 850 };
        SourceInitialized += (_, _) => EnableDesktop();
        Loaded += (_, _) => RefreshWindows();
        Activated += (_, _) => UpdateConnection();
        StateChanged += (_,_) =>
        {
            if (floating && WindowState != WindowState.Minimized)
            {
                floating = false;
                dock?.Hide();
            }
        };
        Closing += (_, _) => { floating = false; bar?.Close(); dock?.Close(); chart?.Close(); };
    }

    void Float(object sender, RoutedEventArgs e)
    {
        if (bar != null) return;
        dock ??= new FloatingDock((h, voice) =>
        {
            if (!IsEnabled || StartSession(h) is not { } active) return false;
            if (voice) active.BeginVoice();
            return true;
        }, () =>
        {
            WindowState = WindowState.Normal;
            Activate();
        });
        floating = true;
        WindowState = WindowState.Minimized;
        dock.Show();
    }

    void UpdateConnection()
    {
        var profile = CloudProfile.Current(out _);
        if (profile == null)
        {
            Connection.Text = CloudProfile.Defaults().IsMoss switch
            {
                true => "离线可用，MOSS-Live 1.1 待配置",
                false => "离线可用，Qwen 待配置",
                null => "离线可用，请先选择实时模型"
            };
            return;
        }
        var model = profile.IsMoss ? profile.ModelName : $"{profile.ModelName}（{profile.RegionName}）";
        Connection.Text = $"{model} 已配置，" + (profile.DecisionKey != null ? "可选百炼复核" : "复核未配置");
    }

    void Settings(object sender, RoutedEventArgs e)
    {
        if (new ConnectionDialog { Owner = this }.ShowDialog() == true)
        {
            chart?.ResetVoiceConsent();
            UpdateConnection();
            Notice.Text = "模型设置仅在本次运行中生效。";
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
        var selected = WindowsList.SelectedItem as Choice;
        WindowsList.ItemsSource = windows;
        WindowsList.SelectedItem = windows.Find(w => w.Handle == selected?.Handle && w.Pid == selected.Pid)
            ?? windows.FirstOrDefault();
        StartButton.IsEnabled = windows.Count > 0;
        if (windows.Count == 0) Notice.Text = NoWindows;
        else if (Notice.Text == NoWindows) Notice.Text = IdleNotice;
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
            if (selected == 0 || selected == GetShellWindow() || !GetWindowRect(selected, out var box) ||
                box.Rect.Width < 100 || box.Rect.Height < 80 || (GetStyle(selected,-20) & 0x80) != 0)
                throw new InvalidOperationException();
            var target = new DesktopTarget(selected);
            // The optional window picker owns the foreground. Put its
            // selection on top without sending focus there and then racing
            // to take it back into the command bar.
            if (pid != null && (target.Pid != pid || GetForegroundWindow() != selected &&
                !SetWindowPos(selected,0,0,0,0,0,0x0013))) throw new InvalidOperationException();
            bar = new DesktopBar(target, floating ? dock?.Anchor : null, dispatch);
            bar.Closed += (_, _) =>
            {
                bar = null;
                if (floating && IsVisible) dock?.Show();
            };
            dock?.Hide();
            bar.Show();
            if (!bar.IsActive && !bar.Activate())
            {
                bar.Close();
                return null;
            }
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
            Keys.Visibility = Visibility.Collapsed;
            DesktopHint.Text = "Ctrl+Alt+G 已被占用，请从下方选择窗口。";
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

    static Process OpenExample(string option)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Groundfly.dll"));
        start.ArgumentList.Add(option);
        // Leave foreground ownership with the launcher until its own command
        // bar is active. A second process may not give foreground back on demand.
        if (option == "--day") start.ArgumentList.Add("--with-bar");
        start.Environment.Remove("MOSS_API_KEY");
        start.Environment.Remove("DASHSCOPE_API_KEY");
        start.Environment.Remove("DASHSCOPE_BASE_URL");
        return Process.Start(start) ?? throw new InvalidOperationException();
    }

    void Practice(object sender, RoutedEventArgs e)
    {
        try
        {
            OpenExample("--practice").Dispose();
            Notice.Text = "在练习窗口按 Ctrl+Alt+G，输入「指出 预览」后按 Enter。";
        }
        catch (Exception) { Notice.Text = "无法打开练习窗口，请尝试图表示例。"; }
    }

    async void Demo(object sender, RoutedEventArgs e) => await OpenDayAsync(true);
    async void Day(object sender, RoutedEventArgs e) => await OpenDayAsync(false);

    internal async Task OpenDayAsync(bool guided)
    {
        if (!DayButton.IsEnabled || bar != null) return;
        DemoButton.IsEnabled = DayButton.IsEnabled = false;
        Notice.Text = "正在打开独立的日程窗口…";
        try
        {
            using var child = OpenExample("--day");
            for (int i = 0; i < 120 && child.MainWindowHandle == 0; i++)
            {
                await Task.Delay(100);
                if (!IsVisible || child.HasExited || bar != null) return;
                child.Refresh();
            }
            await Task.Delay(350);
            child.Refresh();
            if (!IsVisible || bar != null || child.HasExited || child.MainWindowHandle == 0 ||
                !child.MainWindowTitle.StartsWith("日程与食谱", StringComparison.Ordinal))
            {
                Notice.Text = "没有找到日程示例，请关闭示例后重试。";
                return;
            }
            var owner = GetForegroundWindow();
            if (owner != child.MainWindowHandle && owner != new WindowInteropHelper(this).Handle)
            {
                Notice.Text = "已切换应用，未启动演示。可以在日程窗口按 Ctrl+Alt+G。";
                return;
            }
            var target = new DesktopTarget(child.MainWindowHandle);
            if (target.Pid != child.Id || !SetWindowPos(target.Handle, 0, 0, 0, 0, 0, 0x0013))
                throw new InvalidOperationException();
            var session = StartSession(target.Handle);
            if (session == null) return;
            await Task.Delay(300);
            if (!session.IsActive || !session.IsVisible)
            {
                Notice.Text = "指令栏没有获得焦点。请在日程窗口按 Ctrl+Alt+G。";
                if (session.IsVisible) session.Close();
                return;
            }
            session.AttachDayExample(child);
            Notice.Text = "日程与食谱已打开。重新开始时会使用新的配方用量。";
            if (guided)
            {
                Notice.Text = "正在运行离线演示。";
                await session.RunDayDemoAsync(child);
                Notice.Text = session.IsVisible ? session.Hint.Text : "离线演示已关闭。";
            }
            else
            {
                session.Command.Text = DesktopBar.DayRequest;
                session.Command.SelectAll();
                session.Hint.Text = "Enter 逐步练习，Ctrl+G 查看三个位置。";
            }
        }
        catch (Exception) { Notice.Text = "无法启动演示，请在日程窗口按 Ctrl+Alt+G 后试试「圈出 创意评审」。"; }
        finally { DemoButton.IsEnabled = DayButton.IsEnabled = true; }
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
