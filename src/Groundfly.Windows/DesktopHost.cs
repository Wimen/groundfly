using System.Windows;
using System.Windows.Interop;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// The resident UI is just a non-activating dock. It observes no pixels or
// microphone samples and never enumerates the user's open windows at launch.
internal sealed class DesktopHost
{
    const int Summon = 0x4746;
    readonly DesktopDispatch dispatch = new();
    readonly FloatingDock dock;
    DesktopBar? bar;
    ConnectionDialog? settings;
    bool quitting;
    nint Handle => new WindowInteropHelper(dock).Handle;

    internal DesktopHost()
    {
        dock = new FloatingDock(Open, Preferences, Quit);
        dock.SourceInitialized += (_,_) =>
        {
            var hwnd = Handle;
            var registered = RegisterHotKey(hwnd,Summon,0x4003,0x47);
            HwndSource.FromHwnd(hwnd).AddHook(Shortcut);
            if (!registered) dock.ShortcutUnavailable();
            dock.Closed += (_,_) =>
            {
                if (registered) UnregisterHotKey(hwnd,Summon);
            };
        };
    }

    internal bool Start()
    {
        // A process launched with a selected provider or a supplied credential
        // never silently falls back to a different, saved account.
        if (!new[] { "GROUNDFLY_PROVIDER", "DASHSCOPE_API_KEY", "MOSS_API_KEY" }
            .Any(k => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k))))
            CloudProfile.Override = ProfileStore.Load();
        if (CloudProfile.Current(out _) == null && !Configure(true)) return false;
        Application.Current.MainWindow = dock;
        dock.Show();
        return true;
    }

    bool Configure(bool first)
    {
        settings = new ConnectionDialog { FirstRun = first, ShowInTaskbar = true, Topmost = true };
        try { return settings.ShowDialog() == true && CloudProfile.Current(out _) != null; }
        finally { settings = null; }
    }

    void Preferences()
    {
        if (bar != null || settings != null) return;
        dock.Hide();
        try { Configure(false); }
        finally { if (!quitting) dock.Show(); }
    }

    nint Shortcut(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if (message != 0x0312 || w != Summon) return 0;
        handled = true;
        if (settings != null) settings.Activate();
        else if (bar != null) bar.Close();
        else Open(GetForegroundWindow(),false);
        return 0;
    }

    bool Open(nint foreground,bool voice)
    {
        if (bar != null || settings != null || quitting) return false;
        try
        {
            var current = new DesktopBar(DesktopTarget.ForDesktop(foreground),dock.Anchor,dispatch);
            bar = current;
            current.Closed += (_,_) =>
            {
                bar = null;
                if (!quitting) dock.Show();
            };
            dock.Hide();
            current.Show();
            if (!current.IsActive && !current.Activate()) { current.Close(); return false; }
            if (voice) current.BeginVoice();
            return true;
        }
        catch (Exception)
        {
            bar?.Close();
            bar = null;
            if (!quitting) dock.Show();
            return false;
        }
    }

    void Quit()
    {
        quitting = true;
        bar?.Close();
        settings?.Close();
        Application.Current.Shutdown();
    }
}
