using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Groundfly.Core;

public enum VoicePhase { Starting, Hearing, Interrupted, Thinking, Reviewing, Listening, RestartRequired }

// Emitted only after matching a complete Qwen reply to the active request.
// An interrupted proposal, an unrelated response and a late summary are silent.
public enum QwenReply { Proposal, Explanation, Empty, Invalid, Summary, LocalReceipt }

// Local Stopwatch ticks only. Sequence starts at one per connection and counts
// successful socket writes. The provider does not report which image it used.
// Snapshot includes JPEG creation. Encoding covers transport preparation
// (Qwen JSON or MOSS VP8), and upload ends when the socket write completes.
public readonly record struct FrameTiming(int Sequence, long CaptureStarted, long CaptureCompleted,
    long EncodeCompleted, long SendStarted, long SendCompleted)
{
    public TimeSpan CaptureDuration => Stopwatch.GetElapsedTime(CaptureStarted, CaptureCompleted);
    public TimeSpan EncodeDuration => Stopwatch.GetElapsedTime(CaptureCompleted, EncodeCompleted);
    public TimeSpan QueueDuration => Stopwatch.GetElapsedTime(EncodeCompleted, SendStarted);
    public TimeSpan UploadDuration => Stopwatch.GetElapsedTime(SendStarted, SendCompleted);
    public TimeSpan Age => Stopwatch.GetElapsedTime(CaptureStarted, SendCompleted);
}

// A continuous session owns exactly one microphone and one selected surface.
// Capture and UI callbacks run on the initiating synchronization context (WPF).
public sealed record LiveCapture(
    IAsyncEnumerable<byte[]> Audio,
    Func<CancellationToken, Task<byte[]>> Snapshot,
    Func<bool> CanShare,
    Action Interrupt,
    Action<string> Status)
{
    // Latch the user's current application at speech onset, independently of
    // caption availability. Never reroute a pending plan after a focus change.
    public TaskVoice? TaskVoice { get; init; }
    public Action? UtteranceStarted { get; init; }
    // Freeze the local view once the provider closes this utterance.
    // Independent of caption settings and subsequent tool delivery.
    public Action? InputCommitted { get; init; }
    // Opt in only if the approved surface can be checked without UI
    // objects. This check runs after the socket gate on every mic write.
    // By default capture, metering and focus still run on the UI thread.
    public Func<bool>? CanSendAudioOffThread { get; init; }
    // Explicitly allow live microphone reads, Level and the first half of
    // CaptureUtteranceStart to run off the UI thread as well. A matching
    // utterance still applies focus on the original context. Requires the
    // worker-safe permission check above and an actual MicrophoneInput.
    public bool ReadMicrophoneOffThread { get; init; }
    // Optionally snapshot the foreground on a local onset. This must have no
    // visible effect. A matching server start consumes the returned callback
    // instead of UtteranceStarted. Unconfirmed snapshots may be discarded.
    public Func<Action?>? CaptureUtteranceStart { get; init; }
    // A read-only, locally matched marker, independent of caption consent.
    public Action<TargetHint?>? ToolHint { get; init; }
    // Opt-in live captions are presentation only. A null value retires the hint.
    public Action<string?>? Caption { get; init; }
    // Only for normal end of speech. Corrections, cancellations and lost
    // focus must still clear the cue synchronously via Caption(null).
    public Action? CaptionCommitted { get; init; }
    // A final ASR result may follow the audio commit. Refresh only the
    // displayed words of this still-pending turn, never initiate another cue.
    public Action<string?>? CaptionCorrected { get; init; }
    // A verified desktop change already has a local status. Return the
    // function result to Qwen but need no second, generated acknowledgment.
    public bool CompleteEditsLocally { get; init; }
    // A separate F8 channel can withdraw an utterance before a proposal
    // exists. The sender and microphone remain connected for the next turn.
    public Func<CancellationToken,Task>? NextSkip { get; init; }
    internal Task WaitForSkip(CancellationToken ct) => NextSkip?.Invoke(ct) ?? Task.Delay(Timeout.Infinite,ct);
    public Action<VoicePhase>? Phase { get; init; }
    internal void Update(VoicePhase phase, string? fallback = null)
    {
        if (Phase != null) Phase(phase);
        else if (fallback != null) Status(fallback);
    }
    // Final ASR for the corresponding user turn only. A decision may
    // require human review on this evidence, never initiate an action.
    public Action<string?>? SpokenRequest { get; init; }
    public Action<double>? Level { get; init; }
    public Action<int>? Usage { get; init; }
    public Action<QwenReply>? ReplyCompleted { get; init; }
    public Action<bool>? Observed { get; init; }
    // An atomic generation counter, incremented even when focus returns to
    // the same window. This callback must never wait for the UI thread.
    public Func<long>? ScreenRevision { get; init; }
    // Synchronous evidence for this connection, independent of diagnostics.
    public ScreenTimeline? Timeline { get; init; }
    // Optional diagnostics run in order on a background thread. A slow
    // subscriber may receive the last measurements after the session ends.
    public Action<FrameTiming>? FrameSent { get; init; }

    internal async Task<byte[]> CaptureImage(CancellationToken ct)
    {
        try
        {
            var image = await Snapshot(ct).WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            QwenTurn.CheckImage(image);
            return image;
        }
        catch (Exception error)
        {
            ProviderErrors.AtStage(error, MediaStage.Capture, ct);
            throw;
        }
    }
}

// One lease for a single WebSocket. A cancellable SemaphoreSlim wait can
// need a pool turn even after it wins the semaphore. A channel wakes the
// waiting audio context directly and preserves cancellation while queued.
internal sealed class SocketGate : IDisposable
{
    readonly Channel<bool> available = Channel.CreateBounded<bool>(1);
    volatile AudioWorker? sender;
    internal SocketGate() => Release();
    internal void BindSender() => sender = SynchronizationContext.Current as AudioWorker;
    internal AudioWorker.Write Complete(Task write) => new(write,sender);
    internal ValueTask<bool> WaitAsync(CancellationToken ct) => available.Reader.ReadAsync(ct);
    internal async ValueTask<bool> WaitAsync(int milliseconds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (milliseconds == 0) return available.Reader.TryRead(out _);
        if (milliseconds == Timeout.Infinite) return await WaitAsync(ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(milliseconds);
        try { return await WaitAsync(deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }
    internal void Release()
    {
        if (!available.Writer.TryWrite(true)) throw new InvalidOperationException("Socket already released");
    }
    public void Dispose() => available.Writer.TryComplete();
}

// A queued image is replaceable once another local sample would be due.
// Bound only the wait for the shared sender. A slow encoder still gets a
// chance to send and an in-progress WebSocket write is never interrupted.
internal sealed class FrameWrite(long started, long captured, int waitMs, Func<long>? readRevision, long revision,
    ScreenTimeline.Observation? observation = null)
{
    long encoded, sending;
    internal long Sent { get; private set; }
    bool Current => readRevision == null || readRevision() == revision;
    internal ValueTask<bool> WaitAsync(SocketGate gate, CancellationToken ct, bool avoidQueue = false)
    {
        encoded = Stopwatch.GetTimestamp();
        // A desktop frame queued behind PCM could acquire the gate and
        // then hold it waiting for WPF. Resample after the normal interval.
        // A single approved picture has no replacement and must wait.
        int wait = avoidQueue && waitMs != Timeout.Infinite ? 0 : waitMs;
        return Current ? gate.WaitAsync(wait, ct) : ValueTask.FromResult(false);
    }
    // The continuation can run late even when WaitAsync won the semaphore.
    internal bool Begin()
    {
        sending = Stopwatch.GetTimestamp();
        return Current && (waitMs == Timeout.Infinite ||
            Stopwatch.GetElapsedTime(encoded, sending).TotalMilliseconds < waitMs);
    }
    // A timeout already spent the sampling interval. A revision change may
    // have taken no time at all, so wait out the remainder without the lock.
    internal Task PaceAfterDrop(CancellationToken ct)
    {
        int left = waitMs - (int)Stopwatch.GetElapsedTime(encoded).TotalMilliseconds;
        return left > 0 ? Task.Delay(left, ct) : Task.CompletedTask;
    }
    internal void Complete(CancellationToken ct = default)
    {
        Sent = Stopwatch.GetTimestamp();
        observation?.Publish(Sent, !ct.IsCancellationRequested && Current);
    }
    internal FrameTiming Measure(int sequence) => new(sequence, started, captured, encoded, sending, Sent);
}

internal sealed class FrameReports(Action<FrameTiming>? observer)
{
    int sequence;
    Task last = Task.CompletedTask;
    internal void Publish(FrameWrite frame)
    {
        if (observer == null) return;
        var timing = frame.Measure(++sequence);
        // Chain only numeric records after releasing the wire. Never enqueue
        // a screenshot, capture object or transport packet for diagnostics.
        last = last.ContinueWith(_ =>
        {
            try { observer(timing); }
            catch (Exception) { /* Diagnostics cannot end a live share. */ }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }
}

// A long-running async delegate alone goes back to the pool on its first
// await. Keep channel and socket continuations on the same dedicated worker.
// Listening must continue while the other worker is waiting for the wire.
internal sealed class AudioWorker : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback Run,object? State)> pending = new();
    readonly Lock gate = new();
    bool closed;
    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (gate)
        {
            if (!closed) { pending.Add((d,state)); return; }
        }
        // A frame already on the wire can complete after mic cancellation.
        // Its gate still has to be released before the transport is disposed.
        base.Post(d,state);
    }

    // Register only the write completion on the sender. Permission checks,
    // image acquisition and the caller's continuation keep their own context.
    // No WPF or pool turn is needed to unlock the socket for the next PCM.
    internal readonly struct Write(Task operation, AudioWorker? sender) : INotifyCompletion
    {
        public Write GetAwaiter() => this;
        public bool IsCompleted => operation.IsCompleted;
        public void GetResult() => operation.GetAwaiter().GetResult();
        public void OnCompleted(Action resume)
        {
            var prior = Current;
            try
            {
                if (sender != null) SetSynchronizationContext(sender);
                operation.ConfigureAwait(sender != null).GetAwaiter().OnCompleted(resume);
            }
            finally { SetSynchronizationContext(prior); }
        }
    }

    internal static Task Run(string name, Func<CancellationToken,Task> work, CancellationToken ct) =>
        Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Name = name;
            var worker = new AudioWorker();
            using var callbacks = worker.pending;
            async Task RunLoop()
            {
                try { await work(ct); }
                finally
                {
                    lock (worker.gate)
                    {
                        worker.closed = true;
                        callbacks.CompleteAdding();
                    }
                }
            }
            SetSynchronizationContext(worker);
            try
            {
                var task = RunLoop();
                foreach (var callback in callbacks.GetConsumingEnumerable()) callback.Run(callback.State);
                return task;
            }
            finally { SetSynchronizationContext(null); }
        },ct,TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,TaskScheduler.Default).Unwrap();
}

// Use the same local speech onset, interruption queue and backpressure
// for both transports. Count samples at capture, not after network delay.
internal sealed class PcmStream(LiveCapture input, Func<Action?>? captureStart = null)
{
    sealed record Onset(long Tick, long Sample, Action? Apply, bool Skipped = false);
    internal readonly record struct StartMatch(Action? Apply, bool Skipped)
    {
        internal bool Ambiguous { get; init; }
    }
    enum CancelledAudio { None, Single, Overlapping }
    Onset? pendingStart;
    bool multipleOnsets, keepNextFocus;
    long cancelledBefore = -1;
    CancelledAudio unconfirmed;
    readonly Channel<bool> onsets = Channel.CreateBounded<bool>(1);
    readonly Channel<(byte[] Pcm,long Tick,long Read)> samples = Channel.CreateBounded<(byte[],long,long)>(25);
    readonly MicrophoneInput? microphone = input.Audio as MicrophoneInput;
    readonly object focusGate = new();
    bool Worker => microphone != null && input.CanSendAudioOffThread != null;
    internal bool ReadsOnWorker => Worker && input.ReadMicrophoneOffThread;
    // A short sender pause can leave the socket free between paced writes.
    // Give at least two queued blocks priority over a replaceable frame.
    internal bool DeferFrame => ReadsOnWorker && samples.Reader.Count >= 2;
    internal Task StartSender(Func<CancellationToken,Task> send, CancellationToken ct) =>
        Worker ? AudioWorker.Run("Groundfly audio send",send,ct) : send(ct);
    internal bool CanSend() => Worker ? input.CanSendAudioOffThread!() : input.CanShare();
    internal long Measure() => microphone?.MeasureHandoff == true ? Stopwatch.GetTimestamp() : 0;
    internal void BeginWrite(long waiting = 0,long acquired = 0)
    {
        if (waiting != 0 && microphone != null)
            microphone.LastHandoff = microphone.LastHandoff with
                { Waiting=waiting, Acquired=acquired, Checked=Stopwatch.GetTimestamp() };
        microphone?.BeginWrite();
    }
    long total;
    public long Captured => Interlocked.Read(ref total);
    // F8, the server and a new local onset can race on different threads.
    // Keep the focus and audio boundary under one lock. Never call into
    // the UI, the device or the transport under this lock.
    internal bool ForgetStart()
    {
        lock (focusGate)
        {
            // A late commit can belong to audio before F8, while the next
            // application's focus has already been captured on the worker.
            bool discarded = !keepNextFocus && pendingStart != null;
            if (!keepNextFocus)
            {
                pendingStart = null;
                multipleOnsets = false;
            }
            keepNextFocus = false;
            return discarded;
        }
    }
    internal void SkipStart()
    {
        lock (focusGate)
        {
            // The server timestamps refer to the whole session. One F8
            // covers every captured sample up to the key press, even when
            // two starts are still in flight or the first has not committed.
            // Captured is a count, so the sample at this offset is the
            // first one that has not been captured yet.
            cancelledBefore = Captured;
            keepNextFocus = true;
            if (pendingStart == null) return;
            unconfirmed = multipleOnsets || unconfirmed != CancelledAudio.None
                ? CancelledAudio.Overlapping : CancelledAudio.Single;
            pendingStart = null;
            multipleOnsets = false;
        }
    }
    internal StartMatch TakeStart(long? serverMs, bool requireSingle = false)
    {
        Onset? local;
        lock (focusGate)
        {
            bool timed = serverMs is >= 0 && serverMs <= Captured / 16;
            // Pauses and noise can produce several local onsets for one
            // server utterance. Counting replies cannot resolve that case.
            if (!timed && unconfirmed == CancelledAudio.Overlapping)
                return new(null, true) { Ambiguous = true };
            if (timed ? serverMs * 16 < cancelledBefore : unconfirmed == CancelledAudio.Single)
            {
                if (unconfirmed == CancelledAudio.Single) unconfirmed = CancelledAudio.None;
                keepNextFocus = true;
                return new(null, true);
            }
            unconfirmed = CancelledAudio.None;
            keepNextFocus = false;
            local = pendingStart;
            pendingStart = null;
            bool ambiguous = requireSingle && multipleOnsets;
            multipleOnsets = false;
            if (local?.Skipped == true || ambiguous) return new(null, true);
        }
        // Check both clocks so fast replay and a stalled microphone cannot
        // give an old noise event ownership of a later utterance.
        if (local == null) return default;
        if (Captured - local.Sample > 16000 * 3 / 2 ||
            Stopwatch.GetElapsedTime(local.Tick).TotalMilliseconds > 1500) return new(null, requireSingle);
        if (serverMs is { } ms && Math.Abs(ms - local.Sample / 16) > 500) return default;
        return new(local.Apply,false);
    }
    // Short pauses can trigger several local onsets inside one provider
    // utterance. Join only a rise whose *entire attack* falls inside the
    // server's audio interval. Never consume a later correction by arrival order.
    internal Action? TakeContinuation(long startMs,long endMs)
    {
        lock (focusGate)
        {
            if (startMs<0 || endMs<=startMs || endMs>Captured/16 || keepNextFocus ||
                unconfirmed!=CancelledAudio.None || pendingStart is not { Skipped:false } rise ||
                rise.Sample<startMs*16 || rise.Sample+SpeechOnset.Attack>endMs*16) return null;
            pendingStart=null;
            multipleOnsets=false;
            return rise.Apply;
        }
    }
    public Task<bool> NextOnset(CancellationToken ct) => onsets.Reader.ReadAsync(ct).AsTask();
    // Keep the channel wake-up on the sender's scheduler. ReadAllAsync first
    // resumes its own wait on the thread pool, which can be busy encoding frames.
    public async IAsyncEnumerable<byte[]> ReadAll([EnumeratorCancellation] CancellationToken ct)
    {
        while (await samples.Reader.WaitToReadAsync(ct))
            while (samples.Reader.TryRead(out var block))
            {
                if (microphone != null)
                {
                    long dequeued = Measure();
                    if (dequeued != 0)
                        microphone.LastHandoff = new(block.Tick,block.Read,dequeued,0);
                    await microphone.Pace(block.Tick,block.Pcm.Length,ct);
                    if (dequeued != 0)
                        microphone.LastHandoff = microphone.LastHandoff with { Paced=Stopwatch.GetTimestamp() };
                }
                yield return block.Pcm;
            }
    }
    // Keep local interruption independent of a slow WebSocket or JPEG upload.
    // A backlog of one second of normal 40 ms blocks ends the session.
    public Task ListenAsync(CancellationToken ct) =>
        ReadsOnWorker ? AudioWorker.Run("Groundfly audio read",Pump,ct) : Pump(ct);

    async Task Pump(CancellationToken ct)
    {
        var detector = new SpeechOnset();
        var source = microphone?.Read(direct:false,ct) ?? input.Audio;
        await foreach (var pcm in source.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            long read = Measure();
            QwenTurn.CheckAudio(pcm);
            Interlocked.Add(ref total,pcm.Length / 2);
            if (detector.Push(pcm))
            {
                if (captureStart != null)
                {
                    var tick = microphone?.CaptureTick ?? Stopwatch.GetTimestamp();
                    var sample = Captured - detector.VoicedSamples;
                    // Reserve this onset before announcing it. F8 can land
                    // while the worker is reading the foreground. A late
                    // callback must not republish focus for a retired sound.
                    var pending = new Onset(tick,sample,null,Skipped:true);
                    lock (focusGate)
                    {
                        multipleOnsets |= pendingStart != null;
                        pendingStart = pending;
                    }
                    var apply = captureStart();
                    lock (focusGate)
                        if (ReferenceEquals(pendingStart,pending))
                            pendingStart = new Onset(tick,sample,apply);
                }
                onsets.Writer.TryWrite(true);
            }
            input.Level?.Invoke(detector.Level);
            if (!samples.Writer.TryWrite((pcm,microphone?.CaptureTick ?? 0,read)))
            {
                if (microphone != null) throw new AudioDelayException(AudioDelayStage.SenderQueue);
                throw new InvalidDataException("Audio sender fell behind");
            }
            // After a dispatcher pause, several microphone reads can complete
            // synchronously. Give the sender a turn as soon as blocks queue up.
            // Never wait for the socket or drop PCM to make room.
            if (samples.Reader.Count > 1) await Task.Yield();
        }
        ct.ThrowIfCancellationRequested();
        throw new InvalidDataException("Microphone stream stopped");
    }
}

// ClientWebSocket supports one sender and one receiver. Screen capture must
// neither block microphone reads nor overlap a tool receipt on the wire.
internal sealed class LiveMedia(IRealtimeWire wire, LiveCapture input) : IDisposable
{
    readonly SocketGate sender = new();
    readonly PcmStream mic = new(input,()=>input.TaskVoice is { Active:true } speech
        ? speech.Capture() : input.CaptureUtteranceStart?.Invoke());
    readonly TaskCompletionSource firstAudio = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int bufferVersion, audioVersion = -1;
    bool sentImage;
    public bool HasSentImage => Volatile.Read(ref sentImage);

    // Do not race an image for a new turn against the previous turn's
    // response. PCM remains live so interruption detection still works.
    int responsePending;
    public void NewAudioBuffer()
    {
        mic.ForgetStart();
        Volatile.Write(ref responsePending, 1);
        Interlocked.Increment(ref bufferVersion);
    }
    public void AcceptScreens(bool newUtterance = false)
    {
        // A static screen may have been sent during the quiet lead-in.
        // Offer one current image with the actual speech, even when its
        // pixels are unchanged. The one-per-second limit spans turns.
        if (newUtterance) Interlocked.Increment(ref bufferVersion);
        Volatile.Write(ref responsePending, 0);
    }
    bool ReadyForImage(int version) => input.TaskVoice?.Active!=true && Volatile.Read(ref responsePending) == 0 &&
        version == Volatile.Read(ref bufferVersion) && version == Volatile.Read(ref audioVersion);
    public Task<bool> NextOnset(CancellationToken ct) => mic.NextOnset(ct);
    public void SkipStart() => mic.SkipStart();
    public PcmStream.StartMatch TakeStart(long? serverMs) => mic.TakeStart(serverMs);
    public Action? TakeContinuation(long startMs,long endMs) => mic.TakeContinuation(startMs,endMs);

    public async Task<bool> SendAsync(string json, CancellationToken ct, int? frameVersion = null,
        FrameWrite? frame = null, bool audio = false)
    {
        long waiting = audio ? mic.Measure() : 0;
        if (frame == null) await sender.WaitAsync(ct);
        else if (!await frame.WaitAsync(sender, ct, mic.ReadsOnWorker)) return false;
        try
        {
            ct.ThrowIfCancellationRequested();
            long acquired = waiting != 0 ? Stopwatch.GetTimestamp() : 0;
            if (!(audio ? mic.CanSend() : input.CanShare())) throw new InvalidOperationException("Capture permission ended");
            ct.ThrowIfCancellationRequested();
            if (frameVersion is { } version && (!ReadyForImage(version) || mic.DeferFrame)) return false;
            if (frame != null && !frame.Begin()) return false;
            if (audio) mic.BeginWrite(waiting, acquired);
            // Record completion and release the sender without a UI round trip.
            try { await sender.Complete(wire.SendAsync(json, ct)); }
            catch (Exception error) when (audio || frame != null)
            {
                ProviderErrors.AtStage(error, audio ? MediaStage.AudioUpload : MediaStage.ScreenUpload, ct);
                throw;
            }
            if (frame != null)
            {
                frame.Complete(ct);
                Volatile.Write(ref sentImage, true);
            }
            return true;
        }
        finally { sender.Release(); }
    }

    public Task ListenAsync(CancellationToken ct) => mic.ListenAsync(ct);

    public Task AudioAsync(CancellationToken ct) => mic.StartSender(WriteAudio,ct);

    async Task WriteAudio(CancellationToken ct)
    {
        sender.BindSender();
        await foreach (var pcm in mic.ReadAll(ct))
        {
            int version = Volatile.Read(ref bufferVersion);
            await SendAsync(QwenTurn.Packet("input_audio_buffer.append", "audio", Convert.ToBase64String(pcm)), ct, audio:true);
            Volatile.Write(ref audioVersion, version);
            firstAudio.TrySetResult();
        }
    }

    public async Task ScreensAsync(CancellationToken ct)
    {
        await firstAudio.Task.WaitAsync(ct);
        var reports = new FrameReports(input.FrameSent);
        var sampleMs = input.Observed != null ? 250 : 1000;
        byte[]? lastFrame = null;
        var lastVersion = -1;
        long lastRevision = 0;
        long? lastSent = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!input.CanShare()) throw new InvalidOperationException("Window changed");
            int version = Volatile.Read(ref bufferVersion);
            // Desktop observation continues locally through inference. No queue of
            // old frames builds up. Recheck the turn and permission after capture.
            var observing = input.Observed != null || input.Timeline != null;
            // The task has its own visual planner. Do not keep sending the
            // whole desktop to the microphone connection after the transfer.
            if (input.TaskVoice?.Active!=true && (observing || ReadyForImage(version)))
            {
                var revision = input.ScreenRevision?.Invoke() ?? 0;
                var started = Stopwatch.GetTimestamp();
                var jpeg = await input.CaptureImage(ct);
                var captured = Stopwatch.GetTimestamp();
                ct.ThrowIfCancellationRequested();
                if (!input.CanShare()) throw new InvalidOperationException("Capture permission ended");
                var observation = input.Timeline?.Observe(revision, started, jpeg);
                var uploaded = false;
                if (ReadyForImage(version) && !mic.DeferFrame && (lastSent == null ||
                    Stopwatch.GetElapsedTime(lastSent.Value) >= TimeSpan.FromSeconds(1)) &&
                    (version != lastVersion || revision != lastRevision || !jpeg.AsSpan().SequenceEqual(lastFrame)))
                {
                    var frame = new FrameWrite(started, captured, sampleMs, input.ScreenRevision, revision, observation);
                    if (await SendAsync(QwenTurn.Packet("input_image_buffer.append", "image", Convert.ToBase64String(jpeg)),
                        ct, version, frame))
                    {
                        lastFrame = jpeg;
                        lastVersion = version;
                        lastRevision = revision;
                        lastSent = frame.Sent;
                        uploaded = true;
                        reports.Publish(frame);
                    }
                    else if (ReadyForImage(version))
                    {
                        input.Observed?.Invoke(false);
                        await frame.PaceAfterDrop(ct);
                        continue;
                    }
                }
                input.Observed?.Invoke(uploaded);
            }
            await Task.Delay(sampleMs, ct);
        }
    }

    public void Dispose() => sender.Dispose();
}
