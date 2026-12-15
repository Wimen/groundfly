using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    Window? consent;
    bool voiceBusy;
    bool updatingText;

    internal bool Review(WindowFrame frame, string region, string model)
    {
        var panel = new StackPanel { Margin = new Thickness(20) };
        var location = region == "cn" ? "北京" : "新加坡";
        panel.Children.Add(new TextBlock
        {
            Text = $"将下图、接下来的一句语音和预览结果发送到阿里云百炼（{location}，{model}）。请检查画面中的隐私信息。限时 25 秒，可能产生 API 费用。",
            TextWrapping = TextWrapping.Wrap, FontSize = 15, Margin = new Thickness(0, 0, 0, 14)
        });
        panel.Children.Add(new Image { Source = frame.Preview, MaxHeight = 310, Stretch = Stretch.Uniform });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 7, 16, 7) };
        var allow = new Button { Content = "发送这张图并收音一次", Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(10, 0, 0, 0) };
        actions.Children.Add(cancel);
        actions.Children.Add(allow);
        panel.Children.Add(actions);
        consent = new Window { Owner = this, Title = "Groundfly · 确认本次共享", WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = 610, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, Background = Brushes.White, Content = panel };
        allow.Click += (_, _) => consent.DialogResult = true;
        try { return consent.ShowDialog() == true; }
        finally { consent = null; }
    }

    async void VoiceClick(object sender, RoutedEventArgs e)
    {
        if (submitting) return;
        if (voiceBusy) { Cancel("语音已取消"); return; }
        Cancel("准备窗口预览…");
        var key = Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY");
        if (string.IsNullOrWhiteSpace(key)) { Hint.Text = "请先配置 DASHSCOPE_API_KEY"; return; }
        var region = Environment.GetEnvironmentVariable("GROUNDFLY_REGION") ?? "cn";
        var model = Environment.GetEnvironmentVariable("GROUNDFLY_MODEL") ?? DashScopeWire.DefaultModel;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        request = source;
        voiceBusy = true;
        var localTitle = AppName.Text;
        VoiceButton.Content = "停止";
        try
        {
            _ = DashScopeWire.Endpoint(region, model);
            var frame = await Task.Run(() => WindowFrame.Capture(target), source.Token).WaitAsync(source.Token);
            if (request != source || !IsActive) return;
            source.CancelAfter(Timeout.InfiniteTimeSpan);
            if (!Review(frame, region, model) || request != source || !IsActive ||
                target.Frame != frame.Bounds || source.IsCancellationRequested)
            {
                if (request == source) Cancel("已取消共享或窗口发生变化");
                return;
            }
            source.CancelAfter(TimeSpan.FromSeconds(25));
            AppName.Text = "正与百炼共享已确认的窗口图像和本次语音";
            Hint.Text = "正在连接 Qwen…";
            using var wire = new DashScopeWire();
            await wire.ConnectAsync(key, source.Token, region, model);
            if (request != source || !IsActive || target.Frame != frame.Bounds || source.IsCancellationRequested)
            {
                if (request == source) Cancel("窗口已变化，请重新确认");
                return;
            }
            await VoicePreviewAsync(wire, MainWindow.Record(), frame, source);
        }
        catch (Exception)
        {
            if (request == source) Cancel("语音未完成，请检查窗口画面、麦克风、网络和模型权限。");
        }
        finally
        {
            if (request == source) request = null;
            voiceBusy = false;
            AppName.Text = localTitle;
            VoiceButton.Content = "语音";
        }
    }

    // A model response may prepare one preview. Only the separate confirmation
    // button can commit it. Changing the command revokes the current request.
    internal async Task VoicePreviewAsync(IRealtimeWire wire, IAsyncEnumerable<byte[]> audio,
        WindowFrame frame, CancellationTokenSource source)
    {
        request = source;
        var token = source.Token;
        var outcome = await new QwenTurn(wire).ListenDesktopAsync(audio, frame.Jpeg,
            text => { if (request == source) Hint.Text = text; }, async (command, ct) =>
            {
                var match = await Task.Run(() => target.Locate(command, ct), ct).WaitAsync(ct);
                if (request != source || !IsActive || target.Frame != frame.Bounds || match.Frame != frame.Bounds)
                    return Outcome.Stopped;
                ct.ThrowIfCancellationRequested();
                var prefix = command.Action switch
                {
                    DesktopAction.Point => "指出 ", DesktopAction.Click => "点击 ", _ => "输入 "
                };
                updatingText = true;
                try { Command.Text = prefix + command.Value; }
                finally { updatingText = false; }
                ShowMatch(match);
                Confirm.IsEnabled = false;
                Hint.Text = "已定位，等待预览回执…";
                return Outcome.Pointed;
            }, token);
        if (request != source) return;
        if (outcome != Outcome.Pointed || pending == null || target.Frame != frame.Bounds)
        {
            Cancel("未获得可用目标，请重新定位");
            return;
        }
        Confirm.IsEnabled = pending.Command.Action != DesktopAction.Point;
        Hint.Text = Ready ? "请核对语音指令和蓝框，再点「确认执行」。" : "已标出位置，未执行操作。";
        request = null;
    }
}
