using System.IO;
using Groundfly.Core;
using System.Runtime.CompilerServices;
using System.Text.Json;

sealed class FakeWire(string scenario) : IRealtimeWire
{
    internal const string Ok = """{"mode":"apply","kind":"bar","legend":"right"}""";
    const string Changed = """{"mode":"apply","color":"orange"}""";

    const string OrangeBar = """{"mode":"apply","kind":"bar","color":"orange"}""";
    string Expected => scenario switch
    {
        "desktop" => """{"steps":[{"action":"click","value":"Preview"}]}""",
        "monthly" => """{"mode":"apply","month":3,"count":270}""",
        "replay" => OrangeBar, _ => Ok
    };
    string Tool => scenario == "desktop" ? "propose_steps" : "chart_goal";
    public void AudioPlayed() => frame.TrySetResult();

    readonly TaskCompletionSource frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int i;
    public bool Closed {get; private set;}
    public List<string> Sent {get;} = [];

    public async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct = default)
    {
        try
        {
            yield return new byte[1280];
            await Task.Delay(Timeout.Infinite, ct);
        }
        finally { Closed = true; }
    }

    public Task SendAsync(string json, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var d = JsonDocument.Parse(json);
        Sent.Add(d.RootElement.GetProperty("type").GetString()!);
        if (Sent[^1] == "session.update")
        {
            var session = d.RootElement.GetProperty("session");
            if (session.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString() != Tool)
                throw new Exception("Unexpected tool");
            var vad = session.GetProperty("turn_detection");
            var fmt = session.GetProperty("audio").GetProperty("input").GetProperty("format");
            if (vad.GetProperty("type").GetString() != "semantic_vad" || vad.TryGetProperty("create_response", out _) ||
                session.TryGetProperty("tool_choice", out _) || session.TryGetProperty("smooth_output", out _) ||
                fmt.GetProperty("sample_rate").GetInt32() != 16000 || fmt.GetProperty("type").GetString() != "pcm") throw new Exception("Invalid VAD config");
        }
        if (Sent[^1] == "conversation.item.create")
        {
            var item = d.RootElement.GetProperty("item");
            if (item.GetProperty("type").GetString() != "function_call_output" ||
                item.GetProperty("call_id").GetString() != "call1" || !item.GetProperty("output").GetString()!.Contains(scenario == "desktop" ? "Pointed" : "Done"))
                throw new Exception("Wrong receipt");
        }
        if (Sent[^1] == "input_image_buffer.append" && scenario != "replay") AudioPlayed();
        return Task.CompletedTask;
    }

    public async Task<string> ReceiveAsync(CancellationToken token)
    {
        var call = new { type="function_call", name=scenario=="unknown"?"shell":Tool, call_id="call1",
            status="completed", arguments=scenario=="changed"? Changed : Expected };
        switch (++i)
        {
            case 1: return """{"type":"session.created"}""";
            case 2: return """{"type":"session.updated"}""";
            case 3:
                await frame.Task.WaitAsync(token);
                return """{"type":"input_audio_buffer.speech_started"}""";
            case 4: return """{"type":"input_audio_buffer.speech_stopped"}""";
            case 5: return """{"type":"input_audio_buffer.committed"}""";
            case 6: return """{"type":"response.created","response":{"id":"r1"}}""";
            case 7: return JsonSerializer.Serialize(new { type="response.function_call_arguments.done",
                response_id="r1", call_id="call1", name=Tool, arguments=Expected });
            case 8: return JsonSerializer.Serialize(new { type="response.done", response = new
                { id=scenario=="stale"?"r0":"r1", status=scenario=="aborted"?"cancelled":"completed",
                  output=scenario=="duplicate"?new[]{call, call}:new[]{call} } });
            case 9:
                if (scenario == "disconnect") throw new InvalidDataException("Lost receipt");
                return """{"type":"response.created","response":{"id":"r2"}}""";
            case 10: return JsonSerializer.Serialize(new { type="response.done", response = new
                { id="r2", status="completed", output=scenario=="repeat"?new[]{call}:Array.Empty<object>() } });
            default: throw new InvalidOperationException("unexpected read");
        }
    }
}
