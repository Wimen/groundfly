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
    readonly RtcPreparation preparation = new();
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
                _ = preparation.StopAsync(closing:true);
                if (shortcutAvailable) UnregisterHotKey(hwnd,Summon);
                if (setup) UnregisterHotKey(hwnd,Setup);
            };
        };
    }

    // A legacy MOSS key alone does not select an account for the RTC-only
    // desktop. Never merge it into a stored profile, reuse it as a Qwen key,
    // or override an explicitly selected provider or connection.
    internal static CloudProfile? SavedProfile(Func<string,string?> read, Func<CloudProfile?> load)
    {
        bool Has(string name) => !string.IsNullOrWhiteSpace(read(name));
        if (Has("GROUNDFLY_PROVIDER") || Has("DASHSCOPE_API_KEY")) return null;
        var legacy = read("MOSS_API_KEY");
        if (string.IsNullOrWhiteSpace(legacy)) return load();
        if (Has("DASHSCOPE_BASE_URL") || Has("GROUNDFLY_REGION") || Has("GROUNDFLY_MODEL")) return null;
        var saved = load();
        return saved is { UseRtc:true, ConflictingKeys:false } && CloudProfile.ValidDashScopeKey(saved.Key) &&
            !CloudProfile.SameKey(saved.Key,legacy.Trim())
            ? saved : null;
    }

    internal bool Start()
    {
        CloudProfile.Override = SavedProfile(Environment.GetEnvironmentVariable,ProfileStore.Load);
        Application.Current.MainWindow = dock;
        // Only after the dock is gone, give the independent STA a bounded
        // grace period to remove an unclaimed private profile.
        Application.Current.Exit += (_,_) => preparation.StopAsync(closing:true).Wait(TimeSpan.FromSeconds(4));
        ShowDock();
        seenQuickStart = QuickStartWindow.Seen;
#if GROUNDFLY_FIXTURES
        if (typedFixture) return true;
#endif
        if (!seenQuickStart) ShowQuickStart();
        if (VoiceGrant.Exists) PrepareLocalVoice();
        return true;
    }

    // This local reservation receives no profile, endpoint, media or key.
    // Never start another controller just because the user stopped speaking.
    void PrepareLocalVoice()
    {
        if (!quitting && dock.VoiceReady && CloudProfile.Override is { UseRtc:true } saved)
            _ = preparation.Prepare(saved.Playback);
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
        _ = preparation.StopAsync();
        settings = new ConnectionDialog
        {
            FirstRun = CloudProfile.ForDesktop() == null,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true, Topmost = true
        };
        dock.Hide();
        bool saved = false;
        try { saved = settings.ShowDialog()==true; }
        finally
        {
            settings = null;
            // Save, cancellation and removal all return to the same dock.
            // None of them start a microphone or desktop share.
            ShowDock();
            if (saved) PrepareLocalVoice();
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
            if (!compose) PrepareLocalVoice();
            var current = new DesktopBar(DesktopTarget.ForDesktop(foreground),dock.Anchor,dispatch)
                { VoicePreparation = compose ? null : preparation };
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
                _ = preparation.StopAsync();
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
            _ = preparation.StopAsync();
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
