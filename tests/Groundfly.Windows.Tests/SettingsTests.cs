using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Groundfly.Core;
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
        await DesktopConsent(window);
    }

    static async Task DesktopConsent(MainWindow owner)
    {
        // Split the local test chart across two simulated displays. Never
        // capture the runner's desktop or open a provider connection.
        var jpeg = owner.CaptureBoard();
        using var buffer = new MemoryStream(jpeg);
        var preview = BitmapFrame.Create(buffer, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        int width = preview.PixelWidth, height = preview.PixelHeight, left = width / 2;
        var bounds = new Rect(0,0,width,height);
        var frame = new WindowFrame(jpeg, preview, bounds)
        {
            Screen = new DesktopScreen.Layout(bounds, (1,new Rect(0,0,left,height)),
                (2,new Rect(left,0,width-left,height)))
        };
        foreach (var mode in new[] { ShareMode.Live, ShareMode.Once, ShareMode.Text })
        {
            bool live = mode == ShareMode.Live;
            var dialog = new ShareDialog(owner, frame, "Sample", "cn", DashScopeWire.DefaultModel,
                mode, dedicated:true, moss:mode == ShareMode.Once);
            if (dialog.Approve.IsEnabled || dialog.Approve.IsDefault)
                throw new InvalidOperationException("Approval available before the preview");
            var inspect = dialog.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await DesktopTests.SaveWindow(dialog, "share-desktop-" + mode.ToString().ToLowerInvariant());
                    if (dialog.Snapshot.Source != preview || dialog.Scope.Text != "整个桌面 · 2 块屏幕" ||
                        !dialog.AppName.Text.Contains("通知") || !dialog.Approve.IsEnabled ||
                        dialog.ModeChoice != (mode == ShareMode.Once ? Permission.Ask : Permission.Preview) || (dialog.LiveOptions.Visibility == Visibility.Visible) != live ||
                        dialog.More.IsExpanded || dialog.PartialSpeech.IsChecked != false ||
                        dialog.DecisionOptIn.IsChecked != false || !dialog.Recipients.Text.Contains("费用"))
                        throw new InvalidOperationException("Desktop consent scope or defaults");
                    if (live)
                    {
                        if (!dialog.Heading.Text.Contains("整个桌面") || !dialog.Summary.Text.Contains("后续画面") ||
                            !dialog.Summary.Text.Contains("60 秒") || !dialog.Summary.Text.Contains("麦克风") ||
                            !dialog.ScopeNote.Text.Contains("Esc") || dialog.Mode.Items.Count != 3)
                            throw new InvalidOperationException("Incomplete continuous desktop disclosure");
                        dialog.Mode.SelectedIndex = 0;
                        if (dialog.ModeChoice != Permission.Ask) throw new InvalidOperationException("Manual option missing");
                        dialog.Mode.SelectedIndex = 2;
                        dialog.More.IsExpanded = true;
                        dialog.DecisionOptIn.IsChecked = true;
                        await DesktopTests.SaveWindow(dialog, "share-desktop-review", dialog.More);
                        if (dialog.ModeChoice != Permission.Preview || !dialog.LiveOptions.IsVisible ||
                            !dialog.DecisionNote.Text.Contains("仅限当前应用窗口") || !dialog.Recipients.Text.Contains("单独计费"))
                            throw new InvalidOperationException("Separate window-only review consent");
                    }
                    else if (mode == ShareMode.Once)
                    {
                        if (!dialog.Summary.Text.Contains("25 秒") || dialog.Mode.Items.Count != 2 ||
                            !dialog.Heading.Text.Contains("一句语音") || dialog.Approve.Content is not "说一句")
                            throw new InvalidOperationException("Single utterance or MOSS permissions");
                    }
                    else
                    {
                        if (!dialog.Summary.Text.Contains("麦克风保持关闭") || dialog.Approve.Content is not "发送")
                            throw new InvalidOperationException("Text shares may not request the microphone");
                        dialog.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var approved = dialog.ShowDialog() == true;
            await inspect.Task.Unwrap();
            if (approved != (mode == ShareMode.Text))
                throw new InvalidOperationException("Only the explicit send action can grant permission");
        }
        Console.WriteLine("PASS / two-display consent, text and speech scope, optional review, explicit grant");
    }
}
