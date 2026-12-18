using System.Diagnostics;
using System.Security.Cryptography;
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
        WorkArea(check);
        await Dispatch(check);
    }

    static void WorkArea(Action<bool,string> check)
    {
        const long revision=12;
        long now=Stopwatch.Frequency;
        var timeline=new ScreenTimeline(()=>now);
        var plan=new DesktopPlan([new(DesktopAction.Fill,"Draft")]);
        var total=SHA256.HashData("Total 87"u8);
        var changed=SHA256.HashData("Total 88"u8);
        // Two pixels stand for a digit in the working area and a clock
        // elsewhere on the display. The timestamps are deterministic.
        ScreenTimeline.Observation Sample(byte clock,byte[]? proof,byte digit=7,long owner=revision) =>
            timeline.Observe(owner,++now,[digit,0,0,255,clock,0,0,255],2,1,workArea:proof)!;
        void Send(byte clock,byte[]? proof) => Sample(clock,proof).Publish(++now,true);
        LiveIntent Begin() => new(timeline,revision,null,()=>now);
        LiveIntent Seal()
        {
            var intent=Begin();
            intent.Seal();
            return intent;
        }

        var pending=Sample(1,total);
        var early=Seal();
        pending.Publish(++now,true);
        check(!early.WorkAreaCurrent(revision) && early.Progress.Frame==null,
            "a write completing after speech cannot supply its missing work-area proof");
        var first=timeline.Latest!;
        var stable=Begin();
        check(!stable.WorkAreaCurrent(revision),"work-area evidence requires a sealed utterance");
        var clockChange=Sample(2,total.ToArray());
        stable.Seal();
        check(stable.Ready(plan,revision)==FrameCheck.Review && stable.WorkAreaCurrent(revision) &&
            stable.Progress.Frame?.Sequence==first.Sequence && !stable.WorkAreaCurrent(revision+1),
            "a clock change at speech end preserves only the original frame's work area");
        clockChange.Publish(++now,true);
        check(stable.Check(revision)==FrameCheck.Review && stable.WorkAreaCurrent(revision) &&
            stable.Progress.Frame?.Sequence==first.Sequence,
            "a new desktop upload cannot upgrade the sealed full-screen review");
        stable.Cancel();
        check(!stable.WorkAreaCurrent(revision),"cancellation retires a matching work area");

        foreach(bool upload in new[]{false,true})
        {
            Send(3,total);
            var intent=Seal();
            check(intent.Ready(plan,revision)==FrameCheck.Current && intent.WorkAreaCurrent(revision),
                "a current display can also have an independent work-area proof");
            var edit=Sample(3,changed,8);
            check(!intent.WorkAreaCurrent(revision),"one changed digit revokes the work area before upload");
            if(upload) edit.Publish(++now,true);
            var restored=Sample(3,total);
            if(upload) restored.Publish(++now,true);
            check(!intent.WorkAreaCurrent(revision) && intent.Check(revision)==FrameCheck.Review &&
                Seal().WorkAreaCurrent(revision)==upload,
                $"a restored digit needs a new emitted frame and a new utterance (uploaded={upload})");
        }

        foreach(var invalid in new byte[]?[]{null,new byte[31],new byte[33]})
        {
            Send(4,invalid);
            Sample(4,total);
            var unbound=Seal();
            check(unbound.Check(revision)==FrameCheck.Current && !unbound.WorkAreaCurrent(revision),
                "an emitted frame without a SHA-256 work-area digest cannot borrow a local proof");
            Send(4,total);
            var during=Seal();
            Sample(4,invalid);
            var missing=Seal();
            check(!during.WorkAreaCurrent(revision) && !missing.WorkAreaCurrent(revision),
                "both the speech boundary and the current observation need a valid digest");
            Send(4,total);
            missing.Seal();
            check(!missing.WorkAreaCurrent(revision),"a missing boundary digest cannot be backfilled");
        }

        Send(5,total);
        var stale=Seal();
        now+=3*Stopwatch.Frequency;
        var staleBoundary=Seal();
        check(!stale.WorkAreaCurrent(revision),"a stale local sample cannot authorize the current work area");
        Send(5,total);
        check(!staleBoundary.WorkAreaCurrent(revision),"a late upload cannot refresh stale speech evidence");
        var expired=Seal();
        now+=13*Stopwatch.Frequency;
        Send(5,total);
        check(!expired.WorkAreaCurrent(revision),"a fresh digest cannot extend the utterance deadline");

        var delayed=Sample(6,changed,8);
        Send(6,total);
        var current=Seal();
        delayed.Publish(++now,true);
        check(timeline.Observe(revision,delayed.Started,[8],workArea:changed)==null &&
            current.WorkAreaCurrent(revision),"out-of-order captures and completions cannot replace a fresh proof");
        Sample(6,total).Publish(++now,false);
        check(!Seal().WorkAreaCurrent(revision),"a revoked upload cannot supply a matching work area");
        Send(6,total);
        var equalTick=Seal();
        long same=timeline.Latest!.CaptureStarted;
        timeline.Observe(revision,same,[8],workArea:changed);
        timeline.Observe(revision,same,[7,0,0,255,6,0,0,255],2,1,workArea:total);
        check(!equalTick.WorkAreaCurrent(revision),"a clock tick shared by multiple captures cannot hide an excursion");
        Send(6,total);
        var oldOwner=Seal();
        Sample(6,total,owner:revision+1).Publish(++now,true);
        check(!oldOwner.WorkAreaCurrent(revision) && !oldOwner.WorkAreaCurrent(revision+1),
            "identical pixels cannot move work-area authority across a screen revision");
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
