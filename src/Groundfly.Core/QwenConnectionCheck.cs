using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

// A disposable voice turn on the same WebRTC transport as the desktop.
// A successful SDP exchange or session.updated alone cannot prove inference.
public static class QwenConnectionCheck
{
    public static async Task RunAsync(IQwenLiveConnection peer, CancellationToken ct)
    {
        var challenge = RandomNumberGenerator.GetInt32(10000, 100000).ToString(CultureInfo.InvariantCulture);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(17));
        var token = limit.Token;
        await ExpectAsync(peer, "session.created", token);
        await peer.SendAsync(QwenTurn.Packet("session.update", "session", new
        {
            modalities = new[] { "text" },
            turn_detection = new { type = "server_vad" },
            temperature = 0.1,
            instructions = $"这是一次连接测试。用户要求测试码时，请只回复数字 {challenge}，只输出这五个数字。"
        }), token);
        await ExpectAsync(peer, "session.updated", token);
        await SendSampleAsync(peer, token);
        await VerifyAsync(peer, challenge, token);
    }

    static async Task ExpectAsync(IRealtimeWire peer, string expected, CancellationToken ct)
    {
        using var doc = await NextAsync(peer, ct);
        if (Str(doc.RootElement, "type") != expected) throw new InvalidDataException("Unexpected session event");
    }

    static async Task<JsonDocument> NextAsync(IRealtimeWire peer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var doc = JsonDocument.Parse(await peer.ReceiveAsync(ct), new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (Str(doc.RootElement, "type") != "error") return doc;
        using (doc) throw ProviderErrors.Reject(doc.RootElement);
    }

    // A fixed 1.79s synthetic Mandarin request. Give the sender time to start
    // and VAD enough trailing silence to close the turn. Never open a device.
    static async Task SendSampleAsync(IQwenLiveConnection peer, CancellationToken ct)
    {
        const int block = 1280; // 40 ms of mono PCM16 at 16 kHz
        using var clip = typeof(QwenConnectionCheck).Assembly.GetManifestResourceStream("Groundfly.ConnectionTest.pcm")
            ?? throw new InvalidDataException("Missing test clip");
        byte[] pcm = new byte[(22 + (clip.Length + block - 1) / block + 55) * block];
        clip.ReadExactly(pcm.AsSpan(22 * block, checked((int)clip.Length)));
        var clock = Stopwatch.StartNew();
        for (int offset = 0; offset < pcm.Length; offset += block)
        {
            ct.ThrowIfCancellationRequested();
            await peer.SendAudioAsync(new(pcm.AsMemory(offset, block), offset / 2), ct);
            var delay = (offset + block) / 32 - clock.ElapsedMilliseconds;
            if (delay > 0) await Task.Delay((int)delay, ct);
        }
    }

    // The transport pumps events while the sample plays. Only accept the
    // final text of this one committed utterance. Never run or display output.
    internal static async Task VerifyAsync(IRealtimeWire peer, string challenge, CancellationToken ct)
    {
        string? input = null, response = null;
        bool committed = false;
        for (int i = 0; i < 64; i++)
        {
            using var doc = await NextAsync(peer, ct);
            var e = doc.RootElement;
            switch (Str(e, "type"))
            {
                case "input_audio_buffer.speech_started" when input == null:
                    input = Str(e, "item_id");
                    if (string.IsNullOrWhiteSpace(input)) throw new InvalidDataException();
                    break;
                case "input_audio_buffer.committed" when !committed && input != null && Str(e, "item_id") == input:
                    committed = true;
                    break;
                case "response.created" when committed && response == null:
                    response = Str(e.GetProperty("response"), "id");
                    if (string.IsNullOrWhiteSpace(response)) throw new InvalidDataException();
                    break;
                case "response.done" when response != null:
                    var end = e.GetProperty("response");
                    if (Str(end, "id") == response && Str(end, "status") == "completed" &&
                        end.TryGetProperty("output", out var items) && items.ValueKind == JsonValueKind.Array &&
                        items.GetArrayLength() == 1 && Str(items[0], "type") == "message" &&
                        Str(items[0], "role") == "assistant" && Str(items[0], "status") == "completed" &&
                        items[0].TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array &&
                        parts.GetArrayLength() == 1 && Str(parts[0], "type") == "text" &&
                        Str(parts[0], "text")?.Trim() == challenge)
                    {
                        ct.ThrowIfCancellationRequested();
                        return;
                    }
                    if (end.TryGetProperty("status_details", out var details) && details.ValueKind == JsonValueKind.Object &&
                        details.TryGetProperty("error", out _)) throw ProviderErrors.Reject(details);
                    throw new InvalidDataException("Unverified reply");
                case "input_audio_buffer.speech_started" or "input_audio_buffer.committed" or "response.created" or
                     "response.done" or "session.created" or "session.updated" or "response.function_call_arguments.done":
                    throw new InvalidDataException("Unexpected test turn");
            }
        }
        throw new InvalidDataException("Missing test response");
    }
}
