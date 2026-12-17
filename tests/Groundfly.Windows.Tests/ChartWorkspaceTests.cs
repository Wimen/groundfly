using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

static class ChartWorkspaceTests
{
    sealed class WorkbookProbe : IExcelSample
    {
        public Chart State = new();
        public readonly List<Chart> Updates = [];
        public bool Disposed, Fail;
        public TaskCompletionSource? Hold;
        public async Task UpdateAsync(Chart previous, Chart current, CancellationToken token)
        {
            if (Hold is { } gate)
            {
                gate.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            await Task.Delay(15, token);
            if (Fail || Disposed || previous != State) throw new InvalidOperationException();
            State = current;
            Updates.Add(current);
        }
        public void Dispose() => Disposed = true;
    }

    static void Ensure(bool ok, string phase)
    {
        if (!ok) throw new InvalidOperationException(phase);
    }

    // This mode is only run manually on a local Windows PC with licensed
    // Microsoft Excel. It never opens existing files or saves the example.
    internal static async Task Installed(MainWindow window)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var link = await ExcelSample.OpenAsync(window.Read(), timeout.Token);
        window.AttachExcel(link);
        window.Activate();
        await Task.Delay(300);
        if (!window.IsActive) throw new InvalidOperationException("Focus the Groundfly chart workspace to run this check.");
        foreach (string text in new[] { "把三月改成280", "把三月改成260", "改成柱状图，图例放到底部", "图例移到右边", "改成橙色" })
        {
            window.Input.Text = text;
            Ensure(await window.Run(text) == Outcome.Done, "Excel did not confirm the operation.");
            if (!window.IsActive || !window.ExcelNotice.IsVisible) throw new InvalidOperationException("Link lost.");
        }
        Ensure(window.Read().Series.Total == 1371, "Expected total");
        Console.WriteLine("PASS / Microsoft Excel confirmed C7=260, total=1371, orange columns and right legend. The unsaved sample stays open.");
    }

    public static async Task Run(MainWindow window)
    {
        Console.WriteLine($"Excel registration on this machine: {ExcelSample.Installed}. No Office process is started in offline tests.");
        var folder = Path.GetFullPath("artifacts/smoke/chart");
        Directory.CreateDirectory(folder);
        var clock = Stopwatch.StartNew();
        async Task Snapshot()
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.CaptureDemoWindow(Path.Combine(folder, $"{clock.ElapsedMilliseconds:D6}.png"));
        }
        async Task Ask(string phrase, Outcome expected = Outcome.Done)
        {
            window.Input.Text = phrase;
            var task = window.Run(phrase);
            await Snapshot();
            var actual = await task;
            Ensure(actual == expected, $"Chart fixture expected {expected}, got {actual} at {clock.ElapsedMilliseconds} ms");
            await Snapshot();
            await Task.Delay(480);
        }

        await Ask("指出三月", Outcome.Pointed);
        await Ask("把三月改成280");
        Ensure(window.Read().Series.March == 280 && window.Read().Series.Total == 1391, "initial entry");
        await Ask("把三月改成260");
        await Ask("改成柱状图，图例放到底部");
        await Ask("保留柱状图，图例移到右边");
        Ensure(window.Read() == new Chart(Target.Bar, Target.Right).With(new MonthEdit(3, 260)) &&
            window.Read().Series.Total == 1371, "correction retained");
        Ensure(window.Plot.ActualHeight >= 125 && window.Months.ActualWidth >= 465, "workspace minimum dimensions");
        Console.WriteLine("PASS / Windows chart controls C7 151 -> 280 -> 260, total=1371, right legend");
        var probe = new WorkbookProbe { State = window.Read() };
        window.AttachExcel(probe);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.CaptureDemoWindow(Path.Combine(folder, "..", "compact-probe.png"));
        Ensure(window.Plot.ActualHeight >= 115 && window.Months.ActualWidth >= 435 && window.LinkButton.IsVisible,
            "compact presenter dimensions");
        var button = (Button)window.Months.Children[2];
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        Ensure(window.Input.SelectedText == "260", "month entry selection");
        var superseded = new List<Task<Outcome>>();
        for (int i = 0; i < 12; ++i) superseded.Add(window.Run($"把三月改成{400+i}"));
        var next = window.Run("把三月改成300");
        var stopped = await Task.WhenAll(superseded);
        var outcome = await next;
        Console.WriteLine($"Rapid changes: stopped={stopped.Count(x => x == Outcome.Stopped)}, latest={outcome}, " +
            $"linked={!probe.Disposed}, writes={probe.Updates.Count}, march={probe.State.Series.March}, total={probe.State.Series.Total}");
        Ensure(stopped.All(x => x == Outcome.Stopped) && outcome == Outcome.Done && probe.Updates.Count == 1 &&
            probe.State.Series.March == 300 && probe.State.Series.Total == 1411, "superseded data edit");
        Ensure(await window.Run("C7=300") == Outcome.Done && probe.Updates.Count == 1, "idempotent");
        Ensure(await window.Run("圈出五月") == Outcome.Pointed && probe.Updates.Count == 1, "hint has no write");
        var fake = new FakeWire("monthly");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var response = await new QwenTurn(fake).ListenAsync(fake.Audio(), window.CaptureBoard(), _ => { },
            (goal, ct) => window.RunModelGoal(goal, ct), timeout.Token);
        Ensure(response == Outcome.Done && probe.State.Series.March == 270 && probe.Updates.Count == 2 &&
            probe.State.Series.Total == 1381, "numerical tool proposal");
        probe.Fail = true;
        var failedWrite = await window.Run("把三月改成330");
        Ensure(failedWrite == Outcome.Unverified && probe.Disposed && probe.Updates.Count == 2 &&
            window.Read().Series.March == 330 && probe.State.Series.March == 270,
            $"Verification failure should detach the link, got {failedWrite}, detached={probe.Disposed}, writes={probe.Updates.Count}");
        Ensure(await window.Run("C7=350") == Outcome.Done && probe.Updates.Count == 2 &&
            window.Read().Series.March == 350 && !window.ExcelNotice.IsVisible, "local edit still available");
        var blocked = new WorkbookProbe { State = window.Read(), Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        window.AttachExcel(blocked);
        var inFlight = window.Run("C7=360");
        await blocked.Hold.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var replacement = window.Run("C7=370");
        Ensure(await inFlight == Outcome.Stopped && await replacement == Outcome.Done && blocked.Disposed &&
            blocked.Updates.Count == 0 && window.Read().Series.March == 370, "do not replay an interrupted remote write");
        Console.WriteLine("PASS / simulated Excel link: superseded edits, no duplicate write, simulated voice protocol, detached on readback failure and cancellation");
    }
}
