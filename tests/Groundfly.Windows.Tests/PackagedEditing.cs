using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class FloatingTests
{
    [DllImport("user32.dll", EntryPoint="SendMessageTimeoutW")]
    static extern nint QuerySelection(nint hwnd, uint message, nuint first, nint second, uint flags, uint timeout, out nuint result);

    // A real typed command and a physical confirmation. Navigation may
    // leave the target in front. Never issue a second key to force a pass.
    static async Task ConfirmTypedKey(int dock, nint target, string key)
    {
        await OpenBar(dock,target);
        await Enter(dock,"按键 " + key,manual:true);
        await Click(dock,"Confirm");
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 6500)
        {
            if (Find(dock,"OpenBar") != null && GetForegroundWindow()==target) return;
            if (Find(dock,"Hint") is { } hint && hint.Current.Name.Contains("按键已发送"))
            {
                await Press(dock,0x1b);
                await Wait(dock,"OpenBar");
                return;
            }
            await Task.Delay(50);
        }
        throw new InvalidOperationException("Typed key did not finish or return to the wing");
    }

    // The previous typed instruction has just written a verified title.
    // The user changes their mind while an automatic append is in preview,
    // then types in the real editor and gives the next task to the wing.
    static async Task<string> TakeOverNotepad(int dock, Process child, nint editor, string title)
    {
        var target = new DesktopTarget(editor);
        var field = AutomationElement.FromHandle(editor).FindFirst(TreeScope.Descendants,
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document)));
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || child.HasExited || target.Pid!=child.Id ||
            target.Handle!=child.MainWindowHandle || field==null || field.Current.IsPassword)
            throw new InvalidOperationException("Expected the disposable Notepad editor");
        nint edit = field.Current.NativeWindowHandle;
        if (!ClassicEdit.Supported(target,edit,true) || !ClassicEdit.Matches(target,edit,title) ||
            !GetWindowRect(edit,out var area))
            throw new InvalidOperationException("Missing verified initial text or caret");
        int x = area.Right-45, y = (area.Top+area.Bottom)/2;
        if (WindowFromPoint(new() { X=x, Y=y })!=edit)
            throw new InvalidOperationException("Notepad handoff area is covered");

        // Do not cancel by calling an in-process API. The application needs
        // to notice the physical pointer change, cancel and leave the edit.
        await Enter(dock,"追加 地点待定");
        await Wait(dock,"Hint","即将执行");
        if (!SetCursorPos(x,y)) throw new InvalidOperationException("No pointer input during preview");
        await Wait(dock,"Hint","接管");
        if (Find(dock,"Confirm")!=null || Text(editor)!=title)
            throw new InvalidOperationException("The withdrawn append reached the document");
        await ClickAt(child.Id,x,y);
        await Wait(dock,"OpenBar");
        if (GetForegroundWindow()!=editor || !ClassicEdit.Matches(target,edit,title))
            throw new InvalidOperationException("Notepad did not keep the insertion point");

        const string room = " 地点：青竹厅";
        foreach (char c in room)
        {
            if (child.HasExited || !InputSurface.Available(edit) || !field.Current.HasKeyboardFocus ||
                field.Current.ProcessId!=child.Id || GetForegroundWindow()!=editor ||
                SendKeys(2,[new() { Type=1, Scan=c, Flags=4 },new() { Type=1, Scan=c, Flags=6 }],
                    Marshal.SizeOf<KeyboardInput>()) != 2)
                throw new InvalidOperationException("User input lost the disposable editor");
            await Task.Delay(80);
        }
        string document = title + room;
        await Task.Delay(1600); // Outlast even the longest normal automatic preview.
        if (Text(editor)!=document || !ClassicEdit.Matches(target,edit,document))
            throw new InvalidOperationException("The human addition changed after takeover");

        // A new command should operate on the edited document, even though
        // the assistant no longer owns the text. Verify Home independently
        // with EM_GETSEL (start and end both zero), never a write message.
        await ConfirmTypedKey(dock,editor,"home");
        if (Text(editor)!=document || QuerySelection(edit,0xB0,0,0,0x22,500,out var selection)==0 || selection!=0)
            throw new InvalidOperationException("Caret handback failed or changed the user's text");
        Console.WriteLine("PASS / typed fixture and Notepad, user withdrew an automatic append, typed a room and handed back navigation with no lost edits");
        return document;
    }
}
