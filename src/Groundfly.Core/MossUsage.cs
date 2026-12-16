using System.Text.Json;

namespace Groundfly.Core;

// MOSS accounts for time in each media mode, not for bytes on the wire.
public readonly record struct MossUsage(int AudioDurationMs, int VideoDurationMs, int WebSearchCount)
{
    internal static MossUsage? Read(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("usage", out var usage) ||
            usage.ValueKind != JsonValueKind.Object) return null;

        int Count(string key) =>
            usage.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number &&
            item.TryGetInt32(out int n) ? n : -1;

        var audio = Count("audio_duration_ms");
        var video = Count("video_duration_ms");
        var searches = Count("web_search_count");
        if (audio is < 0 or > 3_600_000 || video is < 0 or > 3_600_000 || searches < 0) return null;
        return new(audio, video, searches);
    }
}

public sealed partial class MossTurn
{
    // A dropped connection or incomplete receipt must never look like zero usage.
    public MossUsage? Usage { get; private set; }
    bool usageSeen;

    internal void RecordUsage(MossEvent packet)
    {
        if (usageSeen || packet.Name != "session.closed") return;
        usageSeen = true;
        Usage = MossUsage.Read(packet.Data);
        Report(Usage is { } u
            ? $"MOSS usage audio_ms={u.AudioDurationMs} video_ms={u.VideoDurationMs} searches={u.WebSearchCount}"
            : "MOSS usage unavailable");
    }
}
