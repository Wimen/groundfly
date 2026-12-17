using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

internal readonly record struct MossVideoProfile(int Fps, int Kbps, int LongSide)
{
    public int ByteLimit => Math.Min(150_000, Kbps * 125);
    public int Interval(int bytes) => Math.Max((1000 + Fps - 1) / Fps, (bytes * 8 + Kbps - 1) / Kbps);

    internal static MossVideoProfile Parse(JsonElement root)
    {
        static int Number(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var n) &&
            n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var value) ? value : 0;

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("video", out var video) ||
            video.ValueKind != JsonValueKind.Object || !video.TryGetProperty("stream",out var stream) ||
            Str(stream,"codec") != "vp8") throw MossWire.Failure(FailureKind.Image);
        int fps = Number(stream,"fps"), bitrate = Number(stream,"bitrate_kbps"), side = Number(stream,"max_long_side");
        if (fps is < 1 or > 30 || bitrate is < 16 or > 4000 || side is < 128 or > 1920)
            throw MossWire.Failure(FailureKind.Image);
        if (Str(root,"playback") is not (null or "server") ||
            root.TryGetProperty("input_audio",out var audio) && (Str(audio,"format") != "pcm16" ||
            Number(audio,"sample_rate") != 16000 || Number(audio,"channels") != 1))
            throw MossWire.Failure(FailureKind.Audio);
        return new(Math.Min(5,fps), Math.Min(1200,bitrate), Math.Min(960,side));
    }
}

public sealed partial class MossTurn
{
    async Task<MossVideoProfile> ConfigureMedia(CancellationToken ct)
    {
        await Send(new {action="media.mode",binary_protocol="tagged-v1"},ct);
        await Send(new {action="mic_state",enabled=true},ct);
        await Send(new
        {
            action="media.configure", playback="server", input_audio=new {format="pcm16"},
            video=new
            {
                stream=new {codecs=new[]{"vp8"},fps=5,bitrate_kbps=1200,keyframe_interval_ms=1000,max_long_side=960},
                max_long_side=960,interval_ms=200
            }
        },ct);
        var ready = await WaitFor("media.configured",ct);
        var profile = MossVideoProfile.Parse(ready.Data);
        await Send(new {action="video.state",source="screen",enabled=true},ct);
        trace?.Invoke("media ready");
        trace?.Invoke($"VP8 / {profile.LongSide}px / {profile.Fps} fps ceiling / {profile.Kbps} kbps");
        return profile;
    }

    async Task<bool> SendBinary(byte[] data, CancellationToken ct, FrameWrite? frame = null, PcmStream? mic = null,
        bool avoidQueue = false)
    {
        if (frame == null) await gate.WaitAsync(ct);
        else if (!await frame.WaitAsync(gate, ct, avoidQueue)) return false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (allowed == null || !(mic?.CanSend() ?? allowed())) throw new OperationCanceledException("Capture permission ended");
            ct.ThrowIfCancellationRequested();
            if (frame != null && !frame.Begin()) return false;
            mic?.BeginWrite();
            try { await gate.Complete(wire.SendBinaryAsync(data,ct)); }
            catch (Exception error)
            {
                ProviderErrors.AtStage(error, frame == null ? MediaStage.AudioUpload : MediaStage.ScreenUpload, ct);
                throw;
            }
            frame?.Complete(ct);
            return true;
        }
        finally { gate.Release(); }
    }

    async Task Audio(PcmStream mic, CancellationToken ct)
    {
        gate.BindSender();
        await foreach (var pcm in mic.ReadAll(ct))
        {
            // tagged-v1 microphone prefix 0, PCM S16LE, including silence.
            var data = new byte[pcm.Length+1];
            pcm.CopyTo(data,1);
            await SendBinary(data,ct,mic:mic);
        }
    }

    internal static byte[] Screen(long samples,byte[] vp8,int budget)
    {
        if (samples < 0 || vp8.Length > budget || vp8.Length < 11 || (vp8[0] & 0x11) != 0x10 ||
            vp8.AsSpan(3) is not [0x9d,0x01,0x2a,..]) throw new InvalidDataException("Invalid VP8 keyframe");
        byte[] packet = new byte[vp8.Length+10];
        packet[0] = 0x06; // screen, no camera or system audio
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(1), (ulong)samples);
        packet[9] = 1; // keyframe, no fragments
        vp8.CopyTo(packet,10);
        return packet;
    }

    async Task Screens(LiveCapture input, PcmStream mic, MossVideoProfile profile, Func<byte[],int,int,byte[]> encode,
        bool single, CancellationToken ct, Action firstSent)
    {
        byte[]? previous = null;
        var readRevision = single ? null : input.ScreenRevision;
        long lastRevision = 0;
        var reports = new FrameReports(input.FrameSent);
        int frames = 0;
        long sent = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!input.CanShare()) throw new InvalidOperationException("Window changed");
            var revision = readRevision?.Invoke() ?? 0;
            var samples = mic.Captured;
            var started = Stopwatch.GetTimestamp();
            var image = await input.CaptureImage(ct);
            var captured = Stopwatch.GetTimestamp();
            var observation = input.Timeline?.Observe(revision, started, image);
            // Never queue an old frame. Even a static screen gets a fresh keyframe
            // once a second, keeping the model's picture current across turns.
            var changed = previous == null || revision != lastRevision || !image.AsSpan().SequenceEqual(previous);
            var upload = (single || !mic.DeferFrame) &&
                (changed || Stopwatch.GetElapsedTime(sent).TotalMilliseconds >= 1000);
            int bytes = 0;
            if (upload)
            {
                byte[] packet;
                try
                {
                    var vp8 = await Task.Run(() => encode(image,profile.LongSide,profile.ByteLimit),ct).WaitAsync(ct);
                    packet = Screen(samples,vp8,profile.ByteLimit);
                }
                catch (Exception error)
                {
                    ProviderErrors.AtStage(error, MediaStage.Capture, ct);
                    throw;
                }
                // Only a continuous stream can replace a waiting frame. A
                // one-shot request has exactly one explicitly approved image.
                var frame = new FrameWrite(started, captured, single ? Timeout.Infinite : profile.Interval(0),
                    readRevision, revision, observation);
                if (!single && mic.DeferFrame)
                {
                    input.Observed?.Invoke(false);
                    await Task.Delay(profile.Interval(0),ct);
                    continue;
                }
                if (!await SendBinary(packet,ct,frame,avoidQueue:mic.ReadsOnWorker))
                {
                    input.Observed?.Invoke(false);
                    await frame.PaceAfterDrop(ct);
                    continue;
                }
                sent = frame.Sent;
                previous = image;
                lastRevision = revision;
                bytes = packet.Length;
                if (++frames == 1) firstSent();
                reports.Publish(frame);
                trace?.Invoke($"frame {frames}");
            }
            input.Observed?.Invoke(upload);
            if (single) await Task.Delay(Timeout.Infinite,ct);
            await Task.Delay(profile.Interval(bytes),ct);
        }
    }
}
