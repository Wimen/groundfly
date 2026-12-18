using System.Diagnostics;
using Groundfly.Core;
using Groundfly.Windows;

static class LiveIntentTests
{
    internal static async Task Run(Action<bool,string> check)
    {
        var plan = new DesktopPlan([new(DesktopAction.Fill,"Draft"),new(DesktopAction.Check,"Agenda")]);
        long tick = Stopwatch.Frequency;
        var age = new ScreenTimeline(() => tick);
        age.Observe(1,tick,[8])!.Publish(tick += Stopwatch.Frequency / 4,true);
        tick = 4 * Stopwatch.Frequency;
        age.Observe(1,tick,[8]);
        var timing = new LiveIntent(age,1,null,()=>tick);
        timing.Seal();
        check(timing.Progress.CaptureToReady == null, "partial speech has no ready timestamp");
        tick = 5 * Stopwatch.Frequency;
        timing.Ready(plan,1);
        tick = 6 * Stopwatch.Frequency;
        var located = timing.Locate(1,1);
        timing.Complete();
        check(timing.Progress.CaptureToReady == TimeSpan.FromSeconds(4) &&
            timing.Progress.VerifiedToReady == TimeSpan.FromSeconds(1) &&
            located.CaptureToLocation == TimeSpan.FromSeconds(5),
            "capture age and latest verification age remain distinct after lookup and completion");
        long now = Stopwatch.Frequency;
        long revision = 12;
        var frames = new ScreenTimeline(()=>now);
        List<IntentProgress> events = [];
        LiveIntent Begin() => new(frames,revision,events.Add,()=>now);
        void Upload(byte pixel) => frames.Observe(revision,++now,[pixel])!.Publish(++now,true);

        Upload(42);
        var a = Begin();
        a.Delta();
        a.Delta();
        bool blocked = false;
        try { a.Locate(1,revision); } catch (InvalidOperationException) { blocked = true; }
        check(blocked && a.Progress.Stage == IntentStage.Delta && a.Progress.Updates == 2,
            "partial words and tool hints cannot bind or dispatch a desktop step");
        a.Seal();
        var original = frames.Latest!;
        check(a.Ready(plan,revision) == FrameCheck.Current &&
            events.Select(e=>e.Stage).SequenceEqual([IntentStage.Begin,IntentStage.Delta,IntentStage.Delta,IntentStage.Ready]) &&
            events.All(e=>e.Id == a.Progress.Id), "begin, changing intent and ready share one client ID");
        var first = a.Locate(1,revision);
        ++now;
        var second = a.Locate(2,revision+2);
        check(first.Frame == original && first.Frame == second.Frame && first.LocatedAt < second.LocatedAt &&
            first.LocalRevision != second.LocalRevision && second.Step == 2,
            "two-step action retains its original upload and each local lookup revision");
        a.Cancel();
        a.Cancel();
        a.Delta();
        a.Complete();
        check(events.Count == 5 && a.Stage == IntentStage.Cancelled && a.Ready(plan,revision) == FrameCheck.Stale,
            "cancellation is terminal and cannot be superseded by late arguments or completion");

        var b = Begin();
        b.Seal();
        Upload(7);
        b.Seal();
        check(b.Ready(plan,revision) == FrameCheck.Review && b.Locate(1,revision).Frame == original,
            "a later image cannot silently replace the image at speech commit");
        b.Complete();
        b.Cancel();
        check(b.Stage == IntentStage.Completed && b.Progress.Id != a.Progress.Id,
            "a completed turn remains complete when the user speaks again");

        var c = Begin();
        c.Seal();
        revision += 2;
        Upload(7);
        check(c.Ready(plan,revision) == FrameCheck.Stale && c.Stage == IntentStage.Cancelled,
            "switching away and back invalidates an old instruction even with identical pixels");
        revision++;
        var early = Begin();
        early.Seal();
        Upload(7);
        check(early.Ready(plan,revision)==FrameCheck.Stale, "re-observation cannot retroactively authorize an old turn");
        var fresh = Begin();
        fresh.Seal();
        check(fresh.Ready(plan,revision)==FrameCheck.Current, "a new request after the fresh observation can proceed");
        var noEnd = Begin();
        check(noEnd.Ready(plan,revision)==FrameCheck.Stale, "uncommitted speech cannot start a plan");
        var slow = Begin();
        slow.Seal();
        now += 13 * Stopwatch.Frequency;
        frames.Observe(revision,now,[7]);
        check(slow.Ready(plan,revision)==FrameCheck.Stale,"a very late reply expires even on an unchanged screen");
        var repeat = Begin();
        repeat.Seal();
        check(repeat.Ready(plan,revision)==FrameCheck.Current &&
            repeat.Progress.Frame!.VerifiedAt > repeat.Progress.Frame.Sent,"fresh local re-observation supports idle screens");
        now += 3*Stopwatch.Frequency;
        var stalled = Begin();
        stalled.Seal();
        check(stalled.Ready(plan,revision)==FrameCheck.Stale,"a stalled camera cannot lend its old image to a new request");
        var boundary = ++now;
        var justLate = new ScreenTimeline(()=>now);
        justLate.Observe(1,boundary-1,[1])!.Publish(++now,true);
        check(justLate.AtBoundary(1,boundary) == (null,false) &&
            justLate.AtBoundary(1,now).Exact,
            "a concurrent first write completed one tick after the speech boundary cannot supply a frame");
        var atEnd = justLate.AtBoundary(1,now).Frame;
        justLate.Observe(1,++now,[2]);
        check(justLate.AtBoundary(1,now) == (atEnd,false),
            "a changed, unsent observation keeps the older frame for manual review only");
        var racing = new LiveIntent(justLate,1,null,() =>
        {
            var when = now;
            justLate.Observe(1,++now,[3])!.Publish(++now,true);
            return when;
        });
        racing.Seal();
        check(racing.Progress.Frame == null && racing.Ready(plan,1) == FrameCheck.Stale,
            "a send completed between sealing and taking the timeline lock cannot bind the old voice request");

        // A control disappears briefly while a sealed proposal is in
        // flight. The same window stays active and its exact pixels return.
        // Exercise both a local-only excursion and a visible, uploaded one.
        foreach (bool sent in new[] { false, true })
        {
            Upload(42);
            var delayed = Begin();
            delayed.Seal();
            var held = delayed.Progress.Frame!;
            var missing = frames.Observe(revision,++now,[17])!;
            if (sent) missing.Publish(++now,true);
            var back = frames.Observe(revision,++now,[42])!;
            if (sent) back.Publish(++now,true);
            check(frames.SameImage(held,revision) && !frames.IsCurrent(held,revision) &&
                delayed.Ready(plan,revision)==FrameCheck.Review && delayed.Check(revision)==FrameCheck.Review,
                $"a returned screen cannot reinstate an automatic action after a transient change (uploaded={sent})");
            delayed.Cancel();
            var current = Begin();
            current.Seal();
            check(current.Ready(plan,revision)==FrameCheck.Current,
                $"a fresh request can use the newly observed screen after an excursion (uploaded={sent})");
            current.Complete();
        }
        await Dispatch(check);
    }

    static async Task Dispatch(Action<bool,string> check)
    {
        using var limit = new CancellationTokenSource(5000);
        var ct = limit.Token;
        var gate = new DesktopDispatch();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var proceed = new ManualResetEventSlim();
        int calls = 0;
        Applied Write(DesktopDispatch.Ticket ticket)
        {
            ticket.Claim();
            Interlocked.Increment(ref calls);
            return new(Outcome.Done,"verified");
        }
        long before = gate.ScreenRevision;
        var pending = gate.RunAsync(ticket =>
        {
            waiting.TrySetResult();
            proceed.Wait(ct);
            return Write(ticket);
        },ct,expectedRevision:before);
        await waiting.Task.WaitAsync(ct);
        gate.InvalidateScreen();
        gate.InvalidateScreen();
        proceed.Set();
        bool cancelled = false;
        try { await pending; } catch (OperationCanceledException) { cancelled = true; }
        check(cancelled && calls == 0 && !gate.Busy && gate.ScreenRevision == before+2,
            "a takeover while the Windows provider is resolving its control blocks the final native claim");
        var newer = gate.ScreenRevision;
        var receipt = await gate.RunAsync(Write,ct,expectedRevision:newer);
        check(calls == 1 && receipt.Outcome == Outcome.Done && gate.ScreenRevision == newer+2,
            "a fresh Windows dispatch advances the frame revision at issue and readback");
        cancelled = false;
        try { await gate.RunAsync(Write,ct,expectedRevision:newer); } catch (OperationCanceledException) { cancelled = true; }
        check(cancelled && calls == 1,"an old preview cannot issue the same Windows operation twice");
    }
}
