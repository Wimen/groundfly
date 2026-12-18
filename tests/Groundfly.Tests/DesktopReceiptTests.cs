using Groundfly.Core;
using Groundfly.Windows;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;

static partial class ConversationTests
{
    static async Task DesktopReceipts(Action<bool,string> check)
    {
        ReceiptIdentity(check);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = limit.Token;
        foreach (var scenario in new[] { "completed", "partial", "partial uncertain", "pending", "missing", "stale", "replaced", "late cancel" })
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var release = new ManualResetEventSlim();
            var skippable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var skip = Channel.CreateUnbounded<bool>();
            var replies = new ConcurrentQueue<QwenReply>();
            var dispatch = new DesktopDispatch();
            var timeline = new ScreenTimeline();
            var peer = scenario == "completed" ? new TrackPeer() : null;
            var wire = peer?.Events ?? new Script();
            IRealtimeWire connection = peer is not null ? peer : wire;
            LiveIntent? active = null;
            int calls = 0;
            var capture = Source(wire,_=>{}) with
            {
                Timeline = timeline,
                UtteranceStarted = () => active = new(timeline,0),
                InputCommitted = () => active!.Seal(),
                CurrentIntent = () => active,
                Interrupt = () => { active?.Cancel(); active = null; },
                CompleteEditsLocally = true,
                ReplyCompleted = replies.Enqueue,
                NextSkip = token => skip.Reader.ReadAsync(token).AsTask(),
                Phase = phase =>
                {
                    if (phase != VoicePhase.Thinking) return;
                    if (scenario == "replaced")
                    {
                        active = new(timeline,0);
                        active.Seal();
                    }
                    if (scenario == "completed")
                    {
                        long t = Stopwatch.GetTimestamp();
                        timeline.Observe(0,t,[1,2,3])!.Publish(Stopwatch.GetTimestamp(),true);
                    }
                }
            };

            // Use the shipping Windows dispatch gate and its actual claim /
            // cancellation order with a deterministic provider and no OS input.
            async Task<Outcome> Execute(DesktopPlan plan,CancellationToken token)
            {
                ++calls;
                var turn = active!;
                if (turn.Ready(plan,scenario == "stale" ? 1 : 0) == FrameCheck.Stale) return Outcome.Stopped;
                var evidence = turn.Locate(1,dispatch.ScreenRevision);
                var readback = await dispatch.RunAsync(ticket =>
                {
                    ticket.Claim();
                    if (scenario == "pending") release.Wait(ct);
                    return new Applied(Outcome.Done,"private result");
                },token,onClaim:() =>
                {
                    turn.Dispatched(evidence);
                    if (scenario == "pending") skippable.TrySetResult();
                },expectedRevision:evidence.LocalRevision);
                if (scenario == "missing") return Outcome.Done;
                turn.ReadBack(readback.Outcome);
                if (scenario == "pending") return readback.Outcome;
                if (scenario == "late cancel")
                {
                    skippable.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite,token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    return Outcome.Done;
                }
                turn.Locate(2,dispatch.ScreenRevision);
                if (scenario == "partial")
                {
                    skippable.TrySetResult();
                    await Task.Delay(Timeout.Infinite,token);
                }
                if (scenario == "partial uncertain") return Outcome.Unverified;
                turn.AlreadySatisfied(2);
                turn.Complete();
                return Outcome.Done;
            }

            var run = new QwenTurn(connection).ConverseDesktopAsync(capture,Execute,stop.Token);
            try
            {
                wire.Open();
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitUntil(() => timeline.Latest != null,ct);
                wire.Begin("speech");
                wire.End("speech");
                string args = scenario switch
                {
                    "completed" => """{"steps":[{"action":"type","target":"Private","value":"secret"},{"action":"check","value":"private target"},{"action":"explain","value":"private explanation"}]}""",
                    "partial" or "partial uncertain" => BothFields,
                    _ => """{"steps":[{"action":"type","target":"Private","value":"secret"}]}"""
                };
                Proposal(wire,"request",args:args);
                if (scenario is "pending" or "partial" or "late cancel")
                {
                    await skippable.Task.WaitAsync(ct);
                    skip.Writer.TryWrite(true);
                }
                await wire.WaitFor("conversation.item.create",1,ct);
                release.Set();
                await wire.WaitUntil(() => !dispatch.Busy,ct);
                // Drain a duplicate final after a late worker completion.
                Proposal(wire,"request",args:args);
                wire.Begin("sentinel");
                wire.End("sentinel");
                wire.Text("next","ready");
                await wire.WaitUntil(() => replies.Contains(QwenReply.Explanation),ct);

                var details = wire.Reports.Single();
                int Count(string name) => details.GetProperty(name).GetInt32();
                bool Flag(string name) => details.GetProperty(name).GetBoolean();
                bool bound = scenario is not ("replaced" or "stale");
                bool partial = scenario is "partial" or "partial uncertain";
                bool verified = partial || scenario is "completed" or "late cancel";
                string outcome = scenario switch
                {
                    "completed" or "late cancel" => "Done",
                    "missing" or "pending" or "partial uncertain" => "Unverified",
                    _ => "Stopped"
                };
                check(wire.Receipts.SequenceEqual([outcome]) && calls == (scenario == "replaced" ? 0 : 1) &&
                    Count("expected") == (scenario == "completed" || partial ? 2 : 1) &&
                    Count("dispatched") == (bound ? 1 : 0) && Count("applied") == (verified ? 1 : 0) &&
                    Count("already_satisfied") == (scenario == "completed" ? 1 : 0) &&
                    Flag("partial") == partial &&
                    Flag("cancelled") == (scenario is "partial" or "pending" or "stale" or "replaced") &&
                    Flag("uncertain") == (scenario is "pending" or "missing" or "partial uncertain") &&
                    details.TryGetProperty("local_frame_sequence",out var frame) == bound && (!bound || frame.GetInt32() == 1) &&
                    wire.LocalResults.SequenceEqual([scenario == "completed"]),
                    $"one receipt distinguishes proposed, issued and verified changes ({scenario})");
                check(details.EnumerateObject().Count() == 8 + (bound ? 1 : 0) + (scenario == "completed" ? 1 : 0) &&
                    !wire.Sent.Contains("response.create"),
                    $"only outcome and bounded numeric or boolean evidence leave the client ({scenario})");
            }
            finally
            {
                release.Set();
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }

    static void ReceiptIdentity(Action<bool,string> check)
    {
        long now = 10;
        var frames = new ScreenTimeline(() => now);
        frames.Observe(1,++now,[2])!.Publish(++now,true);
        var plan = new DesktopPlan([new(DesktopAction.Fill,"secret")]);
        LiveIntent Begin()
        {
            var intent = new LiveIntent(frames,1,null,()=>++now);
            intent.Seal();
            return intent;
        }
        foreach (var excluded in new[] { DesktopAction.Explain, DesktopAction.Point, DesktopAction.ScreenNote,
            DesktopAction.Annotation, DesktopAction.Collaborate, DesktopAction.TextSize })
            check(Begin().Track(new([new(excluded,"value")])) == null,
                $"a {excluded} proposal cannot manufacture an ordinary edit receipt");
        var turn = Begin();
        var progress = turn.Track(plan)!;
        turn.Ready(plan,1);
        var old = turn.Locate(1,1);
        var current = turn.Locate(1,1);
        turn.Dispatched(old);
        turn.Dispatched(current with { IntentId = current.IntentId+1 });
        turn.Dispatched(current with { LocalRevision = 4 });
        turn.Dispatched(current with { Frame = current.Frame with { Sequence = 22 } });
        turn.ReadBack(Outcome.Done);
        check(progress.Close(Outcome.Stopped,true) is { Dispatched:0, Applied:0, LocalFrameSequence:1 },
            "a stale lookup, turn, revision or frame cannot claim the current action");
        var next = Begin();
        var repeated = next.Track(plan)!;
        next.Ready(plan,1);
        var evidence = next.Locate(1,1);
        next.Dispatched(evidence);
        next.Dispatched(evidence);
        next.ReadBack(Outcome.Unverified);
        next.ReadBack(Outcome.Done);
        next.AlreadySatisfied(1);
        check(repeated.Close(Outcome.Done,false) is { Dispatched:1, Applied:0, AlreadySatisfied:0, Uncertain:true },
            "a duplicate claim or readback cannot convert an uncertain dispatch into observed success");
    }
}
