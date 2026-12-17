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

// Cross-process Windows fixture. No keyboard or pointer injection, no desktop
// capture and no provider credentials. Only the child HWND can be targeted.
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
            var box = new TextBox { Height=32, FontSize=16 };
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
    static async Task Images(Process child, DesktopTarget target, CancellationToken ct)
    {
        var earlier = new List<DesktopMatch>();
        WindowFrame? last = null;
        async Task<byte[]> Read(CancellationToken token)
        {
            await Task.Delay(250,token);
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
        var report = await WindowTask.RunAsync("Fill the matching field",Read,
            (turn,image,token) => new QwenTurn(new PlanWire(Reply(image))).PlanStepAsync(turn,image,() =>
            {
                if (child.HasExited || !last!.IsClientCurrent(target)) throw new InvalidOperationException("Lost fixture");
            },token),Simulate,ct);
        if (report != new WindowTask.Report(WindowTask.Stop.Finished,2) || earlier.Count != 2)
            throw new InvalidOperationException($"Unexpected image probe result {report}");
        Console.WriteLine($"PASS / three PrintWindow JPEGs, UIA found newly revealed {earlier[1].Command.Value} field, fixture changed its own controls");
    }

    internal static int Start(bool imagesOnly)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try { await Run(imagesOnly); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    internal static Task Run() => Run(false);

    static async Task Run(bool imagesOnly)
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        DesktopBar? bar = null;
        try
        {
            var handle = nint.Parse(await child.StandardOutput.ReadLineAsync(ct) ?? throw new InvalidDataException());
            var target = DesktopTarget.ForDesktop(handle);
            if (target.Background || target.Pid != child.Id || child.HasExited) throw new InvalidOperationException("Fixture identity");
            if (imagesOnly)
            {
                await Images(child,target,ct);
                return;
            }
            if (!DesktopScreen.CanInteract())
                throw new InvalidOperationException("The dispatch test requires an interactive Windows desktop");
            bar = new DesktopBar(target);
            bar.Show();
            bar.Activate();
            await Task.Delay(250,ct);
            int approvals = 0, claims = 0, uploads = 0;
            bar.StepFailed += ex => Console.WriteLine("Task stopped at " + ex.Message);
            bar.ConfirmationAvailable += _ => approvals++;
            bar.DispatchStarted += _ => Interlocked.Increment(ref claims);

            async Task<WindowTask.Step?> Plan(WindowTask.Turn turn, byte[] jpeg, Action active, CancellationToken token)
            {
                if (turn.Number != bar.VerifiedSteps.Items.Count + 1 || !bar.ShareScope.Text.StartsWith("窗口 ") ||
                    bar.Waveform.IsVisible || bar.Following || !bar.LivePanel.IsVisible)
                    throw new InvalidOperationException("Incorrect task progress or share source");
                Console.WriteLine($"Task view {turn.Number} — approvals {approvals}, claims {claims}");
                uploads++;
                return await new QwenTurn(new PlanWire(Reply(jpeg))).PlanStepAsync(turn, jpeg, active, token);
            }

            var approved = await Task.Run(() => WindowFrame.Capture(target),ct);
            var task = bar.RunWindowTaskAsync("Show details and type Friday in the field matching the color",approved,Plan,ct);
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
                approvals != 2 || uploads != 3 || claims != 2 || bar.VerifiedSteps.Items.Count != 0 || bar.Ready)
                throw new InvalidOperationException($"Unexpected task outcome {report}, {state}, approvals {approvals}, images {uploads}, claims {claims}");
            Console.WriteLine("PASS / actual WPF window, three client JPEGs, two approvals, one toggle and one verified field");

            async Task Stale(string change, int expectedApprovals)
            {
                var before = await Task.Run(() => WindowFrame.Capture(target),ct);
                var stale = bar.RunWindowTaskAsync("Uncheck Show details", before,
                    (turn,image,check,token) => new QwenTurn(new PlanWire("""{"steps":[{"action":"uncheck","value":"Show details"}]}"""))
                        .PlanStepAsync(turn,image,check,token),ct);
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
                    approvals != expectedApprovals || bar.Ready)
                    throw new InvalidOperationException("Stale task approval reached dispatch");
                if (!bar.Hint.Text.Contains("已撤下")) throw new InvalidOperationException("Missing stale approval notice");
                Console.WriteLine($"PASS / changed {change} during approval, no third dispatch or replay");
            }
            await Stale("pixels",3);
            await Stale("title",4);
        }
        finally
        {
            bar?.Close();
            child.StandardInput.Close();
            if (!child.HasExited && !child.WaitForExit(2000)) child.Kill();
        }
    }
}
