using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

// A single manual Qwen conversation for one window grant. Keep reading while
// the user reviews an action. A disconnect or unsolicited proposal revokes
// the pending approval. Only the caller owns and disposes the transport.
public sealed class QwenWindowSession : IAsyncDisposable
{
    // Each wire phase names the next expected server event.
    enum Phase { New, Hello, Configured, Committed, Created, Arguments, Done, Review, End }
    sealed record Request(WindowTask.Turn Turn, byte[] Image, Action Check, CancellationToken Token)
    {
        internal readonly TaskCompletionSource<WindowTask.Step?> Reply =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly IRealtimeWire wire;
    readonly Func<CancellationToken, Task> connect;
    readonly CancellationTokenSource lifetime;
    readonly HashSet<string> inputs = [], responses = [], calls = [];
    Task? reader;
    Request? pending;
    RealtimeResponse? response;
    WindowTask.Turn? previous;
    DesktopCommand? proposed;
    volatile Phase phase;
    int busy;

    public QwenWindowSession(IRealtimeWire wire, Func<CancellationToken, Task> connect, CancellationToken token)
    {
        this.wire = wire;
        this.connect = connect;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = lifetime.Token;
    }

    public CancellationToken Token { get; }

    public async Task<WindowTask.Step?> ProposeAsync(WindowTask.Turn turn, byte[] image, Action check, CancellationToken ct)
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
            if (phase == Phase.New && turn.Number == 1)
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
                turn.Number <= WindowTask.MaxImages && turn.Follows(previous, proposed))
            {
                // This turn only exists after a successful local receipt and a
                // fresh observation. Do not request a separate spoken summary.
                check();
                await wire.SendAsync(QwenTurn.Receipt(response!.CallId!, Outcome.Done), ct);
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
                            QwenTurn.PlanConfig(false, windowTask: true)), ct);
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
                            content = new[] { new { type = "input_text", text = request.Turn.Text } } };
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
                        var step = WindowTask.Step.Decode(response!.Finish(e.GetProperty("response")));
                        previous = request.Turn;
                        proposed = step?.Command;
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
