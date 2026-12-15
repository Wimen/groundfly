using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    const string BlueHash = "B25AB4C06CC790BEFF04CE36853C8A7587AED0286023AEFB114041C9E406D156";

    static async Task CheckCorrection(MainWindow window, bool live)
    {
        Clock.Start();
        Mark(live ? "LIVE / two spoken requests in one session" : "OFFLINE / simulated multi-turn events");
        var orange = LoadFixture();
        var blue = LoadFixture("blue-bar.wav", BlueHash);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(live ? 14 : 20));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var client = live ? new DashScopeWire() : null;
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        var mock = live ? null : new CorrectionWire();
        if (client != null) await ConnectForTest(client, deadline.Token);
        var wire = new SessionWire(client is null ? mock! : client, Mark);
        int previews = 0, stopped = 0, done = 0;
        bool revoked = false;
        long correctionAt = -1, interruptionAt = -1;
        void Observe(string evt)
        {
            Mark(evt);
            if (evt == "preview shown") previews++;
            if (evt == "action Stopped") stopped++;
            if (evt == "action Done") done++;
            if (evt is "preview interrupted" or "action Stopped" && correctionAt >= 0 && interruptionAt < 0)
            {
                revoked = window.ClickCount == 0;
                interruptionAt = Clock.ElapsedMilliseconds;
            }
        }

        async IAsyncEnumerable<byte[]> Frames([EnumeratorCancellation] CancellationToken ct = default)
        {
            byte[] quiet = new byte[FrameSize];
            var pace = live ? 40 : 12;
            for (int i = 0; i < 5; i++) { yield return quiet; await Task.Delay(pace, ct); }
            foreach (var pcm in new[] { orange, blue })
            {
                if (pcm == blue)
                {
                    while (previews == 0) { yield return quiet; await Task.Delay(pace, ct); }
                    correctionAt = Clock.ElapsedMilliseconds;
                    Mark("begin spoken correction during first preview");
                }
                else Mark("begin original spoken request");
                for (int offset = 0; offset < pcm.Length; offset += FrameSize)
                {
                    var part = new byte[FrameSize];
                    Array.Copy(pcm, offset, part, 0, Math.Min(FrameSize, pcm.Length - offset));
                    yield return part;
                    if (offset == 3 * FrameSize) mock?.Start(pcm == blue);
                    await Task.Delay(pace, ct);
                }
                for (int i = 0; i < 6; i++) { yield return quiet; await Task.Delay(pace, ct); }
                mock?.Finish(pcm == blue);
            }
            while (true) { yield return quiet; await Task.Delay(pace, ct); }
        }

        var session = window.RunConversationAsync(wire, Frames(), stop, Observe);
        try
        {
            while (!session.IsCompleted && !deadline.IsCancellationRequested &&
                !(done == 1 && wire.Receipts == 2 && wire.Responses >= 3) &&
                !(wire.Responses == 2 && !wire.LastWasTool && stopped > 0))
                await Task.Delay(20);
            if (session.IsCompleted) await session;
            deadline.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Mark($"preview count {previews}, clicks {window.ClickCount}, frames {wire.Images}, receipts {wire.Receipts}");
        if (wire.Images < 2 || previews != 2 || !revoked || stopped != 1 || done != 1 ||
            window.ClickCount != 1 || window.Read() != new Chart(Target.Bar, Target.Bottom, Target.Blue) ||
            !wire.Outcomes.SequenceEqual(["Stopped", "Done"])) throw new InvalidDataException();
        Mark($"PASS / interrupted in {interruptionAt - correctionAt} ms from second PCM start, only blue bars committed");
    }

    internal static async Task ConnectForTest(DashScopeWire client, CancellationToken ct)
    {
        var key = Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY");
        if (!DashScopeOptions.UsableKey(key)) throw new InvalidOperationException();
        var options = DashScopeOptions.FromEnvironment();
        Mark(options.Dedicated ? "connecting to dedicated endpoint" : "connecting to public endpoint");
        try { await client.ConnectAsync(key!, ct, options); }
        catch (InvalidDataException ex) when (ex.Data[nameof(FailureKind)] is FailureKind)
        {
            Mark($"provider connection error category {ex.Data[nameof(FailureKind)]}");
            throw;
        }
    }
}

sealed class CorrectionWire : IRealtimeWire
{
    readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    public CorrectionWire() => Emit(new { type = "session.created" });
    void Emit(object value) => queue.Writer.TryWrite(JsonSerializer.Serialize(value));
    static string Item(bool blue) => blue ? "second" : "first";
    public void Start(bool blue) => Emit(new { type = "input_audio_buffer.speech_started", item_id = Item(blue) });
    public void Finish(bool blue)
    {
        var item = Item(blue);
        var id = "response-" + item;
        var call = "call-" + item;
        Emit(new { type = "input_audio_buffer.speech_stopped", item_id = item });
        Emit(new { type = "input_audio_buffer.committed", item_id = item });
        Emit(new { type = "response.created", response = new { id } });
        var args = JsonSerializer.Serialize(new { mode = "apply", kind = "bar", color = blue ? "blue" : "orange" });
        Emit(new { type = "response.function_call_arguments.done", response_id = id, call_id = call, name = "chart_goal", arguments = args });
        var output = new { type = "function_call", status = "completed", name = "chart_goal", arguments = args, call_id = call };
        Emit(new { type = "response.done", response = new { id, status = "completed", output = new[] { output } } });
    }

    public Task SendAsync(string json, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(json);
        switch (doc.RootElement.GetProperty("type").GetString())
        {
            case "session.update": Emit(new { type = "session.updated" }); break;
            case "response.create":
                Emit(new { type = "response.created", response = new { id = "summary" } });
                Emit(new { type = "response.done", response = new { id = "summary", status = "completed", output = Array.Empty<object>() } });
                break;
        }
        return Task.CompletedTask;
    }

    public Task<string> ReceiveAsync(CancellationToken token) => queue.Reader.ReadAsync(token).AsTask();
}
