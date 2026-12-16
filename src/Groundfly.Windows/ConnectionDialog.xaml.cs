using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class ConnectionDialog : Window
{
    readonly ConnectionDefaults existing;
    bool IsMoss => Model.SelectedIndex == 1;

    public ConnectionDialog() : this(CloudProfile.Defaults()) { }

    internal ConnectionDialog(ConnectionDefaults settings)
    {
        InitializeComponent();
        DialogLayout.Fit(this);
        existing = settings;
        const string reuse = "已配置密钥。留空沿用，粘贴新密钥可替换。";
        if (existing.DashScopeKey != null) KeyHelp.Text = reuse;
        if (existing.MossKey != null) MossHelp.Text = reuse;
        if (existing.Options?.Model == DashScopeWire.EarlierModel)
            Qwen.Content = "Qwen3.5-Omni Flash Realtime（环境变量）";
        Base.Text = existing.Options?.BaseUrl ?? "";
        Region.SelectedIndex = existing.Options?.Region == "sg" ? 1 : 0;
        Model.SelectedIndex = existing.IsMoss switch { true => 1, false => 0, null => -1 };
        ShowProvider();
        if (existing.ConflictingKeys) Report(CloudProfile.KeyConflict);
        else if (existing.IsMoss == null) Report("无法识别 GROUNDFLY_PROVIDER，请选择实时模型。");
        else if (existing.Options == null) Report(IsMoss ? "百炼的环境设置无效，仍可单独使用 MOSS。" :
            "百炼的环境设置无效，请重新核对地域、Base URL 和模型。");

        Model.SelectionChanged += (_, _) => ShowProvider();
        Key.PasswordChanged += (_, _) => UpdateReview();
        MossKey.PasswordChanged += (_, _) => Error.Visibility = Visibility.Collapsed;
        Region.SelectionChanged += (_, _) => UpdateReview();
        Base.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(Base.Text))
            {
                try { Region.SelectedIndex = new DashScopeOptions(baseUrl: Base.Text).Region == "sg" ? 1 : 0; }
                catch (ArgumentException) { /* Wait for the complete address before reporting errors. */ }
            }
            UpdateReview();
        };
        Loaded += (_, _) => Model.Focus();
        Closed += (_, _) => { Key.Clear(); MossKey.Clear(); };
    }

    void ShowProvider()
    {
        MossPanel.Visibility = IsMoss ? Visibility.Visible : Visibility.Collapsed;
        Bailian.Visibility = Model.SelectedIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
        Bailian.IsExpanded = !IsMoss;
        ScopeTitle.Text = IsMoss ? "百炼决策复核（可选）" : "百炼连接";
        ModelHelp.Text = Model.SelectedIndex < 0 ? "" : IsMoss
            ? "实时共享时，MOSS 每秒最多接收 5 张窗口截图。字幕由模型提供。"
            : "实时共享时，百炼每秒最多接收 1 张窗口截图。字幕可单独开启。";
        BaseLabel.Text = IsMoss ? "百炼专属 Base URL" : "按量付费 Base URL（可选）";
        AddressHelp.Text = IsMoss ? "复核时使用这组百炼凭据，MOSS 只使用上方的 MOSS 密钥。"
            : "留空使用公共地址。决策复核需要专属地址。";
        UpdateReview();
    }

    void UpdateReview()
    {
        Error.Visibility = Visibility.Collapsed;
        ReviewStatus.Visibility = Model.SelectedIndex < 0 ? Visibility.Collapsed : Visibility.Visible;
        bool dedicated = false;
        try { dedicated = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn", baseUrl: Base.Text).Dedicated; }
        catch (ArgumentException) { /* An unfinished address cannot enable review. */ }
        using var entered = Key.SecurePassword;
        var hasKey = entered.Length > 0 || existing.DashScopeKey != null;
        ReviewStatus.Text = dedicated && hasKey
            ? "每次共享前可勾选百炼决策复核，单独计费。"
            : IsMoss ? "如需复核，请填写百炼 API Key 和专属地址。每次共享前单独授权。"
            : "两个实时模型共用这组百炼设置。仅在你勾选后才会复核。";
    }

    void Report(string message, Control? field = null)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        if (field == null) return;
        if (field == Key || field == Region || field == Base) Bailian.IsExpanded = true;
        field.Focus();
        field.BringIntoView();
    }

    internal void Save(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedIndex < 0)
        {
            Report("请选择实时模型。", Model);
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
        if (!IsMoss && !DashScopeOptions.UsableKey(mossKey)) mossKey = existing.MossKey;
        if (CloudProfile.SameKey(dashScopeKey, mossKey) || CloudProfile.SameKey(dashScopeKey, existing.MossKey) ||
            CloudProfile.SameKey(mossKey, existing.DashScopeKey))
        {
            Report(CloudProfile.KeyConflict, IsMoss && moss.Length > 0 ? MossKey : Key);
            return;
        }
        try
        {
            var options = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn", existing.Options?.Model, Base.Text);
            CloudProfile.Override = IsMoss
                ? new CloudProfile(mossKey!, options, true, dashScopeKey)
                : new CloudProfile(dashScopeKey!, options, mossKey: mossKey);
            DialogResult = true;
        }
        catch (ArgumentException ex)
        {
            if (ex.ParamName == "region") Report("所选地域与 Base URL 不匹配，请检查地域。", Region);
            else Report("请复制百炼左侧的 HTTPS 地址，使用 /compatible-mode/v1 路径。", Base);
        }
    }

    void ClearSettings(object sender, RoutedEventArgs e)
    {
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
            window.MaxWidth = Math.Min(window.MaxWidth, Math.Max(360, area.Width / dpi.DpiScaleX - 24));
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
            Log(CloudProfile.Override == null ? "已清除本次设置，恢复启动时的环境变量。" :
                "模型设置已保存，仅在本次运行中有效。");
        }
    }
}
