using System.Buffers.Binary;
using System.Diagnostics;
using System.Threading.Channels;

namespace Groundfly.Core;

public enum VoicePhase { Starting, Hearing, Interrupted, Thinking, Reviewing, Listening }

// A continuous session owns exactly one microphone and one selected surface.
// Capture and callbacks run on the initiating synchronization context (WPF).
public sealed record LiveCapture(
    IAsyncEnumerable<byte[]> Audio,
    Func<CancellationToken, Task<byte[]>> Snapshot,
    Func<bool> CanShare,
    Action Interrupt,
    Action<string> Status)
{
    // Latch the user's current application at speech onset, independently of
    // caption availability. Never reroute a pending plan after a focus change.
    public Action? UtteranceStarted { get; init; }
    // Opt-in live captions are presentation only. A null value retires the hint.
    public Action<string?>? Caption { get; init; }
    // Only for normal end of speech. Corrections, cancellations and lost
    // focus must still clear the cue synchronously via Caption(null).
    public Action? CaptionCommitted { get; init; }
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
    public Action<bool>? Observed { get; init; }
}

// This detector can only cancel work. Interpretation and end-of-speech
// decisions remain with the remote semantic VAD and multimodal model.
internal sealed class SpeechOnset
{
    int voicedSamples, quietSamples;
    bool high;
    double floor = 0.0015;
    public double Level { get; private set; }

    public bool Push(ReadOnlySpan<byte> pcm)
    {
        double sum = 0, squares = 0;
        var count = pcm.Length / 2;
        for (int i = 0; i < pcm.Length; i += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm[i..]) / 32768d;
            sum += sample;
            squares += sample * sample;
        }
        // Remove DC so an audio driver offset cannot trigger the interrupt.
        var rms = Math.Sqrt(Math.Max(0, squares / count - Math.Pow(sum / count, 2)));
        Level = Math.Clamp(rms * 9, 0, 1);
        if (rms >= Math.Max(0.012, 3.5 * floor))
        {
            voicedSamples += count;
            quietSamples = 0;
            if (!high && voicedSamples >= 1280) // 80 ms at 16 kHz
            {
                high = true;
                return true;
            }
        }
        else
        {
            voicedSamples = 0;
            quietSamples += count;
            if (quietSamples >= 3200)
            {
                high = false;
                floor = 0.95 * floor + 0.05 * Math.Min(rms, 0.015);
            }
        }
        return false;
    }
}

// Use the same local speech onset, interruption queue and backpressure
// for both transports. Count samples at capture, not after network delay.
internal sealed class PcmStream(LiveCapture input)
{
    readonly Channel<bool> onsets = Channel.CreateBounded<bool>(1);
    readonly Channel<byte[]> samples = Channel.CreateBounded<byte[]>(25);
    long total;
    public long Captured => Interlocked.Read(ref total);
    public Task<bool> NextOnset(CancellationToken ct) => onsets.Reader.ReadAsync(ct).AsTask();
    public IAsyncEnumerable<byte[]> ReadAll(CancellationToken ct) => samples.Reader.ReadAllAsync(ct);
    // Keep local interruption independent of a slow WebSocket or JPEG upload.
    // A backlog of one second of normal 40 ms blocks ends the session.
    public async Task ListenAsync(CancellationToken ct)
    {
        var detector = new SpeechOnset();
        await foreach (var pcm in input.Audio.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            QwenTurn.CheckAudio(pcm);
            Interlocked.Add(ref total,pcm.Length / 2);
            if (detector.Push(pcm)) onsets.Writer.TryWrite(true);
            input.Level?.Invoke(detector.Level);
            if (!samples.Writer.TryWrite(pcm)) throw new InvalidDataException("Audio sender fell behind");
        }
        ct.ThrowIfCancellationRequested();
        throw new InvalidDataException("Microphone stream stopped");
    }
}

// ClientWebSocket supports one sender and one receiver. Screen capture must
// neither block microphone reads nor overlap a tool receipt on the wire.
internal sealed class LiveMedia(IRealtimeWire wire, LiveCapture input) : IDisposable
{
    readonly SemaphoreSlim sender = new(1, 1);
    readonly PcmStream mic = new(input);
    readonly TaskCompletionSource firstAudio = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int bufferVersion, audioVersion = -1;

    // Do not race an image for a new turn against the previous turn's
    // response. PCM remains live so interruption detection still works.
    int responsePending;
    public void NewAudioBuffer()
    {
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
    bool ReadyForImage(int version) => Volatile.Read(ref responsePending) == 0 &&
        version == Volatile.Read(ref bufferVersion) && version == Volatile.Read(ref audioVersion);
    public Task<bool> NextOnset(CancellationToken ct) => mic.NextOnset(ct);

    public async Task<bool> SendAsync(string json, CancellationToken ct, int? frameVersion = null)
    {
        await sender.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!input.CanShare()) throw new InvalidOperationException("Capture permission ended");
            if (frameVersion is { } version && !ReadyForImage(version)) return false;
            await wire.SendAsync(json, ct);
            return true;
        }
        finally { sender.Release(); }
    }

    public Task ListenAsync(CancellationToken ct) => mic.ListenAsync(ct);

    public async Task AudioAsync(CancellationToken ct)
    {
        await foreach (var pcm in mic.ReadAll(ct))
        {
            int version = Volatile.Read(ref bufferVersion);
            await SendAsync(QwenTurn.Packet("input_audio_buffer.append", "audio", Convert.ToBase64String(pcm)), ct);
            Volatile.Write(ref audioVersion, version);
            firstAudio.TrySetResult();
        }
    }

    public async Task ScreensAsync(CancellationToken ct)
    {
        await firstAudio.Task.WaitAsync(ct);
        byte[]? lastFrame = null;
        var lastVersion = -1;
        long? lastSent = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!input.CanShare()) throw new InvalidOperationException("Window changed");
            int version = Volatile.Read(ref bufferVersion);
            // Desktop observation continues locally through inference. No queue of
            // old frames builds up. Recheck the turn and permission after capture.
            var observing = input.Observed != null;
            if (observing || ReadyForImage(version))
            {
                var jpeg = await input.Snapshot(ct).WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (!input.CanShare()) throw new InvalidOperationException("Capture permission ended");
                QwenTurn.CheckImage(jpeg);
                var uploaded = false;
                if (ReadyForImage(version) && (lastSent == null ||
                    Stopwatch.GetElapsedTime(lastSent.Value) >= TimeSpan.FromSeconds(1)) &&
                    (version != lastVersion || !jpeg.AsSpan().SequenceEqual(lastFrame)))
                {
                    if (await SendAsync(QwenTurn.Packet("input_image_buffer.append", "image", Convert.ToBase64String(jpeg)),
                        ct, version))
                    {
                        lastFrame = jpeg;
                        lastVersion = version;
                        lastSent = Stopwatch.GetTimestamp();
                        uploaded = true;
                    }
                }
                input.Observed?.Invoke(uploaded);
            }
            await Task.Delay(observing ? 250 : 1000, ct);
        }
    }

    public void Dispose() => sender.Dispose();
}
