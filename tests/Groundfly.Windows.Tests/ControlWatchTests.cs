using System.Diagnostics;
using System.IO;
using Groundfly.Core;
using Groundfly.Windows;

internal static class ControlWatchTests
{
    internal static async Task Run()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ControlWatchTests).Assembly.Location);
        start.ArgumentList.Add("--controls-fixture");
        foreach (var name in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            start.Environment.Remove(name);
        using var child = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = limit.Token;
        async Task<nint> Change(string? command = null)
        {
            if (command != null) await child.StandardInput.WriteLineAsync(command);
            var state = (await child.StandardOutput.ReadLineAsync(ct))?.Split(' ');
            if (state is not [_, _, "0"]) throw new InvalidOperationException("Watcher issued an action or fixture exited");
            return (nint)long.Parse(state[0]);
        }
        try
        {
            var target = new DesktopTarget(await Change());
            if (target.Pid != child.Id) throw new InvalidOperationException("Unexpected watcher target");
            using var watch = new ControlWatch(target);
            if (!watch.Registered) throw new InvalidOperationException("Missing window hooks");
            var version = watch.Version;
            await Change("shift");
            if (!await watch.WaitAsync(version, 1200, ct))
                throw new InvalidOperationException("Missed a window move between snapshot and wait");

            // Disposing a registration must release its waiter, and a second
            // registration must still observe a real event on the same HWND.
            using var witness = new ControlWatch(target);
            version = watch.Version;
            var witnessVersion = witness.Version;
            var waiting = watch.WaitAsync(version, 1000, ct);
            watch.Dispose();
            if (watch.Registered || await waiting) throw new InvalidOperationException("Watcher disposal failed");
            await Change("shift");
            if (!await witness.WaitAsync(witnessVersion, 1200, ct) || watch.Version != version)
                throw new InvalidOperationException("Watcher remained active after removal");

            // A background surface never installs hooks on the desktop root.
            using var fallback = new ControlWatch(DesktopTarget.ForDesktop(0));
            var timer = fallback.WaitAsync(fallback.Version, 55, ct);
            if (fallback.Registered || timer.IsCompleted || await timer)
                throw new InvalidOperationException("Expected an event-free bounded timer");
            Console.WriteLine("PASS / window change, unregister, independent subscriptions and timed wake-up");

            var button = new DesktopCommand(DesktopAction.Click, "Popup action");
            // The child acknowledges WPF layout before the cross-process
            // automation provider has necessarily published its peers.
            await Task.Run(() => ControlSnapshotTests.Published(target, "action", ct), ct).WaitAsync(ct);
            var crowded = Stopwatch.StartNew();
            int baseline = await ControlWatch.WaitForStableAsync(target, button, ct);
            if (baseline < 2) throw new InvalidOperationException("Missing stable control in crowded window");
            Console.WriteLine($"PASS / crowded control stable, {baseline} queries, {crowded.ElapsedMilliseconds} ms");

            // Two successful queries are necessary after reopening. A fixed
            // delay could let the first cold query see the already open menu.
            await Change("watch-close");
            var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = ControlWatch.WaitForStableAsync(target, button, ct,
                sampled: found => { if (!found) hidden.TrySetResult(); });
            await Task.WhenAny(hidden.Task, pending);
            if (pending.IsCompleted)
            {
                await pending;
                throw new InvalidOperationException("Hidden control reported as stable");
            }
            var elapsed = Stopwatch.StartNew();
            await Change("open");
            int attempts = await pending;
            if (attempts < 3) throw new InvalidOperationException("Missing hidden or fresh target observations");
            Console.WriteLine($"PASS / fresh control after menu reopen, {attempts} queries, {elapsed.ElapsedMilliseconds} ms");
            if (await ControlWatch.WaitForStableAsync(target, new(DesktopAction.Explain, "Review"), ct) != 0 ||
                await ControlWatch.WaitForStableAsync(target, new(DesktopAction.Key, "ctrl+f"), ct) < 2)
                throw new InvalidOperationException("Unexpected focus or explanation handling");

            await Change("close");
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cancel.CancelAfter(70);
            try
            {
                await ControlWatch.WaitForStableAsync(target, button, cancel.Token);
                throw new InvalidOperationException("Cancellation did not stop the wait");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && !ct.IsCancellationRequested) { }
            bool expired = false;
            try { await ControlWatch.WaitForStableAsync(target, button, ct); }
            catch (InvalidOperationException) { expired = true; }
            if (!expired) throw new InvalidOperationException("No bound on unresolved control");
            await Change("open"); // Also checks the fixture's click counter.
            Console.WriteLine("PASS / stable keyboard focus, cancellation, missing control failed closed and zero dispatches");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }
}
