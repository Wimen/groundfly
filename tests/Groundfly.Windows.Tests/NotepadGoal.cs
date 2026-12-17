using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    // Synthetic user only. Both messages are addressed to this test's native
    // EDIT. No global keyboard injection, clipboard writes or focus changes.
    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern nint NoteUserEdit(nint hwnd,uint message,nuint wParam,string text,uint flags,uint timeout,out nuint result);

    static int CollaborationNotepad(bool online)
    {
        if (!NotepadJob(online) || MeetingFilm.Requested) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try
            {
                await RunNotepadGoal(online);
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                var reason = ex is PracticeFailure ? ex.Message : MossTrial.Category(ex);
                Console.Error.WriteLine($"FAIL / continuous Notepad, {reason}, stage {phase}");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task RunNotepadGoal(bool online)
    {
        using var child = FreshNote();
        noteFixture = child;
        DesktopBar? bar = null;
        try
        {
            var note = await PlaceNote(child);
            bar = new DesktopBar(note,MeetingFilm.Anchor(note));
            bar.Show();
            bar.Activate();
            await Task.Delay(300);
            if (!bar.IsActive || !BlankNote(child,note)) throw new PracticeFailure("expected one empty Notepad");
            await VerifyNotepadGoal(child,note,bar,online);
        }
        finally
        {
            noteFixture = null;
            if (bar?.IsVisible == true) bar.Close();
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
    }

    static async Task VerifyNotepadGoal(Process child,DesktopTarget note,DesktopBar bar,bool online)
    {
        const string goal = "等我在记事本里输入一串数字，记住它，等我清空后把那串数字倒序填进空白记事本，核对无误就结束。不要先动。";
        var digits = "0123456789".ToCharArray();
        do RandomNumberGenerator.Shuffle(digits.AsSpan()); while (digits[0]=='0' || digits[3]=='0');
        string input = new(digits,0,4), answer = new(input.Reverse().ToArray());
        var edit = FindNoteEdit(note.Handle,0,"Edit",null);
        var scope = ControlScope.Read(note);
        Clock.Restart();
        Mark(online ? "Notepad, one goal and one Qwen conversation" : "Notepad, offline scripted proposals");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var client = online ? new DashScopeWire() : null;
        using var hardStop = ct.Register(() => client?.Dispose());
        byte[]? approved = null, proposedFrame = null;
        var wire = client == null ? null : new SessionWire(client,Mark)
        {
            Continuous=true,
            ImageSent = bytes =>
            {
                if (proposedFrame == null || !bytes.AsSpan().SequenceEqual(proposedFrame))
                    throw new PracticeFailure("sent image differed from approved client frame");
            }
        };
        await using var planner = wire == null ? null : new QwenCollaboration(wire,t=>ConnectForTest(client!,t),ct);

        bool OwnEditor(DesktopTarget target) =>
            ReferenceEquals(noteFixture,child) && !child.HasExited && !target.Desktop && target.Visible &&
            child.Id == target.Pid && child.MainWindowHandle == target.Handle && target.Handle == note.Handle &&
            Native.GetForegroundWindow() == note.Handle && InputSurface.Available(note.Handle) &&
            ControlScope.Read(target) == scope && edit != 0 && FindNoteEdit(note.Handle,0,"Edit",null) == edit &&
            FindNoteEdit(note.Handle,edit,"Edit",null) == 0 && ClassicEdit.Supported(note,edit,true);

        bool Has(string text) => OwnEditor(bar.CurrentTarget) && (text.Length == 0
            ? BlankNote(child,note) : ClassicEdit.Matches(note,edit,text));

        byte[] Restrict(CollaborationView scene)
        {
            var target=scene.Target;
            var frame=scene.Frame;
            if (!OwnEditor(target) || frame == null || !frame.Matches(scope) || !frame.IsClientCurrent(note))
                throw new PracticeFailure("unexpected image source");
            approved = frame.Jpeg;
            return frame.Jpeg;
        }

        int steps=0, changes=0, receipts=0;
        TaskCompletionSource[] waits = [new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)];
        string Expected() => steps switch { 1 => input, 3 => answer, _ => "" };

        async Task<Collaboration.Decision?> Propose(Collaboration.Turn turn,byte[] jpeg,Action check,CancellationToken token)
        {
            if (turn.Number != steps+1 || steps > 3 || changes != Math.Min(steps,2) || !Has(Expected()))
                throw new PracticeFailure("unexpected observation, premature wake or stale document");
            if (approved == null || !jpeg.AsSpan().SequenceEqual(approved) ||
                proposedFrame != null && jpeg.AsSpan().SequenceEqual(proposedFrame))
                throw new PracticeFailure("expected a changed, restricted Notepad image");
            proposedFrame = jpeg;
            if (turn.Text.Contains(input,StringComparison.Ordinal) || turn.Text.Contains(answer,StringComparison.Ordinal))
                throw new PracticeFailure("challenge leaked through text context");
            if (planner != null) return await planner.ProposeAsync(turn,jpeg,check,token);

            // Offline rehearsal only. A failed or missing live proposal never enters this path.
            check();
            var (action,value) = steps switch
            {
                0 => ("wait","请输入数字"),
                1 => ("wait","请清空"),
                2 => ("type",answer),
                _ => ("finish","已核对")
            };
            return Collaboration.Decision.Decode(JsonSerializer.Serialize(new { steps = new[] { new { action,value } } }));
        }

        bar.CollaborationStep += step =>
        {
            if (!Has(Expected())) throw new PracticeFailure("document changed before proposal");
            switch (++steps)
            {
                case 1 or 2 when step.Waiting:
                    Mark($"wait {steps}, document unchanged");
                    waits[steps-1].SetResult();
                    break;
                case 3 when changes == 2 && step.Command == new DesktopCommand(DesktopAction.Fill,answer):
                    Mark("exact reversal proposed on a blank editor");
                    break;
                case 4 when receipts == 1 && step.Action == "finish":
                    Mark("finish after verified write and final observation");
                    break;
                default:
                    throw new PracticeFailure($"incorrect proposal at observation {steps}");
            }
        };
        bar.CollaborationReceipt += (step,receipt) =>
        {
            if (++receipts != 1 || steps != 3 || receipt.Outcome != Outcome.Done || step.Value != answer || !Has(answer))
                throw new PracticeFailure("unexpected receipt or native readback");
            Mark("one Done receipt, native document and caret verified");
        };

        var run = bar.RunCollaborationAsync(goal,Propose,planner?.Token ?? ct,Restrict);
        try
        {
            foreach (var wait in waits)
            {
                if (await Task.WhenAny(run,wait.Task).WaitAsync(ct) == run) break;
                // Leave the original document on screen while the client watches.
                await Task.Delay(400,ct);
                if (run.IsCompleted) break;
                bool enter = changes == 0;
                const uint replaceSelection=0xC2, setText=0x0C;
                if (steps != changes+1 || !Has(enter ? "" : input) ||
                    NoteUserEdit(edit,enter ? replaceSelection : setText,0,enter ? input : "",0x22,500,out _) == 0 ||
                    !Has(enter ? input : ""))
                    throw new PracticeFailure("synthetic edit or readback failed");
                changes++;
                Mark(enter ? "user entered four distinct random digits" : "user cleared document");
            }
            var report = await run;
            if (report != new Collaboration.Report(Collaboration.Stop.Finished,4,1,2) ||
                steps != 4 || receipts != 1 || changes != 2 || !ClassicEdit.Matches(note,edit,answer) ||
                wire != null && (wire.Images != 4 || wire.Responses != 4 ||
                    !wire.Outcomes.SequenceEqual(["Changed","Changed","Done"])))
                throw new PracticeFailure($"unexpected final state, reason {report.Reason}, observations {report.Frames}");
            Mark($"PASS / {(online ? "Qwen" : "offline replay")} Notepad, 1 goal, 4 observations, 2 waits, 1 verified write, finish");
        }
        finally
        {
            deadline.Cancel();
            try { await run; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
