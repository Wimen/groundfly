using System.Text;
using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

// Deliberately carries no command, text to type, note, screen coordinates or
// authorization. Only a locally resolvable name can produce a transient mark.
public sealed record TargetHint(string Label, MarkerShape Shape);

// One instance per live proposal response. The caller filters response IDs.
// Only the first complete step is useful while later steps are streaming.
// RealtimeResponse still validates the entire tool independently.
internal sealed class ProposalHint(string tool, Action<TargetHint?> show)
{
    readonly StringBuilder prefix = new();
    string? call, item;
    TargetHint? visible;
    bool closed;

    internal void Append(JsonElement packet)
    {
        if (closed) return;
        if (Str(packet, "call_id") is not { Length: > 0 and <= 256 } id || string.IsNullOrWhiteSpace(id) ||
            Str(packet, "item_id") is not { Length: > 0 and <= 256 } current || string.IsNullOrWhiteSpace(current) ||
            !packet.TryGetProperty("output_index", out var slot) || slot.ValueKind != JsonValueKind.Number ||
            !slot.TryGetInt32(out var index) || index != 0 ||
            (call != null && (call != id || item != current)) ||
            (packet.TryGetProperty("name",out _) && Str(packet,"name") != tool) ||
            Str(packet,"delta") is not { } delta || delta.Length > 4096 - prefix.Length)
        {
            Clear();
            return;
        }
        call = id;
        item = current;
        if (visible != null) return;
        prefix.Append(delta);
        if (!delta.Contains('}')) return;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(prefix.ToString()), false, default);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
                !reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("steps") ||
                !reader.Read() || reader.TokenType != JsonTokenType.StartArray ||
                !reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
                !JsonDocument.TryParseValue(ref reader, out var first)) return;
            using (first)
            {
                if (Describe(DesktopPlan.DecodeStep(first.RootElement)) is { } hint)
                {
                    prefix.Clear();
                    show(visible = hint);
                }
                else Clear();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            Clear();
        }
    }

    // A provider may send a complete argument object without any deltas.
    // Withdraw a mismatched mark instead of redirecting it to a second target.
    internal void Complete(JsonElement packet)
    {
        if (closed) return;
        closed = true;
        prefix.Clear();
        if ((call != null && (call != Str(packet,"call_id") || item != Str(packet,"item_id"))) ||
            Str(packet,"arguments") is not { } args || DesktopPlan.Decode(args) is not { } plan ||
            Describe(plan.Steps[0]) is not { } final || (visible != null && final != visible))
            Clear();
        else if (visible == null) show(visible = final);
    }

    internal void Clear()
    {
        closed = true;
        prefix.Clear();
        if (visible == null) return;
        visible = null;
        show(null);
    }

    static TargetHint? Describe(DesktopCommand? step) => step?.Action switch
    {
        DesktopAction.Fill when step.Target != null => new(step.Target, MarkerShape.Box),
        DesktopAction.Point or DesktopAction.Click or DesktopAction.Check or DesktopAction.Uncheck =>
            new(step.Value, step.Shape),
        _ => null
    };
}
