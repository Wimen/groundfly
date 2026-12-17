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
        if (MessageBox.Show(this, $"{profile.Recipient}将持续收到麦克风音频、示例图表画面和操作结果。" +
                $"最长 60 秒，每秒最多 {(profile.IsMoss ? 5 : 1)} 张图，可能产生费用。可随时改口，按 Esc 或切出窗口停止。" +
                (excel != null ? "指令还将同步到新建的 Excel 示例。不会上传 Excel 窗口。" : "仅操作本页示例。"),
                "开始连续协作？", MessageBoxButton.OKCancel, MessageBoxImage.Information,
                MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        using var session = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        voiceRequest = session;
        Continuous.Content = "停止共享";
        Voice.IsEnabled = false;
        Log($"正在连接 {profile.ModelName}，请在连接后说话。");
        try
        {
            using var provider = new ProviderSession(profile);
            await provider.ConnectAsync(session.Token);
            if (voiceRequest != session) return;
            session.Token.ThrowIfCancellationRequested();
            await RunConversationAsync(provider.Wire, DeviceCapture.Record(), session, null);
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
                InterruptChart();
                running = false;
            },
            message => { if (Current()) Log(message); });
        return wire is IMossWire moss
            ? new MossTurn(moss).ConverseAsync(capture, Execute, MossVideo.Encode, session.Token)
            : new QwenTurn(wire).ConverseAsync(capture, Execute, session.Token);

        async Task<Outcome> Execute(Goal goal, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) return Outcome.Stopped;
            var action = RunModelGoal(goal, ct);
            if (marked != null) observe?.Invoke("preview shown");
            var result = await action;
            observe?.Invoke($"action {result}");
            return result;
        }
    }
}
