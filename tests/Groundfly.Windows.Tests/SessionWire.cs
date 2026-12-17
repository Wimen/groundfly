using System.Text.Json;
using Groundfly.Core;

// Log fixed event names and numeric usage only. Text, images, arguments,
// credentials, URLs and raw provider errors are never written to CI.
sealed class SessionWire(IRealtimeWire inner, Action<string> log) : IRealtimeWire
{
    public string? QwenModel => inner.QwenModel;
    internal bool WindowSteps { get; init; }
    internal bool Continuous { get; init; }
    internal int Captions { get; private set; }
    internal int SpeechStarts { get; private set; }
    internal int SpeechCommits { get; private set; }
    bool identified;
    string? speech;
    bool argumentStarted;
    readonly Dictionary<string,int> responseNumbers = new();

    int Number(JsonElement response)
    {
        if (RealtimeResponse.Str(response,"id") is not { Length: > 0 and <= 256 } id) return 0;
        responseNumbers.TryAdd(id, responseNumbers.Count + 1);
        return responseNumbers[id];
    }

    static int Count(JsonElement usage,string field) =>
        usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(field,out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0 ? count : -1;

    static string Classify(JsonElement response)
    {
        if (!response.TryGetProperty("output",out var list) || list.ValueKind != JsonValueKind.Array) return "absent";
        if (list.GetArrayLength()==0) return "empty";
        if (list.EnumerateArray().Any(x => RealtimeResponse.Str(x,"type") == "function_call")) return "tool";
        return list.EnumerateArray().All(x => RealtimeResponse.Str(x,"type") == "message") ? "message" : "other";
    }
    int images;
    internal int Images => Volatile.Read(ref images);
    internal Action<byte[]>? ImageSent { get; init; }
    internal bool LastWasTool { get; private set; }
    internal int Responses { get; private set; }
    internal int Receipts { get; private set; }
    internal int Tokens { get; private set; }
    internal readonly List<string> Outcomes = [];
    public async Task SendAsync(string json, CancellationToken token)
    {
        using var parsed = JsonDocument.Parse(json);
        var e = parsed.RootElement;
        // Preserve context for UI observers. A measured image with no UI
        // callback can release the shared sender as soon as the wire writes.
        bool useContext = ImageSent != null || RealtimeResponse.Str(e,"type") != "input_image_buffer.append";
        await inner.SendAsync(json, token).ConfigureAwait(useContext);
        switch (e.GetProperty("type").GetString())
        {
            case "session.update" when e.GetProperty("session").TryGetProperty("turn_detection",out var vad):
                // Log the detector actually sent, separately from the server echo.
                var detector = RealtimeResponse.Str(vad,"type") switch
                {
                    "semantic_vad" => nameof(QwenVad.Semantic),
                    "semantic_vad_ec" when Count(vad,"silence_duration_ms") is >= 0 and var interval
                        => $"SemanticEc{interval}",
                    "semantic_vad_ec" => nameof(QwenVad.SemanticEc),
                    "server_vad" => nameof(QwenVad.Server),
                    _ => null
                };
                if (detector != null) log($"Qwen voice activity detection {detector}");
                break;
            case "input_image_buffer.append":
                ImageSent?.Invoke(e.GetProperty("image").GetBytesFromBase64());
                log($"frame {Interlocked.Increment(ref images)}");
                break;
            case "conversation.item.create" when e.GetProperty("item").GetProperty("type").GetString() == "function_call_output":
                using (var value = JsonDocument.Parse(e.GetProperty("item").GetProperty("output").GetString()!))
                    Outcomes.Add(value.RootElement.GetProperty("outcome").GetString()!);
                log($"receipt {++Receipts}");
                break;
        }
    }

    public async Task<string> ReceiveAsync(CancellationToken token)
    {
        var json = await inner.ReceiveAsync(token);
        using var parsed = JsonDocument.Parse(json);
        var packet = parsed.RootElement;
        switch (packet.GetProperty("type").GetString())
        {
            case "conversation.item.created" when packet.TryGetProperty("item",out var created) &&
                RealtimeResponse.Str(created,"type") == "function_call_output":
                log("provider echoed tool receipt");
                break;
            case "conversation.item.input_audio_transcription.delta":
                if (++Captions == 1) log("first partial caption received");
                var sameTurn = packet.TryGetProperty("item_id",out var cid) && cid.GetString() == speech;
                if (!identified)
                {
                    var heard = (packet.TryGetProperty("text", out var text) ? text.GetString() : "") +
                        (packet.TryGetProperty("stash", out var stash) ? stash.GetString() : "");
                    if (SpeechCue.Point(heard, ["会议主题", "显示议程"])?.Value == "会议主题")
                    {
                        identified = true;
                        log($"first caption match for synthetic field, active turn {sameTurn}");
                    }
                }
                break;
            case "conversation.item.input_audio_transcription.failed": log("no partial captions"); break;
            case "session.updated":
                log("session ready");
                if (packet.TryGetProperty("session",out var details) && details.ValueKind == JsonValueKind.Object &&
                    details.TryGetProperty("turn_detection",out var vad) &&
                    RealtimeResponse.Str(vad,"type") is { } detector &&
                    detector is "server_vad" or "semantic_vad" or "semantic_vad_ec")
                    log($"server detector {detector}, silence milliseconds {Count(vad,"silence_duration_ms")}");
                break;
            case "input_audio_buffer.speech_started":
                speech = packet.GetProperty("item_id").GetString();
                SpeechStarts++;
                log("server speech start");
                break;
            case "input_audio_buffer.committed":
                speech = null;
                SpeechCommits++;
                log("server input committed");
                break;
            case "response.created":
                argumentStarted = false;
                log($"response started (local id {Number(packet.GetProperty("response"))})");
                break;
            case "response.function_call_arguments.delta":
                if (!argumentStarted) log("first tool argument fragment received");
                argumentStarted = true;
                break;
            case "response.function_call_arguments.done":
                log("tool proposal received");
                if (packet.GetProperty("name").GetString() == "propose_steps") Inspect(packet.GetProperty("arguments").GetString()!);
                break;
            case "response.done":
                Responses++;
                var response = packet.GetProperty("response");
                response.TryGetProperty("usage",out var usage);
                var total = Count(usage,"total_tokens");
                if (total > 0) Tokens += total;
                var rawStatus = RealtimeResponse.Str(response,"status");
                var status = rawStatus is "completed" or "failed" or "incomplete" or "cancelled" or "canceled"
                    ? rawStatus : "unknown";
                var shape = Classify(response);
                LastWasTool = shape == "tool";
                var kind = LastWasTool ? "tool" : "no tool";
                log($"local id {Number(response)}, status {status}, output {shape}, tokens this reply {total}, input {Count(usage,"input_tokens")}, output {Count(usage,"output_tokens")}");
                log($"response {Responses} ended ({kind}), reported tokens so far {Tokens}");
                break;
            case "input_image_buffer.rejected":
            case "error":
                log($"provider error category {ProviderErrors.Classify(packet)}");
                break;
        }
        return json;
    }

    // Describe JSON shape without printing the prompt, labels or any argument value.
    void Inspect(string args)
    {
        try
        {
            using var data = JsonDocument.Parse(args);
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("steps", out var steps))
            {
                log($"missing steps, root type {root.ValueKind}");
                return;
            }
            var valid = Continuous ? Collaboration.Decision.Decode(args) != null : WindowSteps ? WindowTask.Step.Decode(args) != null : DesktopPlan.Decode(args) != null;
            log($"plan fields {root.EnumerateObject().Count()}, steps type {steps.ValueKind}, validated {valid}");
            if (steps.ValueKind != JsonValueKind.Array) return;
            foreach (var step in steps.EnumerateArray().Take(6))
            {
                if (step.ValueKind != JsonValueKind.Object) { log($"step type {step.ValueKind}"); continue; }
                var fields = step.EnumerateObject().Select(p =>
                {
                    var name = p.Name is "action" or "value" or "target" or "x" or "y" ? p.Name : "extra";
                    if (p.Value.ValueKind == JsonValueKind.String)
                    {
                        var s = p.Value.GetString()!;
                        if (name == "action" && s is "type" or "click" or "check" or "uncheck" or "point" or "key" or "scroll" or "explain" or "wait" or "finish" or "blocked" or "collaborate" or "visit" or "open_app" or "select")
                            return $"action={s}";
                        return $"{name}=string({s.Length})";
                    }
                    if (p.Value.ValueKind == JsonValueKind.Number)
                        return $"{name}=validCoordinate({p.Value.TryGetInt32(out var xy) && xy is >= 0 and <= 1000})";
                    return $"{name}={p.Value.ValueKind}";
                });
                log("step " + string.Join(" ", fields.Take(8)));
            }
        }
        catch (JsonException) { log("invalid tool JSON"); }
    }
}
