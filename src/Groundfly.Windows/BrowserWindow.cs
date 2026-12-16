using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal static class BrowserWindow
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint window, StringBuilder name, int limit);

    // Do not use the title, a web page's accessibility name or a user-supplied path
    // to infer whether Ctrl+F means "find in page".
    internal static bool IsBrowser(DesktopTarget target, bool chromiumOnly = false)
    {
        if (target.Background || !target.Visible) return false;
        try
        {
            var windowClass = new StringBuilder(256);
            if (GetClassName(target.Handle, windowClass, windowClass.Capacity) == 0) return false;
            using var process = Process.GetProcessById(target.Pid);
            var module = process.MainModule;
            if (module == null) return false;
            var file = Path.GetFileName(module.FileName).ToLowerInvariant();
            var product = module.FileVersionInfo.ProductName;
            var known = (windowClass.ToString(), file) switch
            {
                ("Chrome_WidgetWin_1", "msedge.exe") => product == "Microsoft Edge",
                ("Chrome_WidgetWin_1", "chrome.exe") => product is "Google Chrome" or "Chromium" or "Google Chrome for Testing",
                ("MozillaWindowClass", "firefox.exe") when !chromiumOnly => product is "Firefox" or "Mozilla Firefox",
                _ => false
            };
            return known && !process.HasExited && GetWindowThreadProcessId(target.Handle,out var pid) != 0 && pid == target.Pid;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or
            ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }
}
