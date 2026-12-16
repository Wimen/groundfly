using Groundfly.Core;
using Groundfly.Windows;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

static partial class Program
{
    const string MeetingHash = "6035F43F838F0A6830538CED9878B15133734A8E634C5E34A504A2DDF3D72923";

    static int Practice(bool live, bool redirect = false, bool stopStep = false, bool dual = false)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var packaged = live ? null : Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST");
                var start = new ProcessStartInfo(packaged ?? Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"))
                {
                    UseShellExecute = false, ArgumentList = { "--practice" }
                };
                start.Environment.Remove("MOSS_API_KEY");
                start.Environment.Remove("DASHSCOPE_API_KEY");
                start.Environment.Remove("DASHSCOPE_BASE_URL");
                using var child = Process.Start(start)!;
                try
                {
                    for (int i = 0; i < 150 && child.MainWindowHandle == 0; i++)
                    {
                        await Task.Delay(100);
                        child.Refresh();
                    }
                    var target = new DesktopTarget(child.MainWindowHandle);
                    if (target.Pid != child.Id || child.HasExited || !child.MainWindowTitle.Contains("会议便笺"))
                        throw new InvalidOperationException("Practice window");
                    await Task.Delay(350);
                    await Meeting(child, target, live, redirect, stopStep, dual);
                }
                finally { if (!child.HasExited) child.Kill(); }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                if (live) Console.Error.WriteLine($"FAIL at {phase} ({ex.GetType().Name})");
                else Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task Meeting(Process child, DesktopTarget target, bool live, bool redirect, bool stopStep, bool dual)
    {
        byte[][] phrases = redirect ?
            [LoadFixture("initial-title.wav", "0AE9A1ED5CFF21E1E748C540765C775BDDD8C27DA978F6BBF76349C2176E39C3"),
             LoadFixture("revised-title.wav", "DB40AFAEFC90B9E2C7F3E0FA0FE7D2FE812DED9374589652B488089520D3F536")] :
            [LoadFixture("meeting.wav", MeetingHash)];
        var bar = new DesktopBar(target);
        if (!live) bar.StepFailed += error => Console.Error.WriteLine(error);
        bar.Show();
        bar.Activate();
        await Task.Delay(350);
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        if (!bar.IsActive || frame.Jpeg.Length < 2500 || child.HasExited || target.Pid != child.Id)
            throw new InvalidOperationException("No selected practice window");
        if (!redirect)
        {
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var names = await Task.Run(() => target.CueNames(lookup.Token)).WaitAsync(lookup.Token);
            if (!names.Contains("会议主题") || !names.Contains("显示议程"))
                throw new InvalidDataException("Selected window did not expose the expected control labels.");
        }
        var decisions = dual ? new FixtureDecider(live, Mark) : null;
        Clock.Restart();
        using var client = live ? new DashScopeWire() : null;
        var mock = live ? null : new MeetingWire();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(!live ? 25 : dual ? 20 : 14));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        if (client != null) await ConnectForTest(client, deadline.Token);
        var wire = new SessionWire(client == null ? mock! : client, Mark);
        int seen = 0, verified = 0, confirmations = 0;
        bool early = false;
        long revisedAt = 0, stoppedAt = 0;
        async IAsyncEnumerable<byte[]> Mic([EnumeratorCancellation] CancellationToken token = default)
        {
            var blank = new byte[FrameSize];
            int interval = live ? 40 : 8;
            for (int i = 0; i < 5; i++) { yield return blank; await Task.Delay(interval, token); }
            foreach (var pcm in phrases)
            {
                bool correction = pcm != phrases[0];
                if (correction)
                {
                    while (seen == 0 || (stopStep && wire.Receipts == 0)) { yield return blank; await Task.Delay(interval, token); }
                    if (!stopStep) revisedAt = Clock.ElapsedMilliseconds;
                }
                Mark(correction ? "begin revised spoken title" : "begin synthetic meeting request");
                for (int offset = 0; offset < pcm.Length; offset += FrameSize)
                {
                    var part = new byte[FrameSize];
                    Array.Copy(pcm, offset, part, 0, Math.Min(FrameSize, pcm.Length - offset));
                    yield return part;
                    if (offset == FrameSize * 4) mock?.Start(correction, !redirect);
                    if (bar.ShowingCue && !early)
                    {
                        if (bar.EntryPanel.IsVisible || !bar.LivePanel.IsVisible || !bar.HasVirtualPointer ||
                            bar.Confirm.IsVisible || bar.Voice.IsChecked != true || bar.LiveState.Text != "正在听")
                            throw new InvalidDataException("Unexpected live layout");
                        early = true;
                        if (seen != 0 || bar.Ready) throw new InvalidDataException("Premature change");
                        Mark("read-only target visible while speech is still playing");
                    }
                    await Task.Delay(interval, token);
                }
                Mark("finished synthetic meeting request");
                for (int i = 0; i < 4; i++) { yield return blank; await Task.Delay(interval, token); }
                mock?.Finish(redirect, correction);
            }
            while (true) { yield return blank; await Task.Delay(interval, token); }
        }
        bool wrong = false;
        void Observe(DesktopMatch match)
        {
            if (child.HasExited || target.Pid != child.Id ||
                !(seen == 0 && match.Method == Mechanism.Fill && match.Command.Value == "项目复盘" ||
                  seen == 1 && redirect && verified == 0 && match.Method == Mechanism.Fill && match.Command.Value == "测试会议" ||
                  seen == 1 && !redirect && match.Method == Mechanism.Toggle && match.Command.Value == "显示议程" &&
                  match.Checked == ToggleState.Off))
            {
                wrong = true;
                throw new InvalidDataException();
            }
            if (!live) Mark($"preview foreground {bar.FocusOwner()}");
            Mark($"visible preview {++seen}");
        }
        void Verify(Applied result)
        {
            if (!live) Mark($"after edit foreground {bar.FocusOwner()}");
            if (result.Outcome == Outcome.Done) Mark($"verified practice edit {++verified}");
        }
        var session = bar.RunDesktopSessionAsync(wire, Mic(), frame, !stopStep, stop.Token, Observe, Verify, subtitles: !redirect, decider: decisions);
        try
        {
            while (!session.IsCompleted && !deadline.IsCancellationRequested && !wrong)
            {
                if (stopStep && seen == 1 && revisedAt == 0 && bar.Ready && bar.CanSkip)
                {
                    revisedAt = Clock.ElapsedMilliseconds;
                    bar.CancelLivePlan();
                    if (bar.Ready || bar.Highlighted || !bar.LivePanel.IsVisible || !bar.IsActive)
                        throw new InvalidOperationException("Cancel step failed to preserve the session");
                    Mark("user cancelled the pending plan with the microphone still on");
                }
                if (redirect && stoppedAt == 0 && revisedAt > 0 && !bar.Highlighted)
                {
                    stoppedAt = Clock.ElapsedMilliseconds;
                    Mark($"old field preview revoked after {stoppedAt - revisedAt} ms");
                }
                if (wire.RejectedProposal) throw new InvalidDataException("Invalid model proposal");
                if (wire.Responses > 0 && !wire.LastWasTool ||
                    wire.Receipts == phrases.Length && wire.Responses > phrases.Length) break;
                if (bar.Ready && seen > 0 && verified < seen && (!redirect || seen == 2))
                {
                    Mark($"test approved the reviewed practice control {++confirmations}");
                    await bar.ConfirmAsync();
                }
                await Task.Delay(20);
            }
            if (session.IsCompleted) await session;
            deadline.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            client?.Dispose();
        }
        Mark($"connection ended, verified {verified}, approvals {confirmations}, frames {wire.Images}");
        if (!live) Mark($"practice status {string.Join(",", wire.Outcomes)}, visible {bar.IsVisible}, active {bar.IsActive}");
        if (bar.LivePanel.IsVisible || !bar.EntryPanel.IsVisible || bar.Voice.IsChecked != false)
            throw new InvalidOperationException("Session did not restore text entry");
        if (!redirect && !live && !early) throw new InvalidDataException("Missing early hint");
        if (!redirect) Mark($"caption updates {wire.Captions}, early read-only hint {early}");
        string[] required = redirect ? ["Stopped", "Done"] : ["Done"];
        if (seen != 2 || wrong || verified != (redirect ? 1 : 2) || wire.Images < 2 || !wire.Outcomes.SequenceEqual(required) ||
            (redirect && (revisedAt == 0 || stoppedAt < revisedAt || (!stopStep && stoppedAt == revisedAt))))
            throw new InvalidDataException("Unexpected session outcome");
        // Prove the actual application consumed both values via its normal preview command.
        if (decisions != null)
        {
            using var reviewLimit = new CancellationTokenSource(TimeSpan.FromSeconds(13));
            await decisions.VerifyPreview(bar, reviewLimit.Token);
        }
        else
        {
            bar.Command.Text = "点击 预览";
            await bar.PreviewAsync();
            if (!bar.Ready) throw new InvalidOperationException("Preview button missing");
            await bar.ConfirmAsync();
        }
        await Task.Delay(400);
        bool actual = await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            var title = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "TitleLine"));
            var details = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Details"));
            return redirect ? title?.Current.Name == "测试会议" && details?.Current.IsOffscreen != false :
                title?.Current.Name == "项目复盘" && details?.Current.IsOffscreen == false;
        });
        if (!actual) throw new InvalidDataException("Practice rendering mismatch");
        if (!live)
        {
            var result = await Task.Run(() => WindowFrame.Capture(target));
            Directory.CreateDirectory("artifacts/smoke");
            File.WriteAllBytes(redirect ? "artifacts/smoke/revised.jpg" : "artifacts/smoke/practice.jpg", result.Jpeg);
        }
        if (bar.IsVisible) bar.Close();
        Mark(redirect ? "PASS / only the revised title appeared in the external editor" :
            "PASS / meeting title and agenda verified in the separate practice application");
    }
}

sealed class MeetingWire : IRealtimeWire
{
    readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    public MeetingWire() => Emit(new { type = "session.created" });
    void Emit(object value) => queue.Writer.TryWrite(JsonSerializer.Serialize(value));
    static string Turn(bool correction) => correction ? "second" : "first";
    public void Start(bool correction, bool captions)
    {
        Emit(new { type = "input_audio_buffer.speech_started", item_id = Turn(correction) });
        if (captions) Emit(new { type = "conversation.item.input_audio_transcription.delta",
            item_id = Turn(correction), text = "请在会议主题，", stash = "" });
    }
    public void Finish(bool redirect, bool correction)
    {
        var turn = Turn(correction);
        var id = "plan-" + turn;
        var call = "call-" + turn;
        Emit(new { type = "input_audio_buffer.speech_stopped", item_id = turn });
        Emit(new { type = "input_audio_buffer.committed", item_id = turn });
        if (!redirect) Emit(new { type = "conversation.item.input_audio_transcription.completed",
            item_id = turn, transcript = "在会议主题里输入项目复盘，然后勾选显示议程。" });
        Emit(new { type = "response.created", response = new { id } });
        string args = !redirect ? """{"steps":[{"action":"type","value":"项目复盘","target":"会议主题","x":900,"y":960},{"action":"check","value":"显示议程","x":110,"y":320}]}"""
            : JsonSerializer.Serialize(new { steps = new[] { new { action = "type", value = correction ? "测试会议" : "项目复盘", target = "会议主题" } } });
        Emit(new { type = "response.function_call_arguments.done", response_id = id, call_id = call, name = "propose_steps", arguments = args });
        var output = new { type = "function_call", status = "completed", name = "propose_steps", arguments = args, call_id = call };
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
