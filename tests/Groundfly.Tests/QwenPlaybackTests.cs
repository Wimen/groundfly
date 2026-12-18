using Groundfly.Core;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

static partial class ConversationTests
{
    static async Task TrackPlayback(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var peer = new TrackPeer(holdFrame:2, playback:true);
        var events = peer.Events;
        var messages = new ConcurrentQueue<string>();
        var phases = new ConcurrentQueue<VoicePhase>();
        var replies = new ConcurrentQueue<QwenReply>();
        var skip = Channel.CreateUnbounded<bool>();
        int executions = 0;
        var input = Source(events,messages.Enqueue) with
        {
            Phase = phases.Enqueue,
            ReplyCompleted = replies.Enqueue,
            CompleteEditsLocally = true,
            NextSkip = token => skip.Reader.ReadAsync(token).AsTask()
        };
        var run = new QwenTurn(peer).ConverseDesktopAsync(input,(_,_) =>
            Task.FromResult(++executions == 1 ? Outcome.Rejected : Outcome.Pointed),stop.Token);

        void FinalAudio(string id,string transcript)
        {
            var part = new { type = "audio", transcript };
            var item = new { type = "message", status = "completed", role = "assistant", content = new[] { part } };
            events.Reply(JsonSerializer.Serialize(new { type = "response.done", response =
                new { id, status = "completed", output = new[] { item } } }));
        }
        try
        {
            events.Open();
            events.Pcm.Writer.TryWrite(Quiet);
            await peer.Held.Task.WaitAsync(ct);
            check(peer.RequestsPlayback && !events.AskedForCaptions && events.Instructions!.Contains("先调用工具"),
                "explicit RTC playback enables text and audio without enabling input transcription or changing voice");

            events.Begin("guide");
            events.End("guide");
            events.Created("explain");
            events.Reply("""{"type":"response.audio_transcript.delta","response_id":"explain","delta":"旁白片段"}""");
            events.Reply(JsonSerializer.Serialize(new { type = "response.audio_transcript.done",
                response_id = "explain", transcript = BothFields }));
            FinalAudio("unrelated","过期提示");
            FinalAudio("explain","\n下一步在这里。\t");
            await events.WaitUntil(() => replies.Contains(QwenReply.Explanation),ct);
            check(messages.SequenceEqual(["仅回答，未操作 · Qwen · 下一步在这里。"]) &&
                executions == 0 && events.Receipts.IsEmpty,
                "only a matching final audio message becomes a caption, even when a transcript resembles a tool");

            // Audio can still be playing after response.done. No new server
            // VAD event is sent until the local cut has been acknowledged.
            events.Pcm.Writer.TryWrite(Sound);
            events.Pcm.Writer.TryWrite(Sound);
            await events.WaitUntil(() => peer.Silences == 1 && peer.Audio.Count == 3,ct);
            check(peer.Aborted == 0 && !events.MicClosed && events.Sent.SequenceEqual(["session.update"]),
                "a local onset cuts buffered playback with video stalled, leaving media and VAD configuration intact");
            events.Begin("edit");
            events.End("edit");
            Proposal(events,"failed");
            await events.WaitUntil(() => replies.Contains(QwenReply.LocalReceipt),ct);
            check(executions == 1 && events.Receipts.SequenceEqual(["Rejected"]) && !events.Sent.Contains("response.create"),
                "an unverified desktop outcome cannot request a spoken success summary");

            events.Begin("point");
            events.End("point");
            Proposal(events,"mark",args:"""{"steps":[{"action":"point","value":"保存","x":350,"y":200}]}""");
            await events.WaitFor("response.create",1,ct);
            events.Created("summary");
            FinalAudio("summary","已标出位置。");
            await events.WaitUntil(() => replies.Contains(QwenReply.Summary),ct);
            check(messages.Last() == "Qwen · 已标出位置。" && executions == 2 && peer.Silences == 1,
                "a confirmed guide still gets one short spoken explanation after its tool receipt");

            events.Begin("skip");
            await events.WaitUntil(() => phases.Count(p=>p == VoicePhase.Hearing) == 4,ct);
            skip.Writer.TryWrite(true);
            await events.WaitUntil(() => peer.Silences == 2,ct);
            events.End("skip");
            events.Created("obsolete");
            FinalAudio("obsolete","不应播出");
            events.Begin("fresh");
            events.End("fresh");
            events.Text("fresh","收到新请求");
            await events.WaitUntil(() => messages.Any(s => s.Contains("收到新请求")),ct);
            check(peer.Silences == 3 && executions == 2 && !messages.Any(s=>s.Contains("不应播出")) &&
                events.Receipts.SequenceEqual(["Rejected","Pointed"]),
                "F8 cuts output and retires late audio captions without suppressing the next text reply");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        check(peer.Silences == 4 && peer.Detaches == 1 && events.MicClosed,
            "session shutdown silences the downlink and detaches once");
    }
}
