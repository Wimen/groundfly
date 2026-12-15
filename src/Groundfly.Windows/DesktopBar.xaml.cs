using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class MainWindow
{
    const int DesktopKey = 0x4746;
    DesktopBar? bar;

    void EnableDesktop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Ctrl+Alt+G, MOD_NOREPEAT. No keyboard hook or background recording.
        if (!RegisterHotKey(hwnd, DesktopKey, 0x4003, 0x47))
        {
            DesktopHint.Text = "Ctrl+Alt+G 已被占用，桌面模式未启用";
            return;
        }
        HwndSource.FromHwnd(hwnd).AddHook(OnHotKey);
        Closing += (_, _) => { UnregisterHotKey(hwnd, DesktopKey); bar?.Close(); };
    }

    nint OnHotKey(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0312 || wParam != DesktopKey) return 0;
        handled = true;
        if (bar != null) { bar.Close(); return 0; }
        Halt();
        try
        {
            var target = new DesktopTarget(GetForegroundWindow());
            bar = new DesktopBar(target);
            bar.Closed += (_, _) => bar = null;
            bar.Show();
            bar.Activate();
        }
        catch
        {
            bar?.Close();
            bar = null;
            Log("先切换到其他应用，再按 Ctrl+Alt+G");
        }
        return 0;
    }
}

public partial class DesktopBar : Window
{
    readonly DesktopTarget target;
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(150) };
    Window? ring;
    DesktopMatch? pending;
    CancellationTokenSource? request;
    bool submitting;
    internal bool Highlighted => ring?.IsVisible == true;
    internal bool Ready => pending != null && Confirm.IsEnabled;

    internal DesktopBar(DesktopTarget target)
    {
        this.target = target;
        InitializeComponent();
        using var process = Process.GetProcessById(target.Pid);
        AppName.Text = $"{process.ProcessName}    /    本地桌面模式";
        Loaded += (_, _) =>
        {
            Position();
            Activate();
            Command.Focus();
            watch.Start();
        };
        watch.Tick += (_, _) =>
        {
            if (!target.Visible) { Close(); return; }
            if (pending != null && pending.Frame != target.Frame) Cancel("窗口已移动，请重新定位");
        };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            if (e.Key == Key.Enter) { e.Handled = true; if (!e.IsRepeat) await PreviewAsync(); }
        };
        Deactivated += (_, _) => { if (IsVisible && consent == null) Close(); };
        Closed += (_, _) => { watch.Stop(); Cancel(""); };
    }

    void Position(Rect? avoid = null)
    {
        var frame = target.Frame;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (frame.IsEmpty || !GetWindowRect(hwnd, out var b)) return;
        var width = b.Right - b.Left;
        var height = b.Bottom - b.Top;
        var x = frame.Left + (frame.Width - width) / 2;
        var y = frame.Bottom - height - 18;
        if (avoid != null && avoid.Value.IntersectsWith(new Rect(x, y, width, height))) y = frame.Top + 18;
        SetWindowPos(hwnd, -1, (int)x, (int)y, 0, 0, 0x0011);
    }

    void DrawRing(Rect bounds)
    {
        ring = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Topmost = true, ShowActivated = false,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, IsHitTestVisible = false,
            Width = 20, Height = 20, Background = Brushes.Transparent,
            Content = new Border { BorderThickness = new Thickness(3), BorderBrush = Brushes.DodgerBlue,
                CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(25, 30, 144, 255)) }
        };
        var h = new WindowInteropHelper(ring).EnsureHandle();
        // The ring is non-activating and mouse-transparent.
        SetStyle(h, -20, GetStyle(h, -20) | 0x08000020);
        ring.Show();
        SetWindowPos(h, -1, (int)bounds.Left - 5, (int)bounds.Top - 5,
            (int)Math.Ceiling(bounds.Width) + 10, (int)Math.Ceiling(bounds.Height) + 10, 0x0010);
    }

    void ShowMatch(DesktopMatch match)
    {
        Position(match.Bounds);
        DrawRing(match.Bounds);
        pending = match;
        Confirm.IsEnabled = match.Command.Action != DesktopAction.Point;
    }

    void Clear()
    {
        pending = null;
        Confirm.IsEnabled = false;
        ring?.Close();
        ring = null;
    }

    void Cancel(string message)
    {
        request?.Cancel();
        request = null;
        Clear();
        Hint.Text = message;
    }

    void Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && !updatingText) Cancel("Enter 重新定位 · 输入新指令会取消旧目标");
    }

    async void Locate(object sender, RoutedEventArgs e) => await PreviewAsync();
    async void Apply(object sender, RoutedEventArgs e) => await ConfirmAsync();

    internal async Task PreviewAsync()
    {
        if (submitting || !IsVisible) return;
        Cancel("正在查找当前窗口中的控件…");
        var command = DesktopCommand.Parse(Command.Text);
        if (command == null) { Hint.Text = "请用「指出 名称」「点击 名称」或「输入 内容」"; return; }
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        request = source;
        var token = source.Token;
        try
        {
            var match = await Task.Run(() => target.Locate(command, token), token).WaitAsync(token);
            if (request != source || token.IsCancellationRequested || !IsActive || target.Frame != match.Frame) return;
            ShowMatch(match);
            Hint.Text = Ready ? "检查蓝框位置，再点「确认执行」。修改指令可取消。" : "已标出位置，未执行操作。";
        }
        catch (Exception)
        {
            if (request == source) Cancel("没有找到唯一可用目标，请核对名称或空白输入框。");
        }
        finally { if (request == source) request = null; }
    }

    internal async Task ConfirmAsync()
    {
        if (submitting || !Ready || !IsActive || pending == null) return;
        var match = pending;
        var hwnd = new WindowInteropHelper(this).Handle;
        Clear();
        submitting = true;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        request = source;
        var token = source.Token;
        Hint.Text = "正在复核窗口和控件…";
        try
        {
            var outcome = await Task.Run(() => target.Commit(match, hwnd, token), token).WaitAsync(token);
            if (request == source) Hint.Text = outcome;
        }
        catch (Exception)
        {
            if (request == source) Hint.Text = "目标发生变化或应用未响应，请检查窗口。不会自动重试。";
        }
        finally
        {
            submitting = false;
            if (request == source) request = null;
        }
    }
}
