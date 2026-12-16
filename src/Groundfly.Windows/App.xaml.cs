using System.Windows;

namespace Groundfly.Windows;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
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
        {
            // Closing first-run setup must not tear down the dispatcher
            // before the non-activating dock is shown.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!new DesktopHost().Start()) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
    }
}
