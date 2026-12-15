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

    static int Practice(bool live)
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
                    await Meeting(child, target, live);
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

    static async Task Meeting(Process child, DesktopTarget target, bool live)
    {
        var pcm = LoadFixture("meeting.wav", MeetingHash);
        var bar = new DesktopBar(target);
        if (!live) bar.StepFailed += error => Console.Error.WriteLine(error);
        bar.Show();
        bar.Activate();
        await Task.Delay(350);
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        if (!bar.IsActive || frame.Jpeg.Length < 2500 || child.HasExited || target.Pid != child.Id)
            throw new InvalidOperationException("No selected practice window");
        Clock.Restart();
        using var client = live ? new DashScopeWire() : null;
        var mock = live ? null : new MeetingWire();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(live ? 14 : 25));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        if (client != null) await ConnectForTest(client, deadline.Token);
        var wire = new SessionWire(client == null ? mock! : client, Mark);
        async IAsyncEnumerable<byte[]> Mic([EnumeratorCancellation] CancellationToken token = default)
        {
            var blank = new byte[FrameSize];
            int interval = live ? 40 : 8;
            for (int i = 0; i < 5; i++) { yield return blank; await Task.Delay(interval, token); }
            Mark("begin synthetic meeting request");
            mock?.Start();
            for (int offset = 0; offset < pcm.Length; offset += FrameSize)
            {
                var part = new byte[FrameSize];
                Array.Copy(pcm, offset, part, 0, Math.Min(FrameSize, pcm.Length - offset));
                yield return part;
                await Task.Delay(interval, token);
            }
            Mark("finished synthetic meeting request");
            mock?.Finish();
            while (true) { yield return blank; await Task.Delay(interval, token); }
        }
        int seen = 0, verified = 0, confirmations = 0;
        bool wrong = false;
        void Observe(DesktopMatch match)
        {
            if (child.HasExited || target.Pid != child.Id ||
                !(seen == 0 && match.Method == Mechanism.Fill && match.Command.Value == "项目复盘" ||
                  seen == 1 && match.Method == Mechanism.Toggle && match.Command.Value == "显示议程" &&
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
        var session = bar.RunDesktopSessionAsync(wire, Mic(), frame, true, stop.Token, Observe, Verify);
        try
        {
            while (!session.IsCompleted && !deadline.IsCancellationRequested && !wrong)
            {
                if (wire.Responses == 1 && !wire.LastWasTool || wire.Receipts == 1 && wire.Responses >= 2) break;
                if (bar.Ready && seen > 0 && verified < seen)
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
        if (seen != 2 || wrong || verified != 2 || wire.Images < 2 || !wire.Outcomes.SequenceEqual(["Done"]))
            throw new InvalidDataException("Expected two verified steps");
        // Prove the actual application consumed both values via its normal preview command.
        bar.Command.Text = "点击 预览";
        await bar.PreviewAsync();
        if (!bar.Ready) throw new InvalidOperationException("Preview button missing");
        await bar.ConfirmAsync();
        await Task.Delay(400);
        bool actual = await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            var title = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "TitleLine"));
            var details = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Details"));
            return title?.Current.Name == "项目复盘" && details?.Current.IsOffscreen == false;
        });
        if (!actual) throw new InvalidDataException("Practice rendering mismatch");
        if (!live)
        {
            var result = await Task.Run(() => WindowFrame.Capture(target));
            Directory.CreateDirectory("artifacts/smoke");
            File.WriteAllBytes("artifacts/smoke/practice.jpg", result.Jpeg);
        }
        if (bar.IsVisible) bar.Close();
        Mark("PASS / meeting title and agenda verified in the separate practice application");
    }
}

sealed class MeetingWire : IRealtimeWire
{
    readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    public MeetingWire() => Emit(new { type = "session.created" });
    void Emit(object value) => queue.Writer.TryWrite(JsonSerializer.Serialize(value));
    public void Start() => Emit(new { type = "input_audio_buffer.speech_started", item_id = "spoken" });
    public void Finish()
    {
        Emit(new { type = "input_audio_buffer.speech_stopped", item_id = "spoken" });
        Emit(new { type = "input_audio_buffer.committed", item_id = "spoken" });
        Emit(new { type = "response.created", response = new { id = "plan" } });
        const string args = """{"steps":[{"action":"type","value":"项目复盘","target":"会议主题"},{"action":"click","value":"显示议程","x":110,"y":320}]}""";
        Emit(new { type = "response.function_call_arguments.done", response_id = "plan", call_id = "call", name = "propose_steps", arguments = args });
        var output = new { type = "function_call", status = "completed", name = "propose_steps", arguments = args, call_id = "call" };
        Emit(new { type = "response.done", response = new { id = "plan", status = "completed", output = new[] { output } } });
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
