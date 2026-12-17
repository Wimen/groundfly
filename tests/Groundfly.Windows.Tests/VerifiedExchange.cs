using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    enum Trial { Board, Handoff, Draft, Launch }

    // The same media source and guards wrap both transports. Offline VAD and
    // tool events are triggered by the actual PCM packets, never a timer.
    sealed class VerifiedExchange(IRealtimeWire? live, byte[] initial, Trial trial = Trial.Board,
        Action<VerifiedExchange>? clipStarted = null) : IRealtimeWire
    {
        public string? QwenModel => live?.QwenModel;
        readonly byte[][] clips = trial == Trial.Launch ?
            [   LoadFixture("LaunchAudio/launch-browser.wav","90077A0F39A7365CA59E2EB56AACCEDAD7F1028E2330FB03B1ABCD80F134552A"),
                LoadFixture("LaunchAudio/launch-notepad.wav","B84FE65A7791647CDE2C32755C21ED84C838F83CC0B35D4F88598EE5820B1B3D"),
                LoadFixture("note-title.wav","5DDCA60FCDF0371BB6A3BAB0418A957ABBEF7D693C6C0B7DFAD246A8EC381CDC")]
            : trial == Trial.Draft ?
            [   LoadFixture("note-title.wav","5DDCA60FCDF0371BB6A3BAB0418A957ABBEF7D693C6C0B7DFAD246A8EC381CDC"),
                LoadFixture("note-newline.wav","DA49C62B01B59895E67410802402AAEC5943200A267B2419D182743117242534"),
                LoadFixture("note-revise.wav","C561C7745F27762B6415BC806FF49486B87C83816F6F6DCE9776E90BCD016120"),
                LoadFixture("note-append.wav","2417F3426A988D10844D3C01289F44DC72D13601B80143B836EE44B53DC29C27")]
            : trial == Trial.Handoff ? [BoardSpeech(true),BoardSpeech(false),
            LoadFixture("switch-notepad.wav","AC8F1B9B574A71C4023B135D6A785A7410ACA1BCB344A92C6F9876EBF9960C19"),
            LoadFixture("board-title.wav","ADE9BE825D8A25C484B6DABB0733424FAE8E377C513356703C180B40EF330BEC")]
            : [BoardSpeech(true),BoardSpeech(false)];
        readonly int[] start = [5,-1,-1,-1];
        byte[] image = initial;
        volatile int current;
        readonly Channel<string> events = Channel.CreateUnbounded<string>();
        volatile int blocks;
        internal int SentBlocks => blocks;
        int utterances, images;
        bool created;
        string? pending;
        Task upload = Task.CompletedTask;
        internal readonly long[] End = new long[4];

        // Advance only after the actual result, its receipt and a fresh
        // independently checked surface. The audio producer observes current last.
        internal void Advance(byte[]? next = null)
        {
            if (Calls != current+1 || pending != null || current+1 >= clips.Length ||
                (trial is Trial.Draft or Trial.Launch || trial == Trial.Handoff && current > 0) != (next != null))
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

        readonly long[] clipOrigin = new long[4];
        readonly long[] captureSlip = new long[4];
        readonly int[] capturePeak = new int[4];
        readonly long[] captureGap = new long[4];
        readonly TimeSpan[] gcPauseAtStart = new TimeSpan[4];
        long sendSlip;
        AudioHandoff peak;
        int peakBlock;
        long peakCaptureLag;
        ReplayMicrophone? device;

        void ReportTiming(int i,long lag)
        {
            var drift = End[i] - clipOrigin[i] - (clips[i].Length + 31)/32;
            var paused = GC.GetTotalPauseDuration() - gcPauseAtStart[i];
            Mark($"turn {i+1}, unpadded speech end at {End[i]} ms, clip drift {drift} ms, maximum block slip {captureSlip[i]} ms");
            Mark($"turn {i+1}, maximum transport block slip {sendSlip} ms, final block slip {lag} ms");
            Mark($"turn {i+1}, peak sender block {peakBlock} of {Length(i)}, same block capture lag {peakCaptureLag} ms");
            Mark($"turn {i+1}, peak capture block {capturePeak[i]}, largest capture gap {captureGap[i]} ms, " +
                $"GC pauses through final send {paused.TotalMilliseconds:F1} ms, pool threads {ThreadPool.ThreadCount}");
            static long Ms(long from,long to) => (long)Math.Round(Stopwatch.GetElapsedTime(from,to).TotalMilliseconds);
            static string Stages(AudioHandoff p) =>
                $"capture to read {Ms(p.Captured,p.Read)}, read to dequeue {Ms(p.Read,p.Dequeued)}, " +
                $"pace {Ms(p.Dequeued,p.Paced)}, prepare {Ms(p.Paced,p.Waiting)}, " +
                $"wait for socket {Ms(p.Waiting,p.Acquired)}, check permission {Ms(p.Acquired,p.Checked)}";
            Mark($"turn {i+1}, at peak sender slip in ms, {Stages(peak)}");
            // The single sender cannot start another packet before this call
            // returns. Report recovery once, off the capture thread.
            var last = device!.LastHandoff;
            Mark($"turn {i+1}, final block in ms, {Stages(last)}");
            int gaps = Length(i) - peakBlock;
            if (gaps > 0)
                Mark($"turn {i+1}, {gaps} intervals after peak, mean between permission checks " +
                    $"{Stopwatch.GetElapsedTime(peak.Checked,last.Checked).TotalMilliseconds / gaps:F2} ms");
            if (trial == Trial.Board) return;
            if (Math.Abs(drift) > 120 || captureSlip[i] > 240)
                throw new BoardException("synthetic speech timing outside the replay tolerance");
            if (Math.Abs(lag) > 120 || sendSlip > 240)
                throw new BoardException("audio sender outside the replay tolerance");
        }

        // Exercise the same capture queue, interruption clock, backlog limit
        // and socket pacing as the Windows microphone. The WPF dispatcher
        // may be painting a frame when the next 40 ms of sound arrive.
        internal MicrophoneInput Audio() => device = new ReplayMicrophone(this) { MeasureHandoff=true };

        sealed class ReplayMicrophone(VerifiedExchange source) : MicrophoneInput
        {
            readonly ManualResetEvent stop = new(false);
            Thread? producer;

            protected override void Start()
            {
                producer = new Thread(() =>
                {
                    try { source.Produce(stop, pcm => Capture(pcm)); }
                    catch (Exception error) { Stopped(error); }
                }) { IsBackground = true, Name = "Groundfly PCM replay" };
                producer.Start();
            }
            protected override void Stop()
            {
                stop.Set();
                producer?.Join();
                stop.Dispose();
            }
        }

        void Produce(WaitHandle stop, Action<byte[]> capture)
        {
            var silence = new byte[FrameSize];
            long due = Clock.ElapsedMilliseconds;
            long maxSlip = 0, previous = 0;
            for (int block=0; ; block++)
            {
                if (stop.WaitOne(0)) return;
                int i = current;
                if (start[i] < 0) Volatile.Write(ref start[i], block+5);
                var offset = (block-start[i])*FrameSize;
                var pcm = clips[i];
                if (offset >= 0 && offset < pcm.Length)
                {
                    if (offset == 0)
                    {
                        // A delayed observer or busy dispatcher must never
                        // spend the next sentence catching up on old silence.
                        clipOrigin[i] = due = Clock.ElapsedMilliseconds;
                        maxSlip = previous = 0;
                        gcPauseAtStart[i] = GC.GetTotalPauseDuration();
                        clipStarted?.Invoke(this);
                    }
                    var frame = new byte[FrameSize];
                    int n = Math.Min(FrameSize,pcm.Length-offset);
                    Array.Copy(pcm,offset,frame,0,n);
                    // Never log between timestamping a block and enqueueing it.
                    long at = Clock.ElapsedMilliseconds;
                    if (Math.Abs(at - due) >= maxSlip)
                    {
                        maxSlip = Math.Abs(at - due);
                        capturePeak[i] = block-start[i]+1;
                    }
                    if (previous != 0) captureGap[i] = Math.Max(captureGap[i],at-previous);
                    previous = at;
                    if (offset+n == pcm.Length)
                    {
                        End[i] = at+(n+31)/32;
                        captureSlip[i] = maxSlip;
                    }
                    capture(frame);
                }
                else
                {
                    // Limit catch-up during silence to one block. Keep the
                    // original packet clock within each recorded utterance.
                    due = Math.Max(due, Clock.ElapsedMilliseconds - 40);
                    capture(silence);
                }
                due += 40;
                var remaining = due-Clock.ElapsedMilliseconds;
                if (remaining > 0 && stop.WaitOne((int)remaining)) return;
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
                    Interlocked.Exchange(ref images,0);
                    break;
                case "response.function_call_arguments.done":
                    if (Calls >= clips.Length || Calls != current || Calls+1 != utterances || pending != null || Volatile.Read(ref images) == 0 ||
                        End[Calls] == 0 || blocks < start[Calls]+Length(Calls) ||
                        e.GetProperty("name").GetString() != "propose_steps")
                        throw new BoardException("unexpected proposal or incomplete media");
                    if (trial != Trial.Board)
                    {
                        // Only the requested proposals may reach a real
                        // desktop. A mismatch fails before execution.
                        var json = e.GetProperty("arguments").GetString();
                        var plan = json == null ? null : DesktopPlan.Decode(json);
                        if (trial == Trial.Launch)
                        {
                            if (plan?.Steps is not [var step] || !ExpectedLaunch(Calls,step))
                                throw new BoardException($"turn {Calls+1} unexpected launch proposal, " +
                                    (plan?.Steps is [var other] ? other.Action.ToString() : "missing or extra steps"));
                        }
                        else if (trial == Trial.Draft)
                        {
                            if (plan?.Steps is not [var edit] || !ExpectedEdit(Calls,edit))
                                throw new BoardException($"turn {Calls+1} unexpected edit, {DraftIssue(Calls,json,plan)}");
                        }
                        else if (Calls < 2) CheckBoardPlan(plan,Calls==0,strict:true);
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
                if (live != null) await (upload = live.SendAsync(json,ct)).ConfigureAwait(false);
                Interlocked.Increment(ref images);
                return;
            }
            if (type == "conversation.item.create")
            {
                if (pending == null || e.GetProperty("item").GetProperty("call_id").GetString() != pending)
                    throw new BoardException("unmatched receipt");
                pending = null;
            }
            int i = current;
            long? finalLag = null;
            if (type == "input_audio_buffer.append")
            {
                var audio = e.GetProperty("audio").GetBytesFromBase64();
                // Advance can leave a few queued silence packets from the
                // preceding turn before the producer sees the new index.
                int first = Volatile.Read(ref start[i]);
                int block = blocks++;
                int offset = first < 0 ? -FrameSize : (block-first)*FrameSize;
                int n = offset < 0 ? 0 : Math.Clamp(clips[i].Length-offset,0,FrameSize);
                if (audio.Length != FrameSize || audio.AsSpan(n).ContainsAnyExcept((byte)0) ||
                    n > 0 && !audio.AsSpan(0,n).SequenceEqual(clips[i].AsSpan(offset,n)))
                    throw new BoardException("unexpected audio");
                if (n > 0)
                {
                    if (offset == 0) sendSlip = 0;
                    long lag = Clock.ElapsedMilliseconds - clipOrigin[i] - offset/32;
                    if (Math.Abs(lag) >= sendSlip)
                    {
                        sendSlip = Math.Abs(lag);
                        peak = device!.LastHandoff;
                        peakBlock = block-first+1;
                        peakCaptureLag = lag - (long)Math.Round(Stopwatch.GetElapsedTime(peak.Captured).TotalMilliseconds);
                    }
                    if (offset + n == clips[i].Length) finalLag = lag;
                }
            }
            if (live != null) await live.SendAsync(json,ct).ConfigureAwait(false);
            if (finalLag is { } atEnd) ReportTiming(i,atEnd);
            if (live != null) return;
            if (type == "session.update") Emit(new { type="session.updated" });
            if (type == "response.create")
            {
                // Exercise the visible explanation that used to wrap under
                // the new waveform between a local onset and remote VAD.
                object[] explanation = trial==Trial.Handoff && Calls==1
                    ? [new { type="message", content=new[] { new { type="text", text="已标出棋盘中心，先不下子。" } } }]
                    : [];
                var summary = new { id="summary"+Calls,status="completed",output=explanation };
                Emit(new { type="response.created",response=summary });
                Emit(new { type="response.done",response=summary });
            }
            if (type != "input_audio_buffer.append" || Volatile.Read(ref start[i]) < 0) return;
            string item_id = "speech"+i, id = "answer"+i, call_id = "call"+i, name = "propose_steps";
            // Delay just the simulated second start so the real local
            // detector must remove the guide before the server speaks.
            var onset = trial==Trial.Handoff && i==1 ? Math.Min(25,Length(i)) : 5;
            if (blocks == start[i]+onset) Emit(new { type="input_audio_buffer.speech_started",item_id });
            if (blocks != start[i]+Length(i)+4) return;
            Emit(new { type="input_audio_buffer.speech_stopped",item_id });
            Emit(new { type="input_audio_buffer.committed",item_id });
            Emit(new { type="response.created",response=new { id } });
            var arguments = trial == Trial.Launch ? LaunchProposal(i) : trial == Trial.Draft ? EditProposal(i) : i switch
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
