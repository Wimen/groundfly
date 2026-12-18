using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

public enum DraftStage { Begin, Delta, Ready }
public enum DraftKind { Input, Append, NewLine, Revision }

// A bounded display sample, never a command, caption or permission to write.
public sealed class DraftHint
{
    public DraftStage Stage { get; }
    public DraftKind Kind { get; }
    [JsonIgnore] public string? Target { get; }
    [JsonIgnore] public string? Excerpt { get; }
    public int Characters { get; }
    internal DraftHint(DraftStage stage,DraftKind kind,string? target,string? excerpt,int characters) =>
        (Stage,Kind,Target,Excerpt,Characters) = (stage,kind,target,excerpt,characters);

    static readonly string[] Protected = ["密码","口令","验证码","密钥","私钥","动态码","令牌","安全码","身份证",
        "信用卡","银行卡","password","passwd","passcode","passphrase","secret","apikey","token","bearer","otp","pin"];

    public static bool Sensitive(string text)
    {
        var compact = string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return text.Contains('\uFFFD') || text.Contains("sk-",StringComparison.OrdinalIgnoreCase) ||
            text.Contains('@') || text.Any(char.IsDigit) || Protected.Any(word=>compact.Contains(word,StringComparison.Ordinal));
    }
}

// Display-only state for a single Qwen response. The final proposal is
// validated separately and never assembled from these fragments.
internal sealed class DraftStream(string response,string tool,Action<DraftHint?> show,Func<string,bool> claim)
{
    const int MaxArguments = 4096;
    readonly StringBuilder prefix = new();
    string? call, item;
    bool closed;
    DraftHint? visible;

    bool Owns(JsonElement packet)
    {
        if (Str(packet,"response_id") != response ||
            Str(packet,"call_id") is not { Length: >0 and <=256 } id || string.IsNullOrWhiteSpace(id) ||
            (packet.TryGetProperty("name",out _) && Str(packet,"name") != tool) ||
            (packet.TryGetProperty("output_index",out var slot) &&
                (slot.ValueKind != JsonValueKind.Number || !slot.TryGetInt32(out int index) || index != 0))) return false;
        if (packet.TryGetProperty("item_id",out _))
        {
            if (Str(packet,"item_id") is not { Length: >0 and <=256 } current ||
                string.IsNullOrWhiteSpace(current) || item != null && item != current) return false;
            item = current;
        }
        if (call != null) return call == id;
        call = id;
        return claim(id);
    }

    internal void Append(JsonElement packet)
    {
        if (closed) { Clear(); return; }
        try
        {
            if (!Owns(packet) || Str(packet,"delta") is not { } delta || delta.Length > MaxArguments-prefix.Length)
            { Clear(); return; }
            prefix.Append(delta);
            if (!Read(Encoding.UTF8.GetBytes(prefix.ToString()),out var hint)) { Clear(); return; }
            if (hint != null) Publish(hint);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { Clear(); }
    }

    internal void Complete(JsonElement packet)
    {
        if (closed) return;
        try
        {
            // Withdraw a revision without redirecting an existing preview.
            if (visible == null || !Owns(packet) || Str(packet,"name") != tool ||
                Str(packet,"arguments") is not { Length: >0 and <=MaxArguments } args ||
                !args.StartsWith(prefix.ToString(),StringComparison.Ordinal) ||
                DesktopPlan.Decode(args)?.Steps[0] is not { WritesText:true } step ||
                !Read(Encoding.UTF8.GetBytes(args),out var hint) || hint == null ||
                hint.Kind != visible.Kind || hint.Target != step.Target)
            { Clear(); return; }
            closed = true;
            prefix.Clear();
            Publish(new(DraftStage.Ready,hint.Kind,hint.Target,hint.Excerpt,hint.Characters));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { Clear(); }
    }

    void Publish(DraftHint hint)
    {
        if (hint.Stage == DraftStage.Begin && visible != null) return;
        if (hint.Stage == DraftStage.Delta && visible == null)
        {
            Publish(new(DraftStage.Begin,hint.Kind,hint.Target,null,0));
            if (closed) return;
        }
        if (visible != null && visible.Kind == hint.Kind && visible.Stage == hint.Stage &&
            visible.Target == hint.Target && visible.Characters == hint.Characters &&
            visible.Excerpt == hint.Excerpt) return;
        visible = hint;
        try { show(hint); }
        catch (Exception) { Clear(); } // Presentation cannot fail the conversation.
    }

    internal void Clear()
    {
        closed = true;
        prefix.Clear();
        if (visible == null) return;
        visible = null;
        try { show(null); }
        catch (Exception) { /* A closing display cannot affect the provider. */ }
    }

    // Only the first step is eligible. Utf8JsonReader leaves incomplete
    // strings unread. Inspect only the value of an identified text action.
    internal static bool Read(ReadOnlySpan<byte> bytes,out DraftHint? hint)
    {
        hint = null;
        var reader = new Utf8JsonReader(bytes,false,default);
        if (!reader.Read()) return true;
        if (reader.TokenType != JsonTokenType.StartObject) return false;
        if (!reader.Read()) return true;
        if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("steps")) return false;
        if (!reader.Read()) return true;
        if (reader.TokenType != JsonTokenType.StartArray) return false;
        if (!reader.Read()) return true;
        if (reader.TokenType != JsonTokenType.StartObject) return false;
        DraftKind? kind = null;
        string? value = null, target = null;
        bool complete = false, partial = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) { complete = true; break; }
            if (reader.TokenType != JsonTokenType.PropertyName) return false;
            var key = reader.GetString();
            if (key switch { "action"=>kind!=null, "target"=>target!=null, "value"=>value!=null, _=>true }) return false;
            if (!reader.Read())
            {
                if (key == "value" && kind != null)
                {
                    partial = true;
                    if (!PartialValue(bytes[(int)reader.BytesConsumed..],out value)) return false;
                }
                break;
            }
            if (reader.TokenType != JsonTokenType.String) return false;
            var text = reader.GetString()!;
            switch (key)
            {
                case "action":
                    kind = text switch { "type"=>DraftKind.Input,"append"=>DraftKind.Append,
                        "new_line"=>DraftKind.NewLine,"replace_last"=>DraftKind.Revision,_=>null };
                    if (kind == null) return false;
                    break;
                case "target":
                    if (!DesktopCommand.Literal(text,80) || DraftHint.Sensitive(text)) return false;
                    target = text.Trim();
                    break;
                case "value":
                    if (!DesktopCommand.Literal(text,256)) return false;
                    value = text;
                    break;
            }
        }
        if (kind == null) return !complete;
        if (kind != DraftKind.Input && target != null || complete && value == null) return false;
        if (partial && value?.All(c=>c==' ')==true) value=null;
        if (!string.IsNullOrEmpty(value) && (!DesktopCommand.Literal(value,256) || DraftHint.Sensitive(value)))
            return false;
        var starts = StringInfo.ParseCombiningCharacters(value ?? "");
        // A late label may still identify a password field. Do not expose
        // type's value before its label is known or the object has ended.
        string? excerpt = kind == DraftKind.Input && target == null && !complete ? null : value;
        // Wait for a word boundary before displaying an unfinished ASCII
        // token. For example, a split key prefix must not appear on screen.
        if (partial && excerpt != null)
        {
            int end = excerpt.Length;
            bool word = false;
            while (end>0 && excerpt[end-1] is >= '!' and <= '~')
                word |= char.IsAsciiLetterOrDigit(excerpt[--end]);
            if (word) excerpt = end == 0 ? null : excerpt[..end];
        }
        if (excerpt?.Length > 18)
        {
            var offsets = StringInfo.ParseCombiningCharacters(excerpt);
            if (offsets.Length > 18) excerpt = "…" + excerpt[offsets[^18]..];
            if (excerpt.Length > 64) excerpt = null;
        }
        hint = new(starts.Length == 0 ? DraftStage.Begin : DraftStage.Delta,kind.Value,target,excerpt,starts.Length);
        return true;
    }

    static bool PartialValue(ReadOnlySpan<byte> bytes,out string? value)
    {
        value = null;
        if (bytes.IsEmpty) return true;
        if (bytes[0] != '"') return false;
        var text = new StringBuilder();
        bytes = bytes[1..];
        while (!bytes.IsEmpty)
        {
            if (bytes[0] == '\\')
            {
                if (bytes.Length < 2) break;
                if (bytes[1] == 'u')
                {
                    if (bytes.Length < 6) break;
                    if (!ushort.TryParse(bytes.Slice(2,4),NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,out var unit)) return false;
                    text.Append((char)unit);
                    bytes = bytes[6..];
                }
                else
                {
                    if (bytes[1] is not ((byte)'"' or (byte)'\\' or (byte)'/')) return false;
                    text.Append((char)bytes[1]);
                    bytes = bytes[2..];
                }
            }
            else
            {
                var status = Rune.DecodeFromUtf8(bytes,out var rune,out int consumed);
                if (status == OperationStatus.NeedMoreData) break;
                if (status != OperationStatus.Done || rune.Value == '"') return false;
                text.Append(rune);
                bytes = bytes[consumed..];
            }
            if (text.Length > 256) return false;
        }
        if (text.Length != 0 && char.IsHighSurrogate(text[^1])) text.Length--;
        if (text.Length != 0) value = text.ToString();
        return true;
    }
}
