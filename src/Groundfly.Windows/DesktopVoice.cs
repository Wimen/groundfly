using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal enum ShareMode { Text, Once, Live }

public partial class DesktopBar
{
    Window? consent;
    bool sharing, allowSimple, captions;
    CancellationTokenSource? livePlan;

    void DismissCurrent(object sender, RoutedEventArgs e) => CancelLivePlan();

    internal void CancelLivePlan()
    {
        if (livePlan == null) return;
        livePlan.Cancel();
        InterruptPlan();
        Hint.Text = "已取消后续步骤，仍在听。已完成的修改会保留。";
    }
    long sharedUntil;
    string sharedMode = "";

    internal bool Review(WindowFrame frame, string region, string model, ShareMode mode = ShareMode.Once)
    {
        captions = allowSimple = false;
        var panel = new StackPanel { Margin = new Thickness(22) };
        var location = region == "cn" ? "北京" : "新加坡";
        var details = mode switch
        {
            ShareMode.Text => "只发送这一张窗口截图和输入的文字。不会打开麦克风。",
            ShareMode.Once => "发送这一张窗口截图和接下来的一句语音，最长 25 秒。",
            _ => "持续发送此窗口画面、麦克风声音和执行状态，最长 60 秒。每秒最多一张图，窗口内随后出现的内容也会共享。"
        };
        panel.Children.Add(new TextBlock { Text = $"与阿里云百炼共享 · {location}", FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = $"{details}请检查隐私信息。调用 {model} 可能产生费用。",
            TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 23, Margin = new Thickness(0, 8, 0, 14)
        });
        panel.Children.Add(new Image { Source = frame.Preview, MaxHeight = 260, Stretch = Stretch.Uniform });
        var automatic = new CheckBox
        {
            Content = "本次允许预览后自动填写空白框、切换复选框和滚动",
            Margin = new Thickness(0, 17, 0, 4), FontSize = 14
        };
        panel.Children.Add(automatic);
        panel.Children.Add(new TextBlock
        {
            Text = "默认每一步先确认。按钮点击和快捷键始终需要确认。", Foreground = Brushes.SlateGray, FontSize = 13
        });
        var partialSpeech = new CheckBox
        {
            Content = "实时字幕和提前定位（启用百炼 Qwen ASR，可能额外计费）",
            Margin = new Thickness(0, 12, 0, 0), FontSize = 14
        };
        if (mode == ShareMode.Live) panel.Children.Add(partialSpeech);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 7, 16, 7) };
        var allow = new Button
        {
            Content = mode switch { ShareMode.Text => "发送图片和文字", ShareMode.Once => "共享并说一句", _ => "开始连续共享" },
            Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(10, 0, 0, 0)
        };
        actions.Children.Add(cancel);
        actions.Children.Add(allow);
        panel.Children.Add(actions);
        consent = new Window { Owner = this, Title = "Groundfly · 确认本次共享", WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = 600, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, Background = Brushes.White,
            MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 36),
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI") };
        allow.Click += (_, _) => consent.DialogResult = true;
        try
        {
            if (consent.ShowDialog() != true) return false;
            allowSimple = automatic.IsChecked == true;
            captions = mode == ShareMode.Live && partialSpeech.IsChecked == true;
            return true;
        }
        finally { consent = null; }
    }

    async void VoiceClick(object sender, RoutedEventArgs e) => await ShareAsync(ShareMode.Once);
    async void ContinuousClick(object sender, RoutedEventArgs e) => await ShareAsync(ShareMode.Live);
    async void TextClick(object sender, RoutedEventArgs e) => await ShareAsync(ShareMode.Text);

    void EndSharing()
    {
        sharedUntil = 0;
        HideMedia();
        AppName.Text = app + "    /    本地";
        AppName.Foreground = Brushes.White;
        LiveButton.Content = "连续语音";
    }

    async Task ShareAsync(ShareMode mode)
    {
        if (submitting || !IsVisible) return;
        if (sharing) { Cancel("已停止共享和待执行的操作"); return; }
        Cancel("准备窗口预览…");
        var text = Command.Text.Trim();
        if (mode == ShareMode.Text && string.IsNullOrWhiteSpace(text))
        {
            Hint.Text = "请输入想让助手做的事，然后点击「看屏发送」。";
            return;
        }
        var profile = CloudProfile.Current(out var problem);
        if (profile == null) { Hint.Text = problem; return; }
        var options = profile.Options;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        request = source;
        var ct = source.Token;
        sharing = true;
        TextButton.IsEnabled = VoiceButton.IsEnabled = LocalButton.IsEnabled = false;
        LiveButton.Content = "取消";
        try
        {
            var frame = await Task.Run(() => WindowFrame.Capture(target), ct).WaitAsync(ct);
            if (request != source || !IsActive) return;
            source.CancelAfter(Timeout.InfiniteTimeSpan);
            if (!Review(frame, options.Region, options.Model, mode) || request != source || !IsActive ||
                target.Frame != frame.Bounds || ct.IsCancellationRequested)
            {
                if (request == source) Cancel("已取消共享或窗口发生变化");
                return;
            }
            var seconds = mode == ShareMode.Live ? 60 : 25;
            source.CancelAfter(TimeSpan.FromSeconds(seconds));
            sharedUntil = Environment.TickCount64 + seconds * 1000;
            sharedMode = mode switch { ShareMode.Text => "仅图文", ShareMode.Once => "单句语音", _ => "窗口与麦克风共享中" };
            AppName.Foreground = Brushes.LightGreen;
            LiveButton.Content = "结束共享";
            Orb.Submit();
            Hint.Text = "正在连接 Qwen…";
            DesktopPlan? plan;
            using (var wire = new DashScopeWire())
            {
                await wire.ConnectAsync(profile.Key, ct, options);
                ct.ThrowIfCancellationRequested();
                if (request != source || !IsActive || target.Frame != frame.Bounds) throw new InvalidOperationException();
                if (mode == ShareMode.Live)
                {
                    await RunDesktopSessionAsync(wire, MainWindow.Record(), frame, allowSimple, ct, subtitles: captions);
                    return;
                }
                var turn = new QwenTurn(wire);
                plan = mode == ShareMode.Text ? await turn.PlanTextAsync(text, frame.Jpeg, ct) :
                    await turn.ListenPlanAsync(MainWindow.Record(), frame.Jpeg, message =>
                    {
                        if (request == source) Hint.Text = message;
                    }, ct);
            }
            // Disconnected before a human has to read or approve any single-turn step.
            EndSharing();
            LiveButton.Content = "取消操作";
            source.CancelAfter(TimeSpan.FromMinutes(2));
            ct.ThrowIfCancellationRequested();
            if (request != source || !IsActive || target.Frame != frame.Bounds) throw new InvalidOperationException();
            if (plan == null) { Hint.Text = "没有收到可用步骤，请换个说法。未执行操作。"; return; }
            await ExecutePlanAsync(plan, allowSimple, ct);
        }
        catch (Exception ex)
        {
            if (request == source) Cancel(ProviderErrors.Explain(ex) ?? (ct.IsCancellationRequested ? "本次会话已结束。请核对窗口中已完成的操作。" :
                "已停止。请检查窗口是否可见、百炼设置、网络及麦克风权限。"));
        }
        finally
        {
            if (request == source) request = null;
            sharing = false;
            TextButton.IsEnabled = VoiceButton.IsEnabled = LocalButton.IsEnabled = true;
            EndSharing();
        }
    }

    internal async Task RunDesktopSessionAsync(IRealtimeWire wire, IAsyncEnumerable<byte[]> audio, WindowFrame frame,
        bool automatic, CancellationToken ct, Action<DesktopMatch>? preview = null, Action<Applied>? applied = null,
        bool subtitles = false)
    {
        var first = true;
        bool CanShare() => !ct.IsCancellationRequested && IsVisible && frame.Bounds == target.Frame &&
            (OwnsFocus() || (submitting && GetForegroundWindow() == target.Handle));
        async Task<byte[]> Snapshot(CancellationToken token)
        {
            if (first) { first = false; return frame.Jpeg; }
            var changed = await Task.Run(() => WindowFrame.Capture(target), token).WaitAsync(token);
            if (frame.Bounds != changed.Bounds) throw new InvalidOperationException();
            return changed.Jpeg;
        }
        async Task<Outcome> RunPlan(DesktopPlan plan, CancellationToken token)
        {
            using var current = CancellationTokenSource.CreateLinkedTokenSource(token);
            livePlan = current;
            SkipPlan.Visibility = Visibility.Visible;
            try { return await ExecutePlanAsync(plan, automatic, current.Token, preview, applied); }
            finally
            {
                SkipPlan.Visibility = Visibility.Collapsed;
                livePlan = null;
            }
        }
        int observed = 0, sent = 0;
        long usage = 0;
        LivePanel.Visibility = Visibility.Visible;
        Heard.Text = subtitles ? "等待实时字幕" : "麦克风已启用";
        var capture = new LiveCapture(audio, Snapshot, CanShare,
            () => { if (!ct.IsCancellationRequested) InterruptPlan(); },
            message => { if (CanShare()) Hint.Text = message; })
        {
            Caption = subtitles ? text => UpdateCue(text, ct) : null,
            Level = value => { MicLevel.Value = value; Orb.Level(value); },
            Usage = tokens => usage += tokens,
            Observed = uploaded =>
            {
                if (uploaded) sent++;
                var count = usage == 0 ? "" : $"   ·   {usage:N0} tokens";
                ScreenCount.Text = $"看屏 {++observed}   ·   已发 {sent} 张" + count;
            }
        };
        try
        {
            await new QwenTurn(wire).ConverseDesktopAsync(capture, RunPlan, ct);
        }
        finally { HideMedia(); }
    }
}
