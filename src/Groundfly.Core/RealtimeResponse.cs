using System.Text.Json;

namespace Groundfly.Core;

// A function proposal is tentative until the final response names the same
// call and repeats the complete arguments. Never execute a partial delta.
internal sealed class RealtimeResponse(string id, string tool, string? alternative=null)
{
    public string Id { get; } = id;
    public string? CallId { get; private set; }
    public string? MatchedTool { get; private set; }
    string? arguments;
    bool invalid;

    public static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var item) &&
        item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    public bool Record(JsonElement packet)
    {
        if (invalid || CallId != null || Str(packet, "response_id") != Id ||
            Str(packet,"name") is not { } name || name!=tool && name!=alternative ||
            Str(packet, "call_id") is not { Length: > 0 and <= 256 } call || string.IsNullOrWhiteSpace(call) ||
            Str(packet, "arguments") is not { Length: > 0 and <= 4096 } args)
        {
            invalid = true;
            return false;
        }
        CallId = call;
        MatchedTool = name;
        arguments = args;
        return true;
    }

    public string? Finish(JsonElement end)
    {
        if (invalid || CallId == null || arguments == null || Str(end, "id") != Id ||
            Str(end, "status") != "completed" || !end.TryGetProperty("output", out var output) ||
            output.ValueKind != JsonValueKind.Array) return null;
        int calls = 0;
        foreach (var entry in output.EnumerateArray())
        {
            if (Str(entry, "type") == "message") continue;
            if (Str(entry, "type") != "function_call" || ++calls != 1 || Str(entry, "status") != "completed" ||
                Str(entry, "name") != MatchedTool || Str(entry, "call_id") != CallId ||
                Str(entry, "arguments") != arguments) return null;
        }
        return calls == 1 ? arguments : null;
    }

    public static bool IsTextOnly(JsonElement end) =>
        Str(end, "status") == "completed" && end.TryGetProperty("output", out var output) &&
        output.ValueKind == JsonValueKind.Array && output.EnumerateArray().All(x => Str(x, "type") == "message");
}
