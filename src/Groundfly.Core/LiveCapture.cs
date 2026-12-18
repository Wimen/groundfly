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
// successful handoffs. The provider does not report which image it used.
// Snapshot includes JPEG creation. Encoding covers transport preparation
// (Qwen JSON or MOSS VP8). Upload ends on local socket completion or when
// the separate video adapter accepts a frame, never a remote acknowledgment.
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
    // Set only for an approved full desktop and a host that consumes
    // TaskIntervention.TrackPlanner. A single-window fixture never opts in.
    public bool TaskOnTracks { get; init; }
    // Called on the original context only after the terminal receipt and
    // the restored desktop configuration are acknowledged. False ends sharing.
    public Func<bool>? ReturnToListening { get; init; }
    // An approved desktop can refresh its idle deadline at matched voice
    // boundaries. The UI and the network must honor the same remaining time.
    public Action<TimeSpan>? ListeningWindow { get; init; }
    public Action? UtteranceStarted { get; init; }
    // Freeze the local view at speech_stopped, with committed as a fallback
    // when no earlier boundary was supplied. Once per accepted utterance.
    public Action? InputCommitted { get; init; }
    // The host's sealed intent must still own the proposal at execution.
    // Cancellation can clear it before the final receipt is written.
    public Func<LiveIntent?>? CurrentIntent { get; init; }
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
    // Local presentation only. Null retires an uncommitted typing preview.
    public Action<DraftHint?>? DraftHint { get; init; }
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
    // Taken synchronously once per capture. This is local evidence only.
    public Func<byte[]?>? TakeWorkAreaDigest { get; init; }
    // Optional diagnostics run in order on a background thread. A slow
    // subscriber may receive the last measurements after the session ends.
    public Action<FrameTiming>? FrameSent { get; init; }

    // Only a native peer with shared buffers may consume raw pixels. An
    // isolated capture fixture and every WSS connection keep their own source.
    public Func<CancellationToken,Task<QwenPixels>>? CapturePixels { get; init; }

    internal async Task<QwenPixels> CaptureOpaque(CancellationToken ct)
    {
        try
        {
            var pixels=await CapturePixels!(ct).WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (!pixels.Valid) throw new InvalidDataException("Invalid video surface");
            return pixels;
        }
        catch (Exception error)
        {
            ProviderErrors.AtStage(error,MediaStage.Capture,ct);
            throw;
        }
    }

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
    internal long Started => started;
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
    sealed record Onset(long Tick, long Sample, long Detected, TaskIntervention? Owner, long SpeechBarrier,
        Action? Apply, bool Skipped = false);
    internal readonly record struct StartMatch(Action? Apply, bool Skipped)
    {
        internal bool Ambiguous { get; init; }
        internal bool CrossedHandoff { get; init; }
    }
    enum CancelledAudio { None, Single, Overlapping }
    Onset? pendingStart;
    CancellationTokenSource? preview;
    Task? revocation;
    bool multipleOnsets, keepNextFocus, capturingStart, needFreshStart;
    long cancelledBefore = -1, lastNotified = -1, restoredBefore = -1;
    TaskIntervention? TaskOwner => input.TaskVoice is {Active:true} task ? task.Control : null;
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
    internal bool ForgetStart() => ForgetStart(null, out _);

    // Never call the host under this lock. Its synchronous return callback
    // can race an audio worker that is still sampling the old foreground.
    internal bool Quiet
    {
        get { lock(focusGate) return !capturingStart && pendingStart==null && unconfirmed==CancelledAudio.None; }
    }
    internal bool Rearm(TaskVoice voice,QwenTrackPlanner planner)
    {
        lock(focusGate)
        {
            if (!Quiet || !voice.Rearm(planner)) return false;
            // A late server start measured before restoration belongs to
            // task control. It cannot become a fresh desktop instruction.
            restoredBefore=cancelledBefore=Captured;
            needFreshStart=true;
            return true;
        }
    }

    internal bool ForgetStart(long? closedAt, out bool corrected)
    {
        lock (focusGate)
        {
            // A second attack reaching past the previous VAD boundary
            // belongs to a possible correction. Keep its focus for the next
            // server start and retire the older proposal, even if its
            // response arrives before that newer speech is acknowledged.
            corrected = closedAt is long boundary && pendingStart is { } rise &&
                rise.Detected > boundary;
            keepNextFocus |= corrected;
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
    // Cancellation marks the token immediately but schedules its callbacks
    // outside the reader. The actor owns all UI and the single receipt.
    void RevokeLocked()
    {
        if (preview is { IsCancellationRequested: false })
            revocation = preview.CancelAsync();
    }

    internal void ArmPreview(CancellationTokenSource current)
    {
        lock (focusGate)
        {
            preview = current;
            // An onset may have arrived between the last message check and
            // registering the action. Never let this late proposal slip by.
            if (pendingStart != null) RevokeLocked();
        }
    }

    internal Task ReleasePreview()
    {
        lock (focusGate)
        {
            preview = null;
            var notification = revocation;
            revocation = null;
            return notification ?? Task.CompletedTask;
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
            bool ambiguous = (requireSingle || needFreshStart && !timed) && multipleOnsets;
            multipleOnsets = false;
            // A desktop focus callback is not a task pause token. Never
            // run it in a different mode, even without a VAD timestamp.
            if (local!=null && !ReferenceEquals(local.Owner,TaskOwner))
                return new(null,true) { CrossedHandoff=true };
            if (local?.Owner is { } owner && local.SpeechBarrier!=owner.SpeechBarrier)
                return new(null,true);
            if (local?.Skipped == true || ambiguous) return new(null, true);
            // An untimed event can still be a delayed control utterance.
            // Require independent evidence for the first desktop start.
            if (needFreshStart && !timed)
            {
                if (local==null || local.Sample<restoredBefore || Expired(local)) return new(null,true);
                serverMs=null;
            }
            needFreshStart=false;
        }
        // Check both clocks so fast replay and a stalled microphone cannot
        // give an old noise event ownership of a later utterance.
        if (local == null) return default;
        if (Expired(local)) return new(null, requireSingle);
        if (serverMs is { } ms && Math.Abs(ms - local.Sample / 16) > 500) return default;
        return new(local.Apply,false);
    }
    bool Expired(Onset local) => Captured-local.Sample>16000*3/2 ||
        Stopwatch.GetElapsedTime(local.Tick).TotalMilliseconds>1500;
    // Short pauses can trigger several local onsets inside one provider
    // utterance. Join only a rise whose *entire attack* falls inside the
    // server's audio interval. Never consume a later correction by arrival order.
    internal Action? TakeContinuation(long startMs,long endMs)
    {
        lock (focusGate)
        {
            if (startMs<0 || endMs<=startMs || endMs>Captured/16 || keepNextFocus ||
                unconfirmed!=CancelledAudio.None || pendingStart is not { Skipped:false } rise ||
                !ReferenceEquals(rise.Owner,TaskOwner) || rise.Sample<startMs*16 || rise.Detected>endMs*16) return null;
            pendingStart=null;
            multipleOnsets=false;
            return rise.Apply;
        }
    }
    public Task<bool> NextOnset(CancellationToken ct) => onsets.Reader.ReadAsync(ct).AsTask();
    // A channel completion is a wake-up, not a second source of truth.
    // A buffered provider packet can consume the corresponding local focus
    // before this continuation runs. Older wakes must not interrupt that
    // turn or borrow a new foreground. Coalesce wakes for the same sample.
    public bool ClaimOnset()
    {
        if (captureStart == null) return true;
        lock (focusGate)
        {
            if (pendingStart is not { Skipped:false } rise || rise.Sample <= lastNotified) return false;
            lastNotified = rise.Sample;
            return true;
        }
    }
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
                    Onset pending;
                    lock (focusGate)
                    {
                        // A late server start can cover several local onsets.
                        // Keep the first one's intervention boundary even
                        // when replacing its callback with the latest one.
                        var owner=TaskOwner;
                        long barrier=pendingStart is { } first && ReferenceEquals(first.Owner,owner)
                            ? first.SpeechBarrier : owner?.SpeechBarrier ?? 0;
                        pending = new Onset(tick,sample,sample + detector.RequiredSamples,owner,barrier,null,Skipped:true);
                        multipleOnsets |= pendingStart != null;
                        pendingStart = pending;
                        // An 80 ms local onset can straddle session.updated.
                        // Preserve it as retired even if the provider omits time.
                        capturingStart = sample>=restoredBefore;
                        RevokeLocked();
                    }
                    if (capturingStart)
                    {
                        var apply = captureStart();
                        lock (focusGate)
                        {
                            capturingStart = false;
                            if (ReferenceEquals(pendingStart,pending))
                                pendingStart = pending with { Apply=apply, Skipped=false };
                        }
                    }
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

// One capture clock and interruption queue. The transport owns the number
// of physical output lanes. This actor owns what can be captured and when.
internal sealed partial class LiveMedia : IDisposable
{
    readonly LiveCapture input;
    readonly PcmStream mic;
    readonly QwenLiveOutput output;
    readonly IQwenLiveConnection? peer;
    readonly IQwenSpokenConnection? speaker;
    CancellationTokenSource? stopVideo;
    readonly TaskCompletionSource firstAudio = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task? detached;
    int bufferVersion, audioVersion = -1;
    // A continuous device supplies quiet PCM between utterances. An
    // explicitly supplied clip can end at the very first block instead.
    readonly bool liveTracks;
    const int AudioLeadSamples=160*16; // 160 ms at 16 kHz

    internal bool GateDesktop { get; }

    internal LiveMedia(IRealtimeWire wire, LiveCapture input, bool desktop = false)
    {
        this.input = input;
        mic = new(input,()=>input.TaskVoice is { Active:true } speech
            ? speech.Capture() : input.CaptureUtteranceStart?.Invoke());
        output = new(wire,input,mic,ReadyForImage);
        peer = wire as IQwenLiveConnection;
        liveTracks = peer!=null && input.Audio is MicrophoneInput;
        GateDesktop = desktop && liveTracks;
        speaker = peer is IQwenSpokenConnection { Playback:true } spoken ? spoken : null;
    }

    // Freeze WSS image submissions immediately at the end of speech.
    // A VAD boundary can also start a new provider-side RTC media buffer.
    // Keep sampling locally. Retire older frames and let new microphone
    // samples lead the next upload, even if speech_stopped precedes commit.
    public bool EndSpeech()
    {
        Volatile.Write(ref publishAfter,long.MaxValue);
        if (liveTracks) Interlocked.Increment(ref bufferVersion);
        return output.HasSentImage;
    }

    // Inference may share the provider's media buffer. Hold new desktop
    // submissions, not capture or audio. Never flush a capture that began
    // while a reply was outstanding, even if it completes after the reply.
    long publishAfter;
    public long Captured => mic.Captured;
    public void ArmPreview(CancellationTokenSource current) => mic.ArmPreview(current);
    public Task ReleasePreview() => mic.ReleasePreview();

    public bool NewAudioBuffer(long? closedAt)
    {
        mic.ForgetStart(closedAt, out bool corrected);
        Volatile.Write(ref publishAfter,long.MaxValue);
        Interlocked.Increment(ref bufferVersion);
        return corrected;
    }
    public void AcceptScreens(bool newUtterance = false)
    {
        // A static screen may have been sent during the quiet lead-in.
        // Offer one current image with the actual speech, even when its
        // pixels are unchanged. The one-per-second limit spans turns.
        if (newUtterance && !output.SeparateTracks) Interlocked.Increment(ref bufferVersion);
        if (Volatile.Read(ref publishAfter)==long.MaxValue)
            Volatile.Write(ref publishAfter,GateDesktop ? Stopwatch.GetTimestamp() : 0);
    }
    bool VideoAuthorized => input.TaskVoice is not { Active:true } active ||
        active.Control.TrackPlanner is { Capture:true };
    bool ReplyAllowsImage(long started)
    {
        if (!GateDesktop) return output.SeparateTracks || Volatile.Read(ref publishAfter)==0;
        // The task owns its own response IDs. Waiting for a desktop VAD
        // reply here could strand a resumed task in FreshAsync.
        if (input.TaskVoice is {Active:true} active)
            return active.Control.TrackPlanner?.AllowsImage(started)==true;
        return started>=Volatile.Read(ref publishAfter);
    }
    bool ReadyForImage(int version,long started) => VideoAuthorized &&
        stopVideo?.IsCancellationRequested != true &&
        ReplyAllowsImage(started) &&
        (output.SeparateTracks && !liveTracks ||
            version==Volatile.Read(ref bufferVersion) && version==Volatile.Read(ref audioVersion));
    public Task<bool> NextOnset(CancellationToken ct) => mic.NextOnset(ct);
    public bool ClaimOnset() => mic.ClaimOnset();
    internal bool Quiet => mic.Quiet;
    internal bool Rearm(TaskVoice voice,QwenTrackPlanner planner) => mic.Rearm(voice,planner);
    public void SkipStart() => mic.SkipStart();
    public PcmStream.StartMatch TakeStart(long? serverMs)
    {
        var onset=mic.TakeStart(serverMs);
        if (onset.CrossedHandoff && input.TaskVoice is {Active:true} task) task.Control.Pause();
        return onset;
    }
    public Action? TakeContinuation(long startMs,long endMs) => mic.TakeContinuation(startMs,endMs);

    public Task SendAsync(string json, CancellationToken ct, Action? validate=null) => output.SendEventAsync(json,ct,validate);
    internal Task<bool> EncoderProgressAsync(CancellationToken ct) =>
        peer is QwenRtcConnection rtc ? rtc.WaitForEncoderAsync(ct) : Task.FromResult(true);

    public bool Playback => speaker != null;
    public Task SilenceAsync(CancellationToken ct) => speaker?.SilenceAsync(ct) ?? Task.CompletedTask;

    public Task SuspendVideoAsync() => peer == null ? Task.CompletedTask : detached ??= DetachAsync(peer);

    async Task DetachAsync(IQwenLiveConnection connection)
    {
        // Mark the writer cancelled before asking the peer to detach. The
        // peer may need to detach in order to release an outstanding write.
        var notifications = stopVideo?.CancelAsync() ?? Task.CompletedTask;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            // The local speaker may still have buffered sound even after
            // response.done. Only the microphone remains live for task control.
            var detach = connection.SuspendVideoAsync(limit.Token);
            await Task.WhenAll(detach,SilenceAsync(limit.Token)).WaitAsync(limit.Token);
        }
        finally { await notifications; }
    }

    public Task ListenAsync(CancellationToken ct) => mic.ListenAsync(ct);

    public Task AudioAsync(CancellationToken ct) => mic.StartSender(WriteAudio,ct);

    async Task WriteAudio(CancellationToken ct)
    {
        output.BindAudioSender();
        long position = 0;
        int generation=-1;
        long start=0;
        await foreach (var pcm in mic.ReadAll(ct))
        {
            int version = Volatile.Read(ref bufferVersion);
            await output.SendAudioAsync(new(pcm,position),ct);
            // Read the generation before the write. A late acknowledgment
            // can only credit its original buffer. Do not sleep, substitute
            // silence, or stop audio, the control lane or the encoder.
            if (generation!=version) { start=position; generation=version; }
            position += pcm.Length / 2;
            if (liveTracks && position-start<AudioLeadSamples) continue;
            Volatile.Write(ref audioVersion, version);
            firstAudio.TrySetResult();
        }
    }

    public async Task ScreensAsync(CancellationToken ct)
    {
        if (peer == null)
        {
            await CaptureScreensAsync(ct);
            return;
        }
        // Cancel the exact token the peer sees. A linked child could
        // otherwise observe a dropped-frame acknowledgment before the
        // cancellation notification has propagated from its parent.
        stopVideo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try { await CaptureScreensAsync(stopVideo.Token); }
        catch (OperationCanceledException) when (stopVideo.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // A transferred task keeps the microphone and event reader live.
            await Task.Delay(Timeout.Infinite,ct);
        }
    }

    async Task CaptureScreensAsync(CancellationToken ct)
    {
        // A local writer acknowledgment does not prove remote delivery.
        // Never wait for speech. Silent microphone blocks count as audio.
        await firstAudio.Task.WaitAsync(ct);
        var reports = new FrameReports(input.FrameSent);
        var interval = TimeSpan.FromMilliseconds(output.SeparateTracks ? 500 : 1000);
        var sampleMs = input.Observed != null ? 250 : (int)interval.TotalMilliseconds;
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
            // A detached planner owns its own window captures. An in-band
            // planner keeps the same video track, except during a hold.
            if (VideoAuthorized && (observing || ReadyForImage(version,Stopwatch.GetTimestamp())))
            {
                var revision = input.ScreenRevision?.Invoke() ?? 0;
                var started = Stopwatch.GetTimestamp();
                QwenPixels? pixels=peer is QwenRtcConnection { SupportsPixels:true } && input.CapturePixels!=null
                    ? await input.CaptureOpaque(ct) : null;
                var jpeg = pixels==null ? await input.CaptureImage(ct) : Array.Empty<byte>();
                var captured = Stopwatch.GetTimestamp();
                ct.ThrowIfCancellationRequested();
                if (!input.CanShare()) throw new InvalidOperationException("Capture permission ended");
                var workArea = input.TakeWorkAreaDigest?.Invoke();
                var observation = pixels is { } raw
                    ? input.Timeline?.Observe(revision,started,raw.Bgrx.Span,raw.Width,raw.Height,workArea)
                    : input.Timeline?.Observe(revision,started,jpeg,workArea:workArea);
                var uploaded = false;
                if (ReadyForImage(version,started) && !output.DeferFrame && (lastSent == null ||
                    Stopwatch.GetElapsedTime(lastSent.Value) >= interval) &&
                    (output.SeparateTracks || version != lastVersion || revision != lastRevision || !jpeg.AsSpan().SequenceEqual(lastFrame)))
                {
                    var frame = new FrameWrite(started, captured, sampleMs, input.ScreenRevision, revision, observation);
                    var video = new QwenVideoFrame(jpeg,started,revision) { Pixels=pixels };
                    if (await output.SendVideoAsync(video,version,frame,ct))
                    {
                        lastFrame = jpeg;
                        lastVersion = version;
                        lastRevision = revision;
                        lastSent = frame.Sent;
                        uploaded = true;
                        reports.Publish(frame);
                        if (input.ScreenRevision==null || revision==input.ScreenRevision())
                            input.TaskVoice?.Control.TrackPlanner?.FrameWritten(video);
                    }
                    else if (ReadyForImage(version,started))
                    {
                        input.Observed?.Invoke(false);
                        await frame.PaceAfterDrop(ct);
                        continue;
                    }
                }
                input.Observed?.Invoke(uploaded);
            }
            // Task.Delay can wake slightly early. Without the final check a
            // 499 ms wake can skip the second H.264 frame and leave a static
            // desktop blank for a full extra interval on a new track.
            long paused = Stopwatch.GetTimestamp();
            int remaining = sampleMs;
            do
            {
                await Task.Delay(remaining,ct);
                remaining = sampleMs - (int)Stopwatch.GetElapsedTime(paused).TotalMilliseconds;
            } while (remaining > 0);
        }
    }

    public void Dispose()
    {
        stopVideo?.Dispose();
        output.Dispose();
    }
}
