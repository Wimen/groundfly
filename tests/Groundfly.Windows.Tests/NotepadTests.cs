using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;

static class NotepadTests
{
    // Only this test's own freshly launched, unsaved, verified native EDIT.
    [DllImport("user32.dll", EntryPoint="SendMessageTimeoutW", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern nint UserAppend(nint hwnd,uint message,nuint undo,string text,uint flags,uint timeout,out nuint result);

    static async Task ContinueDraft(Process process, DesktopTarget note, DesktopMatch first)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        if (first.Method != Mechanism.StandardEdit || first.Edit is not { } initial ||
            initial.Verified(first) is not { } seed || initial.Before.Length != 0)
            throw new InvalidDataException("Missing initial native draft");
        if (Native.GetForegroundWindow()!=note.Handle && !Native.SetForegroundWindow(note.Handle))
            throw new InvalidOperationException("Notepad foreground");
        await Task.Delay(200,token);
        bool Has(string expected) => !process.HasExited && note.Pid == process.Id &&
            Native.GetForegroundWindow() == note.Handle && ControlScope.Read(note) == first.Scope &&
            ClassicEdit.Matches(note,initial.Handle,expected);
        async Task User(string current,string suffix)
        {
            void CheckTarget()
            {
                token.ThrowIfCancellationRequested();
                if (process.HasExited || note.Pid != process.Id)
                    throw new InvalidDataException("Notepad process changed during synthetic input");
                if (Native.GetForegroundWindow() != note.Handle)
                    throw new InvalidDataException("Notepad lost the foreground during synthetic input");
                if (ControlScope.Read(note) != first.Scope)
                    throw new InvalidDataException("Notepad client area changed during synthetic input");
            }
            CheckTarget();
            if (!ClassicEdit.Matches(note,initial.Handle,current))
                throw new InvalidDataException("Unexpected Notepad draft or selection before synthetic input");
            CheckTarget();
            // Send once, even if the recipient is slow. Require an acknowledgement.
            if (UserAppend(initial.Handle,0xC2,1,suffix,0x22,650,out _)==0)
                throw new InvalidDataException($"Notepad did not acknowledge synthetic input ({Marshal.GetLastPInvokeError()})");
            // An editor can finish moving its caret after it handles EM_REPLACESEL.
            // Match the production readback window, with no second write or focus change.
            for (int attempt=0; attempt<7; attempt++)
            {
                CheckTarget();
                if (ClassicEdit.Matches(note,initial.Handle,current+suffix))
                {
                    CheckTarget();
                    Console.WriteLine($"Notepad synthetic input acknowledged once, exact text and caret on read {attempt+1}");
                    return;
                }
                if (attempt<6) await Task.Delay(20,token);
            }
            throw new InvalidDataException("Notepad text or selection mismatch after synthetic input");
        }
        if (await Task.Run(()=>seed.TryContinue(note,token),token) != seed)
            throw new InvalidDataException("Unchanged draft was not recognized");
        const string title="Groundfly 测试", suffix="\r\n  我写的内容 📝", shared=title+suffix;
        await User(title,suffix);
        var draft = await Task.Run(()=>seed.TryContinue(note,token),token)
            ?? throw new InvalidDataException("Missing user handoff");
        if (draft.Draft.Text != shared || draft.Draft.CanReplaceLast || !Has(shared))
            throw new InvalidDataException("User append was not retained");
        var correction = new DesktopCommand(DesktopAction.ReplaceLast,"补充完成");
        try
        {
            await Task.Run(()=>note.Locate(correction,token,draft),token);
            throw new InvalidDataException("A correction could replace the user's text");
        }
        catch (EditorIssue issue) when (!issue.InvalidatesDraft) { }
        var dispatch = new DesktopDispatch();
        async Task Apply(DesktopCommand command,string expected)
        {
            var next = await Task.Run(()=>note.Locate(command,token,draft),token);
            if (next.Edit?.Prior != draft || next.Edit.Start < shared.Length || next.Edit.After != expected ||
                next.Edit.Handle != initial.Handle || !next.Id.SequenceEqual(first.Id) || !Has(next.Edit.Before))
                throw new InvalidDataException("Unsafe native continuation preview");
            var result = await dispatch.RunAsync(ticket=>note.Commit(next,note.Handle,null,ticket),token);
            if (result.Outcome != Outcome.Done || !Has(expected) || next.Edit.Verified(next) is not { } updated)
                throw new InvalidDataException("Native continuation readback failed");
            draft = updated;
        }
        await Apply(new(DesktopAction.NewLine,"待补充"),shared+"\r\n待补充");
        const string revised = shared+"\r\n补充完成";
        await Apply(correction,revised);
        var pending = await Task.Run(()=>note.Locate(new(DesktopAction.Append,"stale"),token,draft),token);
        await User(revised,"!");
        int claims=0;
        try
        {
            await dispatch.RunAsync(ticket=>note.Commit(pending,note.Handle,null,ticket),token,onClaim:()=>claims++);
            throw new InvalidDataException("Stale draft was accepted");
        }
        catch (EditorIssue issue) when (issue.InvalidatesDraft) { }
        if (claims!=0 || !Has(revised+"!")) throw new InvalidDataException("Input during preview was overwritten");
        Console.WriteLine("PASS / Notepad user suffix preserved, assistant continuation and correction verified, stale preview blocked");
    }

    // Only the fresh Windows runner's own blank, unsaved Notepad instance.
    // No screenshots, cloud access, pre-existing windows or personal files.
    internal static int Run()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var path = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                if (!File.Exists(path)) throw new FileNotFoundException("Notepad unavailable");
                using var editor = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false })!;
                try
                {
                    for (int i = 0; i < 100 && !editor.HasExited && editor.MainWindowHandle == 0; i++)
                    {
                        await Task.Delay(100);
                        editor.Refresh();
                    }
                    var target = new DesktopTarget(editor.MainWindowHandle);
                    if (editor.HasExited || target.Pid != editor.Id) throw new InvalidOperationException("Unexpected editor");
                    var bar = new DesktopBar(target);
                    bar.Show();
                    bar.Activate();
                    await Task.Delay(350);
                    bar.Command.Text = "输入 Groundfly 测试";
                    await bar.PreviewAsync();
                    if (!bar.Ready || !bar.Highlighted)
                    {
                        await Task.Run(() =>
                        {
                            var root = AutomationElement.FromHandle(target.Handle);
                            foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
                            {
                                var c = item.Current;
                                Console.WriteLine($"Notepad control {c.ControlType.ProgrammaticName} class {c.ClassName} hwnd {c.NativeWindowHandle != 0}, " +
                                    $"offscreen {c.IsOffscreen}, enabled {c.IsEnabled}, same process {c.ProcessId == target.Pid}, inside {target.Frame.Contains(c.BoundingRectangle)}, " +
                                    $"value pattern {item.TryGetCurrentPattern(ValuePattern.Pattern, out _)}");
                            }
                        });
                        throw new InvalidOperationException($"No Notepad preview, {bar.Hint.Text}");
                    }
                    var first = bar.CurrentMatch ?? throw new InvalidDataException("Missing preview");
                    await bar.ConfirmAsync();
                    await Task.Delay(200);
                    var result = await Task.Run(() =>
                    {
                        var root = AutomationElement.FromHandle(target.Handle);
                        var edit = root.FindFirst(TreeScope.Descendants, new OrCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)));
                        if (edit == null || edit.Current.IsPassword || edit.Current.ProcessId != editor.Id) return false;
                        if (edit.TryGetCurrentPattern(TextPattern.Pattern, out var doc))
                            return ((TextPattern)doc).DocumentRange.GetText(40).TrimEnd() == "Groundfly 测试";
                        return ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "Groundfly 测试";
                    });
                    if (!result) throw new InvalidDataException("Notepad text mismatch");
                    await ContinueDraft(editor,target,first);
                    if (bar.IsVisible) bar.Close();
                    Console.WriteLine("PASS / real Notepad: confirmed Unicode input in the runner's isolated unsaved document");
                }
                finally { if (!editor.HasExited) editor.Kill(); }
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
}
