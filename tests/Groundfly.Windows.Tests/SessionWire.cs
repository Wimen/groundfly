using System.Text.Json;
using Groundfly.Core;

// Log fixed event names and numeric usage only. Text, images, arguments,
// credentials, URLs and raw provider errors are never written to CI.
sealed class SessionWire(IRealtimeWire inner, Action<string> log) : IRealtimeWire
{
    internal int Captions { get; private set; }
    bool identified;
    string? speech;
    bool argumentStarted;
    internal int Images { get; private set; }
    internal Action<byte[]>? ImageSent { get; init; }
    internal bool LastWasTool { get; private set; }
    internal bool RejectedProposal { get; private set; }
    internal int Responses { get; private set; }
    internal int Receipts { get; private set; }
    internal int Tokens { get; private set; }
    internal readonly List<string> Outcomes = [];
    public async Task SendAsync(string json, CancellationToken token)
    {
        using var parsed = JsonDocument.Parse(json);
        var e = parsed.RootElement;
        await inner.SendAsync(json, token);
        switch (e.GetProperty("type").GetString())
        {
            case "input_image_buffer.append":
                ImageSent?.Invoke(e.GetProperty("image").GetBytesFromBase64());
                log($"frame {++Images}");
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
            case "session.updated": log("session ready"); break;
            case "input_audio_buffer.speech_started":
                speech = packet.GetProperty("item_id").GetString();
                log("server speech start");
                break;
            case "input_audio_buffer.committed":
                speech = null;
                log("server input committed");
                break;
            case "response.created":
                argumentStarted = false;
                log("response started");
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
                if (response.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                    usage.TryGetProperty("total_tokens", out var total) && total.TryGetInt32(out var count))
                    Tokens += count;
                var tool = response.TryGetProperty("output", out var list) && list.ValueKind == JsonValueKind.Array &&
                    list.EnumerateArray().Any(x => x.GetProperty("type").GetString() == "function_call");
                LastWasTool = tool;
                var kind = tool ? "tool" : "no tool";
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
            RejectedProposal = DesktopPlan.Decode(args) == null;
            log($"plan fields {root.EnumerateObject().Count()}, steps type {steps.ValueKind}, validated {DesktopPlan.Decode(args) != null}");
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
                        if (name == "action" && s is "type" or "click" or "check" or "uncheck" or "point" or "key" or "scroll" or "explain")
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
