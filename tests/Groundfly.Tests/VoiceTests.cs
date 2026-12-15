using Groundfly.Core;
using System.Runtime.CompilerServices;
using System.Text.Json;

static class VoiceTests
{
    const string Ok = """{"mode":"apply","kind":"bar","legend":"right"}""";
    const string Changed = """{"mode":"apply","color":"orange"}""";

    public static async Task Run(Action<bool,string> check)
    {
        check(QwenTurn.Decode(Ok)?.Targets.SequenceEqual([Target.Bar, Target.Right]) == true, "strict Qwen goal decoder");
        check(QwenTurn.Decode("""{"mode":"point","color":"blue"}""")?.Mode == Mode.Point, "voice preview only");
        foreach (string bad in new[] { "{", "[]", """{"mode":"apply"}""", """{"mode":"apply","kind":"other"}""",
            """{"mode":"apply","kind":"bar","key":"enter"}""", """{"mode":"apply","kind":"bar","kind":"line"}""" })
            check(QwenTurn.Decode(bad) == null, "reject invalid tool arguments");
        check(DashScopeWire.Endpoint("llm-test", "cn").Host == "llm-test.cn-beijing.maas.aliyuncs.com", "workspace endpoint (Beijing)");
        check(DashScopeWire.Endpoint("llm-test", "sg").Host == "llm-test.ap-southeast-1.maas.aliyuncs.com", "workspace endpoint (Singapore)");
        foreach (var workspace in new[] { "", "x@bad", "a.b", "example/path", "x?model=bad", "x#bad" })
        {
            try { DashScopeWire.Endpoint(workspace, "cn"); throw new Exception("Unsafe endpoint"); }
            catch (ArgumentException) { check(true, "reject invalid workspace ID"); }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var scenario in new[] { "ok", "stale", "changed", "duplicate", "aborted", "unknown", "cancel", "repeat", "disconnect" })
        {
            var wire = new FakeWire(scenario);
            using var turn = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            int applied = 0;
            try
            {
                var result = await new QwenTurn(wire).ListenAsync(wire.Audio(), [255,216,255,217],
                    _ => { if (scenario == "cancel" && wire.Sent.Count > 1) turn.Cancel(); },
                    (goal, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!wire.Closed || !goal.Targets.SequenceEqual([Target.Bar, Target.Right]))
                            throw new Exception("Bad goal or mic still open");
                        applied++;
                        return Task.FromResult(Outcome.Done);
                    }, turn.Token);
                check(scenario == "ok" ? result == Outcome.Done && applied == 1 :
                    scenario is not ("cancel" or "repeat" or "disconnect") && result == null && applied == 0, "mock turn: " + scenario);
            }
            catch (InvalidDataException) when (scenario is "repeat" or "disconnect")
            {
                check(applied == 1, "no duplicate effects after " + scenario);
            }
            catch (OperationCanceledException) when (scenario == "cancel" && !timeout.IsCancellationRequested)
            {
                check(true, "cancel while streaming");
            }
            check(wire.Closed, "mic closed: " + scenario);
            if (scenario == "ok")
                check(wire.Sent.SequenceEqual(["session.update", "input_audio_buffer.append", "input_image_buffer.append", "conversation.item.create", "response.create"]),
                    "VAD: PCM before JPEG, only one explicit continuation after tool output");
        }
    }

    sealed class FakeWire(string scenario) : IRealtimeWire
    {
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
                var vad = session.GetProperty("turn_detection");
                var fmt = session.GetProperty("audio").GetProperty("input").GetProperty("format");
                if (vad.GetProperty("type").GetString() != "semantic_vad" || vad.TryGetProperty("create_response", out _) ||
                    session.TryGetProperty("tool_choice", out _) || session.TryGetProperty("smooth_output", out _) ||
                    fmt.GetProperty("sample_rate").GetInt32() != 16000 || fmt.GetProperty("channels").GetInt32() != 1 ||
                    fmt.GetProperty("sample_format").GetString() != "s16le") throw new Exception("Invalid VAD config");
            }
            if (Sent[^1] == "conversation.item.create")
            {
                var item = d.RootElement.GetProperty("item");
                if (item.GetProperty("type").GetString() != "function_call_output" ||
                    item.GetProperty("call_id").GetString() != "call1" || !item.GetProperty("output").GetString()!.Contains("Done"))
                    throw new Exception("Wrong receipt");
            }
            if (Sent[^1] == "input_image_buffer.append") frame.TrySetResult();
            return Task.CompletedTask;
        }

        public async Task<string> ReceiveAsync(CancellationToken token)
        {
            var call = new { type="function_call", name=scenario=="unknown"?"shell":"chart_goal", call_id="call1",
                status="completed", arguments=scenario=="changed"? Changed : Ok };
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
                    response_id="r1", call_id="call1", name="chart_goal", arguments=Ok });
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
}
