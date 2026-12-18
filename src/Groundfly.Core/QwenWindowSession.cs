using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

public sealed class QwenWindowSession(IRealtimeWire wire, Func<CancellationToken,Task> connect, CancellationToken token) : IAsyncDisposable
{
    readonly Session session=new(wire,connect,token);
    public CancellationToken Token => session.Token;
    public Task<WindowTask.Step?> ProposeAsync(WindowTask.Turn turn, byte[] image, Action check, CancellationToken ct) =>
        session.ProposeAsync(turn,image,check,ct);
    public ValueTask DisposeAsync() => session.DisposeAsync();

    sealed class Session(IRealtimeWire wire,Func<CancellationToken,Task> connect,CancellationToken ct)
        : ImageConversation<WindowTask.Turn,WindowTask.Step>(wire,connect,ct)
    {
        protected override object Configuration(WindowTask.Turn turn) => QwenTurn.PlanConfig(false,windowTask:true);
        protected override string Text(WindowTask.Turn turn) => turn.Text;
        protected override bool First(WindowTask.Turn turn) => turn.Number==1;
        protected override bool Continues(WindowTask.Turn turn,WindowTask.Turn previous,WindowTask.Step step) =>
            turn.Number<=WindowTask.MaxImages && step.Command is { } command && turn.Follows(previous,command);
        protected override string Receipt(string callId, WindowTask.Turn turn) => QwenTurn.Receipt(callId,Outcome.Done);
        protected override WindowTask.Step? Decode(WindowTask.Turn turn,string? arguments) => WindowTask.Step.Decode(arguments);
        protected override bool More(WindowTask.Turn turn,WindowTask.Step step) => step.Command!=null;
    }
}

// Waiting is a model decision with its own receipt. A subsequent frame is
// sent only when its turn follows the actual previous decision on this wire.
public sealed class QwenCollaboration(IRealtimeWire wire,Func<CancellationToken,Task> connect,CancellationToken token) : IAsyncDisposable
{
    readonly Session session=new(wire,connect,token);
    public CancellationToken Token => session.Token;
    public Task<Collaboration.Decision?> ProposeAsync(Collaboration.Turn turn,byte[] image,Action check,CancellationToken ct) =>
        session.ProposeAsync(turn,image,check,ct);
    public ValueTask DisposeAsync() => session.DisposeAsync();

    sealed class Session(IRealtimeWire wire, Func<CancellationToken,Task> connect,CancellationToken ct,
        Collaboration.Turn? restart=null)
        : ImageConversation<Collaboration.Turn,Collaboration.Decision>(wire,connect,ct)
    {
        protected override object Configuration(Collaboration.Turn turn) => turn.Tools.Configuration;
        protected override string Text(Collaboration.Turn turn) => turn.Text;
        protected override bool First(Collaboration.Turn turn) =>
            restart==null ? turn.Number==1 : ReferenceEquals(restart,turn);
        protected override bool Continues(Collaboration.Turn turn,Collaboration.Turn previous,Collaboration.Decision step) =>
            turn.Follows(previous,step);
        protected override string Receipt(string callId,Collaboration.Turn turn) =>
            QwenTurn.Packet("conversation.item.create","item",new {
                type="function_call_output",call_id=callId,output=JsonSerializer.Serialize(new { outcome=turn.Receipt }) });
        protected override Collaboration.Decision? Decode(Collaboration.Turn turn,string? arguments) => turn.Tools.Decode(arguments);
        // Observed evidence can contradict a claimed finish. Only the same refused
        // decision can receive a rejection on this connection (Turn.Follows).
        protected override bool More(Collaboration.Turn turn,Collaboration.Decision step) =>
            !step.Terminal || turn.CanCheck && step.Action=="finish";
    }

    // Two live runs refused the ninth manual input. At a self-contained
    // observation, settle the old call on its own connection before handing
    // the next frame to a clean one. Never retry a failing transport or
    // replay a desktop input. Normal tasks keep their visual history.
    public sealed record Connection(IRealtimeWire Wire,Func<CancellationToken,Task> Connect,IDisposable Owner);
    public sealed class Continuous(Func<Connection> open,CancellationToken token) : IAsyncDisposable
    {
        internal const int SegmentFrames=6;
        readonly CancellationTokenSource lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        public CancellationToken Token => lifetime.Token;
        Session? active;
        Connection? connection;
        CancellationTokenRegistration ended;
        int frames,busy;

        async ValueTask RetireAsync()
        {
            ended.Dispose();
            try { if (active!=null) await active.DisposeAsync(); }
            finally
            {
                active=null;
                connection?.Owner.Dispose();
                connection=null;
                frames=0;
            }
        }

        public async Task<Collaboration.Decision?> ProposeAsync(Collaboration.Turn turn,byte[] image,
            Action check,CancellationToken ct)
        {
            if (Interlocked.Exchange(ref busy,1)!=0) throw new InvalidOperationException("Already proposing");
            try
            {
                using var round=CancellationTokenSource.CreateLinkedTokenSource(Token,ct);
                ct=round.Token;
                ct.ThrowIfCancellationRequested();
                Collaboration.Turn? resume=null;
                // Prefer a checkpoint just after our verified action.
                // Setting up the next session while the user thinks avoids
                // doing so on the critical path from their edit to our reply.
                // Keep the ceiling, ordering and one-connection invariant.
                if (active!=null && turn.CompleteState && (frames>=SegmentFrames ||
                    frames==SegmentFrames-1 && turn.AfterVerifiedAction))
                {
                    await active.SettleAsync(turn,check,ct);
                    ct.ThrowIfCancellationRequested();
                    await RetireAsync();
                    resume=turn;
                }
                if (active==null)
                {
                    ct.ThrowIfCancellationRequested();
                    check();
                    connection=open();
                    active=new Session(connection.Wire,connection.Connect,Token,resume);
                    ended=active.Token.Register(lifetime.Cancel);
                }
                var step=await active.ProposeAsync(turn,image,check,ct);
                frames++;
                return step;
            }
            catch { lifetime.Cancel(); throw; }
            finally { Volatile.Write(ref busy,0); }
        }

        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            await RetireAsync();
            lifetime.Dispose();
        }
    }
}

// A single manual Qwen conversation for one window grant. Keep reading while
// the user reviews an action. A disconnect or unsolicited proposal revokes
// the pending approval. Only the caller owns and disposes the transport.
internal abstract class ImageConversation<TTurn,TStep> : IAsyncDisposable
    where TTurn : class where TStep : class
{
    protected abstract object Configuration(TTurn turn);
    protected abstract bool First(TTurn turn);
    protected abstract string Text(TTurn turn);
    protected abstract bool Continues(TTurn turn, TTurn previous, TStep step);
    protected abstract string Receipt(string callId, TTurn turn);
    protected abstract TStep? Decode(TTurn turn,string? arguments);
    protected abstract bool More(TTurn turn,TStep step);

    // Each wire phase names the next expected server event.
    enum Phase { New, Hello, Configured, Committed, Created, Arguments, Done, Review, Settling, End }
    readonly TaskCompletionSource settled=new(TaskCreationOptions.RunContinuationsAsynchronously);
    sealed record Request(TTurn Turn, byte[] Image, Action Check, CancellationToken Token)
    {
        internal readonly TaskCompletionSource<TStep?> Reply =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly IRealtimeWire wire;
    readonly Func<CancellationToken, Task> connect;
    readonly CancellationTokenSource lifetime;
    readonly HashSet<string> inputs = [], responses = [], calls = [];
    Task? reader;
    Request? pending;
    RealtimeResponse? response;
    TTurn? previous;
    TStep? proposed;
    volatile Phase phase;
    int busy;

    protected ImageConversation(IRealtimeWire wire, Func<CancellationToken, Task> connect, CancellationToken token)
    {
        this.wire = wire;
        this.connect = connect;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = lifetime.Token;
    }

    public CancellationToken Token { get; }

    public async Task<TStep?> ProposeAsync(TTurn turn, byte[] image, Action check, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0)
            throw new InvalidOperationException("A window proposal is already pending");
        try
        {
            Token.ThrowIfCancellationRequested();
            using var round = CancellationTokenSource.CreateLinkedTokenSource(Token, ct);
            ct = round.Token;
            ct.ThrowIfCancellationRequested();
            QwenTurn.CheckImage(image);
            var request = new Request(turn, image, check, ct);
            if (phase == Phase.New && First(turn))
            {
                check();
                await connect(ct);
                ct.ThrowIfCancellationRequested();
                check();
                pending = request;
                phase = Phase.Hello;
                reader = ListenAsync();
            }
            else if (phase == Phase.Review && previous != null && proposed != null &&
                Continues(turn,previous,proposed))
            {
                // This turn only exists after a verified receipt or wait and a
                // fresh observation. Do not request a separate spoken summary.
                check();
                await wire.SendAsync(Receipt(response!.CallId!,turn), ct);
                ct.ThrowIfCancellationRequested();
                pending = request;
                await SendImageAsync(request);
            }
            else throw new InvalidOperationException("Invalid window task continuation");
            return await request.Reply.Task.WaitAsync(ct);
        }
        catch
        {
            if (!Token.IsCancellationRequested) lifetime.Cancel();
            throw;
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    internal async Task SettleAsync(TTurn turn,Action check,CancellationToken ct)
    {
        if (phase!=Phase.Review || previous==null || proposed==null || !Continues(turn,previous,proposed))
            throw new InvalidOperationException("No matching decision to settle");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(Token,ct);
        linked.CancelAfter(TimeSpan.FromSeconds(6));
        linked.Token.ThrowIfCancellationRequested();
        check();
        phase=Phase.Settling;
        await wire.SendAsync(Receipt(response!.CallId!,turn),linked.Token);
        await settled.Task.WaitAsync(linked.Token);
        check();
    }

    async Task SendImageAsync(Request request)
    {
        // The manual image API needs a leading audio block. No microphone.
        Token.ThrowIfCancellationRequested();
        await wire.SendAsync(QwenTurn.Packet("input_audio_buffer.append", "audio",
            Convert.ToBase64String(new byte[6400])), request.Token);
        request.Check();
        await wire.SendAsync(QwenTurn.Packet("input_image_buffer.append", "image",
            Convert.ToBase64String(request.Image)), request.Token);
        phase = Phase.Committed;
        await wire.SendAsync(QwenTurn.Packet("input_audio_buffer.commit"), request.Token);
    }

    static string Unique(JsonElement obj, string key, HashSet<string> seen) =>
        Str(obj, key) is { Length: > 0 and <= 256 } id && !string.IsNullOrWhiteSpace(id) && seen.Add(id)
            ? id : throw new InvalidDataException("Missing or reused event identifier");

    async Task ListenAsync()
    {
        try
        {
            while (phase != Phase.End)
            {
                Token.ThrowIfCancellationRequested();
                using var packet = JsonDocument.Parse(await wire.ReceiveAsync(Token),
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                var e = packet.RootElement;
                Token.ThrowIfCancellationRequested();
                var type = Str(e, "type");
                if (type is "error" or "input_image_buffer.rejected") throw ProviderErrors.Reject(e);
                if (phase==Phase.Settling && type=="conversation.item.created" &&
                    e.TryGetProperty("item",out var echo) && Str(echo,"type")=="function_call_output")
                {
                    if (Str(echo,"call_id")!=response!.CallId)
                        throw new InvalidDataException("Receipt was for another call");
                    phase=Phase.End;
                    settled.TrySetResult();
                    return;
                }
                if (type is "input_audio_buffer.speech_started" or "input_audio_buffer.speech_stopped" or
                    "input_audio_buffer.cleared" or "session.finished")
                    throw new InvalidDataException("Manual input session interrupted");
                if (type is not ("session.created" or "session.updated" or "input_audio_buffer.committed" or
                    "response.created" or "response.function_call_arguments.done" or "response.done")) continue;
                var expected = phase;
                var request = pending ?? throw new InvalidDataException("Unexpected event during review");
                var ct = request.Token;
                ct.ThrowIfCancellationRequested();
                switch (expected, type)
                {
                    case (Phase.Hello, "session.created"):
                        phase = Phase.Configured;
                        await wire.SendAsync(QwenTurn.Packet("session.update", "session",
                            Configuration(request.Turn)), ct);
                        break;
                    case (Phase.Configured, "session.updated"):
                        if (e.TryGetProperty("session", out var session) &&
                            session.TryGetProperty("turn_detection", out var vad) && vad.ValueKind != JsonValueKind.Null)
                            throw new InvalidDataException("Qwen did not accept manual turns");
                        await SendImageAsync(request);
                        break;
                    case (Phase.Committed, "input_audio_buffer.committed"):
                        Unique(e, "item_id", inputs);
                        request.Check();
                        var item = new { type = "message", role = "user",
                            content = new[] { new { type = "input_text", text = Text(request.Turn) } } };
                        await wire.SendAsync(QwenTurn.Packet("conversation.item.create", "item", item), ct);
                        request.Check();
                        phase = Phase.Created;
                        await wire.SendAsync(QwenTurn.Packet("response.create"), ct);
                        break;
                    case (Phase.Created, "response.created"):
                        response = new RealtimeResponse(Unique(e.GetProperty("response"), "id", responses), QwenTurn.PlanTool);
                        phase = Phase.Arguments;
                        break;
                    case (Phase.Arguments, "response.function_call_arguments.done"):
                        if (!response!.Record(e) || !calls.Add(response.CallId!))
                            throw new InvalidDataException("Invalid or repeated tool call");
                        phase = Phase.Done;
                        break;
                    case (Phase.Arguments, "response.done"):
                    case (Phase.Done, "response.done"):
                        // A text-only answer lacks paired tool arguments.
                        var step = Decode(request.Turn,response!.Finish(e.GetProperty("response")));
                        previous = request.Turn;
                        proposed = step!=null && More(previous,step) ? step : null;
                        pending = null;
                        phase = proposed == null ? Phase.End : Phase.Review;
                        request.Reply.SetResult(step);
                        break;
                    default:
                        throw new InvalidDataException("Out-of-order window response");
                }
            }
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested)
        {
            pending?.Reply.TrySetCanceled(Token);
        }
        catch (Exception ex)
        {
            if (phase==Phase.Settling) settled.TrySetException(ex);
            pending?.Reply.TrySetException(ex);
            lifetime.Cancel();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        if (reader != null) await reader;
        lifetime.Dispose();
    }
}
