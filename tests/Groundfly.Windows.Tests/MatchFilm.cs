using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;
using SkiaSharp;

// The caller supplies an isolated Edge window after verifying the hosted
// fixture. Capture only that client via PrintWindow and the live WPF visuals.
// No desktop DC, provider packets, accessibility text or keyboard hooks.
internal sealed class MatchFilm : IDisposable
{
    const int IntervalMs = 125;
    readonly DesktopTarget edge;
    readonly ControlScope scope;
    readonly int title;
    readonly DesktopBar bar;
    readonly nint barHandle;
    readonly Stopwatch clock;
    readonly string directory;
    readonly Rect crop;
    readonly CancellationTokenSource stop = new();
    readonly Task worker;
    int disposed;

    public MatchFilm(DesktopBar bar, nint hwnd, Stopwatch clock, string directory)
    {
        bar.Dispatcher.VerifyAccess();
        this.bar = bar;
        this.clock = clock;
        this.directory = directory;
        barHandle = new WindowInteropHelper(bar).Handle;
        edge = new DesktopTarget(hwnd);
        using var browser = Process.GetProcessById(edge.Pid);
        if (!clock.IsRunning || !bar.IsVisible || barHandle == 0 ||
            !browser.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
            !BrowserWindow.IsBrowser(edge, chromiumOnly: true))
            throw new InvalidOperationException("Expected the isolated Edge window and live voice bar");
        scope = ControlScope.Read(edge);
        title = WindowCatalog.TitleStamp(edge) ?? throw new InvalidOperationException("Missing browser window");
        var visible = Rect.Intersect(scope.Client, DesktopScreen.Bounds);
        if (visible.IsEmpty || visible.Width < 320 || visible.Height < 240 ||
            scope.Client.Width > 4096 || scope.Client.Height > 2400)
            throw new InvalidOperationException("Unsupported browser dimensions");
        // Keep native resolution and an even H.264 frame size.
        crop = new Rect(visible.Left, visible.Top, (int)visible.Width & ~1, (int)visible.Height & ~1);
        Directory.CreateDirectory(directory);
        worker = Task.Factory.StartNew(() => Record(stop.Token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    bool InFront()
    {
        var owner = Native.GetForegroundWindow();
        return owner == edge.Handle || owner == barHandle;
    }

    bool SameWindow() => edge.Visible && WindowCatalog.TitleStamp(edge) == title &&
        ControlScope.Read(edge) == scope;

    BitmapSource Capture()
    {
        return WindowFrame.ReadPixels(edge, (pixels, width, height) =>
        {
            if (width != scope.Client.Width || height != scope.Client.Height || !SameWindow())
                throw new InvalidOperationException("Browser changed during capture");
            // Copy before WindowFrame returns its rented buffer to the pool.
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            image.Freeze();
            return image;
        });
    }

    (long Time, BitmapSource Image)? Composite(BitmapSource client, long ready)
    {
        var now = clock.ElapsedMilliseconds;
        if (!InFront() || now - ready > IntervalMs || !bar.IsVisible || !SameWindow()) return null;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var top = scope.Client.TopLeft - crop.TopLeft;
            dc.DrawImage(client, new Rect(top.X, top.Y, scope.Client.Width, scope.Client.Height));
            // The overlay's content includes the real pointer trail when one
            // exists. Its transparent margins carry its desktop coordinates.
            // AnchoredNotes occupy their own overlay. Include the entire
            // product MarkLayer family, even while a task cue is also live.
            foreach (Window window in Application.Current.Windows)
                if (window.Tag is MarkLayer) Include(window);
            if (!Include(bar)) return null;

            bool Include(Window window)
            {
                if (!window.IsVisible || window.Content is not FrameworkElement root ||
                    root.ActualWidth < 1 || root.ActualHeight < 1 || PresentationSource.FromVisual(root) == null)
                    return false;
                var start = root.PointToScreen(new Point()) - crop.TopLeft;
                var end = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight)) - crop.TopLeft;
                var area = new Rect(start.X, start.Y, end.X - start.X, end.Y - start.Y);
                if (!area.IntersectsWith(new Rect(crop.Size))) return false;
                var live = new VisualBrush(root)
                {
                    AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(0, 0, root.ActualWidth, root.ActualHeight)
                };
                dc.DrawRectangle(live, null, area);
                return true;
            }
        }
        var result = new RenderTargetBitmap((int)crop.Width, (int)crop.Height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return (now, result);
    }

    void Record(CancellationToken token)
    {
        var count = 0;
        long first = -1, last = -1;
        try
        {
            using var buffer = new SKBitmap(new SKImageInfo((int)crop.Width, (int)crop.Height,
                SKColorType.Bgra8888, SKAlphaType.Opaque));
            while (!token.IsCancellationRequested)
            {
                var due = clock.ElapsedMilliseconds + IntervalMs;
                if (!SameWindow()) break;
                if (InFront())
                {
                    var image = Capture();
                    var ready = clock.ElapsedMilliseconds;
                    token.ThrowIfCancellationRequested();
                    // WaitAsync lets a UI-thread Dispose release an outstanding
                    // idle-priority sample without pumping the dispatcher.
                    var sample = bar.Dispatcher.InvokeAsync(() => Composite(image, ready),
                        DispatcherPriority.SystemIdle, token).Task.WaitAsync(token).GetAwaiter().GetResult();
                    if (sample is { } frame && frame.Time > last && SameWindow())
                    {
                        frame.Image.CopyPixels(Int32Rect.Empty, buffer.GetPixels(), buffer.ByteCount, buffer.RowBytes);
                        using var jpeg = buffer.Encode(SKEncodedImageFormat.Jpeg, 94)
                            ?? throw new InvalidDataException("JPEG encoding failed");
                        var path = Path.Combine(directory, $"{frame.Time:D8}.jpg");
                        using (var file = File.Create(path + ".part")) jpeg.SaveTo(file);
                        File.Move(path + ".part", path);
                        if (count++ == 0) first = frame.Time;
                        last = frame.Time;
                    }
                }
                // The filename records the actual sample time. Never invent
                // catch-up frames or trim a genuine stall in the application.
                token.WaitHandle.WaitOne((int)Math.Clamp(due - clock.ElapsedMilliseconds, 8, IntervalMs));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Keep the verified prefix and the original test result on failure.
            Console.WriteLine($"match-film stopped ({ex.GetType().Name})");
        }
        finally
        {
            Console.WriteLine($"match-film frames={count} first_ms={first} last_ms={last}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        if (worker.Wait(TimeSpan.FromSeconds(3))) stop.Dispose();
        else
        {
            // The child might be stuck inside PrintWindow. Frames already
            // renamed are complete even if the browser cannot respond again.
            _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
            Console.WriteLine("match-film final window read timed out");
        }
    }
}
