using System.IO;
using System.Windows;

namespace Groundfly.Windows;

public partial class App : Application
{
    Mutex? resident;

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
            // Only the normal desktop entry point owns a dock. Keep the
            // named handle open for this launch. No waiting, polling, or
            // activation of the running copy, including during a call.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var scope = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true };
                resident = new Mutex(false, "Groundfly.DesktopHost", scope, out bool first);
                if (!first) { Shutdown(); return; }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                Shutdown(1);
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (!new DesktopHost().Start()) Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        resident?.Dispose();
        base.OnExit(e);
    }
}
