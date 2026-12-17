using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;

static class DesktopDispatchTests
{
    static void VerifyCheckbox()
    {
        var rect = new Rect(2,2,100,60);
        var scope = new ControlScope(42,3,99,false,rect,rect,96);
        var old = new DesktopMatch(new(DesktopAction.Check,"Gridlines"),rect,rect,[4,5],
            Mechanism.Toggle, ToggleState.Off, IsCheckbox:true) { Scope=scope };
        var changed = old with { Checked = ToggleState.On };
        int issued = 0, lookups = 0;
        Applied Check(DesktopMatch fresh, bool unavailable = true, bool replaced = false)
        {
            int count = issued;
            var result = ToggleReceipt.AfterClaim(old, () =>
            {
                issued++;
                if (unavailable) throw new ElementNotAvailableException();
            }, () => throw new System.Runtime.InteropServices.COMException(),
            () => { lookups++; return fresh; }, () => !replaced, CancellationToken.None);
            if (issued != count + 1) throw new InvalidOperationException("Repeated a toggle");
            return result;
        }
        if (Check(changed).Outcome != Outcome.Done || Check(changed,false).Outcome != Outcome.Done ||
            lookups != 2 || Check(changed,replaced:true).Outcome != Outcome.Unverified || lookups != 2)
            throw new InvalidOperationException("Provider failure lost a checkbox or followed a new window");
        foreach (var other in new[] { changed with { Id = [9] }, changed with { Bounds = Rect.Empty },
            changed with { Scope = scope with { ProcessStart = 100 } }, changed with { Scope = null }, old })
            if (Check(other).Outcome != Outcome.Unverified) throw new InvalidOperationException("Accepted a changed control");
        using var cancelled = new CancellationTokenSource();
        var interrupted = ToggleReceipt.AfterClaim(old, cancelled.Cancel, () => ToggleState.On, () => changed,
            () => true,cancelled.Token);
        if (interrupted != Applied.Unknown) throw new InvalidOperationException("Cancellation allowed late verification");
        Console.WriteLine("PASS / checkbox readback after a provider failure, changed identity rejected, no second toggle");
    }

    static async Task CheckSlowLookup()
    {
        using var limit = new CancellationTokenSource();
        var rect = new Rect(2,2,100,60);
        var match = new DesktopMatch(new(DesktopAction.Check,"Gridlines"),rect,rect,[4,5],
            Mechanism.Toggle, ToggleState.Off, IsCheckbox:true);
        var read = new TaskCompletionSource<DesktopMatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = DesktopBar.AwaitLookup(read.Task,limit.Token);
        limit.Cancel();
        read.SetResult(match);
        // Also test completion before an already-cancelled WaitAsync. A
        // result in that order used to outlive its five-second budget.
        foreach (var task in new[]{waiting,DesktopBar.AwaitLookup(read.Task,limit.Token)})
        {
            try
            {
                await task;
                throw new InvalidOperationException("Expired editor preview");
            }
            catch (DesktopBar.LookupTimeout error) when (error.Message.Contains("未执行")) { }
        }
        try
        {
            await DesktopBar.AwaitLookup(read.Task,limit.Token,limit.Token);
            throw new InvalidOperationException("Cancelled session produced a control");
        }
        catch (OperationCanceledException) { }
        if (await DesktopBar.AwaitLookup(read.Task,CancellationToken.None) != match)
            throw new InvalidOperationException("Fresh control lost");
        Console.WriteLine("PASS / late and expired lookups cannot preview, session cancellation wins over timeout");
    }

    static async Task CheckPreviewInput(CancellationToken ct)
    {
        var dispatch = new DesktopDispatch();
        uint? now = 5;
        var input = new DesktopDispatch.PreviewInput(5, () => now);
        int claims = 0, writes = 0;
        Applied Write(DesktopDispatch.Ticket ticket)
        {
            ticket.Claim();
            writes++;
            return new(Outcome.Done,"verified");
        }

        foreach (var late in new uint?[] { 6, 0, null })
        {
            now = 5;
            using var resume = new ManualResetEventSlim();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = dispatch.RunAsync(ticket =>
            {
                if (!ticket.InputCurrent) throw new InvalidOperationException("Missing initial input");
                started.SetResult();
                resume.Wait(ct); // A slow UIA lookup spans a key or wheel gesture.
                return Write(ticket);
            }, ct, onClaim: () => claims++, expectedRevision:0, previewInput:input);
            await started.Task.WaitAsync(ct);
            now = late;
            resume.Set();
            try
            {
                await pending.WaitAsync(ct);
                throw new InvalidOperationException("Input changed during lookup");
            }
            catch (DesktopDispatch.InputChanged) { }
            if (dispatch.Busy || claims != 0 || writes != 0 || dispatch.ScreenRevision != 0)
                throw new InvalidOperationException("Takeover allowed a dispatch");
        }

        now = 5;
        try
        {
            await dispatch.RunAsync(Write,ct,expectedRevision:1,previewInput:input);
            throw new InvalidOperationException("Matching input authorized the wrong screen revision");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        if (writes != 0 || dispatch.Busy || dispatch.ScreenRevision != 0)
            throw new InvalidOperationException("Stale revision claimed a current preview");

        // A manual confirmation must not inherit the last preview's stamp.
        now = null;
        if ((await dispatch.RunAsync(Write,ct)).Outcome != Outcome.Done || writes != 1)
            throw new InvalidOperationException("Stale guard prevented a manual confirmation");
        now = 5;
        if ((await dispatch.RunAsync(Write,ct,expectedRevision:2,previewInput:input)).Outcome != Outcome.Done || writes != 2)
            throw new InvalidOperationException("Unchanged live preview did not run");

        // Some providers block again after Claim. Preserve uncertainty if the
        // caller has already been notified and never start a second write.
        var interrupted = await dispatch.RunAsync(ticket =>
        {
            ticket.Claim();
            ticket.CheckInput();
            now = 6;
            ticket.CheckInput();
            writes++;
            return new(Outcome.Done,"unexpected");
        },ct,previewInput:input);
        if (interrupted != Applied.Unknown || writes != 2 || dispatch.Busy || dispatch.ScreenRevision != 6)
            throw new InvalidOperationException("Takeover after claim lost an uncertain receipt");
        Console.WriteLine("PASS / input changed or missing during lookup, safe late stop, fresh manual and automatic writes");
    }

    internal static async Task Run()
    {
        await CheckSlowLookup();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = deadline.Token;
        await CheckPreviewInput(ct);
        var dispatch = new DesktopDispatch();
        void AssertRevision(long revision)
        {
            if (dispatch.ScreenRevision != revision)
                throw new InvalidOperationException($"Screen revision {dispatch.ScreenRevision}, expected {revision}");
        }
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

        AssertRevision(0);
        if (dispatch.ReadingBack(new object())) throw new InvalidOperationException("Revoked lookup still active");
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
            AssertRevision(1);
            if (!dispatch.ReadingBack(newBar) || dispatch.ReadingBack(new object()))
                throw new InvalidOperationException("Readback not bound to the issuing bar");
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

        AssertRevision(2);
        if (dispatch.ReadingBack(newBar)) throw new InvalidOperationException("Late provider kept readback active");
        bool rejected = false;
        try { await dispatch.RunAsync(_ => throw new InvalidOperationException("Target moved"),ct); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected || dispatch.Busy || writes != 1)
            throw new InvalidOperationException("A failed identity check was treated as a write");

        AssertRevision(2);
        var failed = await dispatch.RunAsync(step =>
        {
            Write(step);
            throw new InvalidOperationException("Provider disconnected");
        },ct);
        if (failed.Outcome != Outcome.Unverified || writes != 2)
            throw new InvalidOperationException("Provider failure lost an issued action");

        AssertRevision(4);
        using var completed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var verified = dispatch.RunAsync(Write,completed.Token);
        await verified.WaitAsync(ct);
        completed.Cancel();
        dispatch.Revoke();
        if ((await verified).Outcome != Outcome.Done || dispatch.Busy || writes != 3)
            throw new InvalidOperationException("Cancellation erased a verified readback");
        AssertRevision(6);
        VerifyCheckbox();
        Console.WriteLine("PASS / desktop dispatch revoked before issue, blocked provider, late result and verified receipt");
    }
}
