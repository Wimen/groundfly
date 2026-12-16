using Groundfly.Core;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

static partial class ConversationTests
{
    static async Task DelayedSpeech(Action<bool,string> check, CancellationToken ct)
    {
        foreach (var order in new[] { "late", "twice", "between", "reverse", "merged", "untimed", "untimed twice" })
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var wire = new Script();
            var skip = Channel.CreateBounded<bool>(1);
            var phases = new ConcurrentQueue<VoicePhase>();
            var invoked = new ConcurrentQueue<int>();
            int captured = 0, focus = 0;
            var source = Source(wire, _ => { }) with
            {
                CompleteEditsLocally = true,
                Phase = phases.Enqueue,
                CaptureUtteranceStart = () =>
                {
                    int owner = Interlocked.Increment(ref captured);
                    return () => focus = owner;
                },
                UtteranceStarted = () => focus = -1,
                NextSkip = token => skip.Reader.ReadAsync(token).AsTask()
            };
            var run = new QwenTurn(wire).ConverseDesktopAsync(source, (_,_) =>
            {
                invoked.Enqueue(focus);
                return Task.FromResult(Outcome.Done);
            }, stop.Token);
            async Task Onset(int quiet, int packets)
            {
                for (int i=0; i<quiet; i++) wire.Pcm.Writer.TryWrite(Quiet);
                wire.Pcm.Writer.TryWrite(Sound);
                wire.Pcm.Writer.TryWrite(Sound);
                await wire.WaitFor("input_audio_buffer.append", packets, ct);
            }
            async Task Skip(int count)
            {
                skip.Writer.TryWrite(true);
                await wire.WaitUntil(() => phases.Count(p => p == VoicePhase.Interrupted) == count, ct);
            }
            void Start(string id, int ms)
            {
                if (ms < 0) wire.Begin(id);
                else wire.Reply(JsonSerializer.Serialize(new
                    { type="input_audio_buffer.speech_started", item_id=id, audio_start_ms=ms }));
            }
            void Finish(string id) { wire.End(id); Proposal(wire, id); }
            try
            {
                wire.Open();
                await Onset(5,7); // 200 ms
                await wire.WaitFor("input_image_buffer.append", 1, ct);
                bool twice = order is "twice" or "untimed twice";
                if (twice) await Skip(1);
                if (order=="between")
                {
                    Start("a",200);
                    await wire.WaitUntil(() => phases.Contains(VoicePhase.Hearing), ct);
                }
                await Onset(17,26); // 960 ms
                await Skip(twice ? 2 : 1); // Cancel through 1,040 ms of captured audio.
                if (order.StartsWith("untimed", StringComparison.Ordinal))
                {
                    Start("a",-1); Finish("a");
                    Start("b",-1); Finish("b");
                    await wire.WaitUntil(() => run.IsCompleted || !invoked.IsEmpty,ct);
                    check(run.IsCompleted && phases.Contains(VoicePhase.RestartRequired) && invoked.IsEmpty && wire.Receipts.IsEmpty,
                        $"Qwen {order} starts after overlapping local sounds and F8 require a fresh session");
                    continue;
                }

                // The third local sound may already be waiting by the time
                // either cancelled start, or a single merged start, arrives.
                await Onset(5,33); // 1,240 ms
                if (order=="reverse") { Start("b",960); Finish("b"); }
                if (order!="between") Start("a",200);
                Finish("a");
                if (order is not ("reverse" or "merged")) { Start("b",960); Finish("b"); }
                Start("new",1240); Finish("new");
                await wire.WaitUntil(() => !invoked.IsEmpty || run.IsCompleted,ct);
                await wire.WaitUntil(() => wire.Receipts.Count >= invoked.Count,ct);
                check(invoked.SequenceEqual([3]) && wire.Receipts.SequenceEqual(["Done"]) && !run.IsCompleted,
                    $"Qwen F8 preserves only the later focus and plan with {order} server notifications");
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }
}

static partial class MossLiveTests
{
    static async Task DelayedSpeech(Action<bool,string> check)
    {
        foreach (var order in new[] { "late start", "no start", "no response", "repeated F8", "early next sound", "unreported" })
        {
            using var session = new CancellationTokenSource(6000);
            var wire = new Script { Background = order is "late start" or "early next sound" };
            var worker = wire.Run(session.Token);
            try
            {
                await wire.Ready();
                await Until(() => Volatile.Read(ref wire.MicBlocks) >= 25);
                wire.User(1);
                wire.Tool(1);
                await Until(() => wire.Trace.Contains("receipt confirmed"));
                wire.Speaking = true;
                await Until(() => wire.Trace.Contains("local onset"));
                wire.Speaking = false;
                wire.Skips.Writer.TryWrite(true);
                await Until(() => wire.Phases.LastOrDefault() == VoicePhase.Interrupted);
                if (order=="repeated F8")
                {
                    wire.Skips.Writer.TryWrite(true);
                    await Until(() => wire.Phases.Count(p => p==VoicePhase.Interrupted) >= 2);
                }
                if (order=="early next sound")
                {
                    int first = Volatile.Read(ref wire.MicBlocks);
                    await Until(() => Volatile.Read(ref wire.MicBlocks) >= first+7);
                    wire.Speaking = true;
                    await Until(() => Volatile.Read(ref wire.MicBlocks) >= first+11);
                    wire.Speaking = false;
                }
                if (order=="unreported")
                {
                    // There is no timestamp or input identity with which to
                    // prove whether the next server start was already skipped.
                    wire.User(2);
                    Ticket(wire,2,"run2",args:Edit);
                    wire.User(3);
                    Ticket(wire,3,"run3");
                    await Until(() => wire.Receipt.Any(r => r.StartsWith("c3 ",StringComparison.Ordinal)));
                    check(wire.Status.Any(s => s.Contains("重新说")) && wire.Turns==2 && wire.Receipt.Count==2,
                        "MOSS skips an indistinguishable first retry and explains how to continue");
                    continue;
                }
                if (order=="no start")
                {
                    wire.Emit("input.transcript.done",new {turn="u2", text="Title edit please"});
                    wire.Emit("input.completed",new {turn="u2", outcome="response", run_id="run2"});
                    wire.Emit("response.created",new {kind="speech",run_id="run2"});
                }
                else if (order=="no response")
                    wire.Emit("input.completed",new {turn="u2", outcome="no_response"});
                else wire.User(2);
                Ticket(wire,2,"run2",args:Edit);
                // A duplicate transcript and an explicit delayed ticket must
                // remain retired even after a fresh request starts.
                wire.Emit("input.transcript.done",new {turn="u2",text="Title edit please"});
                wire.User(3);
                Ticket(wire,4,"run2",args:Edit);
                Ticket(wire,3,"run3");
                await Until(() => wire.Receipt.Any(r => r.StartsWith("c3 ",StringComparison.Ordinal)));
                check(wire.Turns==2 && wire.Receipt.Count==2 && !wire.Stopped &&
                    wire.Receipt.All(r => !r.StartsWith("c2 ",StringComparison.Ordinal)),
                    $"MOSS F8 before server speech skips a bound old tool and preserves a new one ({order})");
            }
            finally { await End(session,worker); }
        }
    }
}
