using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class ConnectionDialog
{
    CancellationTokenSource? activeCheck;

    // This path has no access to a capture source, speech output or action tools.
    internal Func<CloudProfile, CancellationToken, Task> Probe { get; init; } = CheckModelAsync;

    static async Task CheckModelAsync(CloudProfile draft, CancellationToken token)
    {
        await using var peer = await DesktopMedia.ConnectAsync(draft, token, conversation: false);
        await QwenConnectionCheck.RunAsync(peer, token);
    }

    void CredentialsChanged()
    {
        ResetCheck();
        UpdateReview();
    }

    void ResetCheck()
    {
        var pending = activeCheck;
        activeCheck = null;
        pending?.Cancel();
        TestConnection.Content = "测试连接";
        ConnectionStatus.Visibility = Visibility.Collapsed;
        ConnectionStatus.Text = "";
    }

    void Status(string message, string color)
    {
        ConnectionStatus.Foreground = (Brush)FindResource(color);
        ConnectionStatus.Text = message;
        ConnectionStatus.Visibility = Visibility.Visible;
        ConnectionStatus.BringIntoView();
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(ConnectionStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    async void CheckConnection(object sender, RoutedEventArgs e) => await TestConnectionAsync();

    internal async Task TestConnectionAsync()
    {
        if (!IsVisible || Removal.IsVisible) return;
        if (activeCheck != null)
        {
            ResetCheck();
            return;
        }
        Error.Visibility = Visibility.Collapsed;
        if (ReadDraft(out _) is not { } draft) return;
        using var attempt = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        activeCheck = attempt;
        TestConnection.Content = "取消测试";
        Status("正在测试连接…", "Muted");
        string? failure = null;
        try
        {
            await Probe(draft, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
        }
        catch (Exception ex) { failure = FailureMessage(ex); }

        // A closed dialog, new draft or newer retry owns its own result.
        if (activeCheck != attempt) return;
        activeCheck = null;
        TestConnection.Content = "重新测试";
        if (failure == null) Status("连接正常，模型可用。", "Positive");
        else Status(failure, "Danger");
    }

    // Do not display provider text, credentials, or the service URL.
    internal static string FailureMessage(Exception ex) => ex.Data[nameof(FailureKind)] switch
    {
        FailureKind.Permission => "访问被拒绝。请核对同一业务空间的密钥、地址和模型权限。",
        FailureKind.BillingOrLimit => "调用受限。请检查可用额度或稍后重试。",
        FailureKind.Parameters => "请求未通过。请核对 API Host 和模型权限。",
        FailureKind => "模型暂时无法响应，请稍后重试。",
        _ => ex switch
        {
            MediaStartupException { MissingRuntime: true } => "请安装 Microsoft Edge WebView2 运行时后重试。",
            MediaStartupException => "语音组件无法启动。请重启应用后重试。",
            TimeoutException or OperationCanceledException => "测试超时。请检查网络后重试。",
            HttpRequestException or IOException => "连接失败。请检查网络和 API Host。",
            _ => "未收到有效的模型回复，请重新测试。"
        }
    };
}
