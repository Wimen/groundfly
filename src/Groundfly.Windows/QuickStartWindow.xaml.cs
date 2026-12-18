using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal partial class QuickStartWindow : Window
{
    // Only the introduction has been seen. No credentials or permissions.
    static readonly ProfileStore.ProtectedFile Marker = new("quick-start.dat");
    static readonly byte[] Purpose = "Groundfly.Windows/quick-start/v1"u8.ToArray();
    internal static bool Seen => Marker.Exists && Marker.Read<object>(Purpose, bytes => bytes is [1] ? true : null) is true;
    internal static bool MarkSeen() => Marker.Write(Purpose, [1]);

    readonly FloatingDock dock;
    bool scheduled;
    internal QuickStartWindow(FloatingDock dock, bool shortcutAvailable)
    {
        InitializeComponent();
        this.dock = dock;
        Owner = dock;
        if (dock.VoiceReady)
        {
            QuickVoice.Content = "开始语音协作";
            AutomationProperties.SetHelpText(QuickVoice, "开始桌面语音协作。第一次会询问权限。");
        }
        if (!shortcutAvailable) Shortcut.Visibility = Visibility.Collapsed;
        Left = dock.Left + dock.Capsule.Margin.Left + (dock.Wing.Width - Width) / 2;
        Top = dock.Top + dock.Capsule.Margin.Top + dock.Wing.Height;
        // A non-activating window cannot rely on ButtonBase getting mouse
        // capture. A drag across rows must never start voice on release.
        Button? pressed = null;
        foreach (var item in new[] { CloseButton, QuickVoice })
        {
            item.PreviewMouseLeftButtonDown += (_,e) => { e.Handled = true; pressed = item; };
            item.MouseLeave += (_,_) => pressed = null;
            item.PreviewMouseLeftButtonUp += (_,e) =>
            {
                e.Handled = true;
                var match = pressed == item && new Rect(item.RenderSize).Contains(e.GetPosition(item));
                pressed = null;
                if (match) item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
        }
        SourceInitialized += (_,_) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetStyle(handle, -20, GetStyle(handle, -20) | 0x08000080);
            HwndSource.FromHwnd(handle).AddHook(FloatingDock.KeepFocus);
        };
        Loaded += (_,_) => Position();
        SizeChanged += Schedule;
        DpiChanged += Schedule;
        dock.LocationChanged += Schedule;
        dock.DpiChanged += Schedule;
        Closed += (_,_) =>
        {
            dock.LocationChanged -= Schedule;
            dock.DpiChanged -= Schedule;
        };
    }

    void Schedule(object? sender, EventArgs e)
    {
        if (!IsLoaded || scheduled) return;
        scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            scheduled = false;
            Position();
        });
    }

    void Position()
    {
        if (!IsVisible || !dock.IsVisible) return;
        var wing = dock.InputButton;
        // The native dock reserves invisible space on the right for hover
        // actions. Measure the wing itself, on its own monitor, in pixels.
        var origin = wing.PointToScreen(new Point(wing.ActualWidth / 2, 0));
        var bottom = wing.PointToScreen(new Point(wing.ActualWidth / 2, wing.ActualHeight));
        var work = WorkArea(new Point(origin.X, (origin.Y + bottom.Y) / 2));
        var handle = new WindowInteropHelper(this).Handle;
        if (work.IsEmpty || !GetWindowRect(handle, out var box)) return;
        var dpi = VisualTreeHelper.GetDpi(wing);
        var below = work.Bottom - bottom.Y;
        var above = origin.Y - work.Top;
        MaxWidth = Math.Max(1, Math.Floor(work.Width / dpi.DpiScaleX));
        MaxHeight = Math.Max(1, Math.Floor(Math.Max(above, below) / dpi.DpiScaleY));
        var rect = box.Rect;
        var x = Math.Round(origin.X - rect.Width / 2);
        var y = below >= rect.Height || below >= above ? bottom.Y : origin.Y - rect.Height;
        int left = (int)Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - rect.Width));
        int top = (int)Math.Clamp(Math.Round(y), work.Top, Math.Max(work.Top, work.Bottom - rect.Height));
        if (left != box.Left || top != box.Top)
            SetWindowPos(handle, 0, left, top, 0, 0, 0x0015);
    }
}
