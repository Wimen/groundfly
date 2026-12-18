namespace Groundfly.Core;

// A connected Qwen peer with independent outgoing media tracks. Only control
// and tool events use IRealtimeWire. Both media methods may run concurrently
// with each other and the event reader/writer, but each track has one writer.
// Consume or copy the supplied buffer before completing a write. Cancellation
// and disconnect must release blocked writes, without replay or fallback.
public interface IQwenLiveConnection : IRealtimeWire
{
    Task SendAudioAsync(QwenAudioBlock block, CancellationToken ct);
    Task SendVideoAsync(QwenVideoFrame frame, CancellationToken ct);

    // Stop publishing and detach the outgoing video source. This must remain
    // safe when called again or while a frame is outstanding. Audio and the
    // data channel remain live for an explicit handoff to task controls.
    Task SuspendVideoAsync(CancellationToken ct);
}

// Mono, 16 kHz signed little-endian PCM16. FirstSample is the zero-based
// position in the microphone stream for this connection, before resampling.
public readonly record struct QwenAudioBlock(ReadOnlyMemory<byte> Pcm16, long FirstSample);

// CaptureStarted is a local Stopwatch tick. Revision is the local target
// generation, independent of transport sequence numbers or delivery latency.
public readonly record struct QwenVideoFrame(ReadOnlyMemory<byte> Jpeg, long CaptureStarted, long Revision)
{
    public QwenPixels? Pixels { get; init; }
}

// An already-authorized, scaled, packed opaque desktop image. Keep it in
// native memory until the browser has constructed the outgoing VideoFrame.
// No disk image, JPEG pass or base64 message is needed on this path.
public readonly record struct QwenPixels(ReadOnlyMemory<byte> Bgrx,int Width,int Height)
{
    public bool Valid => Width is >=1 and <=2048 && Height is >=1 and <=2048 &&
        Width*Height<=2_097_152 && Bgrx.Length==Width*Height*4;
}

// Optional downlink on a media-track connection. Playback is an explicit
// session choice. Stop buffered sound locally without changing the VAD,
// microphone or tool state. The peer also cuts sound on server speech start
// and keeps task-control replies silent after the video handoff.
public interface IQwenSpokenConnection
{
    bool Playback { get; }
    Task SilenceAsync(CancellationToken ct);
}
