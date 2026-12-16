using Groundfly.Core;
using Groundfly.Windows;

static class DesktopDispatchTests
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = deadline.Token;
        var dispatch = new DesktopDispatch();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        int writes = 0;
        Applied Write(DesktopDispatch.Ticket step)
        {
            step.Claim();
            Interlocked.Increment(ref writes);
            return new(Outcome.Done,"verified");
        }

        // Leave a provider lookup blocked across revocation and a new dispatch.
        var stale = dispatch.RunAsync(step =>
        {
            read.SetResult();
            resume.Wait(ct);
            try { return Write(step); }
            finally { retired.SetResult(); }
        },ct);
        await read.Task.WaitAsync(ct);
        dispatch.Revoke();
        try
        {
            await stale.WaitAsync(ct);
            throw new InvalidOperationException("An unissued action escaped revocation");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        if (dispatch.Busy || writes != 0) throw new InvalidOperationException("Cancelled lookup retained dispatch");

        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var newBar = new object();
        var issued = dispatch.RunAsync(step =>
        {
            var result = Write(step);
            sent.SetResult();
            release.Wait(ct);
            return result;
        },cancel.Token,newBar);
        try
        {
            await sent.Task.WaitAsync(ct);
            dispatch.Revoke(new object());
            if (issued.IsCompleted || !dispatch.Busy)
                throw new InvalidOperationException("Closing a former bar cancelled the current one");
            resume.Set();
            await retired.Task.WaitAsync(ct);
            cancel.Cancel();
            var unknown = await issued.WaitAsync(ct);
            if (unknown.Outcome != Outcome.Unverified || unknown.CanReview || !dispatch.Busy || writes != 1)
                throw new InvalidOperationException("Lost receipt while provider was blocked");
            bool blocked = false;
            try { await dispatch.RunAsync(Write,ct); }
            catch (InvalidOperationException) { blocked = true; }
            if (!blocked || writes != 1) throw new InvalidOperationException("Overlapping provider calls");
        }
        finally { release.Set(); }
        while (dispatch.Busy) await Task.Delay(5,ct);
        if ((await issued).Outcome != Outcome.Unverified) throw new InvalidOperationException("Late result replaced a receipt");

        bool rejected = false;
        try { await dispatch.RunAsync(_ => throw new InvalidOperationException("Target moved"),ct); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected || dispatch.Busy || writes != 1)
            throw new InvalidOperationException("A failed identity check was treated as a write");

        var failed = await dispatch.RunAsync(step =>
        {
            Write(step);
            throw new InvalidOperationException("Provider disconnected");
        },ct);
        if (failed.Outcome != Outcome.Unverified || writes != 2)
            throw new InvalidOperationException("Provider failure lost an issued action");

        using var completed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var verified = dispatch.RunAsync(Write,completed.Token);
        await verified.WaitAsync(ct);
        completed.Cancel();
        dispatch.Revoke();
        if ((await verified).Outcome != Outcome.Done || dispatch.Busy || writes != 3)
            throw new InvalidOperationException("Cancellation erased a verified readback");
        Console.WriteLine("PASS / desktop dispatch revoked before issue, blocked provider, late result and verified receipt");
    }
}
