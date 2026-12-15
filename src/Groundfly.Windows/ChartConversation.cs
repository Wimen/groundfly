using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class MainWindow
{
    async void ToggleConversation(object sender, RoutedEventArgs e)
    {
        if (voiceRequest != null) { Halt(); return; }
        Halt();
        var profile = CloudProfile.Current(out var problem);
        if (profile == null) { Log(problem); return; }
        var location = profile.Options.Region == "cn" ? "北京" : "新加坡";
        if (MessageBox.Show(this, $"将持续发送麦克风音频、示例图表画面和操作结果给阿里云百炼（{location}）。" +
                "最长 60 秒，每秒最多一张图。可能产生费用。可随时改口、按 Esc 或切出窗口停止。" +
                (excel != null ? "指令还将同步到新建的 Excel 示例。不会上传 Excel 窗口。" : "仅操作本页示例。"),
                "开始连续协作？", MessageBoxButton.OKCancel, MessageBoxImage.Information,
                MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        using var session = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        voiceRequest = session;
        Continuous.Content = "停止共享";
        Voice.IsEnabled = false;
        Log("连接中 · 等待开始收音");
        try
        {
            using var wire = new DashScopeWire();
            await wire.ConnectAsync(profile.Key, session.Token, profile.Options);
            if (voiceRequest != session) return;
            await RunConversationAsync(wire, Record(), session, null);
        }
        catch (Exception ex)
        {
            if (voiceRequest == session)
                Log(ProviderErrors.Explain(ex) ?? (session.IsCancellationRequested ? "本次共享已结束。" : $"连接中断，已停止共享（{ex.GetType().Name}）"));
        }
        finally
        {
            if (voiceRequest == session) Halt();
        }
    }

    internal Task RunConversationAsync(IRealtimeWire wire, IAsyncEnumerable<byte[]> audio, CancellationTokenSource session,
        Action<string>? observe)
    {
        bool Current() => smoke || ReferenceEquals(voiceRequest, session);
        var capture = new LiveCapture(audio, _ => Task.FromResult(CaptureBoard()),
            () => Current() && ((IChartSurface)this).IsActive,
            () =>
            {
                if (!Current()) return;
                if (marked != null) observe?.Invoke("preview interrupted");
                loop.Interrupt();
                CancelExcelWrite();
                running = false;
            },
            message => { if (Current()) Log(message); });
        return new QwenTurn(wire).ConverseAsync(capture, async (goal, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) return Outcome.Stopped;
            var action = RunModelGoal(goal, ct);
            if (marked != null) observe?.Invoke("preview shown");
            var result = await action;
            observe?.Invoke($"action {result}");
            return result;
        }, session.Token);
    }
}
