using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;

// Optional, test-only recording. Read the synthetic child via PrintWindow,
// never a screen DC. Add only this test's WPF bar and current marker, using
// their measured screen positions. Raw service events are never persisted.
sealed class MeetingFilm : IAsyncDisposable
{
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd,ref WindowNavigation.Point position);
    readonly CancellationTokenSource done = new();
    readonly List<long> speech = [];
    readonly DesktopTarget target;
    readonly DesktopBar bar;
    readonly Stopwatch clock;
    readonly string folder;
    readonly Task frames;
    readonly Rect expected;
    int count;
    long first,last;
    bool verified;

    internal static bool Requested => Environment.GetEnvironmentVariable("GROUNDFLY_RECORD_PRACTICE") == "true";
    internal static Point Anchor(DesktopTarget target) => new(target.Frame.Left+target.Frame.Width*.5,target.Frame.Top+31);

    internal MeetingFilm(DesktopTarget target, DesktopBar bar, Process child, Stopwatch clock, bool moss)
    {
        if (!Requested || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Groundfly model comparison" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") != "Wimen/groundfly" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/main" ||
            target.Pid != child.Id || !target.Visible || target.Handle != child.MainWindowHandle ||
            !string.Equals(child.MainModule?.FileName,Path.Combine(AppContext.BaseDirectory,"Groundfly.exe"),
                StringComparison.OrdinalIgnoreCase) || !child.MainWindowTitle.StartsWith("会议便笺"))
            throw new PracticeFailure("recording restricted to the hosted practice app");
        this.target=target;
        this.bar=bar;
        this.clock=clock;
        expected=target.Frame;
        folder=Path.Combine("artifacts","recording-in-progress",moss ? "moss" : "qwen");
        Directory.CreateDirectory(folder);
        frames=Collect(done.Token);
    }

    internal void Speech() => speech.Add(clock.ElapsedMilliseconds);

    async Task Collect(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && clock.ElapsedMilliseconds < 30000)
        {
            var start=clock.ElapsedMilliseconds;
            if (!target.Visible || expected != target.Frame || !bar.IsVisible) return;
            var sample=await Task.Run(()=>WindowFrame.Capture(target));
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (ct.IsCancellationRequested || sample.Bounds != expected || !bar.IsVisible || !target.Visible) return;
            WindowNavigation.Point corner = new();
            if (!ClientToScreen(target.Handle,ref corner)) return;
            var jpeg=sample.Preview;
            var scene=new DrawingVisual();
            using (var context=scene.RenderOpen())
            {
                context.DrawImage(jpeg,new Rect(0,0,jpeg.PixelWidth,jpeg.PixelHeight));
                foreach (Window overlay in Application.Current.Windows)
                    if (overlay.Tag is DesktopMarker or GuideLayer) Include(overlay);
                Include(bar);

                void Include(Window overlay)
                {
                    if (!overlay.IsVisible || overlay.Content is not FrameworkElement root ||
                        root.ActualWidth < 1 || root.ActualHeight < 1 || PresentationSource.FromVisual(root)==null) return;
                    var top=root.PointToScreen(new Point());
                    var bottom=root.PointToScreen(new Point(root.ActualWidth,root.ActualHeight));
                    var captured=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
                    captured.Render(root);
                    context.DrawImage(captured,new Rect(top.X-corner.X,top.Y-corner.Y,bottom.X-top.X,bottom.Y-top.Y));
                }
            }
            var bitmap=new RenderTargetBitmap(jpeg.PixelWidth,jpeg.PixelHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(scene);
            bitmap.Freeze();
            long timestamp=clock.ElapsedMilliseconds;
            await Task.Run(()=>
            {
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(Path.Combine(folder,$"{timestamp:D6}.png"));
                encoder.Save(file);
            });
            if (count++==0) first=timestamp;
            last=timestamp;
            var remaining=start+92-clock.ElapsedMilliseconds;
            if (remaining>0) await Task.Delay((int)remaining,ct);
        }
    }

    internal async Task Complete()
    {
        await Task.Delay(1100);
        done.Cancel();
        try { await frames; } catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        if (count < 10 || speech.Count is < 1 or > 2 || first >= speech[0] || last <= speech[^1])
            throw new PracticeFailure("incomplete synthetic recording");
        var timing=new { firstFrameMs=first,lastFrameMs=last,frameCount=count,audioOffsetsMs=speech.Select(t=>t-first).ToArray() };
        File.WriteAllText(Path.Combine(folder,"timing.json"),JsonSerializer.Serialize(timing));
        Directory.CreateDirectory("artifacts/verified-meeting");
        Directory.Move(folder,Path.Combine("artifacts","verified-meeting",Path.GetFileName(folder)));
        verified=true;
        Console.WriteLine($"PASS / recorded {count} client and WPF overlay frames, {last-first} ms");
    }

    public async ValueTask DisposeAsync()
    {
        done.Cancel();
        try { await frames; } catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        finally
        {
            done.Dispose();
            if (!verified) Console.Error.WriteLine("Incomplete recording excluded from demo");
        }
    }
}
