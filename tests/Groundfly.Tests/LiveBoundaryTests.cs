using System.Collections.Concurrent;
using System.Threading.Channels;
using Groundfly.Core;

static partial class ConversationTests
{
    static async Task LocalStart(Action<bool,string> check, CancellationToken ct)
    {
        var wire = new Script();
        var captured = new ConcurrentQueue<int>();
        var bound = new ConcurrentQueue<int>();
        var replies = new ConcurrentQueue<QwenReply>();
        int foreground = 1;
        var source = Source(wire,_=>{}) with
        {
            CaptureUtteranceStart = () =>
            {
                int owner = Volatile.Read(ref foreground);
                captured.Enqueue(owner);
                return () => bound.Enqueue(owner);
            },
            UtteranceStarted = () => bound.Enqueue(-Volatile.Read(ref foreground)),
            ReplyCompleted = replies.Enqueue
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_)=>throw new Exception(),stop.Token);
        void Voice()
        {
            for (int i=0;i<5;i++) wire.Pcm.Writer.TryWrite(Quiet);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
        }
        try
        {
            wire.Open();
            Voice();
            await wire.WaitFor("input_image_buffer.append",1,ct);
            await wire.WaitUntil(()=>captured.Count==1,ct);
            check(bound.IsEmpty, "a local onset snapshots focus without starting a turn");
            Volatile.Write(ref foreground,2);
            wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"a","audio_start_ms":200}""");
            wire.End("a");
            wire.Text("one","ok");
            wire.Begin("quiet");
            wire.End("quiet");
            wire.Text("two","ok");
            await wire.WaitUntil(()=>replies.Count==2,ct);
            check(bound.SequenceEqual([1,-2]), "delayed VAD uses the original focus once, quiet speech uses current focus");

            Voice();
            await wire.WaitUntil(()=>captured.Count==2,ct);
            for (int i=0;i<4;i++) wire.Pcm.Writer.TryWrite(new byte[12800]);
            await wire.WaitFor("input_audio_buffer.append",18,ct);
            Volatile.Write(ref foreground,3);
            wire.Begin("later");
            wire.End("later");
            wire.Text("three","ok");
            await wire.WaitUntil(()=>replies.Count==3,ct);
            check(bound.Last()==-3, "unconfirmed noise expires even when buffered PCM arrives in a burst");
            Voice();
            await wire.WaitUntil(()=>captured.Count==3,ct);
            Volatile.Write(ref foreground,4);
            wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"b","audio_start_ms":0}""");
            await wire.WaitUntil(()=>bound.Count==4,ct);
            check(bound.Last()==-4,"a mismatched server audio offset cannot claim a local snapshot");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task NoiseBeforeSkip(Action<bool,string> check, CancellationToken timeout)
    {
        var wire = new Script();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var ct = stop.Token;
        int count = 0, owner = 0;
        var mic = new PcmStream(Source(wire, _ => { }), () =>
        {
            int local = ++count;
            return () => owner = local;
        });
        var listen = mic.ListenAsync(ct);
        await using var received = mic.ReadAll(ct).GetAsyncEnumerator(ct);
        async Task Pass(byte[] pcm)
        {
            wire.Pcm.Writer.TryWrite(pcm);
            if (!await received.MoveNextAsync() || !received.Current.SequenceEqual(pcm))
                throw new InvalidDataException("Onset recovery altered provider audio");
        }
        try
        {
            for (int i = 0; i < 25; i++) await Pass(SpeechOnsetTests.Background);
            await mic.NextOnset(ct);
            mic.SkipStart();
            check(!mic.ClaimOnset(), "a late channel wake cannot revive an onset retired by F8");
            await Pass(Sound);
            await Pass(Sound);
            await mic.NextOnset(ct);
            // The server announces the old sound late. The explicit skip
            // wins without discarding the focus captured for the fresh rise.
            var old = mic.TakeStart(0);
            check(old.Skipped && old.Apply == null && count == 2 && owner == 0,
                "noise recovery cannot rebind F8 to the second sound or change outgoing PCM");
            mic.ForgetStart();
            var current = mic.TakeStart(1000);
            check(!mic.ClaimOnset(), "a provider start consumed before a delayed wake does not create a second interruption");
            current.Apply?.Invoke();
            check(!current.Skipped && owner == 2 && mic.TakeStart(1000).Apply == null,
                "a delayed voice start binds the recovered sound to its own foreground exactly once");
        }
        finally
        {
            stop.Cancel();
            try { await listen; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task SkipBeforeVad(Action<bool,string> check, CancellationToken ct)
    {
        var wire = new Script();
        var skip = Channel.CreateBounded<bool>(1);
        var phases = new ConcurrentQueue<VoicePhase>();
        var captions = new ConcurrentQueue<string?>();
        int bound = 0, actions = 0, foreground = 1, captured = 0;
        var source = Source(wire,_=>{}) with
        {
            Phase = phases.Enqueue, Caption = captions.Enqueue,
            CaptureUtteranceStart = () =>
            {
                int owner = Volatile.Read(ref foreground);
                return () => { Volatile.Write(ref captured,owner); Interlocked.Increment(ref bound); };
            },
            UtteranceStarted = ()=>Interlocked.Increment(ref bound),
            NextSkip = token=>skip.Reader.ReadAsync(token).AsTask()
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_) =>
        {
            Interlocked.Increment(ref actions);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        async Task CancelSound(int occurrence,int packets)
        {
            for (int i=0;i<5;i++) wire.Pcm.Writer.TryWrite(Quiet);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitFor("input_audio_buffer.append",packets,ct);
            skip.Writer.TryWrite(true);
            await wire.WaitUntil(()=>phases.Count(p=>p==VoicePhase.Interrupted)==occurrence,ct);
        }
        try
        {
            wire.Open();
            await CancelSound(1,7);
            await wire.WaitFor("input_image_buffer.append",1,ct);
            // 1.6 s of additional PCM is older than a speculative foreground
            // snapshot. A user cancellation is still binding.
            for (int i=0;i<4;i++) wire.Pcm.Writer.TryWrite(new byte[12800]);
            await wire.WaitFor("input_audio_buffer.append",11,ct);
            wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"cancelled","audio_start_ms":200}""");
            wire.Delta("cancelled","old","request");
            wire.End("cancelled");
            Proposal(wire,"cancelled");
            wire.Begin("retry");
            wire.End("retry");
            wire.Text("retry","ok");
            await wire.WaitUntil(()=>phases.Contains(VoicePhase.Listening),ct);
            check(bound==1 && actions==0 && !captions.Any(value=>value!=null) && wire.Receipts.IsEmpty,
                "F8 after local sound and before server VAD silences that proposal without suppressing a quiet retry");

            await CancelSound(2,18);
            // Only an offset after the cancelled sound can distinguish
            // the new onset from the older, unconfirmed noise.
            for (int i=0;i<5;i++) wire.Pcm.Writer.TryWrite(Quiet);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitFor("input_audio_buffer.append",25,ct);
            wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"fresh","audio_start_ms":2360}""");
            wire.End("fresh");
            Proposal(wire,"fresh");
            await wire.WaitFor("response.create",1,ct);
            check(bound==2 && actions==1 && wire.Receipts.SequenceEqual(["Done"]),
                "F8 during unconfirmed noise permits a demonstrably later onset");

            var priorReady = phases.Count(p=>p==VoicePhase.Listening);
            wire.Text("summary","ok");
            await wire.WaitUntil(()=>phases.Count(p=>p==VoicePhase.Listening)>priorReady,ct);
            await CancelSound(3,32);
            Volatile.Write(ref foreground,2);
            for (int i=0;i<6;i++) wire.Pcm.Writer.TryWrite(Quiet);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitFor("input_audio_buffer.append",40,ct);
            Volatile.Write(ref foreground,3);
            wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"delayed","audio_start_ms":2640}""");
            wire.End("delayed");
            Proposal(wire,"delayed");
            wire.Begin("ok");
            wire.End("ok");
            wire.Text("ok","ready");
            await wire.WaitUntil(()=>Volatile.Read(ref bound)>=3,ct);
            check(bound==3 && actions==1 && wire.Receipts.Count==1 && captured==2,
                "a delayed server start in cancelled audio cannot claim the next foreground snapshot");

            await CancelSound(4,47);
            Volatile.Write(ref foreground,4);
            for (int i=0;i<6;i++) wire.Pcm.Writer.TryWrite(Quiet);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitFor("input_audio_buffer.append",55,ct);
            Volatile.Write(ref foreground,5);
            wire.Begin("unidentified");
            wire.End("unidentified");
            Proposal(wire,"unidentified");
            wire.Begin("later");
            wire.End("later");
            wire.Text("later","ready");
            await wire.WaitUntil(()=>Volatile.Read(ref bound)>=4,ct);
            check(bound==4 && actions==1 && wire.Receipts.Count==1 && captured==4,
                "a missing server offset cannot move an F8-cancelled command to the next app");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task ImageRecovery(Action<bool,string> check, CancellationToken ct)
    {
        foreach (bool noise in new[]{false,true})
        {
            var wire = new Script();
            var skip = Channel.CreateBounded<bool>(1);
            var phases = new ConcurrentQueue<VoicePhase>();
            var hints = new ConcurrentQueue<TargetHint?>();
            int committed = 0;
            var source = Source(wire,_=>{}) with
            {
                Phase = phases.Enqueue, ToolHint = hints.Enqueue, Observed = _=>{},
                CaptionCommitted = ()=>Interlocked.Increment(ref committed),
                NextSkip = token=>skip.Reader.ReadAsync(token).AsTask()
            };
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_)=>throw new Exception("obsolete tool"),stop.Token);
            try
            {
                wire.Open();
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitFor("input_image_buffer.append",1,ct);
                wire.Begin("a");
                wire.End("a");
                await wire.WaitUntil(()=>Volatile.Read(ref committed)==1,ct);
                if (noise)
                {
                    wire.Created("obsolete");
                    wire.Reply(Fragment(FirstField,"obsolete","old").GetRawText());
                    await wire.WaitUntil(()=>hints.Count==1,ct);
                    wire.Pcm.Writer.TryWrite(Sound);
                    wire.Pcm.Writer.TryWrite(Sound);
                }
                else skip.Writer.TryWrite(true);
                await wire.WaitUntil(()=>phases.Contains(VoicePhase.Interrupted),ct);
                wire.Pcm.Writer.TryWrite(Quiet);
                Proposal(wire,"obsolete",created:noise);
                await wire.WaitFor("input_image_buffer.append",2,ct);
                check(wire.Receipts.IsEmpty && hints.LastOrDefault()==null && !wire.MicClosed,
                    $"images resume after {(noise ? "local noise during a response" : "F8 before response creation")} without new speech");
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }

    static async Task OutOfOrderSpeech(Action<bool,string> check, CancellationToken ct)
    {
        foreach (var test in new[] { "crossed", "orphan", "duplicate" })
        {
            var wire = new Script();
            var phases = new ConcurrentQueue<VoicePhase>();
            var messages = new ConcurrentQueue<string>();
            var source = Source(wire,messages.Enqueue) with { Phase=phases.Enqueue, CompleteEditsLocally=true };
            int actions = 0;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_) =>
            {
                Interlocked.Increment(ref actions);
                return Task.FromResult(Outcome.Done);
            },stop.Token);
            try
            {
                wire.Open();
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitFor("input_image_buffer.append",1,ct);
                if (test == "crossed")
                {
                    wire.Begin("a");
                    wire.Reply("""{"type":"input_audio_buffer.speech_stopped","item_id":"a"}""");
                    wire.Begin("b");
                    wire.Reply("""{"type":"input_audio_buffer.committed","item_id":"a"}""");
                }
                else
                {
                    wire.Begin("b");
                    if (test == "orphan")
                        wire.Reply("""{"type":"input_audio_buffer.committed","item_id":"unknown"}""");
                    else wire.Begin("b");
                }
                wire.End("b");
                if (test == "duplicate") wire.End("b");
                Proposal(wire,test == "duplicate" ? "current" : "stale");
                if (test == "duplicate")
                {
                    await wire.WaitFor("conversation.item.create",1,ct);
                    check(actions==1 && wire.Receipts.SequenceEqual(["Done"]) && !run.IsCompleted &&
                        !phases.Contains(VoicePhase.RestartRequired),
                        "duplicate start and commit for one audio item keep its only valid response");
                }
                else
                {
                    await run.WaitAsync(ct);
                    check(actions==0 && wire.Receipts.IsEmpty && wire.MicClosed &&
                        phases.Last()==VoicePhase.RestartRequired && messages.Last().Contains("重新开启语音"),
                        $"unattributable audio ({test}) closes the microphone before any tool can be rebound");
                }
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }

    static async Task OverlappingReplies(Action<bool,string> check, CancellationToken ct)
    {
        foreach (bool missing in new[]{false,true})
        {
            var wire = new Script();
            var status = new ConcurrentQueue<string>();
            var phases = new ConcurrentQueue<VoicePhase>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            int actions = 0;
            var input = Source(wire,status.Enqueue) with { Phase=phases.Enqueue };
            var run = new QwenTurn(wire).ConverseDesktopAsync(input,(_,_) =>
            {
                Interlocked.Increment(ref actions);
                return Task.FromResult(Outcome.Done);
            },stop.Token);
            try
            {
                wire.Open();
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitFor("input_image_buffer.append",1,ct);
                wire.Begin("one");
                wire.End("one");
                wire.Begin("two");
                wire.End("two");
                Proposal(wire,"second");
                wire.Created("second");
                if (missing)
                {
                    await run.WaitAsync(ct);
                    check(actions==0 && wire.Receipts.IsEmpty && wire.MicClosed &&
                        phases.Last()==VoicePhase.RestartRequired && status.Any(s=>s.Contains("重新开启语音")),
                        "a missing response ends an ambiguous share and explicitly invites a clean retry");
                    continue;
                }
                wire.Created("first");
                await wire.WaitUntil(()=>status.Any(s=>s.Contains("重新说一次")),ct);
                wire.Begin("retry");
                wire.End("retry");
                Proposal(wire,"first",created:true);
                Proposal(wire,"fresh");
                await wire.WaitFor("response.create",1,ct);
                check(actions==1 && wire.Receipts.SequenceEqual(["Done"]) && !wire.MicClosed,
                    "two unresolved commits drain distinct IDs in either order and allow a fresh turn");
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }

    static async Task FirstImage(Action<bool,string> check, CancellationToken ct)
    {
        var wire = new Script();
        var status = new ConcurrentQueue<string>();
        var first = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = Source(wire,status.Enqueue) with { Snapshot=_=>first.Task, Observed=_=>{} };
        int actions = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_) =>
        {
            Interlocked.Increment(ref actions);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_audio_buffer.append",1,ct);
            wire.Begin("before");
            wire.End("before");
            await wire.WaitUntil(()=>status.Contains("刚才还没看到画面，未执行操作。请稍后再说一次。"),ct);
            first.TrySetResult([255,216,1,255,217]);
            Proposal(wire,"blind");
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,ct);
            check(actions==0 && wire.Receipts.IsEmpty, "a later image cannot authorize an earlier audio-only desktop proposal");
            wire.Begin("after");
            wire.End("after");
            Proposal(wire,"visible");
            await wire.WaitFor("response.create",1,ct);
            check(actions==1 && wire.Sent.Count(s=>s=="input_image_buffer.append")==1,
                "a single unchanged image uploaded before speech suffices for a new desktop turn");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task VerifiedSummary(Action<bool,string> check, CancellationToken ct)
    {
        var wire = new Script();
        var messages = new ConcurrentQueue<string>();
        var replies = new ConcurrentQueue<QwenReply>();
        int cleared=0;
        var phases = new ConcurrentQueue<VoicePhase>();
        var source = Source(wire,messages.Enqueue) with
        {
            CompleteEditsLocally=true, ReplyCompleted=replies.Enqueue, Phase=phases.Enqueue,
            Interrupt=()=>Interlocked.Increment(ref cleared)
        };
        int action = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_) =>
            Task.FromResult(++action==1 ? Outcome.Done : Outcome.Pointed),stop.Token);
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,ct);
            wire.Begin("edit");
            wire.End("edit");
            Proposal(wire,"edit");
            await wire.WaitUntil(()=>replies.Contains(QwenReply.LocalReceipt),ct);
            check(!wire.Sent.Contains("response.create") && wire.Receipts.SequenceEqual(["Done"]),
                "a verified edit sends the tool result without consuming the next response slot");
            check(wire.Instructions?.Contains("turn_complete") == true && wire.LocalResults.SequenceEqual([true]),
                "only a verified desktop receipt closes the tool turn before another instruction");
            wire.Begin("ask");
            wire.End("ask");
            wire.Text("answer","已切到日历");
            await wire.WaitUntil(()=>replies.Contains(QwenReply.Explanation),ct);
            check(action==1 && messages.Last()=="已切到日历" && replies.Last()==QwenReply.Explanation &&
                wire.Receipts.SequenceEqual(["Done"]),
                "plain model text adds no action or local success receipt");
            wire.Begin("guide");
            wire.End("guide");
            Proposal(wire,"guide");
            await wire.WaitFor("response.create",1,ct);
            wire.Text("guide-summary","pointed");
            await wire.WaitUntil(()=>replies.Count==5,ct);
            check(wire.Receipts.SequenceEqual(["Done","Pointed"]) && replies.Count(r=>r==QwenReply.Summary)==1 &&
                wire.LocalResults.SequenceEqual([true,false]) && messages.Last()=="pointed",
                "a local receipt leaves subsequent answers and guidance intact");
            var before = Volatile.Read(ref cleared);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitUntil(()=>Volatile.Read(ref cleared)>before,ct);
            wire.Begin("continue");
            wire.End("continue");
            wire.Text("next","next");
            await wire.WaitUntil(()=>replies.Count==6,ct);
            check(!phases.Contains(VoicePhase.Interrupted) && messages.Last()=="next",
                "speech after a finished guide clears its arrow without reporting a cancelled action");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
