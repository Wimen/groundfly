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

    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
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

internal sealed record DesktopMatch(DesktopCommand Command, Rect Frame, Rect Bounds, int[] Id, ToggleState? Checked);

internal sealed class DesktopTarget
{
    public readonly nint Handle;
    public readonly int Pid;

    public DesktopTarget(nint handle)
    {
        Handle = handle;
        GetWindowThreadProcessId(handle, out Pid);
        if (Pid <= 0 || Pid == Environment.ProcessId || !Visible) throw new InvalidOperationException();
    }

    public bool Visible => IsWindowVisible(Handle) && !IsIconic(Handle) &&
        GetWindowThreadProcessId(Handle, out var pid) != 0 && pid == Pid;

    public Rect Frame => Visible && GetWindowRect(Handle, out var window) ? window.Rect : Rect.Empty;

    // Called on a worker thread. Never enumerate the desktop root or read password fields.
    (DesktopMatch Match, AutomationElement Element) Find(DesktopCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (command.Action is not (DesktopAction.Fill or DesktopAction.Point or DesktopAction.Click)) throw new InvalidOperationException();
        var frame = Frame;
        if (frame.IsEmpty) throw new InvalidOperationException();
        var root = AutomationElement.FromHandle(Handle);
        var fill = command.Action == DesktopAction.Fill;
        var filter = fill
            ? new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)
            : new PropertyCondition(AutomationElement.NameProperty, command.Value, PropertyConditionFlags.IgnoreCase);
        var candidates = root.FindAll(TreeScope.Descendants, filter);
        if (candidates.Count > 60) throw new InvalidOperationException();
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
            if (fill)
            {
                if (command.Target != null && !string.Equals(info.Name, command.Target, StringComparison.OrdinalIgnoreCase)) continue;
                if (!item.TryGetCurrentPattern(ValuePattern.Pattern, out var p)) continue;
                var value = ((ValuePattern)p).Current;
                if (value.IsReadOnly || value.Value.Length != 0) continue;
            }
            else
            {
                if (!string.Equals(info.Name, command.Value, StringComparison.OrdinalIgnoreCase)) continue;
                if (type == ControlType.Text || type == ControlType.TitleBar || type == ControlType.Window) continue;
                if (command.Action == DesktopAction.Click)
                {
                    if (type == ControlType.CheckBox && item.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
                        state = ((TogglePattern)toggle).Current.ToggleState;
                    else if (type != ControlType.Button || !item.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                        continue;
                }
            }
            if (found != null) throw new InvalidOperationException();
            found = item;
            match = new DesktopMatch(command, frame, bounds, item.GetRuntimeId(), state);
        }
        if (match == null || found == null || Frame != frame) throw new InvalidOperationException();
        return (match, found);
    }

    public DesktopMatch Locate(DesktopCommand command, CancellationToken ct) => Find(command, ct).Match;

    public string Commit(DesktopMatch expected, nint bar, CancellationToken ct)
    {
        if (expected.Command.Action == DesktopAction.Point) throw new InvalidOperationException();
        var (current, element) = Find(expected.Command, ct);
        if (!current.Id.SequenceEqual(expected.Id) || current.Bounds != expected.Bounds ||
            current.Frame != expected.Frame || current.Checked != expected.Checked) throw new InvalidOperationException();
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (GetForegroundWindow() != bar || Frame != expected.Frame || element.Current.IsOffscreen ||
                element.Current.BoundingRectangle != expected.Bounds || !element.Current.IsEnabled || element.Current.IsPassword)
                throw new InvalidOperationException();
            ct.ThrowIfCancellationRequested();
        }
        if (expected.Command.Action == DesktopAction.Fill)
        {
            var edit = (ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern);
            Check();
            if (edit.Current.IsReadOnly || edit.Current.Value.Length != 0) throw new InvalidOperationException();
            ct.ThrowIfCancellationRequested();
            edit.SetValue(expected.Command.Value);
            return edit.Current.Value == expected.Command.Value ? "已核对输入内容" : "已请求输入，请核对结果";
        }
        if (expected.Checked is { } before)
        {
            var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
            Check();
            if (toggle.Current.ToggleState != before) throw new InvalidOperationException();
            ct.ThrowIfCancellationRequested();
            toggle.Toggle();
            return toggle.Current.ToggleState != before ? "已核对勾选状态" : "已请求切换，请核对结果";
        }
        var button = (InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern);
        Check();
        button.Invoke();
        return "已请求点击，请核对应用中的结果";
    }
}
