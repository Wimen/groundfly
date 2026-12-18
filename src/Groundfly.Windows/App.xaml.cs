using System.IO;
using System.Windows;

namespace Groundfly.Windows;

public partial class App : Application
{
    Mutex? resident;
    EventWaitHandle? locate;
    RegisteredWaitHandle? launchListener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if GROUNDFLY_FIXTURES
        var smoke = e.Args.Contains("--smoke-test");
        if (smoke)
        {
            var window = new MainWindow(true);
            window.Loaded += window.Smoke;
            window.Show();
            return;
        }
        if (e.Args.Contains("--day"))
            new DayWindow { ShowActivated = !e.Args.Contains("--with-bar") }.Show();
        else if (e.Args.Contains("--practice")) new PracticeWindow().Show();
        else if (e.Args.Contains("--examples")) new HomeWindow().Show();
        else
#else
        if (e.Args.Length != 0) { Shutdown(2); return; }
#endif
        {
            // The setup program also checks this per-session mutex. Only
            // the normal desktop entry point owns it.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
            bool first;
            try
            {
                resident = new Mutex(false, "Groundfly.DesktopHost", scope, out first);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                Shutdown(1);
                return;
            }
            // A second launch sends one bit, never a command or credentials.
            // The cue is optional and cannot block startup or steal focus.
            try
            {
                locate = new EventWaitHandle(false, EventResetMode.AutoReset, "Groundfly.LocateDock", scope);
                if (!first) locate.Set();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                // Single-instance enforcement is independent of this hint.
            }
            if (!first) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
#if GROUNDFLY_FIXTURES
            bool typed=e.Args is ["--typed-fixture"];
            if (typed && !ProfileStore.AttachTypedFixture()) { Shutdown(2); return; }
            var host = new DesktopHost(typed);
#else
            var host = new DesktopHost();
#endif
            if (!host.Start()) { Shutdown(1); return; }
            if (locate != null)
                launchListener = ThreadPool.RegisterWaitForSingleObject(locate,
                    (_, _) => Dispatcher.InvokeAsync(host.Identify), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        launchListener?.Unregister(null);
        locate?.Dispose();
        resident?.Dispose();
        base.OnExit(e);
    }
}
