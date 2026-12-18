using System.Diagnostics;

namespace Groundfly.Windows;

// A provider can block in a synchronous COM call even after cancellation. Never
// queue more probes behind it. The caller's deadline does not release the slot:
// only the actual worker can do that. No UIA objects pass between apartments.
internal sealed class AccessibilityWarmup(int budgetMs = 220, int settleMs = 55)
{
    internal readonly record struct Surface(nint Root, int Pid, long ProcessStart, nint Renderer);
    readonly Lock gate = new();
    readonly Queue<(Surface Surface, long Until)> recent = new(8);
    bool busy;

    internal bool TryPrepare(Surface surface, Func<bool> current, Action<nint,Func<bool>> request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (surface.Root == 0 || surface.Pid <= 0 || surface.Pid == Environment.ProcessId ||
            surface.ProcessStart <= 0 || surface.Root == surface.Renderer) return false;
        lock (gate)
        {
            if (busy || recent.Any(x => x.Surface == surface && x.Until > Environment.TickCount64)) return false;
            busy = true;
        }

        var clock = Stopwatch.StartNew();
        bool done = false;
        bool Open() => !Volatile.Read(ref done) && !ct.IsCancellationRequested && clock.ElapsedMilliseconds < budgetMs;
        bool Current()
        {
            if (!Open()) return false;
            if (!current()) Volatile.Write(ref done,true); // Returning focus cannot revive this request.
            return Open();
        }

        void Probe()
        {
            bool completed = false;
            try
            {
                if (!Current()) return;
                request(surface.Root, Current);
                if (surface.Renderer != 0 && Current()) request(surface.Renderer, Current);
                if (!Current()) return;
                // Chromium builds the accessible tree asynchronously. Allow one
                // short settling interval before the caller reacquires its root.
                if (settleMs > 0) Thread.Sleep(settleMs);
                completed = Current();
            }
            finally
            {
                lock (gate)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        if (recent.Count == 8) recent.Dequeue();
                        recent.Enqueue((surface,Environment.TickCount64 + (completed ? 10_000 : 1_000)));
                    }
                    busy = false;
                }
            }
        }

        try
        {
            // A synchronous COM call must not occupy the last pool thread. A
            // timed wait also works when no pool thread can service a timer.
            Task worker;
            using (ExecutionContext.SuppressFlow())
                worker = Task.Factory.StartNew(Probe,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            worker.Wait(Math.Max(0,budgetMs - (int)clock.ElapsedMilliseconds),ct);
        }
        finally { Volatile.Write(ref done,true); }
        ct.ThrowIfCancellationRequested();
        return true;
    }
}
