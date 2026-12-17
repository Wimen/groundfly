using System.Text.Json;
using Groundfly.Core;

sealed class MossTestWire : IMossWire
{
    readonly Queue<string> packets = new();
    internal readonly List<string> Events = [];
    internal readonly List<byte[]> Binary = [];
    internal void Emit(string action,object data) => packets.Enqueue(JsonSerializer.Serialize(new {action,data}));
    internal void End() => Emit("session.closed",new { });
    internal void Setup()
    {
        Emit("session_attached",new { memory_scope="session",delegation="none" });
        Emit("session.updated",new { error="",tools=new[]{"propose_steps"} });
        Emit("media.configured",new {error="",video=new {stream=new{codec="vp8",fps=5,bitrate_kbps=1200,max_long_side=960}}});
    }
    internal string? ToolSetup;
    internal Action<JsonElement>? Observe { get; init; }
    public Task SendAsync(string json, CancellationToken token)
    {
        using var d = JsonDocument.Parse(json);
        Observe?.Invoke(d.RootElement);
        var action = d.RootElement.GetProperty("action").GetString()!;
        if (action == "session.update") ToolSetup = json;
        Events.Add(action);
        return Task.CompletedTask;
    }
    public Task SendBinaryAsync(byte[] data,CancellationToken token)
    {
        Binary.Add(data);
        return Task.CompletedTask;
    }
    public Task<string> ReceiveAsync(CancellationToken token) => Task.FromResult(packets.Dequeue());
}

static class MossTests
{
    internal static async Task Run(Action<bool,string> check)
    {
        check(MossWire.Endpoint.AbsoluteUri == "wss://api.mosi.cn/v1/realtime?model=moss-live-1.1",
            "MOSS endpoint is fixed and independent of a DashScope workspace");
        var events = new MossTestWire();
        events.Setup();
        events.Emit("conversation.item.created",new { });
        const string args = """{"steps":[{"action":"point","value":"Preview"}]}""";
        var call = new { response_id="r",call_id="c",name="propose_steps",arguments=args };
        var end = new { response=new {id="r",status="completed",output=new[]{new {type="function_call",
            status="completed",name="propose_steps",call_id="c",arguments=args}}} };
        events.Emit("response.function_call_arguments.done",call);
        events.Emit("response.done",end);
        events.End();
        var plan = await new MossTurn(events).PlanTextAsync("Guide me",[255,216,255,217],CancellationToken.None,true);
        check(plan?.IsGuide == true && events.Events.SequenceEqual(["attach_session","session.update","media.configure",
            "conversation.item.create","response.create","session.close"]) && events.Binary.Count == 0,
            "MOSS text guidance transmits no microphone samples and explicitly closes");
        var spoken = new MossTestWire();
        spoken.Setup();
        spoken.Emit("conversation.item.created",new { });
        spoken.Emit("output.transcript.done",new {text=args});
        spoken.Emit("response.ended",new {status="completed"});
        spoken.End();
        var explained = await new MossTurn(spoken).PlanTextAsync("Guide me",[255,216,255,217],CancellationToken.None,true);
        check(explained?.Steps is [{ Action: DesktopAction.Explain }] && spoken.Events.Last() == "session.close",
            "MOSS spoken replies end the wait and never become actions even with embedded JSON");
        var ledger = new MossCalls("propose_steps");
        ledger.Announce(JsonSerializer.SerializeToElement(call));
        ledger.Retire("c");
        check(ledger.Finish(JsonSerializer.SerializeToElement(end)) == null, "late MOSS response after cancellation is inert");
        var duplicate = new MossCalls("propose_steps");
        duplicate.Announce(JsonSerializer.SerializeToElement(call));
        check(duplicate.Finish(JsonSerializer.SerializeToElement(end))?.Arguments == args, "MOSS agreement across both tool events");
        duplicate.Announce(JsonSerializer.SerializeToElement(call));
        check(duplicate.Finish(JsonSerializer.SerializeToElement(end)) == null, "MOSS repeated call id cannot run twice");
        var contract = JsonSerializer.Serialize(MossTurn.Setup(false,true,true));
        check(contract.Contains("async_query") && !contract.Contains("\"click\"") && !contract.Contains("async_effect"),
            "MOSS guidance tools are declared read-only");
        var desktop = JsonSerializer.SerializeToElement(MossTurn.Setup(false,false,true)).GetProperty("session");
        var form = desktop.GetProperty("tools")[0];
        check(desktop.GetProperty("scenario").GetProperty("preset").GetString() == "eager" &&
            form.GetProperty("execution_mode").GetString() == "async_effect" && !form.GetProperty("read_only").GetBoolean(),
            "MOSS desktop takes a completed request promptly without changing the effect contract");
        check(new[] { MossTurn.Setup(false,false,false), MossTurn.Setup(true,false,true) }.All(s =>
            JsonSerializer.SerializeToElement(s).GetProperty("session").GetProperty("scenario").ValueKind == JsonValueKind.Null),
            "MOSS desktop turn timing does not change chart or one-shot semantics");
        bool refused = false;
        try { MossEvent.Parse("""{"action":"error","data":{"error":{"code":"insufficient_balance","message":"private"}}}"""); }
        catch (Exception e)
        {
            refused = e.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit && !e.Message.Contains("private") &&
                ProviderErrors.Explain(e)?.Contains("MOSS") == true;
        }
        check(refused,"MOSS billing failure stops without echoing provider data");
        MossLedgerTests.Run(check);
    }
}
