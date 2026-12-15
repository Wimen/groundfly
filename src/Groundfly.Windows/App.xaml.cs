using System.Windows;

namespace Groundfly.Windows;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow(e.Args.Contains("--smoke-test"));
        window.Show();
    }
}
