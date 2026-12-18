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
    QuickStartWindow? quickStart;
    bool shortcutAvailable, seenQuickStart;
    bool quitting;
    nint Handle => new WindowInteropHelper(dock).Handle;

#if GROUNDFLY_FIXTURES
    readonly bool typedFixture;
    internal DesktopHost(bool typedFixture=false)
#else
    internal DesktopHost()
#endif
    {
#if GROUNDFLY_FIXTURES
        this.typedFixture=typedFixture;
#endif
        dock = new FloatingDock((window,voice) => Open(window,voice,true), () => Preferences(true), Quit);
        dock.QuickStartItem.Visibility = Visibility.Visible;
        dock.QuickStartItem.Click += (_,_) => ShowQuickStart();
        dock.SourceInitialized += (_,_) =>
        {
            var hwnd = Handle;
            shortcutAvailable = RegisterHotKey(hwnd,Summon,0x4003,0x47);
            // The dock itself never takes focus away from the target app.
            var setup = RegisterHotKey(hwnd,Setup,0x4007,0x47);
            dock.SettingsShortcut(setup);
            HwndSource.FromHwnd(hwnd).AddHook(Shortcut);
            if (!shortcutAvailable) dock.ShortcutUnavailable();
            // Mark the host as closing before owned windows can restore it.
            // This also covers WM_CLOSE and an OS-initiated shutdown.
            dock.Closing += (_,_) =>
            {
                quitting = true;
                if (shortcutAvailable) UnregisterHotKey(hwnd,Summon);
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
        seenQuickStart = QuickStartWindow.Seen;
#if GROUNDFLY_FIXTURES
        if (typedFixture) return true;
#endif
        if (!seenQuickStart) ShowQuickStart();
        return true;
    }

    internal void Identify()
    {
        if (!quitting && bar == null && settings == null && quickStart == null && dock.IsVisible)
            dock.Identify();
    }

    void ShowQuickStart()
    {
        if (quitting || !dock.IsVisible || bar != null || settings != null || quickStart != null) return;
        var card = quickStart = new QuickStartWindow(dock,shortcutAvailable);
        card.CloseButton.Click += (_,_) => ClearQuickStart(true);
        card.QuickVoice.Click += (_,_) =>
        {
            if (!card.IsVisible || quickStart != card) return;
            if (dock.VoiceReady) Open(GetForegroundWindow(),true,true);
            else Preferences(true);
        };
        card.Closed += (_,_) => quickStart = null;
        card.Show();
    }

    void ClearQuickStart(bool clicked)
    {
        // A shortcut can hide the guide. Only a deliberate dock action
        // or closing the card acknowledges it for future launches.
        quickStart?.Close();
        if (clicked && !seenQuickStart) seenQuickStart = QuickStartWindow.MarkSeen();
    }

    void ShowDock()
    {
        if (quitting) return;
#if GROUNDFLY_FIXTURES
        dock.SetConfigured(CloudProfile.ForDesktop()!=null,typedFixture);
#else
        dock.SetConfigured(CloudProfile.ForDesktop()!=null);
#endif
        dock.Show();
    }

    void Preferences(bool clicked = false)
    {
        if (bar != null || settings != null || quitting) return;
        ClearQuickStart(clicked);
        settings = new ConnectionDialog
        {
            FirstRun = CloudProfile.ForDesktop() == null,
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
        if (quitting) return 0;
        if (settings != null) settings.Activate();
        else if (w == Setup) Preferences();
        else if (bar != null) bar.Close();
#if GROUNDFLY_FIXTURES
        else if (typedFixture) Open(GetForegroundWindow(),false);
#endif
        else Open(GetForegroundWindow(),true);
        return 0;
    }

    bool Open(nint foreground,bool voice,bool clicked = false)
    {
        if (bar != null || settings != null || quitting) return false;
#if GROUNDFLY_FIXTURES
        bool compose=typedFixture && !voice;
#else
        const bool compose=false;
#endif
        if (!compose && !dock.VoiceReady)
        {
            Preferences(clicked);
            return true;
        }
        ClearQuickStart(clicked);
        try
        {
            var current = new DesktopBar(DesktopTarget.ForDesktop(foreground),dock.Anchor,dispatch);
#if GROUNDFLY_FIXTURES
            if (compose)
            {
                if (!dock.VoiceReady) current.RequireVoiceSetup(() => ConfigureFromBar(current));
            }
            else
#endif
            current.PrepareVoiceEntry();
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
            if (!compose) current.BeginVoice();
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

#if GROUNDFLY_FIXTURES
    // Opening preferences from the microphone keeps the draft and desktop
    // target in place. A successful save does not start capture.
    bool ConfigureFromBar(DesktopBar current)
    {
        if (settings != null || quitting || current != bar || !current.IsVisible) return false;
        settings = new ConnectionDialog { Owner = current, FirstRun = true, ShowInTaskbar = false, Topmost = true };
        try { return settings.ShowDialog() == true && CloudProfile.ForDesktop() != null; }
        finally { settings = null; }
    }

#endif

    void Quit()
    {
        if (quitting) return;
        quitting = true;
        bar?.Close();
        settings?.Close();
        dock.Close();
    }
}
