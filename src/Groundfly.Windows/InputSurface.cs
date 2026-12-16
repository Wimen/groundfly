using System.Runtime.InteropServices;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Test the authorized HWND itself. A dialog has its own root and requires
// its own authorization. Never follow its owner or redirect input to a popup.
internal static class InputSurface
{
    const uint Parent = 1, Root = 2, EnabledPopup = 6, Cloaked = 14;
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out uint value, uint size);

    internal static bool Available(nint hwnd) => Available(hwnd, out _);

    internal static bool Available(nint hwnd, out bool blockedByPopup)
    {
        blockedByPopup = false;
        if (hwnd == 0 || !DesktopScreen.CanInteract() || !IsWindowVisible(hwnd)) return false;
        var root = GetAncestor(hwnd, Root); // GA_ROOT stops before the owner.
        if (root == 0 || IsIconic(root) ||
            DwmGetWindowAttribute(root, Cloaked, out uint cloaked, sizeof(uint)) != 0 || cloaked != 0) return false;

        // Child EDIT controls can still report enabled under a disabled parent.
        for (int depth = 0; hwnd != root; depth++)
        {
            if (depth >= 64 || !IsWindowEnabled(hwnd)) return false;
            hwnd = GetAncestor(hwnd, Parent);
        }
        if (IsWindowEnabled(root)) return true;

        // Modeless palettes and tooltips can be enabled popups too. Only
        // diagnose a blocking popup when Windows has disabled the owner.
        var popup = GetWindow(root, EnabledPopup);
        blockedByPopup = popup != 0 && popup != root && IsWindowEnabled(popup) && IsWindowVisible(popup);
        return false;
    }
}
