using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal static class WindowCatalogTests
{
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint hwnd, bool enable);

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static async Task Run()
    {
        var expected = new WindowChoice((nint)12,123,456,"msedge","Starting",false);
        var loaded = expected with { Title = "Ready" };
        Require(WindowCatalog.SameActivation(expected,expected,false) &&
            WindowCatalog.SameActivation(expected,loaded,true) &&
            !WindowCatalog.SameActivation(expected,loaded,false), "Activation title policy changed");
        foreach (var other in new[] { loaded with { Handle = (nint)13 }, loaded with { Pid = 124 },
            loaded with { ProcessStart = 457 }, loaded with { App = "chrome" }, loaded with { Minimized = true } })
            Require(!WindowCatalog.SameActivation(expected,other,true), "Browser activation lost window identity");

        foreach (var (name, process, windowClass) in new[]
        {
            ("记事本", "Notepad", "Notepad"), ("浏览器", "chrome", "Chrome_WidgetWin_1"),
            ("浏览器", "firefox", "MozillaWindowClass"), ("Microsoft Edge", "msedge", "Chrome_WidgetWin_1"),
            ("默认浏览器", "msedge", "Chrome_WidgetWin_1"), ("default", "chrome", "Chrome_WidgetWin_1"),
            ("火狐浏览器", "firefox", "MozillaWindowClass"), ("Edge 浏览器", "msedge", "Chrome_WidgetWin_1"),
            ("Microsoft Notepad", "Notepad", "Notepad"), ("Windows 记事本", "Notepad", "Notepad"),
            ("微软记事本", "Notepad", "Notepad"), ("Notepad.exe", "Notepad", "Notepad"),
            ("微软Excel", "EXCEL", "XLMAIN"), ("微软Word", "WINWORD", "OpusApp"),
            ("Excel", "EXCEL", "XLMAIN"), ("Word", "WINWORD", "OpusApp"),
            ("PPT", "Powerpnt", "PPTFrameClass"), ("Microsoft Paint", "mspaint", "MSPaintApp"),
            ("windows explorer", "explorer", "ExploreWClass"), ("计算器", "calc", "CalcFrame"),
            ("文件资源管理器", "explorer", "CabinetWClass")
        })
        {
            Require(WindowCatalog.Matches(name, process, windowClass, "Test"), "Missing application alias");
            Require(!WindowCatalog.Matches(name, "unrelated", windowClass, name), "Caption impersonated an app");
            Require(!WindowCatalog.Matches(name, process, "splash", name), "Unexpected window class accepted");
        }
        Require(WindowCatalog.Matches("Widget.exe", "widget", "test", "New") &&
                WindowCatalog.Matches("Exact title", "widget", "test", "Exact title") &&
                !WindowCatalog.Matches("Exact", "widget", "test", "Exact title") &&
                !WindowCatalog.Matches("wid", "widget", "test", "New"), "Window matching must be exact");
        try
        {
            WindowCatalog.Find("Example", new CancellationToken(true));
            throw new InvalidOperationException("Canceled lookup continued");
        }
        catch (OperationCanceledException) { }

        if (!DayRecorder.Allowed || !DesktopScreen.CanInteract())
        {
            Console.WriteLine("SKIP / real window switching requires the isolated Windows validation desktop");
            return;
        }
        var fixtures = new List<Process>();
        var bar = new Window
        {
            Title = "Groundfly switch test", Width = 250, Height = 80, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        async Task<nint> Start()
        {
            var info = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-STA", "-File", Path.Combine(AppContext.BaseDirectory, "desktop-target.ps1") }
            };
            foreach (var key in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
                info.Environment.Remove(key);
            var child = Process.Start(info)!;
            fixtures.Add(child);
            var hwnd = (nint)long.Parse(await child.StandardOutput.ReadLineAsync(ct) ?? throw new InvalidDataException());
            Require(GetWindowThreadProcessId(hwnd, out int pid) != 0 && pid == child.Id, "Unexpected fixture identity");
            return hwnd;
        }

        Task<WindowChoice[]> Find(string name = "Groundfly UIA test") => Task.Run(() => WindowCatalog.Find(name, ct), ct);
        try
        {
            var handles = await Task.WhenAll(Start(), Start());
            bar.Show();
            var owner = await FixtureFocus.AcquireAsync(bar,ct);
            var choices = (await Find()).Where(c => handles.Contains(c.Handle)).ToArray();
            Require(choices.Length == 2 && choices[0].Pid != choices[1].Pid, "Duplicate titles were merged");
            var first = choices.Single(c => c.Handle == handles[0]);
            var second = choices.Single(c => c.Handle == handles[1]);
            Require(!first.ToString().Contains(first.Title), "Caption leaked into diagnostics");
            Require(!(await Find("Groundfly UIA")).Any(c => handles.Contains(c.Handle)) &&
                (await Find(first.App + ".exe")).Count(c => handles.Contains(c.Handle)) == 2, "Inexact switch lookup");

            var picker = new DesktopBar(DesktopTarget.ForDesktop(second.Handle));
            picker.Show();
            try
            {
                var pickerHandle = await FixtureFocus.AcquireAsync(picker,ct);
                // Consent leaves the bar in front. Introduce a second eligible
                // window at preview time without activating it or moving the mouse.
                int claims = 0;
                picker.DispatchStarted += _ => Interlocked.Increment(ref claims);
                EnableWindow(first.Handle, false);
                bool raced = false;
                var result = await picker.ExecutePlanAsync(new([new(DesktopAction.Switch, second.Title)]), true, ct,
                    preview: match =>
                    {
                        raced = !picker.Ready && match.Destination == second &&
                            GetForegroundWindow() == pickerHandle && EnableWindow(first.Handle, true);
                    });
                Require(raced && result == Outcome.Rejected && claims == 0 && !picker.Ready &&
                    GetForegroundWindow() == pickerHandle && (await Find()).Length == 2,
                    "An automatic switch must remain unique through dispatch when the bar owns focus");

                await picker.LocalSpeechAsync((_,_)=>Task.FromResult<string?>("切到 Groundfly UIA test"));
                Require(!picker.Ready && picker.Chooser.IsVisible && picker.Choices.Items.Count == 2 &&
                    picker.Choices.SelectedIndex < 0, "Ambiguous title must open an unselected picker");
                picker.Choices.SelectedIndex = 1;
                Require(picker.Ready && !picker.Chooser.IsVisible &&
                    picker.CurrentMatch?.Destination is { } choice && handles.Contains(choice.Handle) &&
                    GetForegroundWindow() == new WindowInteropHelper(picker).Handle,
                    "Choosing an app must only expose its approval");
                picker.Command.Text = "取消";
                await picker.ConfirmAsync();
                Require(!picker.Ready && !handles.Contains(GetForegroundWindow()), "An edit retained stale switch permission");

                await picker.LocalSpeechAsync((_,_)=>Task.FromResult<string?>("切到 Groundfly UIA test"));
                picker.Choices.SelectedIndex = 0;
                var confirmed = picker.CurrentMatch?.Destination;
                await picker.ConfirmAsync();
                Require(confirmed != null && handles.Contains(confirmed.Handle) && claims == 1 &&
                    GetForegroundWindow() == confirmed.Handle, "Explicit confirmation did not activate the chosen duplicate");
                Console.WriteLine("PASS / a new duplicate blocks automatic switching and fresh manual selection still works");
            }
            finally { if (picker.IsVisible) picker.Close(); }
            Require(await FixtureFocus.AcquireAsync(bar,ct) == owner, "Test owner was replaced");

            var dispatch = new DesktopDispatch();
            Task<Applied> Switch(WindowChoice choice, nint from) =>
                dispatch.RunAsync(ticket => WindowCatalog.Activate(choice, from, ticket), ct);
            async Task Reject(WindowChoice choice, nint from)
            {
                try { await Switch(choice, from); }
                catch (InvalidOperationException)
                {
                    Require(GetForegroundWindow() == owner && !dispatch.Busy, "Rejected choice affected foreground");
                    return;
                }
                throw new InvalidOperationException("Stale switch reached dispatch");
            }
            await Reject(first with { Title = "Changed" }, owner);
            await Reject(first with { ProcessStart = first.ProcessStart + 1 }, owner);
            await Reject(first with { Pid = second.Pid }, owner);
            await Reject(first, second.Handle);
            EnableWindow(first.Handle, false);
            Require(!(await Find()).Any(c => c.Handle == first.Handle), "Disabled owner remained eligible");
            await Reject(first, owner);
            EnableWindow(first.Handle, true);

            Require(ShowWindowAsync(first.Handle, 7), "Could not minimize test window"); // SW_SHOWMINNOACTIVE
            for (int i = 0; i < 100 && !IsIconic(first.Handle); i++) await Task.Delay(20, ct);
            var minimized = (await Find()).Single(c => c.Handle == first.Handle);
            Require(minimized.Minimized, "Minimized window missing");
            await Reject(first, owner);
            try
            {
                await dispatch.RunAsync(ticket =>
                {
                    dispatch.Revoke();
                    return WindowCatalog.Activate(minimized, owner, ticket);
                }, ct);
                throw new InvalidOperationException("Canceled switch continued");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            Require(GetForegroundWindow() == owner && IsIconic(first.Handle), "Canceled switch restored a window");

            fixtures[1].Kill();
            await fixtures[1].WaitForExitAsync(ct);
            await Reject(second, owner); // Never substitute the other window with the same caption.
            var receipt = await Switch(minimized, owner);
            Require(receipt.Outcome == Outcome.Done && GetForegroundWindow() == first.Handle && !IsIconic(first.Handle),
                "Switch did not restore and verify the selected HWND");
            Console.WriteLine("PASS / exact window choices, disabled and stale refusal, cancellation and verified restore");
        }
        finally
        {
            bar.Close();
            foreach (var child in fixtures)
            {
                if (!child.HasExited) child.Kill();
                child.Dispose();
            }
        }
    }
}

// Hosted test setup only. WPF can report activation while a freshly opened
// child still owns the native foreground. Never recover focus during a plan.
internal static class FixtureFocus
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);

    internal static async Task<nint> AcquireAsync(Window window, CancellationToken ct)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var handle = new WindowInteropHelper(window).Handle;
        if (!DayRecorder.Allowed || !DesktopScreen.CanInteract() || !window.IsVisible || handle == 0)
            throw new InvalidOperationException("Missing interactive fixture window");
        window.Activate();
        var wait = Stopwatch.StartNew();
        long? stable = null;
        bool clicked = false;
        while (window.IsVisible && wait.ElapsedMilliseconds < 3000)
        {
            ct.ThrowIfCancellationRequested();
            long now = wait.ElapsedMilliseconds;
            if (window.IsActive && GetForegroundWindow() == handle)
            {
                stable ??= now;
                if (now - stable.Value >= 120) return handle;
            }
            else
            {
                stable = null;
                // Windows can deny foreground activation. Use at most one
                // gesture on our own blank owner or empty command field.
                FrameworkElement area = window is DesktopBar bar ? bar.Command : window;
                if (!clicked && now >= 200 && area.IsVisible && area.ActualWidth > 10 && area.ActualHeight > 8)
                {
                    var p = area.PointToScreen(new Point(area.ActualWidth / 2,area.ActualHeight / 2));
                    var at = new WindowNavigation.Point { X = (int)p.X, Y = (int)p.Y };
                    if (WindowFromPoint(at) == handle && DesktopScreen.CanInteract())
                    {
                        clicked = true;
                        await FloatingTests.ClickAt(Environment.ProcessId,at.X,at.Y);
                    }
                }
            }
            await Task.Delay(25,ct);
        }
        throw new InvalidOperationException($"Unstable fixture focus ({window.GetType().Name}, visible {window.IsVisible}, " +
            $"active {window.IsActive}, foreground {GetForegroundWindow() == handle}, clicked {clicked})");
    }
}
