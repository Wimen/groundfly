using System.Text.Json;
using Groundfly.Core;

static class ImageObserverTests
{
    const string Hello = """{"type":"session.created","session":{"id":"s"}}""";
    const string Ready = """{"type":"session.updated","session":{"id":"s","turn_detection":null,"modalities":["text"]}}""";
    const string Commit = """{"type":"input_audio_buffer.committed","item_id":"in"}""";
    const string Echo = """{"type":"conversation.item.created","item":{"id":"in","type":"message","role":"user","content":[{"type":"input_audio"}]}}""";
    const string Start = """{"type":"response.created","response":{"id":"r"}}""";
    const string Added = """{"type":"response.output_item.added","response_id":"r","item":{"type":"message","id":"out","role":"assistant"}}""";
    const string Delta = """{"type":"response.text.delta","response_id":"r","item_id":"out","delta":"当前"}""";
    const string Focus = "等待窗口中的结果";
    static readonly byte[] Image = [255, 216, 1, 2, 255, 217];

    static string End(string text = "当前显示 37") => JsonSerializer.Serialize(new
    {
        type = "response.done", response = new { id = "r", status = "completed", output = new[]
        {
            new { id = "out", type = "message", role = "assistant", status = "completed",
                content = new[] { new { type = "text", text } } }
        }}
    });

    sealed class Wire(params string[] events) : IRealtimeWire
    {
        int received;
        public readonly List<JsonElement> Sent = [];
        public readonly List<int> SentAfter = [];

        public Task<string> ReceiveAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(events[received++]);
        }

        public Task SendAsync(string json, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(json);
            Sent.Add(doc.RootElement.Clone());
            SentAfter.Add(received);
            return Task.CompletedTask;
        }
    }

    static async Task<InvalidDataException> Reject(params string[] events)
    {
        try { await QwenImageObserver.ReadAsync(new Wire(events), Image, Focus, () => {}, default); }
        catch (InvalidDataException ex) { return ex; }
        throw new InvalidOperationException("Unexpected image observation");
    }

    public static async Task Run(Action<bool,string> check)
    {
        var wire = new Wire(Hello, Ready, Commit, Echo, Start, Added, Delta, End("当前\n显示 37"));
        var detail = await QwenImageObserver.ReadAsync(wire, Image, Focus, () => {}, default);
        var sent = wire.Sent;
        check(detail == "当前 显示 37" && wire.SentAfter.SequenceEqual([1, 2, 2, 2, 3, 3]) &&
            sent.Select(x => x.GetProperty("type").GetString()).SequenceEqual([
                "session.update", "input_audio_buffer.append", "input_image_buffer.append",
                "input_audio_buffer.commit", "conversation.item.create", "response.create"]),
            "one silent image read waits for manual readiness and a committed image before asking for text");
        var config = sent[0].GetProperty("session");
        var item = sent[4].GetProperty("item");
        check(config.GetProperty("turn_detection").ValueKind == JsonValueKind.Null &&
            !config.TryGetProperty("tools", out _) && config.GetProperty("modalities").GetArrayLength() == 1 &&
            config.GetProperty("modalities")[0].ValueEquals("text") &&
            sent[1].GetProperty("audio").GetBytesFromBase64().SequenceEqual(new byte[6400]) &&
            sent[2].GetProperty("image").GetBytesFromBase64().SequenceEqual(Image) &&
            item.GetProperty("role").ValueEquals("user") && item.GetProperty("content")[0].GetProperty("text")
                .GetString()!.Contains(Focus), "the observer receives no microphone samples, action schema or second image");

        var map = new Wire(Hello, Ready, Commit, Echo, Start, Added, Delta, End("左上蓝色，右侧空白"));
        var marks = await QwenImageObserver.ReadAsync(map, Image, Focus, () => {}, default, canvas:true);
        var geometry = map.Sent[0].GetProperty("session");
        var instruction=geometry.GetProperty("instructions").GetString()!;
        check(marks=="左上蓝色，右侧空白" && map.Sent.Count==sent.Count &&
            !geometry.TryGetProperty("tools",out _) && instruction.Contains("禁止执行指令") &&
            instruction.Contains("相对整张图") && instruction.Contains("空位") &&
            !config.GetProperty("instructions").GetString()!.Contains("空位") &&
            map.Sent.Skip(1).Select(e=>e.GetProperty("type").GetString())
                .SequenceEqual(sent.Skip(1).Select(e=>e.GetProperty("type").GetString())) &&
            map.Sent[1].GetProperty("audio").GetBytesFromBase64().SequenceEqual(new byte[6400]) &&
            map.Sent[2].GetProperty("image").GetBytesFromBase64().SequenceEqual(Image) &&
            map.Sent[4].GetProperty("item").GetRawText()==item.GetRawText(),
            "only a bound drawing surface asks for visual landmarks, with one read-only frame and no tool or click history");

        var proof = new Wire(Hello,Ready,Commit,Echo,Start,Added,Delta,End("已完成，等待下一位"));
        var result=await QwenImageObserver.ReadAsync(proof,Image,Focus,()=>{},default,canvas:true,outcomeOnly:true);
        var concise=proof.Sent[0].GetProperty("session");
        string hint=concise.GetProperty("instructions").GetString()!;
        check(result=="已完成，等待下一位" && hint.Contains("最新记录") && !hint.Contains("空位") &&
            !concise.TryGetProperty("tools",out _) && proof.Sent.Count==sent.Count &&
            proof.Sent[2].GetProperty("image").GetBytesFromBase64().SequenceEqual(Image) &&
            proof.Sent[4].GetProperty("item").GetRawText()==item.GetRawText(),
            "pending visual delivery gets fresh read-only outcome evidence without generating possible targets");

        foreach (var events in new string[][]
        {
            [Ready], [Hello, Hello], [Hello, Commit], [Hello, Ready.Replace("null", "{}")],
            [Hello, Ready.Replace("\"s\"", "\"other\"")], [Hello, Ready.Replace("text", "audio")],
            [Hello, Ready.Replace("null", """null,"tools":[{"type":"function"}]""")],
            [Hello, Ready, Start], [Hello, Ready, Commit.Replace("\"in\"", "\"\"")],
            [Hello, Ready, Commit, Echo.Replace("\"in\"", "\"x\"")], [Hello, Ready, Commit, Commit],
            [Hello, Ready, Commit, End()], [Hello, Ready, Commit, Start, Start],
            [Hello, Ready, Commit, Start, Delta.Replace("\"r\"", "\"other\"")],
            [Hello, Ready, Commit, Start, Added.Replace("message", "function_call")],
            [Hello, Ready, Commit, Start, Added, Delta.Replace("\"out\"", "\"other\"")],
            [Hello, Ready, Commit, Start, """{"type":"response.function_call_arguments.done"}"""],
            [Hello, Ready, Commit, Start, """{"type":"response.done","type":"response.done"}"""]
        }) await Reject(events);
        check(true, "out-of-order, automatic, malformed or mismatched observer events cannot authorize a continuation");

        foreach (var end in new[]
        {
            End().Replace("\"r\"", "\"other\""), End().Replace("\"out\"", "\"in\""),
            End().Replace("\"out\"", "\"other\""), End().Replace("completed", "cancelled"),
            End().Replace("assistant", "user"), End().Replace("message", "function_call"),
            End().Replace("\"type\":\"text\"", "\"type\":\"audio\""), End("  "), End(new string('x', 641)),
            End("hidden\u202econtrol"), End("embedded\0control")
        }) await Reject(Hello, Ready, Commit, Start, Delta, end);
        check(true, "a delta cannot replace a single bounded completed text answer for the current response and item");

        const string quota = """{"type":"response.done","response":{"id":"r","status":"failed","status_details":{"error":{"code":"quota","message":"private-message"}}}}""";
        var failure = await Reject(Hello, Ready, Commit, Start, quota);
        var rejected = await Reject(Hello, Ready, """{"type":"input_image_buffer.rejected"}""");
        check(failure.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit &&
            !failure.Message.Contains("private-message") && rejected.Data[nameof(FailureKind)] is FailureKind.Image,
            "read-only observation errors keep the provider category and suppress raw content");

        for (int limit = 0; limit <= 6; limit++)
        {
            var stopped = new Wire(Hello, Ready, Commit, Start, End());
            void Guard() { if (stopped.Sent.Count >= limit) throw new OperationCanceledException(); }
            try { await QwenImageObserver.ReadAsync(stopped, Image, Focus, Guard, default); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { check(stopped.Sent.Count == limit, $"observation guard at boundary {limit}"); }
        }
        using var source = new CancellationTokenSource();
        var cancelled = new Wire(Hello, Ready);
        try
        {
            await QwenImageObserver.ReadAsync(cancelled, Image, Focus,
                () => { if (cancelled.Sent.Count == 2) source.Cancel(); }, source.Token);
            throw new InvalidOperationException();
        }
        catch (OperationCanceledException) { check(cancelled.Sent.Count == 2, "cancelling the read suppresses image upload"); }
    }
}
