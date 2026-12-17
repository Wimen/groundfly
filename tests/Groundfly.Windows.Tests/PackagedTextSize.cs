using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class FloatingTests
{
    // No test switches, provider account or in-process bar. Only the shipped
    // application gets the two requests and the two physical approval clicks.
    internal static async Task<int> PackagedTextSize()
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name);
        var path = Path.GetFullPath("artifacts/app/Groundfly.exe");
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || Env("GITHUB_ACTIONS") != "true" ||
            Env("GITHUB_REPOSITORY") != "Wimen/groundfly" || !string.IsNullOrEmpty(Env("GROUNDFLY_PROVIDER")) ||
            Env("GROUNDFLY_PACKAGED_TEST") != path || !File.Exists(path) || MeetingFilm.Requested) return 2;
        var initial = SystemTextSize.SavedPercent();
        if ((initial ?? 100) != 100)
            throw new InvalidOperationException("Expected the default Windows text size");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(115));
        var ct = limit.Token;
        SystemTextSize.State? original = null;
        string stage = "startup";
        using var home = Start(path, [], out var dock);

        // Starting Settings cold and reflowing the desktop both take longer
        // than a normal dock transition. Never repeat a pending click.
        async Task<AutomationElement> WaitFor(string id, string? title = null)
        {
            var clock = Stopwatch.StartNew();
            while (!home.HasExited && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (Find(home.Id, id) is { } item && item.Current.IsEnabled &&
                        (title == null || item.Current.Name == title)) return item;
                }
                catch (ElementNotAvailableException) { }
                await Task.Delay(90, ct);
            }
            throw new InvalidOperationException($"No matching packaged control {id}");
        }

        async Task<SystemTextSize.State> Read() =>
            await Task.Run(() => SystemTextSize.Observe(ct), ct).WaitAsync(ct);

        async Task Change(string words, int from, int to)
        {
            stage = $"enter {from} to {to}";
            await OpenBar(home.Id, GetForegroundWindow());
            await Enter(home.Id, words);
            stage = $"verify preview {from} to {to}";
            await WaitFor("TaskApply", "应用文字大小");
            await Task.Delay(600, ct);
            var before = await Read();
            if (before.Percent != from || before.RegistryPercent != (from == 100 ? initial : from) ||
                SystemTextSize.SavedPercent() != before.RegistryPercent ||
                Find(home.Id, "TaskTitle")?.Current.Name != "Windows 文字大小" ||
                Find(home.Id, "TaskDetail")?.Current.Name.Replace(" ", "") != $"{from}%→{to}%" ||
                Find(home.Id, "ShareOnce") != null || Find(home.Id, "Confirm") != null)
                throw new InvalidOperationException("Unverified text-size preview");
            original ??= before;
            Console.WriteLine($"TEXT PACKAGE / preview {from}% to {to}%, slider and persisted value unchanged");
            var apply = await WaitFor("TaskApply", "应用文字大小");
            var bounds = apply.Current.BoundingRectangle;
            if (bounds.IsEmpty || apply.Current.ControlType != ControlType.Button)
                throw new InvalidOperationException("Missing visible approval button");
            int x = (int)(bounds.Left + bounds.Width/2), y = (int)(bounds.Top + bounds.Height/2);
            await WaitHit(home.Id, x, y, true);
            if (to == 110) SaveTextSizePreview(home.Id, x, y, bounds);
            stage = $"physical approval {to}";
            ct.ThrowIfCancellationRequested();
            if (GetForegroundWindow() != before.Target.Handle || !apply.Current.IsEnabled ||
                apply.Current.BoundingRectangle != bounds || SystemTextSize.SavedPercent() != before.RegistryPercent)
                throw new InvalidOperationException("Preview moved or setting changed before approval");
            await ClickAt(home.Id, x, y);
            stage = $"verify receipt {to}";
            await WaitFor("TaskTitle", $"系统文字已调到 {to}%");
            var after = await Read();
            // Some builds represent 100% by removing the optional registry value.
            // A missing value can never satisfy the requested 110% change.
            if (after.Percent != to || (after.RegistryPercent ?? 100) != to ||
                SystemTextSize.SavedPercent() != after.RegistryPercent ||
                Find(home.Id, "TaskApply") != null)
                throw new InvalidOperationException("Windows readback disagreed with packaged result");
            var stored = after.RegistryPercent is int value ? $"{value}%" : "absent (default 100%)";
            Console.WriteLine($"TEXT PACKAGE / physical Apply, slider={after.Percent}%, persisted={stored}");
            SettingsEscape(after.Target);
            await WaitFor("OpenBar");
            await Task.Delay(250, ct);
        }

        try
        {
            if (!dock) throw new InvalidOperationException("Expected the portable wing");
            await WaitFor("ConfigDock");
            CheckHotkeys(true);
            if (Find(home.Id, "QuickStartTitle") != null) await Click(home.Id, "CloseQuickStart");
            await Task.Delay(300, ct);
            await Change("把系统字体放大", 100, 110);
            await Change("把系统字体恢复到100%", 110, 100);
            stage = "exit";
            await Hover(home.Id, configured: false);
            await Click(home.Id, "ExitDock");
            await home.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(8), ct);
            if (home.ExitCode != 0) throw new InvalidOperationException("Unexpected portable app exit");
            CheckHotkeys(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL / packaged text size at {stage} ({ex.GetType().Name})");
            return 1;
        }
        finally
        {
            try
            {
                if (!home.HasExited)
                {
                    home.Kill();
                    await home.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                // A fresh deadline and the actual Settings controls are the
                // safety net even if the package or its second request fails.
                if (original != null)
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await SystemTextSizeTests.RestoreAsync(original, recovery.Token);
                }
            }
        }
        Console.WriteLine("PASS / packaged wing, Enter, physical Apply, verified 100 to 110 to 100 and clean exit");
        return 0;
    }

    // Print only the command bar's own HWND. Some compositors return a blank
    // layered surface. In that case omit the image, never sample the desktop.
    static void SaveTextSizePreview(int owner, int x, int y, Rect button)
    {
        try
        {
            var bar = new DesktopTarget(WindowFromPoint(new() { X = x, Y = y }));
            if (bar.Pid != owner) return;
            var scope = ControlScope.Read(bar);
            if (!scope.Client.Contains(button) || scope.Client.Width > 1400 || scope.Client.Height > 700) return;
            var shot = WindowFrame.ReadPixels<BitmapSource?>(bar, (pixels, width, height) =>
            {
                int rows = Math.Min(height, (int)Math.Ceiling(button.Bottom - scope.Client.Top + button.Height * .6));
                int blue = 0, light = 0;
                for (int i = 0; i < rows * width * 4; i += 4)
                {
                    if (pixels[i] > 180 && pixels[i] - pixels[i+2] > 90) blue++;
                    if (pixels[i] > 210 && pixels[i+1] > 210 && pixels[i+2] > 210) light++;
                }
                if (blue < 200 || light < 1000) return null;
                return BitmapSource.Create(width, rows, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            });
            if (shot == null || ControlScope.Read(bar) != scope ||
                Find(owner, "TaskApply")?.Current.BoundingRectangle != button) return;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(shot));
            Directory.CreateDirectory("artifacts/smoke");
            using var output = File.Create("artifacts/smoke/packaged-text-size.png");
            encoder.Save(output);
            Console.WriteLine("TEXT PACKAGE / captured the owned preview window only");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or
            COMException or System.ComponentModel.Win32Exception or ElementNotAvailableException or NotSupportedException)
        {
            Console.WriteLine("TEXT PACKAGE / preview image unavailable");
        }
    }
}
