using System.Text.Json;
using Groundfly.Core;

static class MossUsageTests
{
    internal static async Task Run(Action<bool,string> check)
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

        static MossTestWire Wire(bool ended = true)
        {
            var wire = new MossTestWire();
            wire.Setup();
            wire.Emit("conversation.item.created", new { });
            if (ended) wire.Emit("response.ended", new { status = "completed" });
            return wire;
        }
        static Task<DesktopPlan?> Ask(MossTurn t) =>
            t.PlanTextAsync("Guide me", [255,216,255,217], CancellationToken.None, true);

        var client = Wire();
        client.Emit("session.closing", new { reason = "normal" });
        client.Emit("session.closed", receipt.Data);
        var closing = new MossTurn(client);
        await Ask(closing);
        check(closing.Usage == turn.Usage && client.Events.Count(e => e == "session.close") == 1,
            "MOSS reads the final receipt after an optional shutdown notice");

        var server = Wire(ended:false);
        server.Emit("session.closing", new { reason = "disconnect" });
        server.Emit("response.ended", new { status = "completed" });
        server.Emit("session.closed", receipt.Data);
        var interrupted = new MossTurn(server);
        bool stopped = false;
        try { await Ask(interrupted); }
        catch (InvalidDataException ex) { stopped = ex.Data["Provider"] is "MOSS"; }
        check(stopped && interrupted.Usage == turn.Usage && !server.Events.Contains("session.close"),
            "MOSS server shutdown stops work and drains the receipt without a redundant close");

        var dropped = new MossTurn(Wire());
        await Ask(dropped);
        check(dropped.Usage == null, "MOSS connection lost before receipt leaves the totals unknown");
        foreach (var notice in new object[] { new { code = 429 }, new { reason = "insufficient_balance private" } })
        {
            var limited = Wire();
            limited.Emit("session.closing", notice);
            bool refused = false;
            try { await Ask(new MossTurn(limited)); }
            catch (InvalidDataException ex)
            {
                refused = ex.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit && !ex.Message.Contains("private");
            }
            check(refused, "MOSS billing errors still surface during receipt collection");
        }
    }
}
