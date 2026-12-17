using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Groundfly.Core;

// Optional timestamps for the Windows test transport. Only the sender
// writes or reads the record. Never call a logger on the device thread.
internal readonly record struct AudioHandoff(long Captured, long Read, long Dequeued,
    long Paced, long Waiting = 0, long Acquired = 0, long Checked = 0);

internal enum AudioDelayStage { Unknown, DeviceQueue, Read, SenderQueue, Dequeue, Pacing, BeforeWrite }
internal sealed class AudioDelayException(AudioDelayStage stage = AudioDelayStage.Unknown, long captured = 0)
    : IOException("Microphone audio fell behind")
{
    internal AudioDelayStage Stage { get; } = stage;
    internal long AgeMs { get; } = captured == 0 ? -1 : (long)Stopwatch.GetElapsedTime(captured).TotalMilliseconds;
}
public enum MicrophoneIssue { None, Denied, Missing, Busy, Unavailable }

// Keep only a local category. Driver messages can contain device identifiers.
public sealed class MicrophoneStalledException(MicrophoneIssue issue = MicrophoneIssue.Unavailable)
    : IOException("Microphone stopped providing audio")
{
    public MicrophoneIssue Issue { get; } = issue;
}

// Hardware-only capture clock. Replays and supplied PCM streams keep their
// own pacing. The driver never waits for the dispatcher or socket.
public abstract class MicrophoneInput(CancellationToken stop = default) : IAsyncEnumerable<byte[]>
{
    readonly Channel<(byte[] Pcm, long Tick)> queue = Channel.CreateBounded<(byte[],long)>(25);
    Exception? fault;
    long pendingTick, lastWrite;
    long lastPcm;
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(3);
    double spacingMs;
    internal long CaptureTick { get; private set; }
    internal bool MeasureHandoff { get; init; }
    internal AudioHandoff LastHandoff { get; set; }
    protected abstract void Start();
    protected abstract void Stop();

    protected void Capture(ReadOnlySpan<byte> pcm)
    {
        if (pcm.IsEmpty || Volatile.Read(ref fault) != null) return;
        long tick = Stopwatch.GetTimestamp();
        Volatile.Write(ref lastPcm,tick);
        if (!queue.Writer.TryWrite((pcm.ToArray(),tick))) Stopped(new AudioDelayException(AudioDelayStage.DeviceQueue));
    }

    protected void Stopped(Exception? error)
    {
        // Driver exceptions can contain device identifiers. Keep only the
        // distinction between a blocked sender and a missing audio source.
        Interlocked.CompareExchange(ref fault,error is AudioDelayException ? error : new MicrophoneStalledException(),null);
        queue.Writer.TryComplete();
    }

    void Check(long tick, AudioDelayStage stage)
    {
        if (Volatile.Read(ref fault) is { } failure) throw failure;
        // The existing live sender permits 25 normal 40 ms blocks. Apply
        // the same one-second limit to total age across both queues.
        if (Stopwatch.GetElapsedTime(tick) >= TimeSpan.FromSeconds(1)) throw new AudioDelayException(stage,tick);
    }

    internal async Task Pace(long tick, int bytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Check(tick,AudioDelayStage.Dequeue);
        while (lastWrite != 0)
        {
            double remaining = spacingMs - Stopwatch.GetElapsedTime(lastWrite).TotalMilliseconds;
            if (remaining <= 0) break;
            int delay = (int)Math.Ceiling(remaining);
            // The dedicated sender can wait on the cancellation handle. A
            // timer callback on a busy pool can otherwise turn 20 ms into 1 s.
            if (SynchronizationContext.Current is AudioWorker)
            {
                if (ct.WaitHandle.WaitOne(delay)) ct.ThrowIfCancellationRequested();
            }
            else await Task.Delay(delay,ct);
        }
        pendingTick = tick;
        // PCM16 mono at 16 kHz. Catch up after a short pause at up to 2x.
        spacingMs = bytes / 64d;
        BeginWrite(AudioDelayStage.Pacing);
    }

    // Called again after waiting for a shared socket, immediately before
    // invoking the transport. A slow picture cannot release stale speech.
    internal void BeginWrite(AudioDelayStage stage = AudioDelayStage.BeforeWrite)
    {
        Check(pendingTick,stage);
        lastWrite = Stopwatch.GetTimestamp();
    }

    public IAsyncEnumerator<byte[]> GetAsyncEnumerator(CancellationToken ct = default) =>
        Read(direct:true,ct).GetAsyncEnumerator();

    internal async IAsyncEnumerable<byte[]> Read(bool direct, [EnumeratorCancellation] CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop,ct);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        try
        {
            try { Start(); }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                // A failed open can also fail in Stop(). Keep the original
                // actionable reason while still disposing the driver.
                fault = error as MicrophoneStalledException ?? new MicrophoneStalledException();
                throw fault;
            }
            // One timer per device. A silent PCM block still proves the
            // driver is alive, even if the UI has yet to dequeue it.
            Volatile.Write(ref lastPcm,Stopwatch.GetTimestamp());
            using var watchdog = new Timer(_ =>
            {
                long tick = Volatile.Read(ref lastPcm);
                if (tick != 0 && !token.IsCancellationRequested && Stopwatch.GetElapsedTime(tick) >= StallTimeout &&
                    Interlocked.CompareExchange(ref lastPcm,0,tick) == tick) Stopped(null);
            },null,StallTimeout,TimeSpan.FromMilliseconds(200));
            // ReadAllAsync resumes its own channel wait on the pool. Await
            // the channel directly so a desktop worker can receive each block
            // even when the pool is occupied with native desktop calls.
            while (await queue.Reader.WaitToReadAsync(token))
            while (queue.Reader.TryRead(out var block))
            {
                token.ThrowIfCancellationRequested();
                CaptureTick = block.Tick;
                // Continuous sessions pace on the sender so interruption
                // detection stays responsive even while a write is blocked.
                if (direct) await Pace(block.Tick,block.Pcm.Length,token);
                else Check(block.Tick,AudioDelayStage.Read);
                yield return block.Pcm;
            }
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref fault) is { } failure) throw failure;
        }
        finally
        {
            // Some audio drivers wait for callbacks during disposal.
            try
            {
                if (SynchronizationContext.Current is AudioWorker) Stop();
                else await Task.Run(Stop);
            }
            catch (Exception) when (token.IsCancellationRequested || Volatile.Read(ref fault) != null) { }
            catch (Exception) { throw new MicrophoneStalledException(); }
        }
    }
}
