using System.Text.Json;
using Groundfly.Core;

// Log fixed event names and numeric usage only. Text, images, arguments,
// credentials, URLs and raw provider errors are never written to CI.
sealed class SessionWire(IRealtimeWire inner, Action<string> log) : IRealtimeWire
{
    internal int Images { get; private set; }
    internal bool LastWasTool { get; private set; }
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
            case "input_image_buffer.append": log($"frame {++Images}"); break;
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
            case "session.updated": log("session ready"); break;
            case "input_audio_buffer.speech_started": log("server speech start"); break;
            case "input_audio_buffer.committed": log("server input committed"); break;
            case "response.created": log("response started"); break;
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
            case "error":
                var code = packet.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("code", out var field) ? field.ToString() : "";
                log(code switch
                {
                    "InvalidApiKey" or "AccessDenied" => "authentication or permission error",
                    "InvalidParameter" or "InvalidRequest" => "provider rejected parameters",
                    "Throttling" or "QuotaExceeded" or "Arrearage" or "DataInspectionFailed" => "stop for account or service limit",
                    _ => "server returned an error"
                });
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
                        if (name == "action" && s is "type" or "click" or "point" or "key" or "scroll" or "explain")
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
