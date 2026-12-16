using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

// Fake inputs only. No access to a real provider, microphone or desktop.
static class ProviderSettingsTests
{
    const string DashScope = "sk-offline-dashscope";
    const string Moss = "sk-offline-moss";
    const string Dedicated = "https://llm-example.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1";

    static ConnectionDefaults Settings(string? provider = null, string? dashScope = null, string? moss = null,
        string? address = null, string? model = null) => new(null, name => name switch
    {
        "GROUNDFLY_PROVIDER" => provider,
        "DASHSCOPE_API_KEY" => dashScope,
        "MOSS_API_KEY" => moss,
        "DASHSCOPE_BASE_URL" => address,
        "GROUNDFLY_MODEL" => model,
        _ => null
    });

    static void Check(bool condition, string description)
    {
        if (condition) return;
        Console.Error.WriteLine($"FAIL / offline provider settings: {description}");
        throw new InvalidOperationException(description);
    }

    static void Defaults()
    {
        Check(Settings().IsMoss == false && Settings().Resolve(out _) == null, "default setup");
        Check(Settings(dashScope: DashScope).Resolve(out _) is { IsMoss: false, Key: DashScope, MossKey: null, DecisionKey: null },
            "Qwen only needs its own credential");
        Check(Settings(null, DashScope, Moss).Resolve(out _) is { IsMoss: false, Key: DashScope, DecisionKey: null },
            "default Qwen when both keys exist");
        Check(Settings(moss: Moss).Resolve(out _) is { IsMoss: true, Key: Moss, DecisionKey: null }, "MOSS alone");
        Check(Settings("moss", DashScope, Moss, Dedicated).Resolve(out _) is { IsMoss: true, Key: Moss, DecisionKey: DashScope },
            "separate MOSS and decision credentials");
        Check(Settings("moss", null, Moss, Dedicated).Resolve(out _) is { DecisionKey: null }, "URL alone cannot grant review");
        Check(Settings("moss", DashScope, Moss, "https://invalid.example").Resolve(out _) is { Key: Moss, DecisionKey: null },
            "invalid optional address cannot grant review");
        Check(Settings("moss", DashScope, "masked***").Resolve(out _) == null &&
            Settings("qwen", null, Moss).Resolve(out _) == null &&
            Settings("unknown", DashScope, Moss).Resolve(out _) == null, "no fallback to an unselected provider");
        Check(Settings("qwen", DashScope, Moss, Dedicated, DashScopeWire.EarlierModel).Resolve(out _)
            is { Options.Model: DashScopeWire.EarlierModel, DecisionKey: DashScope }, "legacy Qwen environment");

        var duplicate = Settings("moss", Moss, Moss, Dedicated);
        Check(duplicate.ConflictingKeys && duplicate.Resolve(out _) == null && duplicate.MossKey == null &&
            duplicate.DashScopeKey == null, "duplicate environment keys are never assigned to either service");
        var options = new DashScopeOptions(baseUrl: Dedicated);
        var conflicting = new CloudProfile(Moss, options, true, Moss);
        Check(conflicting.DecisionKey == null, "a pasted MOSS key cannot authorize review");
        bool blocked = false;
        try { using var invalid = new ProviderSession(conflicting); }
        catch (InvalidOperationException) { blocked = true; }
        Check(blocked, "no wire for an ambiguous credential");

        var moss = new CloudProfile(Moss, options, true, DashScope);
        var qwen = new CloudProfile(DashScope, options, mossKey: Moss);
        using var mossSession = new ProviderSession(moss);
        using var qwenSession = new ProviderSession(qwen);
        Check(mossSession.Wire is MossWire && moss.RealtimeEndpoint == MossWire.Endpoint &&
            moss.Recipient.Contains(MossWire.Endpoint.Host) && !moss.Recipient.Contains(options.Endpoint.Host) &&
            qwenSession.Wire is DashScopeWire && qwen.RealtimeEndpoint == options.Endpoint &&
            qwen.Recipient.Contains("新加坡"), "provider-bound transport and consent destinations");
    }

    public static async Task Run(MainWindow owner)
    {
        Defaults();
        var saved = CloudProfile.Override;
        try
        {
            CloudProfile.Override = null;
            var first = new ConnectionDialog(Settings()) { Owner = owner };
            await Inspect(first, async () =>
            {
                Check(first.Model.Items.Count == 2 && first.Model.SelectedIndex == 0 && first.Key.IsVisible,
                    "two realtime models");
                await DesktopTests.SaveWindow(first, "settings-qwen", first.Bailian);
                first.Key.Password = DashScope;
                first.Base.Text = Dedicated;
                first.Model.SelectedIndex = 1;
                Check(first.Region.SelectedIndex == 1 && first.MossKey.Password.Length == 0, "automatic region and separate fields");
                first.MossKey.Password = "***masked";
                first.Save(first, new RoutedEventArgs());
                Check(first.IsVisible && CloudProfile.Override == null, "masked MOSS credential rejected");
                first.MossKey.Password = DashScope;
                first.Save(first, new RoutedEventArgs());
                Check(first.IsVisible && CloudProfile.Override == null && first.Error.Text == CloudProfile.KeyConflict,
                    "cannot paste the same key for both providers");
                first.MossKey.Password = Moss;
                first.Save(first, new RoutedEventArgs());
            });
            Check(CloudProfile.SelectedIsMoss && CloudProfile.Current(out _) is { Key: Moss, DecisionKey: DashScope } &&
                first.Key.Password.Length == 0 && first.MossKey.Password.Length == 0, "credentials cleared on close");

            var second = new ConnectionDialog { Owner = owner };
            await Inspect(second, async () =>
            {
                Check(second.Model.SelectedIndex == 1 && second.MossKey.Password.Length == 0 && second.Key.Password.Length == 0,
                    "saved secrets never echoed");
                await DesktopTests.SaveWindow(second, "settings-moss");
                second.Bailian.IsExpanded = true;
                await DesktopTests.SaveWindow(second, "settings-moss-review", second.Bailian);
                second.MaxHeight = 340;
                await CheckCompact(second, second.SaveButton, second.MossKey, second.Key, second.Region, second.Base);
                second.Model.SelectedIndex = 0;
                var before = CloudProfile.Override;
                second.Key.Password = Moss;
                second.Save(second, new RoutedEventArgs());
                Check(second.IsVisible && CloudProfile.Override == before && second.Error.Text == CloudProfile.KeyConflict,
                    "a retained MOSS credential cannot replace the DashScope credential");
                second.Key.Clear();
                second.Save(second, new RoutedEventArgs());
            });
            Check(!CloudProfile.SelectedIsMoss && CloudProfile.Current(out _) is { Key: DashScope, MossKey: Moss, DecisionKey: DashScope },
                "switching back needs no retyping");
            var third = new ConnectionDialog { Owner = owner };
            await Inspect(third, () =>
            {
                third.Model.SelectedIndex = 1;
                third.Save(third, new RoutedEventArgs());
                return Task.CompletedTask;
            });
            Check(CloudProfile.Current(out _) is { IsMoss: true, Key: Moss, DecisionKey: DashScope }, "MOSS retained independently");
            await Consent(owner);
            Console.WriteLine("PASS / isolated provider keys, offline switching, optional review and compact consent");
        }
        finally { CloudProfile.Override = saved; }
    }

    static async Task Consent(MainWindow owner)
    {
        var jpeg = owner.CaptureBoard();
        using var image = new MemoryStream(jpeg);
        var frame = new WindowFrame(jpeg, BitmapFrame.Create(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), Rect.Empty);
        ShareDialog Review(ShareMode mode, bool dedicated = true) =>
            new(owner, frame, "Groundfly", "sg", DashScopeWire.DefaultModel, mode, dedicated, moss: true);
        var live = Review(ShareMode.Live);
        await Inspect(live, async () =>
        {
            Check(live.ModeChoice == Permission.Ask && live.Mode.Items.Count == 2 && !live.More.IsExpanded && live.DecisionOptIn.IsEnabled &&
                live.PartialSpeech.IsChecked == false && live.DecisionOptIn.IsChecked == false &&
                live.Recipients.Text.Contains("MOSS") && !live.Recipients.Text.Contains("百炼") &&
                live.Summary.Text.Contains("5 张") && live.Summary.Text.Contains("60 秒"), "MOSS consent defaults");
            live.More.IsExpanded = true;
            live.DecisionOptIn.IsChecked = true;
            Check(live.Recipients.Text.Contains("MOSS 和百炼") && live.CaptionNote.Text.Contains("内置") &&
                live.DecisionNote.Text.Contains("新加坡") && live.DecisionNote.Text.Contains("8 次"), "separate review disclosure");
            await DesktopTests.SaveWindow(live, "share-moss-review", live.More);
            live.MaxHeight = 320;
            await CheckCompact(live, live.Approve, live.PartialSpeech, live.DecisionOptIn);
        });
        var once = Review(ShareMode.Once);
        Check(once.DecisionOptIn.IsChecked == false && once.LiveOptions.Visibility == Visibility.Collapsed &&
            once.Summary.Text.Contains("25 秒"), "consent is not retained");
        once.Close();
        var text = Review(ShareMode.Text, dedicated: false);
        Check(!text.DecisionOptIn.IsEnabled && text.Summary.Text.Contains("麦克风保持关闭"), "text share without review");
        text.Close();
    }

    static async Task Inspect(Window dialog, Func<Task> inspect)
    {
        var action = dialog.Dispatcher.InvokeAsync(async () =>
        {
            try { await inspect(); }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        dialog.ShowDialog();
        await action.Task.Unwrap();
    }

    static async Task CheckCompact(Window dialog, FrameworkElement action, params FrameworkElement[] options)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var body = (FrameworkElement)dialog.Content;
        Check(body.ActualHeight <= dialog.ActualHeight + 1, "dialog fits the reduced window");

        static bool Inside(FrameworkElement element, FrameworkElement container)
        {
            var origin = element.TranslatePoint(new Point(), container);
            return element.IsVisible && element.IsEnabled && element.ActualWidth > 0 && element.ActualHeight > 0 &&
                origin.X >= -1 && origin.Y >= -1 && origin.X + element.ActualWidth <= container.ActualWidth + 1 &&
                origin.Y + element.ActualHeight <= container.ActualHeight + 1;
        }

        foreach (var option in options)
        {
            DependencyObject? parent = VisualTreeHelper.GetParent(option);
            while (parent != null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
            if (parent is not ScrollViewer viewport) throw new InvalidOperationException("Expected scrollable dialog body");
            option.BringIntoView(new Rect(option.RenderSize));
            var timer = Stopwatch.StartNew();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            while (!Inside(option, viewport) && timer.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(40);
            Check(Inside(option, viewport), $"{option.Name} scrolls fully into view");
            Check(Inside(action, body), "primary action remains on screen while scrolling");
        }
    }
}
