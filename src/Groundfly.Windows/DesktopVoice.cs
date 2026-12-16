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
    bool sharing, allowSimple, captions, useDecision;
    int decisions;
    string reviewStatus = "";

    DesktopReview ReviewFor(IDecider decider, string? request, bool spoken = false) =>
        new(decider, request, spoken)
        {
            Observed = (_, result, elapsed) =>
            {
                var count = decider is BailianDecider service ? service.Requests : ++decisions;
                reviewStatus = result == null ? " · 复核不可用" : $" · 复核 {count} 次 {elapsed} ms";
            }
        };
    CancellationTokenSource? livePlan;

    string screenCount = "";
    bool firstSamples;
    internal bool CanSkip => livePlan != null;

    internal async void BeginVoice()
    {
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
        if (IsVisible && IsActive && !sharing) await ShareAsync(ShareMode.Live);
    }

    async void ToggleVoice(object? sender, EventArgs e)
    {
        if (demoRunning) return;
        if (sharing)
        {
            Cancel("已停止共享");
            if (LivePanel.IsVisible) LiveState.Text = "正在结束";
            return;
        }
        await ShareAsync(ShareMode.Live);
    }

    void ShowSession(string text, bool voice)
    {
        EntryPanel.Visibility = Visibility.Collapsed;
        LivePanel.Visibility = Visibility.Visible;
        LiveState.Text = text;
        Voice.IsChecked = true;
        Voice.ToolTip = voice ? "停止语音和窗口共享 · F8 取消本轮 · Esc 退出" : "停止本次共享";
        System.Windows.Automation.AutomationProperties.SetName(Voice, voice ? "关闭 Voice 并停止共享" : "结束本次共享");
        Capsule.Padding = new Thickness(4,2,2,2);
        Capsule.Margin = new Thickness(0,40,0,0);
        Orb.HorizontalAlignment = HorizontalAlignment.Center;
        Orb.VerticalAlignment = VerticalAlignment.Top;
        Orb.Margin = new Thickness(0);
        Orb.Height = Orb.Width = 48;
        Hint.Text = "";
        if (IsActive) Voice.Focus();
    }

    void SetPhase(VoicePhase phase)
    {
        if (phase == VoicePhase.Starting) LiveState.Text = "准备中";
        if (phase is VoicePhase.Hearing or VoicePhase.Interrupted or VoicePhase.Listening)
            LiveState.Text = firstSamples ? "正在听" : "准备中";
        if (phase == VoicePhase.Thinking) LiveState.Text = "思考中";
        if (phase == VoicePhase.Reviewing) LiveState.Text = "核对中";
        if (phase == VoicePhase.Interrupted) Hint.Text = "已停下，正在听";
        if (phase is VoicePhase.Starting or VoicePhase.Hearing) Hint.Text = "";
    }

    void RenderLevel(double value)
    {
        if (!firstSamples)
        {
            firstSamples = true;
            LiveState.Text = "正在听";
        }
        Orb.Level(value);
    }

    internal void CancelLivePlan()
    {
        if (livePlan == null) return;
        livePlan.Cancel();
        InterruptPlan();
        Hint.Text = "本轮已停止，仍在听";
    }
    long sharedUntil;
    string sharedMode = "";

    internal bool Review(WindowFrame frame, string region, string model, ShareMode mode = ShareMode.Once, bool dedicated = false)
    {
        captions = allowSimple = useDecision = false;
        decisions = 0;
        reviewStatus = "";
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
        var decision = new CheckBox
        {
            Name = "DecisionOptIn",
            Content = "附加百炼决策复核  ·  decision-model，单独计费",
            IsEnabled = dedicated, Margin = new Thickness(0, 12, 0, 3), FontSize = 14
        };
        panel.Children.Add(decision);
        panel.Children.Add(new TextBlock
        {
            Text = dedicated ?
                "勾选后，另发送本窗口的后续截图、请求文字或字幕、步骤及候选位置。最长 60 秒，最多 8 次，每次 1 至 2 张图。不会自动重试。" :
                "使用决策复核需在百炼设置中粘贴工作空间的按量付费 Base URL。",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, FontSize = 13, LineHeight = 20
        });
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
            useDecision = dedicated && decision.IsChecked == true;
            captions = mode == ShareMode.Live && partialSpeech.IsChecked == true;
            return true;
        }
        finally { consent = null; }
    }

    void EndSharing()
    {
        sharedUntil = 0;
        reviewStatus = "";
        HideMedia();
        Capsule.ToolTip = $"{app} · 本地 · Esc 收起";
    }

    async Task ShareAsync(ShareMode mode)
    {
        if (submitting || demoRunning || !IsVisible) return;
        if (sharing) { Cancel("已停止共享和待执行的操作"); return; }
        Cancel("准备窗口预览…");
        var text = Command.Text.Trim();
        if (mode == ShareMode.Text && string.IsNullOrWhiteSpace(text))
        {
            Hint.Text = "请输入想让助手做的事";
            return;
        }
        var profile = CloudProfile.Current(out var problem);
        if (profile == null)
        {
            consent = new ConnectionDialog { Owner = this, Topmost = true, ShowInTaskbar = false };
            try { if (consent.ShowDialog() != true) { Hint.Text = ""; return; } }
            finally { consent = null; }
            if (!OwnsFocus()) return;
            profile = CloudProfile.Current(out problem);
            if (profile == null) { Hint.Text = problem; return; }
        }
        var options = profile.Options;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        request = source;
        var ct = source.Token;
        sharing = true;
        Command.IsReadOnly = true;
        try
        {
            var frame = await Task.Run(() => WindowFrame.Capture(target), ct).WaitAsync(ct);
            if (request != source || !IsActive) return;
            source.CancelAfter(Timeout.InfiniteTimeSpan);
            if (!Review(frame, options.Region, options.Model, mode, options.Dedicated) || request != source || !IsActive ||
                target.Frame != frame.Bounds || ct.IsCancellationRequested)
            {
                if (request == source) Cancel("已取消共享或窗口发生变化");
                return;
            }
            var decider = useDecision ? new BailianDecider(options, profile.Key) : null;
            var seconds = mode == ShareMode.Live || useDecision ? 60 : 25;
            source.CancelAfter(TimeSpan.FromSeconds(seconds));
            sharedUntil = Environment.TickCount64 + seconds * 1000;
            sharedMode = mode switch { ShareMode.Text => "仅图文", ShareMode.Once => "单句语音", _ => "窗口与麦克风共享中" };
            ShowSession(mode == ShareMode.Text ? "发送中" : "连接中", mode != ShareMode.Text);
            Pulse();
            DesktopPlan? plan;
            using (var wire = new DashScopeWire())
            {
                using var omni = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (mode != ShareMode.Live) omni.CancelAfter(TimeSpan.FromSeconds(25));
                await wire.ConnectAsync(profile.Key, omni.Token, options);
                ct.ThrowIfCancellationRequested();
                if (request != source || !IsActive || target.Frame != frame.Bounds) throw new InvalidOperationException();
                if (mode == ShareMode.Live)
                {
                    await RunDesktopSessionAsync(wire, MainWindow.Record(), frame, allowSimple, ct, subtitles: captions, decider: decider);
                    return;
                }
                var turn = new QwenTurn(wire);
                plan = mode == ShareMode.Text ? await turn.PlanTextAsync(text, frame.Jpeg, omni.Token) :
                    await turn.ListenPlanAsync(MainWindow.Record(), frame.Jpeg, message =>
                    {
                        if (request == source) Hint.Text = message;
                    }, omni.Token);
            }
            // Omni is disconnected. Extra observation is possible only when
            // separately approved, within the original 60-second deadline.
            if (decider == null)
            {
                EndSharing();
                Command.IsReadOnly = false;
                source.CancelAfter(TimeSpan.FromMinutes(2));
            }
            else
            {
                sharedMode = "复核共享中 · 麦克风已关";
                ShowSession("复核中", false);
            }
            ct.ThrowIfCancellationRequested();
            if (request != source || !IsActive || target.Frame != frame.Bounds) throw new InvalidOperationException();
            if (plan == null) { Hint.Text = "没有收到可用步骤，请换个说法。未执行操作。"; return; }
            await ExecutePlanAsync(plan, allowSimple, ct, review: decider == null ? null :
                ReviewFor(decider, mode == ShareMode.Text ? text : null));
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
            Command.IsReadOnly = false;
            EndSharing();
        }
    }

    internal async Task RunDesktopSessionAsync(IRealtimeWire wire, IAsyncEnumerable<byte[]> audio, WindowFrame frame,
        bool automatic, CancellationToken ct, Action<DesktopMatch>? preview = null, Action<Applied>? applied = null,
        bool subtitles = false, IDecider? decider = null)
    {
        var first = true;
        string? speech = null;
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
            try
            {
                var review = decider == null ? null : ReviewFor(decider, speech, subtitles);
                return await ExecutePlanAsync(plan, automatic, current.Token, preview, applied, review);
            }
            finally
            {
                livePlan = null;
            }
        }
        int observed = 0, sent = 0;
        long usage = 0;
        ShowSession("准备中", true);
        if (sharedUntil == 0)
        {
            sharedUntil = Environment.TickCount64 + 60_000;
            sharedMode = "窗口与音频";
        }
        if (subtitles) _ = LearnControlsAsync(ct);
        Heard.Text = "";
        var capture = new LiveCapture(audio, Snapshot, CanShare,
            () => { if (!ct.IsCancellationRequested) InterruptPlan(); },
            message => { if (CanShare()) Hint.Text = message; })
        {
            SpokenRequest = subtitles && decider != null ? value => speech = value : null,
            Caption = subtitles ? text => UpdateCue(text, ct) : null,
            Level = RenderLevel,
            Phase = SetPhase,
            Usage = tokens => usage += tokens,
            Observed = uploaded =>
            {
                if (uploaded) sent++;
                var count = usage == 0 ? "" : $"   ·   {usage:N0} tokens";
                screenCount = $"看屏 {++observed}   ·   已发 {sent} 张" + count;
            }
        };
        try
        {
            await new QwenTurn(wire).ConverseDesktopAsync(capture, RunPlan, ct);
        }
        finally
        {
            EndSharing();
        }
    }
}
