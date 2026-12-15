using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Multiline EDIT controls can expose TextPattern but no writable ValuePattern.
// The standard EDIT messages below are bounded and sent only to the checked
// child control. They do not use the clipboard or the global keyboard.
internal static class ClassicEdit
{
    const uint Text = 0x000D, TextLength = 0x000E, ReplaceSelection = 0x00C2, AbortIfHung = 2;
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint Query(nint hwnd, uint msg, nuint count, [Out] StringBuilder? buffer, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint Replace(nint hwnd, uint msg, nuint undo, string value, uint flags, uint timeout, out nuint result);

    static bool Eligible(DesktopTarget target, nint hwnd)
    {
        if (hwnd == 0 || !target.Visible || !IsChild(target.Handle, hwnd) || !IsWindowVisible(hwnd) ||
            !IsWindowEnabled(hwnd) || GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != target.Pid) return false;
        var name = new StringBuilder(40);
        if (GetClassName(hwnd, name, name.Capacity) < 1 || !name.ToString().Equals("Edit", StringComparison.OrdinalIgnoreCase))
            return false;
        // Exclude ES_PASSWORD and ES_READONLY.
        return (GetStyle(hwnd, -16) & 0x0820) == 0;
    }

    internal static bool Empty(DesktopTarget target, nint hwnd) => Eligible(target, hwnd) &&
        Query(hwnd, TextLength, 0, null, AbortIfHung, 500, out var length) != 0 && length == 0;

    internal static bool Fill(DesktopTarget target, AutomationElement item, string value, Action check, CancellationToken ct)
    {
        nint hwnd = item.Current.NativeWindowHandle;
        if (item.Current.IsPassword || !Empty(target, hwnd)) throw new InvalidOperationException();
        check();
        ct.ThrowIfCancellationRequested();
        if (Replace(hwnd, ReplaceSelection, 1, value, AbortIfHung, 650, out _) == 0) return false;
        if (!Eligible(target, hwnd) || item.Current.IsPassword) return false;
        var text = new StringBuilder(value.Length + 2);
        return Query(hwnd, Text, (nuint)text.Capacity, text, AbortIfHung, 500, out var n) != 0 &&
            n == (nuint)value.Length && text.ToString() == value;
    }
}
