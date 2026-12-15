using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;
using Groundfly.Core;

static class DesktopTests
{
    public static int Run(bool live)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var start = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
                    ArgumentList = { "-NoProfile", "-STA", "-File", Path.Combine(AppContext.BaseDirectory, "desktop-target.ps1") }
                };
                start.Environment.Remove("DASHSCOPE_API_KEY");
                start.Environment.Remove("DASHSCOPE_BASE_URL");
                using var child = Process.Start(start)!;
                try
                {
                    var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    var target = new DesktopTarget((nint)long.Parse(line!));
                    if (target.Pid != child.Id) throw new InvalidOperationException("Test window identity");
                    if (live) await TestPlan(child, target, true);
                    else await Exercise(child, target).WaitAsync(TimeSpan.FromSeconds(35));
                }
                finally { if (!child.HasExited) child.Kill(); }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                if (live) Console.Error.WriteLine($"FAIL at desktop test ({ex.GetType().Name})");
                else Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task TestPlan(Process child, DesktopTarget target, bool live)
    {
        // Only the test-owned WinForms client area can be submitted.
        if (target.Pid != child.Id || child.HasExited) throw new InvalidOperationException();
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        using var client = live ? new DashScopeWire() : null;
        var clock = Stopwatch.StartNew();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        void Mark(string stage) => Console.WriteLine($"{clock.ElapsedMilliseconds} ms  {stage}");
        if (client != null) await Program.ConnectForTest(client, deadline.Token);
        var wire = new SessionWire(client == null ? new PlanWire() : client, Mark);
        var plan = await new QwenTurn(wire).PlanTextAsync(
            "在 New note 空白输入框里输入 Groundfly，然后勾选 Gridlines。只做这两件事。", frame.Jpeg, deadline.Token);
        client?.Dispose();
        Mark($"connection ended, steps {plan?.Steps.Count ?? 0}");
        if (plan == null || plan.Steps.Count != 2 || plan.Steps[0].Action != DesktopAction.Fill ||
            plan.Steps[0].Value != "Groundfly" || plan.Steps[1].Action != DesktopAction.Click ||
            plan.Steps[1].Value != "Gridlines") throw new InvalidDataException("Wrong plan");
        if (!live) return;
        foreach (var step in plan.Steps)
        {
            var bar = new DesktopBar(target);
            bar.Show();
            bar.Activate();
            await Task.Delay(240);
            bar.Command.Text = (step.Action == DesktopAction.Fill ? "输入 " : "点击 ") + step.Value;
            await bar.PreviewAsync();
            if (!bar.Ready) throw new InvalidOperationException("No preview");
            await bar.ConfirmAsync();
            await Task.Delay(250);
            child.Refresh();
            if (child.MainWindowTitle != (step.Action == DesktopAction.Fill ? "Groundfly" : "Gridlines enabled"))
                throw new InvalidOperationException("Unexpected external app state");
            if (bar.IsVisible) bar.Close();
        }
        Mark("PASS / model plan and two verified external edits");
    }

    static async Task Exercise(Process child, DesktopTarget target)
    {
        await TestPlan(child, target, false);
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
