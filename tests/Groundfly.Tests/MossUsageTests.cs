using System.Text.Json;
using Groundfly.Core;

static class MossUsageTests
{
    internal static void Run(Action<bool,string> check)
    {
        var reports = new List<string>();
        MossTurn Turn() => new(new MossTestWire(), reports.Add);
        static MossEvent Closed(object usage) => new("session.closed",
            JsonSerializer.SerializeToElement(new { session_id = "private", usage }));

        var turn = Turn();
        var receipt = Closed(new { audio_duration_ms = 378, video_duration_ms = 11742, web_search_count = 2 });
        turn.RecordUsage(receipt with { Name = "session.closing" });
        check(turn.Usage == null && reports.Count == 0, "MOSS usage unknown until the closing receipt");
        turn.RecordUsage(receipt);
        turn.RecordUsage(receipt);
        check(turn.Usage == new MossUsage(378,11742,2) &&
            reports.SequenceEqual(["MOSS usage audio_ms=378 video_ms=11742 searches=2"]),
            "MOSS counts the final provider receipt once without session identifiers");

        var empty = Turn();
        empty.RecordUsage(Closed(new { audio_duration_ms = 0, video_duration_ms = 0, web_search_count = 0 }));
        check(empty.Usage == new MossUsage(0,0,0), "MOSS reported zero is distinct from a missing receipt");
        foreach (var malformed in new[] {
            new MossEvent("session.closed",default),
            Closed("no receipt"),
            Closed(new { audio_duration_ms = 99, video_duration_ms = 50 }),
            Closed(new { audio_duration_ms = "99", video_duration_ms = 50, web_search_count = 0 }),
            Closed(new { audio_duration_ms = 99, video_duration_ms = 0.5, web_search_count = 0 }),
            Closed(new { audio_duration_ms = 0, video_duration_ms = 0, web_search_count = -1 }),
            Closed(new { audio_duration_ms = 3_600_001, video_duration_ms = 0, web_search_count = 0 })
        })
        {
            var invalid = Turn();
            invalid.RecordUsage(malformed);
            check(invalid.Usage == null && reports[^1] == "MOSS usage unavailable",
                "MOSS malformed or partial usage stays unknown");
        }
    }
}
