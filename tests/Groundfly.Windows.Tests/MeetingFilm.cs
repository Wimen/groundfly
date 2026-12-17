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
using Groundfly.Core;
using Microsoft.Win32.SafeHandles;

// Optional, test-only recording. Read the approved windows via PrintWindow,
// never a screen DC. Add only this test's WPF bar and current marker, using
// their measured screen positions. Raw service events are never persisted.
sealed partial class MeetingFilm : IAsyncDisposable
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
    readonly bool draft;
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

    static string PracticeFolder(DesktopTarget target, Process child, bool moss, bool notepad)
    {
        if (!Requested || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Groundfly model comparison" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Wimen/groundfly" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/main" ||
            target.Pid != child.Id || !target.Visible || target.Handle != child.MainWindowHandle ||
            (notepad ? moss || !Program.CanRecordNotepad(child,target) :
                !string.Equals(child.MainModule?.FileName, Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"),
                    StringComparison.OrdinalIgnoreCase) || !child.MainWindowTitle.StartsWith("会议便笺")))
            throw new PracticeFailure("recording restricted to the approved hosted fixture");
        return notepad ? "notepad" : moss ? "moss" : "qwen";
    }

    // Optional hosted Qwen proof. Read the verified browser through
    // PrintWindow, plus this process's measured WPF bar and marker only.
    // The desktop and the provider's wire never enter the recording.
    readonly BoardPage? game;

    internal static MeetingFilm? StartMatch(DesktopTarget browser, BoardPage board, DesktopBar bar, Stopwatch clock)
    {
        if (Environment.GetEnvironmentVariable("GROUNDFLY_RECORD_MATCH") != "true") return null;
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Groundfly model comparison" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Wimen/groundfly" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/main" ||
            !browser.Desktop || !BrowserWindow.IsBrowser(browser,true) || !bar.IsVisible || !bar.CollaborationOpen ||
            Native.GetForegroundWindow()!=browser.Handle ||
            bar.CurrentTarget!=browser || board.Scope!=ControlScope.Read(browser) ||
            board.Grid.Cells.Any(c=>c!='.') || string.IsNullOrEmpty(board.DocumentId))
            throw new PracticeFailure("match recording requires the hosted empty board");
        using var edge=Process.GetProcessById(browser.Pid);
        if (!string.Equals(edge.ProcessName,"msedge",StringComparison.OrdinalIgnoreCase))
            throw new PracticeFailure("match recording requires Edge");
        return new MeetingFilm(browser,bar,clock,"match",null,board:board);
    }


    internal MeetingFilm(DesktopTarget target, DesktopBar bar, Process child, Stopwatch clock, bool moss, bool notepad = false, bool draft = false)
        : this(target, bar, clock, PracticeFolder(target, child, moss, notepad || draft), null, draft) { }

    MeetingFilm(DesktopTarget target, DesktopBar bar, Stopwatch clock, string name, Handoff? handoff, bool draft = false, BoardPage? board=null)
    {
        this.target = target;
        this.bar = bar;
        this.clock = clock;
        this.handoff = handoff;
        this.draft = draft;
        game = board;
        expected = target.Frame;
        client = ClientArea(target);
        folder = Path.Combine("artifacts", "recording-in-progress", name);
        if ((handoff != null || game != null) && Directory.Exists(folder))
            throw new PracticeFailure("browser recording requires an empty destination");
        // The timing loop blocks on a private timer and the dispatcher.
        // Keep it out of the pool serving speech, networking and encoding.
        frames = Task.Factory.StartNew(() => Collect(done.Token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    internal void Speech() => speech.Add(clock.ElapsedMilliseconds);

    // Keep the native text and edges. The worker bypasses the resize and
    // JPEG compression used to send images to the provider.
    static BitmapSource ReadPixels(DesktopTarget target, Rect expected, Int32Rect client, bool wholeWindow = false)
    {
        if (target.Frame != expected || ClientArea(target) != client)
            throw new PracticeFailure("practice target changed");
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new PracticeFailure("recording memory DC unavailable");
        nint bitmap = 0, prior = 0;
        try
        {
            var width = wholeWindow ? (int)expected.Width : client.Width;
            var height = wholeWindow ? (int)expected.Height : client.Height;
            bitmap = CreateBitmap(width, height, 1, 32, 0);
            if (bitmap == 0 || (prior = SelectObject(dc, bitmap)) == 0 ||
                !target.Visible || !PrintWindow(target.Handle, dc, wholeWindow ? RenderFullContent : ClientOnly | RenderFullContent) ||
                target.Frame != expected || ClientArea(target) != client)
                throw new PracticeFailure("practice client capture failed");
            var raw = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            BitmapSource opaque = raw.Format == PixelFormats.Bgr32 ? raw :
                new FormatConvertedBitmap(raw, PixelFormats.Bgr32, null, 0);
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
    (long Time, BitmapSource? Image) Composite(ClientFrame frame)
    {
        if (!bar.IsVisible || target.Frame != expected || ClientArea(target) != client)
            throw new PracticeFailure("recording subject changed");
        var timestamp = clock.ElapsedMilliseconds;
        // An in-flight read may straddle the foreground switch. Wait for the
        // correct native layer rather than compositing a stale foreground.
        if (handoff != null && !handoff.Current(frame.Note != null)) return (timestamp, null);
        // The dedicated blank Notepad process may contribute its native
        // frame to a verified movie. Model input remains client-only.
        var origin = draft ? expected.TopLeft : new Point(client.X,client.Y);
        int width = frame.Pixels.PixelWidth, height = frame.Pixels.PixelHeight;
        var scene = new DrawingVisual();
        using (var context = scene.RenderOpen())
        {
            context.DrawImage(frame.Pixels, new Rect(0, 0, width, height));
            if (handoff != null && frame.Note != null)
                handoff.DrawNote(context, frame.Note);
            foreach (Window overlay in Application.Current.Windows)
                if (overlay.Tag is DesktopMarker or GuideLayer or TaskCue) Include(overlay);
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
                context.DrawRectangle(brush, null, new Rect(top.X - origin.X, top.Y - origin.Y, bottom.X - top.X, bottom.Y - top.Y));
                return true;
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(scene);
        bitmap.Freeze();
        return (timestamp, bitmap);
    }

    // The default Windows timer can overshoot a short Task.Delay by nearly
    // half a frame. A private one-shot timer leaves system resolution alone.
    sealed class FrameTimer : WaitHandle
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
        [DllImport("kernel32.dll")]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint callback, nint arg, bool resume);

        public FrameTimer()
        {
            const uint HighResolution = 2, ModifyAndSynchronize = 0x00100002;
            SafeWaitHandle = CreateWaitableTimerExW(0, 0, HighResolution, ModifyAndSynchronize);
        }

        public void Delay(long ticks)
        {
            if (ticks <= 0) return;
            long due = -ticks; // Relative time in 100 ns units.
            if (!SafeWaitHandle.IsInvalid && SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false))
                WaitOne();
            else
                Thread.Sleep(TimeSpan.FromTicks(ticks));
        }
    }

    readonly record struct ClientFrame(BitmapSource Pixels, BitmapSource? Note, long Ready, long ReadMs);

    ClientFrame Capture()
    {
        var before = clock.ElapsedMilliseconds;
        if (game != null && game.Scope!=ControlScope.Read(target))
            throw new PracticeFailure("match recording changed browser scope");
        var (pixels, note) = handoff == null ? (ReadPixels(target, expected, client, wholeWindow:draft), null) : handoff.Capture(client);
        var ready = clock.ElapsedMilliseconds;
        return new(pixels, note, ready, ready - before);
    }

    async Task Collect(CancellationToken ct)
    {
        await using var writer = new RecordingFrames(folder);
        using var timer = new FrameTimer();
        var current = Capture();
        var reads = new List<long> { current.ReadMs };
        var draws = new List<long>();
        var waits = new List<long>();
        var ages = new List<long>();
        Task<ClientFrame>? pending = null;
        long next = clock.Elapsed.Ticks * FramesPerSecond;
        var deadline = game!=null ? clock.ElapsedMilliseconds + (Collaboration.Seconds+5)*1000L :
            handoff == null && !draft ? 30_000 : clock.ElapsedMilliseconds + 60_000;
        try
        {
            while (!ct.IsCancellationRequested && clock.ElapsedMilliseconds < deadline)
            {
                timer.Delay(next / FramesPerSecond - clock.Elapsed.Ticks);
                ct.ThrowIfCancellationRequested();

                // PrintWindow can wait for the child's render thread. Let it
                // overlap the live WPF sample, keeping just one read in flight.
                // A slow read can hold only the child layer for two intervals.
                if (pending != null && (pending.IsCompleted ||
                    (clock.ElapsedMilliseconds - current.Ready) * FramesPerSecond >= 2000))
                {
                    current = pending.GetAwaiter().GetResult();
                    reads.Add(current.ReadMs);
                    pending = null;
                }
                ct.ThrowIfCancellationRequested();
                pending ??= Task.Run(Capture);
                var queued = clock.ElapsedMilliseconds;
                // The normal executor yields at ApplicationIdle before input.
                // A continuously queued recorder must not outrank that work.
                var sample = bar.Dispatcher.InvokeAsync(() => Composite(current), DispatcherPriority.SystemIdle, ct)
                    .Task.GetAwaiter().GetResult();
                waits.Add(sample.Time - queued);
                draws.Add(clock.ElapsedMilliseconds - sample.Time);
                ages.Add(sample.Time - current.Ready);
                if (sample.Image != null && writer.TryAdd(sample.Time, sample.Image))
                {
                    if (count++ == 0) first = sample.Time;
                    last = sample.Time;
                    if (handoff != null && current.Note != null) handoff.Recorded(current.Ready);
                }
                // Never fabricate frames to make up for a missed deadline.
                // Leave time for audio, focus checks and real application input
                // on software-rendered hosts even when a draw costs a full frame.
                const long breathingRoom = 8 * TimeSpan.TicksPerMillisecond;
                next = Math.Max(next + TimeSpan.TicksPerSecond,
                    (clock.Elapsed.Ticks + breathingRoom) * FramesPerSecond);
            }
        }
        finally
        {
            if (pending != null) await pending;
            if (draws.Count > 0)
            {
                static string Stats(List<long> ms)
                {
                    ms.Sort();
                    return $"{ms[ms.Count / 2]}/{ms[(int)Math.Ceiling(ms.Count * .95) - 1]}";
                }
                Console.WriteLine($"Meeting recording: {reads.Count} client reads, {draws.Count} live composites. " +
                    $"P50/P95 ms: PrintWindow and copy {Stats(reads)}, dispatcher wait {Stats(waits)}, " +
                    $"WPF draw {Stats(draws)}, child age at composition {Stats(ages)}");
            }
        }
    }

    internal async Task Complete()
    {
        var checkedAt = clock.ElapsedMilliseconds;
        await Task.Delay(1100);
        done.Cancel();
        try { await frames; } catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        if (game != null && (speech.Count!=0 || last<=checkedAt || !bar.CollaborationOpen || bar.CurrentTarget!=target ||
            await Task.Run(()=>game.Result(target,CancellationToken.None,false)).WaitAsync(TimeSpan.FromSeconds(4))==null))
            throw new PracticeFailure("recording ended without the same browser's result dialog");
        if (count < 10 || game==null && ((handoff != null ? !handoff.Verified(speech, checkedAt) :
                draft ? speech.Count != 4 : speech.Count is < 1 or > 2) ||
            first >= speech[0] || last <= speech[^1]))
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
