using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;

static class FrameTimingTests
{
    static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Hold an audio write until the first image expires, then hold the next
    // image in flight. The real session code owns all scheduling and framing.
    sealed class Wire(bool moss) : IMossWire
    {
        internal readonly Channel<string> Events = Channel.CreateUnbounded<string>();
        internal readonly ConcurrentQueue<int> Uploaded = [];
        internal readonly TaskCompletionSource Stalled = Signal(), FreeAudio = Signal();
        internal readonly TaskCompletionSource Sending = Signal(), FreeFrame = Signal();
        internal int Audio;
        internal bool Overlap;
        int active;
        public Task<string> ReceiveAsync(CancellationToken ct) => Events.Reader.ReadAsync(ct).AsTask();
        public Task SendBinaryAsync(byte[] data, CancellationToken ct) => Media(data[0] == 0 ? -1 : data[^1],ct);
        public Task SendAsync(string json, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var kind = root.GetProperty(moss ? "action" : "type").GetString();
            if (kind == "input_audio_buffer.append") return Media(-1,ct);
            if (kind == "input_image_buffer.append") return Media(root.GetProperty("image").GetBytesFromBase64()[2],ct);
            var reply = kind switch
            {
                "attach_session" => """{"action":"session_attached","data":{"memory_scope":"session","delegation":"none"}}""",
                "session.update" when moss => """{"action":"session.updated","data":{"tools":["propose_steps"]}}""",
                "session.update" => """{"type":"session.updated"}""",
                "media.configure" => """{"action":"media.configured","data":{"video":{"stream":{"codec":"vp8","fps":5,"max_long_side":960,"bitrate_kbps":1200}}}}""",
                "session.close" => """{"action":"session.closed","data":{}}""",
                _ => null
            };
            if (reply != null) Events.Writer.TryWrite(reply);
            return Task.CompletedTask;
        }

        async Task Media(int marker, CancellationToken ct)
        {
            if (Interlocked.Increment(ref active) != 1) Overlap = true;
            try
            {
                if (marker < 0)
                {
                    // Qwen requires one completed PCM append before any image.
                    if (++Audio != (moss ? 1 : 2)) return;
                    Stalled.TrySetResult();
                    await FreeAudio.Task.WaitAsync(ct);
                }
                else
                {
                    Sending.TrySetResult();
                    await FreeFrame.Task.WaitAsync(ct);
                    Uploaded.Enqueue(marker);
                }
            }
            finally { Interlocked.Decrement(ref active); }
        }
    }

    internal static async Task Run(Action<bool,string> check)
    {
        // A single scheduler models capture and send sharing the WPF dispatcher.
        var pair = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default,1);
        try
        {
            await Task.Factory.StartNew(() => PcmBurst(check), CancellationToken.None,
                TaskCreationOptions.None, pair.ExclusiveScheduler).Unwrap();
        }
        finally { pair.Complete(); }
        await Revisions(false,check);
        await Revisions(true,check);
        foreach (var (moss,cancel) in new[]{(false,false),(true,false),(false,true),(true,true)})
        {
            var name = moss ? "MOSS" : "Qwen";
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var ct = stop.Token;
            var wire = new Wire(moss);
            if (!moss) wire.Events.Writer.TryWrite("""{"type":"session.created"}""");
            var mic = Channel.CreateUnbounded<byte[]>();
            mic.Writer.TryWrite(new byte[1280]);
            mic.Writer.TryWrite(new byte[1280]);
            var reports = Channel.CreateUnbounded<FrameTiming>();
            var dropped = Signal();
            var sampled = Signal();
            var hearing = Signal();
            var sentBoth = Signal();
            var unblock = Signal();
            int captures = 0, levels = 0, sent = 0;
            if (cancel) wire.FreeAudio.TrySetResult();
            async Task<byte[]> Snapshot(CancellationToken token)
            {
                await wire.Stalled.Task.WaitAsync(token);
                return [255,216,(byte)(++captures == 1 ? 1 : 2),255,217];
            }
            var input = new LiveCapture(mic.Reader.ReadAllAsync(),Snapshot,()=>true,()=>{},_=>{})
            {
                Level = _ => { if (++levels == 3) sampled.TrySetResult(); },
                Phase = phase => { if (phase == VoicePhase.Hearing) hearing.TrySetResult(); },
                Observed = uploaded =>
                {
                    if (!uploaded) dropped.TrySetResult();
                    else if (++sent == 2) sentBoth.TrySetResult();
                },
                FrameSent = frame =>
                {
                    reports.Writer.TryWrite(frame);
                    if (frame.Sequence != 1) return;
                    unblock.Task.Wait(ct);
                    throw new InvalidOperationException("Simulated diagnostic failure");
                }
            };
            var worker = moss
                ? new MossTurn(wire).ConverseDesktopAsync(input,(_,_)=>Task.FromResult(Outcome.Done),
                    (jpeg,_,_)=>[0x10,0,0,0x9d,1,0x2a,12,0,9,0,jpeg[2]],ct)
                : new QwenTurn(wire).ConverseDesktopAsync(input,(_,_)=>Task.FromResult(Outcome.Done),ct);
            try
            {
                if (cancel)
                {
                    await wire.Sending.Task.WaitAsync(ct);
                    stop.Cancel();
                    continue;
                }
                await dropped.Task.WaitAsync(ct);
                check(!wire.Sending.Task.IsCompleted && sent == 0 && !reports.Reader.TryPeek(out _),
                    $"{name} expires a queued image without posting it or reporting a write");
                wire.FreeAudio.TrySetResult();
                await wire.Sending.Task.WaitAsync(ct);
                mic.Writer.TryWrite(new byte[1280]);
                await sampled.Task.WaitAsync(ct);
                await Task.Delay(35,ct);
                check(!reports.Reader.TryPeek(out _) && sent == 0,
                    $"{name} keeps sampling PCM while a slow image write remains unreported");
                wire.FreeFrame.TrySetResult();
                var first = await reports.Reader.ReadAsync(ct);
                check(first.Sequence == 1 && first.CaptureStarted <= first.CaptureCompleted &&
                    first.CaptureCompleted <= first.EncodeCompleted && first.EncodeCompleted <= first.SendStarted &&
                    first.UploadDuration.TotalMilliseconds >= 20 && first.Age >= first.UploadDuration,
                    $"{name} records monotonic capture, encoding, queue and socket completion times");
                wire.Events.Writer.TryWrite(moss ? """{"action":"input.speech.started","data":{}}"""
                    : """{"type":"input_audio_buffer.speech_started","item_id":"next"}""");
                await hearing.Task.WaitAsync(ct);
                mic.Writer.TryWrite(new byte[1280]);
                await sentBoth.Task.WaitAsync(ct);
                check(!wire.Overlap && wire.Audio == 4 && wire.Uploaded.SequenceEqual([2,2]) &&
                    !reports.Reader.TryPeek(out _), $"{name} keeps processing speech and uploads with a blocked observer");
                unblock.TrySetResult();
                var second = await reports.Reader.ReadAsync(ct);
                check(second.Sequence == 2 && Stopwatch.GetElapsedTime(first.SendCompleted,second.SendStarted)
                    >= TimeSpan.FromSeconds(1), $"{name} ordered reports survive an observer error and preserve static pacing");
            }
            finally
            {
                unblock.TrySetResult();
                stop.Cancel();
                try { await worker; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                if (cancel) check(sent == 0 && wire.Uploaded.IsEmpty && !reports.Reader.TryPeek(out _),
                    $"{name} cancellation during a socket write reports no successful upload");
            }
        }
    }

    static async Task PcmBurst(Action<bool,string> check)
    {
        // A 1.6 s dispatcher pause makes forty 40 ms blocks ready at once.
        // A healthy sender must have an opportunity to run before block 26.
        static PcmStream Source()
        {
            var mic = Channel.CreateUnbounded<byte[]>();
            for (byte i = 0; i < 40; i++)
            {
                var block = new byte[1280];
                block[0] = i;
                mic.Writer.TryWrite(block);
            }
            return new(new LiveCapture(mic.Reader.ReadAllAsync(),_=>throw new InvalidOperationException(),
                ()=>true,()=>{},_=>{}));
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = Source();
        var sent = new List<int>();
        async Task Send()
        {
            await foreach (var block in source.ReadAll(stop.Token))
            {
                sent.Add(block[0]);
                if (sent.Count == 40) return;
                await Task.Yield();
            }
        }
        var sender = Send();
        var capture = source.ListenAsync(stop.Token);
        await Task.WhenAny(sender,capture);
        stop.Cancel();
        try { await Task.WhenAll(sender,capture); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        check(sent.SequenceEqual(Enumerable.Range(0,40)) && source.Captured == 40 * 640,
            "PCM catch-up on a shared dispatcher delivers every block in order");

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stalled = Source();
        bool overflow = false;
        try { await stalled.ListenAsync(limit.Token); }
        catch (InvalidDataException e) when (e.Message == "Audio sender fell behind") { overflow = true; }
        check(overflow && stalled.Captured == 26 * 640,
            "a stalled sender still fails on the first block beyond the 25-block limit");
    }

    static async Task Revisions(bool moss, Action<bool,string> check)
    {
        var name = moss ? "MOSS" : "Qwen";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = stop.Token;
        var wire = new Wire(moss);
        if (!moss) wire.Events.Writer.TryWrite("""{"type":"session.created"}""");
        wire.FreeFrame.TrySetResult();
        var mic = Channel.CreateUnbounded<byte[]>();
        mic.Writer.TryWrite(new byte[1280]);
        mic.Writer.TryWrite(new byte[1280]);
        var reports = Channel.CreateUnbounded<FrameTiming>();
        var encoded = Signal();
        var shots = new List<long>();
        long revision = 0;
        bool changedWhileQueued = false;
        async Task<byte[]> Snapshot(CancellationToken token)
        {
            await wire.Stalled.Task.WaitAsync(token);
            shots.Add(Stopwatch.GetTimestamp());
            if (!moss && shots.Count == 2) Interlocked.Increment(ref revision);
            return [255,216,(byte)Math.Min(3,shots.Count),255,217];
        }
        byte[] Encode(byte[] jpeg, int side, int limit)
        {
            if (jpeg[2] == 2) Interlocked.Increment(ref revision);
            return [0x10,0,0,0x9d,1,0x2a,12,0,9,0,jpeg[2]];
        }
        var input = new LiveCapture(mic.Reader.ReadAllAsync(),Snapshot,()=>true,()=>{},_=>{})
        {
            ScreenRevision = () =>
            {
                long value = Interlocked.Read(ref revision);
                if (shots.Count == 1) encoded.TrySetResult();
                return value;
            },
            Observed = uploaded =>
            {
                if (shots.Count == 1)
                {
                    changedWhileQueued = !uploaded && Interlocked.Read(ref revision) == 1;
                    mic.Writer.TryWrite(new byte[1280]);
                }
                // A to B to A between samples, with identical bytes and no new speech.
                if (uploaded && shots.Count == 3) Interlocked.Add(ref revision,2);
            },
            FrameSent = timing => reports.Writer.TryWrite(timing)
        };
        var worker = moss
            ? new MossTurn(wire).ConverseDesktopAsync(input,(_,_)=>Task.FromResult(Outcome.Done),Encode,ct)
            : new QwenTurn(wire).ConverseDesktopAsync(input,(_,_)=>Task.FromResult(Outcome.Done),ct);
        FrameTiming first, second;
        try
        {
            await encoded.Task.WaitAsync(ct);
            Interlocked.Increment(ref revision);
            wire.FreeAudio.TrySetResult();
            first = await reports.Reader.ReadAsync(ct);
            second = await reports.Reader.ReadAsync(ct);
        }
        finally
        {
            stop.Cancel();
            try { await worker; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
        check(changedWhileQueued && wire.Uploaded.SequenceEqual([3,3]) && wire.Audio == 3 && !wire.Overlap,
            $"{name} drops images invalidated behind PCM and during encoding without disrupting audio");
        check(Stopwatch.GetElapsedTime(shots[1],shots[2]).TotalMilliseconds >= 100 && first.Sequence == 1,
            $"{name} paces invalidated samples without consuming frame numbers");
        check(second.Sequence == 2 && (!moss || second.CaptureStarted <= shots[3]) &&
            Stopwatch.GetElapsedTime(first.SendCompleted,second.SendStarted).TotalMilliseconds >= (moss ? 180 : 1000),
            $"{name} refreshes an identical frame after A to B to A at the permitted cadence");
    }
}
