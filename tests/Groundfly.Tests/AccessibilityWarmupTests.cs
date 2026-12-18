using System.Diagnostics;
using Groundfly.Windows;
using Surface = Groundfly.Windows.AccessibilityWarmup.Surface;

internal static class AccessibilityWarmupTests
{
    internal static void Run(Action<bool,string> check)
    {
        var session = new AccessibilityWarmup(budgetMs:1200,settleMs:0);
        var root = new Surface(10,Environment.ProcessId+1,23,20);
        List<nint> calls = [];
        bool Warm(Surface surface) => session.TryPrepare(surface,() => true,(hwnd,_) => calls.Add(hwnd),default);
        check(!Warm(root with { Root = 0 }) && !Warm(root with { Pid = 0 }) &&
            !Warm(root with { Pid = Environment.ProcessId }) && !Warm(root with { ProcessStart = 0 }) &&
            !Warm(root with { Renderer = root.Root }) && calls.Count == 0,
            "accessibility never requests a desktop, own process or invalid surface");
        check(Warm(root) && !Warm(root) && calls.SequenceEqual([root.Root,root.Renderer]),
            "one root and one renderer request per cold foreground surface");
        calls.Clear();
        check(Warm(root with { Renderer = 30 }) && Warm(root with { ProcessStart = 42 }) &&
            Warm(root with { Renderer = 0 }) && calls.SequenceEqual([root.Root,30,root.Root,root.Renderer,root.Root]),
            "a renderer replacement, PID reuse or widget-only Electron surface gets its own request");

        check(!Warm(root),"alternating foreground windows cannot repeatedly trigger the same warm-up");
        var cold = new AccessibilityWarmup(budgetMs:1200,settleMs:0,firstBudgetMs:1600);
        calls.Clear();
        bool Probe(Surface surface,out AccessibilityWarmup.Attempt attempt) =>
            cold.TryPrepare(surface,() => true,(hwnd,_) => calls.Add(hwnd),default,out attempt);
        check(!Probe(root with { Root = 0 },out _) &&
            Probe(root,out var first) && first is { BudgetMs:1600,WorkerReturned:true } &&
            !Probe(root,out _) && Probe(root with { Renderer = 30 },out var next) &&
            next is { BudgetMs:1200,WorkerReturned:true } && calls.SequenceEqual([root.Root,root.Renderer,root.Root,30]),
            "only the first admitted surface gets the cold provider budget and both native requests remain mandatory");
        bool valid = true;
        calls.Clear();
        var stale = new AccessibilityWarmup();
        stale.TryPrepare(root,() => valid,(hwnd,current) =>
        {
            calls.Add(hwnd);
            valid = false;
            if (current()) throw new InvalidOperationException("A stale request remained current");
            valid = true;
            if (current()) throw new InvalidOperationException("Returning focus revived a stale request");
        },default);
        stale.TryPrepare(root with { Root = 25 },() => false,(hwnd,_) => calls.Add(hwnd),default);
        check(calls.SequenceEqual([root.Root]),"focus loss before or during a probe blocks subsequent calls");

        using var stop = new CancellationTokenSource();
        bool stopped = false;
        calls.Clear();
        try
        {
            new AccessibilityWarmup().TryPrepare(root,() => true,(hwnd,current) =>
            {
                calls.Add(hwnd);
                stop.Cancel();
                if (current()) throw new InvalidOperationException("A cancelled request remained current");
            },stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { stopped = true; }
        check(stopped && calls.SequenceEqual([root.Root]),"barge-in cancels the provider request before the renderer");

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        var stalled = new AccessibilityWarmup(settleMs:0);
        int late = 0, attempted = 0;
        var timer = Stopwatch.StartNew();
        try
        {
            stalled.TryPrepare(root,() => true,(_,current) =>
            {
                Interlocked.Increment(ref attempted);
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(4));
                if (current()) Interlocked.Increment(ref late);
                returned.Set();
            },default,out var attempt);
            check(attempt is { BudgetMs:220,WorkerReturned:false } && entered.IsSet && !returned.IsSet &&
                timer.ElapsedMilliseconds < 1500 &&
                !stalled.TryPrepare(root with { Root = 21 },() => true,(_,_) => attempted++,default),
                "a stalled native provider times out without releasing the slot or queuing another window");
        }
        finally { release.Set(); }
        check(returned.Wait(TimeSpan.FromSeconds(2)) &&
            SpinWait.SpinUntil(() => stalled.TryPrepare(root with { Root = 22 },() => true,(_,_) => {},default),2000) &&
            attempted == 1 && late == 0,
            "late COM completion cannot probe the renderer and releases the slot for a future lookup");
    }
}
