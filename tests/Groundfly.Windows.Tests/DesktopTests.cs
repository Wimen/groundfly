using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Windows;
using Groundfly.Core;

enum VisionChange { None, MoveAndRename, Reassign, PositionOnly }

static class DesktopTests
{
    public static int Run(bool live, bool vision = false, bool spokenVision = false, bool moss = false,
        VisionChange change = VisionChange.None)
    {
        bool moving = change != VisionChange.None;
        if (moss && !live || (moss || moving) && !spokenVision || moss && change == VisionChange.PositionOnly) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (!live && !vision && !spokenVision)
                {
                    await DesktopDispatchTests.Run();
                    await KeyDeliveryTests.Run();
                    await CheckUnavailableInput();
                    await CheckDockNotice();
                }
                var start = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
                    ArgumentList = { "-NoProfile", "-STA", "-File", Path.Combine(AppContext.BaseDirectory, "desktop-target.ps1") }
                };
                var swapName = $"Groundfly-Swap-{Guid.NewGuid():N}";
                using var swap = spokenVision && (!live || moving) ? new EventWaitHandle(false, EventResetMode.AutoReset, swapName) : null;
                if (spokenVision) start.ArgumentList.Add("-SpeechVision");
                if (moving) start.ArgumentList.Add("-MoveDuringSpeech");
                if (change == VisionChange.Reassign) start.ArgumentList.Add("-SwitchTarget");
                if (change == VisionChange.PositionOnly) start.ArgumentList.Add("-PositionOnly");
                if (swap != null)
                {
                    start.ArgumentList.Add("-SwapEvent");
                    start.ArgumentList.Add(swapName);
                }
                start.Environment.Remove("GROUNDFLY_PROVIDER");
                start.Environment.Remove("MOSS_API_KEY");
                start.Environment.Remove("DASHSCOPE_API_KEY");
                start.Environment.Remove("DASHSCOPE_BASE_URL");
                using var child = Process.Start(start)!;
                try
                {
                    // Cold Windows PowerShell / WinForms initialization can precede
                    // the first window by tens of seconds on a hosted runner.
                    // This happens before any capture, socket or latency clock.
                    var startup = Stopwatch.StartNew();
                    using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var line = await child.StandardOutput.ReadLineAsync(ready.Token);
                    if (line == null) throw new InvalidOperationException("WinForms fixture exited before showing its window");
                    Console.WriteLine($"Isolated WinForms fixture ready in {startup.ElapsedMilliseconds} ms");
                    var target = new DesktopTarget((nint)long.Parse(line));
                    if (target.Pid != child.Id) throw new InvalidOperationException("Test window identity");
                    var expected = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    if (expected == null || expected.Length != 9 || !expected.StartsWith("NOTE ")) throw new InvalidDataException();
                    if (spokenVision)
                    {
                        var decoy = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        if (decoy == null || decoy == expected || decoy.Length != 9 || !decoy.StartsWith("NOTE "))
                            throw new InvalidDataException("Missing independent decoy");
                        await Program.SpokenVision(child, target, expected, decoy, swap, live, moss, change);
                    }
                    else if (vision) await TestVision(child, target, expected, live);
                    else if (live) await TestPlan(child, target, true);
                    else
                    {
                        await Exercise(child, target).WaitAsync(TimeSpan.FromSeconds(60));
                        await TestVision(child, target, expected, false);
                    }
                }
                finally { if (!child.HasExited) child.Kill(); }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                if (live && spokenVision)
                    Console.Error.WriteLine($"FAIL / spoken vision ({(ex is PracticeFailure issue ? issue.Message : MossTrial.Category(ex))})");
                else if (live) Console.Error.WriteLine($"FAIL at desktop test ({ex.GetType().Name})");
                else Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task EnsureCommandFocus(DesktopBar bar, bool live = false, CancellationToken ct = default)
    {
        if (!live && DayRecorder.Allowed && bar.IsVisible && bar.Command.IsVisible &&
            bar.FocusOwner() is "target" or "target process")
        {
            // A WinForms provider may leave its own helper HWND in front
            // after completing a toggle. This is a new user request. Click
            // only our own text box on the isolated, offline hosted runner.
            var at = bar.Command.PointToScreen(new Point(bar.Command.ActualWidth/2,bar.Command.ActualHeight/2));
            await FloatingTests.ClickAt(Environment.ProcessId,(int)at.X,(int)at.Y);
            Console.WriteLine($"clicked fixture command input, foreground {bar.FocusOwner()}");
        }
        var started = Stopwatch.StartNew();
        while (bar.IsVisible && (!bar.IsActive || bar.FocusOwner() != "bar") && started.ElapsedMilliseconds < 1800)
            await Task.Delay(25,ct);
        if (!bar.IsVisible || !bar.IsActive || bar.FocusOwner() != "bar")
            throw new InvalidOperationException($"Command input lost native foreground to {bar.FocusOwner()}");
    }

    static async Task TestVision(Process child, DesktopTarget target, string expected, bool live)
    {
        const string query = "请点击画面中唯一蓝底白字的按钮。只返回一步 click。value 必须抄写按钮上完整的英文和数字，保留原空格。";
        if (child.HasExited || target.Pid != child.Id || query.Contains(expected)) throw new InvalidOperationException();
        await Task.Delay(250);
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        var clock = Stopwatch.StartNew();
        void Mark(string stage) => Console.WriteLine($"{clock.ElapsedMilliseconds} ms  {stage}");
        using var client = live ? new DashScopeWire() : null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        if (client != null) await Program.ConnectForTest(client, deadline.Token);
        // Only the offline simulator knows the expected label. The real model
        // receives a generic color instruction and an image of the test form.
        var wire = new SessionWire(client == null ? new PlanWire(System.Text.Json.JsonSerializer.Serialize(
            new { steps = new[] { new { action = "click", value = expected } } })) : client, Mark);
        var plan = await new QwenTurn(wire).PlanTextAsync(query, frame.Jpeg, deadline.Token);
        client?.Dispose();
        Mark($"connection ended, steps {plan?.Steps.Count ?? 0}");
        if (plan?.Steps.Count != 1 || plan.Steps[0].Action != DesktopAction.Click || plan.Steps[0].Value != expected)
            throw new InvalidDataException("Unexpected visual label");
        var bar = new DesktopBar(target);
        bar.Show();
        bar.Activate();
        await Task.Delay(300);
        using var work = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await EnsureCommandFocus(bar, live, work.Token);
        var attempt = bar.ExecutePlanAsync(plan, true, work.Token);
        while (!attempt.IsCompleted && !bar.Ready) await Task.Delay(20, work.Token);
        if (!bar.Ready || !bar.Highlighted || bar.CurrentCommand?.Value != expected || target.Pid != child.Id)
            throw new InvalidOperationException("Missing review");
        await bar.ConfirmAsync();
        await attempt;
        await Task.Delay(350);
        child.Refresh();
        if (child.MainWindowTitle != "Blue button selected") throw new InvalidDataException("Expected visual control");
        if (bar.IsVisible) bar.Close();
        Mark(live ? "PASS / image-only random label matched, confirmed click verified" :
            "PASS / offline random button and manual confirmation verified");
    }

    static async Task TestPlan(Process child, DesktopTarget target, bool live, DesktopBar? launched = null)
    {
        // Only the test-owned WinForms client area can be submitted.
        if (target.Pid != child.Id || child.HasExited) throw new InvalidOperationException();
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        using var client = live ? new DashScopeWire() : null;
        var clock = Stopwatch.StartNew();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        void Mark(string stage) => Console.WriteLine($"{clock.ElapsedMilliseconds} ms  {stage}");
        if (client != null) await Program.ConnectForTest(client, deadline.Token);
        var wire = new SessionWire(client == null ? new PlanWire(PlanTests.ExplicitCheck) : client, Mark);
        var plan = await new QwenTurn(wire).PlanTextAsync(
            "在 New note 空白输入框里输入 Groundfly，然后勾选 Gridlines。只做这两件事。", frame.Jpeg, deadline.Token);
        client?.Dispose();
        Mark($"connection ended, steps {plan?.Steps.Count ?? 0}");
        if (plan == null || !PlanTests.ExpectedForm(plan)) throw new InvalidDataException("Wrong form plan");
        // Keep the bar launched from Home. Destroying the foreground
        // window and immediately creating a substitute can leave a different
        // process in front even while WPF still reports IsActive.
        var bar = launched ?? new DesktopBar(target);
        if (launched == null) { bar.Show(); bar.Activate(); }
        if (live || launched == null) await Task.Delay(250,deadline.Token);
        await EnsureCommandFocus(bar, live, deadline.Token);
        int completed = 0;
        if (!live)
        {
            var observed = bar;
            observed.Deactivated += (_,_) => Mark($"plan deactivated, owner {observed.FocusOwner()}");
            observed.Closed += (_,_) => Mark($"plan closed after {completed} readbacks");
            observed.DispatchStarted += m => Mark($"plan issued {m.Method}");
            observed.StepFailed += error => Mark($"local fixture failed: {error}");
        }
        using var work = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        int previews = 0;
        var task = bar.ExecutePlanAsync(plan, false, work.Token, preview: match =>
        {
            // Reject a fallback to a different field or a button with the
            // right caption before confirming anything in the external app.
            bool correct = previews switch
            {
                0 => match.Method is Mechanism.Fill or Mechanism.StandardEdit &&
                    match.Edit is { Before: "", After: "Groundfly" },
                1 => match is { Method: Mechanism.Toggle, Checked: System.Windows.Automation.ToggleState.Off },
                _ => false
            };
            if (!correct || plan.Steps[previews] != match.Command || completed != previews)
                throw new InvalidOperationException("Unexpected form control or initial state");
            Mark($"verified preview {++previews}, {match.Method}, {match.Command.Action}");
        }, applied: r =>
        {
            Mark($"read back {r.Outcome} active {bar.IsActive}, visible {bar.IsVisible}, foreground {bar.FocusOwner()}");
            if (r.Outcome != Outcome.Done) throw new InvalidDataException("Unverified step");
            completed++;
        });
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            while (!task.IsCompleted && !bar.Ready) await Task.Delay(25, work.Token);
            var step = plan.Steps[i];
            if (!bar.Ready || !bar.Highlighted || bar.CurrentCommand is not { } candidate ||
                candidate != step || completed != i || previews != i+1)
                throw new InvalidOperationException($"No preview at step {i + 1}, ready {bar.Ready}, active {bar.IsActive}, marker {bar.Highlighted}, outcome {(task.IsCompletedSuccessfully ? task.Result.ToString() : "pending")}");
            await bar.ConfirmAsync();
            while (!task.IsCompleted && completed <= i) await Task.Delay(25, work.Token);
            await Task.Delay(100);
            child.Refresh();
            if (child.MainWindowTitle != (step.Action == DesktopAction.Fill ? "Groundfly" : "Gridlines enabled"))
                throw new InvalidOperationException("Unexpected external app state");
            Mark($"verified edit {i + 1} in the test process");
        }
        var outcome = await task;
        if (outcome != Outcome.Done || completed != 2 || previews != 2)
            throw new InvalidOperationException($"Incomplete plan {outcome}, verified {completed}");
        var after = await Task.Run(() => target.Locate(new(DesktopAction.Check,"Gridlines"),work.Token), work.Token)
            .WaitAsync(work.Token);
        if (!after.AlreadySet || after.Checked != System.Windows.Automation.ToggleState.On)
            throw new InvalidOperationException("The named checkbox did not stay on");
        Mark("PASS / model plan and two verified external edits");
        if (!live)
        {
            async Task EnsureBar()
            {
                if (!bar.IsVisible)
                {
                    bar = new DesktopBar(target);
                    bar.Show();
                    bar.Activate();
                    await Task.Delay(200);
                }
                await EnsureCommandFocus(bar);
            }
            await EnsureBar();
            await CancelAfterFirstEdit(bar,child);
            await EnsureBar();
            bar = await KeyDeliveryTests.BetweenSteps(bar,child);
            await EnsureBar();
            bar.Command.Text = "click Reset";
            await bar.PreviewAsync();
            if (!bar.Ready) throw new Exception("Missing reset");
            await bar.ConfirmAsync();
            await Task.Delay(200);
        }
        if (bar.IsVisible) bar.Close();
    }

    static async Task CancelAfterFirstEdit(DesktopBar bar, Process child)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var plan = new DesktopPlan([new(DesktopAction.Uncheck,"Gridlines"), new(DesktopAction.Click,"Preview")]);
        var receipts = new List<Applied>();
        int previews = 0;
        var run = bar.ExecutePlanAsync(plan,false,stop.Token,_ => previews++,result =>
        {
            receipts.Add(result);
            stop.Cancel();
        });
        while (!run.IsCompleted && !bar.Ready) await Task.Delay(20,stop.Token);
        if (!bar.Ready || bar.CurrentCommand != plan.Steps[0]) throw new InvalidOperationException("Missing first approval");
        await bar.ConfirmAsync();
        var outcome = await run;
        await bar.ConfirmAsync(); // a late click must not authorize another step
        child.Refresh();
        if (outcome != Outcome.Unverified || receipts is not [{ Outcome: Outcome.Done }] ||
            previews != 1 || bar.Ready || child.MainWindowTitle != "Gridlines disabled")
            throw new InvalidOperationException("An interrupted plan lost the first edit or issued a second one");
        Console.WriteLine("PASS / verified first step retained when cancellation stops the second step");
    }

    internal static async Task SaveWindow(Window window, string name, Expander? expanded = null)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (expanded != null)
        {
            if (!expanded.IsExpanded || expanded.Content is not FrameworkElement panel)
                throw new InvalidOperationException($"Expected open disclosure for {name}");

            // Fluent reserves the final layout slot immediately, then slides the
            // contents in. Dispatcher idle alone can catch them behind the header.
            var timer = Stopwatch.StartNew();
            var previous = Rect.Empty;
            int stable = 0;
            while (stable < 3)
            {
                await Task.Delay(50);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var bounds = panel.TransformToAncestor(expanded).TransformBounds(new Rect(panel.RenderSize));
                bool visible = panel.IsVisible && panel.IsArrangeValid && bounds.Height > 0 &&
                    bounds.Top > 0 && bounds.Bottom <= expanded.ActualHeight + 1;
                stable = visible && bounds == previous ? stable + 1 : 0;
                previous = bounds;
                if (stable < 3 && timer.Elapsed > TimeSpan.FromSeconds(5))
                    throw new InvalidOperationException($"Disclosure did not settle for {name}: {bounds}");
            }
        }
        var content = (FrameworkElement)window.Content;
        // RenderTargetBitmap preserves root margins. Include the insets of
        // the floating surfaces to avoid clipping the right and bottom edges.
        var size = window is FloatingDock or QuickStartWindow ? window.RenderSize : content.RenderSize;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts/smoke");
        using var file = File.Create("artifacts/smoke/" + name + ".png");
        encoder.Save(file);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint WindowFromPoint(WindowNavigation.Point point);

    // Layout fixtures only. No live request, microphone or desktop capture.
    static async Task CheckUnavailableInput()
    {
        // Never open the runner's default or any installed capture device.
        // Use an invalid positive ID whose low 16 bits cannot name the mapper.
        const int unavailable = 0x7ffe;
        int deviceCount = NAudio.Wave.WaveIn.DeviceCount;
        if (deviceCount < 0 || deviceCount >= unavailable || DeviceCapture.WaveMapper != -1)
            throw new InvalidOperationException("Cannot isolate the unavailable input");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var source = new DeviceCapture.DeviceInput(limit.Token,unavailable);
            await using var reader = source.GetAsyncEnumerator(limit.Token);
            try
            {
                await reader.MoveNextAsync();
                throw new InvalidOperationException("Unavailable device did not fail");
            }
            catch (MicrophoneStalledException ex) when (!limit.IsCancellationRequested &&
                ProviderErrors.Brief(ex) == "没收到麦克风数据\n请检查输入设备") { }
        }
        Console.WriteLine("PASS / two unavailable WinMM opens returned device guidance, no installed input selected");
    }

    static async Task CheckDockNotice()
    {
        var app = Native.GetForegroundWindow();
        var dock = new FloatingDock((_,_) => false, () => { });
        try
        {
            dock.SetConfigured(true);
            dock.ShortcutUnavailable();
            var tip = dock.InputButton.ToolTip;
            var help = AutomationProperties.GetHelpText(dock.InputButton);
            var micTip = dock.Voice.ToolTip;
            var micHelp = AutomationProperties.GetHelpText(dock.Voice);
            // Exercise expansion directly without moving the machine's cursor.
            if (WindowNavigation.GetCursorPos(out var cursor) && cursor.Y < 160)
                dock.Top = SystemParameters.WorkArea.Bottom - dock.Height - 10;
            dock.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var guide = new QuickStartWindow(dock,shortcutAvailable:false);
            try
            {
                guide.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (guide.IsActive || guide.Shortcut.IsVisible || help.Contains("Ctrl+Alt+G") ||
                    guide.QuickVoice.Content is not "开始语音协作" || guide.Speech.Text != "看到「正在听」，试着说" ||
                    !guide.Examples.Text.Contains("打开浏览器") || !guide.Examples.Text.Contains("把系统字体放大"))
                    throw new InvalidOperationException("Configured guide suggested setup or an unavailable shortcut");
                await SaveWindow(guide,"quick-start-ready");
            }
            finally { guide.Close(); }
            var wing = dock.Wing.PointToScreen(new Point());
            dock.Identify();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!dock.DockRunning.IsVisible || dock.IsActive || dock.Wing.PointToScreen(new Point()) != wing ||
                dock.FirstHint.IsVisible || dock.Voice.IsVisible || dock.ConfigDock.IsVisible)
                throw new InvalidOperationException("Identifying the existing dock opened a control or moved the launcher");
            var notice = ProviderErrors.Brief(new MicrophoneStalledException());
            dock.ShowNotice(notice);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var textBounds = dock.FirstHint.TransformToAncestor(dock).TransformBounds(new Rect(dock.FirstHint.RenderSize));
            if (!new Rect(dock.RenderSize).Contains(textBounds) || dock.IsActive || Native.GetForegroundWindow() == new System.Windows.Interop.WindowInteropHelper(dock).Handle ||
                !dock.FirstHint.IsVisible || dock.Voice.IsVisible || dock.ConfigDock.IsVisible || dock.DockRunning.IsVisible ||
                dock.Wing.PointToScreen(new Point()) != wing || dock.FirstHint.Text != notice ||
                dock.FirstHint.ActualHeight is < 31 or > 34 ||
                !AutomationProperties.GetHelpText(dock.InputButton).Contains("麦克风"))
                throw new InvalidOperationException($"Passive dock notice was not available, previous app still active={Native.GetForegroundWindow()==app}");
            await SaveWindow(dock,"dock-microphone");
            dock.Hide();
            dock.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (dock.FirstHint.IsVisible || !Equals(dock.InputButton.ToolTip,tip) ||
                AutomationProperties.GetHelpText(dock.InputButton) != help ||
                !Equals(dock.Voice.ToolTip,micTip) || AutomationProperties.GetHelpText(dock.Voice) != micHelp)
                throw new InvalidOperationException("Stale dock notice survived the next use");
            Console.WriteLine("PASS / microphone failure returns to the wing without activation, movement or stale help");
            // Leave the launcher expanded as if the pointer stayed over the
            // microphone while an immediate provider failure closed the bar.
            dock.Expand(true);
            dock.ShowNotice(DesktopBar.RestartNotice);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!dock.Voice.IsVisible || dock.FirstHint.IsVisible || dock.IsActive ||
                new Control[] { dock.InputButton, dock.Voice }.Any(control =>
                    control.ToolTip is not string label || !label.Contains("重试") ||
                    !AutomationProperties.GetHelpText(control).Contains("重试")))
                throw new InvalidOperationException("A returned failure hid the controls or omitted launcher help");
            dock.Expand(false);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (dock.IsActive || !dock.FirstHint.IsVisible || dock.Voice.IsVisible ||
                dock.FirstHint.Text != DesktopBar.RestartNotice || dock.Wing.PointToScreen(new Point()) != wing ||
                dock.FirstHint.ActualHeight is < 31 or > 34 ||
                !AutomationProperties.GetHelpText(dock.InputButton).Contains("重试"))
                throw new InvalidOperationException("Passive overlap hint was missing, clipped or stole focus");
            await SaveWindow(dock,"dock-retry");
            Console.WriteLine("PASS / both launch controls explain the failure and retraction reveals the retry hint");
        }
        finally { dock.Close(); }
    }

    // Layout fixtures only. No live request, microphone or desktop capture.
    static async Task CheckLiveLayout(DesktopBar bar)
    {
        var width = bar.Backing.Width;
        var state = bar.LiveState.Text;
        Point Center(FrameworkElement item) => item.PointToScreen(new Point(item.ActualWidth/2, item.ActualHeight/2));
        Rect Bounds(FrameworkElement item) => item.TransformToAncestor(bar.Backing).TransformBounds(new Rect(item.RenderSize));
        try
        {
            bar.EntryPanel.Visibility = Visibility.Collapsed;
            bar.LivePanel.Visibility = Visibility.Visible;
            bar.Voice.IsChecked = true;
            foreach (var available in new[] { 488, 396, 328 })
            {
                bar.FitWidth(available);
                bar.LiveState.Text = "正在听";
                bar.Hint.Text = bar.ActionLabel.Text = "";
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (bar.LivePanel.Children.OfType<TextBlock>().Single() != bar.LiveState ||
                    bar.LiveState.FontSize != 16 || !bar.LiveState.IsVisible ||
                    !bar.SharingNotice.IsVisible || !bar.StopShortcut.IsVisible ||
                    !Bounds(bar.Capsule).Contains(Bounds(bar.LiveState)) ||
                    !Bounds(bar.Capsule).Contains(Bounds(bar.StopShortcut)))
                    throw new InvalidOperationException("Listening should expose one status line and a visible stop hint");
                var stop = Center(bar.Voice);
                var wing = Center(bar.Orb);
                if (available == 488) await SaveWindow(bar, "layout-listening");
                const string reply = "会议定在周三下午三点，会议室在二楼。";
                bar.Hint.Text = reply;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (bar.LiveState.IsVisible || bar.Waveform.IsVisible || !bar.Hint.IsVisible ||
                    bar.Hint.FontSize != 15 || !bar.StopShortcut.IsVisible || !bar.SharingNotice.IsVisible ||
                    !Bounds(bar.Capsule).Contains(Bounds(bar.Hint)) || bar.Hint.Text != reply ||
                    (Center(bar.Voice) - stop).Length > 1 || (Center(bar.Orb) - wing).Length > 1)
                    throw new InvalidOperationException("A plain reply should replace the listening header and keep its stop control");
                if (available != 396) await SaveWindow(bar, available == 488 ? "layout-answer" : "layout-answer-narrow");
                bar.Hint.Text = "";
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!bar.LiveState.IsVisible || bar.Hint.IsVisible || bar.LiveState.Text != "正在听")
                    throw new InvalidOperationException("The next turn must restore the listening indicator");
                bar.LiveState.Text = "预览中";
                bar.ActionLabel.Text = "在「会议主题」输入 项目复盘";
                bar.Hint.Text = "请核对目标和操作内容。";
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var capsule = Bounds(bar.Capsule);
                var label = Bounds(bar.ActionLabel);
                if (bar.LiveState.FontSize >= 16 || (Center(bar.Voice) - stop).Length > 1 || (Center(bar.Orb) - wing).Length > 1 ||
                    !capsule.Contains(Bounds(bar.Voice)) || !capsule.Contains(Bounds(bar.Hint)) ||
                    !capsule.Contains(Bounds(bar.SharingNotice)) || !capsule.Contains(Bounds(bar.StopShortcut)) ||
                    !capsule.Contains(label) || label.Right > Bounds(bar.Voice).Left ||
                    available == 328 && label.Height <= 21)
                    throw new InvalidOperationException("Stop or wing moved, or wrapped proposal was clipped");
                if (available == 328)
                {
                    var end = bar.ActionLabel.ContentEnd;
                    var lastLine = new System.Windows.Documents.TextRange(end.GetLineStartPosition(0),end).Text.Trim();
                    if (lastLine.Length < 3 || !bar.ActionLabel.Text.EndsWith(lastLine, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Orphaned proposal suffix: {lastLine}");
                }
                await SaveWindow(bar, available == 488 ? "layout-preview" : "layout-preview-narrow");
            }
        }
        finally
        {
            bar.FitWidth(width + 8);
            bar.LiveState.Text = state;
            bar.Hint.Text = bar.ActionLabel.Text = "";
            bar.LivePanel.Visibility = Visibility.Collapsed;
            bar.Voice.IsChecked = false;
            bar.EntryPanel.Visibility = Visibility.Visible;
            bar.Command.Focus();
        }
        Console.WriteLine("PASS / fixed live stop button and wing at normal and compact widths");
    }

    static async Task CheckCompactBar(DesktopBar bar)
    {
        Exception? failure = null;
        void Observe(Exception error) => failure = error;
        bar.StepFailed += Observe;
        await CheckLiveLayout(bar);
        var previousWidth = bar.Backing.Width;
        bar.FitWidth(328);
        bar.Command.Text = "输入 项目复盘";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Rect Bounds(FrameworkElement child) =>
            child.TransformToAncestor(bar.Backing).TransformBounds(new Rect(child.RenderSize));
        var before = Bounds(bar.Capsule);
        var origin = Bounds(bar.Orb);
        // A layered window is transparent outside the card. Check Win32 hit
        // testing too, since a null WPF background alone doesn't prove it.
        var corner = bar.Backing.PointToScreen(new Point(4, bar.Backing.ActualHeight - 4));
        if (WindowFromPoint(new() { X = (int)corner.X, Y = (int)corner.Y }) ==
            new System.Windows.Interop.WindowInteropHelper(bar).Handle)
            throw new InvalidOperationException("Transparent backing blocked the target window");
        await bar.PreviewAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!bar.Ready || !bar.Confirm.IsVisible || bar.Voice.IsVisible ||
            Math.Abs(bar.Backing.ActualWidth - 320) > 1 || Bounds(bar.Capsule) != before ||
            Bounds(bar.Orb) != origin || !before.Contains(Bounds(bar.Confirm)))
            throw new InvalidOperationException($"Inline confirmation shifted or clipped the command bar: {before} → {Bounds(bar.Capsule)}");
        bar.Command.Clear();
        await EnsureCommandFocus(bar);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var plan = bar.ExecutePlanAsync(new([new(DesktopAction.Fill, "设计评审改到周五下午三点，请带上最新的原型。")]),
            false, deadline.Token);
        while (!plan.IsCompleted && !bar.Ready) await Task.Delay(20, deadline.Token);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bar.StepFailed -= Observe;
        var label = Bounds(bar.ActionLabel);
        var button = Bounds(bar.Confirm);
        if (!bar.Ready || !bar.Confirm.IsVisible || label.Height <= 21 || label.Right >= button.Left ||
            !new Rect(bar.Backing.RenderSize).Contains(Rect.Union(label, button)))
            throw new InvalidOperationException($"Review and confirmation must both fit: {label}, {button}; " +
                $"ready={bar.Ready}, active={bar.IsActive}, owner={bar.FocusOwner()}, hint={bar.Hint.Text}, " +
                $"outcome={(plan.IsCompletedSuccessfully ? plan.Result.ToString() : plan.Status.ToString())}",failure);
        await SaveWindow(bar, "compact-review");
        bar.Command.Text = "point Preview";
        if (await plan != Outcome.Stopped) throw new InvalidOperationException("Unexpected compact review result");
        bar.FitWidth(previousWidth + 8);
        Console.WriteLine("PASS / desktop: compact inline and wrapped review, click-through backing");
    }

    static async Task Exercise(Process child, DesktopTarget target)
    {
        var home = new HomeWindow();
        home.Show();
        await Task.Delay(200);
        home.RefreshWindows();
        var trial = home.WindowsList.Items.OfType<HomeWindow.Choice>().Single(c => c.Handle == target.Handle);
        home.WindowsList.SelectedItem = trial;
        await SaveWindow(home, "home");
        var session = home.StartSession(trial.Handle, trial.Pid);
        await Task.Delay(300);
        if (session?.IsActive != true) throw new InvalidOperationException("Home window session");
        Console.WriteLine("PASS / desktop: window picker and launch");
        await TestPlan(child, target, false,session);
        home.Close();
        var bar = new DesktopBar(target);
        bar.Show();
        bar.Activate();
        await Task.Delay(350);
        await EnsureCommandFocus(bar);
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
                await EnsureCommandFocus(bar);
                Check(bar.IsActive, "fresh session after focus returned to target");
            }
            bar.Command.Text = text;
            await bar.PreviewAsync();
        }
        Check(bar.IsActive && target.Visible, "active command bar over a separate process");
        await CheckCompactBar(bar);
        await bar.LocalSpeechAsync((_,_) => Task.FromResult<string?>("向下翻"));
        Check(bar.Ready && bar.CurrentCommand?.Action == DesktopAction.Scroll, "local speech only previews a page turn");
        foreach (var words in new[] { "向下翻……不，先别动", "输入‘向下翻’", "点击 Preview" })
        {
            await bar.LocalSpeechAsync((_,_) => Task.FromResult<string?>(words));
            Check(!bar.Ready && !bar.Highlighted && bar.Command.Text == words && !bar.Command.IsReadOnly,
                "unrecognized dictation stays editable without an automatic submission");
        }
        var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = bar.LocalSpeechAsync((_,_) => late.Task);
        Check(bar.Command.IsReadOnly, "dictation owns the text box until interrupted");
        bar.Command.Text = "替换指令";
        late.TrySetResult("向下翻");
        await held;
        Check(!bar.Ready && !bar.Highlighted && !bar.Command.IsReadOnly && bar.Command.Text == "替换指令",
            "a cancelled local transcript cannot repopulate the command bar");
        await Preview("point Preview");
        Check(bar.Highlighted && bar.HasVirtualPointer && !bar.Ready, "point without invoking");
        var a = new System.Windows.Point(34,460);
        var b = new System.Windows.Point(256,64);
        Check(PointerTrail.Curve(a,b,0) == a && PointerTrail.Curve(a,b,1) == b &&
            (PointerTrail.Curve(a,b,.5)-(a+(b-a)*.5)).Length is > 1 and <= 63,
            "virtual pointer runs a bounded curve and reaches the exact target");
        var marker = new DesktopMatch(new(DesktopAction.Point,"Preview"), target.Frame,
            new Rect(200,50,62,28), [], Mechanism.Highlight);
        var firstTip = new PointerTrail(a, [marker]).Tip;
        Check(firstTip == (PointerTrail.Animated ? a : PointerTrail.Anchor(marker)),
            "pointer starts at its origin before the first animated frame, or settles immediately with reduced motion");
        Console.WriteLine($"Pointer motion enabled by Windows: {PointerTrail.Animated}");
        await Preview("圈出 Preview");
        Check(bar.Highlighted && !bar.Ready && bar.CurrentCommand?.Shape == MarkerShape.Circle, "circle annotation");
        await Preview("arrow Preview");
        Check(bar.Highlighted && !bar.Ready && bar.CurrentCommand?.Shape == MarkerShape.Arrow, "arrow annotation");
        var arrow = bar.VisibleDrawing;
        await Preview("mark red");
        await Preview("放大一点");
        Check(arrow is GuideLayer && bar.VisibleDrawing == arrow && arrow.CurrentStyle == new MarkStyle(MarkColor.Red, 1) &&
            !bar.Ready && bar.Command.Text.Length == 0, "typed edits restyle the same guide without another pointer flight");
        await Preview("恢复默认标注");
        Check(bar.VisibleDrawing == arrow && arrow?.CurrentStyle == default(MarkStyle), "reset preserves the guide");
        await bar.LocalSpeechAsync((_,_) => Task.FromResult<string?>("再放大一点"));
        Check(bar.VisibleDrawing is GuideLayer { CurrentStyle.SizeStep:1 } && !bar.HasVirtualPointer &&
            !bar.Ready && bar.IsActive, "local dictation brings back a revalidated arrow without moving focus");
        await Preview("清掉");
        Check(!bar.Highlighted && !bar.Ready && bar.VisibleDrawing == null && bar.Command.Text.Length == 0,
            "clear dismisses the drawing");
        await Preview("mark larger");
        Check(!bar.Highlighted && !bar.Ready && bar.Hint.Text.Contains("没有标注"),
            "a later size change cannot resurrect a cleared guide");
        await Preview("screen note Click Save");
        var note = bar.VisibleDrawing;
        await Preview("请把标注改成红色");
        Check(note is ScreenNote { Text:"Click Save", IsHitTestVisible:false, CurrentStyle.Color:MarkColor.Red } &&
            bar.VisibleDrawing == note && bar.CurrentCommand == null && !bar.Ready && bar.IsActive,
            "screen notes remain literal, click-through and separate from app edits");
        var noteId = bar.VisibleScene!.Items.Single().Id;
        await Preview("改成「听得见」");
        await Preview("移到右上角");
        Check(bar.VisibleDrawing == note && note is ScreenNote { Placement:MarkPlacement.TopRight,Text:"听得见" } &&
            bar.VisibleScene!.Items.Single().Id == noteId, "move and rewrite a single existing note");
        foreach (var mode in new[] { ShareMode.Once, ShareMode.Live })
        {
            bar.PrepareShare(mode);
            Check(!bar.Highlighted && !bar.Ready && bar.VisibleDrawing == null,
                "a local note is absent from the consent image");
            Check(await Guide(DesktopAction.Annotation,"green") == Outcome.Pointed &&
                bar.VisibleDrawing is ScreenNote { CurrentStyle.Color:MarkColor.Green, Text:"听得见" } &&
                bar.VisibleScene!.Items.Single().Id == noteId && !bar.Ready,
                "a spoken follow-up keeps the same local note and cannot arm an app edit");
        }
        bar.PrepareShare(ShareMode.Text);
        Check(await Guide(DesktopAction.Annotation,"red") == Outcome.Rejected && !bar.Highlighted,
            "a new image-only request drops the hidden annotation reference");
        await Preview("guide Preview:First; Gridlines:Second");
        Check(bar.VisibleScene?.Items.Count == 2,"two independently numbered local labels");
        var survivor = bar.VisibleScene!.Items[1].Id;
        await Preview("把第二个标注改成绿色");
        await Preview("第二个改成「请勾选」");
        await Preview("mark 1 clear");
        Check(bar.VisibleScene?.Items is [{ Number:2, Text:"请勾选", Style.Color:MarkColor.Green }] &&
            bar.VisibleScene.Items[0].Id == survivor && bar.CurrentCommand?.Value == "Gridlines" && !bar.Ready,
            "removing the first label leaves the second anchored to its original checkbox");
        await Preview("mark 2 clear");
        async Task<Outcome> Guide(DesktopAction action, string value) =>
            await bar.ExecutePlanAsync(new([new(action, value)]), false, CancellationToken.None, guidance:true);
        Check(await Guide(DesktopAction.ScreenNote,"听得见") == Outcome.Pointed &&
            await Guide(DesktopAction.Annotation,"larger") == Outcome.Pointed &&
            await Guide(DesktopAction.Annotation,"red") == Outcome.Pointed &&
            bar.VisibleDrawing is ScreenNote { Text:"听得见", CurrentStyle:{ SizeStep:1, Color:MarkColor.Red } } &&
            !bar.Ready && bar.IsActive, "a guide-only plan can change the note without input rights");
        Check(await Guide(DesktopAction.Annotation,"clear") == Outcome.Pointed && !bar.Highlighted &&
            await Guide(DesktopAction.Annotation,"larger") == Outcome.Rejected && !bar.Ready,
            "guide-only clear revokes all follow-up state");
        var testControl = new Rect(28,310,75,38);
        var neighbour = new Rect(113,310,72,38);
        var label = GuideLayer.Place(testControl, new Size(128,34), new Rect(0,0,720,490),
            [testControl, neighbour], true);
        Check(!label.IsEmpty && !label.IntersectsWith(testControl) && !label.IntersectsWith(neighbour),
            "a side annotation must clear the adjacent button");
        await Preview("point Preview按钮");
        Check(bar.Highlighted && !bar.Ready, "role suffix may only clarify a label for pointing");
        await Preview("click Preview按钮");
        Check(!bar.Highlighted && !bar.Ready, "a role suffix cannot select a button for clicking");
        await Preview("click Duplicate");
        Check(!bar.Highlighted && !bar.Ready, "ambiguous name rejected");
        await TestReview.Guards(bar);
        var forbidden = new DesktopPlan([new(DesktopAction.Point,"Preview"),new(DesktopAction.Click,"Gridlines")]);
        Check(await bar.ExecutePlanAsync(forbidden,true,CancellationToken.None,guidance:true) == Outcome.Rejected &&
            !bar.Ready && !bar.Highlighted, "guide permission also enforced at the local dispatcher");
        await Preview("point Private");
        Check(!bar.Highlighted, "password excluded");
        var capture = await Task.Run(() => WindowFrame.Capture(target));
        Check(capture.Jpeg.Length is > 2000 and <= 194560 &&
            capture.Preview.PixelWidth >= 500, "selected window JPEG with rendered content");
        await DesktopFollowTests.DrawingSession(bar,capture);
        // Check both modal outcomes with a local fixture only. No network or microphone.
        var localProfile = new CloudProfile("sk-offline-share", new DashScopeOptions(baseUrl:
            "https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1"));
        foreach (var choice in new[] { false, true })
        {
            var dialogClosed = false;
            var dismiss = bar.Dispatcher.InvokeAsync(() =>
            {
                var review = bar.OwnedWindows.Cast<Window>().Single();
                review.DialogResult = choice;
                dialogClosed = true;
            }, DispatcherPriority.ApplicationIdle);
            var result = bar.Review(capture, localProfile, ShareMode.Once, null, () => true) != null;
            await dismiss.Task;
            Check(dialogClosed && result == choice && bar.IsVisible && bar.IsActive,
                choice ? "preview accepted locally, no model connection" : "preview rejected locally, no model connection");
        }
        var verifyConsent = bar.Dispatcher.InvokeAsync(async () =>
        {
            var dialog = bar.OwnedWindows.OfType<ShareDialog>().Single();
            try
            {
                Check(dialog.ModeChoice == Permission.Ask && !dialog.More.IsExpanded &&
                    dialog.DecisionOptIn.IsChecked != true && dialog.PartialSpeech.IsChecked != true,
                    "voice consent starts with manual review and no extra services");
                await SaveWindow(dialog, "share");
                dialog.Mode.SelectedIndex = 1;
                dialog.More.IsExpanded = true;
                await SaveWindow(dialog, "guide-options", dialog.More);
                Check(dialog.ModeChoice == Permission.Guide && dialog.Approve.IsVisible,
                    "guide-only selection does not hide the share action");
            }
            finally { dialog.DialogResult = false; }
        },DispatcherPriority.ApplicationIdle);
        var denied = bar.Review(capture, localProfile, ShareMode.Live, null, () => true) != null;
        await verifyConsent.Task.Unwrap();
        Check(!denied && bar.IsActive, "canceling advanced options returns without capture");
        using var modelTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var model = new FakeWire("desktop");
        var modelPlan = await new QwenTurn(model).ListenPlanAsync(model.Audio(), capture.Jpeg, _ => { }, modelTimeout.Token);
        var preview = bar.ExecutePlanAsync(modelPlan!, false, modelTimeout.Token);
        while (!preview.IsCompleted && !bar.Ready) await Task.Delay(20, modelTimeout.Token);
        child.Refresh();
        Check(bar.Ready && bar.Highlighted && bar.CurrentCommand == new DesktopCommand(DesktopAction.Click, "Preview") &&
            model.Sent.Contains("input_image_buffer.append") && child.MainWindowTitle == "Groundfly UIA test",
            "mock voice preview uses selected window with no automatic click");
        bar.Command.Text = "point Gridlines";
        Check(await preview == Outcome.Stopped, "editing cancels the proposed voice action");
        await bar.ConfirmAsync();
        child.Refresh();
        Check(!bar.Highlighted && !bar.Ready && child.MainWindowTitle != "Clicked", "changed command cancels preview");
        var mismatch = bar.ExecutePlanAsync(new([new(DesktopAction.Fill, "unwanted", "missing label")]), true, modelTimeout.Token);
        while (!mismatch.IsCompleted && !bar.Ready) await Task.Delay(20, modelTimeout.Token);
        Check(bar.Ready && bar.Hint.Text.Contains("未找到"), "a mismatched field name forces manual approval");
        bar.Command.Text = "point Preview";
        Check(await mismatch == Outcome.Stopped, "fallback stopped before any text was entered");
        var point = new DesktopCommand(DesktopAction.Point, "Chart area", Point: new ImagePoint(222, 454));
        Check(await bar.ExecutePlanAsync(new([point]), false, modelTimeout.Token) == Outcome.Pointed &&
            bar.Highlighted && !bar.Ready, "coordinates may annotate without clicking");
        Check(await bar.ExecutePlanAsync(new([point with { Action = DesktopAction.Click }]), true, modelTimeout.Token)
            == Outcome.Rejected && !bar.Ready, "coordinates never authorize a blind click");
        await Preview("在本页查找");
        Check(!bar.Ready && bar.Hint.Text.Contains("浏览器"), "find-in-page is not offered to a non-browser");
        await Preview("再往下一点");
        Check(!bar.Ready, "no inferred scroll without a verified container");
        await Preview("click Preview");
        bar.Confirm.BeginPress(Environment.TickCount);
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(bar.Confirm)!;
        var invoke = (System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(
            System.Windows.Automation.Peers.PatternInterface.Invoke)!;
        invoke.Invoke();
        bar.Command.Text = "click Gridlines"; // Cancel before the queued automation request executes.
        await bar.PreviewAsync();
        bar.Confirm.Release();
        await Task.Delay(100);
        child.Refresh();
        Check(bar.Ready && child.MainWindowTitle == "Groundfly UIA test" &&
            bar.CurrentCommand?.Value == "Gridlines", "neither held mouse nor pending Invoke can confirm the replacement");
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
        await SaveWindow(bar, "command-bar");
        await bar.ConfirmAsync();
        await VerifyTitle("Groundfly", "external editor received literal text");
        await Preview("type overwrite");
        Check(!bar.Ready, "nonempty editor protected");
        await Preview("click Preview");
        Check(bar.Ready, "fresh button preview");
        using var uncertain = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var noEvidence = new TestReview((input,_) => Task.FromResult<DecisionResult?>(
            input.Stage == DecisionStage.After ? new(Done:.15, Replan:.10) : new(Risk:.3, Confidence:.97, Replan:0)));
        var unverified = bar.ExecutePlanAsync(new([new(DesktopAction.Click,"Preview"), new(DesktopAction.Uncheck,"Gridlines")]),
            true,uncertain.Token,review:new(noEvidence, "Click Preview then uncheck Gridlines"));
        while (!unverified.IsCompleted && !bar.Ready) await Task.Delay(20,uncertain.Token);
        Check(bar.Ready && bar.CurrentCommand?.Value == "Preview", "a decision cannot authorize a button");
        await bar.ConfirmAsync();
        Check(await unverified == Outcome.Unverified && !bar.Ready,
            "no second step after an unverified button invocation");
        await VerifyTitle("Clicked", "confirmed button invoked in external process");
        await Preview("key end");
        Check(bar.Ready, "allowed navigation key requires a preview");
        await bar.ConfirmAsync();
        await VerifyTitle("End key received", "a confirmed navigation gesture reached the selected test window");
        await Task.Delay(300);
        await Preview("scroll down");
        Check(bar.Ready && bar.ActionLabel.Text.Contains("Page Down"), "scroll fallback is shown for manual confirmation");
        await bar.ConfirmAsync();
        await VerifyTitle("Page down received", "confirmed Page Down reached the selected test window");
        if (bar.IsVisible) bar.Close();
    }
}
