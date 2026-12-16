using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// This is an inert launcher, not a capture session. WM_MOUSEACTIVATE and
// WS_EX_NOACTIVATE keep the user's app in front while the pill is being clicked.
public partial class FloatingDock : Window
{
    readonly Func<nint, bool> start;
    readonly Action restore;
    WindowNavigation.Point? origin;
    Rect startRect;
    nint Handle => new WindowInteropHelper(this).Handle;

    internal FloatingDock(Func<nint, bool> start, Action restore)
    {
        this.start = start;
        this.restore = restore;
        InitializeComponent();
        Left = SystemParameters.WorkArea.Right - Width - 18;
        Top = SystemParameters.WorkArea.Bottom - Height - 18;
        SourceInitialized += (_, _) =>
        {
            SetStyle(Handle, -20, GetStyle(Handle, -20) | 0x08000080);
            HwndSource.FromHwnd(Handle).AddHook(KeepFocus);
        };
        IsVisibleChanged += (_,_) => { if (IsVisible) { State.Text = "待机"; Orb.Submit(); } };
    }

    static nint KeepFocus(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message != 0x21) return 0;
        handled = true;
        return 3;
    }

    void Open(object sender, RoutedEventArgs e)
    {
        Orb.Submit();
        if (!start(GetForegroundWindow())) State.Text = "选窗口";
    }

    void Restore(object sender, RoutedEventArgs e) => restore();

    void Grab(object sender, MouseButtonEventArgs e)
    {
        if (!WindowNavigation.GetCursorPos(out var mouse) || !GetWindowRect(Handle, out var box)) return;
        origin = mouse;
        startRect = box.Rect;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (origin is not { } from || e.LeftButton != MouseButtonState.Pressed ||
            !((UIElement)sender).IsMouseCaptured || !WindowNavigation.GetCursorPos(out var mouse)) return;
        SetWindowPos(Handle, -1, (int)startRect.Left + mouse.X - from.X, (int)startRect.Top + mouse.Y - from.Y, 0,0,0x11);
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        origin = null;
        ((UIElement)sender).ReleaseMouseCapture();
        var work = WorkArea(Handle);
        if (work.IsEmpty || !GetWindowRect(Handle, out var bounds)) return;
        var r = bounds.Rect;
        SetWindowPos(Handle,-1,(int)Math.Clamp(r.Left,work.X,Math.Max(work.X,work.Right-r.Width)),
            (int)Math.Clamp(r.Top,work.Y,Math.Max(work.Y,work.Bottom-r.Height)),0,0,0x11);
    }
}
