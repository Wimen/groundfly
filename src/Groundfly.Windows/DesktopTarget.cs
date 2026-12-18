using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Box
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect Rect => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public Box Monitor, Work;
        public uint Flags;
    }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(WindowNavigation.Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    internal static Rect WorkArea(nint hwnd) => MonitorWork(MonitorFromWindow(hwnd, 2));
    internal static Rect WorkArea(Point screen) => MonitorWork(MonitorFromPoint(new WindowNavigation.Point
        { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) }, 2));

    static Rect MonitorWork(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) ? info.Work.Rect : Rect.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput value);

    // The OS exposes only an input timestamp here. We never inspect what was typed.
    internal static uint? LastInputTick()
    {
        var value = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref value) ? value.Tick : null;
    }

    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint hwnd, out Box rect);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern nint GetStyle(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern nint SetStyle(nint hwnd, int index, nint style);
}

internal enum Mechanism { Highlight, Fill, StandardEdit, Toggle, Invoke, Select, Expand, Scroll, Navigate, BoardMove, Switch }

internal sealed record DesktopMatch(DesktopCommand Command, Rect Frame, Rect Bounds, int[] Id,
    Mechanism Method, ToggleState? Checked = null, double? ScrollPercent = null, bool IsCheckbox = false)
{
    internal ActionEvidence? Evidence { get; init; }
    internal WindowTaskStamp? TaskStamp { get; init; }
    internal int? WindowTitleAtLookup { get; init; }
    internal ControlReference? Origin { get; init; }
    internal ControlScope? Scope { get; init; }
    internal BoardPage? Board { get; init; }
    internal WindowChoice? Destination { get; init; }
    internal IAppLaunch? Application { get; init; }
    internal bool RequireUniqueDestination { get; init; }
    internal double? ScrollViewSize { get; init; }
    internal bool BrowserOnly { get; init; }
    internal bool SearchInput { get; init; }
    internal EditorChange? Edit { get; init; }
    internal string SatisfiedLabel => Edit == null ? "已是所需状态，无需切换。" : "内容已经相同，没有重复输入。";
    internal bool ReadOnly => Method == Mechanism.Highlight;
    internal bool AlreadySet => Edit is { } edit && edit.Before == edit.After || Method == Mechanism.Toggle && (Command.Action, Checked) is
        (DesktopAction.Check, ToggleState.On) or (DesktopAction.Uncheck, ToggleState.Off);
    internal bool CanRunWithConsent => Method is Mechanism.Fill or Mechanism.StandardEdit or Mechanism.Scroll or Mechanism.BoardMove ||
        Method == Mechanism.Toggle && (Command.Action != DesktopAction.Click || Checked == ToggleState.Off);
    internal string Label => Method switch
    {
        Mechanism.Toggle => Checked == ToggleState.Off ? $"勾选「{Command.Value}」" : $"取消勾选「{Command.Value}」",
        Mechanism.BoardMove => $"落子 {BoardPoint.Parse(Command.Value)?.MoveLabel}",
        Mechanism.Highlight when Id.Length == 0 && Board == null => $"大致位置 · {Command.Value}",
        Mechanism.Scroll => Command.Value == "up" ? "向上翻一页" : "向下翻一页",
        Mechanism.Navigate when Command.Action == DesktopAction.Scroll => Command.Value == "up" ? "按 Page Up 翻页" : "按 Page Down 翻页",
        _ => Command.Label
    };
}

internal sealed partial class DesktopTarget
{
    public readonly nint Handle;
    public readonly int Pid;

    [DllImport("user32.dll")] static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] static extern nint GetShellWindow();

    // The screen is the model's coordinate system. The foreground HWND is
    // only the current destination of a verified action. Never use the UIA
    // desktop root as a write destination or walk all of its descendants.
    internal bool Desktop { get; }
    internal bool Background { get; }
    internal static DesktopTarget ForDesktop(nint foreground)
    {
        if (foreground == 0 || foreground == GetDesktopWindow() || foreground == GetShellWindow() ||
            !IsWindowVisible(foreground) || IsIconic(foreground) ||
            GetWindowThreadProcessId(foreground,out var pid) == 0 || pid == Environment.ProcessId)
            return new(GetDesktopWindow(),true,true);
        return new(foreground,true,false);
    }

    public DesktopTarget(nint handle) : this(handle,false,false) { }
    DesktopTarget(nint handle,bool desktop,bool background)
    {
        Handle = handle;
        Desktop = desktop;
        Background = background;
        GetWindowThreadProcessId(handle, out Pid);
        if (!background && (Pid <= 0 || Pid == Environment.ProcessId || !Visible))
            throw new InvalidOperationException();
    }

    public bool Visible => Background ? !DesktopScreen.Bounds.IsEmpty :
        IsWindowVisible(Handle) && !IsIconic(Handle) &&
        GetWindowThreadProcessId(Handle, out var pid) != 0 && pid == Pid;

    public Rect Frame => Background ? DesktopScreen.Bounds :
        Visible && GetWindowRect(Handle,out var box) && box.Right > box.Left && box.Bottom > box.Top
            ? box.Rect : Rect.Empty;

    static System.Windows.Automation.Condition Query(DesktopCommand command) => command.Action switch
    {
        DesktopAction.Fill or DesktopAction.Append or DesktopAction.NewLine or DesktopAction.ReplaceLast => new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)),
        DesktopAction.Scroll => new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true),
        DesktopAction.Click or DesktopAction.Check or DesktopAction.Uncheck =>
            new PropertyCondition(AutomationElement.NameProperty, command.Value, PropertyConditionFlags.IgnoreCase),
        _ => throw new InvalidOperationException()
    };

    static bool Named(AutomationElement.AutomationElementInformation info, string name) =>
        string.Equals(info.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);

    static Mechanism? ActionFor(AutomationElement item, ControlType type)
    {
        if (type == ControlType.CheckBox && item.TryGetCurrentPattern(TogglePattern.Pattern, out _))
            return Mechanism.Toggle;
        if ((type == ControlType.Button || type == ControlType.Hyperlink || type == ControlType.MenuItem) &&
            item.TryGetCurrentPattern(InvokePattern.Pattern, out _)) return Mechanism.Invoke;
        if ((type == ControlType.RadioButton || type == ControlType.TabItem || type == ControlType.ListItem ||
             type == ControlType.TreeItem) && item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _))
            return Mechanism.Select;
        if ((type == ControlType.ComboBox || type == ControlType.MenuItem) &&
            item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _)) return Mechanism.Expand;
        return null;
    }

    internal ControlSnapshot Controls(CancellationToken ct, string? label = null, bool popupOnly = false) =>
        ControlReader.Read(this, true, ct, label, popupOnly:popupOnly);

    internal string[] CueNames(CancellationToken ct) => Background ? [] : Controls(ct).Names;

    internal Rect[] Obstacles(CancellationToken ct) =>
        Background ? [] : ControlReader.Read(this, false, ct).Obstacles;

    internal DesktopMatch Ordinal(string label, int index, bool popupOnly, MarkerShape shape,
        string? note, CancellationToken ct)
    {
        var point = new DesktopCommand(DesktopAction.Point, label, Shape: shape, Note: note);
        var selected = Controls(ct,label,popupOnly).Ordinal(point, index, popupOnly);
        return Revalidate(selected, popupOnly, ct) ? selected : throw new InvalidOperationException("Control changed");
    }

    internal DesktopMatch Adjacent(DesktopMatch previous, bool above, bool popupOnly, CancellationToken ct)
    {
        if (!Owns(previous)) throw new InvalidOperationException("No reference in this window");
        var selected = Controls(ct,previous.Command.Value,popupOnly).Adjacent(previous, above, popupOnly);
        return Revalidate(selected, popupOnly, ct) ? selected : throw new InvalidOperationException("Control changed");
    }

    bool Owns(DesktopMatch match) => !Background && match.ReadOnly && match.Origin is { } origin &&
        origin.Scope.Handle == Handle && origin.Scope.Pid == Pid && origin.Scope.Desktop == Desktop;

    internal bool Revalidate(DesktopMatch match, bool popupOnly, CancellationToken ct)
    {
        if (!Owns(match)) return false;
        try { return Controls(ct,match.Command.Value,popupOnly).Revalidate(match, popupOnly); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or
            System.ComponentModel.Win32Exception or ElementNotAvailableException or COMException) { return false; }
    }

    // Only read-only highlights may expose a list of ambiguous matches. A
    // numbered selection does not weaken Find's unique-target rule for writes.
    internal DesktopMatch[] PointCandidates(DesktopCommand command, CancellationToken ct, Rect? projected = null)
    {
        if (command.Action != DesktopAction.Point) throw new InvalidOperationException();
        var points = new List<DesktopMatch>();
        var result = Find(command, ct, points, projected:projected).Match;
        return points.Count == 0 ? [result] : points.ToArray();
    }

    // Run UI Automation on a worker. Only inspect descendants of the selected window.
    (DesktopMatch Match, AutomationElement? Element) Find(DesktopCommand command, CancellationToken ct,
        List<DesktopMatch>? points = null, EditorDraft? prior = null, Rect? projected = null)
    {
        ct.ThrowIfCancellationRequested();
        var frame = Frame;
        if (frame.IsEmpty) throw new InvalidOperationException();
        if (Background)
        {
            if (command is { Action: DesktopAction.Point, Point: { } at })
                return (new(command,frame,DesktopScreen.Mark(at),[],Mechanism.Highlight),null);
            throw new InvalidOperationException("Bring an application to the foreground first");
        }
        if (command.Action is DesktopAction.Point or DesktopAction.Click &&
            BoardPoint.Parse(command.Value) is { } cell &&
            (command.Value.StartsWith("棋盘",StringComparison.Ordinal) || BrowserWindow.IsBrowser(this,true)))
            return (BoardPage.Read(this,ct).Locate(cell,command),null);
        if (command.Action == DesktopAction.Point)
        {
            // An exact read-only query doesn't compete with unrelated names
            // for table space. An interrupted traversal still fails closed.
            var table = ControlReader.Read(this, true, ct, command.Value);
            var marks = table.Points(command);
            if (table.Scope.Frame != frame) throw new InvalidOperationException("Window moved");
            if (marks.Length == 0)
            {
                if (command.Point is not { } pixel) throw new InvalidOperationException("No matching control");
                var area = Desktop ? projected ?? DesktopScreen.Mark(pixel) : WindowNavigation.Mark(Handle, pixel);
                return (new(command, frame, area, [], Mechanism.Highlight), null);
            }
            if (marks.Length > 1 && points == null) throw new InvalidOperationException("Ambiguous highlight");
            points?.AddRange(marks);
            return (marks[0], null);
        }
        if (!InputSurface.Available(Handle))
            throw new InvalidOperationException("The target window is blocked");
        if (command.Action == DesktopAction.Key)
        {
            if (!DesktopCommand.AllowedKey(command.Value)) throw new InvalidOperationException();
            return (new(command, frame, frame, [], Mechanism.Navigate), null);
        }
        var root = AutomationElement.FromHandle(Handle);
        if (root.Current.ProcessId != Pid) throw new InvalidOperationException();
        var scroll = command.Action == DesktopAction.Scroll;
        var candidates = root.FindAll(scroll ? TreeScope.Subtree : TreeScope.Descendants, Query(command));
        if (candidates.Count > 80) throw new InvalidOperationException();
        if (command.WritesText) return FindEditor(command,ct,candidates,frame,prior);
        AutomationElement? found = null;
        DesktopMatch? match = null;
        foreach (AutomationElement item in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var info = item.Current;
            if (info.ProcessId != Pid || info.IsOffscreen || info.IsPassword || !info.IsEnabled) continue;
            var bounds = info.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width < 3 || bounds.Height < 3 || !frame.Contains(bounds)) continue;
            var type = info.ControlType;
            ToggleState? state = null;
            double? percent = null, viewSize = null;
            Mechanism method;
            if (scroll)
            {
                if (!item.TryGetCurrentPattern(ScrollPattern.Pattern, out var pattern)) continue;
                var view = ((ScrollPattern)pattern).Current;
                if (!view.VerticallyScrollable) continue;
                method = Mechanism.Scroll;
                percent = view.VerticalScrollPercent;
                viewSize = view.VerticalViewSize;
                if (percent is not (>= 0 and <= 100) || viewSize is not (> 0 and <= 100))
                    throw new InvalidOperationException("Unmeasurable scroll position");
            }
            else
            {
                if (!Named(info, command.Value)) continue;
                if (type == ControlType.Text || type == ControlType.TitleBar || type == ControlType.Window) continue;
                if (command.Action is DesktopAction.Click or DesktopAction.Check or DesktopAction.Uncheck &&
                    ActionFor(item, type) is { } known)
                {
                    method = known;
                    if (command.Action != DesktopAction.Click && known != Mechanism.Toggle) continue;
                    if (known == Mechanism.Toggle)
                    {
                        state = ((TogglePattern)item.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState;
                        if (state == ToggleState.Indeterminate) continue;
                    }
                }
                else continue;
            }
            if (found != null) throw new InvalidOperationException();
            found = item;
            match = new DesktopMatch(command, frame, bounds, item.GetRuntimeId(), method, state, percent, type == ControlType.CheckBox)
                {
                    ScrollViewSize = viewSize
                };
        }
        if (Frame != frame) throw new InvalidOperationException();
        if (match != null && found != null) return (match, found);
        if (scroll && command.Value is "up" or "down") return (new(command, frame, frame, [], Mechanism.Navigate), null);
        throw new InvalidOperationException();
    }

    public DesktopMatch Locate(DesktopCommand command, CancellationToken ct) => Locate(command,ct,null);

    internal DesktopMatch Locate(DesktopCommand command, CancellationToken ct, EditorDraft? prior)
    {
        if (command.Action == DesktopAction.Point) return Find(command,ct).Match;
        var scope = ControlScope.Read(this);
        if (command.Action != DesktopAction.Key) ChromiumAccessibility.Prepare(this,scope,ct);
        var result = Find(command,ct,prior:prior).Match;
        if (ControlScope.Read(this) != scope) throw new InvalidOperationException("Window changed during lookup");
        return result with { Scope = scope };
    }

    public Applied Commit(DesktopMatch expected, nint bar, uint? providerTick, DesktopDispatch.Ticket dispatch)
    {
        var ct = dispatch.Token;
        if (expected.ReadOnly || expected.AlreadySet) throw new InvalidOperationException();
        if (expected.Method == Mechanism.BoardMove)
            return BoardMove.Play(this,expected,bar,providerTick,dispatch);
        var (current, element) = Find(expected.Command, ct, prior:expected.Edit?.Prior);
        if (!current.Id.SequenceEqual(expected.Id)) throw new InvalidOperationException("Control identity changed");
        if (current.Bounds != expected.Bounds || current.Frame != expected.Frame)
            throw new InvalidOperationException("Control moved");
        if (current.Checked != expected.Checked || current.Method != expected.Method ||
            current.ScrollPercent != expected.ScrollPercent) throw new InvalidOperationException("Control state changed");
        if (current.ScrollViewSize != expected.ScrollViewSize || current.SearchInput != expected.SearchInput ||
            expected.Scope != ControlScope.Read(this) ||
            expected.BrowserOnly && !BrowserWindow.IsBrowser(this))
            throw new InvalidOperationException("Application or scroll container changed");
        if (expected.Method == Mechanism.Navigate)
            return WindowNavigation.Navigate(this, expected, bar, dispatch);
        if (element == null) throw new InvalidOperationException();
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (Frame != expected.Frame) throw new InvalidOperationException("Window moved before dispatch");
            var info = element.Current;
            if (info.IsOffscreen) throw new InvalidOperationException("Control offscreen before dispatch");
            if (info.BoundingRectangle != expected.Bounds) throw new InvalidOperationException("Bounds changed before dispatch");
            if (!info.IsEnabled || info.IsPassword) throw new InvalidOperationException("Control unavailable before dispatch");
            if (!InputSurface.Available(Handle) || ControlScope.Read(this) != expected.Scope)
                throw new InvalidOperationException("Target is disabled, obscured by a modal dialog or moved");
            var owner = GetForegroundWindow();
            if (owner != bar && (owner != Handle || providerTick == null || LastInputTick() != providerTick))
                throw new InvalidOperationException("Foreground changed before dispatch");
            if (expected.TaskStamp is { } task && WindowCatalog.TitleStamp(this) != task.Title)
                throw new InvalidOperationException("Task document changed before dispatch");
            if (dispatch.Issued) dispatch.CheckInput(); // A text provider may block again after Claim.
            ct.ThrowIfCancellationRequested();
        }
        Applied Result(Func<bool> verify, string message)
        {
            // Some UIA providers post their changes to another thread. Read
            // back for a short time without issuing a second action.
            for (int attempt = 0; attempt < 12; attempt++)
            {
                if (ct.IsCancellationRequested || Frame != expected.Frame) break;
                if (verify()) return new(Outcome.Done, message);
                ct.WaitHandle.WaitOne(35);
            }
            return new(Outcome.Unverified, "已发出操作，请核对应用中的结果");
        }
        switch (expected.Method)
        {
            case Mechanism.StandardEdit:
            case Mechanism.Fill:
                return WriteEditor(expected,current,element,Check,dispatch);
            case Mechanism.Toggle:
                var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
                if (toggle.Current.ToggleState != expected.Checked) throw new InvalidOperationException();
                Check();
                dispatch.Claim();
                return ToggleReceipt.AfterClaim(expected, toggle.Toggle, () => toggle.Current.ToggleState,
                    () => Locate(expected.Command,ct), () => Frame == expected.Frame,ct);
            case Mechanism.Select:
                var select = (SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern);
                Check();
                dispatch.Claim();
                select.Select();
                return Result(() => select.Current.IsSelected, "已核对选中状态");
            case Mechanism.Expand:
                var expand = (ExpandCollapsePattern)element.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                Check();
                dispatch.Claim();
                expand.Expand();
                return Result(() => expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded, "已核对展开状态");
            case Mechanism.Scroll:
                var scroll = (ScrollPattern)element.GetCurrentPattern(ScrollPattern.Pattern);
                Check();
                dispatch.Claim();
                scroll.Scroll(ScrollAmount.NoAmount, expected.Command.Value == "up" ? ScrollAmount.LargeDecrement : ScrollAmount.LargeIncrement);
                double? position = null;
                var receipt = Result(() =>
                {
                    var after = scroll.Current;
                    if (!after.VerticallyScrollable || after.VerticalViewSize != expected.ScrollViewSize ||
                        after.VerticalScrollPercent is not (>= 0 and <= 100)) return false;
                    position = after.VerticalScrollPercent;
                    return expected.Command.Value == "up" ? position < expected.ScrollPercent : position > expected.ScrollPercent;
                }, "已核对滚动位置");
                return receipt.Outcome == Outcome.Done ? receipt with { VerifiedScrollPercent = position } : receipt;
            case Mechanism.Invoke:
                var button = (InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern);
                Check();
                dispatch.Claim();
                button.Invoke();
                return new(Outcome.Unverified, "已请求点击，请核对应用中的结果") { CanReview = true };
            default: throw new InvalidOperationException();
        }
    }
}
