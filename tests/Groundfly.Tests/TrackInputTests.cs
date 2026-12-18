using Groundfly.Core;
using System.Collections.Concurrent;
using System.Text.Json;

static partial class ConversationTests
{
    // A response carries no input item ID. Only a matching user audio item
    // within the stopped utterance can stand in for the normal commit.
    static async Task TrackInputChecks(Action<bool,string> check)
    {
        foreach (var scenario in new[] { "audio", "no-status", "duplicate-item", "item-commit",
            "commit-item", "item-late-commit", "usual-commit" })
            await TrackInput(scenario,true,check);
        foreach (var scenario in new[] { "orphan", "other-id", "missing-id", "other-role", "other-type",
            "text", "mixed", "empty", "pending", "failed", "null-status", "before-start", "before-stop",
            "wrong-stop", "missing-stop", "after-response", "commit-after-response" })
            await TrackInput(scenario,false,check);
    }

    static async Task TrackInput(string scenario, bool accepted, Action<bool,string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer = new TrackPeer();
        var wire = peer.Events;
        var actions = new ConcurrentQueue<string>();
        var messages = new ConcurrentQueue<string>();
        var hints = new ConcurrentQueue<string>();
        var replies = new ConcurrentQueue<QwenReply>();
        int starts = 0, seals = 0;
        var capture = Source(wire,messages.Enqueue) with
        {
            TaskOnTracks = true,
            CompleteEditsLocally = true,
            UtteranceStarted = () => Interlocked.Increment(ref starts),
            InputCommitted = () => Interlocked.Increment(ref seals),
            ToolHint = hint => { if (hint != null) hints.Enqueue(hint.Label); },
            ReplyCompleted = replies.Enqueue
        };
        var run = new QwenTurn(peer).ConverseDesktopAsync(capture,(plan,token) =>
        {
            token.ThrowIfCancellationRequested();
            actions.Enqueue(plan.Steps.Single().Value);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        var audio = new { type = "input_audio", transcript = (string?)null };
        var text = new { type = "input_text", text = "First" };
        void UserItem()
        {
            var item = new Dictionary<string,object?>
            {
                ["id"] = scenario == "other-id" ? "elsewhere" : "a",
                ["role"] = scenario == "other-role" ? "assistant" : "user",
                ["type"] = scenario == "other-type" ? "function_call_output" : "message",
                ["status"] = scenario switch
                {
                    "pending" => "in_progress", "failed" => "failed", "null-status" => null, _ => "completed"
                },
                ["content"] = scenario switch
                {
                    "text" => new object[] { text }, "mixed" => new object[] { audio,text },
                    "empty" => Array.Empty<object>(), _ => new object[] { audio }
                }
            };
            if (scenario == "no-status") item.Remove("status");
            if (scenario == "missing-id") item.Remove("id");
            wire.Reply(JsonSerializer.Serialize(new { type="conversation.item.created", item }));
        }
        const string commit = """{"type":"input_audio_buffer.committed","item_id":"a"}""";
        const string first = """{"steps":[{"action":"type","target":"Old","value":"First"}]}""";
        const string fresh = """{"steps":[{"action":"type","target":"Current","value":"Second"}]}""";
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitUntil(()=>!peer.Video.IsEmpty,ct);
            if (scenario == "before-start") UserItem();
            wire.Begin("a");
            if (scenario == "before-stop") UserItem();
            if (scenario == "wrong-stop") wire.Reply("""{"type":"input_audio_buffer.speech_stopped","item_id":"other"}""");
            else if (scenario != "missing-stop") wire.Reply("""{"type":"input_audio_buffer.speech_stopped","item_id":"a"}""");
            if (scenario is "commit-item" or "usual-commit") wire.Reply(commit);
            if (scenario is not ("orphan" or "usual-commit" or "before-start" or "before-stop" or
                "after-response" or "commit-after-response")) UserItem();
            if (scenario == "duplicate-item") UserItem();
            if (scenario == "item-commit") wire.Reply(commit);
            wire.Created("old");
            if (scenario == "after-response") UserItem();
            if (scenario is "item-late-commit" or "commit-after-response") wire.Reply(commit);
            Proposal(wire,"old",created:true,args:first);
            await wire.WaitUntil(()=>run.IsCompleted || !wire.Receipts.IsEmpty || messages.Any(m=>m.Contains("再说")),ct);
            if (run.IsCompleted) await run;
            bool initial = accepted
                ? actions.SequenceEqual(["First"]) && wire.Receipts.SequenceEqual(["Done"])
                : actions.IsEmpty && hints.IsEmpty && wire.Receipts.IsEmpty && messages.Any(m=>m.Contains("再说"));
            check(initial && !run.IsCompleted && !wire.MicClosed,
                $"RTC {(accepted ? "accepts one bound user turn" : "discards the unbound tool and asks again")}: {scenario}");

            // A delayed commit while the next speaker owns the microphone,
            // and a replay of the retired response after that speaker stops.
            wire.Pcm.Writer.TryWrite(Quiet);
            wire.Begin("b");
            wire.Reply(commit);
            wire.End("b");
            Proposal(wire,"old",args:first);
            Proposal(wire,"new",args:fresh);
            int expected = accepted ? 2 : 1;
            await wire.WaitUntil(()=>run.IsCompleted || replies.Count(r=>r==QwenReply.LocalReceipt)>=expected,ct);
            await wire.WaitUntil(()=>peer.Audio.Count>=2 || run.IsCompleted,ct);
            check(!run.IsCompleted && !wire.MicClosed && peer.Detaches==0 && starts==2 &&
                seals==(scenario is "wrong-stop" or "missing-stop" ? 1 : 2) &&
                actions.SequenceEqual(accepted ? ["First","Second"] : ["Second"]) &&
                (!hints.Contains("Old") || accepted) &&
                replies.Count(r=>r==QwenReply.Proposal)==expected &&
                wire.Receipts.Count==expected && wire.Receipts.All(r=>r=="Done") &&
                wire.Sent.SequenceEqual(new[] { "session.update" }.Concat(Enumerable.Repeat("conversation.item.create",expected))),
                $"RTC accepts fresh speech on the same peer without replay or double dispatch: {scenario}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new TimeoutException($"RTC input did not settle: {scenario}");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
