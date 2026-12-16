using System.Windows;
using System.Windows.Interop;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// The resident UI is just a non-activating dock. It observes no pixels or
// microphone samples and never enumerates the user's open windows at launch.
internal sealed class DesktopHost
{
    const int Summon = 0x4746, Setup = 0x4747;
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
            // The dock itself never takes focus away from the target app.
            var setup = RegisterHotKey(hwnd,Setup,0x4007,0x47);
            dock.SettingsShortcut(setup);
            HwndSource.FromHwnd(hwnd).AddHook(Shortcut);
            if (!registered) dock.ShortcutUnavailable();
            dock.Closed += (_,_) =>
            {
                if (registered) UnregisterHotKey(hwnd,Summon);
                if (setup) UnregisterHotKey(hwnd,Setup);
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
        Application.Current.MainWindow = dock;
        ShowDock();
        return true;
    }

    void ShowDock()
    {
        if (quitting) return;
        dock.SetConfigured(CloudProfile.Current(out _) != null);
        dock.Show();
    }

    void Preferences()
    {
        if (bar != null || settings != null || quitting) return;
        settings = new ConnectionDialog
        {
            FirstRun = CloudProfile.Current(out _) == null,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true, Topmost = true
        };
        dock.Hide();
        try { settings.ShowDialog(); }
        finally
        {
            settings = null;
            // Save, cancellation and removal all return to the same dock.
            // None of them start a microphone or desktop share.
            ShowDock();
        }
    }

    nint Shortcut(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if (message != 0x0312 || w != Summon && w != Setup) return 0;
        handled = true;
        if (settings != null) settings.Activate();
        else if (w == Setup) Preferences();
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
                ShowDock();
                if (!quitting && current.DockNotice is { } notice) dock.ShowNotice(notice);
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
            ShowDock();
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
