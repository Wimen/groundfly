using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Groundfly.Core;
using Microsoft.Win32.SafeHandles;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Native Unicode EDIT controls and two explicitly plain-text Rich Edit classes.
// All buffers cross the process boundary via marshalled system messages only.
internal static class ClassicEdit
{
    const int Limit = TextDraft.Limit;
    const uint Text = 0x0D, TextLength = 0x0E, GetSelection = 0xB0, SetSelection = 0xB1,
        LineCount = 0xBA, LineIndex = 0xBB, LineLength = 0xC1, ReplaceSelection = 0xC2,
        CanUndo = 0xC6, PasswordChar = 0xD2, TextLimit = 0xD5, TextMode = 0x400+90;
    const uint Flags = 2 | 0x20; // SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
    const uint PlainText = 1, RichText = 2, SingleCodePage = 16;
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowUnicode(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RealGetWindowClass(nint hwnd, StringBuilder text, uint max);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref WindowNavigation.Point point);
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder family);
    [StructLayout(LayoutKind.Sequential)]
    struct ThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Box CaretBounds;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    static extern nint Send(nint hwnd, uint msg, nuint arg, nint data, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint Query(nint hwnd, uint msg, nuint count, [Out] StringBuilder buffer, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint Replace(nint hwnd, uint msg, nuint undo, string value, uint flags, uint timeout, out nuint result);

    static bool Read(nint hwnd, uint msg, out nuint result, nuint arg = 0) =>
        Send(hwnd,msg,arg,0,Flags,500,out result) != 0;

    // Visual hint only. FindEditor already checked for an empty editor
    // or the previous draft and end selection. Query Windows without
    // sending position messages or moving focus or the selection.
    internal static System.Windows.Rect? Caret(DesktopMatch match, bool placement = false)
    {
        if (!match.Command.WritesText || !placement && !match.Command.ContinuesText ||
            match.Method != Mechanism.StandardEdit ||
            match.Edit is not { Handle: var hwnd } edit || hwnd == 0 ||
            match.Command.ContinuesText != (edit.Prior != null) ||
            match.Scope is not { } scope || scope.Frame != match.Frame ||
            GetForegroundWindow() != scope.Handle || GetAncestor(hwnd, 2) != scope.Handle ||
            !IsWindowVisible(hwnd) || (GetStyle(hwnd, -16) & 4) == 0) return null;
        // Only left-aligned, non-mirrored controls can leave the right
        // portion of a draft free for the bar. A pointer needs no such guess.
        if (placement && ((GetStyle(hwnd, -16) & 3) != 0 || (GetStyle(hwnd, -20) & 0x403000) != 0)) return null;

        var thread = GetWindowThreadProcessId(hwnd, out var pid);
        var gui = new ThreadInfo { Size = (uint)Marshal.SizeOf<ThreadInfo>() };
        if (thread == 0 || pid != scope.Pid || !GetGUIThreadInfo(thread, ref gui) ||
            gui.Active != scope.Handle || gui.Focus != hwnd || gui.Caret != hwnd ||
            gui.Capture != 0 || gui.MenuOwner != 0 || gui.MoveSize != 0) return null;

        var box = gui.CaretBounds;
        var start = new WindowNavigation.Point { X = box.Left, Y = box.Top };
        var end = new WindowNavigation.Point { X = box.Right, Y = box.Bottom };
        if (!ClientToScreen(hwnd, ref start) || !ClientToScreen(hwnd, ref end) ||
            end.X < start.X || end.Y <= start.Y || !GetWindowRect(hwnd, out var bounds) ||
            bounds.Rect != match.Bounds || GetWindowThreadProcessId(hwnd, out pid) != thread ||
            pid != scope.Pid || GetForegroundWindow() != scope.Handle) return null;
        return new System.Windows.Rect(start.X, start.Y, end.X - start.X, end.Y - start.Y);
    }

    // Inspect only the OS caret in the focused native EDIT. No focus changes,
    // messages to the editor, document reads or changes to the user's cursor.
    internal readonly record struct Blink(nint App, nint Editor, int X, int Y, int Width, int Height);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);

    internal static Blink? VisibleBlink()
    {
        var gui = new ThreadInfo { Size = (uint)Marshal.SizeOf<ThreadInfo>() };
        if (!GetGUIThreadInfo(0,ref gui) || (gui.Flags & 1) == 0 || gui.Active == 0 ||
            gui.Caret == 0 || gui.Caret != gui.Focus || gui.Active != GetForegroundWindow() ||
            gui.Capture != 0 || gui.MenuOwner != 0 || gui.MoveSize != 0 ||
            GetAncestor(gui.Caret,2) != gui.Active) return null;
        var name = new StringBuilder(32);
        if (GetClassName(gui.Caret,name,name.Capacity) == 0 ||
            !name.ToString().Equals("Edit",StringComparison.OrdinalIgnoreCase) ||
            (GetStyle(gui.Caret,-16) & 0x20) != 0) return null;
        var box = gui.CaretBounds;
        var start = new WindowNavigation.Point { X=box.Left, Y=box.Top };
        var end = new WindowNavigation.Point { X=box.Right, Y=box.Bottom };
        if (!ClientToScreen(gui.Caret,ref start) || !ClientToScreen(gui.Caret,ref end) ||
            end.X - start.X is < 1 or > 3 || end.Y - start.Y is < 6 or > 64 ||
            WindowFromPoint(start) != gui.Caret ||
            WindowFromPoint(new() { X=end.X-1, Y=end.Y-1 }) != gui.Caret) return null;
        return new(gui.Active,gui.Caret,start.X,start.Y,end.X-start.X,end.Y-start.Y);
    }

    static bool PackagedNotepad(DesktopTarget target)
    {
        var family = new StringBuilder(128);
        if (GetClassName(target.Handle,family,family.Capacity) <= 0 || family.ToString() != "Notepad") return false;
        using var process = OpenProcess(0x1000,false,target.Pid); // PROCESS_QUERY_LIMITED_INFORMATION
        var size = (uint)family.Capacity;
        return !process.IsInvalid && GetPackageFamilyName(process,ref size,family) == 0 &&
            family.ToString() == "Microsoft.WindowsNotepad_8wekyb3d8bbwe";
    }

    // Do not fall through to ValuePattern when a native document failed
    // its plain-text check. Single-line WinForms fields still use UIA.
    internal static bool NeedsNative(nint hwnd, string? className)
    {
        static bool Rich(string? name) => name != null &&
            (name.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WindowsForms10.RichEdit",StringComparison.OrdinalIgnoreCase));
        if (Rich(className)) return true;
        if (hwnd == 0) return false;
        var name = new StringBuilder(128);
        if (GetClassName(hwnd,name,name.Capacity) <= 0) return true;
        var cls = name.ToString();
        return Rich(cls) || (GetStyle(hwnd,-16) & 4) != 0 &&
            (cls.Equals("Edit",StringComparison.OrdinalIgnoreCase) ||
             cls.StartsWith("WindowsForms10.EDIT.app.",StringComparison.OrdinalIgnoreCase));
    }

    internal static bool Supported(DesktopTarget target, nint hwnd, bool multiline = false) =>
        Supported(target,hwnd,multiline,out _);

    static bool Supported(DesktopTarget target, nint hwnd, bool multiline, out bool rich)
    {
        rich = false;
        if (hwnd == 0 || target.Background || !target.Visible || GetAncestor(hwnd,2) != target.Handle ||
            GetWindowThreadProcessId(hwnd,out var pid) == 0 || pid != target.Pid ||
            !IsWindowUnicode(hwnd) || !InputSurface.Available(hwnd)) return false;
        var style = GetStyle(hwnd,-16);
        // WS_CHILD, ES_PASSWORD, ES_READONLY and ES_MULTILINE have common meanings.
        if ((style & 0x40000000) == 0 || (style & 0x820) != 0 || multiline && (style & 4) == 0) return false;
        var name = new StringBuilder(128);
        if (GetClassName(hwnd,name,name.Capacity) <= 0) return false;
        var cls = name.ToString();
        var notepad = cls.Equals("RichEditD2DPT",StringComparison.OrdinalIgnoreCase);
        if (notepad || cls.Equals("RICHEDIT50W",StringComparison.OrdinalIgnoreCase))
        {
            // EM_GETTEXTMODE has no pointer arguments. Never switch a document
            // to plain text or assume that a particular class implies its mode.
            if ((style & 4) == 0 || notepad && !PackagedNotepad(target) ||
                !Read(hwnd,TextMode,out var mode) || (mode & (PlainText|RichText|SingleCodePage)) != PlainText)
                return false;
            rich = true;
        }
        else
        {
            // Classic ES_NUMBER, ES_UPPERCASE and ES_LOWERCASE transform input.
            if ((style & 0x2018) != 0 || !cls.Equals("Edit",StringComparison.OrdinalIgnoreCase) &&
                !(cls.StartsWith("WindowsForms10.EDIT.app.",StringComparison.Ordinal) &&
                  RealGetWindowClass(hwnd,name,(uint)name.Capacity) > 0 &&
                  name.ToString().Equals("Edit",StringComparison.OrdinalIgnoreCase))) return false;
        }
        return Read(hwnd,PasswordChar,out var mask) && mask == 0;
    }

    static bool Valid(string text)
    {
        if (text.Length > Limit) return false;
        for (int i=0; i<text.Length; i++)
        {
            var c = text[i];
            if (char.IsSurrogatePair(text,i) || c == '\r' && i+1 < text.Length && text[i+1] == '\n') { i++; continue; }
            if (char.IsSurrogate(c) || char.IsControl(c) && c != '\t') return false;
        }
        return true;
    }

    // Return the native end offset only for an exact document match. Some
    // versions expand paragraph marks to CRLF on WM_GETTEXT but use one
    // position for each mark in EM_SETSEL. Never infer the format from the
    // caret: a user could have moved it back by just that many characters.
    static int VerifiedEnd(DesktopTarget target, nint hwnd, string expected, bool multiline)
    {
        if (!Supported(target,hwnd,multiline,out var rich) || !Read(hwnd,TextLength,out var length)) return -1;
        int compact = rich ? expected.Length-expected.AsSpan().Count('\n') : expected.Length;
        if (length != (nuint)expected.Length && length != (nuint)compact) return -1;
        if (length == 0) return 0;
        var text = new StringBuilder(expected.Length+2);
        if (Query(hwnd,Text,(nuint)text.Capacity,text,Flags,500,out var n) == 0 || n != (nuint)text.Length) return -1;
        var actual = text.ToString();
        if (actual != expected && (!rich || actual != expected.Replace("\r\n","\r") &&
            actual != expected.Replace("\r\n","\n"))) return -1;
        if (compact == expected.Length) return expected.Length;
        // The last visual line ends at the document end even with soft wraps.
        if (!Read(hwnd,LineCount,out var lines) || lines is 0 or > Limit+1 ||
            !Read(hwnd,LineIndex,out var last,lines-1) || last > Limit) return -1;
        // On an empty trailing paragraph EM_LINELENGTH can describe the
        // preceding line. The last line itself starts at the document end.
        if (expected.EndsWith("\r\n",StringComparison.Ordinal))
            return last == (nuint)compact || last == (nuint)expected.Length ? (int)last : -1;
        if (!Read(hwnd,LineLength,out var count,last) || count > Limit) return -1;
        var end = (int)(last+count);
        return end == compact || end == expected.Length ? end : -1;
    }

    // The packed EM_GETSEL result is lossless for our 2048-unit limit.
    static bool Selected(nint hwnd, int start, int end) =>
        Read(hwnd,GetSelection,out var range) && range == (nuint)(start | (end << 16));

    internal static bool Empty(DesktopTarget target, nint hwnd) => VerifiedEnd(target,hwnd,"",false) == 0;

    internal static bool Matches(DesktopTarget target, nint hwnd, string expected)
    {
        if (!Valid(expected)) return false;
        int end = VerifiedEnd(target,hwnd,expected,expected.Contains('\n'));
        return end >= 0 && Selected(hwnd,end,end);
    }

    // Read only a previously verified, focused native control. Never move
    // the caret, ask UIA for a document value, or accept a truncated prefix.
    internal static TextDraft? ReadContinuation(DesktopTarget target, nint hwnd, TextDraft draft,
        CancellationToken token)
    {
        bool Focused()
        {
            var gui = new ThreadInfo { Size = (uint)Marshal.SizeOf<ThreadInfo>() };
            return GetForegroundWindow() == target.Handle && GetGUIThreadInfo(0,ref gui) &&
                gui.Active == target.Handle && gui.Focus == hwnd &&
                gui.Capture == 0 && gui.MenuOwner == 0 && gui.MoveSize == 0;
        }

        token.ThrowIfCancellationRequested();
        if (!Focused() || !Supported(target,hwnd,draft.Text.Contains('\n'),out var rich) ||
            !Read(hwnd,TextLength,out var size) || size is 0 or > Limit) return null;
        // Allow one extra UTF-16 unit so growth between WM_GETTEXTLENGTH and
        // WM_GETTEXT cannot be mistaken for an exact full-length document.
        var buffer = new StringBuilder(Limit+2);
        token.ThrowIfCancellationRequested();
        if (!Focused() || Query(hwnd,Text,(nuint)buffer.Capacity,buffer,Flags,500,out var count) == 0 ||
            count != (nuint)buffer.Length || count is 0 or > Limit) return null;
        var actual = buffer.ToString();
        // Rich Edit may expose compact paragraph marks. Matches reads again
        // and accepts only one consistent native encoding, with an empty
        // selection at its true end, including trailing blank paragraphs.
        if (rich && !actual.Contains('\n')) actual = actual.Replace("\r","\r\n");
        else if (rich && !actual.Contains('\r')) actual = actual.Replace("\n","\r\n");
        if (size != (nuint)actual.Length &&
            (!rich || size != (nuint)(actual.Length-actual.AsSpan().Count('\n')))) return null;
        var next = draft.WithUserAppend(actual);
        token.ThrowIfCancellationRequested();
        if (next == null || !Matches(target,hwnd,next.Text) || !Focused()) return null;
        token.ThrowIfCancellationRequested();
        return next;
    }

    internal static bool Fill(DesktopTarget target, AutomationElement item, string value, Action check,
        DesktopDispatch.Ticket dispatch, Action<bool,int>? delivery = null) =>
        Change(target,item,"",0,value,check,dispatch,delivery);

    // expected is the complete document last verified by this session,
    // including any protected user prefix. Do not merge edits at dispatch.
    internal static bool Change(DesktopTarget target, AutomationElement item, string expected, int start,
        string replacement, Action check, DesktopDispatch.Ticket dispatch, Action<bool,int>? delivery = null)
    {
        if (!Valid(expected) || !Valid(replacement) || (uint)start > expected.Length || start+replacement.Length > Limit ||
            start < expected.Length && (expected[start]=='\n' || char.IsLowSurrogate(expected[start])) ||
            expected.AsSpan(start).SequenceEqual(replacement)) throw new InvalidOperationException("Invalid edit range");
        var result = expected[..start]+replacement;
        nint hwnd = item.Current.NativeWindowHandle, owner = GetForegroundWindow();
        var tick = LastInputTick() ?? throw new InvalidOperationException();
        var thread = GetWindowThreadProcessId(hwnd,out var pid);
        var multiline = expected.Contains('\n') || result.Contains('\n');
        bool Focus()
        {
            var gui = new ThreadInfo { Size = (uint)Marshal.SizeOf<ThreadInfo>() };
            if (owner == 0 || GetForegroundWindow() != owner || GetWindowThreadProcessId(hwnd,out _) != thread ||
                !GetGUIThreadInfo(thread,ref gui) || gui.Capture != 0 || gui.MenuOwner != 0 || gui.MoveSize != 0 ||
                LastInputTick() != tick) return false;
            if (owner == target.Handle) return gui.Active == owner && gui.Focus == hwnd;
            // The caller's check binds our own review bar. An inactive target
            // may have no focused child, never a different focused editor.
            return GetWindowThreadProcessId(owner,out var app) != 0 && app == Environment.ProcessId &&
                (gui.Active == 0 || gui.Active == target.Handle) && (gui.Focus == 0 || gui.Focus == hwnd);
        }
        bool Fits() => Read(hwnd,TextLimit,out var limit) && limit >= (nuint)result.Length;

        check();
        var info = item.Current;
        if (thread == 0 || pid != target.Pid || info.NativeWindowHandle != hwnd || info.ProcessId != pid ||
            info.IsPassword || info.IsOffscreen || !info.IsEnabled ||
            info.ControlType != ControlType.Edit && info.ControlType != ControlType.Document ||
            !Automation.Compare(item,AutomationElement.FromHandle(hwnd)))
            throw new InvalidOperationException("Editor changed or unavailable");
        int end = VerifiedEnd(target,hwnd,expected,multiline);
        if (end < 0 || !Selected(hwnd,end,end) || !Fits() || !Focus())
            throw new InvalidOperationException("Editor contents, selection or focus changed");
        if (end != expected.Length) start -= expected.AsSpan(0,start).Count('\n');
        bool Same(int from) => VerifiedEnd(target,hwnd,expected,multiline) == end && Selected(hwnd,from,end) && Focus();
        dispatch.Claim();
        check();
        if (!Fits() || !Same(end) || dispatch.Token.IsCancellationRequested) return false;
        if (start != end)
        {
            // Selection is itself observable. Claim before changing it and
            // verify the exact range again before the only text mutation.
            if (Send(hwnd,SetSelection,(nuint)start,end,Flags,500,out _) == 0) return false;
            if (!Same(start) || dispatch.Token.IsCancellationRequested)
            {
                // Never disturb a new user selection or an unrelated document.
                if (Same(start)) Send(hwnd,SetSelection,(nuint)end,end,Flags,500,out _);
                return false;
            }
        }
        // A receiver already processing EM_REPLACESEL can finish after the
        // sender times out. A missing acknowledgement never authorizes retry.
        bool acknowledged = Replace(hwnd,ReplaceSelection,1,replacement,Flags,650,out _) != 0;
        int error = acknowledged ? 0 : Marshal.GetLastPInvokeError();
        delivery?.Invoke(acknowledged,error);
        if (!acknowledged && error is not (0 or 1460)) return false; // ERROR_TIMEOUT or unspecified
        // Rich Edit may finish updating its selection or undo queue
        // after EM_REPLACESEL. Read only. Never resend the replacement.
        for (int attempt=0; attempt<7; attempt++)
        {
            if (dispatch.Token.IsCancellationRequested || !Focus()) return false;
            if (Matches(target,hwnd,result) && Read(hwnd,CanUndo,out var undo) && undo != 0)
            {
                if (!acknowledged)
                {
                    check();
                    if (item.Current.NativeWindowHandle != hwnd || !Automation.Compare(item,AutomationElement.FromHandle(hwnd)) ||
                        !Matches(target,hwnd,result))
                        return false;
                }
                return !dispatch.Token.IsCancellationRequested && Focus();
            }
            if (attempt == 6 || dispatch.Token.WaitHandle.WaitOne(20)) return false;
        }
        return false;
    }
}
