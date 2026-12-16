using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Groundfly.Capture.Probe;

// The seven-segment display is decoded from returned BGRA pixels. Four
// fiducials near the edges reject a title bar or the wrong client crop.
sealed class Digits : FrameworkElement
{
    static readonly int[] Masks = [63, 6, 91, 79, 102, 109, 125, 7, 127, 111];
    static readonly Rect[] Segments = [new(264, 40, 112, 20), new(378, 62, 20, 106),
        new(378, 192, 20, 106), new(264, 300, 112, 20), new(242, 192, 20, 106),
        new(242, 62, 20, 106), new(264, 170, 112, 20)];
    int mask;
    public void Show(int digit) { mask = Masks[digit]; InvalidateVisual(); }

    protected override void OnRender(DrawingContext c)
    {
        c.PushTransform(new ScaleTransform(RenderSize.Width / 640, RenderSize.Height / 360));
        c.DrawRectangle(Brushes.White, null, new(0, 0, 640, 360));
        foreach (int x in new[] { 0, 628 })
            foreach (int y in new[] { 0, 348 }) c.DrawRectangle(Brushes.Blue, null, new(x, y, 12, 12));
        for (int i = 0; i < Segments.Length; i++)
            if ((mask & (1 << i)) != 0) c.DrawRoundedRectangle(Brushes.Black, null, Segments[i], 6, 6);
        c.Pop();
    }

    public static int Read(byte[] bgra, Layout layout)
    {
        int At(double x, double y) =>
            4 * ((int)(y * layout.Height / 360) * layout.Width + (int)(x * layout.Width / 640));
        for (int i = 0; i < bgra.Length; i += 4)
            if (bgra[i] > 200 && bgra[i + 1] < 60 && bgra[i + 2] > 200)
                throw new InvalidOperationException("Occluder leaked into the client");
        foreach (int x in new[] { 6, 634 })
            foreach (int y in new[] { 6, 354 })
            {
                var p = At(x, y);
                if (bgra[p] < 200 || bgra[p + 1] > 60 || bgra[p + 2] > 60) return -1;
            }
        int code = 0;
        for (int i = 0; i < Segments.Length; i++)
        {
            var r = Segments[i];
            var p = At(r.X + r.Width / 2, r.Y + r.Height / 2);
            if (bgra[p + 1] < 60) code |= 1 << i;
            else if (bgra[p + 1] < 200) return -1;
        }
        return Array.IndexOf(Masks, code);
    }
}

sealed class Reader(Fixture fixture, bool graphics) : IDisposable
{
    public readonly Layout Expected = fixture.Current();
    public readonly WindowsCapture? Capture = graphics ? new(fixture) : null;

    public sealed class Invalidated : InvalidOperationException;

    public void Verify(Layout current)
    {
        if (Expected != current) throw new Invalidated();
    }

    public async Task<(byte[] Pixels, double? Timestamp)> Next(CancellationToken ct)
    {
        Verify(fixture.Current());
        byte[] pixels;
        double? stamp = null;
        if (Capture == null) pixels = await fixture.Print(Expected, ct);
        else
        {
            var frame = await Capture.Next(ct);
            pixels = Expected.Crop(frame.Pixels, frame.Width, frame.Height);
            stamp = frame.Timestamp;
        }
        Verify(fixture.Current());
        return (pixels, stamp);
    }
    public void Dispose() => Capture?.Dispose();
}

static class Program
{
    // WGC SystemRelativeTime is a QPC timestamp. PrintWindow has no
    // equivalent, so only submission-to-readback latency is comparable.
    static double Now => Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency);
    static double Round(double ms) => Math.Round(ms, 2);
    static object? Distribution(List<double> samples)
    {
        if (samples.Count == 0) return null;
        samples.Sort();
        return new { p50 = Round(samples[(samples.Count - 1) / 2]), p95 = Round(samples[(int)Math.Ceiling(samples.Count * .95) - 1]) };
    }

    static async Task<object> Measure(Fixture fixture, bool graphics)
    {
        using var process = Process.GetCurrentProcess();
        var latency = new List<double>();
        var ages = new List<double>();
        var timestampOffsets = new List<double>();
        int invalidTimestamps = 0;
        double? previousTimestamp = null;
        var uncovered = new HashSet<int>();
        var covered = new HashSet<int>();
        var guardChecks = new List<string>();
        int stale = 0;
        async Task<int> ShowAndVerify(Reader reader, int digit, Window? cover, bool measure = true)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var started = Now;
            fixture.Panel.Show(digit);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            while (true)
            {
                limit.Token.ThrowIfCancellationRequested();
                if (cover != null && !fixture.CoveredBy(cover)) throw new InvalidOperationException("Cover lost its position");
                var (pixels, stamp) = await reader.Next(limit.Token);
                var received = Now;
                var observed = Digits.Read(pixels, reader.Expected);
                if (observed == digit)
                {
                    if (!measure) return observed;
                    (cover == null ? uncovered : covered).Add(observed);
                    latency.Add(received - started);
                    if (stamp.HasValue)
                    {
                        // Some desktop compositors report a presentation
                        // timestamp later than our readback. Never clamp that to
                        // zero or mix it into frame-age percentiles. Keep the
                        // signed range, flag the run and invalidate the entire
                        // age distribution. Pixel checks remain mandatory.
                        var age = received - stamp.Value;
                        timestampOffsets.Add(age);
                        if (age < 0 || age > 6000 || stamp <= previousTimestamp) invalidTimestamps++;
                        else ages.Add(age);
                        previousTimestamp = stamp;
                    }
                    return observed;
                }
                stale++;
                await Task.Delay(10, limit.Token);
            }
        }

        async Task RequireInvalidated(Reader reader, string change)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await reader.Next(limit.Token);
                throw new InvalidOperationException($"Accepted a frame after {change}");
            }
            catch (Reader.Invalidated) { guardChecks.Add(change); }
        }

        var cpu = process.TotalProcessorTime;
        var start = Now;
        double first, wall, cpuMs;
        int replaced;
        string? driver;
        uint dpi;
        using (var reader = new Reader(fixture, graphics))
        {
            driver = reader.Capture?.Driver;
            dpi = reader.Expected.Dpi;
            await ShowAndVerify(reader, 0, null);
            first = Now - start;
            var cover = new Window
            {
                Title = "Synthetic occlusion", Width = 330, Height = 320,
                Left = fixture.Left + 155, Top = fixture.Top + 50,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Background = Brushes.Magenta, ShowInTaskbar = false, Topmost = true
            };
            try
            {
                // All ten digits must decode both uncovered and covered.
                for (int i = 1; i < 20; i++)
                {
                    if (i == 10) cover.Show();
                    await Task.Delay(80);
                    await ShowAndVerify(reader, i % 10, i < 10 ? null : cover);
                }
            }
            finally { cover.Close(); }
            wall = Now - start;
            process.Refresh();
            cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            replaced = reader.Capture?.Replaced ?? 0;

            // A simulated DPI change tests the guard, not the monitor setup.
            try
            {
                reader.Verify(reader.Expected with { Dpi = dpi + 24 });
                throw new InvalidOperationException("DPI guard failed");
            }
            catch (Reader.Invalidated) { guardChecks.Add("simulatedDpiChange"); }
            fixture.Left += 20;
            await Task.Delay(80);
            await RequireInvalidated(reader, "move");
            fixture.Left -= 20;
            await Task.Delay(80);
            await RequireInvalidated(reader, "moveBack");
        }
        using (var beforeResize = new Reader(fixture, graphics))
        {
            fixture.Width += 24;
            await Task.Delay(100);
            await RequireInvalidated(beforeResize, "resize");
        }
        int reboundDigit;
        using (var rebound = new Reader(fixture, graphics))
            reboundDigit = await ShowAndVerify(rebound, 5, null, measure: false);
        fixture.Width -= 24;
        await Task.Delay(150);
        return new
        {
            driver, dpi, firstVerifiedMs = Round(first), submittedToReadbackMs = Distribution(latency),
            frameAgeMs = invalidTimestamps == 0 ? Distribution(ages) : null,
            frameAgeStatus = !graphics ? "unavailable" : invalidTimestamps == 0 ? "valid" : "invalid",
            invalidTimestamps,
            signedReadbackOffsetMs = !graphics ? null : new
            {
                min = Round(timestampOffsets.Min()), max = Round(timestampOffsets.Max())
            },
            processCpuMs = Round(cpuMs), wallMs = Round(wall),
            machineCpuPercent = Round(100 * cpuMs / wall / Environment.ProcessorCount),
            samples = latency.Count, uncoveredDigits = uncovered.Count, coveredDigits = covered.Count,
            stale, replaced, guardChecks, reboundDigit
        };
    }

    [STAThread]
    static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            var fixture = new Fixture();
            try
            {
                fixture.Show();
                await Task.Delay(350);
                var printWindow = await Measure(fixture, false);
                var wgc = await Measure(fixture, true);
                Console.WriteLine(JsonSerializer.Serialize(new { printWindow, wgc }));
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Capture probe failed: {error.GetType().Name} 0x{error.HResult:X8} {error.Message}");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }
}
