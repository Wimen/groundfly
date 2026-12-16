using System.Windows;
using System.Windows.Threading;
using Groundfly.Windows;

static class SettingsTests
{
    public static async Task Run(MainWindow window)
    {
        using var storage = ProfileStore.UseTemporaryDirectoryForTests();
        const string sample = "sk-offline-test-only";
        var dialog = new ConnectionDialog(new ConnectionDefaults(null, _ => null)) { Owner = window };
        var exercise = dialog.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                dialog.Key.Password = "sk-***masked";
                dialog.Save(dialog, new RoutedEventArgs());
                if (!dialog.IsVisible || CloudProfile.Override != null) throw new InvalidOperationException("masked key");
                dialog.Key.Password = sample;
                dialog.Base.Text = "https://llm-example.cn-beijing.maas.aliyuncs.com/apps/anthropic";
                dialog.Save(dialog, new RoutedEventArgs());
                if (!dialog.IsVisible || CloudProfile.Override != null) throw new InvalidOperationException("wrong Base URL");
                dialog.Base.Text = "https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1";
                dialog.Save(dialog, new RoutedEventArgs());
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        var saved = dialog.ShowDialog();
        await exercise;
        var profile = CloudProfile.Current(out _);
        if (saved != true || profile == null || !profile.Options.Dedicated || profile.Key != sample ||
            dialog.Key.Password.Length != 0 || profile.ToString()!.Contains(sample))
            throw new InvalidOperationException("settings save");
        var second = new ConnectionDialog { Owner = window };
        var inspect = second.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (second.Key.Password.Length != 0 || !second.Base.Text.EndsWith("/compatible-mode/v1"))
                    throw new InvalidOperationException("secret echo");
            }
            finally { second.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        second.ShowDialog();
        await inspect;
        CloudProfile.Override = null;
        Console.WriteLine("PASS / offline configuration: masked key and wrong path rejected, dedicated endpoint, no key echo");
    }
}
