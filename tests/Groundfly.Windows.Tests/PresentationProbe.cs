using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

// Review only the WPF visuals owned by this process. No desktop pixels,
// key entry, grants, device access, control invocation or provider session.
internal static class PresentationProbe
{
    const int Scale = 2;
    const string Folder = "artifacts/voice-ui";

    internal static int Run()
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess ||
            Env("GITHUB_ACTIONS") != "true" || Env("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Env("RUNNER_OS") != "Windows" || Env("GITHUB_REPOSITORY") != "Wimen/groundfly" ||
            Env("GITHUB_EVENT_NAME") != "workflow_dispatch" || Env("GITHUB_WORKFLOW") != "Windows validation" ||
            Env("GITHUB_REF") != "refs/heads/test/check-transport" ||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(key =>
                (key.StartsWith("DASHSCOPE_",StringComparison.OrdinalIgnoreCase) ||
                 key.StartsWith("MOSS_",StringComparison.OrdinalIgnoreCase) ||
                 key.StartsWith("GROUNDFLY_",StringComparison.OrdinalIgnoreCase) ||
                 key.EndsWith("_API_KEY",StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(Env(key)))) return 2;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            int result = 1;
            try
            {
                Clean();
                Directory.CreateDirectory(Folder);
                await Review();
                Clean();
                Console.WriteLine("PASS / seven local WPF layouts rendered, no credentials or permission saved");
                result = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { app.Shutdown(result); }
        };
        return app.Run();
    }

    static void Clean()
    {
        if (CloudProfile.Override != null || ProfileStore.IsSaved || VoiceGrant.Exists || QuickStartWindow.Seen)
            throw new InvalidOperationException("Expected a fresh isolated application profile");
    }

    static async Task Review()
    {
        var dock = new FloatingDock((_,_) => false, () => { }, () => { });
        try
        {
            dock.SetConfigured(false);
            dock.Show();
            var guide = new QuickStartWindow(dock,shortcutAvailable:true);
            try
            {
                guide.Show();
                await Settle();
                if (!guide.QuickVoice.IsVisible || !dock.ConfigDock.IsVisible || dock.Voice.IsVisible)
                    throw new InvalidOperationException("Expected the first-run voice guide and setup entry");
                Save("first-run",dock,guide);
            }
            finally { guide.Close(); }
            dock.Hide();
            var setup = new ConnectionDialog(new ConnectionDefaults(null, _ => null)) { FirstRun = true };
            try
            {
                setup.Show();
                await Settle();
                if (!setup.Key.IsVisible || !setup.Base.IsVisible || setup.Key.Password.Length != 0 ||
                    setup.Base.Text.Length != 0 || setup.Remember.IsChecked != false)
                    throw new InvalidOperationException("Expected empty session-only credentials");
                Save("setup",setup);
            }
            finally { setup.Close(); }
        }
        finally { dock.Close(); }

        // A dock constructed in the configured state has no post-save
        // tutorial. No configuration or secret is created for this view.
        var ready = new FloatingDock((_,_) => false, () => { }, () => { });
        try
        {
            ready.SetConfigured(true);
            ready.Show();
            await Settle();
            ready.Expand(false);
            await Settle();
            if (ready.ConfigDock.IsVisible || ready.ExitDock.IsVisible || ready.Voice.IsVisible)
                throw new InvalidOperationException("Idle controls did not collapse");
            Save("wing-idle",ready);
            ready.Expand(true);
            await Settle();
            if (!ready.ConfigDock.IsVisible || !ready.ExitDock.IsVisible || !ready.Voice.IsVisible)
                throw new InvalidOperationException("Hover controls did not expand");
            Save("wing-hover",ready);
            ready.Expand(false);
            var permission = new VoicePermissionDialog(ready,1,moss:false);
            try
            {
                permission.Show();
                await Settle();
                if (!permission.Scope.IsVisible || !permission.Approve.IsEnabled || permission.DialogResult == true)
                    throw new InvalidOperationException("Permission view did not render");
                Save("permission",permission);
            }
            finally { permission.Close(); }
        }
        finally { ready.Close(); }

        // The two reference states are offline layout samples just like
        // DesktopTests.CheckLiveLayout. Never call BeginVoice or submit a plan.
        var bar = new DesktopBar(DesktopTarget.ForDesktop(0));
        try
        {
            bar.PrepareVoiceEntry();
            bar.Show();
            bar.Orb.Working(false);
            bar.Voice.IsChecked = true;
            bar.LiveState.Text = "正在听";
            bar.ShareStatus.Text = "共享中";
            await Settle();
            if (!bar.LivePanel.IsVisible || !bar.StopShortcut.IsVisible || bar.Command.IsVisible)
                throw new InvalidOperationException("Expected the voice-only listening layout");
            Save("listening",bar);
            bar.LiveState.Text = "预览中";
            bar.ActionLabel.Text = new DesktopCommand(DesktopAction.Fill,"项目复盘","会议主题").Label;
            bar.Hint.Text = "即将执行";
            bar.SkipShortcut.Visibility = Visibility.Visible;
            await Settle();
            if (!bar.ActionLabel.IsVisible || !bar.StopShortcut.IsVisible || !bar.SkipShortcut.IsVisible)
                throw new InvalidOperationException("Missing preview or interruption controls");
            Save("preview",bar);
        }
        finally { bar.Close(); }
    }

    static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(180);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static RenderTargetBitmap Surface(Size size) => new(
        (int)Math.Ceiling(size.Width*Scale), (int)Math.Ceiling(size.Height*Scale),
        96*Scale,96*Scale,PixelFormats.Pbgra32);

    // Keep native placement and root margins, including shadow padding.
    // PointToScreen supplies coordinates only. Both layers are rendered
    // directly from the original visual trees at twice their logical size.
    static void Save(string name, params Window[] windows)
    {
        var dpi = VisualTreeHelper.GetDpi(windows[0]);
        var bounds = Rect.Empty;
        var views = new List<(Rect Area, RenderTargetBitmap Image)>();
        foreach (var window in windows)
        {
            if (!window.IsVisible || window.Content is not FrameworkElement { IsVisible:true } content ||
                window.RenderSize.Width is < 20 or > 1200 || window.RenderSize.Height is < 20 or > 1200)
                throw new InvalidOperationException("Expected a rendered WPF surface");
            var origin = window.PointToScreen(new Point());
            var area = new Rect(new Point(origin.X / dpi.DpiScaleX,origin.Y / dpi.DpiScaleY),window.RenderSize);
            if (window is DesktopBar bar)
                area.Height=Math.Min(area.Height, Math.Ceiling(bar.Cards.ActualHeight)+28);
            var image = Surface(area.Size);
            image.Render(content);
            views.Add((area,image));
            bounds.Union(area);
        }

        var scene = new DrawingVisual();
        using (var canvas = scene.RenderOpen())
        {
            foreach (var (area,image) in views)
                canvas.DrawImage(image,new Rect(area.Location - (Vector)bounds.Location,area.Size));
        }
        var bitmap = Surface(bounds.Size);
        bitmap.Render(scene);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new FileStream(Path.Combine(Folder,name+".png"), FileMode.CreateNew, FileAccess.Write);
        encoder.Save(output);
        Console.WriteLine($"voice-ui {name}: {bitmap.PixelWidth} x {bitmap.PixelHeight} RGBA");
    }
}
