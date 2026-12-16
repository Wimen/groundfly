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
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    internal static Rect WorkArea(nint hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) ? info.Work.Rect : Rect.Empty;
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

internal enum Mechanism { Highlight, Fill, StandardEdit, Toggle, Invoke, Select, Expand, Scroll, Navigate }

internal sealed record DesktopMatch(DesktopCommand Command, Rect Frame, Rect Bounds, int[] Id,
    Mechanism Method, ToggleState? Checked = null, double? ScrollPercent = null, bool IsCheckbox = false)
{
    internal bool ReadOnly => Method == Mechanism.Highlight;
    internal bool AlreadySet => Method == Mechanism.Toggle && (Command.Action, Checked) is
        (DesktopAction.Check, ToggleState.On) or (DesktopAction.Uncheck, ToggleState.Off);
    internal bool CanRunWithConsent => Method is Mechanism.Fill or Mechanism.Scroll ||
        Method == Mechanism.Toggle && (Command.Action != DesktopAction.Click || Checked == ToggleState.Off);
    internal string Label => Method switch
    {
        Mechanism.Toggle => Checked == ToggleState.Off ? $"勾选「{Command.Value}」" : $"取消勾选「{Command.Value}」",
        Mechanism.Highlight when Id.Length == 0 => $"大致位置 · {Command.Value}",
        Mechanism.Navigate when Command.Action == DesktopAction.Scroll => Command.Value == "up" ? "按 Page Up 翻页" : "按 Page Down 翻页",
        _ => Command.Label
    };
}

internal sealed class DesktopTarget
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
        DesktopAction.Fill => new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)),
        DesktopAction.Scroll => new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true),
        DesktopAction.Point or DesktopAction.Click or DesktopAction.Check or DesktopAction.Uncheck =>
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

    // Optional local matching while partial speech is arriving. Never read
    // an edit's value or send this vocabulary to a cloud service. The match
    // must still resolve to a unique, visible control at display time.
    internal string[] CueNames(CancellationToken ct) =>
        LocalControls(true, ct).Where(c => c.Label != null).Select(c => c.Label!).ToArray();

    // For layout we only query rectangles, including disabled controls.
    // Keep labels off adjacent buttons without collecting any displayed text.
    internal Rect[] Obstacles(CancellationToken ct) =>
        LocalControls(false, ct).Select(c => c.Box).ToArray();

    (string? Label, Rect Box)[] LocalControls(bool labels, CancellationToken ct)
    {
        var frame = Frame;
        if (Background || frame.IsEmpty) return [];
        var root = AutomationElement.FromHandle(Handle);
        var types = new[] { ControlType.Edit, ControlType.CheckBox, ControlType.Button, ControlType.Group,
            ControlType.ComboBox, ControlType.MenuItem, ControlType.TabItem, ControlType.RadioButton };
        if (!labels) types = [..types, ControlType.Text];
        var query = new OrCondition(types.Select(type =>
            new PropertyCondition(AutomationElement.ControlTypeProperty,type)).ToArray());
        var controls = new List<(string?, Rect)>();
        var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = TreeScope.Element };
        request.Add(AutomationElement.ProcessIdProperty);
        request.Add(AutomationElement.IsPasswordProperty);
        request.Add(AutomationElement.IsEnabledProperty);
        request.Add(AutomationElement.IsOffscreenProperty);
        request.Add(AutomationElement.BoundingRectangleProperty);
        if (labels) request.Add(AutomationElement.NameProperty);
        using var cache = request.Activate();
        var items = root.FindAll(TreeScope.Descendants,query);
        if (items.Count > 120) return [];
        foreach (AutomationElement item in items)
        {
            ct.ThrowIfCancellationRequested();
            var info = item.Cached;
            var box = info.BoundingRectangle;
            if (info.ProcessId != Pid || info.IsOffscreen || box.IsEmpty || !frame.Contains(box)) continue;
            if (!labels)
            {
                if (box.Width * box.Height < frame.Width * frame.Height * .16) controls.Add((null, box));
            }
            else if (!info.IsPassword && info.IsEnabled && info.Name?.Trim() is { Length: >= 2 and <= 64 } name)
                controls.Add((name, box));
        }
        return frame == Frame ? controls.ToArray() : [];
    }

    // Only read-only highlights may expose a list of ambiguous matches. A
    // numbered selection does not weaken Find's unique-target rule for writes.
    internal DesktopMatch[] PointCandidates(DesktopCommand command, CancellationToken ct)
    {
        if (command.Action != DesktopAction.Point) throw new InvalidOperationException();
        var points = new List<DesktopMatch>();
        var result = Find(command, ct, points).Match;
        return points.Count == 0 ? [result] : points.OrderBy(m => m.Bounds.Top).ThenBy(m => m.Bounds.Left).ToArray();
    }

    // Run UI Automation on a worker. Only inspect descendants of the selected window.
    (DesktopMatch Match, AutomationElement? Element) Find(DesktopCommand command, CancellationToken ct, List<DesktopMatch>? points = null)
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
        // Models sometimes append the role to a visible field label.
        // Only point operations can use this fallback. A click or edit
        // must still match exactly, including any role in the actual label.
        if (candidates.Count == 0 && command.Action == DesktopAction.Point)
        {
            var label = command.Value;
            foreach (var suffix in new[] { "输入框", "复选框", "文本框", "编辑框", "按钮", "一栏", "选项", "框", "栏" })
            {
                if (!label.EndsWith(suffix,StringComparison.Ordinal) || label.Length - suffix.Length < 2) continue;
                var candidate = command with { Value = label[..^suffix.Length].TrimEnd() };
                var alternatives = root.FindAll(TreeScope.Descendants,Query(candidate));
                if (alternatives.Count is 0 or > 80) continue;
                candidates = alternatives;
                command = candidate;
                break;
            }
        }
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
            double? percent = null;
            Mechanism method;
            if (command.Action == DesktopAction.Fill)
            {
                if (command.Target != null && !Named(info, command.Target)) continue;
                if (item.TryGetCurrentPattern(ValuePattern.Pattern, out var p))
                {
                    var value = ((ValuePattern)p).Current;
                    if (value.IsReadOnly || value.Value.Length != 0) continue;
                    method = Mechanism.Fill;
                }
                else if (ClassicEdit.Empty(this, info.NativeWindowHandle)) method = Mechanism.StandardEdit;
                else continue;
            }
            else if (scroll)
            {
                if (!item.TryGetCurrentPattern(ScrollPattern.Pattern, out var pattern)) continue;
                var view = ((ScrollPattern)pattern).Current;
                if (!view.VerticallyScrollable) continue;
                method = Mechanism.Scroll;
                percent = view.VerticalScrollPercent;
            }
            else
            {
                if (!Named(info, command.Value)) continue;
                if (type == ControlType.Text || type == ControlType.TitleBar || type == ControlType.Window) continue;
                if (command.Action == DesktopAction.Point) method = Mechanism.Highlight;
                else if (command.Action is DesktopAction.Click or DesktopAction.Check or DesktopAction.Uncheck &&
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
            if (found != null && points == null) throw new InvalidOperationException();
            found = item;
            match = new DesktopMatch(command, frame, bounds, item.GetRuntimeId(), method, state, percent, type == ControlType.CheckBox);
            points?.Add(match);
        }
        if (Frame != frame) throw new InvalidOperationException();
        if (match != null && found != null) return (match, found);
        if (scroll && command.Value is "up" or "down") return (new(command, frame, frame, [], Mechanism.Navigate), null);
        // Coordinates can annotate a canvas but never authorize an arbitrary click.
        if (command.Action == DesktopAction.Point && candidates.Count == 0 && command.Point is { } point)
            return (new(command, frame, Desktop ? DesktopScreen.Mark(point) : WindowNavigation.Mark(Handle, point), [], Mechanism.Highlight), null);
        throw new InvalidOperationException();
    }

    public DesktopMatch Locate(DesktopCommand command, CancellationToken ct) => Find(command, ct).Match;

    public Applied Commit(DesktopMatch expected, nint bar, uint? providerTick, DesktopDispatch.Ticket dispatch)
    {
        var ct = dispatch.Token;
        if (expected.ReadOnly || expected.AlreadySet) throw new InvalidOperationException();
        var (current, element) = Find(expected.Command, ct);
        if (!current.Id.SequenceEqual(expected.Id)) throw new InvalidOperationException("Control identity changed");
        if (current.Bounds != expected.Bounds || current.Frame != expected.Frame)
            throw new InvalidOperationException("Control moved");
        if (current.Checked != expected.Checked || current.Method != expected.Method ||
            current.ScrollPercent != expected.ScrollPercent) throw new InvalidOperationException("Control state changed");
        if (expected.Method == Mechanism.Navigate)
        {
            WindowNavigation.Navigate(this, expected, bar, dispatch);
            return new(Outcome.Unverified, "按键已发送，请核对结果") { CanReview = true };
        }
        if (element == null) throw new InvalidOperationException();
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (Frame != expected.Frame) throw new InvalidOperationException("Window moved before dispatch");
            var info = element.Current;
            if (info.IsOffscreen) throw new InvalidOperationException("Control offscreen before dispatch");
            if (info.BoundingRectangle != expected.Bounds) throw new InvalidOperationException("Bounds changed before dispatch");
            if (!info.IsEnabled || info.IsPassword) throw new InvalidOperationException("Control unavailable before dispatch");
            var owner = GetForegroundWindow();
            if (owner != bar && (owner != Handle || providerTick == null || LastInputTick() != providerTick))
                throw new InvalidOperationException("Foreground changed before dispatch");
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
                return ClassicEdit.Fill(this, element, expected.Command.Value, Check, dispatch)
                    ? new(Outcome.Done, "已核对输入内容") : new(Outcome.Unverified, "已请求输入，请核对结果");
            case Mechanism.Fill:
                var edit = (ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern);
                if (edit.Current.IsReadOnly || edit.Current.Value.Length != 0) throw new InvalidOperationException();
                Check();
                dispatch.Claim();
                edit.SetValue(expected.Command.Value);
                return Result(() => edit.Current.Value == expected.Command.Value, "已核对输入内容");
            case Mechanism.Toggle:
                var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
                if (toggle.Current.ToggleState != expected.Checked) throw new InvalidOperationException();
                Check();
                dispatch.Claim();
                toggle.Toggle();
                var desired = expected.Checked == ToggleState.Off ? ToggleState.On : ToggleState.Off;
                return Result(() => toggle.Current.ToggleState == desired, "已核对勾选状态");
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
                return Result(() => scroll.Current.VerticalScrollPercent != expected.ScrollPercent, "已核对滚动位置");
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
