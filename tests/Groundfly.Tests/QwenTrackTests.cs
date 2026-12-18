using Groundfly.Core;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

static partial class ConversationTests
{
    // In-process, deliberately independent sinks for transport contract tests.
    // These fixtures do not exercise ICE, codecs, a browser or a cloud service.
    sealed class TrackPeer(int holdFrame = 0, bool playback = false) : IQwenLiveConnection, IQwenSpokenConnection
    {
        internal readonly Script Events = new();
        internal readonly ConcurrentQueue<QwenAudioBlock> Audio = new();
        internal readonly ConcurrentQueue<QwenVideoFrame> Video = new();
        internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseVideo = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Detaches, Aborted, Attempts, Silences;
        public bool Playback => playback;
        internal bool RequestsPlayback;
        CancellationToken pendingVideo;
        internal bool TurnConfigured, ControlsAfterDetach;

        public async Task<string> ReceiveAsync(CancellationToken ct)
        {
            var packet = await Events.ReceiveAsync(ct);
            return packet == "disconnected" ? throw new IOException("simulated peer disconnect") : packet;
        }

        public Task SendAsync(string json, CancellationToken ct)
        {
            using var message = JsonDocument.Parse(json);
            var data = message.RootElement;
            string? type = data.GetProperty("type").GetString();
            if (type == "session.update")
            {
                var session = data.GetProperty("session");
                if (session.TryGetProperty("audio", out _)) throw new InvalidDataException("PCM settings on a media track");
                if (!TurnConfigured)
                {
                    TurnConfigured = true;
                    var modes = session.GetProperty("modalities").EnumerateArray().Select(m=>m.GetString()).ToArray();
                    RequestsPlayback = modes.SequenceEqual(["text","audio"]);
                    if (!RequestsPlayback && !modes.SequenceEqual(["text"]) || session.TryGetProperty("voice",out _))
                        throw new InvalidDataException("Unexpected playback configuration");
                }
                else ControlsAfterDetach = Volatile.Read(ref Detaches) == 1;
            }
            else if (type is not ("conversation.item.create" or "response.create"))
                throw new InvalidDataException("Unexpected media or control event");
            return Events.SendAsync(json,ct);
        }

        public async Task SendAudioAsync(QwenAudioBlock block, CancellationToken ct)
        {
            if (Events.BlockAudio is { } gate && block.FirstSample == 0)
            {
                Events.Blocked.TrySetResult();
                await gate.Task.WaitAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            Audio.Enqueue(block with { Pcm16 = block.Pcm16.ToArray() });
        }

        public async Task SendVideoAsync(QwenVideoFrame frame, CancellationToken ct)
        {
            if (Audio.IsEmpty) throw new InvalidOperationException("Video arrived before the first accepted PCM block");
            if (Interlocked.Increment(ref Attempts) == holdFrame)
            {
                pendingVideo = ct;
                Held.TrySetResult();
                try { await ReleaseVideo.Task.WaitAsync(ct); }
                catch (OperationCanceledException) { Interlocked.Increment(ref Aborted); throw; }
            }
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref Detaches) != 0) throw new InvalidOperationException("Video republished after detach");
            Video.Enqueue(frame with { Jpeg = frame.Jpeg.ToArray() });
        }

        public Task SilenceAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Silences);
            return Task.CompletedTask;
        }

        public Task SuspendVideoAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Held.Task.IsCompleted && !pendingVideo.IsCancellationRequested)
                throw new InvalidOperationException("Detached before cancelling the in-flight write");
            Interlocked.Increment(ref Detaches);
            return Task.CompletedTask;
        }
    }

    static async Task TrackChecks(Action<bool,string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var ct = timeout.Token;
        var peer = new TrackPeer();
        foreach (var vad in new[]{ QwenVad.SemanticEc, QwenVad.SemanticEcShort })
        {
            bool rejected = false;
            try
            {
                await new QwenTurn(peer).ConverseDesktopAsync(Source(peer.Events,_=>{}),
                    (_,_)=>throw new InvalidOperationException(),ct,vad:vad);
            }
            catch (ArgumentException error) when (error.ParamName == "vad") { rejected = true; }
            check(rejected && peer.Events.Sent.IsEmpty, $"independent tracks reject unsupported {vad} before session initialization");
        }
        await TrackPlayback(check,ct);
        await CancelTrackWarmup(check,ct);
        await TrackSingle(check,ct);
        await TrackWarmup(check,ct);
        await LiveAudioBoundary(check);
        await IndependentTracks(check,ct);
        await TrackHandoff(check,ct);
        await TrackDisconnect(check,ct);
        await LateSocketImage(check,ct);
    }

    static async Task CancelTrackWarmup(Action<bool,string> check, CancellationToken ct)
    {
        foreach (var once in new[] { false, true })
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var peer = new TrackPeer();
            var events = peer.Events;
            events.BlockAudio = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var input = Source(events,_=>{}) with
            {
                Timeline = new(),
                Snapshot = _ =>
                {
                    Interlocked.Increment(ref captures);
                    return Task.FromResult<byte[]>([255,216,255,217]);
                }
            };
            var turn = new QwenTurn(peer);
            Task run = once ? turn.ListenPlanAsync(input.Audio,[255,216,255,217],input.Status,stop.Token)
                : turn.ConverseDesktopAsync(input,(_,_)=>throw new InvalidOperationException(),stop.Token);
            events.Open();
            events.Pcm.Writer.TryWrite(Quiet);
            await events.Blocked.Task.WaitAsync(ct);
            stop.Cancel();
            bool cancelled = false;
            try { await run.WaitAsync(ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { cancelled = true; }
            check(cancelled && events.MicClosed && peer.Audio.IsEmpty && captures == 0 &&
                peer.Attempts == 0 && peer.Video.IsEmpty && input.Timeline!.Latest == null &&
                peer.Detaches == (once ? 0 : 1) && events.Sent.SequenceEqual(["session.update"]),
                $"cancelling a stalled first PCM write closes the microphone with no capture or video (one-off={once})");
        }
    }

    static async Task TrackSingle(Action<bool,string> check,CancellationToken ct)
    {
        var peer=new TrackPeer(holdFrame:1);
        var events=peer.Events;
        events.BlockAudio=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var input=Source(events,_=>{});
        byte[] image=[255,216,255,217];
        var request=new QwenTurn(peer).ListenPlanAsync(input.Audio,image,input.Status,ct);
        events.Pcm.Writer.TryWrite(Quiet);
        events.Reply("""{"type":"session.created"}""");
        await events.WaitFor("session.update",1,ct);
        check(peer.Audio.IsEmpty && peer.Video.IsEmpty && events.Detector=="semantic_vad",
            "one-off speech waits for RTC session readiness without manual configuration");
        events.Reply("""{"type":"session.updated"}""");
        await events.Blocked.Task.WaitAsync(ct);
        check(peer.Audio.IsEmpty && peer.Attempts==0, "one-off RTC holds the still until the first PCM write succeeds");
        events.BlockAudio.TrySetResult();
        await peer.Held.Task.WaitAsync(ct);
        events.Begin("one");
        events.Pcm.Writer.TryWrite(Sound);
        await events.WaitUntil(()=>peer.Audio.Count==2,ct);
        check(peer.Video.IsEmpty && peer.Attempts==1 && peer.Audio.First().Pcm16.Span.SequenceEqual(Quiet),
            "a blocked one-off still cannot stall the next microphone block");
        peer.ReleaseVideo.TrySetResult();
        await events.WaitUntil(()=>peer.Video.Count==1,ct);
        events.End("one");
        Proposal(events,"one");
        var result=await request.WaitAsync(ct);
        check(result?.Steps.Count==2 && peer.Video.Single().Jpeg.Span.SequenceEqual(image) &&
            peer.Audio.Last().FirstSample==Quiet.Length/2 && events.Sent.SequenceEqual(["session.update"]),
            "one-off speech sends the single authorized still over RTC and respects the VAD boundary");
    }

    static async Task TrackWarmup(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer = new TrackPeer();
        var events = peer.Events;
        events.BlockAudio = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int revokedAtCapture = 0;
        long revision = 0;
        var input = Source(events,_=>{}) with
        {
            Timeline = new(),
            CanShare = () => Volatile.Read(ref revokedAtCapture) == 0,
            ScreenRevision = () => revision,
            Observed = sent => { if (sent && peer.Video.Count == 2) revision++; },
            Snapshot = _ =>
            {
                if (peer.Audio.IsEmpty) throw new InvalidOperationException("Captured before the first PCM write");
                // Same static pixels with a new source generation. Simulate
                // a permission loss during a subsequent fresh capture.
                if (peer.Video.Count == 4) Interlocked.Exchange(ref revokedAtCapture,1);
                return Task.FromResult<byte[]>([255,216,255,217]);
            }
        };
        var run = new QwenTurn(peer).ConverseDesktopAsync(input,(_,_)=>throw new InvalidOperationException(),stop.Token);
        events.Open();
        events.Pcm.Writer.TryWrite(Quiet);
        await events.Blocked.Task.WaitAsync(ct);
        check(peer.Audio.IsEmpty && peer.Attempts == 0 && input.Timeline!.Latest == null,
            "desktop capture waits for PCM acceptance, not just the first microphone sample");
        events.BlockAudio.TrySetResult();
        bool revoked = false;
        try { await run.WaitAsync(ct); }
        catch (InvalidOperationException error) when (error.Message == "Capture permission ended") { revoked = true; }
        finally { stop.Cancel(); }
        var frames = peer.Video.ToArray();
        check(peer.Audio.Single().Pcm16.Span.SequenceEqual(Quiet) && frames.Select(f => f.Revision).SequenceEqual([0L,0,1,1]) &&
            frames.Zip(frames.Skip(1)).All(pair => pair.First.Jpeg.Span.SequenceEqual(pair.Second.Jpeg.Span) &&
                Stopwatch.GetElapsedTime(pair.First.CaptureStarted,pair.Second.CaptureStarted).TotalMilliseconds >= 500),
            "one quiet PCM block unlocks both initial and replacement video frames without waiting for speech");
        check(revoked && peer.Detaches == 1 && peer.Attempts == 4 && input.Timeline!.Latest?.Sequence == 4 &&
            events.MicClosed, "a permission loss during capture cannot publish or bind another static track frame");
    }

    // Continuous microphone input has PCM after a VAD commit. A still or
    // finite recording should continue to work with one quiet block.
    static async Task LiveAudioBoundary(Action<bool,string> check)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=stop.Token;
        var peer=new TrackPeer();
        var device=new Device();
        var sampled=new ConcurrentQueue<bool>();
        int captured=0;
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var duringReply=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterReply=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var voice=new TaskVoice((_,_,_)=>Task.CompletedTask);
        var source=Source(peer.Events,_=>{}) with
        {
            Audio=device, Observed=sent=>sampled.Enqueue(sent),
            TaskVoice=voice, TaskOnTracks=true,
            CanSendAudioOffThread=()=>true, ReadMicrophoneOffThread=true,
            Snapshot=async token=>
            {
                int n=Interlocked.Increment(ref captured);
                if (n==2) { hold.TrySetResult(); await release.Task.WaitAsync(token); }
                if (n==5) { duringReply.TrySetResult(); await afterReply.Task.WaitAsync(token); }
                return [255,216,(byte)n,255,217];
            }
        };
        using var media=new LiveMedia(peer,source,desktop:true);
        var pump=media.ListenAsync(ct);
        var send=media.AudioAsync(ct);
        var screen=media.ScreensAsync(ct);
        async Task Blocks(int count)
        {
            int expected=peer.Audio.Count+count;
            for(int i=0;i<count;i++) device.Push(Quiet);
            await peer.Events.WaitUntil(()=>peer.Audio.Count==expected,ct);
        }
        try
        {
            await Blocks(3);
            check(peer.Video.IsEmpty && Volatile.Read(ref captured)==0,
                "a continuous microphone leaves a short audio lead before the first video frame");
            await Blocks(1);
            await hold.Task.WaitAsync(ct);
            check(media.EndSpeech() && peer.Video.Count==1, "the utterance seals the first submitted picture");
            await Blocks(3);
            media.NewAudioBuffer(null);
            await Blocks(3);
            release.TrySetResult();
            await peer.Events.WaitUntil(()=>sampled.Count>=3,ct);
            check(peer.Video.Count==1 && sampled.Skip(1).All(ok=>!ok),
                "an in-flight frame and PCM from before commit cannot release the next video buffer");
            await Blocks(1);
            await duringReply.Task.WaitAsync(ct);
            check(peer.Video.Count==1 && peer.Audio.Count==11 && sampled.Count==4,
                "local observation and audio continue without publishing desktop video during an outstanding VAD reply");
            media.AcceptScreens();
            afterReply.TrySetResult();
            await peer.Events.WaitUntil(()=>peer.Video.Count>=2,ct);
            check(peer.Video.ElementAt(1).Jpeg.Span[2]>=6,
                "a capture begun during inference cannot be published after response.done");

            media.EndSpeech();
            media.NewAudioBuffer(null);
            await Blocks(4);
            await peer.Events.WaitUntil(()=>sampled.Count>=8,ct);
            check(peer.Video.Count==2,"a full PCM lead alone cannot release the new video buffer");
            media.AcceptScreens(newUtterance:true);
            await peer.Events.WaitUntil(()=>peer.Video.Count>=3,ct);
            check(peer.Video.ElementAt(2).Jpeg.Span[2]>=9,"an accepted correction can resume video before the retired reply drains");

            voice.Begin("Review the title");
            var planner=voice.Control.TrackPlanner=new QwenTrackPlanner(voice.Goal,voice.Control,media,"invite",()=>true);
            planner.Start();
            var first=new Collaboration.Turn(new object(),1,voice.Goal,"title",null,"Initial");
            var request=planner.ProposeAsync(first,[255,216,255,217],()=>{},ct);
            await peer.Events.WaitFor("response.create",1,ct);
            int sent=peer.Video.Count, samples=sampled.Count;
            check(sent>=4 && planner.Unbound && !planner.AllowsImage(Stopwatch.GetTimestamp()) && planner.Begin("reply"),
                "explicit continuations get fresh video before response.create and hold it even before response.created");
            await Blocks(4);
            check(!planner.Finish(JsonSerializer.SerializeToElement(new { id="other" }),[]),
                "an unrelated response.done cannot drain a task request");
            await peer.Events.WaitUntil(()=>sampled.Count>=samples+3,ct);
            check(peer.Video.Count==sent && peer.Audio.Count==19 && !request.IsCompleted,
                "task inference holds publication while microphone, local observation and control events remain live");
            var entry=new { type="function_call",status="completed",name="propose_steps",call_id="wait",
                arguments="""{"steps":[{"action":"wait","value":"Check the title"}]}""" };
            var args=JsonSerializer.SerializeToElement(new { response_id="reply",entry.name,entry.call_id,entry.arguments });
            var end=JsonSerializer.SerializeToElement(new { id="reply",status="completed",output=new[]{entry} });
            long done=Stopwatch.GetTimestamp();
            check(planner.Record(args) && planner.Finish(end,[]) && (await request)?.Action=="wait",
                "only the task response's own confirmed tool can finish its continuation");
            await peer.Events.WaitUntil(()=>peer.Video.Count>sent,ct);
            check(peer.Video.ElementAt(sent).CaptureStarted>=done,
                "the waiting task sees only freshly captured video after its response.done");
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(pump,send,screen); }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        }
    }

    static async Task IndependentTracks(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer = new TrackPeer(holdFrame:3);
        var events = peer.Events;
        var timeline = new ScreenTimeline();
        var seals = new ConcurrentQueue<int>();
        var proposals = new ConcurrentQueue<(int Sequence,FrameCheck Check)>();
        var phases = new ConcurrentQueue<VoicePhase>();
        LiveIntent? turn = null;
        int captures = 0;
        var input = Source(events,_=>{}) with
        {
            CompleteEditsLocally = true,
            Timeline = timeline,
            ScreenRevision = () => 21,
            Snapshot = _ => Task.FromResult<byte[]>([255,216,(byte)Interlocked.Increment(ref captures),255,217]),
            UtteranceStarted = () => turn = new(timeline,21),
            InputCommitted = () =>
            {
                turn!.Seal();
                seals.Enqueue(turn.Progress.Frame?.Sequence ?? -1);
            },
            Phase = phases.Enqueue
        };
        var run = new QwenTurn(peer).ConverseDesktopAsync(input,async (plan,token) =>
        {
            var current = turn!;
            var result = current.Ready(plan,21);
            proposals.Enqueue((current.Locate(1,21).Frame.Sequence,result));
            if (proposals.Count == 1) await Task.Delay(Timeout.Infinite,token);
            return Outcome.Done;
        },stop.Token);
        try
        {
            events.Pcm.Writer.TryWrite(Quiet);
            events.Reply("""{"type":"session.created"}""");
            await events.WaitFor("session.update",1,ct);
            check(peer.TurnConfigured && !peer.RequestsPlayback && events.Detector == "semantic_vad" && events.SilenceMs == null &&
                peer.Audio.IsEmpty && peer.Video.IsEmpty && captures == 0,
                "tracks negotiate desktop tools and VAD before taking audio or screenshots");
            events.Reply("""{"type":"session.updated"}""");
            await events.WaitUntil(() => timeline.Latest?.Sequence == 1 && peer.Audio.Count == 1,ct);
            events.Begin("a");
            events.Reply("""{"type":"input_audio_buffer.speech_stopped","item_id":"a"}""");
            await events.WaitUntil(() => phases.Contains(VoicePhase.Thinking),ct);
            await events.WaitUntil(() => timeline.Latest?.Sequence == 2,ct);
            events.Reply("""{"type":"input_audio_buffer.committed","item_id":"a"}""");
            events.Created("a");
            await peer.Held.Task.WaitAsync(ct);
            Proposal(events,"a",created:true);
            await events.WaitUntil(() => proposals.Count == 1,ct);
            check(seals.SequenceEqual([1]) && proposals.Single() == (1,FrameCheck.Review),
                "RTC keeps publishing through inference without rebinding a late image to the closed turn");
            var video = peer.Video.ToArray();
            check(video.Length == 2 && video[0].Revision == 21 && video[0].Jpeg.Span[2] == 1 && video[1].Jpeg.Span[2] == 2 &&
                Stopwatch.GetElapsedTime(video[0].CaptureStarted,video[1].CaptureStarted).TotalMilliseconds >= 500,
                "track video carries local capture identity and cannot exceed two frames per second");
            events.Pcm.Writer.TryWrite(Sound);
            events.Pcm.Writer.TryWrite(Sound);
            await events.WaitFor("conversation.item.create",1,ct);
            await events.WaitUntil(() => peer.Audio.Count == 3,ct);
            check(peer.Audio.Select(b => b.FirstSample).SequenceEqual([0L,640,1280]) &&
                peer.Audio.First().Pcm16.Span.SequenceEqual(Quiet) && peer.Audio.Last().Pcm16.Span.SequenceEqual(Sound) &&
                events.Receipts.SequenceEqual(["Stopped"]) && peer.Aborted == 0,
                "a stalled video sink leaves PCM, local cancellation and the tool receipt independent");
            events.Begin("b");
            events.End("b");
            Proposal(events,"b");
            await events.WaitFor("conversation.item.create",2,ct);
            check(proposals.Last().Sequence == 2 && events.Receipts.SequenceEqual(["Stopped","Done"]) &&
                events.Sent.SequenceEqual(["session.update","conversation.item.create","conversation.item.create"]),
                "the corrected desktop request uses the ordinary event protocol, without double media appends");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        check(peer.Detaches == 1 && peer.Aborted == 1 && peer.Silences == 0 && events.MicClosed && timeline.Latest?.Sequence == 2,
            "cancellation detaches the outgoing video and never publishes a blocked write");
    }

    static async Task TrackHandoff(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer = new TrackPeer(holdFrame:2, playback:true);
        var events = peer.Events;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var voice = new TaskVoice((_,_,token)=>
        {
            entered.TrySetResult();
            return finish.Task.WaitAsync(token);
        });
        var input = Source(events,_=>{}) with { TaskVoice=voice, CompleteEditsLocally=true };
        var run = new QwenTurn(peer).ConverseDesktopAsync(input,(plan,_)=>
        {
            voice.Begin(plan.Steps.Single().Value);
            return Task.FromResult(Outcome.Done);
        },stop.Token,vad:QwenVad.Server);
        try
        {
            events.Open();
            events.Pcm.Writer.TryWrite(Quiet);
            await peer.Held.Task.WaitAsync(ct);
            events.Begin("invite");
            events.End("invite");
            Proposal(events,"invite",args:"""{"steps":[{"action":"collaborate","value":"陪我整理报告"}]}""");
            await events.WaitFor("session.update",2,ct);
            events.Reply("""{"type":"session.updated"}""");
            await entered.Task.WaitAsync(ct);
            events.Pcm.Writer.TryWrite(Quiet);
            await events.WaitUntil(() => peer.Audio.Count == 2 && peer.Aborted == 1,ct);
            check(events.Detector == "server_vad" && peer.Silences == 1 && peer.ControlsAfterDetach && peer.Attempts == 2 &&
                !events.MicClosed && events.Instructions!.Contains("control_task"),
                "handoff mutes playback and detaches the in-flight video before control-only mode while PCM stays live");
            finish.TrySetResult();
            await run.WaitAsync(ct);
            check(peer.Detaches == 1 && events.MicClosed && peer.Video.Count == 1,
                "a completed handoff does not reattach or detach twice");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task TrackDisconnect(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer = new TrackPeer(holdFrame:2);
        var events = peer.Events;
        var preview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int invoked = 0;
        bool revoked = false;
        var run = new QwenTurn(peer).ConverseDesktopAsync(Source(events,_=>{}),async (_,token)=>
        {
            invoked++;
            preview.TrySetResult();
            try { await Task.Delay(Timeout.Infinite,token); }
            finally { revoked = token.IsCancellationRequested; }
            return Outcome.Done;
        },stop.Token);
        events.Open();
        events.Pcm.Writer.TryWrite(Quiet);
        await peer.Held.Task.WaitAsync(ct);
        events.Begin("old");
        events.End("old");
        Proposal(events,"old");
        await preview.Task.WaitAsync(ct);
        events.Reply("disconnected");
        bool disconnected = false;
        try { await run.WaitAsync(ct); }
        catch (IOException error) when (error.Message == "simulated peer disconnect") { disconnected = true; }
        check(disconnected && revoked && invoked == 1 && events.MicClosed && events.Receipts.IsEmpty &&
            peer.Detaches == 1 && peer.Aborted == 1 && peer.Attempts == 2,
            "a peer disconnect cancels pending input and both media tracks with no retry or fabricated receipt");
    }

    // The first WSS image can already be writing while speech stops.
    // A completion before committed still cannot authorize that utterance.
    sealed class HeldSocket(Script events) : IRealtimeWire
    {
        internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Free = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string> ReceiveAsync(CancellationToken ct) => events.ReceiveAsync(ct);
        public async Task SendAsync(string json, CancellationToken ct)
        {
            if (json.Contains("input_image_buffer.append",StringComparison.Ordinal))
            {
                Held.TrySetResult();
                await Free.Task.WaitAsync(ct);
            }
            await events.SendAsync(json,ct);
        }
    }

    static async Task LateSocketImage(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var events = new Script();
        var socket = new HeldSocket(events);
        int actions = 0;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = Source(events,_=>{}) with
        {
            CompleteEditsLocally = true,
            InputCommitted = () => closed.TrySetResult(),
            Observed = sent => { if (sent) available.TrySetResult(); }
        };
        var run = new QwenTurn(socket).ConverseDesktopAsync(input,(_,_) =>
        {
            Interlocked.Increment(ref actions);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        try
        {
            events.Open();
            events.Pcm.Writer.TryWrite(Quiet);
            await socket.Held.Task.WaitAsync(ct);
            events.Begin("blind");
            events.Reply("""{"type":"input_audio_buffer.speech_stopped","item_id":"blind"}""");
            await closed.Task.WaitAsync(ct);
            socket.Free.TrySetResult();
            await available.Task.WaitAsync(ct);
            events.Reply("""{"type":"input_audio_buffer.committed","item_id":"blind"}""");
            Proposal(events,"old");
            events.Begin("fresh");
            events.End("fresh");
            Proposal(events,"new");
            await events.WaitFor("conversation.item.create",1,ct);
            check(actions == 1 && events.Receipts.SequenceEqual(["Done"]),
                "a WSS upload completed after speech_stopped can only support the later request");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
