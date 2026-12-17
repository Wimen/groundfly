using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;

// A duplex manual session. The next event depends on the client's actual
// packets, including the image and the verified receipt of the previous call.
sealed class WindowTaskWire(Func<byte[], string> reply) : IRealtimeWire
{
    readonly Channel<string> incoming = Channel.CreateUnbounded<string>();
    byte[]? frame;
    int inputs;
    internal int Connections, Setups, Images, Requests, Receipts;
    internal Action<JsonElement>? Observe { get; set; }
    internal Func<string, string>? Rewrite { get; init; }
    internal bool Pause { get; init; }
    internal List<string> Sent = [];

    internal QwenWindowSession Open(CancellationToken token = default) => new(this, ConnectAsync, token);

    internal Task ConnectAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (++Connections != 1) throw new Exception("Unexpected reconnect");
        Emit(new { type = "session.created" });
        return Task.CompletedTask;
    }

    internal void Emit(object e)
    {
        var json = JsonSerializer.Serialize(e);
        incoming.Writer.TryWrite(Rewrite?.Invoke(json) ?? json);
    }

    internal void Disconnect() => incoming.Writer.TryComplete(new IOException("Lost connection"));
    public Task<string> ReceiveAsync(CancellationToken ct) => incoming.Reader.ReadAsync(ct).AsTask();

    public Task SendAsync(string json, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var packet = JsonDocument.Parse(json);
        var e = packet.RootElement;
        Observe?.Invoke(e);
        var type = e.GetProperty("type").GetString()!;
        Sent.Add(type);
        switch (type)
        {
            case "session.update":
                if (++Setups != 1 || e.GetProperty("session").GetProperty("turn_detection").ValueKind != JsonValueKind.Null)
                    throw new Exception("Expected one manual configuration");
                Emit(new { type = "session.updated" });
                break;
            case "input_audio_buffer.append":
                if (Requests != Receipts || e.GetProperty("audio").GetBytesFromBase64() is not { Length:6400 } pcm ||
                    pcm.Any(b => b != 0)) throw new Exception("Expected silence after receipt");
                break;
            case "input_image_buffer.append":
                if (frame != null || Sent[^2] != "input_audio_buffer.append") throw new Exception("Unexpected image");
                frame = e.GetProperty("image").GetBytesFromBase64();
                Images++;
                break;
            case "input_audio_buffer.commit":
                if (frame == null || Images != Requests + 1) throw new Exception("Missing frame");
                Emit(new { type = "input_audio_buffer.committed", item_id = "img-" + Images });
                break;
            case "conversation.item.create":
                var item = e.GetProperty("item");
                if (item.GetProperty("type").GetString() == "function_call_output")
                {
                    if (item.GetProperty("call_id").GetString() != "call-" + Requests ||
                        item.GetProperty("output").GetString() != """{"outcome":"Done"}""" ||
                        ++Receipts != Requests || frame != null) throw new Exception("Wrong receipt");
                    Emit(new { type = "conversation.item.created", item = new { type = "function_call_output" } });
                    break;
                }
                if (item.GetProperty("role").GetString() != "user" ||
                    item.GetProperty("content")[0].GetProperty("type").GetString() != "input_text" ||
                    ++inputs != Images) throw new Exception("Missing task instruction");
                break;
            case "response.create":
                if (frame == null || ++Requests != inputs || Requests != Images)
                    throw new Exception("Never request a separate summary");
                var args = reply(frame);
                frame = null;
                if (Pause) break;
                var id = "resp-" + Requests;
                var call = new { type = "function_call", name = "propose_steps", status = "completed",
                    call_id = "call-" + Requests, arguments = args };
                Emit(new { type = "response.created", response = new { id } });
                Emit(new { type = "response.function_call_arguments.done", response_id = id, call.name, call.call_id, call.arguments });
                Emit(new { type = "response.done", response = new { id, status = "completed", output = new[] { call } } });
                break;
            default: throw new Exception("Unexpected packet " + type);
        }
        return Task.CompletedTask;
    }
}
