using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using System.Windows.Threading;
using Groundfly.Windows;

static class SettingsTests
{
    public static async Task Run(MainWindow window)
    {
        VerifyPalette();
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
                foreach (var invalid in new[]
                {
                    "", "https://dashscope.aliyuncs.com/compatible-mode/v1",
                    "https://llm-example.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1",
                    "https://llm-example.cn-beijing.maas.aliyuncs.com/apps/anthropic"
                })
                {
                    dialog.Base.Text = invalid;
                    dialog.Save(dialog,new RoutedEventArgs());
                    if (!dialog.IsVisible || !dialog.Error.IsVisible || !dialog.Error.Text.Contains("Base URL") ||
                        CloudProfile.Override != null || ProfileStore.IsSaved)
                        throw new InvalidOperationException("invalid Base URL accepted or changed local credentials");
                }
                dialog.Base.Text = "https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1";
                dialog.Save(dialog, new RoutedEventArgs());
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        var saved = dialog.ShowDialog();
        await exercise;
        var profile = CloudProfile.Current(out _);
        if (saved != true || profile == null || !profile.UseRtc || profile.Playback || profile.Key != sample ||
            dialog.Key.Password.Length != 0 || profile.ToString()!.Contains(sample))
            throw new InvalidOperationException("settings save");
        var second = new ConnectionDialog { Owner = window };
        var inspect = second.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (second.Key.IsVisible || second.Base.IsVisible || !second.EditCredentials.IsVisible ||
                    second.Key.Password.Length != 0 || !second.Base.Text.EndsWith("/compatible-mode/v1"))
                    throw new InvalidOperationException("secret echo");
                second.EditCredentials.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                second.Base.Text = "";
                second.EditCredentials.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                second.Save(second,new RoutedEventArgs());
                if (!second.Credentials.IsVisible || !second.Base.IsVisible || !second.Error.IsVisible ||
                    CloudProfile.Override != profile)
                    throw new InvalidOperationException("invalid hidden edit must reopen without changing the profile");
            }
            finally { second.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        second.ShowDialog();
        await inspect;
        CloudProfile.Override = null;
        Console.WriteLine("PASS / offline configuration: masked key and wrong path rejected, dedicated endpoint, no key echo");
        await DesktopConsent(window);
    }

    static void VerifyPalette()
    {
        static double Luminance(Color color)
        {
            static double Linear(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055,2.4);
            return .2126 * Linear(color.R / 255d) + .7152 * Linear(color.G / 255d) + .0722 * Linear(color.B / 255d);
        }

        var normal = new WingPalette(false);
        var contrast = new WingPalette(true);
        foreach (var (foreground,background) in new[]
        {
            ("Ink","Panel"), ("Muted","Tint"), ("Blue","Mist"), ("Blue","SoftHover"),
            ("OnPrimary","Primary"), ("OnPrimary","PrimaryHover"), ("Danger","DangerSurface")
        })
        {
            var a = Luminance(((SolidColorBrush)normal[foreground]).Color);
            var b = Luminance(((SolidColorBrush)normal[background]).Color);
            if ((Math.Max(a,b) + .05) / (Math.Min(a,b) + .05) < 4.5)
                throw new InvalidOperationException($"Low contrast on {foreground} / {background}");
        }
        if (((SolidColorBrush)contrast["Panel"]).Color != SystemColors.WindowColor ||
            ((SolidColorBrush)contrast["Ink"]).Color != SystemColors.WindowTextColor ||
            ((SolidColorBrush)contrast["Primary"]).Color != SystemColors.HighlightColor ||
            ((SolidColorBrush)contrast["OnPrimary"]).Color != SystemColors.HighlightTextColor)
            throw new InvalidOperationException("Contrast mode must honor Windows brush pairs");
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
        var first = new VoicePermissionDialog(owner, frame.Screen.Count, moss:false);
        if (first.Approve.IsEnabled || first.Approve.IsDefault) throw new InvalidOperationException("Implicit approval");
        var capture = first.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await DesktopTests.SaveWindow(first,"share-desktop-first");
                if (first.Heading.Text != "允许桌面协作吗？" || first.Approve.Content is not "允许并开始" ||
                    !first.Approve.IsEnabled || !first.RememberNote.Text.Contains("Esc") ||
                    !first.Audio.Text.Contains("语音指令") || first.Scope.Text != "查看整个桌面，含扩展屏" ||
                    !first.RememberNote.Text.Contains("下次点翼标") || !first.Mode.IsVisible ||
                    first.ModeChoice != Permission.Preview || first.Mode.Items.Count != 3 ||
                    !first.Explanation.Text.Contains("自动执行"))
                    throw new InvalidOperationException("First use requires product scope and an explicit grant");
                first.Mode.IsDropDownOpen = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!first.Mode.IsDropDownOpen || first.Mode.Items[1] is not ComboBoxItem { IsVisible:true } guide)
                    throw new InvalidOperationException("Desktop permissions must be reachable through the action row");
                guide.IsSelected = true;
                first.Mode.IsDropDownOpen = false;
                if (first.ModeChoice != Permission.Guide || !first.Explanation.Text.Contains("不会替你操作"))
                    throw new InvalidOperationException("Guidance cannot imply permission to edit");
            }
            finally { first.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        first.ShowDialog();
        await capture.Task.Unwrap();

        foreach (var mode in new[] { ShareMode.Live, ShareMode.Once, ShareMode.Text })
        {
            bool live = mode == ShareMode.Live;
            var dialog = new ShareDialog(owner, frame, "Sample", mode, dedicated:true, moss:mode == ShareMode.Once);
            if (dialog.Approve.IsEnabled || dialog.Approve.IsDefault)
                throw new InvalidOperationException("Approval available before the preview");
            var inspect = dialog.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await DesktopTests.SaveWindow(dialog, "share-desktop-" + mode.ToString().ToLowerInvariant());
                    if (dialog.Snapshot.Source != preview || dialog.Scope.Text != "桌面画面（含扩展屏）" ||
                        !dialog.AppName.Text.Contains("通知") || !dialog.Approve.IsEnabled ||
                        dialog.ModeChoice != (mode == ShareMode.Once ? Permission.Ask : Permission.Preview) || (dialog.LiveOptions.Visibility == Visibility.Visible) != live ||
                        dialog.More.IsExpanded || dialog.PartialSpeech.IsChecked != false ||
                        dialog.DecisionOptIn.IsChecked != false || dialog.Recipients.Text.Length != 0 ||
                        new[] { "Qwen", "MOSS", "百炼", "计费", "费用", "云端", "秒", "帧" }.Any(term =>
                            new[] { dialog.Summary, dialog.CaptionNote, dialog.DecisionNote, dialog.ScopeNote,
                                dialog.Details, dialog.AppName, dialog.Explanation }.Any(x => x.Text.Contains(term))))
                        throw new InvalidOperationException("Desktop consent scope or defaults");
                    if (live)
                    {
                        if (!dialog.AppName.Text.Contains("切换应用") || !dialog.Summary.Text.Contains("麦克风") ||
                            !dialog.Summary.Text.Contains("Esc") || dialog.Mode.Items.Count != 3 ||
                            !dialog.Explanation.Text.Contains("打开常用应用") || dialog.Approve.Content is not "开始语音")
                            throw new InvalidOperationException("Incomplete session options");
                        dialog.Mode.SelectedIndex = 0;
                        if (dialog.ModeChoice != Permission.Ask) throw new InvalidOperationException("Manual option missing");
                        dialog.Mode.SelectedIndex = 1;
                        if (dialog.ModeChoice != Permission.Guide || dialog.Explanation.Text.Contains("打开常用应用"))
                            throw new InvalidOperationException("Guide must not suggest launching apps");
                        dialog.Mode.SelectedIndex = 2;
                        dialog.More.IsExpanded = true;
                        dialog.PartialSpeech.IsChecked = true;
                        if (!dialog.Recipients.Text.Contains("字幕") || !dialog.Details.Text.Contains("仅用于本次"))
                            throw new InvalidOperationException("Active captions not indicated");
                        dialog.PartialSpeech.IsChecked = false;
                        dialog.DecisionOptIn.IsChecked = true;
                        await DesktopTests.SaveWindow(dialog,"share-desktop-review",dialog.More);
                        if (dialog.ModeChoice != Permission.Preview || !dialog.LiveOptions.IsVisible ||
                            !dialog.DecisionNote.Text.Contains("当前应用画面") || !dialog.Recipients.Text.Contains("复核"))
                            throw new InvalidOperationException("Separate window-only review consent");
                        dialog.More.IsExpanded = false;
                        if (!dialog.Recipients.IsVisible || !dialog.Recipients.Text.Contains("复核"))
                            throw new InvalidOperationException("Collapsing details hid an active option");
                        dialog.DecisionOptIn.IsChecked = false;
                        if (dialog.Recipients.Text.Length != 0) throw new InvalidOperationException("Stale options notice");
                    }
                    else if (mode == ShareMode.Once)
                    {
                        if (!dialog.ScopeNote.Text.Contains("Esc") || dialog.Mode.Items.Count != 2 ||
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
        Console.WriteLine("PASS / two-display consent, first voice grant and one-time choices, text and speech scope, optional review, explicit grant");
    }
}
