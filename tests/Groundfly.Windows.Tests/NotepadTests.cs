using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Windows;

static class NotepadTests
{
    // Only the fresh Windows runner's own blank, unsaved Notepad instance.
    // No screenshots, cloud access, pre-existing windows or personal files.
    internal static int Run()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var path = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                if (!File.Exists(path)) throw new FileNotFoundException("Notepad unavailable");
                using var editor = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false })!;
                try
                {
                    for (int i = 0; i < 100 && !editor.HasExited && editor.MainWindowHandle == 0; i++)
                    {
                        await Task.Delay(100);
                        editor.Refresh();
                    }
                    var target = new DesktopTarget(editor.MainWindowHandle);
                    if (editor.HasExited || target.Pid != editor.Id) throw new InvalidOperationException("Unexpected editor");
                    var bar = new DesktopBar(target);
                    bar.Show();
                    bar.Activate();
                    await Task.Delay(350);
                    bar.Command.Text = "输入 Groundfly 测试";
                    await bar.PreviewAsync();
                    if (!bar.Ready || !bar.Highlighted)
                    {
                        await Task.Run(() =>
                        {
                            var root = AutomationElement.FromHandle(target.Handle);
                            foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
                            {
                                var c = item.Current;
                                Console.WriteLine($"Notepad control {c.ControlType.ProgrammaticName} class {c.ClassName} hwnd {c.NativeWindowHandle != 0}, " +
                                    $"offscreen {c.IsOffscreen}, enabled {c.IsEnabled}, same process {c.ProcessId == target.Pid}, inside {target.Frame.Contains(c.BoundingRectangle)}, " +
                                    $"value pattern {item.TryGetCurrentPattern(ValuePattern.Pattern, out _)}");
                            }
                        });
                        throw new InvalidOperationException($"No Notepad preview, {bar.Hint.Text}");
                    }
                    await bar.ConfirmAsync();
                    await Task.Delay(200);
                    var result = await Task.Run(() =>
                    {
                        var root = AutomationElement.FromHandle(target.Handle);
                        var edit = root.FindFirst(TreeScope.Descendants, new OrCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)));
                        if (edit == null || edit.Current.IsPassword || edit.Current.ProcessId != editor.Id) return false;
                        if (edit.TryGetCurrentPattern(TextPattern.Pattern, out var doc))
                            return ((TextPattern)doc).DocumentRange.GetText(40).TrimEnd() == "Groundfly 测试";
                        return ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "Groundfly 测试";
                    });
                    if (!result) throw new InvalidDataException("Notepad text mismatch");
                    if (bar.IsVisible) bar.Close();
                    Console.WriteLine("PASS / real Notepad: confirmed Unicode input in the runner's isolated unsaved document");
                }
                finally { if (!editor.HasExited) editor.Kill(); }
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
}
