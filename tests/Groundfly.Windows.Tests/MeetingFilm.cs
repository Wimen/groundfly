using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;

// Optional, test-only recording. Read the synthetic child via PrintWindow,
// never a screen DC. Add only this test's WPF bar and current marker, using
// their measured screen positions. Raw service events are never persisted.
sealed class MeetingFilm : IAsyncDisposable
{
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref WindowNavigation.Point position);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Native.Box rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateBitmap(int width, int height, uint planes, uint bits, nint data);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);

    const int FramesPerSecond = 30;
    const uint ClientOnly = 1, RenderFullContent = 2;
    readonly CancellationTokenSource done = new();
    readonly List<long> speech = [];
    readonly DesktopTarget target;
    readonly DesktopBar bar;
    readonly Stopwatch clock;
    readonly string folder;
    readonly Task frames;
    readonly Rect expected;
    readonly Int32Rect client;
    int count;
    long first, last;
    bool verified;

    internal static bool Requested => Environment.GetEnvironmentVariable("GROUNDFLY_RECORD_PRACTICE") == "true";
    internal static Point Anchor(DesktopTarget target)
    {
        var area = ClientArea(target);
        return new Point(area.X + area.Width * .5, area.Y);
    }

    static Int32Rect ClientArea(DesktopTarget target)
    {
        WindowNavigation.Point corner = new();
        if (!target.Visible || !GetClientRect(target.Handle, out var box) ||
            box.Right is < 64 or > 2048 || box.Bottom is < 64 or > 1536 ||
            !ClientToScreen(target.Handle, ref corner))
            throw new PracticeFailure("invalid practice window");
        return new Int32Rect(corner.X, corner.Y, box.Right, box.Bottom);
    }

    internal MeetingFilm(DesktopTarget target, DesktopBar bar, Process child, Stopwatch clock, bool moss)
    {
        if (!Requested || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Groundfly model comparison" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Wimen/groundfly" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/main" ||
            target.Pid != child.Id || !target.Visible || target.Handle != child.MainWindowHandle ||
            !string.Equals(child.MainModule?.FileName, Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"),
                StringComparison.OrdinalIgnoreCase) || !child.MainWindowTitle.StartsWith("会议便笺"))
            throw new PracticeFailure("recording restricted to the hosted practice app");
        this.target = target;
        this.bar = bar;
        this.clock = clock;
        expected = target.Frame;
        client = ClientArea(target);
        folder = Path.Combine("artifacts", "recording-in-progress", moss ? "moss" : "qwen");
        frames = Task.Run(() => Collect(done.Token));
    }

    internal void Speech() => speech.Add(clock.ElapsedMilliseconds);

    // Keep the native text and edges. The worker bypasses the resize and
    // JPEG compression used to send images to the provider.
    BitmapSource ReadClient()
    {
        if (target.Frame != expected || ClientArea(target) != client)
            throw new PracticeFailure("practice target changed");
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new PracticeFailure("recording memory DC unavailable");
        nint bitmap = 0, prior = 0;
        try
        {
            bitmap = CreateBitmap(client.Width, client.Height, 1, 32, 0);
            if (bitmap == 0 || (prior = SelectObject(dc, bitmap)) == 0 ||
                !target.Visible || !PrintWindow(target.Handle, dc, ClientOnly | RenderFullContent) ||
                target.Frame != expected)
                throw new PracticeFailure("practice client capture failed");
            var raw = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var opaque = new FormatConvertedBitmap(raw, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return opaque;
        }
        finally
        {
            if (prior != 0) SelectObject(dc, prior);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    // One render pass samples all live WPF visuals together. An absolute
    // viewbox retains transparent margins around the marker and the pointer.
    (long Time, BitmapSource Image) Composite(BitmapSource pixels)
    {
        if (!bar.IsVisible || target.Frame != expected || ClientArea(target) != client)
            throw new PracticeFailure("recording subject changed");
        var timestamp = clock.ElapsedMilliseconds;
        var scene = new DrawingVisual();
        using (var context = scene.RenderOpen())
        {
            context.DrawImage(pixels, new Rect(0, 0, client.Width, client.Height));
            foreach (Window overlay in Application.Current.Windows)
                if (overlay.Tag is DesktopMarker or GuideLayer) Include(overlay);
            if (!Include(bar)) throw new PracticeFailure("floating bar unavailable");

            bool Include(Window overlay)
            {
                if (!overlay.IsVisible || overlay.Content is not FrameworkElement root ||
                    root.ActualWidth < 1 || root.ActualHeight < 1 || PresentationSource.FromVisual(root) == null)
                    return false;
                var top = root.PointToScreen(new Point());
                var bottom = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
                var brush = new VisualBrush(root)
                {
                    AutoLayoutContent = false,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(0, 0, root.ActualWidth, root.ActualHeight)
                };
                context.DrawRectangle(brush, null, new Rect(top.X - client.X, top.Y - client.Y, bottom.X - top.X, bottom.Y - top.Y));
                return true;
            }
        }
        var bitmap = new RenderTargetBitmap(client.Width, client.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(scene);
        bitmap.Freeze();
        return (timestamp, bitmap);
    }

    async Task Collect(CancellationToken ct)
    {
        await using var writer = new RecordingFrames(folder);
        long next = clock.ElapsedMilliseconds * FramesPerSecond;
        while (!ct.IsCancellationRequested && clock.ElapsedMilliseconds < 30000)
        {
            // Track fractional deadlines. Late samples keep their measured
            // timestamps, and missed intervals are never replayed.
            var delay = next / FramesPerSecond - clock.ElapsedMilliseconds;
            if (delay > 0) await Task.Delay((int)delay, ct);
            ct.ThrowIfCancellationRequested();
            var pixels = ReadClient();
            var sample = await bar.Dispatcher.InvokeAsync(() => Composite(pixels), DispatcherPriority.Background, ct);
            if (writer.TryAdd(sample.Time, sample.Image))
            {
                if (count++ == 0) first = sample.Time;
                last = sample.Time;
            }
            next = Math.Max(next + 1000, clock.ElapsedMilliseconds * FramesPerSecond);
        }
    }

    internal async Task Complete()
    {
        await Task.Delay(1100);
        done.Cancel();
        try { await frames; } catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        if (count < 10 || speech.Count is < 1 or > 2 || first >= speech[0] || last <= speech[^1])
            throw new PracticeFailure("incomplete synthetic recording");
        var timing = new { firstFrameMs = first, lastFrameMs = last, frameCount = count, audioOffsetsMs = speech.Select(t => t - first).ToArray() };
        File.WriteAllText(Path.Combine(folder, "timing.json"), JsonSerializer.Serialize(timing));
        Directory.CreateDirectory("artifacts/verified-meeting");
        Directory.Move(folder, Path.Combine("artifacts", "verified-meeting", Path.GetFileName(folder)));
        verified = true;
        Console.WriteLine($"PASS / recorded {count} client and WPF overlay frames, {last - first} ms");
    }

    public async ValueTask DisposeAsync()
    {
        done.Cancel();
        try { await frames; }
        catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        finally
        {
            done.Dispose();
            if (!verified) Console.Error.WriteLine("Incomplete recording excluded from demo");
        }
    }
}
