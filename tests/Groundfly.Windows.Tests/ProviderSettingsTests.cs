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
        using var storage = ProfileStore.UseTemporaryDirectoryForTests();
        var saved = CloudProfile.Override;
        var motion = PointerTrail.MotionPreference;
        var pace = DesktopBar.PreviewMs;
        try
        {
            CloudProfile.Override = null;
            await Onboarding(owner);
            var first = new ConnectionDialog(Settings()) { Owner = owner };
            await Inspect(first, async () =>
            {
                SingleKey(first);
                Check(!first.Bailian.IsExpanded && first.Remember.IsChecked == false &&
                    !first.Base.IsVisible && !first.Region.IsVisible && first.SaveButton.Content.Equals("保存"),
                    "only the Qwen credential is visible by default");
                await DesktopTests.SaveWindow(first, "settings-qwen");
                first.Bailian.IsExpanded = true;
                await DesktopTests.SaveWindow(first, "settings-qwen-advanced", first.Bailian);
                first.Base.Text = Dedicated;
                Check(first.Region.SelectedIndex == 1, "automatic region");
                first.Key.Password = "sk-***masked";
                first.Save(first, new RoutedEventArgs());
                Check(first.IsVisible && CloudProfile.Override == null, "masked credential rejected");
                first.Key.Password = DashScope;
                first.Save(first, new RoutedEventArgs());
            });
            Check(CloudProfile.Override is { IsMoss: false, Key: DashScope, DecisionKey: DashScope, MossKey: null } &&
                !ProfileStore.IsSaved && first.Key.Password.Length == 0, "secret cleared on close and not saved by default");

            var second = new ConnectionDialog { Owner = owner, MaxHeight = 340, MaxWidth = 360 };
            await Inspect(second, async () =>
            {
                SingleKey(second);
                Check(second.Key.Password.Length == 0 && second.KeyHelp.Text.Contains("留空沿用"),
                    "configured secrets never echoed");
                second.Bailian.IsExpanded = true;
                await CheckCompact(second, second.SaveButton, second.Qwen, second.Key, second.Region, second.Base,
                    second.Pace, second.PointerMotion);
                await DesktopTests.SaveWindow(second, "settings-compact");
                second.Pace.SelectedIndex = 2;
                second.Save(second, new RoutedEventArgs());
            });
            Check(DesktopBar.PreviewMs == 430 && CloudProfile.Override is { Key: DashScope, DecisionKey: DashScope },
                "fast pace and blank-key reuse");
            await LegacyProfiles(owner);
            await Consent(owner);
            Console.WriteLine("PASS / Qwen-only settings, legacy credentials, optional review and compact consent");
        }
        finally
        {
            CloudProfile.Override = saved;
            PointerTrail.MotionPreference = motion;
            DesktopBar.PreviewMs = pace;
        }
    }

    static void SingleKey(ConnectionDialog dialog)
    {
        Check(dialog.Qwen.IsVisible && dialog.Qwen.Text == "Qwen 3.8 Omni" && dialog.Key.IsVisible &&
            dialog.FindName("Model") == null && dialog.FindName("MossKey") == null &&
            dialog.FindName("MossPanel") == null && dialog.FindName("ReviewKey") == null,
            "one Qwen key, no provider picker or secondary credential");
    }

    static async Task LegacyProfiles(MainWindow owner)
    {
        var old = new CloudProfile(Moss, new DashScopeOptions(baseUrl: Dedicated), true, DashScope);
        Check(ProfileStore.Save(old), "create legacy profile");
        CloudProfile.Override = old;
        Check(CloudProfile.ForDesktop() == null, "a saved MOSS profile cannot silently enable the desktop microphone");
        var migrate = new ConnectionDialog { Owner = owner, FirstRun = true };
        await Inspect(migrate, () =>
        {
            SingleKey(migrate);
            Check(migrate.Remember.IsChecked == false && !migrate.KeyHelp.Text.Contains("留空沿用"),
                "an old review credential is not offered for realtime use");
            migrate.Save(migrate, new RoutedEventArgs());
            Check(migrate.IsVisible && migrate.Error.IsVisible && CloudProfile.Override == old,
                "a legacy profile requires explicit key entry");
            migrate.Key.Password = Moss;
            migrate.Save(migrate, new RoutedEventArgs());
            Check(migrate.IsVisible && migrate.Error.IsVisible && !migrate.Error.Text.Contains("MOSS") &&
                ProfileStore.Load() is { IsMoss: true, Key: Moss }, "rejected cross-provider key leaves storage intact");
            migrate.Key.Password = DashScope;
            migrate.Remember.IsChecked = true;
            migrate.Save(migrate, new RoutedEventArgs());
            return Task.CompletedTask;
        });
        Check(CloudProfile.Override is { IsMoss: false, Key: DashScope, MossKey: null } &&
            ProfileStore.Load() is { IsMoss: false, Key: DashScope, MossKey: Moss },
            "only the new Qwen key is active, the previous key remains encrypted");
        CloudProfile.Override = ProfileStore.Load();
        Check(CloudProfile.ForDesktop() is { IsMoss: false, Key: DashScope }, "desktop resolves only Qwen");
        var edit = new ConnectionDialog { Owner = owner };
        await Inspect(edit, () =>
        {
            SingleKey(edit);
            Check(edit.Remember.IsChecked == true && edit.Key.Password.Length == 0, "recognizes saved Qwen key");
            edit.Save(edit, new RoutedEventArgs());
            return Task.CompletedTask;
        });
        Check(ProfileStore.Load() is { IsMoss: false, Key: DashScope, MossKey: Moss } &&
            CloudProfile.Override is { IsMoss: false, Key: DashScope, MossKey: null },
            "resaving a Qwen profile preserves an inactive credential without loading it into the session");
    }

    static async Task Onboarding(MainWindow owner)
    {
        var first = new ConnectionDialog(Settings()) { Owner = owner, FirstRun = true };
        await Inspect(first, async () =>
        {
            SingleKey(first);
            Check(first.Welcome.IsVisible && first.Wing.Source != null && !first.Preferences.IsVisible &&
                first.SaveButton.Content.Equals("完成配置") && !first.ClearButton.IsVisible &&
                first.KeyHelp.Text.Contains("百炼控制台") && !first.ResetVoice.IsVisible &&
                !first.Bailian.IsExpanded && first.Remember.IsChecked == false,
                "first run starts with one field, no storage, no hidden preference changes");
            await DesktopTests.SaveWindow(first, "first-run");
            first.MaxHeight = 360;
            first.MaxWidth = 360;
            await CheckCompact(first, first.SaveButton, first.Qwen, first.Key, first.Remember);
            await DesktopTests.SaveWindow(first, "first-run-compact");
            first.Key.Password = DashScope;
            first.Save(first, new RoutedEventArgs());
        });
        Check(!ProfileStore.IsSaved && CloudProfile.Override is { IsMoss: false, Key: DashScope, DecisionKey: null },
            "one Qwen key works without an address or disk access");

        CloudProfile.Override = null;
        var environment = new ConnectionDialog(Settings("qwen", DashScope, Moss)) { Owner = owner };
        await Inspect(environment, () =>
        {
            Check(environment.Remember.IsChecked == false, "environment credentials never opt in");
            environment.Remember.IsChecked = true;
            environment.Save(environment, new RoutedEventArgs());
            Check(environment.IsVisible && environment.Error.IsVisible && !ProfileStore.IsSaved,
                "saving an environment credential requires explicit re-entry");
            environment.Key.Password = DashScope;
            environment.Pace.SelectedIndex = 0;
            environment.Save(environment, new RoutedEventArgs());
            return Task.CompletedTask;
        });
        Check(DesktopBar.PreviewMs == 1500 && ProfileStore.Load() is { IsMoss: false, Key: DashScope, MossKey: null },
            "preview pace applied, only the explicitly entered key remembered");

        var edit = new ConnectionDialog { Owner = owner };
        await Inspect(edit, async () =>
        {
            Check(edit.Remember.IsChecked == true && edit.Key.Password.Length == 0 && edit.ClearButton.IsVisible &&
                edit.Pace.SelectedIndex == 0, "stored settings are recognized without echoing credentials");
            await DesktopTests.SaveWindow(edit, "settings-remembered");
            edit.Remember.IsChecked = false;
            edit.Pace.SelectedIndex = 1;
            edit.Save(edit, new RoutedEventArgs());
        });
        Check(!ProfileStore.IsSaved && CloudProfile.Override?.Key == DashScope && DesktopBar.PreviewMs == 850,
            "unchecking removes the disk copy and preserves this session");

        CloudProfile.Override = null;
        var initial = new ConnectionDialog(Settings()) { Owner = owner, FirstRun = true };
        await Inspect(initial, () =>
        {
            initial.Key.Password = DashScope;
            initial.Remember.IsChecked = true;
            initial.Save(initial, new RoutedEventArgs());
            return Task.CompletedTask;
        });
        Check(ProfileStore.Load() is { IsMoss: false, Key: DashScope, DecisionKey: null }, "Qwen first run with one key");
        var remove = new ConnectionDialog { Owner = owner };
        await Inspect(remove, async () =>
        {
            remove.ClearSettings(remove, new RoutedEventArgs());
            Check(remove.Removal.IsVisible && ProfileStore.IsSaved, "deletion requires a second action");
            await DesktopTests.SaveWindow(remove, "settings-remove");
            remove.KeepSettings(remove, new RoutedEventArgs());
            Check(remove.Body.IsEnabled && ProfileStore.IsSaved, "cancel preserves the saved profile");
            remove.ClearSettings(remove, new RoutedEventArgs());
            remove.DeleteSettings(remove, new RoutedEventArgs());
        });
        Check(CloudProfile.Override == null && !ProfileStore.IsSaved, "explicit removal clears both copies");
        Console.WriteLine("PASS / first launch, one-key setup, explicit persistence, environment isolation and removal");
    }

    static async Task Consent(MainWindow owner)
    {
        var jpeg = owner.CaptureBoard();
        using var image = new MemoryStream(jpeg);
        var frame = new WindowFrame(jpeg, BitmapFrame.Create(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), Rect.Empty);
        ShareDialog Review(ShareMode mode, bool dedicated = true) =>
            new(owner, frame, "Groundfly", mode, dedicated, moss:true);
        var live = Review(ShareMode.Live);
        await Inspect(live, async () =>
        {
            Check(live.ModeChoice == Permission.Ask && live.Mode.Items.Count == 2 && !live.More.IsExpanded && live.DecisionOptIn.IsEnabled &&
                live.PartialSpeech.IsChecked == false && live.DecisionOptIn.IsChecked == false &&
                live.Recipients.Text.Length == 0 && live.Summary.Text.Contains("麦克风") &&
                !live.Summary.Text.Contains("MOSS") && !live.Summary.Text.Contains("百炼") &&
                live.Summary.Text.Contains("Esc"), "MOSS consent defaults");
            live.More.IsExpanded = true;
            live.PartialSpeech.IsChecked = true;
            Check(live.Recipients.Text == "实时字幕已开启", "MOSS built-in captions");
            live.DecisionOptIn.IsChecked = true;
            Check(live.Recipients.Text == "字幕和操作复核已开启" &&
                live.DecisionNote.Text.Contains("当前应用画面"), "review identifies the additional app capture");
            await DesktopTests.SaveWindow(live, "share-moss-review", live.More);
            live.MaxHeight = 320;
            await CheckCompact(live, live.Approve, live.PartialSpeech, live.DecisionOptIn);
        });
        var once = Review(ShareMode.Once);
        Check(once.DecisionOptIn.IsChecked == false && once.LiveOptions.Visibility == Visibility.Collapsed &&
            once.ScopeNote.Text.Contains("Esc") && once.Recipients.Text.Length == 0, "consent is not retained");
        once.Close();
        var text = Review(ShareMode.Text, dedicated: false);
        Check(!text.DecisionOptIn.IsEnabled && text.Summary.Text.Contains("麦克风保持关闭"), "text share without review");
        text.Close();

        var first = new VoicePermissionDialog(owner,1,moss:true) { MaxWidth = 380, MaxHeight = 340 };
        await Inspect(first, async () =>
        {
            await DesktopTests.SaveWindow(first, "share-desktop-first-compact");
            Check(first.ModeChoice == Permission.Ask && first.Mode.Items.Count == 2 &&
                first.RememberNote.IsVisible && first.Approve.Content is "允许并开始" &&
                first.Scope.Text == "查看整个桌面" && !first.Scope.Text.Contains("MOSS") &&
                !first.Scope.Text.Contains("百炼"), "MOSS grant never offers automatic edits");
            await CheckCompact(first, first.Approve, first.Scope, first.Mode);
            await CheckCompact(first, first.RememberNote, first.Scope, first.Mode);
        });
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
