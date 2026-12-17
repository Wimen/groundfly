using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

// Cross-process Windows fixture. Only the child HWND can be targeted.
// The explicit Qwen probe sends synthetic client images and has no native
// dispatch. All offline scenarios use scripted events and no credentials.
internal static class WindowTaskScenario
{
    internal static int Fixture()
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new Application();
        var reveal = new CheckBox { Content="Show details", FontSize=16 };
        var swatch = new Border { Height=84, Background=Brushes.LightGray, Margin=new Thickness(0,12,0,12) };
        var form = new StackPanel { Visibility=Visibility.Collapsed };
        TextBox Field(string label)
        {
            // A blinking caret must not turn the title-only test into a pixel change.
            var box = new TextBox { Height=32, FontSize=16, CaretBrush=Brushes.Transparent };
            AutomationProperties.SetName(box, label);
            form.Children.Add(new TextBlock { Text=label });
            form.Children.Add(box);
            return box;
        }
        var blue = Field("Blue");
        var red = Field("Red");
        var view = new Window { Title="Groundfly task fixture", Width=420, Height=360, Left=40, Top=160,
            ShowInTaskbar=false, ShowActivated=false,
            Content=new StackPanel { Margin=new Thickness(20), Children={ reveal,swatch,form } } };
        int toggles = 0, edits = 0;
        TextBox? chosen = null;
        reveal.Checked += (_,_) =>
        {
            toggles++;
            chosen = Random.Shared.Next(2) == 1 ? blue : red;
            swatch.Background = chosen == blue ? Brushes.Blue : Brushes.Red;
            form.Visibility = Visibility.Visible;
        };
        blue.TextChanged += OnWrite;
        red.TextChanged += OnWrite;
        void OnWrite(object sender, TextChangedEventArgs _)
        {
            edits++;
            swatch.Background = sender == chosen && chosen?.Text == "Friday" ? Brushes.Lime : Brushes.Black;
        }
        view.Loaded += async (_,_) =>
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Console.WriteLine(new WindowInteropHelper(view).Handle);
            while (await Task.Run(Console.ReadLine) is { } command)
            {
                // Only the image test uses these three local transitions.
                // The native cases use UIA, then alter either the panel or
                // the caption while a subsequent step waits for approval.
                if (command == "reveal") reveal.IsChecked = true;
                else if (command == "Blue") blue.Text = "Friday";
                else if (command == "Red") red.Text = "Friday";
                else if (command == "pixels") swatch.Background = Brushes.Gold;
                else if (command == "title") view.Title = "New document";
                else if (command != "check") break;
                view.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                bool correct = chosen?.Text == "Friday" && (chosen == blue ? red : blue).Text.Length == 0;
                Console.WriteLine($"{toggles} {edits} {correct}");
            }
            app.Shutdown();
        };
        return app.Run(view);
    }

    // Read only the center of the synthetic color panel in the JPEG supplied
    // to the fake provider. It cannot inspect the child or the UIA tree.
    static string Reply(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var rgb = new byte[4];
        pixels.CopyPixels(new Int32Rect(pixels.PixelWidth/2,pixels.PixelHeight/4,1,1),rgb,4,0);
        Console.WriteLine($"Synthetic panel {frame.PixelWidth}x{frame.PixelHeight}, {jpeg.Length}B, BGR {rgb[0]},{rgb[1]},{rgb[2]}");
        if (rgb is [<45, >200, <45, _]) return """{"steps":[{"action":"finish","value":"done"}]}""";
        if (rgb is [>175 and <232, >175 and <232, >175 and <232, _]) return """{"steps":[{"action":"check","value":"Show details"}]}""";
        string label = rgb switch
        {
            [>200,<45,<45,_] => "Blue",
            [<45,<45,>200,_] => "Red",
            _ => throw new InvalidOperationException("Missing test panel in client JPEG")
        };
        return JsonSerializer.Serialize(new { steps = new[] { new { action="type",target=label,value="Friday" } } });
    }

    // Exercise actual PrintWindow images and UIA lookups even on a build
    // agent without an input desktop. The child changes its own form state.
    // This is a separate probe and can never count as a dispatch test.
    static async Task Images(Process child, DesktopTarget target, bool live, CancellationToken ct)
    {
        var earlier = new List<DesktopMatch>();
        WindowFrame? last = null;
        async Task<byte[]> Read(CancellationToken token)
        {
            await Task.Delay(250,token);
            if (child.HasExited || target.Pid != child.Id) throw new InvalidOperationException("Lost fixture");
            var frame = await Task.Run(() => WindowFrame.Capture(target), token);
            if (!frame.IsClientCurrent(target) || last != null && !last.SameSource(frame))
                throw new InvalidOperationException("Changed fixture");
            last = frame;
            return frame.Jpeg;
        }
        async Task<Outcome> Simulate(DesktopCommand command, CancellationToken token)
        {
            string transition = command switch
            {
                { Action:DesktopAction.Check,Value:"Show details" } => "reveal",
                { Action:DesktopAction.Fill,Value:"Friday",Target:"Blue" or "Red" } => command.Target,
                _ => throw new InvalidOperationException("Unknown fixture action")
            };
            var name = command.Target ?? command.Value;
            var role = command.WritesText ? ControlType.Edit : ControlType.CheckBox;
            var table = await Task.Run(() => target.Controls(token,name),token);
            var mark = table.Points(new(DesktopAction.Point,name)).Single(p=>p.Origin?.Role == role);
            if (!table.IsCurrent(target) || !last!.Matches(table.Scope) || !table.Scope.Client.Contains(mark.Bounds))
                throw new InvalidOperationException("Stale read-only target");
            var guard = new DesktopBar.WindowStepGuard(last,earlier,default);
            guard.CheckApproval(await Task.Run(() => WindowFrame.Capture(target),token));
            await child.StandardInput.WriteLineAsync(transition);
            var state = await child.StandardOutput.ReadLineAsync(token);
            if (state != (earlier.Count == 0 ? "1 0 False" : "1 1 True")) return Outcome.Unverified;
            earlier.Add(mark);
            return Outcome.Done;
        }
        var clock = Stopwatch.StartNew();
        void Log(string message) => Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms  {message}");
        using var client = live ? new DashScopeWire() : null;
        var scripted = new WindowTaskWire(Reply);
        var trace = new SessionWire(client is null ? scripted : client, Log) { WindowSteps = true };
        int connections = 0;
        async Task Connect(CancellationToken token)
        {
            if (++connections != 1) throw new InvalidOperationException("Reconnected");
            if (client == null) await scripted.ConnectAsync(token);
            else
            {
                Log("connecting to Qwen for synthetic images only");
                await Program.ConnectForTest(client,token);
                Log("connected");
            }
        }
        await using var planner = new QwenWindowSession(trace, Connect, ct);
        const string goal = "勾选 Show details。色块变成红色就只在 Red 输入框填写 Friday，变成蓝色就只在 Blue 输入框填写 Friday。色块变绿时结束。";
        var report = await WindowTask.RunAsync(goal,Read,
            (turn,image,token) => planner.ProposeAsync(turn,image,() =>
            {
                if (child.HasExited || target.Pid != child.Id || !last!.IsClientCurrent(target))
                    throw new InvalidOperationException("Lost fixture");
            },token),Simulate,planner.Token);
        if (connections != 1 || trace is not { Images:3, Responses:3, Receipts:2 } ||
            !trace.Outcomes.SequenceEqual(["Done","Done"]) ||
            report != new WindowTask.Report(WindowTask.Stop.Finished,2) || earlier.Count != 2)
            throw new InvalidOperationException($"Unexpected image probe result {report}");
        Log(live ? "PASS / one live Qwen connection, three decisions and two receipts"
            : "PASS / one scripted Qwen connection, three decisions and two receipts");
        Console.WriteLine($"PASS / three PrintWindow JPEGs, UIA found newly revealed {earlier[1].Command.Value} field, fixture changed its own controls");
    }

    internal static int Start(bool imagesOnly, bool live = false)
    {
        if (live && (!imagesOnly || !DashScopeOptions.UsableKey(Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY"))))
        {
            Console.Error.WriteLine("Live image probe requires DASHSCOPE_API_KEY");
            return 2;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try { await Run(imagesOnly,live); app.Shutdown(0); }
            catch (Exception ex)
            {
                // Keep provider messages, endpoints and arguments out of live logs.
                if (live) Console.Error.WriteLine($"FAIL / Qwen image probe ({ex.GetType().Name})");
                else Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    internal static Task Run() => Run(false);

    static async Task Run(bool imagesOnly, bool live = false)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            start.ArgumentList.Add(typeof(WindowTaskScenario).Assembly.Location);
        start.ArgumentList.Add("--window-task-fixture");
        foreach (var key in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            start.Environment.Remove(key);
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(live ? WindowTask.Seconds : 30));
        var ct = timeout.Token;
        DesktopBar? bar = null;
        try
        {
            var handle = nint.Parse(await child.StandardOutput.ReadLineAsync(ct) ?? throw new InvalidDataException());
            var target = DesktopTarget.ForDesktop(handle);
            if (target.Background || target.Pid != child.Id || child.HasExited) throw new InvalidOperationException("Fixture identity");
            if (imagesOnly)
            {
                await Images(child,target,live,ct);
                return;
            }
            if (!DesktopScreen.CanInteract())
                throw new InvalidOperationException("The dispatch test requires an interactive Windows desktop");
            bar = new DesktopBar(target);
            bar.Show();
            bar.Activate();
            await Task.Delay(250,ct);
            var wire = new WindowTaskWire(Reply);
            await using var planner = wire.Open(ct);
            int approvals = 0, claims = 0, uploads = 0;
            bar.StepFailed += ex => Console.WriteLine("Task stopped at " + ex.Message);
            bar.ConfirmationAvailable += _ => approvals++;
            bar.DispatchStarted += _ => Interlocked.Increment(ref claims);

            async Task<WindowTask.Step?> Plan(WindowTask.Turn turn, byte[] jpeg, Action active, CancellationToken token)
            {
                if (turn.Number != bar.VerifiedSteps.Items.Count + 1 || !bar.ShareStatus.Text.StartsWith("窗口 ") ||
                    bar.Waveform.IsVisible || bar.Following || !bar.LivePanel.IsVisible)
                    throw new InvalidOperationException("Incorrect task progress or share source");
                Console.WriteLine($"Task view {turn.Number} — approvals {approvals}, claims {claims}");
                uploads++;
                return await planner.ProposeAsync(turn, jpeg, active, token);
            }

            var approved = await Task.Run(() => WindowFrame.Capture(target),ct);
            var task = bar.RunWindowTaskAsync("Show details and type Friday in the field matching the color",approved,Plan,planner.Token);
            for (int i=0; i<2; i++)
            {
                while (!task.IsCompleted && !bar.Ready) await Task.Delay(20,ct);
                if (task.IsCompleted) break;
                if (approvals != i+1 || claims != i || bar.VerifiedSteps.Items.Count != i ||
                    bar.TaskHistory.IsVisible != (i != 0)) throw new InvalidOperationException("Approval or receipt order");
                await bar.ConfirmAsync();
            }
            var report = await task.WaitAsync(ct);
            await child.StandardInput.WriteLineAsync("check");
            var state = await child.StandardOutput.ReadLineAsync(ct);
            if (report != new WindowTask.Report(WindowTask.Stop.Finished,2) || state != "1 1 True" ||
                wire is not { Connections:1, Setups:1, Images:3, Requests:3, Receipts:2 } ||
                approvals != 2 || uploads != 3 || claims != 2 || bar.VerifiedSteps.Items.Count != 0 || bar.Ready)
                throw new InvalidOperationException($"Unexpected task outcome {report}, {state}, approvals {approvals}, images {uploads}, claims {claims}");
            Console.WriteLine("PASS / actual WPF window, one scripted Qwen connection, three client JPEGs, two approvals, two receipts, one toggle and one verified field");

            async Task Stale(string change, int expectedApprovals)
            {
                var before = await Task.Run(() => WindowFrame.Capture(target),ct);
                var staleWire = new WindowTaskWire(_ => """{"steps":[{"action":"uncheck","value":"Show details"}]}""");
                await using var staleSession = staleWire.Open(ct);
                var stale = bar.RunWindowTaskAsync("Uncheck Show details", before, staleSession.ProposeAsync, staleSession.Token);
                while (!stale.IsCompleted && !bar.Ready) await Task.Delay(20,ct);
                if (stale.IsCompleted) throw new InvalidOperationException("Stale scenario never reached approval");
                await child.StandardInput.WriteLineAsync(change);
                await child.StandardOutput.ReadLineAsync(ct);
                await Task.Delay(160,ct);
                var after = await Task.Run(() => WindowFrame.Capture(target),ct);
                if (DesktopBar.WindowStepGuard.Same(before,after) != (change == "title"))
                    throw new InvalidOperationException("Fixture did not isolate the requested change");
                await bar.ConfirmAsync();
                var stopped = await stale.WaitAsync(ct);
                await bar.ConfirmAsync();
                if (stopped != new WindowTask.Report(WindowTask.Stop.NotVerified,0) || claims != 2 ||
                    approvals != expectedApprovals || bar.Ready || staleWire.Receipts != 0 || staleWire.Images != 1)
                    throw new InvalidOperationException("Stale task approval reached dispatch");
                if (!bar.Hint.Text.Contains("已撤下") || change == "title" && !bar.Hint.Text.Contains("标题"))
                    throw new InvalidOperationException("Missing stale approval notice or title guard");
                Console.WriteLine($"PASS / changed {change} during approval, no third dispatch or replay");
            }
            // Simulate a lost socket while the manual approval is on screen.
            // A later click on the old confirmation cannot dispatch anything.
            var pendingImage = await Task.Run(() => WindowFrame.Capture(target),ct);
            var lost = new WindowTaskWire(_ => """{"steps":[{"action":"uncheck","value":"Show details"}]}""");
            await using (var offline = lost.Open(ct))
            {
                var awaiting = bar.RunWindowTaskAsync("Uncheck Show details",pendingImage,offline.ProposeAsync,offline.Token);
                while (!awaiting.IsCompleted && !bar.Ready) await Task.Delay(20,ct);
                if (!bar.Ready || approvals != 3) throw new InvalidOperationException("No approval to withdraw");
                lost.Disconnect();
                try { await awaiting.WaitAsync(ct); throw new InvalidOperationException("Expected a revoked approval"); }
                catch (OperationCanceledException) when (offline.Token.IsCancellationRequested && !ct.IsCancellationRequested) { }
                await bar.ConfirmAsync();
                if (bar.Ready || claims != 2 || lost is not { Connections:1, Images:1, Receipts:0 })
                    throw new InvalidOperationException("Disconnected approval could be replayed");
            }
            Console.WriteLine("PASS / disconnected Qwen review withdrawn before dispatch");
            await Stale("pixels",4);
            await Stale("title",5);
        }
        finally
        {
            bar?.Close();
            child.StandardInput.Close();
            if (!child.HasExited && !child.WaitForExit(2000)) child.Kill();
        }
    }
}
