using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal static class AutocompleteTests
{
    const string Search = "搜索", Query = "示例项目", Open = "打开建议";
    static readonly DesktopPlan Plan = new([new(DesktopAction.Fill,Query,Search),new(DesktopAction.Click,Open)]);

    // The external application owns its result lifetime and click counters.
    // A completed edit changes the title even when no results ever arrive.
    internal static int Fixture()
    {
        var mode = Console.ReadLine();
        if (mode is not ("replace" or "never" or "cancel")) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var edit = new TextBox { Height = 36 };
        AutomationProperties.SetName(edit,Search);
        var result = new Grid { Height = 42, Margin = new Thickness(0,16,0,0) };
        var window = new Window
        {
            // Leave activation with the test bar that must confirm the edit.
            ShowActivated = false, Title = "Groundfly search", Left = 50, Top = 120, Width = 460, Height = 250,
            ResizeMode = ResizeMode.NoResize, Content = new StackPanel
            {
                Margin = new Thickness(20), Children = { new TextBlock { Text = Search }, edit, result }
            }
        };
        int edits = 0, oldClicks = 0, newClicks = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void AddResult(bool fresh)
        {
            var button = new Button { Content = Open };
            AutomationProperties.SetName(button,Open);
            AutomationProperties.SetAutomationId(button,fresh ? "new" : "old");
            button.Click += (_,_) =>
            {
                if (fresh) newClicks++; else oldClicks++;
                window.Title = fresh ? "New result opened" : "Old result opened";
                Console.WriteLine(fresh ? "clicked new" : "clicked old");
            };
            result.Children.Add(button);
        }
        AddResult(false);
        edit.TextChanged += async (_,_) =>
        {
            if (++edits != 1 || edit.Text != Query) { Console.WriteLine("unexpected edit"); return; }
            window.Title = "Search entered";
            Console.WriteLine("entered");
            if (mode == "never") return;
            await Task.Delay(700);
            // Deliver the cancelled request's result *after* the plan has ended.
            if (mode == "cancel") await release.Task;
            result.Children.Clear();
            window.UpdateLayout();
            await Task.Delay(80);
            AddResult(true);
            window.UpdateLayout();
            Console.WriteLine("replaced");
        };
        window.Loaded += async (_,_) =>
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Console.WriteLine(new WindowInteropHelper(window).Handle);
            while (await Task.Run(Console.ReadLine) is { } command)
            {
                if (command == "release") release.TrySetResult();
                else if (command == "counts")
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Console.WriteLine($"{edits} {oldClicks} {newClicks}");
                }
                else break;
            }
            app.Shutdown();
        };
        return app.Run(window);
    }

    internal static async Task Run()
    {
        foreach (var mode in new[] { "replace", "never", "cancel" }) await Exercise(mode);
    }

    static async Task Exercise(string mode)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName),"dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(AutocompleteTests).Assembly.Location);
        start.ArgumentList.Add("--autocomplete-fixture");
        foreach (var name in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            start.Environment.Remove(name);
        using var child = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var ct = limit.Token;
        using var plan = CancellationTokenSource.CreateLinkedTokenSource(ct);
        DesktopBar? bar = null;
        void Check(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException($"Autocomplete {mode} / {detail}");
        }
        async Task Expect(string expected) =>
            Check(await child.StandardOutput.ReadLineAsync(ct) == expected, $"expected fixture event {expected}");
        try
        {
            await child.StandardInput.WriteLineAsync(mode);
            var target = new DesktopTarget((nint)long.Parse((await child.StandardOutput.ReadLineAsync(ct))!));
            Check(child.Id == target.Pid,"wrong process");
            Task<(int[] Id, Rect Bounds)> Observe(string id) => Task.Run(() =>
            {
                var button = AutomationElement.FromHandle(target.Handle).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty,id));
                if (button == null || button.Current.ProcessId != child.Id || button.Current.Name != Open ||
                    button.Current.IsOffscreen || !button.Current.IsEnabled)
                    throw new InvalidOperationException($"Missing {id} suggestion");
                return (button.GetRuntimeId(),button.Current.BoundingRectangle);
            },ct).WaitAsync(ct);
            var old = await Observe("old");
            bar = new DesktopBar(target);
            bar.Show();
            bar.Activate();
            await Task.Delay(150,ct);
            var previews = new List<DesktopMatch>();
            var approvals = new List<DesktopMatch>();
            var claims = new ConcurrentQueue<DesktopMatch>();
            var receipts = new List<Applied>();
            Exception? failure = null;
            bar.StepFailed += ex => failure = ex;
            bar.DispatchStarted += claims.Enqueue;
            bar.ConfirmationAvailable += approvals.Add;
            var work = bar.ExecutePlanAsync(Plan,false,plan.Token,previews.Add,receipts.Add);
            while (!work.IsCompleted && !bar.Ready) await Task.Delay(15,ct);
            Check(bar.Ready && bar.CurrentCommand == Plan.Steps[0] && claims.IsEmpty,"missing search preview");
            await bar.ConfirmAsync();
            await Expect("entered");
            while (!work.IsCompleted && receipts.Count == 0) await Task.Delay(15,ct);
            Check(receipts is [{ Outcome: Outcome.Done }] && claims.Count == 1,"search was not verified once");
            if (mode == "cancel")
            {
                await Task.Delay(100,ct);
                Check(!work.IsCompleted && !bar.Ready && previews.Count == 1,"no wait to cancel");
                plan.Cancel();
            }
            if (mode == "replace")
            {
                await Expect("replaced");
                while (!work.IsCompleted && !bar.Ready) await Task.Delay(15,ct);
                var fresh = await Observe("new");
                Check(!old.Id.SequenceEqual(fresh.Id) && old.Bounds == fresh.Bounds,"fixture identity or layout");
                Check(bar.Ready && bar.Highlighted && bar.CurrentCommand == Plan.Steps[1] &&
                    previews.Count == 2 && approvals.Count == 2 && claims.Count == 1 &&
                    previews[1].Id.SequenceEqual(fresh.Id) && approvals[1].Id.SequenceEqual(fresh.Id),
                    "stale suggestion shown or dispatched before approval");
                await bar.ConfirmAsync();
                // InvokePattern reports dispatch. Only the child can attest which button ran.
                Check(await work.WaitAsync(ct) == Outcome.Unverified &&
                    receipts is [_, { Outcome: Outcome.Unverified, CanReview: true }] &&
                    claims.Count == 2 && claims.Last().Id.SequenceEqual(fresh.Id),"incorrect invoke receipt");
                await Expect("clicked new");
            }
            else
            {
                while (!work.IsCompleted && !bar.Ready) await Task.Delay(15,ct);
                Check(!bar.Ready && await work.WaitAsync(ct) == Outcome.Unverified,"stale approval or unsafe outcome");
                if (mode == "cancel")
                {
                    await child.StandardInput.WriteLineAsync("release");
                    await Expect("replaced");
                    await Observe("new");
                }
                else
                {
                    var unchanged = await Observe("old");
                    Check(failure is ResultGate.Unchanged && old.Id.SequenceEqual(unchanged.Id),
                        "search did not expire on the old suggestion");
                }
                await Task.Delay(120,ct);
                await bar.ConfirmAsync(); // A late confirmation must be inert.
                Check(previews.Count == 1 && approvals.Count == 1 && claims.Count == 1 && receipts.Count == 1,
                    "late suggestion was offered or invoked");
            }
            Check(!bar.Ready && !bar.Highlighted && (mode == "never" || failure == null),
                "unexpected failure or approval survived plan completion");
            await child.StandardInput.WriteLineAsync("counts");
            await Expect(mode == "replace" ? "1 0 1" : "1 0 0");
            Console.WriteLine($"PASS / autocomplete {mode}, one verified edit and zero stale clicks");
        }
        finally
        {
            plan.Cancel();
            if (bar?.IsVisible == true) bar.Close();
            child.StandardInput.Close();
            if (!child.HasExited)
            {
                try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (TimeoutException) { if (!child.HasExited) child.Kill(); }
            }
        }
    }
}
