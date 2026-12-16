using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    const string NoteText = "项目复盘";
    static string NotepadPath => Path.Combine(Environment.SystemDirectory,"notepad.exe");
    static Process? noteFixture;

    [DllImport("user32.dll", EntryPoint="FindWindowExW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern nint FindNoteEdit(nint parent, nint after, string cls, string? title);

    static bool NotepadJob(bool live)
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (Env("GITHUB_ACTIONS") != "true" || Env("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Env("GITHUB_REPOSITORY") != "Wimen/groundfly" || !string.IsNullOrEmpty(Env("MOSS_API_KEY"))) return false;
        if (live) return Env("GITHUB_WORKFLOW") == "Groundfly model comparison" && Env("GITHUB_REF") == "refs/heads/main" &&
            DashScopeOptions.UsableKey(Env("DASHSCOPE_API_KEY"));
        return Env("GITHUB_WORKFLOW") is "Windows validation" or "Groundfly model comparison" &&
            string.IsNullOrEmpty(Env("DASHSCOPE_API_KEY")) && !MeetingFilm.Requested;
    }

    // Only a classic EDIT in the process launched here. Never find a substitute
    // by title or attach to a broker, an existing editor or a restored document.
    static bool BlankNote(Process child, DesktopTarget target)
    {
        if (!ReferenceEquals(noteFixture,child) || child.HasExited || target.Desktop || !target.Visible ||
            child.Id != target.Pid || target.Handle != child.MainWindowHandle ||
            !string.Equals(child.MainModule?.FileName,NotepadPath,StringComparison.OrdinalIgnoreCase) ||
            !InputSurface.Available(target.Handle)) return false;
        var edit = FindNoteEdit(target.Handle,0,"Edit",null);
        return edit != 0 && FindNoteEdit(target.Handle,edit,"Edit",null) == 0 && ClassicEdit.Empty(target,edit);
    }

    internal static bool CanRecordNotepad(Process child, DesktopTarget target) =>
        NotepadJob(true) && MeetingFilm.Requested && BlankNote(child,target);

    static int SpokenNotepad(bool live, bool draft = false)
    {
        if (!NotepadJob(live)) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try
            {
                await RunNote(live,draft);
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                var reason = ex is PracticeFailure or BoardException ? ex.Message : MossTrial.Category(ex);
                Console.Error.WriteLine($"FAIL / spoken Notepad, {reason}, stage {phase}");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task RunNote(bool live, bool draft)
    {
        using var child = FreshNote();
        noteFixture = child;
        DesktopBar? bar = null;
        try
        {
            var target = await PlaceNote(child);
            var app = draft ? DesktopTarget.ForDesktop(target.Handle) : target;
            bar = new DesktopBar(app,MeetingFilm.Anchor(target));
            bar.Show();
            bar.Activate();
            await Task.Delay(300);
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = lookup.Token;
            var expected = await Task.Run(() => app.Locate(new(DesktopAction.Fill,NoteText),token),token).WaitAsync(token);
            var frame = await Task.Run(() => WindowFrame.Capture(target),token).WaitAsync(token);
            if (!bar.IsActive || !BlankNote(child,target)) throw new PracticeFailure("editor focus or value changed during setup");
            if (expected.Method is not (Mechanism.StandardEdit or Mechanism.Fill) || expected.Scope is not { } scope)
                throw new PracticeFailure("expected exactly one writable editor");
            if (!(draft ? frame.Scope?.Client == scope.Client && frame.IsClientCurrent(target) : frame.Matches(scope)) ||
                scope.Client.Top <= scope.Frame.Top)
                throw new PracticeFailure("unexpected editor client crop");
            if (!await Task.Run(() => NoteMatches(app,expected,""),token).WaitAsync(token))
                throw new PracticeFailure("editor not empty at first readback");
            if (draft) await DraftTurns(child,target,bar,expected,frame,live);
            else await NoteTurn(child,target,bar,expected,frame,FollowSpeech(0),live);
        }
        finally
        {
            noteFixture = null;
            if (bar?.IsVisible == true) bar.Close();
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
    }

    static Process FreshNote()
    {
        var existing = Process.GetProcessesByName("notepad");
        foreach (var p in existing) p.Dispose();
        if (existing.Length != 0 || !DesktopScreen.CanInteract()) throw new PracticeFailure("expected a fresh hosted desktop");
        var start = new ProcessStartInfo(NotepadPath) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
        start.Environment.Clear();
        foreach (var key in new[] { "SystemRoot","SystemDrive","WINDIR","TEMP","TMP","USERPROFILE","APPDATA","LOCALAPPDATA" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        return Process.Start(start) ?? throw new PracticeFailure("no editor");
    }

    static async Task<DesktopTarget> PlaceNote(Process child)
    {
        for (int i=0; i<100 && !child.HasExited && child.MainWindowHandle == 0; i++)
        {
            await Task.Delay(100);
            child.Refresh();
        }
        if (child.HasExited || child.MainWindowHandle == 0) throw new PracticeFailure("editor unavailable");
        var target = new DesktopTarget(child.MainWindowHandle);
        if (!BlankNote(child,target)) throw new PracticeFailure("expected a new blank system Notepad");
        var area = Native.WorkArea(target.Handle);
        int w = (int)Math.Min(900,area.Width-32), h = (int)Math.Min(520,area.Height-32);
        if (w < 600 || h < 360 || !Native.SetWindowPos(target.Handle,0,(int)(area.Left+(area.Width-w)/2),
            (int)(area.Top+(area.Height-h)/2),w,h,0x10)) throw new PracticeFailure("editor placement");
        await Task.Delay(250);
        return target;
    }

    static bool NoteMatches(DesktopTarget target, DesktopMatch expected, string text)
    {
        if (expected.Scope != ControlScope.Read(target)) throw new PracticeFailure("editor window moved");
        // Follow the unique native child back to its UIA element. A search
        // through all descendants may include unrelated document providers.
        var edit = FindNoteEdit(target.Handle,0,"Edit",null);
        if (edit == 0 || FindNoteEdit(target.Handle,edit,"Edit",null) != 0)
            throw new PracticeFailure("native editor changed");
        var field = AutomationElement.FromHandle(edit);
        var info = field.Current;
        if (info.ProcessId != target.Pid || info.IsPassword || info.IsOffscreen || !info.IsEnabled ||
            info.NativeWindowHandle != edit || info.BoundingRectangle != expected.Bounds ||
            !field.GetRuntimeId().SequenceEqual(expected.Id))
            throw new PracticeFailure("UI Automation identity changed");
        // WM_GETTEXTLENGTH is exact for an empty EDIT. Empty document
        // ranges in TextPattern can be null or carry a trailing line break.
        if (text.Length == 0) return ClassicEdit.Empty(target,edit);
        if (field.TryGetCurrentPattern(TextPattern.Pattern,out var doc))
            return ((TextPattern)doc).DocumentRange.GetText(64)?.TrimEnd('\r','\n').ReplaceLineEndings("\r\n") == text;
        return field.TryGetCurrentPattern(ValuePattern.Pattern,out var value) &&
            ((ValuePattern)value).Current.Value == text;
    }

    static async Task NoteTurn(Process child, DesktopTarget target, DesktopBar bar, DesktopMatch expected,
        WindowFrame frame, byte[] pcm, bool live)
    {
        long started = Stopwatch.GetTimestamp();
        Clock.Restart();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var limit = deadline.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit);
        using var client = live ? new DashScopeWire() : null;
        using var hardStop = limit.Register(() => client?.Dispose());
        if (client != null) await ConnectForTest(client,limit);
        Mark(live ? "Qwen connected, one synthetic request" : "offline synthetic audio and simulated Qwen events");
        await using var film = live && MeetingFilm.Requested ? new MeetingFilm(target,bar,child,Clock,false,notepad:true) : null;
        var frames = new ConcurrentQueue<FrameTiming>();
        int previews = 0, claimsSeen = 0, applied = 0, approvals = 0;
        long end = 0, preview = 0, sent = 0, readback = 0;
        DesktopMatch? offered = null;
        bool Source() => !child.HasExited && bar.CurrentTarget == target && !bar.Following &&
            frame.IsClientCurrent(target) && InputSurface.Available(target.Handle);
        async Task CheckImage(CancellationToken ct)
        {
            if (!Source() || !(BlankNote(child,target) || Volatile.Read(ref claimsSeen) == 1 &&
                await Task.Run(() => NoteMatches(target,expected,NoteText),ct).WaitAsync(ct)) || !Source())
                throw new PracticeFailure("unexpected image source or editor state");
        }
        var transport = new NoteWire(client,CheckImage,pcm);
        var wire = new SessionWire(transport,Mark);
        async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken token = default)
        {
            var blank = new byte[FrameSize];
            long due = Clock.ElapsedMilliseconds;
            for (int index = -5; ; index++)
            {
                token.ThrowIfCancellationRequested();
                if (index == 0)
                {
                    due = Clock.ElapsedMilliseconds;
                    end = due + (pcm.Length + 31)/32;
                    film?.Speech();
                    Mark("synthetic Notepad speech begins");
                }
                var offset = index*FrameSize;
                if (offset >= 0 && offset < pcm.Length)
                {
                    var part = new byte[FrameSize];
                    Array.Copy(pcm,offset,part,0,Math.Min(FrameSize,pcm.Length-offset));
                    yield return part;
                }
                else yield return blank;
                due += 40;
                var remaining = due-Clock.ElapsedMilliseconds;
                if (remaining > 0) await Task.Delay((int)remaining,token);
                if (offset < pcm.Length && offset+FrameSize >= pcm.Length) Mark($"end of unpadded speech at {end} ms");
            }
        }

        void Observe(DesktopMatch match)
        {
            preview = Stopwatch.GetTimestamp();
            if (++previews != 1 || end == 0 || !Source() || !BlankNote(child,target) || !bar.Highlighted ||
                match.Method != expected.Method || match.Scope != expected.Scope || match.Bounds != expected.Bounds ||
                !match.Id.SequenceEqual(expected.Id) || match.Command is not { Action:DesktopAction.Fill, Value:NoteText })
                throw new PracticeFailure("unexpected proposal or editor");
            offered = match;
            Mark($"preview 1, speech end to preview {Clock.ElapsedMilliseconds-end} ms");
        }
        bar.ConfirmationAvailable += _ => approvals++;
        bar.DispatchStarted += match =>
        {
            Interlocked.Increment(ref claimsSeen);
            if (!ReferenceEquals(offered,match)) return;
            sent = Stopwatch.GetTimestamp();
            RecordClaim(1,end);
        };
        void Verify(Applied receipt)
        {
            readback = Stopwatch.GetTimestamp();
            if (++applied != 1 || receipt.Outcome != Outcome.Done) throw new PracticeFailure("input readback failed");
            Mark($"edit readback 1, preview to edit {(long)Stopwatch.GetElapsedTime(preview,readback).TotalMilliseconds} ms, speech end to edit {Clock.ElapsedMilliseconds-end} ms");
        }
        var session = bar.RunDesktopSessionAsync(wire,Audio(),frame,automatic:true,ct:stop.Token,
            preview:Observe,applied:Verify,subtitles:false,frameSent:frames.Enqueue);
        try
        {
            while (!session.IsCompleted && wire.Receipts < 1)
            {
                if (bar.Ready || approvals != 0) throw new PracticeFailure("unexpected confirmation request");
                if (wire.Responses == 1 && !wire.LastWasTool) throw new PracticeFailure("no tool proposal");
                await Task.Delay(20,limit);
            }
            if (session.IsCompleted) await session;
        }
        finally
        {
            stop.Cancel();
            try { await session; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { client?.Dispose(); }
        }
        limit.ThrowIfCancellationRequested();
        for (int i=0; i<50 && frames.Count<wire.Images; i++) await Task.Delay(10,limit);
        if (!transport.AudioComplete || transport.Calls != 1 || previews != 1 || approvals != 0 || claimsSeen != 1 || applied != 1 ||
            transport.Proposed > preview || preview > sent || sent > readback ||
            wire.Responses != 1 || !wire.LastWasTool || wire.Captions != 0 || !wire.Outcomes.SequenceEqual(["Done"]) ||
            wire.Images < 2 || wire.Images != frames.Count || bar.Ready || bar.Highlighted || !Source() ||
            !await Task.Run(() => NoteMatches(target,expected,NoteText),limit).WaitAsync(limit))
            throw new PracticeFailure("final Notepad state, receipt or frame count");
        void Latest(string stage,long when)
        {
            var f = frames.LastOrDefault(x => x.SendCompleted <= when);
            if (f.Sequence == 0) throw new PracticeFailure("no prior sent frame");
            var age = Stopwatch.GetElapsedTime(f.CaptureStarted,when).TotalMilliseconds;
            var completed = Stopwatch.GetElapsedTime(started,f.SendCompleted).TotalMilliseconds;
            Mark(FormattableString.Invariant($"latest sent frame {f.Sequence} at {stage}, completed at {completed:F1} ms, local age {age:F1} ms, capture {f.CaptureDuration.TotalMilliseconds:F1} ms, encode {f.EncodeDuration.TotalMilliseconds:F1} ms, queued {f.QueueDuration.TotalMilliseconds:F1} ms, send {f.UploadDuration.TotalMilliseconds:F1} ms"));
        }
        Mark(FormattableString.Invariant($"speech end to proposal {Stopwatch.GetElapsedTime(started,transport.Proposed).TotalMilliseconds-end:F1} ms, preview to dispatch {Stopwatch.GetElapsedTime(preview,sent).TotalMilliseconds:F1} ms, dispatch to readback {Stopwatch.GetElapsedTime(sent,readback).TotalMilliseconds:F1} ms"));
        Latest("proposal",transport.Proposed);
        Latest("preview",preview);
        Latest("dispatch",sent);
        Latest("readback",readback);
        if (film != null) await film.Complete();
        Mark($"PASS / Notepad, 1 proposal, 0 approvals, 1 dispatch, 1 verified edit, 1 Done receipt, {wire.Images} frames");
    }

    // Inspect the one authorized proposal before the production parser sees
    // it. Never rewrite a tool argument or approve a fallback on its behalf.
    sealed class NoteWire(IRealtimeWire? live, Func<CancellationToken,Task> checkImage, byte[] pcm) : IRealtimeWire
    {
        public string? QwenModel => live?.QwenModel;
        readonly Channel<string> events = Channel.CreateUnbounded<string>();
        int blocks;
        bool created;
        string? call;
        internal int Calls { get; private set; }
        internal long Proposed { get; private set; }
        int LastBlock => 5 + (pcm.Length+FrameSize-1)/FrameSize;
        internal bool AudioComplete => blocks >= LastBlock;
        void Emit(object value) => events.Writer.TryWrite(JsonSerializer.Serialize(value));
        public async Task<string> ReceiveAsync(CancellationToken ct)
        {
            if (live == null && !created) { created = true; Emit(new { type="session.created" }); }
            var raw = live == null ? await events.Reader.ReadAsync(ct) : await live.ReceiveAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            var e = doc.RootElement;
            if (e.GetProperty("type").GetString() == "response.function_call_arguments.done")
            {
                Proposed = Stopwatch.GetTimestamp();
                if (++Calls != 1 || e.GetProperty("name").GetString() != "propose_steps" ||
                    DesktopPlan.Decode(e.GetProperty("arguments").GetString()!)?.Steps is not
                        [{ Action: DesktopAction.Fill, Value: NoteText }])
                    throw new PracticeFailure("expected exactly one synthetic text insertion");
                call = e.GetProperty("call_id").GetString();
            }
            return raw;
        }

        public async Task SendAsync(string json,CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(json);
            var e = doc.RootElement;
            var type = e.GetProperty("type").GetString();
            if (type == "input_image_buffer.append") await checkImage(ct);
            if (type == "input_audio_buffer.append")
            {
                // Check the actual wire bytes, including the quiet lead-in and
                // final block padding, before sending anything to a provider.
                int offset = (blocks++ - 5)*FrameSize;
                int length = offset >= 0 && offset < pcm.Length ? Math.Min(FrameSize,pcm.Length-offset) : 0;
                var audio = e.GetProperty("audio").GetBytesFromBase64();
                if (audio.Length != FrameSize || audio.AsSpan(length).ContainsAnyExcept((byte)0) ||
                    length > 0 && !audio.AsSpan(0,length).SequenceEqual(pcm.AsSpan(offset,length)))
                    throw new PracticeFailure("unexpected audio source");
            }
            if (type == "conversation.item.create" &&
                (call == null || e.GetProperty("item").GetProperty("call_id").GetString() != call))
                throw new PracticeFailure("receipt did not match proposal");
            ct.ThrowIfCancellationRequested();
            if (live != null) { await live.SendAsync(json,ct); return; }
            if (type == "session.update") Emit(new { type="session.updated" });
            if (type == "response.create")
            {
                Emit(new { type="response.created", response=new { id="summary" } });
                Emit(new { type="response.done", response=new { id="summary",status="completed",output=Array.Empty<object>() } });
            }
            if (type != "input_audio_buffer.append") return;
            const string item_id = "speech", id = "answer", name = "propose_steps", call_id = "insert";
            if (blocks == 10) Emit(new { type="input_audio_buffer.speech_started",item_id });
            if (blocks != LastBlock+4) return;
            Emit(new { type="input_audio_buffer.speech_stopped",item_id });
            Emit(new { type="input_audio_buffer.committed",item_id });
            Emit(new { type="response.created",response=new { id } });
            const string arguments = """{"steps":[{"action":"type","value":"项目复盘"}]}""";
            Emit(new { type="response.function_call_arguments.done",response_id=id,call_id,name,arguments });
            var output = new { type="function_call",status="completed",call_id,name,arguments };
            Emit(new { type="response.done",response=new { id,status="completed",output=new[] { output } } });
        }
    }
}
