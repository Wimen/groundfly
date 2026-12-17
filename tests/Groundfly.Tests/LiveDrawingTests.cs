using System.Collections.Concurrent;
using Groundfly.Core;

// Synthetic protocol events use the same function arguments on both adapters.
static class DrawingTurns
{
    internal static readonly string[] Steps = [
        """{"action":"screen_note","value":"听得见"}""",
        """{"action":"annotation","value":"larger"}""",
        """{"action":"annotation","value":"red"}""",
        """{"action":"annotation","value":"text","text":"Ready"}""",
        """{"action":"annotation","value":"top_right"}""",
        """{"action":"annotation","value":"clear"}""",
        """{"action":"point","value":"Preview","shape":"arrow"},{"action":"point","value":"Title"}""",
        """{"action":"annotation","value":"text","mark":2,"text":"Name"}"""
    ];

    internal sealed class Replay
    {
        readonly ScreenTimeline frames = new();
        readonly List<IntentProgress> progress = [];
        LiveIntent? intent;
        internal LiveCapture Capture(LiveCapture source) => source with
        {
            Timeline = frames,
            UtteranceStarted = () => intent = new(frames,0,progress.Add),
            InputCommitted = () => intent?.Seal(),
            Caption = text => { if (text != null) intent?.Delta(); }
        };

        internal void Accept(DesktopPlan plan)
        {
            if (intent == null || intent.Ready(plan,0) != FrameCheck.Current ||
                intent.Locate(1,0).Frame.Sequence < 1)
                throw new InvalidOperationException("An unbound drawing reached the local callback");
            intent.Complete();
        }

        internal bool Matched => progress.GroupBy(p=>p.Id).Count() == Steps.Length &&
            progress.GroupBy(p=>p.Id).All(g=>g.First().Stage==IntentStage.Begin &&
                g.Single(c=>c.Stage==IntentStage.Ready).Frame != null && g.Last().Stage==IntentStage.Completed);
    }

    internal static string Plan(int i) => "{\"steps\":[" + Steps[i] + "]}";
    internal static bool Ordered(ConcurrentQueue<DesktopPlan> plans) =>
        plans.Select(p => p.Steps[0].Value).SequenceEqual(new[] { "听得见","larger","red","text","top_right","clear","Preview","text" }) &&
        plans.Last().Steps is [{ MarkNumber:2, Replacement:"Name" }];
}

static partial class ConversationTests
{
    static async Task LiveDrawings(Action<bool,string> check, CancellationToken ct)
    {
        var wire = new Script();
        var plans = new ConcurrentQueue<DesktopPlan>();
        var replies = new ConcurrentQueue<QwenReply>();
        var replay = new DrawingTurns.Replay();
        var source = replay.Capture(Source(wire, _ => {})) with { CompleteEditsLocally=true, ReplyCompleted=replies.Enqueue };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new QwenTurn(wire).ConverseDesktopAsync(source,(plan,_) =>
        {
            replay.Accept(plan);
            plans.Enqueue(plan);
            return Task.FromResult(Outcome.Pointed);
        },stop.Token,guideOnly:true);
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(4000);
            for (int i = 0; i < DrawingTurns.Steps.Length; i++)
            {
                wire.Begin("u"+i);
                wire.End("u"+i);
                Proposal(wire,"draw"+i,args:DrawingTurns.Plan(i));
                if (i == 6)
                {
                    await wire.WaitFor("response.create",1,limit.Token);
                    wire.Text("summary","Here are the two controls.");
                }
                await wire.WaitUntil(()=>replies.Count == 2*(i+1), limit.Token);
            }
            check(replay.Matched && DrawingTurns.Ordered(plans) && wire.Receipts.All(s=>s=="Pointed") &&
                wire.Receipts.Count == DrawingTurns.Steps.Length, "Qwen passes eight separate drawing turns in order");
            check(wire.Sent.Count(s=>s=="response.create")==1 && replies.Count(r=>r==QwenReply.Summary)==1 &&
                wire.LocalResults.SequenceEqual([true,true,true,true,true,true,false,true]),
                "only ordinary guidance asks for an explanation, so a note change cannot delay the next turn");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}

static partial class MossLiveTests
{
    static async Task LiveDrawings(Action<bool,string> check)
    {
        using var session = new CancellationTokenSource(6000);
        var wire = new Script();
        var plans = new ConcurrentQueue<DesktopPlan>();
        var replay = new DrawingTurns.Replay();
        var run = wire.Run(session.Token,(plan,_) =>
        {
            replay.Accept(plan);
            plans.Enqueue(plan);
            return Task.FromResult(Outcome.Pointed);
        },guide:true,source:replay.Capture(wire.Input));
        try
        {
            await wire.Ready();
            for (int i = 0; i < DrawingTurns.Steps.Length; i++)
            {
                wire.User(i+1);
                wire.Tool(i+1,DrawingTurns.Plan(i),guide:true);
                await Until(()=>wire.Trace.Count(t=>t=="receipt confirmed")==i+1);
            }
            check(replay.Matched && DrawingTurns.Ordered(plans) && wire.Receipt.Count == DrawingTurns.Steps.Length &&
                wire.Receipt.All(s=>s.Contains("Pointed")) && !wire.Phases.Contains(VoicePhase.Interrupted),
                "MOSS passes all eight drawing turns without a false cancellation or a desktop write");
        }
        finally { await End(session,run); }
    }
}
