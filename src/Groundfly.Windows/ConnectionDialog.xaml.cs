using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

// Desktop settings are process-local. No preferences file, registry entry,
// environment mutation, key echo, URL history or implicit connection.
internal sealed class CloudProfile(string key, DashScopeOptions options)
{
    internal string Key { get; } = key;
    internal DashScopeOptions Options { get; } = options;
    internal static CloudProfile? Override { get; set; }

    internal static CloudProfile? Current(out string problem)
    {
        problem = "";
        if (Override != null) return Override;
        var key = Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY");
        if (!DashScopeOptions.UsableKey(key))
        {
            problem = "请在主窗口的「百炼设置」中填写完整 API Key。";
            return null;
        }
        try { return new CloudProfile(key!, DashScopeOptions.FromEnvironment()); }
        catch (ArgumentException)
        {
            problem = "请在「百炼设置」中检查 Base URL、地域和模型。";
            return null;
        }
    }
}

public partial class ConnectionDialog : Window
{
    readonly CloudProfile? existing;

    public ConnectionDialog()
    {
        InitializeComponent();
        existing = CloudProfile.Current(out _);
        if (existing != null) KeyHelp.Text = "已配置密钥。留空沿用当前密钥，粘贴新密钥可替换。";
        DashScopeOptions? options = existing?.Options;
        if (options == null)
        {
            try { options = DashScopeOptions.FromEnvironment(); }
            catch (ArgumentException) { Error.Text = "环境变量中的接入地址或模型无效，请在此重新填写。"; }
        }
        Base.Text = options?.BaseUrl ?? "";
        Model.SelectedIndex = options?.Model == DashScopeWire.EarlierModel ? 1 : 0;
        Region.SelectedIndex = options?.Region == "sg" ? 1 : 0;
        Base.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(Base.Text)) return;
            try { Region.SelectedIndex = new DashScopeOptions(baseUrl: Base.Text).Region == "sg" ? 1 : 0; }
            catch (ArgumentException) { /* Validate only after the paste or edit is finished. */ }
        };
        Closed += (_, _) => Key.Clear();
    }

    internal void Save(object sender, RoutedEventArgs e)
    {
        var key = Key.Password.Length == 0 ? existing?.Key : Key.Password.Trim();
        if (!DashScopeOptions.UsableKey(key) || !key!.StartsWith("sk-", StringComparison.Ordinal) || key.Length < 10)
        {
            Error.Text = "请填入完整的 sk- 密钥，不能含星号或空格。";
            return;
        }
        try
        {
            var options = new DashScopeOptions(Region.SelectedIndex == 1 ? "sg" : "cn",
                Model.SelectedIndex == 1 ? DashScopeWire.EarlierModel : DashScopeWire.DefaultModel, Base.Text);
            CloudProfile.Override = new CloudProfile(key, options);
            DialogResult = true;
        }
        catch (ArgumentException ex)
        {
            Error.Text = ex.ParamName == "region" ? "所选地域与 Base URL 不匹配。"
                : "请复制百炼左侧的 HTTPS 地址，使用 /compatible-mode/v1 路径。";
        }
    }

    void ClearSettings(object sender, RoutedEventArgs e)
    {
        CloudProfile.Override = null;
        DialogResult = true;
    }
}

public partial class MainWindow
{
    void Settings(object sender, RoutedEventArgs e)
    {
        Halt();
        if (new ConnectionDialog { Owner = this }.ShowDialog() == true)
        {
            informed = false;
            Log(CloudProfile.Override == null ? "已清除本次设置，恢复启动时的环境变量。" :
                "已保存到本次运行。开始语音后才会连接百炼。");
        }
    }
}
