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
internal static partial class DesktopFollowTests
{
    static Process Launch(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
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

    // A visible WPF bar can be active on this thread while another process
    // still owns the native foreground. Establish the same user gesture as
    // opening the bar or looking at a pending review on the hosted desktop.
    static async Task FocusTestBar(DesktopBar bar)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(bar).Handle;
        if (Native.GetForegroundWindow() != handle)
        {
            var label = bar.LivePanel.IsVisible ? (FrameworkElement)bar.LiveState : bar.Command;
            if (!label.IsVisible || label.ActualWidth < 10 || label.ActualHeight < 8)
                throw new InvalidOperationException("No visible focus target on the test bar");
            var center = label.PointToScreen(new Point(label.ActualWidth/2,label.ActualHeight/2));
            await FloatingTests.ClickAt(Environment.ProcessId,(int)center.X,(int)center.Y);
            await Task.Delay(100);
        }
        if (!bar.IsActive || Native.GetForegroundWindow() != handle)
            throw new InvalidOperationException($"Test bar did not receive keyboard focus ({bar.FocusOwner()})");
    }

    internal static async Task Run()
    {
        if (!DayRecorder.Allowed)
        {
            Console.WriteLine("SKIP / cross-application input requires a hosted Windows desktop");
            return;
        }
        await SameWindowIntervention();
        using var practice = Launch(Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"), "--practice");
        try
        {
            var meeting = await WaitForWindow(practice);
            await TaskAsideOverlay(meeting);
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
                    await FocusTestBar(bar);
                    await Follow(bar, note, meeting);
                    await SkipDelayedInForeground(bar,note,meeting);
                    await DirectInForeground(bar,note,meeting);
                    // The first check deliberately uses matching window bounds.
                    // Now force a difference so a callback retaining the first
                    // app cannot pass the later foreground geometry check.
                    if (!Native.SetWindowPos(note.Handle,0,(int)area.Left,(int)area.Top,
                        (int)area.Width-76,(int)area.Height-50,0x14))
                        throw new InvalidOperationException("Cannot resize the original editor");
                    await Task.Delay(180);
                    if (note.Frame==meeting.Frame || note.Frame.IsEmpty || meeting.Frame.IsEmpty)
                        throw new InvalidOperationException("Expected different window bounds before switching");
                    await SwitchFromForeground(bar,note,meeting);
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
        var changes = new List<IntentProgress>();
        var evidence = new List<ActionEvidence>();
        bar.IntentChanged += changes.Add;
        var edits = new List<(nint Window, Outcome Result)>();
        int revoked = 0, switches = 0;
        bar.DispatchStarted += match =>
        {
            if (match.Destination != null) Interlocked.Increment(ref switches);
        };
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
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var timings = new System.Collections.Concurrent.ConcurrentQueue<FrameTiming>();
        var session = bar.RunDesktopSessionAsync(wire, replay.Audio(), frame, false, stop.Token,
            match =>
            {
                previews.Add(bar.CurrentTarget.Handle);
                evidence.Add(match.Evidence ?? throw new InvalidOperationException("Missing frame at preview"));
            }, result => edits.Add((bar.CurrentTarget.Handle, result.Outcome)),
            subtitles: true,frameSent:timings.Enqueue);
        async Task Wait(Func<bool> done, string stage)
        {
            var clock = Stopwatch.StartNew();
            while (!session.IsCompleted && !done() && clock.ElapsedMilliseconds < 8000) await Task.Delay(20);
            if (session.IsCompleted) await session;
            if (!done() || !bar.IsVisible || !bar.Following || session.IsCompleted)
                throw new InvalidOperationException($"Desktop follow failed at {stage}");
        }
        try
        {
            await Wait(() => sawNotepad, "Notepad frame");
            if (bar.TargetAtSpeechStart(0) != null || bar.TargetAtSpeechStart(0) != null ||
                bar.TargetAtSpeechStart(meeting.Handle) != null ||
                bar.TargetAtSpeechStart(note.Handle) != bar.CurrentTarget ||
                bar.TargetAtSpeechStart(Native.GetForegroundWindow()) != bar.CurrentTarget)
                throw new InvalidOperationException("Missing or changed foreground accepted for a new utterance");
            Console.WriteLine("PASS / unresolved foreground twice cannot inherit an old speech target");
            replay.Start(0);
            await Wait(() => bar.Ready && bar.Confirm.IsVisible, "first approval");
            if (bar.CurrentCommand?.Value != "项目复盘" || !previews.SequenceEqual([note.Handle]))
                throw new InvalidOperationException("Unexpected first proposal");
            var clock = Stopwatch.StartNew();
            if (!Native.SetForegroundWindow(meeting.Handle))
                throw new InvalidOperationException($"Windows declined the test switch ({bar.FocusOwner()})");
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
            await FocusTestBar(bar);
            await Wait(() => bar.IsActive && bar.Ready, "confirmation focus");
            await bar.ConfirmAsync();
            await Wait(() => wire.Outcomes.SequenceEqual(["Stopped", "Done"]), "result receipts");
            if (replay.Configurations != 1 || !edits.SequenceEqual([(meeting.Handle, Outcome.Done)]) ||
                !await Task.Run(() => Read(note) == "" && Read(meeting) == "测试会议"))
                throw new InvalidOperationException("Desktop follow readback failed");
            Console.WriteLine("PASS / one offline desktop stream, two foreground apps, late reply ignored, only new title written");
            bar.Activate();
            await Wait(() => bar.IsActive && !bar.CanSkip, "foreground before an explicit app request");
            var pick = new DesktopCommand(DesktopAction.Switch, "记事本");
            if (await bar.ExecutePlanAsync(new([pick]), true, stop.Token, guidance: true) != Outcome.Rejected ||
                bar.Ready || bar.CurrentTarget.Handle != meeting.Handle)
                throw new InvalidOperationException("Guidance incorrectly switched apps");

            // Both attempts enter through the wire. A canceled turn must not
            // switch on its own or authorize the same destination next time.
            async Task RequestSwitch(int turn)
            {
                await Wait(() => bar.CurrentViewSent, "new view before spoken switch");
                replay.Start(turn);
                await Wait(() => bar.CanSkip && bar.Ready && bar.Confirm.IsVisible &&
                    bar.CurrentMatch?.Destination?.Handle == note.Handle, "a named switch still needs consent");
                if (bar.CurrentCommand != pick || bar.CurrentTarget.Handle != meeting.Handle ||
                    Native.GetForegroundWindow() == note.Handle || !bar.IsActive || switches != 0 || edits.Count != 1 ||
                    previews.Count != turn + 1 || previews[^1] != meeting.Handle)
                    throw new InvalidOperationException("Premature switch or wrong preview");
            }
            await RequestSwitch(2);
            bar.CancelLivePlan(); // F8 handler
            await bar.ConfirmAsync(); // A queued confirmation cannot resurrect the canceled turn.
            await Wait(() => wire.Outcomes.SequenceEqual(["Stopped", "Done", "Stopped"]) &&
                !bar.CanSkip && !bar.Ready && bar.CurrentMatch == null, "canceled switch receipt");
            if (switches != 0 || revoked != 2 || bar.CurrentTarget.Handle != meeting.Handle || !bar.IsActive)
                throw new InvalidOperationException("Canceled switch changed the foreground");

            await RequestSwitch(3);
            sawNotepad = false;
            int framesBefore = wire.Images;
            await bar.ConfirmAsync();
            await Wait(() => wire.Outcomes.SequenceEqual(["Stopped", "Done", "Stopped", "Done"]) &&
                Native.GetForegroundWindow() == note.Handle && bar.CurrentTarget.Handle == note.Handle &&
                !bar.Ready && wire.Images > framesBefore && sawNotepad && timings.Count > framesBefore, "verified switch receipt and fresh Notepad frame");
            bar.IntentChanged -= changes.Add;
            var turns = changes.GroupBy(c=>c.Id).ToArray();
            if (turns.Length != 4 || evidence.Count != 4 || turns.Any(t=>t.First().Stage != IntentStage.Begin) ||
                turns[0].Last().Stage != IntentStage.Cancelled || turns[1].Last().Stage != IntentStage.Completed ||
                turns[2].Last().Stage != IntentStage.Cancelled || turns[3].Last().Stage != IntentStage.Completed ||
                !turns[1].Any(e=>e.Stage == IntentStage.Delta) ||
                evidence.Where((e,i)=>e.IntentId!=turns[i].Key || e.Step!=1 || e.Frame.Sequence<1 ||
                    e.Frame.CaptureStarted>e.Frame.Sent || e.Frame.Sent>e.LocatedAt || e.Frame.Revision!=e.LocalRevision ||
                    e.Frame!=turns[i].Single(x=>x.Stage == IntentStage.Ready).Frame).Any())
                throw new InvalidOperationException("A partial instruction, cancellation or stale frame entered a later turn");
            Console.WriteLine("PASS / every desktop preview keeps its utterance and delivered frame through cancellation and re-observation");
            var measured = timings.ToArray();
            if (measured.Where((f,i) => f.Sequence != i+1 || f.Age <= TimeSpan.Zero ||
                i > 0 && measured[i-1].SendCompleted > f.CaptureStarted).Any())
                throw new InvalidOperationException("Missing or out of order desktop frame timing");
            Console.WriteLine($"PASS / {measured.Length} sequential desktop frames, last local capture to send {measured[^1].Age.TotalMilliseconds:F1} ms");
            if (replay.Configurations != 1 || switches != 1 || revoked != 2 ||
                !replay.Receipts.SequenceEqual(["change-0", "change-1", "change-2", "change-3"]) ||
                !edits.SequenceEqual([(meeting.Handle, Outcome.Done), (note.Handle, Outcome.Done)]) ||
                !await Task.Run(() => Read(note) == "" && Read(meeting) == "测试会议"))
                throw new InvalidOperationException("Switch crossed into another action or turn");
            Console.WriteLine("PASS / one replay session, canceled switch, new approval, verified Notepad foreground and fresh pixels");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    // A new preview-mode session after a switch. The bar stays visible
    // without taking the keyboard away from Notepad. This exercises the
    // production prompt -> direct edit -> readback path with a scripted wire.
    static async Task DirectInForeground(DesktopBar bar, DesktopTarget note, DesktopTarget meeting)
    {
        if (!bar.IsVisible || Native.GetForegroundWindow()!=note.Handle || bar.CurrentTarget.Handle!=note.Handle ||
            !DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Expected Notepad in front after switching");
        var frame = await Task.Run(DesktopScreen.Capture);
        var replay = new Replay();
        var wire = new SessionWire(replay,_=>{});
        // The previous replay ended with F8. Wait for this session's first
        // *published* frame, not the earlier callback inside its wire write.
        // Feed PCM through the production worker queue so painting the bar or
        // sampling the desktop cannot stretch the synthetic speech on WPF.
        int prompts=0, previews=0, writes=0, claims=0;
        void Prompt(DesktopMatch _) => prompts++;
        void Claim(DesktopMatch _) => Interlocked.Increment(ref claims);
        bar.ConfirmationAvailable += Prompt;
        bar.DispatchStarted += Claim;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = Stopwatch.StartNew();
        long started = -1;
        var session = bar.RunDesktopSessionAsync(wire,new FixtureMic(replay),frame,true,stop.Token,match =>
        {
            if (match.Command is not { Action: DesktopAction.Fill, Value:"项目复盘" } ||
                match.Method is not (Mechanism.Fill or Mechanism.StandardEdit) ||
                Native.GetForegroundWindow()!=note.Handle || bar.CurrentTarget.Handle!=note.Handle)
                throw new InvalidOperationException("Unexpected request in direct voice replay");
            previews++;
        }, result=> { if (result.Outcome==Outcome.Done) writes++; });

        string Progress() => $"elapsed {clock.ElapsedMilliseconds} ms, speech start {started} ms, " +
            $"frames {wire.Images}, current {bar.CurrentViewSent}, starts {wire.SpeechStarts}, " +
            $"commits {wire.SpeechCommits}, replies {wire.Responses}, previews {previews}, " +
            $"prompts {prompts}, claims {claims}, writes {writes}, receipts {wire.Receipts}, focus {bar.FocusOwner()}";
        try
        {
            while (!session.IsCompleted && (wire.Images == 0 || !bar.CurrentViewSent))
                await Task.Delay(20,stop.Token);
            if (session.IsCompleted) await session;
            stop.Token.ThrowIfCancellationRequested();
            if (new FrameworkElement[] { bar.Capsule, bar.LiveState, bar.Voice, bar.SharingNotice,
                bar.Orb, bar.TaskMic, bar.TaskTitle, bar.StopTaskButton }.Any(System.Windows.Controls.ToolTipService.GetIsEnabled))
                throw new InvalidOperationException("A popup could obscure the shared desktop during the preview");
            if (session.IsCompleted || !bar.Following || bar.CanSkip || wire.Images==0 ||
                Native.GetForegroundWindow()!=note.Handle || bar.CurrentTarget.Handle!=note.Handle)
                throw new InvalidOperationException($"Direct input was not ready, {Progress()}");

            // Keep the edit deadline separate from the initial desktop capture.
            // One invitation, no replay after an ambiguous or failed receipt.
            stop.CancelAfter(TimeSpan.FromSeconds(11));
            started = clock.ElapsedMilliseconds;
            replay.Start(0);
            while (!session.IsCompleted && wire.Outcomes.Count==0)
            {
                if (bar.Ready || prompts>0 || Native.GetForegroundWindow()!=note.Handle)
                    throw new InvalidOperationException($"Direct input lost focus or prompted, {Progress()}");
                await Task.Delay(20,stop.Token);
            }
            if (session.IsCompleted) await session;
            if (session.IsCompleted || prompts!=0 || previews!=1 || writes!=1 || claims!=1 ||
                replay.Configurations!=1 || wire.SpeechStarts!=1 || wire.SpeechCommits!=1 ||
                !replay.Receipts.SequenceEqual(["change-0"]) || !wire.Outcomes.SequenceEqual(["Done"]) ||
                Native.GetForegroundWindow()!=note.Handle ||
                !await Task.Run(()=>Read(note)=="项目复盘" && Read(meeting)=="测试会议").WaitAsync(stop.Token))
                throw new InvalidOperationException($"Direct input verification failed, {Progress()}");
            Console.WriteLine($"PASS / spoken replay after app switch, one automatic edit, no prompts, Notepad retained keyboard focus, {Progress()}");
        }
        catch (OperationCanceledException error) when (stop.IsCancellationRequested)
        {
            throw new TimeoutException($"Direct voice replay deadline, {Progress()}", error);
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            bar.DispatchStarted -= Claim;
            bar.ConfirmationAvailable -= Prompt;
        }
        if (!System.Windows.Controls.ToolTipService.GetIsEnabled(bar.LiveState))
            throw new InvalidOperationException("The reusable bar did not restore tips after sharing ended");
    }

    // Simulate the user returning to the meeting, then speaking twice while
    // the real app owns the keyboard. Never activate the bar for either turn.
    static async Task SwitchFromForeground(DesktopBar bar, DesktopTarget note, DesktopTarget meeting)
    {
        if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Cannot exclude assistant");
        var frame = await Task.Run(DesktopScreen.Capture);
        var replay = new Replay(firstTurn:2);
        var wire = new SessionWire(replay,_=>{});
        int prompts=0, previews=0, claims=0;
        var receipts = new List<Applied>();
        bar.ConfirmationAvailable += _ => prompts++;
        bar.DispatchStarted += _ => Interlocked.Increment(ref claims);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var session = bar.RunDesktopSessionAsync(wire,replay.Audio(),frame,true,stop.Token,match =>
        {
            if (match.Destination?.Handle != note.Handle || match.Scope?.Handle != meeting.Handle ||
                Native.GetForegroundWindow() != meeting.Handle || bar.IsActive || bar.Ready)
                throw new InvalidOperationException("Voice switch did not retain the speaking application");
            previews++;
        }, receipts.Add);
        async Task Wait(Func<bool> done, string stage)
        {
            var clock = Stopwatch.StartNew();
            while (!session.IsCompleted && !done() && !bar.Ready && prompts == 0 &&
                clock.ElapsedMilliseconds < 5000) await Task.Delay(20);
            if (session.IsCompleted) await session;
            if (!done() || !bar.Following || bar.IsActive || bar.Ready || prompts != 0 || session.IsCompleted)
                throw new InvalidOperationException($"Automatic switch failed at {stage}, previews {previews}, prompts {prompts}, claims {claims}");
        }
        try
        {
            await Wait(() => wire.Images > 0, "starting");
            // The resized editor leaves the right edge of the test form
            // visible. Click the margin as a user would before speaking.
            var area = meeting.Frame;
            var edge = new Point(area.Right - 24, area.Top + area.Height/2);
            if (note.Frame.Contains(edge)) throw new InvalidOperationException("Test form is covered");
            await FloatingTests.ClickAt(meeting.Pid,(int)edge.X,(int)edge.Y);
            await Wait(() => bar.CurrentTarget.Handle == meeting.Handle &&
                Native.GetForegroundWindow() == meeting.Handle && bar.CurrentViewSent, "meeting focus and fresh image");
            replay.Start(2);
            await Wait(() => previews == 1 && bar.CanSkip, "cancelable preview");
            bar.CancelLivePlan();
            await Wait(() => wire.Outcomes.SequenceEqual(["Stopped"]) && !bar.CanSkip, "stopped receipt");
            if (claims != 0 || receipts.Count != 0 || Native.GetForegroundWindow() != meeting.Handle)
                throw new InvalidOperationException("Canceled automatic switch changed focus");

            await Wait(() => bar.CurrentViewSent, "new view after F8");
            replay.Start(3);
            await Wait(() => wire.Outcomes.Count == 2, "verified destination or explicit Windows refusal");
            if (previews != 2 || claims != 1 || receipts.Count != 1 || replay.Configurations != 1 ||
                !replay.Receipts.SequenceEqual(["change-2","change-3"]) ||
                wire.Outcomes[1] != receipts[0].Outcome.ToString())
                throw new InvalidOperationException($"Switch crossed turns (previews {previews}, claims {claims}, receipts {receipts.Count}, configurations {replay.Configurations}, outcomes {string.Join(",",wire.Outcomes)})");
            if (!await Task.Run(() => Read(note) == "项目复盘" && Read(meeting) == "测试会议"))
                throw new InvalidOperationException("Switch changed the contents of an editor");
            if (receipts[0].Outcome == Outcome.Unverified && receipts[0].Message.Contains("任务栏") &&
                bar.Hint.Text == receipts[0].Message && bar.CurrentTarget.Handle == meeting.Handle &&
                Native.GetForegroundWindow() == meeting.Handle)
            {
                Console.WriteLine("SKIP / Windows refused foreground transfer; verified one request and manual taskbar recovery hint");
                return;
            }
            if (receipts[0].Outcome != Outcome.Done || bar.CurrentTarget.Handle != note.Handle ||
                Native.GetForegroundWindow() != note.Handle)
                throw new InvalidOperationException("Automatic switch failed to verify actual foreground");
            Console.WriteLine("PASS / different window bounds, meeting held focus during spoken replay, F8 stopped one turn, then a single switch to Notepad without bar focus");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    // Two pinned speech fixtures, then two switch turns with simulated Qwen
    // transcript and tool events over silent PCM. No network or speech recognition.
    sealed class Replay : IRealtimeWire
    {
        readonly Channel<string> events = Channel.CreateUnbounded<string>();
        volatile int next = -1;
        internal Task? BeforeFirstProposal { get; init; }
        internal Task? DelayThirdStart { get; init; }
        internal int Configurations { get; private set; }
        internal List<string> Receipts { get; } = [];
        readonly int firstTurn;
        internal Replay(int firstTurn = 0)
        {
            this.firstTurn = firstTurn;
            Emit(new { type = "session.created" });
        }
        void Emit(object message) => events.Writer.TryWrite(JsonSerializer.Serialize(message));
        internal void Start(int index) => next = index;

        internal async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct = default)
        {
            const int block = 1280;
            var quiet = new byte[block];
            for (int i = firstTurn; i < 4; i++)
            {
                bool late = i == 2 && DelayThirdStart != null;
                var pcm = late ? Program.FollowSpeech(0) : i < 2 ? Program.FollowSpeech(i) : new byte[block * 15];
                while (next != i) { yield return quiet; await Task.Delay(40, ct); }
                var item_id = $"input-{i}";
                for (int offset = 0; offset < pcm.Length; offset += block)
                {
                    if (offset == (late ? 16 : 4) * block)
                    {
                        if (late) await DelayThirdStart!.WaitAsync(ct);
                        Emit(new { type = "input_audio_buffer.speech_started", item_id });
                    }
                    if (i == 1 && offset == 18 * block)
                        Emit(new { type = "conversation.item.input_audio_transcription.delta", item_id, text = "在会议主题里输入", stash = "" });
                    var part = new byte[block];
                    Array.Copy(pcm, offset, part, 0, Math.Min(block, pcm.Length - offset));
                    yield return part;
                    await Task.Delay(40, ct);
                }
                if (i >= 2)
                    Emit(new { type = "conversation.item.input_audio_transcription.completed", item_id, transcript = "切换到记事本" });
                Emit(new { type = "input_audio_buffer.speech_stopped", item_id });
                Emit(new { type = "input_audio_buffer.committed", item_id });
                if (i == 0 && BeforeFirstProposal != null) await BeforeFirstProposal.WaitAsync(ct);
                Emit(new { type = "response.created", response = new { id = $"reply-{i}" } });
                Proposal(i);
            }
            while (true) { yield return quiet; await Task.Delay(40, ct); }
        }

        internal void DelayedEdit(int index, int audio_start_ms)
        {
            string item_id = $"late-{index}";
            Emit(new { type = "input_audio_buffer.speech_started", item_id, audio_start_ms });
            Emit(new { type = "input_audio_buffer.speech_stopped", item_id });
            Emit(new { type = "input_audio_buffer.committed", item_id });
            Emit(new { type = "response.created", response = new { id = $"reply-{index}" } });
            Proposal(index, editor:true);
        }

        internal void Overlap()
        {
            foreach (var item_id in new[] { "first", "second" })
            {
                Emit(new { type = "input_audio_buffer.speech_started", item_id });
                Emit(new { type = "input_audio_buffer.speech_stopped", item_id });
                Emit(new { type = "input_audio_buffer.committed", item_id });
            }
            Emit(new { type = "response.created", response = new { id = "reply-late" } });
        }

        internal void LatePacket()
        {
            Emit(new { type = "conversation.item.input_audio_transcription.delta", item_id = "input-0", text = "勾选显示议程", stash = "" });
            Proposal(0);
        }

        internal void BeginDrawing(int i)
        {
            var item_id = $"draw-{i}";
            Emit(new { type = "input_audio_buffer.speech_started", item_id });
        }

        internal void FinishDrawing(int i, string step)
        {
            var item_id = $"draw-{i}";
            Emit(new { type = "input_audio_buffer.speech_stopped", item_id });
            Emit(new { type = "input_audio_buffer.committed", item_id });
            Emit(new { type = "response.created", response = new { id = $"reply-{i}" } });
            Proposal(i,drawing:"{\"steps\":[" + step + "]}");
        }

        void Proposal(int i, bool editor = false, string? drawing = null)
        {
            string id = $"reply-{i}", call_id = $"change-{i}", name = "propose_steps";
            string arguments = drawing ?? (editor ? 0 : i) switch
            {
                0 => """{"steps":[{"action":"type","value":"项目复盘"}]}""",
                1 => """{"steps":[{"action":"type","target":"会议主题","value":"测试会议"}]}""",
                _ => """{"steps":[{"action":"switch","value":"记事本"}]}"""
            };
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
                case "conversation.item.create":
                    Receipts.Add(packet.RootElement.GetProperty("item").GetProperty("call_id").GetString()!);
                    break;
                case "response.create":
                    string id = $"summary-{Receipts.Count}";
                    Emit(new { type = "response.created", response = new { id } });
                    Emit(new { type = "response.done", response = new { id, status = "completed", output = Array.Empty<object>() } });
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
