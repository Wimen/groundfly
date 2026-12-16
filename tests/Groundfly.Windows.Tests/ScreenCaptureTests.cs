using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;

internal static class ScreenCaptureTests
{
    static void Reject(Action probe)
    {
        try { probe(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Accepted an invalid screen or coordinate");
    }

    static void Geometry()
    {
        var bounds = new Rect(-1600, -200, 3520, 1280);
        var left = new Rect(-1600, -200, 1600, 900);
        var right = new Rect(0, 0, 1920, 1080);
        var layout = new DesktopScreen.Layout(bounds, (1, left), (2, right));
        if (layout.Count != 2 || layout.Mark(new(0, 0)) != new Rect(-1600, -200, 34, 34) ||
            layout.Mark(new(500, 500)) != new Rect(143, 423, 34, 34) ||
            layout.Mark(new(1000, 1000)) != new Rect(1886, 1046, 34, 34) ||
            !layout.SameAs(new(bounds, (2, right), (1, left))) ||
            layout.SameAs(new(bounds, (2, left), (1, right))) ||
            layout.SameAs(new(bounds, (1, new Rect(-1600, -200, 1600, 800)), (2, right))) ||
            layout.SameAs(null))
            throw new InvalidOperationException("Desktop projection or monitor identity");
        Reject(() => layout.Mark(new(0, 1000))); // A gap below the left monitor.
        Reject(() => layout.Mark(new(-1, 500)));
        Reject(() => layout.Mark(new(0, 1001)));
        Reject(() => new DesktopScreen.Layout(Rect.Empty));
        Reject(() => new DesktopScreen.Layout(bounds, (1, right)));
        Reject(() => new DesktopScreen.Layout(bounds, (1, left), (1, right)));
        var excessive = new Rect(0, 0, 8192, 8192);
        Reject(() => new DesktopScreen.Layout(excessive, (1, excessive)));
        Console.WriteLine("PASS / negative display origin, gaps, pixel limits and same-size monitor changes");
    }

    static Window Cover(Rect bounds, Brush color, bool overlay)
    {
        var window = new Window
        {
            Topmost = true, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = overlay, Background = color
        };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (Native.SetWindowPos(hwnd, -1, (int)bounds.Left, (int)bounds.Top, (int)bounds.Width,
            (int)bounds.Height, 0x0010) && Native.GetWindowRect(hwnd, out var box) && box.Rect == bounds)
            return window;
        window.Close();
        throw new InvalidOperationException("Test surface did not cover the intended area");
    }

    static bool Pattern(WindowFrame frame)
    {
        var image = new FormatConvertedBitmap(frame.Preview, PixelFormats.Bgr24, null, 0);
        var sample = new byte[3];
        void Read(int x) => image.CopyPixels(new Int32Rect(x, image.PixelHeight / 2, 1, 1), sample, 3, 0);
        Read(image.PixelWidth / 4);
        if (sample[0] < 200 || sample[2] > 60) return false;
        Read(image.PixelWidth * 3 / 4);
        return sample[2] > 200 && sample[0] < 60;
    }

    internal static async Task Run()
    {
        Geometry();
        // Local offline tests never sample a user's screen. The hosted test
        // covers the disposable display with solid colors and stores no files.
        if (!DayRecorder.Allowed) return;
        var bounds = DesktopScreen.Bounds;
        if (bounds.IsEmpty || DesktopScreen.Count != 1)
            throw new InvalidOperationException("Expected one active hosted display");
        var canvas = Cover(bounds, Brushes.Blue, false);
        Window? overlay = null;
        try
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new());
            var right = new Border { Background = Brushes.Red };
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            canvas.Content = grid;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(180);
            var initial = await Task.Run(DesktopScreen.Capture);
            if (initial.Bounds != bounds || initial.Screen?.Count != 1 || !DesktopScreen.IsCurrent(initial) ||
                !initial.Preview.IsFrozen || initial.Preview.PixelWidth > 1280 || initial.Preview.PixelHeight > 900 ||
                initial.Jpeg.Length > 194560 || !Pattern(initial))
                throw new InvalidOperationException("Missing color pattern or invalid JPEG bounds");
            var client = initial with { Screen = null };
            if (DesktopScreen.IsCurrent(client)) throw new InvalidOperationException("Client accepted as desktop");
            Reject(() => DesktopScreen.Capture(client));
            var mark = DesktopScreen.Mark(new(250, 500));
            var region = Rect.Inflate(mark, 40, 40);
            overlay = Cover(region, Brushes.Lime, true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(180);
            if (Pattern(await Task.Run(() => DesktopScreen.Capture(initial))))
                throw new InvalidOperationException("Missing non-excluded layered overlay");
            if (!DesktopScreen.Exclude(overlay)) throw new InvalidOperationException("Overlay exclusion unavailable");
            await Task.Delay(180);
            if (!Pattern(await Task.Run(() => DesktopScreen.Capture(initial))))
                throw new InvalidOperationException("Overlay remained visible to desktop capture");
            Console.WriteLine("PASS / in-memory desktop JPEG, layered overlay excluded and client scope kept separate");
        }
        finally
        {
            overlay?.Close();
            canvas.Close();
        }
    }
}
