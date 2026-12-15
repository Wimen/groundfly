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
        else new HomeWindow().Show();
    }
}
