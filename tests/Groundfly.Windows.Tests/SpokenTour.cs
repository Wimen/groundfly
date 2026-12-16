using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;

// One offline meeting on the disposable Windows validation desktop. The
// packaged practice app is the only target. No microphone or network client.
static partial class Program
{
    static int SpokenTour()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GROUNDFLY_PROVIDER")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOSS_API_KEY")) ||
            Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST") is not { Length: > 0 } path) return 2;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var pcm = LoadFixture("meeting.wav", MeetingHash);
                using var child = await FloatingTests.Launch(path, "--practice");
                try { await RecordMeeting(child, pcm); }
                finally { if (!child.HasExited) child.Kill(); }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task RecordMeeting(Process child, byte[] pcm)
    {
        var target = new DesktopTarget(child.MainWindowHandle);
        if (target.Pid != child.Id || !child.MainWindowTitle.StartsWith("会议便笺"))
            throw new InvalidOperationException("Expected the meeting practice window");
        var work = Native.WorkArea(target.Handle);
        var width = (int)target.Frame.Width;
        // Keep the meeting below the full listening capsule and its captions.
        const int top = 164, bottom = 16;
        var height = (int)Math.Min(target.Frame.Height, work.Height - top - bottom);
        if (!Native.SetWindowPos(target.Handle, 0, (int)(work.Left + (work.Width - width) / 2),
            (int)(work.Top + top + (work.Height - height - top - bottom) / 2), width, height, 0x10))
            throw new InvalidOperationException("Cannot position the practice window");

        PointerTrail.MotionPreference = true;
        var bar = new DesktopBar(target);
        bar.StepFailed += error => Console.Error.WriteLine(error);
        var owners = new[] { child.Id, Environment.ProcessId };
        var parked = FloatingTests.ParkRunnerWindows(owners);
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(450);
            var frame = await Task.Run(() => WindowFrame.Capture(target));
            if (!bar.IsActive || !target.Visible || frame.Jpeg.Length < 2500 || !PointerTrail.Animated)
                throw new InvalidOperationException("Meeting or voice bar unavailable");
            int x = (int)(frame.Bounds.Left + frame.Bounds.Width * .79);
            int y = (int)(frame.Bounds.Top + frame.Bounds.Height * .67);
            await FloatingTests.MoveTo(child.Id, x, y);

            using var finish = new CancellationTokenSource();
            Clock.Restart();
            var recording = FloatingTests.Record(owners, finish.Token, Clock, "spoken-tour");
            long audioStart;
            long result;
            try
            {
                await Task.Delay(360);
                audioStart = await SpeakMeeting(bar, frame, pcm);
                await Task.Delay(220);
                await PreviewMeeting(bar, target, x, y);
                result = Clock.ElapsedMilliseconds;
                await Task.Delay(1250);
            }
            finally
            {
                finish.Cancel();
                await recording;
            }

            // Use exactly the same clock as the PNG names. The first clean
            // capture need not be at t=0, so report its offset explicitly.
            var times = Directory.GetFiles("artifacts/smoke/spoken-tour", "*.png")
                .Select(f => long.Parse(Path.GetFileNameWithoutExtension(f))).Order().ToArray();
            if (times.Length == 0 || times[0] >= audioStart || times[^1] <= result)
                throw new InvalidDataException("No clean recording of the full meeting");
            var timing = new
            {
                audio = "meeting.wav", audioOffsetMs = audioStart - times[0], audioDurationMs = pcm.Length / 32d,
                firstFrameMs = times[0], lastFrameMs = times[^1], frameCount = times.Length
            };
            File.WriteAllText("artifacts/smoke/spoken-tour.json", JsonSerializer.Serialize(timing));
            Mark($"PASS / synthetic meeting, verified preview, {times.Length} frames, audio at +{timing.audioOffsetMs} ms");
        }
        finally
        {
            if (bar.IsVisible) bar.Close();
            foreach (var h in parked) FloatingTests.ShowWindowAsync(h, 9);
        }
    }

    static async Task<long> SpeakMeeting(DesktopBar bar, WindowFrame frame, byte[] pcm)
    {
        var mock = new SpokenMeetingWire();
        var wire = new SessionWire(mock, Mark);
        long audioStart = 0;
        bool early = false;
        int seen = 0, verified = 0;
        async IAsyncEnumerable<byte[]> Mic([EnumeratorCancellation] CancellationToken ct = default)
        {
            var silence = new byte[FrameSize];
            const int leadMs = 440;
            long start = Clock.ElapsedMilliseconds + leadMs;
            for (int ms = -leadMs; ; ms += 40)
            {
                // Schedule each PCM block from one origin. A slow dispatcher
                // tick must not add its lateness to every subsequent block.
                long wait = start + ms - Clock.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay((int)wait, ct);
                ct.ThrowIfCancellationRequested();
                if (ms == 0)
                {
                    start = audioStart = Clock.ElapsedMilliseconds;
                    Mark("meeting.wav begins");
                }
                int offset = ms * 32; // 16 kHz, 16-bit mono
                if (offset >= 0 && offset < pcm.Length)
                {
                    var block = new byte[FrameSize];
                    Array.Copy(pcm, offset, block, 0, Math.Min(FrameSize, pcm.Length - offset));
                    yield return block;
                    if (!early && bar.ShowingCue)
                    {
                        if (bar.CurrentCommand is not { Action: DesktopAction.Point, Value: "会议主题" } ||
                            !bar.HasVirtualPointer || bar.Ready || seen != 0 || !bar.Heard.Text.Contains("会议主题") ||
                            bar.LiveState.Text != "正在听" || bar.Confirm.IsVisible ||
                            !bar.LivePanel.IsVisible || bar.EntryPanel.IsVisible || bar.Voice.IsChecked != true)
                            throw new InvalidDataException("Unexpected early meeting cue");
                        early = true;
                        Mark("read-only title cue visible during speech");
                    }
                }
                else yield return silence;
                mock.Advance(ms);
            }
        }
        void Observe(DesktopMatch match)
        {
            if (!early || match.Frame != frame.Bounds || !bar.HasVirtualPointer ||
                !(seen == 0 && match.Method == Mechanism.Fill && match.Command is { Target: "会议主题", Value: "项目复盘" } ||
                  seen == 1 && match.Method == Mechanism.Toggle && match.Command.Value == "显示议程" && match.Checked == ToggleState.Off))
                throw new InvalidDataException("Unexpected meeting proposal");
            Mark($"preview {++seen}");
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var session = bar.RunDesktopSessionAsync(wire, Mic(), frame, true, stop.Token, Observe, receipt =>
        {
            if (receipt.Outcome == Outcome.Done) Mark($"verified edit {++verified}");
        }, subtitles: true);
        try
        {
            while (!session.IsCompleted && (wire.Responses < 2 ||
                wire.Outcomes.SequenceEqual(["Done"]) && !bar.Hint.Text.Contains(SpokenMeetingWire.Reply)))
            {
                if (bar.Ready || bar.Confirm.IsVisible)
                    throw new InvalidDataException($"Unexpected manual step, owner {bar.FocusOwner()}, active {bar.IsActive}");
                await Task.Delay(40, stop.Token);
            }
            if (session.IsCompleted) await session;
            if (!early || seen != 2 || verified != 2 || wire.Captions != 9 || wire.Images < 2 || !wire.Outcomes.SequenceEqual(["Done"]) ||
                !bar.Hint.Text.Contains(SpokenMeetingWire.Reply) || !bar.LivePanel.IsVisible)
                throw new InvalidDataException("Meeting was not completed and acknowledged");
            await Task.Delay(950, stop.Token);
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        if (bar.LivePanel.IsVisible || !bar.EntryPanel.IsVisible || bar.Voice.IsChecked != false)
            throw new InvalidOperationException("Voice did not return to text");
        Mark("returned to text");
        return audioStart;
    }

    static async Task PreviewMeeting(DesktopBar bar, DesktopTarget target, int x, int y)
    {
        // Preview is a separate, explicitly approved command. The recorded
        // utterance requests only the field and checkbox edits.
        foreach (char c in "点击 预览")
        {
            bar.Command.AppendText(c.ToString());
            bar.Command.CaretIndex = bar.Command.Text.Length;
            await Task.Delay(100);
        }
        await Task.Delay(150);
        await bar.PreviewAsync();
        Mark("preview button highlighted");
        await Task.Delay(620);
        if (!bar.Ready || !bar.Confirm.IsVisible || !bar.IsActive ||
            bar.CurrentCommand is not { Action: DesktopAction.Click, Value: "预览" })
            throw new InvalidOperationException("Missing button confirmation");
        var center = bar.Confirm.PointToScreen(new Point(bar.Confirm.ActualWidth / 2, bar.Confirm.ActualHeight / 2));
        await FloatingTests.ClickAt(Environment.ProcessId, (int)center.X, (int)center.Y);
        Mark("confirmed preview button");
        await Task.Delay(200);
        await FloatingTests.MoveTo(target.Pid, x, y);
        await Task.Delay(240);
        var displayed = await Task.Run(() =>
        {
            if (!target.Visible) return false;
            var root = AutomationElement.FromHandle(target.Handle);
            AutomationElement? Find(string id) => root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            return root.Current.ProcessId == target.Pid && Find("TitleLine")?.Current.Name == "项目复盘" &&
                Find("Details")?.Current.IsOffscreen == false;
        });
        if (!displayed) throw new InvalidDataException("Practice preview did not show both changes");
        Mark("meeting preview visible");
    }
}

// Synthetic server events only. Each transcript is a complete prefix of
// the pinned recording, timed to the end of the corresponding spoken words.
sealed class SpokenMeetingWire : IRealtimeWire
{
    internal const string Reply = "「项目复盘」已填好，也勾选了「显示议程」。";
    const string Transcript = "会议主题输入项目复盘，然后勾选显示议程。";
    readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    internal SpokenMeetingWire() => Emit(new { type = "session.created" });
    void Emit(object value) => queue.Writer.TryWrite(JsonSerializer.Serialize(value));
    public Task<string> ReceiveAsync(CancellationToken token) => queue.Reader.ReadAsync(token).AsTask();

    internal void Advance(int ms)
    {
        var prefix = ms switch
        {
            440 => 2, 880 => 4, 1200 => 6, 1560 => 8, 2040 => 11,
            2520 => 13, 2920 => 15, 3280 => 17, 3720 => 19, _ => 0
        };
        if (prefix != 0) Emit(new { type = "conversation.item.input_audio_transcription.delta",
            item_id = "meeting", text = Transcript[..prefix], stash = "" });
        if (ms == 200) Emit(new { type = "input_audio_buffer.speech_started", item_id = "meeting" });
        if (ms == 3960)
        {
            Emit(new { type = "conversation.item.input_audio_transcription.completed", item_id = "meeting", transcript = Transcript });
            Emit(new { type = "input_audio_buffer.speech_stopped", item_id = "meeting" });
        }
        if (ms == 4320)
        {
            Emit(new { type = "input_audio_buffer.committed", item_id = "meeting" });
            Emit(new { type = "response.created", response = new { id = "plan" } });
        }
        if (ms == 4640)
        {
            const string args = """{"steps":[{"action":"type","value":"项目复盘","target":"会议主题"},{"action":"check","value":"显示议程"}]}""";
            Emit(new { type = "response.function_call_arguments.done", response_id = "plan", call_id = "edit", name = "propose_steps", arguments = args });
            var call = new { type = "function_call", status = "completed", name = "propose_steps", arguments = args, call_id = "edit" };
            Emit(new { type = "response.done", response = new { id = "plan", status = "completed", output = new[] { call } } });
        }
    }

    public Task SendAsync(string json, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(json);
        switch (doc.RootElement.GetProperty("type").GetString())
        {
            case "session.update": Emit(new { type = "session.updated" }); break;
            case "response.create":
                Emit(new { type = "response.created", response = new { id = "summary" } });
                var answer = new { type = "message", content = new[] { new { type = "text", text = Reply } } };
                Emit(new { type = "response.done", response = new { id = "summary", status = "completed", output = new[] { answer } } });
                break;
        }
        return Task.CompletedTask;
    }
}
