using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

internal sealed record MossCall(string Id, string ResponseId, string Arguments, string? TaskId, int Revision)
{
    internal string? Mode { get; init; }
    internal bool? HashVerified { get; init; }
    internal string? Digest { get; init; }
    internal string? ItemId { get; init; }
    internal int? OutputIndex { get; init; }

    internal bool MatchesCancellation(JsonElement data) =>
        MossCalls.UniqueFields(data) && MossCalls.Agrees(data,"type","response.function_call.cancel_requested") &&
        Str(data,"call_id") == Id &&
        (TaskId == null
            ? !data.TryGetProperty("task_id",out _) && !data.TryGetProperty("revision",out _)
            : Str(data,"task_id") == TaskId && MossCalls.Number(data,"revision") == Revision);
}

// One socket, one tentative proposal. Reserve both IDs at first sight so a
// local cancellation, conflicting packet or early summary cannot be replayed.
internal sealed class MossCalls(string name)
{
    readonly Lock gate = new();
    readonly HashSet<string> calls = [];
    readonly HashSet<string> responses = [];
    // A null version freezes a task after a conflict until the socket is replaced.
    sealed record Version(int Revision, string Mode);
    readonly Dictionary<string,Version?> versions = [];
    MossCall? pending;

    internal MossCall? Pending { get { lock (gate) return pending; } }

    internal static bool Identifier(string? value) => value is { Length: > 0 and <= 256 } &&
        value.All(c => c is >= '!' and <= '~');

    internal static bool UniqueFields(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return false;
        HashSet<string> names = [];
        return obj.EnumerateObject().All(p => names.Add(p.Name));
    }

    internal static int? Number(JsonElement data, string key) =>
        data.TryGetProperty(key,out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int i) ? i : null;

    internal static bool Agrees(JsonElement data, string key, string? value) =>
        !data.TryGetProperty(key,out var field) || field.ValueKind == JsonValueKind.String && field.GetString() == value;

    internal void Clear() { lock (gate) pending = null; }

    internal void Retire(string? call)
    {
        if (!Identifier(call)) return;
        lock (gate)
        {
            calls.Add(call!);
            if (pending?.Id == call) pending = null;
        }
    }

    // A rejected announcement (or an early cancellation) must also consume
    // its other identities. Otherwise a later revision can resurrect the same
    // task under a fresh call ID. Never displace a different active review.
    internal MossCall? Discard(JsonElement data)
    {
        var id = Str(data,"call_id");
        var reply = Str(data,"response_id");
        var task = Str(data,"task_id");
        lock (gate)
        {
            bool freshCall = Identifier(id) && calls.Add(id!);
            bool freshReply = Identifier(reply) && responses.Add(reply!);
            if (!Identifier(task)) return null;
            bool freshTask = !versions.ContainsKey(task!) && versions.Count < 128;
            if (freshTask || versions.ContainsKey(task!) && pending?.TaskId != task) versions[task!] = null;
            return freshCall && freshReply && freshTask ? Read(data,id!,reply!) : null;
        }
    }

    internal void Announce(JsonElement data)
    {
        var id = Str(data,"call_id");
        var rid = Str(data,"response_id");
        lock (gate)
        {
            bool freshCall = Identifier(id) && calls.Add(id!);
            bool freshReply = Identifier(rid) && responses.Add(rid!);
            if (pending != null && (pending.Id == id || pending.ResponseId == rid))
            {
                if (pending.Id != id || pending.ResponseId != rid || Read(data,id!,rid!) != pending)
                    pending = null;
                return;
            }
            if (!freshCall || !freshReply) return;

            var next = Read(data,id!,rid!);
            var task = Str(data,"task_id");
            if (Identifier(task) && !Advance(task!,Number(data,"revision"),next)) return;
            if (next == null) return;
            // Only a contiguous revision of the same task can supersede a
            // pending call. Two unrelated proposals have ambiguous ownership.
            pending = pending == null || next.TaskId != null && pending.TaskId == next.TaskId ? next : null;
        }
    }

    bool Advance(string key, int? revision, MossCall? next)
    {
        if (versions.TryGetValue(key,out var last))
        {
            if (last == null || revision < last.Revision) return false;
        }
        else if (versions.Count >= 128) return false;
        if (next == null || next.Revision != (last?.Revision ?? 0) + 1 || next.Revision > 32 ||
            last != null && next.Mode != last.Mode)
        {
            versions[key] = null;
            if (pending?.TaskId == key) pending = null;
            return false;
        }
        versions[key] = new(next.Revision,next.Mode!);
        return true;
    }

    MossCall? Read(JsonElement data, string id, string rid)
    {
        if (!UniqueFields(data) || !Agrees(data,"type","response.function_call_arguments.done") ||
            Str(data,"name") != name || Str(data,"arguments") is not { Length: > 0 and <= 4096 } args) return null;
        var item = Str(data,"item_id");
        var index = Number(data,"output_index");
        if (data.TryGetProperty("item_id",out _) && !Identifier(item) ||
            data.TryGetProperty("output_index",out _) && index is not >= 0) return null;

        var mode = Str(data,"execution_mode");
        var task = Str(data,"task_id");
        var revision = Number(data,"revision");
        var digest = Str(data,"arguments_sha256");
        if (mode is "async_query" or "async_effect")
        {
            if (!Identifier(task) || revision is not >= 1 ||
                data.TryGetProperty("arguments_sha256",out _) && digest == null) return null;
        }
        else if (!Agrees(data,"execution_mode","sync") || data.TryGetProperty("task_id",out _) ||
            data.TryGetProperty("revision",out _) || data.TryGetProperty("arguments_sha256",out _)) return null;
        if (!ValidArguments(args,digest)) return null;
        return new(id,rid,args,task,revision ?? 0)
        {
            Mode = mode, ItemId = item, OutputIndex = index,
            Digest = digest?.ToUpperInvariant(), HashVerified = digest == null ? null : true
        };
    }

    internal MossCall? Finish(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("response",out var end) ||
            Str(end,"id") is not string rid || !Identifier(rid)) return null;
        lock (gate)
        {
            var call = pending?.ResponseId == rid ? pending : null;
            if (call == null && !responses.Add(rid)) return null;
            if (call != null) pending = null;
            if (!end.TryGetProperty("output",out var output) || output.ValueKind != JsonValueKind.Array) return null;

            JsonElement item = default;
            int count = 0;
            foreach (var entry in output.EnumerateArray())
            {
                if (Str(entry,"type") == "message" && UniqueFields(entry) && !entry.TryGetProperty("call_id",out _))
                    continue;
                // Consume IDs even on unmatched or ambiguous summaries.
                var id = Str(entry,"call_id");
                if (Identifier(id)) calls.Add(id!);
                if (pending?.Id == id) pending = null;
                item = entry;
                count++;
            }
            if (call == null || count != 1 || !UniqueFields(data) || !UniqueFields(end) ||
                !Agrees(data,"type","response.done") || Str(end,"status") != "completed") return null;
            return MatchItem(call,item);
        }
    }

    MossCall? MatchItem(MossCall call, JsonElement item)
    {
        if (!UniqueFields(item) || Str(item,"type") != "function_call" || Str(item,"status") != "completed" ||
            Str(item,"call_id") != call.Id || Str(item,"name") != name || Str(item,"arguments") != call.Arguments ||
            !Agrees(item,"response_id",call.ResponseId) || !Agrees(item,"item_id",call.ItemId) ||
            !Agrees(item,"execution_mode",call.Mode ?? "sync") || !Agrees(item,"task_id",call.TaskId)) return null;
        if (item.TryGetProperty("output_index",out _) &&
            (call.OutputIndex == null || Number(item,"output_index") != call.OutputIndex)) return null;
        if (item.TryGetProperty("revision",out _) &&
            (call.TaskId == null || Number(item,"revision") != call.Revision)) return null;
        if (!item.TryGetProperty("arguments_sha256",out _)) return call;
        var digest = Str(item,"arguments_sha256");
        if (call.TaskId == null || digest == null || !ValidArguments(call.Arguments,digest) ||
            call.Digest != null && !call.Digest.Equals(digest,StringComparison.OrdinalIgnoreCase)) return null;
        return call with { Digest = digest.ToUpperInvariant(), HashVerified = true };
    }

    static bool ValidArguments(string args, string? digest)
    {
        try
        {
            using var doc = JsonDocument.Parse(args,new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (digest is { Length: not 64 }) return false;

            // Decode every string, including escapes, before the proposal can
            // reach the planner. Keep the actual tool argument string intact.
            var bytes = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(bytes,new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                WriteSorted(writer,doc.RootElement);
            if (digest == null) return true;
            // Accept exact UTF-8 or compact JSON sorted by ordinal property name.
            bool Matches(ReadOnlySpan<byte> input) =>
                Convert.ToHexString(SHA256.HashData(input)).Equals(digest,StringComparison.OrdinalIgnoreCase);
            return Matches(Encoding.UTF8.GetBytes(args)) || Matches(bytes.WrittenSpan);
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; } // malformed Unicode escape
    }

    static void WriteSorted(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var p in value.EnumerateObject().OrderBy(p => p.Name,StringComparer.Ordinal))
                {
                    writer.WritePropertyName(p.Name);
                    WriteSorted(writer,p.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteSorted(writer,item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String: writer.WriteStringValue(value.GetString()); break;
            default: value.WriteTo(writer); break;
        }
    }
}
