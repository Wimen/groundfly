using System.Buffers.Binary;
using System.Threading.Channels;

namespace Groundfly.Core;

// A continuous session owns exactly one microphone and one selected surface.
// Capture and callbacks run on the initiating synchronization context (WPF).
public sealed record LiveCapture(
    IAsyncEnumerable<byte[]> Audio,
    Func<CancellationToken, Task<byte[]>> Snapshot,
    Func<bool> CanShare,
    Action Interrupt,
    Action<string> Status);

// This detector can only cancel work. Interpretation and end-of-speech
// decisions remain with the remote semantic VAD and multimodal model.
internal sealed class SpeechOnset
{
    int voicedSamples, quietSamples;
    bool high;
    double floor = 0.0015;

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

// ClientWebSocket supports one sender and one receiver. Screen capture must
// neither block microphone reads nor overlap a tool receipt on the wire.
internal sealed class LiveMedia(IRealtimeWire wire, LiveCapture input) : IDisposable
{
    readonly SemaphoreSlim sender = new(1, 1);
    readonly Channel<bool> onsets = Channel.CreateBounded<bool>(1);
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
    public void AcceptScreens() => Volatile.Write(ref responsePending, 0);
    bool ReadyForImage(int version) => Volatile.Read(ref responsePending) == 0 &&
        version == Volatile.Read(ref bufferVersion) && version == Volatile.Read(ref audioVersion);
    public Task<bool> NextOnset(CancellationToken ct) => onsets.Reader.ReadAsync(ct).AsTask();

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

    public async Task AudioAsync(CancellationToken ct)
    {
        var detector = new SpeechOnset();
        await foreach (var pcm in input.Audio.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            QwenTurn.CheckAudio(pcm);
            if (detector.Push(pcm)) onsets.Writer.TryWrite(true);
            int version = Volatile.Read(ref bufferVersion);
            await SendAsync(QwenTurn.Packet("input_audio_buffer.append", "audio", Convert.ToBase64String(pcm)), ct);
            Volatile.Write(ref audioVersion, version);
            firstAudio.TrySetResult();
        }
        ct.ThrowIfCancellationRequested();
        throw new InvalidDataException("Microphone stream stopped");
    }

    public async Task ScreensAsync(CancellationToken ct)
    {
        await firstAudio.Task.WaitAsync(ct);
        byte[]? lastFrame = null;
        var lastVersion = -1;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!input.CanShare()) throw new InvalidOperationException("Window changed");
            int version = Volatile.Read(ref bufferVersion);
            if (ReadyForImage(version))
            {
                var jpeg = await input.Snapshot(ct).WaitAsync(ct);
                QwenTurn.CheckImage(jpeg);
                if (version != lastVersion || !jpeg.AsSpan().SequenceEqual(lastFrame))
                {
                    if (await SendAsync(QwenTurn.Packet("input_image_buffer.append", "image", Convert.ToBase64String(jpeg)),
                        ct, version))
                    {
                        lastFrame = jpeg;
                        lastVersion = version;
                    }
                }
            }
            // Delay from the previous send. Slow captures never cause a burst.
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    public void Dispose() => sender.Dispose();
}
