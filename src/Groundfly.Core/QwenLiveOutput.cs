namespace Groundfly.Core;

// Each session chooses the media path once. A WebSocket carries all three
// kinds of writes in order. Independent media tracks never queue behind a
// data-channel event, and never produce audio/image buffer append events.
internal sealed class QwenLiveOutput(IRealtimeWire wire, LiveCapture input, PcmStream mic,
    Func<int,long,bool> readyForImage) : IDisposable
{
    readonly SocketGate events = new();
    readonly SocketGate? audio = wire is IQwenLiveConnection ? new() : null;
    readonly SocketGate? video = wire is IQwenLiveConnection ? new() : null;
    readonly Func<string,CancellationToken,Task> sendEvent = wire.SendAsync;
    readonly Func<QwenAudioBlock,CancellationToken,Task>? sendAudio =
        wire is IQwenLiveConnection peerAudio ? peerAudio.SendAudioAsync : null;
    readonly Func<QwenVideoFrame,CancellationToken,Task>? sendVideo =
        wire is IQwenLiveConnection peerVideo ? peerVideo.SendVideoAsync : null;
    bool sentImage;
    internal bool HasSentImage => Volatile.Read(ref sentImage);
    internal bool SeparateTracks => audio != null;
    internal bool DeferFrame => !SeparateTracks && mic.DeferFrame;

    internal void BindAudioSender() => (audio ?? events).BindSender();
    internal Task SendEventAsync(string json, CancellationToken ct, Action? validate=null) =>
        Write(events,json,sendEvent,ct,validate:validate);

    // Prepare WSS packets outside the shared gate. In particular, a JPEG
    // waiting to be serialized must not delay a microphone block.
    internal Task SendAudioAsync(QwenAudioBlock block, CancellationToken ct) =>
        sendAudio != null ? Write(audio!,block,sendAudio,ct,isAudio:true) :
            Write(events,QwenTurn.Packet("input_audio_buffer.append","audio",Convert.ToBase64String(block.Pcm16.Span)),
                sendEvent,ct,isAudio:true);

    internal Task<bool> SendVideoAsync(QwenVideoFrame image, int version, FrameWrite frame, CancellationToken ct) =>
        sendVideo != null ? Write(video!,image,sendVideo,ct,frame,version) :
            Write(events,QwenTurn.Packet("input_image_buffer.append","image",Convert.ToBase64String(image.Jpeg.Span)),
                sendEvent,ct,frame,version);

    async Task<bool> Write<T>(SocketGate lane, T packet, Func<T,CancellationToken,Task> send, CancellationToken ct,
        FrameWrite? frame = null, int version = 0, bool isAudio = false, Action? validate = null)
    {
        long waiting = isAudio ? mic.Measure() : 0;
        if (frame == null) await lane.WaitAsync(ct);
        else if (!await frame.WaitAsync(lane,ct,!SeparateTracks && mic.ReadsOnWorker)) return false;
        try
        {
            ct.ThrowIfCancellationRequested();
            long acquired = waiting != 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            if (!(isAudio ? mic.CanSend() : input.CanShare())) throw new InvalidOperationException("Capture permission ended");
            ct.ThrowIfCancellationRequested();
            if (frame != null && (!readyForImage(version,frame.Started) || DeferFrame || !frame.Begin())) return false;
            validate?.Invoke();
            if (isAudio) mic.BeginWrite(waiting,acquired);
            try { await lane.Complete(send(packet,ct)); }
            catch (Exception error) when (isAudio || frame != null)
            {
                ProviderErrors.AtStage(error,isAudio ? MediaStage.AudioUpload : MediaStage.ScreenUpload,ct);
                throw;
            }
            if (frame != null)
            {
                ct.ThrowIfCancellationRequested();
                frame.Complete(ct);
                Volatile.Write(ref sentImage,true);
            }
            return true;
        }
        finally { lane.Release(); }
    }

    public void Dispose()
    {
        video?.Dispose();
        audio?.Dispose();
        events.Dispose();
    }
}
