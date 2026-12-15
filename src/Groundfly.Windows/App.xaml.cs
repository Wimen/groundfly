using System.Windows;

namespace Groundfly.Windows;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var smoke = e.Args.Contains("--smoke-test");
        var window = new MainWindow(smoke);
        if (smoke) window.Loaded += window.Smoke;
        window.Show();
    }
}
