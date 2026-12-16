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
    readonly bool hasStore, remembered, storedDashScope, storedMoss;
    readonly bool initialMotion;
    bool IsMoss => Model.SelectedIndex == 1;

    public bool FirstRun
    {
        get => Welcome.Visibility == Visibility.Visible;
        init
        {
            if (!value) return;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Width = 520;
            TitleBar.Visibility = Preferences.Visibility = ModelHeading.Visibility = ModelHelp.Visibility = Visibility.Collapsed;
            Welcome.Visibility = Visibility.Visible;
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
            SaveButton.Content = "开始使用";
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
        // An existing file alone says nothing about the source of either
        // credential. Environment defaults must never opt into persistence.
        hasStore = ProfileStore.IsSaved;
        var stored = hasStore && CloudProfile.Override != null ? ProfileStore.Load() : null;
        storedDashScope = CloudProfile.SameKey(existing.DashScopeKey, stored?.DashScopeKey);
        storedMoss = CloudProfile.SameKey(existing.MossKey, stored?.MossKey);
        remembered = stored != null && existing.IsMoss == stored.IsMoss && (stored.IsMoss ? storedMoss : storedDashScope);
        Remember.IsChecked = remembered;
        ClearButton.Visibility = hasStore || CloudProfile.Override != null ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Content = hasStore ? "删除本机配置" : "清除本次配置";

        if (existing.Options?.Model == DashScopeWire.EarlierModel)
        {
            Qwen.Content = "Qwen 3.5 Omni";
            Qwen.ToolTip = "Qwen3.5-Omni Flash Realtime";
        }
        Base.Text = existing.Options?.BaseUrl ?? "";
        Region.SelectedIndex = existing.Options?.Region == "sg" ? 1 : 0;
        Model.SelectedIndex = existing.IsMoss switch { true => 1, false => 0, null => -1 };
        Pace.SelectedIndex = DesktopBar.PreviewMs switch { 1500 => 1, 430 => 2, _ => 0 };
        PointerMotion.IsChecked = initialMotion = PointerTrail.Animated;
        PointerMotion.IsEnabled = !SystemParameters.HighContrast;
        ShowProvider();

        Model.SelectionChanged += (_, _) => ShowProvider();
        Key.PasswordChanged += (_, _) => UpdateReview();
        MossKey.PasswordChanged += (_, _) => UpdateReview();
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
            if (existing.ConflictingKeys) Report(CloudProfile.KeyConflict);
            else if (existing.IsMoss == null) Report("请选择实时语音模型。", Model);
            else if (existing.Options == null) Report(IsMoss ? "百炼设置无效，仍可单独使用 MOSS。" :
                "请在高级设置中检查百炼地域和 Base URL。");
            if (FirstRun && Model.SelectedIndex >= 0) (IsMoss ? MossKey : Key).Focus();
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
        Closed += (_, _) => { Key.Clear(); MossKey.Clear(); };
    }

    void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Dismiss(object sender, RoutedEventArgs e) => DialogResult = false;

    void ShowProvider()
    {
        // The same DashScope password box moves into advanced options for
        // MOSS. Switching providers never copies a password between fields.
        var destination = IsMoss ? ReviewKey : ActiveKey;
        if (KeyPanel.Parent != destination)
        {
            ((Panel)KeyPanel.Parent).Children.Remove(KeyPanel);
            destination.Children.Add(KeyPanel);
        }
        MossPanel.Visibility = ReviewKey.Visibility = IsMoss ? Visibility.Visible : Visibility.Collapsed;
        Bailian.IsExpanded = false;
        ModelHelp.Text = IsMoss ? "每秒最多 5 帧桌面画面。每项修改都需你确认。"
            : "每秒最多 1 帧桌面画面，可开启实时字幕和提前定位。";
        UpdateReview();
    }

    void UpdateReview()
    {
        Error.Visibility = Visibility.Collapsed;
        using var dashScope = Key.SecurePassword;
        using var moss = MossKey.SecurePassword;
        var remember = Remember.IsChecked == true;
        const string reuse = "已配置，留空沿用或粘贴新密钥";
        KeyHelp.Text = existing.DashScopeKey != null && (!remember || storedDashScope) ? reuse : "粘贴以 sk- 开头的百炼密钥";
        MossHelp.Text = existing.MossKey != null && (!remember || storedMoss) ? reuse : "粘贴 MOSS 密钥";
        KeyHelp.Visibility = dashScope.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        MossHelp.Visibility = moss.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        StorageNote.Text = remember ? "由当前 Windows 账户加密保存。共享时仍需授权。"
            : remembered ? "保存后将删除本机副本，当前会话仍可使用。"
            : FirstRun ? "" : "退出后不保留本次填写的密钥。";
        StorageNote.Visibility = StorageNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool dedicated = false;
        try { dedicated = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn", baseUrl: Base.Text).Dedicated; }
        catch (ArgumentException) { /* An unfinished address cannot enable review. */ }
        ReviewStatus.Text = dedicated && (dashScope.Length > 0 || existing.DashScopeKey != null)
            ? "共享前可选择百炼决策复核，需单独授权和计费。"
            : IsMoss ? "百炼决策复核可选。请填写百炼密钥和专属地址，共享前另行授权。"
            : "留空使用公共地址。若需百炼决策复核，可粘贴百炼控制台的专属 Base URL。";
    }

    void Report(string message, Control? field = null)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        if (field == null) return;
        if (field == Region || field == Base || IsMoss && field == Key) Bailian.IsExpanded = true;
        field.Focus();
        field.BringIntoView();
    }

    internal void Save(object sender, RoutedEventArgs e)
    {
        if (Removal.IsVisible) return;
        if (Model.SelectedIndex < 0)
        {
            Report("请选择实时语音模型。", Model);
            return;
        }
        var dashScope = Key.Password;
        var moss = MossKey.Password;
        var dashScopeKey = dashScope.Length == 0 ? existing.DashScopeKey : dashScope.Trim();
        var mossKey = moss.Length == 0 ? existing.MossKey : moss.Trim();
        if (IsMoss && !DashScopeOptions.UsableKey(mossKey))
        {
            Report("请填写完整的 MOSS 密钥，不能含星号或空格。", MossKey);
            return;
        }
        if ((!IsMoss || dashScope.Length > 0) && !CloudProfile.ValidDashScopeKey(dashScopeKey))
        {
            Report("请填写完整的百炼 sk- 密钥，不能含星号或空格。", Key);
            return;
        }
        var enteredMoss = moss.Length > 0 && DashScopeOptions.UsableKey(mossKey);
        if (!IsMoss && !enteredMoss) mossKey = existing.MossKey;
        if (CloudProfile.SameKey(dashScopeKey, mossKey) || CloudProfile.SameKey(dashScopeKey, existing.MossKey) ||
            CloudProfile.SameKey(mossKey, existing.DashScopeKey))
        {
            Report(CloudProfile.KeyConflict, IsMoss && moss.Length > 0 ? MossKey : Key);
            return;
        }
        DashScopeOptions options;
        try { options = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn", existing.Options?.Model, Base.Text); }
        catch (ArgumentException ex)
        {
            if (ex.ParamName == "region") Report("所选地域与 Base URL 不匹配，请检查地域。", Region);
            else Report("请复制百炼的 HTTPS 地址，使用 /compatible-mode/v1 路径。", Base);
            return;
        }

        CloudProfile Profile(string? qwen, string? live) => IsMoss
            ? new CloudProfile(live!, options, true, qwen)
            : new CloudProfile(qwen!, options, mossKey: live);
        if (Remember.IsChecked == true)
        {
            // Do not silently copy another provider's environment key into
            // this account's saved profile when only one key was entered.
            var keepDashScope = storedDashScope || dashScope.Length > 0 ? dashScopeKey : null;
            var keepMoss = storedMoss || enteredMoss ? mossKey : null;
            if ((IsMoss ? keepMoss : keepDashScope) == null)
            {
                Report("要在本机记住配置，请重新粘贴密钥。", IsMoss ? MossKey : Key);
                return;
            }
            if (!ProfileStore.Save(Profile(keepDashScope, keepMoss)))
            {
                Report("未能保存到本机。可以取消勾选，仅在本次运行中使用。");
                return;
            }
        }
        else if (remembered && !ProfileStore.Forget())
        {
            Report("未能删除本机配置。原有设置未更改。");
            return;
        }

        CloudProfile.Override = Profile(dashScopeKey, mossKey);
        if (!FirstRun)
        {
            DesktopBar.PreviewMs = Pace.SelectedIndex switch { 1 => 1500, 2 => 430, _ => 850 };
            if (PointerMotion.IsEnabled && PointerMotion.IsChecked != initialMotion)
                PointerTrail.MotionPreference = PointerMotion.IsChecked;
        }
        DialogResult = true;
    }

    internal void ClearSettings(object sender, RoutedEventArgs e)
    {
        if (!hasStore) { CloudProfile.Override = null; DialogResult = true; return; }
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

public partial class MainWindow
{
    void Settings(object sender, RoutedEventArgs e)
    {
        Halt();
        if (new ConnectionDialog { Owner = this }.ShowDialog() == true)
        {
            ResetVoiceConsent();
            Log(CloudProfile.Override == null ? "已清除模型设置。" : "模型设置已更新。");
        }
    }
}
