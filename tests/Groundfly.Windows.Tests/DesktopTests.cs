using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;

static class DesktopTests
{
    public static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                using var child = Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
                    ArgumentList = { "-NoProfile", "-STA", "-File", Path.Combine(AppContext.BaseDirectory, "desktop-target.ps1") }
                })!;
                try
                {
                    var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    var target = new DesktopTarget((nint)long.Parse(line!));
                    if (target.Pid != child.Id) throw new InvalidOperationException("Test window identity");
                    await Exercise(child, target).WaitAsync(TimeSpan.FromSeconds(35));
                }
                finally { if (!child.HasExited) child.Kill(); }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task Exercise(Process child, DesktopTarget target)
    {
        var bar = new DesktopBar(target);
        bar.Show();
        bar.Activate();
        await Task.Delay(350);
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException($"{name} failed. Active={bar.IsActive}, visible={bar.IsVisible}, status={bar.Hint.Text}");
            Console.WriteLine($"PASS / desktop: {name}");
        }
        async Task VerifyTitle(string expected, string check)
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                child.Refresh();
                if (child.MainWindowTitle == expected) { Check(true, check); return; }
                await Task.Delay(50);
            }
            Check(false, check);
        }
        async Task Preview(string text)
        {
            // An external UIA provider can take focus on invoke. In that case
            // the session closes and the next shortcut opens a fresh bar.
            if (!bar.IsVisible)
            {
                bar = new DesktopBar(target);
                bar.Show();
                bar.Activate();
                await Task.Delay(250);
                Check(bar.IsActive, "fresh session after focus returned to target");
            }
            bar.Command.Text = text;
            await bar.PreviewAsync();
        }
        Check(bar.IsActive && target.Visible, "active command bar over a separate process");
        await Preview("point Preview");
        Check(bar.Highlighted && !bar.Ready, "point without invoking");
        await Preview("click Duplicate");
        Check(!bar.Highlighted && !bar.Ready, "ambiguous name rejected");
        await Preview("point Private");
        Check(!bar.Highlighted, "password excluded");
        var capture = await Task.Run(() => WindowFrame.Capture(target));
        Check(capture.Jpeg.Length is > 2000 and <= 194560 &&
            capture.Preview.PixelWidth >= 500, "selected window JPEG with rendered content");
        // Check both modal outcomes with a local fixture only. No network or microphone.
        foreach (var choice in new[] { false, true })
        {
            var dialogClosed = false;
            var dismiss = bar.Dispatcher.InvokeAsync(() =>
            {
                var review = bar.OwnedWindows.Cast<Window>().Single();
                review.DialogResult = choice;
                dialogClosed = true;
            }, DispatcherPriority.ApplicationIdle);
            var result = bar.Review(capture, "cn", "offline");
            await dismiss.Task;
            Check(dialogClosed && result == choice && bar.IsVisible && bar.IsActive,
                choice ? "preview accepted locally, no model connection" : "preview rejected locally, no model connection");
        }
        var model = new FakeWire("desktop");
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            await bar.VoicePreviewAsync(model, model.Audio(), capture, deadline);
        child.Refresh();
        Check(bar.Ready && bar.Highlighted && bar.Command.Text == "点击 Preview" &&
            model.Sent.Contains("input_image_buffer.append") && child.MainWindowTitle == "Groundfly UIA test",
            "mock voice preview uses selected window with no automatic click");
        bar.Command.Text = "point Gridlines";
        await bar.ConfirmAsync();
        child.Refresh();
        Check(!bar.Highlighted && !bar.Ready && child.MainWindowTitle != "Clicked", "changed command cancels preview");
        await Preview("click Preview");
        var frame = target.Frame;
        Native.SetWindowPos(target.Handle, 0, (int)frame.Left + 27, (int)frame.Top + 10, 0, 0, 0x15);
        await bar.ConfirmAsync();
        child.Refresh();
        Check(!bar.Ready && child.MainWindowTitle != "Clicked", "moved window rejected");
        await Preview("click Gridlines");
        Check(bar.Ready, "checkbox resolved");
        await bar.ConfirmAsync();
        await VerifyTitle("Gridlines enabled", "checkbox state verified in target process");
        await Preview("输入 Groundfly");
        Check(bar.Ready, "unique empty editor selected");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var bitmap = new RenderTargetBitmap((int)bar.ActualWidth, (int)bar.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render((Visual)bar.Content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts/smoke");
        using (var file = File.Create("artifacts/smoke/command-bar.png")) encoder.Save(file);
        await bar.ConfirmAsync();
        await VerifyTitle("Groundfly", "external editor received literal text");
        await Preview("type overwrite");
        Check(!bar.Ready, "nonempty editor protected");
        await Preview("click Preview");
        Check(bar.Ready, "fresh button preview");
        await bar.ConfirmAsync();
        await VerifyTitle("Clicked", "confirmed button invoked in external process");
        if (bar.IsVisible) bar.Close();
    }
}
