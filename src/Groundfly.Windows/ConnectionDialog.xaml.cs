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
    const string Conflict = "请使用独立的百炼 API Key。";

    public bool FirstRun
    {
        get => Welcome.Visibility == Visibility.Visible;
        init
        {
            if (!value) return;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Width = 520;
            TitleBar.Visibility = Preferences.Visibility = Visibility.Collapsed;
            Welcome.Visibility = Visibility.Visible;
            VoiceAccessNote.Text = "本机还保留着上次的语音授权。";
            ClearButton.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            CancelButton.IsCancel = false;
            CloseButton.IsCancel = true;
            AutomationProperties.SetAutomationId(CloseButton, "CancelSetup");
            AutomationProperties.SetAutomationId(CancelButton, "FooterCancel");
            Footer.BorderThickness = new Thickness(0);
            Footer.Padding = new Thickness(30,0,30,26);
            Body.Margin = new Thickness(30,22,30,16);
            Grid.SetColumn(SaveButton, 0);
            Grid.SetColumnSpan(SaveButton, 3);
            SaveButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            SaveButton.Content = "完成配置";
            SaveButton.FontSize = 16;
            SaveButton.Height = 48;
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
        currentKey = existing.IsMoss == false ? existing.DashScopeKey : null;
        hasStore = ProfileStore.IsSaved;
        var stored = hasStore ? ProfileStore.Load() : null;
        savedOtherKey = stored?.MossKey;
        remembered = CloudProfile.Override != null && stored is { IsMoss: false } &&
            CloudProfile.SameKey(currentKey, stored.Key);
        Remember.IsChecked = remembered;
        ClearButton.Visibility = hasStore || CloudProfile.Override != null ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Content = hasStore ? "删除本机配置" : "清除本次配置";

        if (existing.IsMoss == false && existing.Options?.Model == DashScopeWire.EarlierModel)
        {
            Qwen.Text = "Qwen 3.5 Omni";
            Qwen.ToolTip = "Qwen3.5-Omni Flash Realtime";
        }
        Base.Text = existing.Options?.BaseUrl ?? "";
        Region.SelectedIndex = existing.Options?.Region == "sg" ? 1 : 0;
        Pace.SelectedIndex = DesktopBar.PreviewMs switch { 1500 => 0, 430 => 2, _ => 1 };
        PointerMotion.IsChecked = initialMotion = PointerTrail.Animated;
        PointerMotion.IsEnabled = !SystemParameters.HighContrast;
        UpdateReview();

        Key.PasswordChanged += (_, _) => UpdateReview();
        Remember.Checked += (_, _) => UpdateReview();
        Remember.Unchecked += (_, _) => UpdateReview();
        Region.SelectionChanged += (_, _) => UpdateReview();
        Base.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(Base.Text))
            {
                try { Region.SelectedIndex = new DashScopeOptions(baseUrl: Base.Text).Region == "sg" ? 1 : 0; }
                catch (ArgumentException) { /* Validate the complete address on save. */ }
            }
            UpdateReview();
        };
        Loaded += (_, _) =>
        {
            if (existing.ConflictingKeys) Report(Conflict, Key);
            else if (existing.Options == null) Report("请在高级设置中检查百炼地域和 Base URL。");
            if (FirstRun) Key.Focus();
        };
        SizeChanged += (_, _) =>
        {
            if (MaxWidth < 424 || Width < 424)
            {
                Body.Margin = new Thickness(16,14,16,14);
                Credentials.Padding = new Thickness(11,12,11,8);
                Footer.Padding = new Thickness(16,FirstRun ? 0 : 12,16,16);
            }
            if (FirstRun && MaxHeight < 620)
            {
                Wing.Width = 168;
                Wing.Height = 101;
                Welcome.Margin = new Thickness(0,0,0,12);
            }
        };
        Closed += (_, _) => Key.Clear();
    }

    void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Dismiss(object sender, RoutedEventArgs e) => DialogResult = false;

    void UpdateReview()
    {
        Error.Visibility = Visibility.Collapsed;
        using var dashScope = Key.SecurePassword;
        var remember = Remember.IsChecked == true;
        const string reuse = "已配置，留空沿用或粘贴新密钥";
        KeyHelp.Text = currentKey != null && (!remember || remembered) ? reuse : "粘贴从百炼控制台复制的 sk- 密钥";
        KeyHelp.Visibility = dashScope.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StorageNote.Text = remember ? "密钥只保存在本机，由当前 Windows 账户加密。"
            : remembered ? "保存后将删除本机副本，当前会话仍可使用。"
            : FirstRun ? "" : "退出后不保留本次填写的密钥。";
        StorageNote.Visibility = StorageNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool dedicated = false;
        try { dedicated = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn", baseUrl: Base.Text).Dedicated; }
        catch (ArgumentException) { /* An unfinished address cannot enable review. */ }
        ReviewStatus.Text = dedicated && (dashScope.Length > 0 || currentKey != null)
            ? "按住 Shift 点麦克风，可为本次协作开启百炼操作复核。"
            : "留空使用默认地址。开启操作复核需要百炼专属地址。";
    }

    void Report(string message, Control? field = null)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        if (field == null) return;
        if (field == Region || field == Base) Bailian.IsExpanded = true;
        field.Focus();
        field.BringIntoView();
    }

    internal void Save(object sender, RoutedEventArgs e)
    {
        if (Removal.IsVisible) return;
        var entered = Key.Password;
        var key = entered.Length == 0 ? currentKey : entered.Trim();
        if (key == null || !CloudProfile.ValidDashScopeKey(key))
        {
            Report("请填写完整的百炼 sk- 密钥，不能含星号或空格。", Key);
            return;
        }
        if (CloudProfile.SameKey(key, existing.MossKey) || CloudProfile.SameKey(key, savedOtherKey))
        {
            Report(Conflict, Key);
            return;
        }
        DashScopeOptions options;
        try
        {
            options = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn",
                existing.IsMoss == false ? existing.Options?.Model : null, Base.Text);
        }
        catch (ArgumentException ex)
        {
            if (ex.ParamName == "region") Report("所选地域与 Base URL 不匹配，请检查地域。", Region);
            else Report("请复制百炼的 HTTPS 地址，使用 /compatible-mode/v1 路径。", Base);
            return;
        }

        var next = new CloudProfile(key, options);
        var old = existing.Resolve(out _);
        bool changed = old != null && (old.RealtimeEndpoint != next.RealtimeEndpoint || old.Key != next.Key);
        if (Remember.IsChecked == true)
        {
            if (!remembered && entered.Length == 0)
            {
                Report("要在本机记住配置，请重新粘贴密钥。", Key);
                return;
            }
            if (changed && !ClearVoiceGrant()) return;
            // Preserve a previously saved second key without importing one
            // from the environment or exposing it to the active session.
            if (!ProfileStore.Save(new CloudProfile(key, options, mossKey: savedOtherKey)))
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
            DesktopBar.PreviewMs = Pace.SelectedIndex switch { 0 => 1500, 2 => 430, _ => 850 };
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
        VoiceAccessNote.Text = "授权已撤销。下次点麦克风时会重新询问。";
    }

    internal void ClearSettings(object sender, RoutedEventArgs e)
    {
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
