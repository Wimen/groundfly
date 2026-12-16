using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    static async Task BoardConversation(bool online, DesktopTarget target, BoardPage board, DesktopBar bar,
        Action<string> reply, CancellationToken ct)
    {
        var center = new BoardPoint(7,7);
        if (center.Expected(board.Grid) != 'B') throw new BoardException("not an empty board");
        var image = await BoardImage(target,ct,board);
        using var client = online ? new DashScopeWire() : null;
        var exchange = new BoardExchange(client,image);
        var wire = new SessionWire(exchange,Mark);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(32));
        var limit = deadline.Token;
        using var hardStop = limit.Register(() => client?.Dispose());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit);
        if (client != null) await ConnectForTest(client,limit);
        Mark(online ? "one Qwen connection, two synthetic requests" : "one offline session, replayed Qwen events");

        int plans = 0, previews = 0, applied = 0, dispatches = 0, prompts = 0, summaries = 0;
        bool Current() => bar.IsVisible && bar.CurrentTarget == target && target.Visible &&
            InputSurface.Available(target.Handle) && board.Scope == ControlScope.Read(target);
        bar.ConfirmationAvailable += _ => prompts++;
        bar.DispatchStarted += _ =>
        {
            Interlocked.Increment(ref dispatches);
            RecordClaim(2,exchange.End[1]);
        };
        void Preview(DesktopMatch match)
        {
            var first = previews++ == 0;
            if (previews != plans || match.Board != board || !match.Bounds.Contains(board.Position(center)) ||
                !bar.Highlighted || bar.Ready || bar.CurrentMatch != match || prompts != 0 || dispatches != 0 ||
                BoardPoint.Parse(match.Command.Value)?.Cell != center.Cell || !Current() ||
                match.Method != (first ? Mechanism.Highlight : Mechanism.BoardMove) ||
                first && (match.Command.Shape != MarkerShape.Arrow || bar.VisibleGuide?.Count != 1))
                throw new BoardException("unexpected preview");
            var stage = first ? "arrow" : "cancellable preview";
            Mark($"turn {plans}, speech end to {stage} {Clock.ElapsedMilliseconds-exchange.End[plans-1]} ms");
        }
        void Readback(Applied result)
        {
            if (++applied != 1 || dispatches != 1 || plans != 2 || result.Outcome != Outcome.Done)
                throw new BoardException("unverified move");
            Mark($"turn 2, speech end to verified readback {Clock.ElapsedMilliseconds-exchange.End[1]} ms");
        }
        async Task<Outcome> Execute(DesktopPlan plan, CancellationToken token)
        {
            var first = ++plans == 1;
            if (plans > 2 || plans != exchange.Calls || !Current() || prompts != 0 ||
                wire.Responses != plans*2-1 || !wire.LastWasTool)
                throw new BoardException("unexpected proposal");
            CheckBoardPlan(plan,first,strict:true);
            if (!first) await exchange.FreezeAsync(token);
            var result = await bar.ExecutePlanAsync(plan,true,token,Preview,Readback,guidance:first);
            if (result != (first ? Outcome.Pointed : Outcome.Done) || previews != plans ||
                dispatches != (first ? 0 : 1) || applied != dispatches)
                throw new BoardException("unverified action");
            return result;
        }

        // Run the production duplex protocol without opening a microphone or
        // the full desktop capture used by normal desktop sharing.
        var input = new LiveCapture(exchange.Audio(),exchange.Snapshot,Current,bar.CancelLivePlan,_=>{})
        {
            ScreenRevision = () => exchange.Revision,
            ReplyCompleted = replyKind =>
            {
                if (replyKind == QwenReply.Summary) summaries++;
                else if (replyKind != QwenReply.Proposal) throw new BoardException("no plan");
            }
        };
        var session = new QwenTurn(wire).ConverseDesktopAsync(input,Execute,stop.Token);
        try
        {
            for (int turn=1; turn<=2; turn++)
            {
                while (!session.IsCompleted && summaries < turn)
                {
                    if (prompts != 0 || bar.Ready) throw new BoardException("unexpected confirmation");
                    await Task.Delay(15,limit);
                }
                if (session.IsCompleted) await session;
                if (summaries != turn || plans != turn || wire.Responses != 2*turn || wire.Receipts != turn ||
                    wire.Outcomes[^1] != (turn == 1 ? "Pointed" : "Done") || wire.Captions != 0 || !Current())
                    throw new BoardException("unexpected result or summary");
                if (turn == 2) break;

                // Playwright independently checks that the move log is empty
                // before releasing the second clip on this same audio stream.
                reply("POINT H8");
                if (await Task.Run(Console.ReadLine,limit).WaitAsync(limit) != "PLAY H8" ||
                    await Task.Run(()=>BoardPage.Read(target,limit),limit).WaitAsync(limit) != board)
                    throw new BoardException("board changed between turns");
                exchange.Advance();
            }
        }
        finally
        {
            stop.Cancel();
            try { await session; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { client?.Dispose(); }
        }
        limit.ThrowIfCancellationRequested();
        var after = await Task.Run(()=>BoardPage.Read(target,ct),ct).WaitAsync(ct);
        if (exchange.Calls != 2 || wire.Images < 2 || prompts != 0 || dispatches != 1 || bar.Ready || bar.Highlighted ||
            !center.Verified(board.Grid,after.Grid) || after != (board with { Grid=after.Grid }))
            throw new BoardException("final board or dispatch mismatch");
        Mark($"two turns, Pointed then Done, {wire.Images} verified empty board crops, one black stone");
    }

    // The same media source and guards wrap both transports. Offline VAD and
    // tool events are triggered by the actual PCM packets, never a timer.
    sealed class BoardExchange(IRealtimeWire? live, byte[] initial, bool handoff = false,
        Action? clipStarted = null) : IRealtimeWire
    {
        public string? QwenModel => live?.QwenModel;
        readonly byte[][] clips = handoff ? [BoardSpeech(true),BoardSpeech(false),
            LoadFixture("switch-notepad.wav","AC8F1B9B574A71C4023B135D6A785A7410ACA1BCB344A92C6F9876EBF9960C19"),
            LoadFixture("board-title.wav","ADE9BE825D8A25C484B6DABB0733424FAE8E377C513356703C180B40EF330BEC")]
            : [BoardSpeech(true),BoardSpeech(false)];
        readonly int[] start = [5,-1,-1,-1];
        byte[] image = initial;
        volatile int current;
        readonly Channel<string> events = Channel.CreateUnbounded<string>();
        int blocks, utterances, images;
        bool created;
        string? pending;
        Task upload = Task.CompletedTask;
        internal readonly long[] End = new long[4];

        // Advance only after the actual result, its receipt and a fresh
        // independently checked surface. The audio producer observes current last.
        internal void Advance(byte[]? next = null)
        {
            if (Calls != current+1 || pending != null || current+1 >= clips.Length ||
                (handoff && current > 0) != (next != null))
                throw new BoardException("unexpected turn boundary");
            if (next != null) image = next;
            current = current+1;
        }
        internal int Calls { get; private set; }
        internal long Revision { get; private set; }

        internal async Task FreezeAsync(CancellationToken ct)
        {
            Revision++; // Retire queued frames and drain any earlier socket write before input.
            await upload.WaitAsync(ct);
        }
        internal async Task<byte[]> Snapshot(CancellationToken ct)
        {
            if (Revision != 0) await Task.Delay(Timeout.Infinite,ct);
            return image;
        }

        internal async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct = default)
        {
            var silence = new byte[FrameSize];
            long due = Clock.ElapsedMilliseconds, clipStart = 0;
            long maxSlip = 0;
            for (int block=0; ; block++)
            {
                ct.ThrowIfCancellationRequested();
                int i = current;
                if (start[i] < 0) start[i] = block+5;
                var offset = (block-start[i])*FrameSize;
                var pcm = clips[i];
                if (offset >= 0 && offset < pcm.Length)
                {
                    if (offset == 0)
                    {
                        // A delayed observer or busy dispatcher must never
                        // spend the next sentence catching up on old silence.
                        due = clipStart = Clock.ElapsedMilliseconds;
                        maxSlip = 0;
                        clipStarted?.Invoke();
                    }
                    maxSlip = Math.Max(maxSlip, Math.Abs(Clock.ElapsedMilliseconds - due));
                    var frame = new byte[FrameSize];
                    int n = Math.Min(FrameSize,pcm.Length-offset);
                    Array.Copy(pcm,offset,frame,0,n);
                    if (offset+n == pcm.Length)
                    {
                        End[i] = Clock.ElapsedMilliseconds+(n+31)/32;
                        var drift = End[i] - clipStart - (pcm.Length + 31)/32;
                        Mark($"turn {i+1}, unpadded speech end at {End[i]} ms, clip drift {drift} ms, maximum block slip {maxSlip} ms");
                        if (handoff && (Math.Abs(drift) > 120 || maxSlip > 240))
                            throw new BoardException("synthetic speech timing outside the replay tolerance");
                    }
                    yield return frame;
                }
                else
                {
                    // Limit catch-up during silence to one block. Keep the
                    // original packet clock within each recorded utterance.
                    due = Math.Max(due, Clock.ElapsedMilliseconds - 40);
                    yield return silence;
                }
                due += 40;
                var remaining = due-Clock.ElapsedMilliseconds;
                if (remaining > 0) await Task.Delay((int)remaining,ct);
            }
        }

        void Emit(object value) => events.Writer.TryWrite(JsonSerializer.Serialize(value));
        public async Task<string> ReceiveAsync(CancellationToken ct)
        {
            if (live == null && !created) { created = true; Emit(new { type="session.created" }); }
            var raw = live == null ? await events.Reader.ReadAsync(ct) : await live.ReceiveAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            var e = doc.RootElement;
            switch (e.GetProperty("type").GetString())
            {
                case "input_audio_buffer.speech_started":
                    if (utterances >= clips.Length || start[utterances] < 0 || blocks <= start[utterances])
                        throw new BoardException("unexpected speech onset");
                    utterances++;
                    images = 0;
                    break;
                case "response.function_call_arguments.done":
                    if (Calls >= clips.Length || Calls != current || Calls+1 != utterances || pending != null || images == 0 ||
                        End[Calls] == 0 || blocks < start[Calls]+Length(Calls) ||
                        e.GetProperty("name").GetString() != "propose_steps")
                        throw new BoardException("unexpected proposal or incomplete media");
                    if (handoff)
                    {
                        // Only the four requested proposals may reach a real
                        // desktop. A mismatch fails before execution.
                        var json = e.GetProperty("arguments").GetString();
                        var plan = json == null ? null : DesktopPlan.Decode(json);
                        if (Calls < 2) CheckBoardPlan(plan,Calls==0,strict:true);
                        else if (Calls == 2 ? plan?.Steps is not [{ Action:DesktopAction.Switch, Value:"记事本" or "Notepad" or "notepad" }]
                            : plan?.Steps is not [{ Action:DesktopAction.Fill, Value:GameTitle, Target:null }])
                            throw new BoardException("unexpected application or note");
                    }
                    pending = e.GetProperty("call_id").GetString();
                    Mark($"turn {Calls+1}, speech end to proposal {Clock.ElapsedMilliseconds-End[Calls]} ms");
                    Calls++;
                    break;
            }
            return raw;
        }

        int Length(int i) => (clips[i].Length+FrameSize-1)/FrameSize;
        public async Task SendAsync(string json,CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(json);
            var e = doc.RootElement;
            var type = e.GetProperty("type").GetString();
            if (type == "input_image_buffer.append")
            {
                if (Revision != 0 || !e.GetProperty("image").GetBytesFromBase64().AsSpan().SequenceEqual(image))
                    throw new BoardException("unexpected or stale image");
                if (live != null) await (upload = live.SendAsync(json,ct));
                images++;
                return;
            }
            if (type == "conversation.item.create")
            {
                if (pending == null || e.GetProperty("item").GetProperty("call_id").GetString() != pending)
                    throw new BoardException("unmatched receipt");
                pending = null;
            }
            int i = current;
            if (type == "input_audio_buffer.append")
            {
                var audio = e.GetProperty("audio").GetBytesFromBase64();
                int offset = (blocks++-start[i])*FrameSize;
                int n = offset < 0 ? 0 : Math.Clamp(clips[i].Length-offset,0,FrameSize);
                if (audio.Length != FrameSize || audio.AsSpan(n).ContainsAnyExcept((byte)0) ||
                    n > 0 && !audio.AsSpan(0,n).SequenceEqual(clips[i].AsSpan(offset,n)))
                    throw new BoardException("unexpected audio");
            }
            if (live != null) { await live.SendAsync(json,ct); return; }
            if (type == "session.update") Emit(new { type="session.updated" });
            if (type == "response.create")
            {
                var summary = new { id="summary"+Calls,status="completed",output=Array.Empty<object>() };
                Emit(new { type="response.created",response=summary });
                Emit(new { type="response.done",response=summary });
            }
            if (type != "input_audio_buffer.append") return;
            string item_id = "speech"+i, id = "answer"+i, call_id = "call"+i, name = "propose_steps";
            if (blocks == start[i]+5) Emit(new { type="input_audio_buffer.speech_started",item_id });
            if (blocks != start[i]+Length(i)+4) return;
            Emit(new { type="input_audio_buffer.speech_stopped",item_id });
            Emit(new { type="input_audio_buffer.committed",item_id });
            Emit(new { type="response.created",response=new { id } });
            var arguments = i switch
            {
                0 => """{"steps":[{"action":"point","value":"棋盘 H8","shape":"arrow"}]}""",
                1 => """{"steps":[{"action":"click","value":"棋盘 H8 黑子"}]}""",
                2 => """{"steps":[{"action":"switch","value":"记事本"}]}""",
                3 => """{"steps":[{"action":"type","value":"开局记录"}]}""",
                _ => throw new BoardException("unexpected speech index")
            };
            Emit(new { type="response.function_call_arguments.done",response_id=id,call_id,name,arguments });
            var output = new { type="function_call",status="completed",call_id,name,arguments };
            Emit(new { type="response.done",response=new { id,status="completed",output=new[] { output } } });
        }
    }
}
