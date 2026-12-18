using Groundfly.Core;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

// tests/browser/webrtc.py --native substitutes a pipe for WebView2 and a
// local answering peer for the service. No key, HTTP, devices or desktop.
sealed class RtcLoopback(StreamReader input) : QwenRtcConnection.IPeer
{
    Task<string?>? reading;
    readonly Channel<byte[]> pictures = Channel.CreateBounded<byte[]>(1);

    // A second, fixed speech fixture and a randomized target card. Neither
    // source is published until the restored ordinary listening window opens.
    sealed class FollowUp(JsonElement data)
    {
        internal readonly byte[] Pcm = data.GetProperty("wav").GetBytesFromBase64();
        internal readonly byte[] Image = data.GetProperty("image").GetBytesFromBase64();
        internal readonly DesktopCommand Expected = new(DesktopAction.Point, data.GetProperty("label").GetString()!,
            Point: new(500, data.GetProperty("y").GetInt32()), Shape: MarkerShape.Circle);
        internal volatile bool Listening;
    }

    public Task SendAsync(string envelope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Console.WriteLine(envelope);
        return Task.CompletedTask;
    }

    public async Task<string> ReceiveAsync(CancellationToken ct)
    {
        // The cancelled pump can leave one read pending. Reuse that read
        // for the stop acknowledgment instead of losing a message.
        while (true)
        {
            var line = await (reading ??= input.ReadLineAsync()).WaitAsync(ct) ?? throw new EndOfStreamException();
            reading = null;
            if (!line.StartsWith('@')) return line;
            // The fixture window replies on a separate local pipe prefix.
            // No browser or provider event can issue these host commands.
            var bytes = Convert.FromBase64String(line[1..]);
            QwenTurn.CheckImage(bytes);
            if (!pictures.Writer.TryWrite(bytes)) throw new InvalidDataException("Unexpected window frame");
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (true)
        {
            using var packet = JsonDocument.Parse(await ReceiveAsync(limit.Token));
            var type = packet.RootElement.GetProperty("type").GetString();
            if (type == "stopped") return;
            if (type != "ack") throw new InvalidDataException("Unexpected shutdown event");
        }
    }

    async Task<string> Exchange(string offer, CancellationToken ct)
    {
        QwenRtcSignaling.Check(offer);
        await SendAsync(JsonSerializer.Serialize(new { type = "exchange", sdp = offer }), ct);
        using var packet = JsonDocument.Parse(await ReceiveAsync(ct));
        var answer = packet.RootElement.GetProperty("sdp").GetString()!;
        QwenRtcSignaling.Check(answer);
        return answer;
    }

    public static async Task Run()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) throw new InvalidOperationException("Requires pipes");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        using var input = new StreamReader(Console.OpenStandardInput());
        var peer = new RtcLoopback(input);
        using var data = JsonDocument.Parse(await peer.ReceiveAsync(limit.Token));
        var fixture = data.RootElement;
        var pcm = fixture.GetProperty("wav").GetBytesFromBase64();
        var follow = fixture.TryGetProperty("followup", out var next) ? new FollowUp(next) : null;
        int captured = 0, starts = 0, commits = 0, proposals = 0;
        async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct = default)
        {
            int? second = null;
            for (var offset = 0; ; offset += 1280)
            {
                var block = new byte[1280];
                if (offset < pcm.Length) Array.Copy(pcm, offset, block, 0, Math.Min(block.Length, pcm.Length - offset));
                else if (follow is { Listening: true })
                {
                    second ??= offset + 8 * 1280;
                    int at = offset - second.Value;
                    if (at >= 0 && at < follow.Pcm.Length) Array.Copy(follow.Pcm, at, block, 0, Math.Min(block.Length, follow.Pcm.Length - at));
                }
                Volatile.Write(ref captured, offset);
                yield return block;
                await Task.Delay(40, ct);
            }
        }

        await using var wire = await QwenRtcConnection.OpenAsync(peer, peer.Exchange, limit.Token, playback: follow != null);
        if (fixture.TryGetProperty("task", out var task) && task.GetBoolean())
        {
            await peer.ContinueTask(wire, Audio(), follow, limit.Token);
            return;
        }
        var first = fixture.GetProperty("initial").GetBytesFromBase64();
        var moved = fixture.GetProperty("moved").GetBytesFromBase64();
        var expected = new DesktopCommand(DesktopAction.Point, fixture.GetProperty("label").GetString()!,
            Point: new(500, fixture.GetProperty("y").GetInt32()), Shape: MarkerShape.Circle);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        List<QwenReply> replies = [];
        var source = new LiveCapture(Audio(), _ => Task.FromResult(
            Volatile.Read(ref captured) < pcm.Length - 1200 * 32 ? first : moved), () => true, () => { }, _ => { })
        {
            UtteranceStarted = () => starts++,
            InputCommitted = () => commits++,
            ReplyCompleted = reply => { replies.Add(reply); if (reply == QwenReply.Summary) stop.Cancel(); }
        };
        try
        {
            await new QwenTurn(wire).ConverseDesktopAsync(source, (plan, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (++proposals != 1 || plan.Steps is not [var step] || step != expected)
                    throw new InvalidDataException("Unexpected point proposal");
                return Task.FromResult(Outcome.Pointed);
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !limit.IsCancellationRequested) { }
        if (starts != 1 || commits != 1 || proposals != 1 || replies is not [QwenReply.Proposal, QwenReply.Summary])
            throw new InvalidDataException("Incomplete desktop conversation");
    }

    // A second, local Chromium page has one editable field. The simulated
    // user opens it, and only a validated type command may fill that field.
    async Task ContinueTask(QwenRtcConnection wire, IAsyncEnumerable<byte[]> audio, FollowUp? follow, CancellationToken ct)
    {
        async Task<Collaboration.View> Read(string action, string? value = null)
        {
            Console.WriteLine("@" + action + (value == null ? "" : " " + JsonSerializer.Serialize(value)));
            var jpeg = await pictures.Reader.ReadAsync(ct);
            return new(jpeg, action, true);
        }
        var surface = await Read("waiting");
        int idle = 0, invitations = 0;
        var voice = new TaskVoice(async (goal, control, token) =>
        {
            var planner = control.TrackPlanner ?? throw new InvalidOperationException("Missing RTC task planner");
            bool waiting = false;
            var report = await Collaboration.RunAsync(goal, async _ =>
            {
                if (waiting && ++idle == 6)
                {
                    waiting = false;
                    Volatile.Write(ref surface, await Read("editor"));
                }
                return surface;
            }, (turn, image, cancel) => planner.ProposeAsync(turn, image, cancel.ThrowIfCancellationRequested, cancel),
            async (step, cancel) =>
            {
                cancel.ThrowIfCancellationRequested();
                if (surface.Facts != "editor" || step.Command is not { Action: DesktopAction.Fill, Value: "项目复盘" } edit)
                    throw new InvalidDataException("Unexpected task action");
                Volatile.Write(ref surface, await Read("edited", edit.Value));
                return Outcome.Done;
            }, step => waiting = step.Action == "wait", token, control);
            if (idle != 6 || report != new Collaboration.Report(Collaboration.Stop.Finished, 3, 1, 1))
                throw new InvalidDataException("Unexpected task result");
            await planner.CompleteAsync(report, token);
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int restored = 0, points = 0, summaries = 0;
        var source = new LiveCapture(audio, _ => Task.FromResult(follow is { Listening: true } ? follow.Image : Volatile.Read(ref surface).Image),
            () => true, () => { }, _ => { }) { TaskVoice = voice, TaskOnTracks = true, CompleteEditsLocally = true };
        if (follow != null) source = source with
        {
            ReturnToListening = () => voice.Active && surface.Facts == "edited" && ++restored == 1,
            ListeningWindow = _ => { if (restored == 1 && !voice.Active) follow.Listening = true; },
            ReplyCompleted = reply => { if (reply == QwenReply.Summary) { summaries++; stop.Cancel(); } }
        };
        Task<Outcome> Execute(DesktopPlan plan, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (follow is { Listening: true } && !voice.Active && plan.Steps is [var step] && step == follow.Expected && ++points == 1)
                return Task.FromResult(Outcome.Pointed);
            if (++invitations != 1 || plan.Steps is not [{ Action: DesktopAction.Collaborate } invite])
                throw new InvalidDataException("Unexpected desktop command");
            voice.Begin(invite.Value);
            return Task.FromResult(Outcome.Done);
        }
        try { await new QwenTurn(wire).ConverseDesktopAsync(source, Execute, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !ct.IsCancellationRequested) { }
        if (follow != null && (restored != 1 || points != 1 || summaries != 1))
            throw new InvalidDataException("Missing desktop turn after task");
        if (invitations != 1 || surface.Facts != "edited") throw new InvalidDataException("Task was not completed");
    }
}
