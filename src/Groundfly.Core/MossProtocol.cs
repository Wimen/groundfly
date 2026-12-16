using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

internal readonly record struct MossEvent(string Name, JsonElement Data)
{
    internal static MossEvent Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        var name = Str(root,"action") ?? throw new InvalidDataException("MOSS event name");
        var data = root.TryGetProperty("data",out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        if (name == "error" || data.ValueKind == JsonValueKind.Object && data.TryGetProperty("error",out var error) &&
            error.ValueKind is not (JsonValueKind.Null or JsonValueKind.False) && !string.IsNullOrWhiteSpace(error.ToString()))
            throw MossWire.Failure(ProviderErrors.Classify(data));
        if (name == "session.closing")
        {
            var details = JsonSerializer.SerializeToElement(new { error = Str(data,"reason") ?? "closed" });
            throw MossWire.Failure(ProviderErrors.Classify(details));
        }
        return new(name,data.ValueKind == JsonValueKind.Undefined ? default : data.Clone());
    }

    public string? Field(string key) => Str(Data,key);
}

internal sealed record MossCall(string Id, string ResponseId, string Arguments, string? TaskId, int Revision);

// A function announcement and its completed response must agree exactly.
// Task revisions and call IDs are scoped to a single socket. They never
// authorize actions by themselves, and are invalidated on local takeover.
internal sealed class MossCalls(string name)
{
    readonly HashSet<string> calls = [];
    readonly HashSet<string> responses = [];
    readonly Dictionary<string,int> revisions = [];
    readonly HashSet<string> cancelled = [];
    MossCall? proposed;
    RealtimeResponse? response;

    internal static bool Identifier(string? value) => value is { Length: > 0 and <= 256 } &&
        value.All(c => c is >= '!' and <= '~');

    internal void Clear() { proposed = null; response = null; }
    internal void Retire(string? call)
    {
        if (!Identifier(call)) return;
        cancelled.Add(call!);
        if (proposed?.Id == call) Clear();
    }

    internal void Announce(JsonElement data)
    {
        var id = Str(data,"call_id");
        var rid = Str(data,"response_id");
        var args = Str(data,"arguments");
        var task = Str(data,"task_id");
        int rev = 0;
        if (!Identifier(id) || !Identifier(rid) || cancelled.Contains(id!) ||
            calls.Contains(id!) || responses.Contains(rid!)) return;
        if (proposed != null)
        {
            if (proposed.Id != id || proposed.ResponseId != rid || proposed.Arguments != args || Str(data,"name") != name)
                Clear();
            return;
        }
        if (task != null || Str(data,"execution_mode") is "async_effect" or "async_query")
        {
            if (!Identifier(task) || !data.TryGetProperty("revision",out var field) ||
                field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out rev) || rev < 1 ||
                revisions.GetValueOrDefault(task!) >= rev) return;
        }
        RealtimeResponse waiting = new(rid!,name);
        if (!waiting.Record(data)) return;
        response = waiting;
        proposed = new(id!,rid!,args!,task,rev);
        if (task != null) revisions[task] = rev;
    }

    internal MossCall? Finish(JsonElement data)
    {
        if (proposed == null || response == null || !data.TryGetProperty("response",out var end) ||
            Str(end,"id") != proposed.ResponseId) return null;
        var call = proposed;
        var args = response.Finish(end);
        Clear();
        if (!responses.Add(call.ResponseId) || !calls.Add(call.Id) || cancelled.Contains(call.Id) ||
            args == null || args != call.Arguments) return null;
        return call;
    }
}

public sealed partial class MossTurn(IMossWire wire, Action<string>? trace = null)
{
    readonly SemaphoreSlim gate = new(1,1);
    Task<string>? incoming;
    bool attached, closed;
    int started;
    Func<bool>? allowed;

    internal static object Setup(bool chart, bool guidance, bool realtime)
    {
        // The provider envelopes differ. Share the command vocabulary and
        // validation rules so both models face exactly the same constraints.
        var spec = JsonSerializer.SerializeToElement(chart ? QwenTurn.Config : QwenTurn.PlanConfig(realtime,false,guidance));
        var tool = spec.GetProperty("tools")[0].GetProperty("function");
        var instructions = Str(spec,"instructions") +
            " 请直接调用唯一提供的工具，不要把工具的参数或代码说给用户。不要主动发起操作。";
        return new
        {
            action = "session.update",
            session = new
            {
                instructions, reply_language = "zh", idle_timeout_s = 0,
                tools = new[] { new {
                    type="function", name=Str(tool,"name"), description=Str(tool,"description"),
                    parameters=tool.GetProperty("parameters"),
                    execution_mode=realtime ? (guidance ? "async_query" : "async_effect") : "sync",
                    read_only=guidance
                } }
            }
        };
    }

    async Task Send(object value,CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(value);
        await gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (allowed?.Invoke() == false) throw new OperationCanceledException("Target changed");
            await wire.SendAsync(json,ct);
        }
        finally { gate.Release(); }
    }

    async Task<MossEvent> Read(CancellationToken ct)
    {
        // Keep a single reader through normal session.close even when the
        // owner cancels its wait. The caller disposes the socket on failure.
        incoming ??= wire.ReceiveAsync(CancellationToken.None);
        string raw;
        try { raw = await incoming.WaitAsync(ct); }
        finally { if (incoming.IsCompleted) incoming = null; }
        var packet = MossEvent.Parse(raw);
        if (packet.Name == "session.closed") closed = true;
        return packet;
    }

    async Task<MossEvent> WaitFor(string name, CancellationToken ct)
    {
        for (var i=0;i<64;i++)
        {
            var next = await Read(ct);
            if (next.Name == name) return next;
            if (closed) break;
        }
        throw MossWire.Failure(FailureKind.Service);
    }

    async Task Start(bool chart,bool guidance,bool realtime,CancellationToken ct)
    {
        if (Interlocked.Exchange(ref started,1) != 0) throw new InvalidOperationException("One request per connection");
        await Send(new { action="attach_session", memory_scope="session", delegation=new { type="none" } },ct);
        var hello = await WaitFor("session_attached",ct);
        attached = true;
        if (hello.Field("memory_scope") is not (null or "session") || hello.Field("delegation") is not (null or "none"))
            throw MossWire.Failure(FailureKind.Parameters);
        trace?.Invoke("session attached");
        await Send(Setup(chart,guidance,realtime),ct);
        var ready = await WaitFor("session.updated",ct);
        var expected = chart ? "chart_goal" : "propose_steps";
        if (!ready.Data.TryGetProperty("tools",out var tools) || tools.ValueKind != JsonValueKind.Array ||
            tools.GetArrayLength() != 1 || tools[0].GetString() != expected)
            throw MossWire.Failure(FailureKind.Tool);
        trace?.Invoke("session ready");
    }

    async Task Finish()
    {
        if (!attached || closed) return;
        allowed = null;
        using var timeout = new CancellationTokenSource(900);
        try
        {
            await Send(new { action="session.close" },timeout.Token);
            await WaitFor("session.closed",timeout.Token);
            trace?.Invoke("session closed");
        }
        catch (Exception ex) when (ex.Data[nameof(FailureKind)] is not FailureKind.BillingOrLimit)
        {
            // Disposing the WebSocket is the final fallback on a lost network.
            trace?.Invoke("closing socket without final usage");
        }
    }

    static string EndStatus(MossEvent next) => next.Field("status") switch
    {
        "completed" => "reply completed", "aborted" => "reply aborted",
        "failed" => "reply failed", _ => "unknown reply status"
    };

    public async Task<DesktopPlan?> PlanTextAsync(string text, byte[] jpeg, CancellationToken ct, bool guidance = false)
    {
        if (!DesktopCommand.Literal(text,800)) throw new ArgumentException("Invalid request");
        QwenTurn.CheckImage(jpeg);
        try
        {
            await Start(false,guidance,false,ct);
            await Send(new {action="media.configure",playback="server"},ct);
            await WaitFor("media.configured",ct);
            var content = new object[] { new {type="input_image",image_url="data:image/jpeg;base64,"+Convert.ToBase64String(jpeg)},
                new {type="input_text",text} };
            await Send(new {action="conversation.item.create",item=new {type="message",role="user",content}},ct);
            trace?.Invoke("frame 1");
            await WaitFor("conversation.item.created",ct);
            await Send(new {action="response.create",response=new {
                instructions="请立即针对刚刚用户提供的图片调用 propose_steps 工具，严格按参数定义传入 steps 数组。用户的请求是：" + text
            }},ct);
            var calls = new MossCalls("propose_steps");
            string? reply = null;
            while (!closed)
            {
                var next = await Read(ct);
                switch (next.Name)
                {
                    case "response.created": trace?.Invoke("response started"); break;
                    case "response.function_call_arguments.done":
                        trace?.Invoke("tool proposal received");
                        calls.Announce(next.Data);
                        break;
                    case "response.function_call.cancel_requested":
                    case "response.interrupted": return null;
                    case "response.done":
                        var call = calls.Finish(next.Data);
                        trace?.Invoke(call == null ? "tool pair rejected" : "tool pair verified");
                        ct.ThrowIfCancellationRequested();
                        return call == null ? null : DesktopPlan.DecodeForSession(call.Arguments,guidance);
                    case "output.transcript.done":
                        reply = next.Field("text");
                        trace?.Invoke($"text reply received ({reply?.Length ?? 0} characters)");
                        break;
                    case "response.ended":
                        // A spoken answer without a tool has no response.done.
                        // Never interpret generated prose as a proposed write.
                        trace?.Invoke(EndStatus(next));
                        ct.ThrowIfCancellationRequested();
                        return next.Field("status") == "completed" && DesktopCommand.Literal(reply,256)
                            ? new DesktopPlan([new(DesktopAction.Explain, reply!)]) : null;
                }
            }
            return null;
        }
        finally { await Finish(); }
    }
}
