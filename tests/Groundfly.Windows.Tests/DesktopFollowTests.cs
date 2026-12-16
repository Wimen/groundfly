using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;
using SkiaSharp;

// Hosted offline only. Two real processes remain open in identical bounds.
// Neither the desktop nor microphone data leaves this test process.
internal static class DesktopFollowTests
{
    static Process Launch(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            start.Environment.Remove(key);
        return Process.Start(start)!;
    }

    static async Task<DesktopTarget> WaitForWindow(Process child)
    {
        for (int i = 0; i < 150 && !child.HasExited; i++)
        {
            child.Refresh();
            if (child.MainWindowHandle != 0)
            {
                var target = new DesktopTarget(child.MainWindowHandle);
                if (target.Pid != child.Id) break;
                await Task.Delay(300);
                return target;
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException("Missing independent test application");
    }

    static string Read(DesktopTarget target)
    {
        if (!target.Visible) throw new InvalidOperationException("Target disappeared");
        var root = AutomationElement.FromHandle(target.Handle);
        var field = root.FindFirst(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)));
        if (field == null || field.Current.ProcessId != target.Pid || field.Current.IsPassword)
            throw new InvalidOperationException("Invalid test field");
        if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var text)) return ((ValuePattern)text).Current.Value;
        return ((TextPattern)field.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(64).TrimEnd();
    }

    internal static async Task Run()
    {
        if (!DayRecorder.Allowed) return;
        using var practice = Launch(Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"), "--practice");
        try
        {
            var meeting = await WaitForWindow(practice);
            using var fresh = Launch(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
            try
            {
                var note = await WaitForWindow(fresh);
                var area = meeting.Frame;
                if (!Native.SetWindowPos(note.Handle, 0, (int)area.Left, (int)area.Top,
                    (int)area.Width, (int)area.Height, 0x10)) throw new InvalidOperationException("Notepad positioning failed");
                Native.SetForegroundWindow(note.Handle);
                await Task.Delay(300);
                if (note.Pid == meeting.Pid || note.Frame != area || Native.GetForegroundWindow() != note.Handle ||
                    !await Task.Run(() => Read(note) == "" && Read(meeting) == ""))
                    throw new InvalidOperationException("Expected two empty editors at identical coordinates");
                var bar = new DesktopBar(DesktopTarget.ForDesktop(note.Handle));
                try
                {
                    bar.Show();
                    bar.Activate();
                    await Task.Delay(300);
                    await Follow(bar, note, meeting);
                }
                finally { if (bar.IsVisible) bar.Close(); }
            }
            finally { if (!fresh.HasExited) fresh.Kill(); }
        }
        finally { if (!practice.HasExited) practice.Kill(); }
    }

    static async Task Follow(DesktopBar bar, DesktopTarget note, DesktopTarget meeting)
    {
        if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Cannot exclude the assistant");
        var frame = await Task.Run(DesktopScreen.Capture);
        var replay = new Replay();
        var previews = new List<nint>();
        var edits = new List<(nint Window, Outcome Result)>();
        int revoked = 0;
        bool sawNotepad = false, sawMeeting = false;
        bar.PreviewRevoked += () => revoked++;
        var wire = new SessionWire(replay, _ => { })
        {
            ImageSent = jpeg =>
            {
                // The right-hand light blue preview card exists only in the
                // meeting app. Inspect transmitted JPEG pixels, not capture counts.
                using var image = SKBitmap.Decode(jpeg) ?? throw new InvalidDataException("Invalid follow frame");
                int blue = 0;
                var area = meeting.Frame;
                for (int i = 0; i < 10; i++)
                for (int j = 0; j < 10; j++)
                {
                    int x = (int)((area.X + area.Width * (.67 + .017 * i) - frame.Bounds.Left) / frame.Bounds.Width * image.Width);
                    int y = (int)((area.Y + area.Height * (.36 + .018 * j) - frame.Bounds.Top) / frame.Bounds.Height * image.Height);
                    var rgb = image.GetPixel(x, y);
                    if (rgb.Red > 205 && rgb.Blue > rgb.Red + 10) blue++;
                }
                if (bar.CurrentTarget.Handle == note.Handle && blue < 5) sawNotepad = true;
                if (bar.CurrentTarget.Handle == meeting.Handle && blue >= 40) sawMeeting = true;
            }
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var session = bar.RunDesktopSessionAsync(wire, replay.Audio(), frame, false, stop.Token,
            _ => previews.Add(bar.CurrentTarget.Handle), result => edits.Add((bar.CurrentTarget.Handle, result.Outcome)),
            subtitles: true);
        async Task Wait(Func<bool> done, string stage)
        {
            var clock = Stopwatch.StartNew();
            while (!session.IsCompleted && !done() && clock.ElapsedMilliseconds < 5500) await Task.Delay(20);
            if (session.IsCompleted) await session;
            if (!done() || !bar.IsVisible || !bar.Following || session.IsCompleted)
                throw new InvalidOperationException($"Desktop follow failed at {stage}");
        }
        try
        {
            await Wait(() => sawNotepad, "Notepad frame");
            replay.Start(0);
            await Wait(() => bar.Ready && bar.Confirm.IsVisible, "first approval");
            if (bar.CurrentCommand?.Value != "项目复盘" || !previews.SequenceEqual([note.Handle]))
                throw new InvalidOperationException("Unexpected first proposal");
            var clock = Stopwatch.StartNew();
            Native.SetForegroundWindow(meeting.Handle);
            await Wait(() => Native.GetForegroundWindow() == meeting.Handle && bar.CurrentTarget.Handle == meeting.Handle &&
                !bar.Ready && !bar.Highlighted && revoked == 1, "automatic withdrawal");
            Console.WriteLine($"Desktop switch withdrew the old preview in {clock.ElapsedMilliseconds} ms");
            await Wait(() => wire.Outcomes.SequenceEqual(["Stopped"]) && sawMeeting, "new app frame and stopped receipt");
            if (note.Frame != meeting.Frame || !await Task.Run(() => Read(note) == "" && Read(meeting) == ""))
                throw new InvalidOperationException("App switch changed an editor");
            replay.Start(1);
            await Wait(() => bar.ShowingCue && bar.CurrentCommand?.Value == "会议主题", "fresh read-only cue");
            replay.LatePacket();
            await Wait(() => wire.Responses >= 2, "delayed response");
            if (bar.Ready || !bar.ShowingCue || bar.CurrentCommand?.Value != "会议主题" || previews.Count != 1 || edits.Count != 0)
                throw new InvalidOperationException("Late reply replaced a read-only cue");
            await Wait(() => bar.Ready && bar.Confirm.IsVisible && bar.CurrentCommand?.Value == "测试会议", "new approval");
            if (!previews.SequenceEqual([note.Handle, meeting.Handle]) || revoked != 1 || edits.Count != 0 ||
                !await Task.Run(() => Read(note) == "" && Read(meeting) == ""))
                throw new InvalidOperationException("Proposal crossed between applications");
            bar.Activate();
            await Wait(() => bar.IsActive && bar.Ready, "confirmation focus");
            await bar.ConfirmAsync();
            await Wait(() => wire.Outcomes.SequenceEqual(["Stopped", "Done"]), "result receipts");
            if (replay.Configurations != 1 || !edits.SequenceEqual([(meeting.Handle, Outcome.Done)]) ||
                !await Task.Run(() => Read(note) == "" && Read(meeting) == "测试会议"))
                throw new InvalidOperationException("Desktop follow readback failed");
            Console.WriteLine("PASS / one offline desktop stream, two foreground apps, late reply ignored, only new title written");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    // Replay two pinned speech fixtures, with test-only Qwen events. There
    // is no network transport, API key or capture persistence on this path.
    sealed class Replay : IRealtimeWire
    {
        readonly Channel<string> events = Channel.CreateUnbounded<string>();
        int next = -1;
        internal int Configurations { get; private set; }
        internal Replay() => Emit(new { type = "session.created" });
        void Emit(object message) => events.Writer.TryWrite(JsonSerializer.Serialize(message));
        internal void Start(int index) => next = index;

        internal async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct = default)
        {
            const int block = 1280;
            var quiet = new byte[block];
            for (int i = 0; i < 2; i++)
            {
                var pcm = Program.FollowSpeech(i);
                while (next != i) { yield return quiet; await Task.Delay(40, ct); }
                var item_id = $"input-{i}";
                for (int offset = 0; offset < pcm.Length; offset += block)
                {
                    if (offset == 4 * block) Emit(new { type = "input_audio_buffer.speech_started", item_id });
                    if (i == 1 && offset == 18 * block)
                        Emit(new { type = "conversation.item.input_audio_transcription.delta", item_id, text = "在会议主题里输入", stash = "" });
                    var part = new byte[block];
                    Array.Copy(pcm, offset, part, 0, Math.Min(block, pcm.Length - offset));
                    yield return part;
                    await Task.Delay(40, ct);
                }
                Emit(new { type = "input_audio_buffer.speech_stopped", item_id });
                Emit(new { type = "input_audio_buffer.committed", item_id });
                Emit(new { type = "response.created", response = new { id = $"reply-{i}" } });
                Proposal(i);
            }
            while (true) { yield return quiet; await Task.Delay(40, ct); }
        }

        internal void LatePacket()
        {
            Emit(new { type = "conversation.item.input_audio_transcription.delta", item_id = "input-0", text = "勾选显示议程", stash = "" });
            Proposal(0);
        }

        void Proposal(int i)
        {
            string id = $"reply-{i}", call_id = $"change-{i}", name = "propose_steps";
            string arguments = i == 0 ? """{"steps":[{"action":"type","value":"项目复盘"}]}""" :
                """{"steps":[{"action":"type","target":"会议主题","value":"测试会议"}]}""";
            Emit(new { type = "response.function_call_arguments.done", response_id = id, call_id, name, arguments });
            var call = new { type = "function_call", status = "completed", call_id, name, arguments };
            Emit(new { type = "response.done", response = new { id, status = "completed", output = new[] { call } } });
        }

        public Task SendAsync(string json, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var packet = JsonDocument.Parse(json);
            switch (packet.RootElement.GetProperty("type").GetString())
            {
                case "session.update":
                    Configurations++;
                    Emit(new { type = "session.updated" });
                    break;
                case "response.create":
                    Emit(new { type = "response.created", response = new { id = "summary" } });
                    Emit(new { type = "response.done", response = new { id = "summary", status = "completed", output = Array.Empty<object>() } });
                    break;
            }
            return Task.CompletedTask;
        }

        public Task<string> ReceiveAsync(CancellationToken ct) => events.Reader.ReadAsync(ct).AsTask();
    }
}

static partial class Program
{
    internal static byte[] FollowSpeech(int index) => index == 0 ?
        LoadFixture("initial-title.wav", "0AE9A1ED5CFF21E1E748C540765C775BDDD8C27DA978F6BBF76349C2176E39C3") :
        LoadFixture("revised-title.wav", "DB40AFAEFC90B9E2C7F3E0FA0FE7D2FE812DED9374589652B488089520D3F536");
}
