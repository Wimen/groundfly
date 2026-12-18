using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class ConnectionDialog : Window
{
    readonly ConnectionDefaults existing;
    readonly bool hasStore, remembered, initialMotion;
    readonly string? currentKey, savedOtherKey;
    readonly string initialAddress;
    bool editing;
    bool NeedsAddress => currentKey != null && initialAddress.Length == 0;
    const string Conflict = "请使用独立的百炼 API Key。";

    public bool FirstRun
    {
        get => Welcome.Visibility == Visibility.Visible;
        init
        {
            if (!value) return;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Width = 456;
            Title = "Groundfly · 设置语音协作";
            TitleBar.Visibility = Preferences.Visibility = Visibility.Collapsed;
            Welcome.Visibility = Visibility.Visible;
            VoiceAccessNote.Text = "本机还保留着上次的语音授权。";
            if (NeedsAddress)
            {
                SetupTitle.Text = "补全语音设置";
                SetupHelp.Text = "已有密钥，请复制北京业务空间的 API Host。";
            }
            else if (currentKey != null)
            {
                SetupTitle.Text = "更新语音设置";
                SetupHelp.Text = "沿用已有的密钥和地址，确认后使用新版语音模型。";
            }
            CancelButton.Visibility = Visibility.Collapsed;
            CancelButton.IsCancel = false;
            CloseButton.IsCancel = true;
            AutomationProperties.SetAutomationId(CloseButton, "CancelSetup");
            AutomationProperties.SetAutomationId(CancelButton, "FooterCancel");
            Footer.BorderThickness = new Thickness(0);
            Footer.Padding = new Thickness(24,0,24,22);
            Body.Margin = new Thickness(24,17,24,18);
            if (ClearButton.Visibility != Visibility.Visible)
            {
                Grid.SetColumn(SaveButton, 0);
                Grid.SetColumnSpan(SaveButton, 3);
                SaveButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            SaveButton.Content = "完成配置";
            SaveButton.FontSize = 15;
            SaveButton.Height = 42;
            SaveButton.Margin = new Thickness(0);
            UpdateReview();
        }
    }

    public ConnectionDialog() : this(CloudProfile.Defaults()) { }

    internal ConnectionDialog(ConnectionDefaults settings)
    {
        InitializeComponent();
        DialogLayout.Fit(this);
        existing = settings;
        VoiceAccess.Visibility = VoiceGrant.Exists ? Visibility.Visible : Visibility.Collapsed;
        // A review credential from an older provider was never approved
        // for realtime use. Require a fresh entry when switching to Qwen.
        currentKey = existing.IsMoss == false && CloudProfile.ValidDashScopeKey(existing.DashScopeKey)
            ? existing.DashScopeKey : null;
        hasStore = ProfileStore.IsSaved;
        var stored = hasStore ? ProfileStore.Load() : null;
        savedOtherKey = stored?.MossKey;
        remembered = CloudProfile.Override != null && stored is { IsMoss: false } &&
            CloudProfile.SameKey(currentKey, stored.Key);
        Remember.IsChecked = remembered;
        ClearButton.Visibility = hasStore || CloudProfile.Override != null ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Content = hasStore ? "删除本机配置" : "清除本次配置";

        // An older Qwen profile can keep its own eligible address and key.
        // Do not prefill a public endpoint or a different workspace region.
        initialAddress = existing.IsMoss == false &&
            existing.Options is { Dedicated:true, Region:"cn", BaseUrl: { } url } ? url : "";
        Base.Text = initialAddress;
        Playback.IsChecked = existing.Playback;
        if (currentKey == null)
        {
            FirstKeyLabel.Visibility = Visibility.Visible;
            ReviewStatus.Visibility = KeyLabel.Visibility = EditCredentials.Visibility = Visibility.Collapsed;
            Qwen.HorizontalAlignment = HorizontalAlignment.Right;
            Qwen.FontSize = 13;
            Qwen.FontWeight = FontWeights.Normal;
            Qwen.Foreground = (Brush)FindResource("Muted");
        }
        Pace.SelectedIndex = DesktopBar.PreviewMs switch { PreviewTiming.Slow => 0, PreviewTiming.Fast => 2, _ => 1 };
        PointerMotion.IsChecked = initialMotion = PointerTrail.Animated;
        PointerMotion.IsEnabled = !SystemParameters.HighContrast;
        ShowEditor(false);
        Key.PasswordChanged += (_, _) => CredentialsChanged();
        Remember.Checked += (_, _) => UpdateReview();
        Remember.Unchecked += (_, _) => UpdateReview();
        Base.TextChanged += (_, _) => CredentialsChanged();
        Loaded += (_, _) =>
        {
            if (existing.ConflictingKeys) Report(Conflict, Key);
            else if (currentKey == null) Key.Focus();
            else if (NeedsAddress) Base.Focus();
            else if (FirstRun) SaveButton.Focus();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || !Removal.IsVisible) return;
            e.Handled = true;
            KeepSettings(this,new RoutedEventArgs());
        };
        SizeChanged += (_, _) =>
        {
            if (MaxWidth < 424 || Width < 424)
            {
                Body.Margin = new Thickness(16,14,16,14);
                Footer.Padding = new Thickness(16,FirstRun ? 0 : 12,16,16);
            }
        };
        Closed += (_, _) =>
        {
            ResetCheck();
            Key.Clear();
        };
    }

    void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Dismiss(object sender, RoutedEventArgs e) => DialogResult = false;

    void ToggleEditor(object sender, RoutedEventArgs e)
    {
        ShowEditor(!editing);
        if (editing) Key.Focus();
        else EditCredentials.Focus();
    }

    void ShowEditor(bool show)
    {
        editing = show;
        KeyEntry.Visibility = currentKey == null || editing ? Visibility.Visible : Visibility.Collapsed;
        Credentials.Visibility = currentKey == null || NeedsAddress || editing ? Visibility.Visible : Visibility.Collapsed;
        Remember.Visibility = Credentials.Visibility;
        // One button, next to storage when entering a key or next to Edit
        // when the saved credentials are collapsed.
        bool expanded = Credentials.Visibility == Visibility.Visible;
        Grid.SetColumnSpan(AccountHeader, expanded ? 2 : 1);
        Grid.SetRow(TestConnection, expanded ? 2 : 0);
        TestConnection.Margin = new Thickness(8, expanded ? 9 : 0, 0, 0);
        EditCredentials.Content = editing ? "收起" : NeedsAddress ? "更换密钥" : "编辑";
        AutomationProperties.SetName(EditCredentials, editing ? "收起密钥和地址" : NeedsAddress ? "更换密钥" : "编辑密钥和地址");
        UpdateReview();
    }

    void UpdateReview()
    {
        Error.Visibility = Visibility.Collapsed;
        using var entered = Key.SecurePassword;
        bool remember = Remember.IsChecked == true;
        bool reenter = remember && !remembered && currentKey != null;
        KeyHelp.Text = currentKey != null && !reenter ? "已配置，留空沿用或粘贴新密钥" : "粘贴 sk- 开头的完整密钥";
        KeyHelp.Visibility = entered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        BaseHelp.Visibility = Base.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StorageNote.Text = !remember && remembered ? "保存后移除本机副本，本次仍可使用。"
            : reenter && entered.Length == 0 ? "保存到本机前，请重新粘贴 API Key。" : "";
        StorageNote.Visibility = StorageNote.Text.Length == 0 ? Visibility.Collapsed : Credentials.Visibility;
        bool changed = entered.Length != 0 || initialAddress != Base.Text || remember != remembered;
        ReviewStatus.Text = changed && !editing && !NeedsAddress ? "配置有未保存的更改" :
            remembered ? "密钥已在本机加密保存" : "密钥仅在本次运行中使用";
    }

    void Report(string message, Control? field = null)
    {
        if (field == Key && !Key.IsVisible || field == Base && !Base.IsVisible) ShowEditor(true);
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        if (field == null) return;
        field.Focus();
        field.BringIntoView();
    }

    CloudProfile? ReadDraft(out bool typedKey)
    {
        var entered = Key.Password;
        typedKey = entered.Length != 0;
        var key = entered.Length == 0 ? currentKey : entered.Trim();
        if (key == null || !CloudProfile.ValidDashScopeKey(key))
        {
            Report("请填写完整的百炼 sk- 密钥，不能含星号或空格。", Key);
            return null;
        }
        if (CloudProfile.SameKey(key, existing.MossKey) || CloudProfile.SameKey(key, savedOtherKey))
        {
            Report(Conflict, Key);
            return null;
        }
        DashScopeOptions options;
        try
        {
            options = DashScopeOptions.FromConsole(Base.Text);
        }
        catch (ArgumentException)
        {
            Report("请粘贴北京业务空间的 API Host 或 Base URL。", Base);
            return null;
        }
        return new CloudProfile(key, options, playback: Playback.IsChecked == true);
    }

    internal void Save(object sender, RoutedEventArgs e)
    {
        if (Removal.IsVisible || ReadDraft(out var typedKey) is not { } next) return;
        var old = existing.Resolve(out _);
        bool changed = old != null && (old.RealtimeEndpoint != next.RealtimeEndpoint || old.Key != next.Key);
        if (Remember.IsChecked == true)
        {
            if (!remembered && !typedKey)
            {
                Report("要在本机记住配置，请重新粘贴密钥。", Key);
                return;
            }
            if (changed && !ClearVoiceGrant()) return;
            // Preserve a previously saved second key without importing one
            // from the environment or exposing it to the active session.
            if (!ProfileStore.Save(new CloudProfile(next.Key, next.Options, mossKey: savedOtherKey, playback: next.Playback)))
            {
                Report("未能保存到本机。可以取消勾选，仅在本次运行中使用。");
                return;
            }
        }
        else if (remembered)
        {
            if (!ProfileStore.Forget()) { Report("未能删除本机配置，请检查文件权限。"); return; }
        }
        else if (changed && !ClearVoiceGrant()) return;

        CloudProfile.Override = next;
        if (!FirstRun)
        {
            var pace = Pace.SelectedIndex switch { 0 => PreviewTiming.Slow, 2 => PreviewTiming.Fast, _ => PreviewTiming.Normal };
            if (pace != DesktopBar.PreviewMs)
            {
                // A locked preferences file cannot block a valid API key or
                // change the authorization mode. Keep this session usable.
                DesktopBar.PreviewMs = pace;
                if (!PacePreference.Save(pace))
                {
                    Report("模型配置已更新，操作速度仅在本次运行中生效。");
                    return;
                }
            }
            if (PointerMotion.IsEnabled && PointerMotion.IsChecked != initialMotion)
                PointerTrail.MotionPreference = PointerMotion.IsChecked;
        }
        DialogResult = true;
    }

    bool ClearVoiceGrant()
    {
        if (!VoiceGrant.Revoke())
        {
            Report("未能撤销语音授权，请检查本机文件权限。");
            return false;
        }
        return true;
    }

    void RevokeVoice(object sender, RoutedEventArgs e)
    {
        if (!ClearVoiceGrant()) return;
        Error.Visibility = Visibility.Collapsed;
        ResetVoice.Visibility = Visibility.Collapsed;
        VoiceAccessNote.Text = "授权已撤销。下次点翼标时会重新询问。";
    }

    internal void ClearSettings(object sender, RoutedEventArgs e)
    {
        ResetCheck();
        if (!hasStore)
        {
            if (!ClearVoiceGrant()) return;
            CloudProfile.Override = null;
            DialogResult = true;
            return;
        }
        Error.Visibility = Actions.Visibility = Visibility.Collapsed;
        Removal.Visibility = Visibility.Visible;
        Body.IsEnabled = false;
        KeepButton.Focus();
    }

    internal void KeepSettings(object sender, RoutedEventArgs e)
    {
        Error.Visibility = Removal.Visibility = Visibility.Collapsed;
        Actions.Visibility = Visibility.Visible;
        Body.IsEnabled = true;
        ClearButton.Focus();
    }

    internal void DeleteSettings(object sender, RoutedEventArgs e)
    {
        if (!Removal.IsVisible) return;
        if (!ProfileStore.Forget()) { Report("未能删除本机配置。请检查文件权限。"); return; }
        CloudProfile.Override = null;
        DialogResult = true;
    }
}

// SizeToContent expands downwards. Keep the fixed actions inside the current
// display's work area even when an option is opened near the bottom edge.
internal static class DialogLayout
{
    internal static void Fit(Window window)
    {
        window.Loaded += (_, _) => Adjust();
        window.SizeChanged += (_, _) =>
        {
            if (window.IsLoaded) window.Dispatcher.InvokeAsync(Adjust, DispatcherPriority.Loaded);
        };

        void Adjust()
        {
            if (!window.IsVisible) return;
            var handle = new WindowInteropHelper(window).Handle;
            var area = Native.WorkArea(handle);
            if (area.IsEmpty || !Native.GetWindowRect(handle, out var bounds)) return;
            var dpi = VisualTreeHelper.GetDpi(window);
            window.MaxHeight = Math.Min(window.MaxHeight, Math.Max(240, area.Height / dpi.DpiScaleY - 24));
            window.MaxWidth = Math.Min(window.MaxWidth, Math.Max(window is ConnectionDialog ? 320 : 360, area.Width / dpi.DpiScaleX - 24));
            var x = (int)Math.Clamp(bounds.Left, area.Left, Math.Max(area.Left, area.Right - bounds.Rect.Width));
            var y = (int)Math.Clamp(bounds.Top, area.Top, Math.Max(area.Top, area.Bottom - bounds.Rect.Height));
            if (x != bounds.Left || y != bounds.Top)
                Native.SetWindowPos(handle, 0, x, y, 0, 0, 0x0015); // Keep size, stacking and activation.
        }
    }
}
