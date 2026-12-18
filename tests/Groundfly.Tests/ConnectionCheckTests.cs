using System.Security.Cryptography;
using System.Text.Json;
using Groundfly.Core;

static class ConnectionCheckTests
{
    const string Start = """{"type":"input_audio_buffer.speech_started","item_id":"a"}""";
    const string Commit = """{"type":"input_audio_buffer.committed","item_id":"a"}""";
    const string Created = """{"type":"response.created","response":{"id":"b"}}""";
    const string Partial = """{"type":"response.text.done","response_id":"b","text":"12345"}""";

    static string End(string text = "12345", string id = "b", string status = "completed") =>
        JsonSerializer.Serialize(new { type="response.done", response = new { id, status, output = new[]
        {
            new { type="message", role="assistant", status="completed", content=new[] {new {type="text",text}} }
        }}});

    sealed class TestPeer(params string[] queue) : IQwenLiveConnection
    {
        readonly Queue<string> events = new(queue);
        public string? Code;
        public int Blocks;
        public MemoryStream Audio = new();

        public Task<string> ReceiveAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!events.TryDequeue(out var packet)) throw new InvalidDataException();
            return Task.FromResult(packet=="answer" ? End(Code!) : packet);
        }

        public Task SendAsync(string json, CancellationToken token)
        {
            using var doc=JsonDocument.Parse(json);
            var root=doc.RootElement;
            var config=root.GetProperty("session");
            if (Code!=null || root.GetProperty("type").GetString()!="session.update" ||
                config.TryGetProperty("tools",out _) || config.GetProperty("modalities").GetArrayLength()!=1 ||
                config.GetProperty("modalities")[0].GetString()!="text" ||
                config.GetProperty("turn_detection").GetProperty("type").GetString()!="server_vad")
                throw new InvalidOperationException("Unexpected model test control");
            Code=new string(config.GetProperty("instructions").GetString()!.Where(char.IsAsciiDigit).ToArray());
            return Task.CompletedTask;
        }

        public Task SendAudioAsync(QwenAudioBlock block,CancellationToken ct)
        {
            if (Code==null || block.FirstSample!=Blocks*640 || block.Pcm16.Length!=1280)
                throw new InvalidOperationException("Unexpected model test audio");
            Audio.Write(block.Pcm16.Span);
            Blocks++;
            return Task.CompletedTask;
        }
        public Task SendVideoAsync(QwenVideoFrame frame,CancellationToken ct) => throw new InvalidOperationException();
        public Task SuspendVideoAsync(CancellationToken ct) => throw new InvalidOperationException();
    }

    public static async Task Run(Action<bool,string> check)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var peer=new TestPeer("""{"type":"session.created"}""","""{"type":"session.updated"}""",
            Start,Commit,Created,"answer");
        await QwenConnectionCheck.RunAsync(peer,timeout.Token);
        var audio=peer.Audio.ToArray().AsSpan();
        check(peer.Code is { Length:5 } && peer.Blocks==122 && !audio[..(22*1280)].ContainsAnyExcept((byte)0) &&
            !audio[(22*1280+57214)..].ContainsAnyExcept((byte)0) &&
            Convert.ToHexString(SHA256.HashData(audio.Slice(22*1280,57214)))==
                "5D328F78BABD10E21CC0FF57F7906C928275CDD1438BD55929BB815E65FD5753",
            "test connection sends just the fixed voice sample and silence, no screen, playback or tools");

        static async Task<bool> Reject(params string[] events)
        {
            try { await QwenConnectionCheck.VerifyAsync(new TestPeer(events),"12345",default); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        check(await Reject(Start,Commit,Created,Partial), "an intermediate result cannot verify connectivity");
        check(await Reject(Created,End()) && await Reject(Start,Created,End()), "unsolicited or uncommitted replies fail");
        check(await Reject(Start,Commit.Replace("\"a\"","\"x\""),Created,End()), "wrong audio item rejected");
        check(await Reject(Start,Commit,Created,Created,End()) && await Reject(Start,Commit,Created,End(id:"x")),
            "overlapping and mismatched replies fail");
        check(await Reject(Start,Commit,Created,End(status:"cancelled")) && await Reject(Start,Commit,Created,End("88888")),
            "cancelled and stale challenges cannot pass");
        check(await Reject(Start,Commit,Created,End().Replace("assistant","user")) &&
            await Reject(Start,Commit,Created,End().Replace("message","function_call")), "only assistant text can pass");
        var denied=new TestPeer("""{"type":"error","error":{"code":"invalid_api_key","message":"secret-marker"}}""");
        try { await QwenConnectionCheck.RunAsync(denied,default); throw new InvalidOperationException(); }
        catch (InvalidDataException error)
        {
            check(denied.Blocks==0 && error.Data[nameof(FailureKind)] is FailureKind.Permission &&
                !error.Message.Contains("secret-marker"), "permission failures are sanitized before sending audio");
        }
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        try { await QwenConnectionCheck.RunAsync(peer,stop.Token); throw new InvalidOperationException(); }
        catch (OperationCanceledException) { check(peer.Blocks==122, "cancellation prevents a second model test"); }
    }
}
