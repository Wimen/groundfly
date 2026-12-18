using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal enum ShareMode { Text, Once, Live, Steps, Continuous, Request }

public partial class DesktopBar
{
    bool prompting;
    internal const string MicHint = "语音协作 · 按住 Shift 点击可调整本次选项";
    internal const string DisplayNotice = "无法共享桌面\n请检查显示设置";
    internal const string RestartNotice = "语音已中断\n点翼标重试";
    internal string? DockNotice { get; private set; }
    bool sharing, allowSimple, captions, useDecision, guideOnly;
    string reviewStatus = "";

    DesktopReview ReviewFor(IDecider decider, string? request, bool spoken = false) =>
        new(decider, request, spoken)
        {
            Observed = (_, result, _) => reviewStatus = result == null ? " · 复核不可用" : " · 已复核"
        };
    CancellationTokenSource? livePlan;
    LiveIntent? utterance;
    ScreenTimeline? screens;
    (LiveIntent Intent, EditorSurface Surface, DesktopScreen.Layout Layout)? editBinding;
    internal bool CurrentViewSent => screens?.Latest?.Revision == dispatch.ScreenRevision;

    // A task invitation has no input arguments or location. The track
    // planner starts by requesting a newer frame. It cannot reuse this
    // observation as permission for a click, edit or settings change.
    internal static bool CanObserveAgain(DesktopCommand command,FrameCheck view,bool onTracks) =>
        onTracks && view==FrameCheck.Review &&
        command==new DesktopCommand(DesktopAction.Collaborate,command.Value);
    internal event Action<IntentProgress>? IntentChanged;

    void InvalidateView()
    {
        utterance?.Cancel();
        dispatch.InvalidateScreen();
        if (screens!=null && !voiceInTask && LiveState.Text=="正在听") RefreshListening();
    }

    bool firstSamples;
    Channel<bool>? skipRequests;
    volatile VoicePhase phase;
    long localSkipUntil;
    internal bool CanSkip => livePlan != null || skipRequests != null &&
        (phase is VoicePhase.Hearing or VoicePhase.Thinking or VoicePhase.Reviewing || Highlighted || VisibleNotes!=null ||
            Volatile.Read(ref localSkipUntil) > Environment.TickCount64);

    static bool AdjustVoice => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    // Select the voice-only layout before the HWND is shown. The editor
    // belongs to the separate test harness, including during cold startup,
    // a rejected permission and a failed connection.
    bool voiceEntry;
    internal void PrepareVoiceEntry()
    {
        voiceEntry=true;
        AllowHoverTips(false);
        EntryPanel.Visibility=Steps.Visibility=Visibility.Collapsed;
        InputRow.Children.Remove(EntryPanel);
        EntryAction.Children.Remove(Steps);
        Command.IsEnabled=false;
        LivePanel.Visibility=Visibility.Visible;
        ShowPhase("准备中",working:true);
        Voice.IsChecked=false;
        Voice.ToolTip="取消";
        System.Windows.Automation.AutomationProperties.SetName(Voice,"取消");
        ShareStatus.Text="尚未共享";
    }

    internal async void BeginVoice()
    {
        // The user may release Shift before the dock has finished opening.
        var adjust = AdjustVoice;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
        if (IsVisible && IsActive && !sharing) await ShareAsync(ShareMode.Live, adjust);
        if (voiceEntry && IsVisible && !sharing && !CollaborationOpen) Close();
    }

    Func<bool>? configureVoice;

    internal void RequireVoiceSetup(Func<bool> configure)
    {
        configureVoice = configure;
        Steps.Visibility = Visibility.Collapsed;
        ComposerMode();
    }

    void ComposerMode()
    {
        Voice.Sending = !string.IsNullOrWhiteSpace(Command.Text);
        if (configureVoice != null)
        {
            Voice.ToolTip = Voice.Sending ? "提交指令 · Enter" : "配置语音";
            System.Windows.Automation.AutomationProperties.SetName(Voice,Voice.Sending ? "提交指令" : "配置语音");
            return;
        }
        Voice.ToolTip = Voice.Sending ? "提交指令 · Enter\n单次图文请求 · Ctrl+Enter\n分步处理当前窗口 · Ctrl+Shift+Enter" :
            target.Desktop ? MicHint : $"打开语音，先预览 {app}";
        System.Windows.Automation.AutomationProperties.SetName(Voice,Voice.Sending ? "提交指令" : "开启语音");
    }

    async void ToggleVoice(object? sender, EventArgs e)
    {
        if (demoRunning) return;
        if (localRelease != null) { Cancel("已停止本机听写。"); return; }
        if (sharing)
        {
            Cancel(dispatch.Busy || RequireFreshReview ? "已停止共享，请核对刚才发出的操作。" : "已停止共享");
            if (LivePanel.IsVisible) ShowPhase("正在结束");
            return;
        }
        if (voiceEntry) { Close(); return; }
        if (Voice.Sending) await SubmitAsync();
        else if (configureVoice != null)
        {
            if (prompting || submitting || !IsActive) return;
            prompting = true;
            try
            {
                if (configureVoice())
                {
                    configureVoice = null;
                    Steps.ClearValue(VisibilityProperty);
                    ComposerMode();
                    Hint.Text = "已配置。点麦克风开始协作。";
                }
            }
            finally
            {
                prompting = false;
                if (IsActive && EntryPanel.IsVisible) Command.Focus();
            }
        }
        else await ShareAsync(ShareMode.Live, AdjustVoice);
    }

    void ShowPhase(string label, bool working = false)
    {
        LiveState.Text = label;
        Orb.Working(working);
    }

    void ShowSession(string text, ShareMode? mode)
    {
        EntryPanel.Visibility = Visibility.Collapsed;
        ShareStatus.Text="共享中";
        LivePanel.Visibility = Visibility.Visible;
        ShowPhase(text, working: true);
        var permission = guideOnly ? "只做指引" : allowSimple ? "简单操作预览后执行" : "每一步都问我";
        var scope = mode == ShareMode.Steps ? "仅此窗口 · 麦克风关闭" : target.Desktop ? "整个桌面" : "当前窗口";
        var description = $"{scope} · {permission}";
        LiveState.ToolTip = SharingNotice.ToolTip = description;
        System.Windows.Automation.AutomationProperties.SetHelpText(LiveState, description);
        Voice.Sending = false;
        Voice.IsChecked = true;
        Voice.ToolTip = mode switch
        {
            ShareMode.Live => "停止语音和画面共享",
            ShareMode.Once => "停止单句语音",
            _ => "停止本次共享"
        };
        ShowStopControls();
        System.Windows.Automation.AutomationProperties.SetName(Voice,
            mode is ShareMode.Live or ShareMode.Once ? "关闭麦克风并停止共享" : "结束本次共享");
        Hint.Text = "";
        if (IsActive) Voice.Focus();
    }

    // RegisterHotKey can fail independently for either key. Leave the
    // existing stop switch available; offer a click to skip only as needed.
    void ShowStopControls()
    {
        var canEscape = !Following || stopKey;
        StopShortcut.Text = canEscape ? "  ·  Esc 结束" : "  ·  点右侧按钮结束";
        System.Windows.Automation.AutomationProperties.SetHelpText(Confirm, canEscape ?
            "仅确认当前这一步，Esc 退出协作" : "仅确认当前这一步，点右侧按钮结束共享");
        ShowSkipControl();
    }

    void ShowSkipControl()
    {
        bool skip = CanSkip && LivePanel.IsVisible;
        bool key = !Following || skipKey;
        SkipShortcut.Visibility = skip && key ? Visibility.Visible : Visibility.Collapsed;
        SkipNow.Visibility = skip && !key ? Visibility.Visible : Visibility.Collapsed;
    }

    void SkipTurn(object sender, RoutedEventArgs e) => CancelLivePlan();

    // The meter and video acknowledgement may reach the dispatcher in
    // either order. Neither callback owns an in-flight answer or preview.
    const string WaitingForView = "正在获取画面", EarlySpeech = "听到了，正在获取画面";
    internal static string? ListeningStatus(VoicePhase phase,bool samples,bool currentView) => phase switch
    {
        VoicePhase.Starting or VoicePhase.Hearing or VoicePhase.Interrupted or VoicePhase.Listening =>
            samples && currentView ? "正在听" :
            phase==VoicePhase.Hearing ? EarlySpeech :
            samples ? WaitingForView : "准备中",
        _ => null
    };

    void RefreshListening()
    {
        if (ListeningStatus(phase,firstSamples,CurrentViewSent) is { } label)
            ShowPhase(label,working:label!="正在听");
    }

    void SetPhase(VoicePhase phase)
    {
        if (phase != VoicePhase.Thinking) RetireDraft();
        this.phase = phase;
        if (phase is VoicePhase.Hearing or VoicePhase.Thinking or VoicePhase.Starting)
            Volatile.Write(ref localSkipUntil,0);
        ShowSkipControl();
        RefreshListening();
        if (phase == VoicePhase.Thinking) ShowPhase("思考中", working: true);
        if (phase == VoicePhase.Reviewing) ShowPhase("核对中", working: true);
        if (phase == VoicePhase.Interrupted)
        {
            if (utterance == null && VisibleDrawing is ScreenNote) Clear();
            Hint.Text = InterruptedHint;
        }
        if (phase == VoicePhase.RestartRequired && Following && (voiceEntry || PassiveDesktop))
            DockNotice = RestartNotice;
        if (phase is VoicePhase.Starting or VoicePhase.Hearing) Hint.Text = "";
    }

    void RenderLevel(double value)
    {
        // The compact task strip reuses the same measured signal, not a
        // simulated listening animation. Keep its layout and icon fixed.
        if (voiceInTask)
        {
            TaskMicLevel.Opacity = TaskMic.IsVisible && PointerTrail.Animated
                ? Math.Sqrt(Math.Clamp(value - .04,0,1)) : 0;
            return;
        }
        if (!firstSamples)
        {
            firstSamples = true;
            RefreshListening();
        }
        long until = Volatile.Read(ref localSkipUntil);
        if (until != 0)
        {
            if (Environment.TickCount64 >= until) Interlocked.CompareExchange(ref localSkipUntil,0,until);
            ShowSkipControl();
        }
        Waveform.Level(value);
    }

    string InterruptedHint => dispatch.Busy || RequireFreshReview
        ? "后续已停止，之前的操作可能已生效。请核对窗口。"
        : "本轮已停止";

    internal void CancelLivePlan()
    {
        if (!CanSkip) return;
        DropNotes();
        RetireDraft();
        InvalidateView();
        Volatile.Write(ref localSkipUntil,0);
        // Stop native work synchronously. The reader also needs a signal
        // to discard buffered speech and retire the cloud response.
        livePlan?.Cancel();
        skipRequests?.Writer.TryWrite(true);
        InterruptPlan();
        Hint.Text = InterruptedHint;
    }
    long sharedUntil;
    string sharedMode = "";

    internal sealed record ShareChoice(Permission Mode, bool Captions = false, bool ReviewSteps = false,
        bool MayContinue = false);

    // Capture the original destination before acquiring pixels. Bind the
    // grant to this bar, window, document and text through provider teardown.
    // A changed title or client area invalidates it even at the same HWND.
    internal sealed class RequestOrigin(DesktopBar owner,string text)
    {
        readonly DesktopTarget selected=owner.target;
        readonly WindowTaskStamp stamp=owner.TaskStamp();
        readonly ControlScope? scope=owner.target.Background ? null : ControlScope.Read(owner.target);
        bool consumed;

        internal static RequestOrigin? Capture(DesktopBar owner,string text)
        {
            // An unreadable client area or title must not turn a normal
            // one-image question into a grant to follow that application.
            try
            {
                var origin=new RequestOrigin(owner,text);
                return origin.selected.Background || origin.stamp.Title!=null ? origin : null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        internal bool Current()
        {
            try
            {
                return !consumed && selected==owner.target && selected.Desktop && selected.Visible &&
                    owner.IsActive && owner.OwnsFocus() && !owner.PassiveDesktop &&
                    owner.Command.Text.Trim()==text && owner.TaskStamp()==stamp &&
                    (selected.Background || scope==ControlScope.Read(selected));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        internal bool Take(DesktopCommand step)
        {
            if (step!=new DesktopCommand(DesktopAction.Collaborate,text) || !Current() ||
                owner.dispatch.Busy || owner.RequireFreshReview) return false;
            consumed=true;
            return true;
        }
    }

    // First use needs monitor geometry only. Do not acquire any pixels,
    // audio or provider connection before the deliberate microphone grant.
    internal ShareChoice? AuthorizeVoice(DesktopScreen.Layout screen, CloudProfile profile, Func<bool> current)
    {
        if (!target.Desktop) return null;
        var grant = VoiceGrant.Read(profile,screen);
        if (grant != null) return current() ? new(grant.Mode) : null;
        var dialog = new VoicePermissionDialog(this,screen.Count,profile.IsMoss);
        prompting = true;
        try
        {
            if (dialog.ShowDialog() != true || !current()) return null;
            if (!VoiceGrant.Remember(profile,screen,dialog.ModeChoice))
            {
                VoiceGrant.Revoke();
                Hint.Text = "未能记住授权，仅本次有效。";
            }
            return new(dialog.ModeChoice);
        }
        finally { prompting = false; }
    }

    // One-shot sends and the explicit Shift options never update a grant.
    internal ShareChoice? Review(WindowFrame frame, CloudProfile profile, ShareMode mode,
        Permission? initial, Func<bool> current)
    {
        var dialog = new ShareDialog(this,frame,app,mode,profile.DecisionKey != null,profile.IsMoss);
        if (mode != ShareMode.Steps && initial is { } modeChoice) dialog.Mode.SelectedIndex = (int)modeChoice;
        prompting = true;
        try
        {
            if (dialog.ShowDialog() != true || !current()) return null;
            if (mode == ShareMode.Steps) return new(Permission.Ask);
            if (mode == ShareMode.Continuous) return new(Permission.Preview);
            return new(dialog.ModeChoice, mode == ShareMode.Live && dialog.PartialSpeech.IsChecked == true,
                profile.DecisionKey != null && dialog.DecisionOptIn.IsChecked == true, dialog.MayContinue);
        }
        finally { prompting = false; }
    }

    void HelpMicrophone(MicrophoneIssue issue)
    {
        if (!IsVisible || issue == MicrophoneIssue.None) return;
        prompting = true;
        try { MicrophoneAccess.Show(this, issue); }
        finally { prompting = false; }
        if (!voiceEntry && IsVisible && IsActive) Command.Focus();
    }

    void EndSharing()
    {
        DropNotes();
        EndTaskSkip();
        TaskMic.Visibility=Visibility.Collapsed;
        TaskMicLevel.Opacity=0;
        EndFollowing();
        sharedUntil = 0;
        reviewStatus = "";
        guideOnly = allowSimple = useDecision = captions = false;
        HideMedia();
        Capsule.ToolTip = null;
    }

    // The first capture must not contain the local overlay. Retain only a
    // finished, read-only scene from this same bar for a spoken follow-up.
    internal void PrepareShare(ShareMode mode)
    {
        bool keep = mode is (ShareMode.Live or ShareMode.Once) && CanKeepDrawing && drawing is { } scene && DrawingBelongsHere(scene);
        Cancel(mode == ShareMode.Live ? "正在准备协作…" : "正在准备预览…", keepDrawing:keep);
    }

    async Task ShareAsync(ShareMode mode, bool adjust = false)
    {
        if (voiceEntry && mode!=ShareMode.Live) return;
        if (submitting || demoRunning || !IsVisible || CollaborationOpen) return;
        if (sharing) { Cancel("已停止共享和待执行的操作"); return; }
        var steps = mode == ShareMode.Steps;
        bool typed=mode is ShareMode.Text or ShareMode.Request;
        var selected = target;
        if (steps && (selected.Background || dispatch.Busy))
        {
            Hint.Text = dispatch.Busy ? ProviderBusy : "请先打开要操作的窗口，再唤出浮条。";
            return;
        }
        var text = Command.Text.Trim();
        if ((typed || steps) && string.IsNullOrWhiteSpace(text))
        {
            Cancel("请输入想让助手做的事");
            return;
        }
        var problem = "按 Esc 回到悬浮条，点「配置」完成语音设置。";
        var profile = steps || target.Desktop ? CloudProfile.ForDesktop() : CloudProfile.Current(out problem);
        if (profile == null)
        {
            // Opening an editor or asking a question never opens a settings page.
            if (!CanKeepDrawing) Cancel("");
            Hint.Text = problem;
            return;
        }
        PrepareShare(mode);
        var options = profile.Options;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        (DesktopTarget Target, DesktopCommand Step)? handoff = null;
        RequestOrigin? origin=null;
        WindowFrame? approved=null;
        request = source;
        var ct = source.Token;
        // Follow actual microphone lifetime for either provider. Status text
        // can change independently while the transcript is in flight.
        async IAsyncEnumerable<byte[]> RecordOnce([EnumeratorCancellation] CancellationToken token = default)
        {
            try
            {
                await foreach (var pcm in DeviceCapture.Record(token))
                {
                    if (!firstSamples && request == source)
                    {
                        firstSamples = true;
                        ShowPhase("正在听");
                    }
                    yield return pcm;
                }
            }
            finally
            {
                if (request == source && !ct.IsCancellationRequested)
                {
                    ShowPhase("思考中", working: true);
                    sharedMode = "单句语音 · 麦克风已关";
                    Voice.ToolTip = "停止本次共享 · Esc 退出";
                    System.Windows.Automation.AutomationProperties.SetName(Voice, "结束本次共享");
                }
            }
        }
        var issue = MicrophoneIssue.None;
        bool needsRuntime=false, checkingDisplay=false;
        sharing = true;
        Command.IsReadOnly = true;
        try
        {
            bool Current() => request == source && IsActive && IsVisible && !ct.IsCancellationRequested;
            if (steps)
            {
                await ShareWindowTaskAsync(text, selected, profile, source);
                return;
            }
            if (mode==ShareMode.Request)
            {
                if (selected.Desktop && !profile.IsMoss && !dispatch.Busy && !RequireFreshReview)
                    origin=RequestOrigin.Capture(this,text);
                if (origin==null) mode=ShareMode.Text;
            }
            if (!typed)
            {
                // A blocked system permission is the only prompt on this tap.
                // Returning from Settings never starts a capture automatically.
                try
                {
                    issue = await Task.Run(MicrophoneAccess.Check, ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
                }
                catch (TimeoutException) { issue = MicrophoneIssue.Unavailable; }
                if (!Current()) { issue = MicrophoneIssue.None; return; }
                if (issue != MicrophoneIssue.None)
                {
                    Cancel("请检查麦克风，然后重新开始。");
                    return;
                }
            }
            // Display exclusion, layout discovery and first capture precede
            // signaling. A failure here cannot be a network problem.
            checkingDisplay = voiceEntry && target.Desktop;
            if (target.Desktop) ExcludeControls();
            DesktopScreen.Layout? layout = null;
            ShareChoice? choice = null;
            if (mode == ShareMode.Live && target.Desktop)
            {
                layout = DesktopScreen.Current();
                if (layout == null)
                {
                    if (voiceEntry) DockNotice=DisplayNotice;
                    Cancel("请在已解锁的桌面上重新开始。");
                    return;
                }
                source.CancelAfter(Timeout.InfiniteTimeSpan);
                choice = AuthorizeVoice(layout,profile,() => Current() && layout.SameAs(DesktopScreen.Current()));
                if (choice == null)
                {
                    if (request == source) Cancel("已取消桌面协作");
                    return;
                }
            }
            if (!checkingDisplay) source.CancelAfter(TimeSpan.FromSeconds(5));
            var frame = await Task.Run(() => layout != null ? DesktopScreen.Capture(layout) :
                target.Desktop ? DesktopScreen.Capture() : WindowFrame.Capture(target),ct)
                .WaitAsync(TimeSpan.FromSeconds(5),ct);
            checkingDisplay=false;
            if (!Current()) return;
            source.CancelAfter(Timeout.InfiniteTimeSpan);
            bool FrameReady() => Current() && FrameCurrent(frame) && origin?.Current()!=false;
            void CheckRequest()
            {
                ct.ThrowIfCancellationRequested();
                if (!FrameReady()) throw new LocalMiss("当前窗口已变化，请重新提交。");
            }
            if (origin!=null && !FrameReady()) { Cancel("窗口已变化，请重新提交。"); return; }
            if (choice == null || adjust) choice = Review(frame,profile,mode,choice?.Mode,FrameReady);
            if (choice == null || !FrameReady())
            {
                if (request == source) Cancel("共享已取消或显示区域已变化");
                return;
            }
            reviewStatus = "";
            allowSimple = !profile.IsMoss && choice.Mode == Permission.Preview;
            guideOnly = choice.Mode == Permission.Guide;
            captions = choice.Captions;
            useDecision = choice.ReviewSteps;
            var readOnly = guideOnly;
            var automatic = allowSimple;
            bool canContinue = mode==ShareMode.Request && origin!=null && choice.MayContinue &&
                automatic && !readOnly && !useDecision;
            var decider = useDecision && profile.DecisionKey is { } reviewKey
                ? new BailianDecider(options, reviewKey) : null;
            var seconds = mode == ShareMode.Live || useDecision ? 60 : 25;
            source.CancelAfter(TimeSpan.FromSeconds(seconds));
            var started = Environment.TickCount64;
            sharedUntil = started + (mode == ShareMode.Live ? 60_000 : 25_000);
            sharedMode = mode switch
            {
                ShareMode.Request or ShareMode.Text => "文字请求 · 麦克风关闭", ShareMode.Once => "单句语音",
                _ => target.Desktop ? "整个桌面与麦克风共享中" : "窗口与麦克风共享中"
            };
            ShowSession(typed ? "发送中" : "连接中", mode);
            if (mode == ShareMode.Live) BeginFollowing(frame,captions,ct);
            Pulse();
            DesktopPlan? plan;
            using (var omni = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (mode != ShareMode.Live) omni.CancelAfter(TimeSpan.FromSeconds(25));
                // A typed request has no microphone or VAD boundary. Only that
                // explicit mode may open the manual-input transport.
                using var manual = typed ? new ProviderSession(profile) : null;
                await using var rtc = typed ? null : await DesktopMedia.ConnectAsync(profile,omni.Token,mode == ShareMode.Live);
                if (manual != null) await manual.ConnectAsync(omni.Token);
                ct.ThrowIfCancellationRequested();
                if (request != source || (!IsActive && !Following) || !FrameCurrent(frame)) throw new InvalidOperationException();
                if (mode == ShareMode.Live)
                {
                    await RunDesktopSessionAsync(rtc!, DeviceCapture.Record(), frame, automatic, ct,
                        subtitles: captions, decider: decider, guidance: readOnly,
                        spokenTask:(goal,control,cancel)=>RunSpokenTaskAsync(goal,profile,control,cancel),
                        handoff: step =>
                        {
                            handoff = (target,step);
                            source.Cancel();
                        });
                    return;
                }
                plan = typed ? await manual!.PlanTextAsync(text, frame.Jpeg, omni.Token, readOnly,canContinue,CheckRequest) :
                    await new QwenTurn(rtc!).ListenPlanAsync(RecordOnce(), frame.Jpeg, message =>
                    {
                        if (request == source) Hint.Text = message;
                    }, omni.Token, readOnly);
            }
            // The first provider is now disconnected. Transfer only the
            // approved text to a fresh visual planner, never start audio.
            if (plan?.Steps is [{ Action:DesktopAction.Collaborate } invite])
            {
                if (!canContinue || invite.Value!=text) { Hint.Text="本次只允许单次请求。"; return; }
                CheckRequest();
                approved=frame;
                handoff=(selected,invite);
                return;
            }
            if (decider == null)
            {
                EndSharing();
                Command.IsReadOnly = false;
                source.CancelAfter(TimeSpan.FromMinutes(2));
            }
            else
            {
                sharedUntil = started + 60_000;
                sharedMode = "复核共享中 · 麦克风已关";
                ShowSession("复核中", null);
            }
            ct.ThrowIfCancellationRequested();
            if (request != source) throw new OperationCanceledException(ct);
            if (!OwnsFocus() || !FrameCurrent(frame))
            {
                Hint.Text = "前台或画面已经变化，请回到目标应用再试。";
                return;
            }
            if (plan == null) { Hint.Text = "没有收到可用步骤，请换个说法。未执行操作。"; return; }
            await ExecutePlanAsync(plan, automatic, ct, review: decider == null ? null :
                ReviewFor(decider, typed ? text : null), guidance:readOnly);
        }
        catch (OperationCanceledException) when (handoff != null && ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            handoff = null;
            if (CollaborationOpen && IsVisible)
            {
                CloseOverlay();
                TaskStatus("协作已停止",ex is LocalMiss ? ex.Message :
                    ProviderErrors.Explain(ex) ?? "请检查当前窗口和语音连接。");
                return;
            }
            if (request == source)
            {
                if (!ct.IsCancellationRequested && mode is (ShareMode.Live or ShareMode.Once))
                    issue = MicrophoneAccess.Failure(ex);
                // A passive desktop session returns to the wing. Its normal bar
                // closes immediately, so a failure hint there would disappear.
                if (checkingDisplay && !ct.IsCancellationRequested)
                    DockNotice=DisplayNotice;
                else if (voiceEntry && !ct.IsCancellationRequested && ex is MediaStartupException startup)
                {
                    needsRuntime=startup.MissingRuntime;
                    DockNotice=needsRuntime ? null : "语音组件未就绪\n请重启后再试";
                }
                else if ((voiceEntry || PassiveDesktop) && !ct.IsCancellationRequested)
                    DockNotice = mode == ShareMode.Live && !firstSamples &&
                            ex.Data[nameof(FailureKind)] == null && issue == MicrophoneIssue.None
                        ? "连接未就绪\n请检查网络后重试"
                        : ProviderErrors.Brief(ex);
                if (steps)
                {
                    Cancel((ex is LocalMiss stopped ? stopped.Message : ProviderErrors.Explain(ex) ?? (ct.IsCancellationRequested ? "分步任务已超时。" :
                        "无法继续，请核对窗口、共享范围或模型连接。")) + " 已发出的操作不会重试，请检查结果。");
                    return;
                }
                Cancel(ex is LocalMiss miss ? miss.Message : ProviderErrors.Explain(ex) ??
                    (ct.IsCancellationRequested ? "本次会话已结束。请核对窗口中已完成的操作。" :
                    typed ? "请检查当前窗口和网络连接。" : "已停止。请检查窗口是否可见、模型设置、网络及麦克风权限。"));
            }
        }
        finally
        {
            bool accepted = request == source && handoff != null && handoff.Value.Target == target && IsVisible;
            if (request == source) request = null;
            if (drawing?.HiddenAt != null) drawing = null;
            sharing = false;
            Command.IsReadOnly = false;
            EndSharing();
            if (typed && accepted)
            {
                accepted=request==null && !sharing && !ct.IsCancellationRequested && approved!=null &&
                    FrameCurrent(approved) && origin?.Take(handoff!.Value.Step)==true;
                source.Cancel();
                if (!accepted && request==null) Hint.Text="窗口或任务已变化，请重新提交。";
            }
            if (accepted && handoff is { } task)
            {
                if (task.Step.Action==DesktopAction.TextSize) await ChangeTextSizeAsync(task.Step);
                else if (!voiceEntry) await StartContinuousAsync(task.Step.Value,profile);
            }
            else if (voiceEntry && !CollaborationOpen)
            {
                if (needsRuntime && IsVisible)
                {
                    prompting=true;
                    try { new MicrophoneHelp { Owner=this }.ShowDialog(); }
                    finally { prompting=false; }
                }
                else HelpMicrophone(issue);
                if (IsVisible) Close();
            }
            else if (PassiveDesktop && !CollaborationOpen) Close();
            else HelpMicrophone(issue);
        }
    }

    // Presentation only. An unsuccessful reset must not replace a more
    // specific readback warning or leave a stale invitation to speak.
    internal void SettleTaskStrip(bool resumed)
    {
        if (!resumed)
        {
            if (awaitingVoiceReturn && CollaborationOpen && IsVisible)
                TaskStatus("语音已结束","按 Esc 收起，再点翼标开始");
            return;
        }
        awaitingVoiceReturn=false;
        EndTaskKeys();
        CloseOverlay();
        TaskMic.Visibility=TaskStrip.Visibility=Visibility.Collapsed;
        TaskMicLevel.Opacity=0;
        TaskResume.IsEnabled=false;
        ComposerCard.Visibility=Visibility.Visible;
    }

    // Called only after the original desktop tool set has been acknowledged.
    // The same host, display grant, microphone and RTC peer must still exist.
    bool ResumeListening(WindowFrame approved,bool subtitles,CancellationTokenSource? owner,CancellationToken ct)
    {
        if (!voiceEntry || !voiceInTask || !CollaborationOpen || !IsVisible || !sharing ||
            owner==null || request!=owner || ct.IsCancellationRequested || !target.Desktop ||
            !ReferenceEquals(desktopFrame,approved) || !FrameCurrent(approved) || !DesktopScreen.CanInteract() ||
            !TaskForeground() || dispatch.Busy || RequireFreshReview || taskControl!=null) return false;
        var result=TaskDetail.Text;
        SettleTaskStrip(resumed:true);
        utterance?.Cancel();
        utterance=null;
        drawing=null;
        lastWrite=null;
        providerTick=null;
        dispatch.InvalidateScreen();
        Volatile.Write(ref localSkipUntil,0);
        BeginFollowing(approved,subtitles,ct,afterTask:true);
        if (!Following) return false;
        SetCaption(null);
        ShowSession(WaitingForView,ShareMode.Live);
        Hint.Text=result;
        FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (subtitles) _=LearnControlsAsync(ct);
        return true;
    }

    internal async Task RunDesktopSessionAsync(IRealtimeWire wire, IAsyncEnumerable<byte[]> audio, WindowFrame frame,
        bool automatic, CancellationToken ct, Action<DesktopMatch>? preview = null, Action<Applied>? applied = null,
        bool subtitles = false, IDecider? decider = null, bool guidance = false, Action<string>? trace = null,
        Func<IMossWire,Action<string>?,MossTurn>? mossFactory = null, Action<FrameTiming>? frameSent = null,
        Action<QwenReply>? replyCompleted = null, QwenVad? detection = null,
        Func<CancellationToken, Task<byte[]>>? scopedSource = null, Action<DesktopCommand>? handoff = null,
        Func<string,TaskIntervention,CancellationToken,Task>? spokenTask = null)
    {
        var originalSource=request;
        DesktopTarget? invited=null;
        var taskVoice=spokenTask==null ? null : new TaskVoice(async (goal,control,cancel)=>
        {
            if (invited!=target || !Following || !OwnsFocus() || request!=originalSource || !IsVisible ||
                !FrameCurrent(frame) || dispatch.Busy || RequireFreshReview) throw new OperationCanceledException();
            cancel.ThrowIfCancellationRequested();
            originalSource?.CancelAfter(TimeSpan.FromSeconds(Collaboration.Seconds+8));
            sharedUntil=Environment.TickCount64+(Collaboration.Seconds+8)*1000L;
            EndFollowing(keepAudio:true);
            request=null;
            TaskMic.Visibility=Visibility.Visible;
            try { await spokenTask(goal,control,cancel); }
            finally
            {
                // The peer stays connected during the switch back to ordinary
                // listening. Keep the microphone indicator until the host has
                // either changed the visible controls or ended its grant.
                if (!voiceEntry)
                {
                    TaskMic.Visibility=Visibility.Collapsed;
                    TaskMicLevel.Opacity=0;
                }
                if (IsVisible && request==null) request=originalSource;
            }
        });
        // Consent can stay open for seconds. Capture the first live frame
        // again after the connection is ready, even for a single-window share.
        string? speech = null;
        string? guideHint = null;
        DesktopTarget? spokenOver = null;
        var timeline = screens = new ScreenTimeline();
        bool onTracks=taskVoice!=null && wire is IQwenLiveConnection && frame.Screen!=null && scopedSource==null;
        int? spokenTitle = null;
        void BeginIntent(DesktopTarget? appAtStart, long revision, int? title)
        {
            utterance?.Cancel();
            spokenOver = appAtStart;
            spokenTitle = title;
            utterance = new LiveIntent(timeline,revision,IntentChanged);
        }
        bool AcceptDelta()
        {
            if (ct.IsCancellationRequested || utterance is not { Open:true } active ||
                Following && (spokenOver != target || !OwnsFocus())) return false;
            active.Delta();
            return true;
        }
        // In-band tasks keep their authorized desktop. Compatibility tasks
        // keep only the microphone, with a separate window observation.
        // The task observer and every input still require the bound window.
        bool CanShare() => !ct.IsCancellationRequested && IsVisible && FrameCurrent(frame) &&
            (voiceInTask ? ReferenceEquals(desktopFrame,frame) && taskVoice?.Active==true :
                Following || OwnsFocus() || (submitting && GetForegroundWindow() == target.Handle));
        // The desktop is the one scope where a foreground change is
        // explicitly allowed. Check the same consent instance, native bar
        // visibility, interactive session and exact monitor layout without
        // waiting for WPF to paint. Never opt a single-window share into it.
        var owner = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        bool CanSendDesktopAudio() =>
            !ct.IsCancellationRequested && ReferenceEquals(desktopFrame,frame) &&
            IsWindowVisible(owner) && !IsIconic(owner) && DesktopScreen.IsCurrent(frame) &&
            ReferenceEquals(desktopFrame,frame) && !ct.IsCancellationRequested;
        var displays = scopedSource == null && frame.Screen is { Count: > 1 } multi ? new LiveDisplays(multi) : null;
        void DisplayChanged()
        {
            bool active = utterance is { Open:true };
            InvalidateView();
            if (active && !ct.IsCancellationRequested)
                Hint.Text = "已切换屏幕，请在新屏幕上重新说一次。";
        }
        // Compute optional local evidence on the detached, unscaled desktop
        // bitmap. The encoder still receives the entire original image.
        EditorSurface? observedEditor=null;
        (EditorSurface Surface,byte[] Digest)? sampledEditor=null;
        T CaptureDesktop<T>(DesktopTarget selected, LiveDisplayView? view,
            Func<Func<BitmapSource,BitmapSource>?,T> capture)
        {
            sampledEditor=null;
            if (view!=null) return capture(view.Compose);
            if (!automatic || guidance || decider!=null || frame.Screen is not { Count:1 } layout ||
                EditorSurface.TryBind(selected,layout) is not { } before) return capture(null);
            byte[]? hash=null;
            var result=capture(original=>
            {
                hash=before.Fingerprint(original);
                return original;
            });
            if (hash!=null && before==EditorSurface.TryBind(selected,layout))
                sampledEditor=(before,hash);
            return result;
        }
        async Task<QwenPixels> VideoPixels(CancellationToken token)
        {
            if (!FrameCurrent(frame) || scopedSource!=null || frame.Screen==null)
                throw new InvalidOperationException("Source changed");
            var view = displays?.Prepare(target, dispatch.ScreenRevision, DisplayChanged);
            var selected=target;
            return await Task.Run(() => CaptureDesktop(selected,view,
                compose=>DesktopScreen.CaptureVideo(frame,compose)), token).WaitAsync(token);
        }
        async Task<byte[]> Snapshot(CancellationToken token)
        {
            if (!FrameCurrent(frame)) throw new InvalidOperationException("Source changed");
            // An isolated integration session can supply a narrower source.
            // Never fall back to a desktop image if its capture fails.
            if (scopedSource != null) return await scopedSource(token);
            var view = displays?.Prepare(target, dispatch.ScreenRevision, DisplayChanged);
            var selected=target;
            var changed = await Task.Run(() => frame.Screen != null ?
                CaptureDesktop(selected,view,compose=>DesktopScreen.Capture(frame,compose)) :
                WindowFrame.Capture(selected), token).WaitAsync(token);
            if (!frame.SameSource(changed)) throw new InvalidOperationException();
            return changed.Jpeg;
        }
        async Task<Outcome> RunPlan(DesktopPlan plan, CancellationToken token)
        {
            var intent = utterance;
            if (Following)
            {
                FollowForeground();
                if (spokenOver != target || !OwnsFocus())
                {
                    intent?.Cancel();
                    Hint.Text = spokenOver == null ? "刚才没能确认前台应用，请切回目标再说一次" :
                        "应用已切换，上一条操作已撤下";
                    return Outcome.Stopped;
                }
            }
            if (intent is not { Open:true } || intent != utterance || token.IsCancellationRequested)
                return Outcome.Stopped;
            // A single, argument-free launch is independent of the source
            // document. ResolveSwitch still verifies the app identity.
            bool appOnly = plan.Steps is [var launch] &&
                launch == new DesktopCommand(DesktopAction.OpenApp,launch.Value);
            if (Following && !appOnly && spokenTitle != WindowCatalog.TitleStamp(target))
            {
                InvalidateView();
                InterruptPlan();
                Hint.Text = "页面已切换，请在新页面重新说一次。";
                return Outcome.Stopped;
            }
            var view = intent.Ready(plan,dispatch.ScreenRevision);
            DisplayBinding? binding = null;
            bool positioned = displays != null && plan.Steps.Any(s => s.Point != null);
            if (positioned && view == FrameCheck.Current)
                binding = displays!.Bind(target, plan, intent.Progress.Frame, dispatch.ScreenRevision);
            if (view == FrameCheck.Stale || positioned && binding == null)
            {
                InterruptPlan();
                Hint.Text = "画面已过期，请看着当前页面再说一次。";
                return Outcome.Stopped;
            }
            using var current = CancellationTokenSource.CreateLinkedTokenSource(token);
            livePlan = current;
            try
            {
                var review = decider == null ? null : ReviewFor(decider, speech, subtitles);
                // Only explicit step approval can authorize a MOSS desktop edit.
                // MOSS run IDs and tool response IDs are separate namespaces.
                // A verified app or window name is independent of the pixels
                // behind it. The stale turn check above still applies, and
                // OfferSwitch requires a local identity and a unique choice.
                bool namedWindow = plan.Steps is [{ Action: DesktopAction.OpenApp or DesktopAction.Switch, Target:null, Point:null }];
                // Only one literal, untargeted fill can use a second proof.
                // Resolution must still find the same focused native editor.
                var editor=observedEditor;
                bool bindEditor=automatic && wire is not IMossWire && !guidance && review==null &&
                    plan.Steps is [{ Action:DesktopAction.Fill, Target:null, Point:null }] &&
                    editor!=null && frame.Screen is { Count:1 } && intent.WorkAreaCurrent(dispatch.ScreenRevision);
                if (bindEditor) editBinding=(intent,editor!,frame.Screen!);
                bool canPreview = automatic && wire is not IMossWire &&
                    (view == FrameCheck.Current || namedWindow || bindEditor);
                if (plan.Steps is [{ Action:DesktopAction.Collaborate or DesktopAction.TextSize } task])
                {
                    current.Token.ThrowIfCancellationRequested();
                    bool withVoice=task.Action==DesktopAction.Collaborate && taskVoice!=null;
                    bool observeAgain=automatic && wire is not IMossWire && withVoice && CanObserveAgain(task,view,onTracks);
                    bool permitted=task.Action==DesktopAction.TextSize
                        ? wire is not IMossWire && view==FrameCheck.Current : canPreview || observeAgain;
                    trace?.Invoke($"invitation frame={view} fresh_read={observeAgain} permitted={permitted}");
                    if (!permitted || guidance || review != null || !withVoice && handoff == null ||
                        voiceEntry && task.Action==DesktopAction.Collaborate && !withVoice || !Following || !OwnsFocus() ||
                        RequireFreshReview || dispatch.Busy)
                    {
                        Hint.Text = RequireFreshReview ? "请先核对上一步的结果，再重新开始协作。" :
                            dispatch.Busy ? "上一步还在执行，请稍后再说。" :
                            !Following || !OwnsFocus() || view!=FrameCheck.Current ? "画面已变化，请回到目标应用再说一次。" :
                            review!=null ? "本次已开启操作复核，请一次说一个普通操作。" :
                            guidance || !automatic && task.Action==DesktopAction.Collaborate ?
                                "按 Esc 后按住 Shift 点麦克风，选择「预览后执行」。" :
                            task.Action==DesktopAction.TextSize ? "请重新说一次要调整的文字大小。" :
                            "暂时无法继续任务，请一次说一个操作。";
                        return Outcome.Rejected;
                    }
                    intent.Complete();
                    if (withVoice)
                    {
                        invited=target;
                        taskVoice!.Begin(task.Value);
                        return Outcome.Done;
                    }
                    handoff!(task);
                    return Outcome.Stopped;
                }
                void Issued(DesktopMatch match)
                {
                    if (match.Evidence is { } e) intent.Dispatched(e);
                }
                void ReadBack(Applied result)
                {
                    intent.ReadBack(result.Outcome);
                    applied?.Invoke(result);
                }
                Outcome outcome;
                DispatchStarted += Issued;
                try
                {
                    outcome = await ExecutePlanAsync(plan, canPreview,
                        current.Token, preview, ReadBack, review, guidance, intent, displays:binding);
                }
                finally { DispatchStarted -= Issued; }
                if (outcome is Outcome.Done or Outcome.Pointed) intent.Complete();
                else intent.Cancel();
                guideHint = outcome == Outcome.Pointed ? Hint.Text : null;
                return outcome;
            }
            finally
            {
                if (editBinding?.Intent==intent) editBinding=null;
                intent.Cancel();
                livePlan = null;
            }
        }
        void RetirePlan()
        {
            RetireDraft();
            if (ct.IsCancellationRequested) return;
            // The waveform returns immediately at local speech onset. A
            // completed guide should leave with its arrow, before the old
            // explanation can wrap beside the waveform. Keep newer warnings.
            if (guideHint != null && (pending?.ReadOnly == true || drawing != null) && Hint.Text == guideHint)
                Hint.Text = "";
            guideHint = null;
            utterance?.Cancel();
            utterance = null;
            // A free-standing note has no app anchor or input path. Keep
            // it on the same surface while the next utterance is arriving.
            // Anchored guides must disappear until their targets revalidate.
            if (VisibleDrawing is ScreenNote && pending == null && approval == null)
            {
                SetCaption(null);
                return;
            }
            InterruptPlan(keepDrawing:true);
        }
        DockNotice = null;
        guideOnly = guidance;
        allowSimple = automatic && wire is not IMossWire;
        ShowSession("准备中", ShareMode.Live);
        // A free note needs no app lookup. Redraw only after desktop sharing
        // has enabled capture exclusion. Anchored marks wait for revalidation.
        if (Following && drawing is { HiddenAt:not null, Scene.IsNote:true } note && DrawingBelongsHere(note))
            DrawNote(note.Scene);
        if (sharedUntil == 0)
        {
            sharedUntil = Environment.TickCount64 + 60_000;
            sharedMode = target.Desktop ? "整个桌面与麦克风共享中" : "窗口与音频";
        }
        SetCaption(null);
        if (subtitles) _ = LearnControlsAsync(ct);
        var skips = skipRequests = Channel.CreateBounded<bool>(1);
        phase = VoicePhase.Starting;
        bool desktopMic = audio is MicrophoneInput && target.Desktop && frame.Scope == null &&
            frame.Screen?.Bounds == frame.Bounds;
        if (desktopMic) AudioWorkers.Prepare();
        var ui = Dispatcher;
        double level = 0;
        int queued = 0;
        void Meter(double value)
        {
            // A blocked dispatcher may miss animation samples. It must not
            // delay or drop real microphone samples, or draw a stale session.
            Volatile.Write(ref level,value);
            if (Interlocked.Exchange(ref queued,1) != 0) return;
            ui.InvokeAsync(() =>
            {
                Interlocked.Exchange(ref queued,0);
                if (skipRequests == skips && !ct.IsCancellationRequested && (Following || voiceInTask && TaskMic.IsVisible))
                    RenderLevel(Volatile.Read(ref level));
            });
        }
        Action? CaptureStart()
        {
            var revision = dispatch.ScreenRevision;
            if (phase != VoicePhase.Hearing)
            {
                Volatile.Write(ref localSkipUntil,Environment.TickCount64 + 1500);
                if (!desktopMic) ShowSkipControl();
            }
            if (!desktopMic)
            {
                if (!Following) return null;
                var origin = SpeechOrigin(GetForegroundWindow());
                var title = WindowCatalog.TitleStamp(target);
                return () =>
                {
                    if (Following) FollowForeground();
                    BeginIntent(BindSpeech(origin),revision,title);
                };
            }

            // Sample native evidence while speech is arriving, even when
            // WPF cannot paint. Read WPF state only when applying on the UI.
            var original = Volatile.Read(ref target);
            var originalTitle = WindowCatalog.TitleStamp(original);
            var tick = LastInputTick();
            var hwnd = GetForegroundWindow();
            bool valid = hwnd != 0 && ReferenceEquals(desktopFrame,frame) && original.Visible &&
                (hwnd == original.Handle || hwnd == owner || original.Background && hwnd == GetShellWindow());
            return () =>
            {
                if (Following) FollowForeground();
                BeginIntent(BindSpeech(valid && Following && ReferenceEquals(desktopFrame,frame) &&
                    original == target && GetForegroundWindow() == hwnd && OwnsFocus(hwnd) && original.Visible
                    ? (original, hwnd, tick) : default), revision,originalTitle);
            };
        }
        var capture = new LiveCapture(audio, Snapshot, CanShare,
            RetirePlan,
            message => { if (CanShare()) Hint.Text = message; })
        {
            TaskVoice=taskVoice,
            ReturnToListening=voiceEntry && originalSource!=null ? () =>
            {
                var askAgain = taskVoice?.Control.TrackPlanner?.NeedsNewRequest == true;
                if (!ResumeListening(frame,subtitles,originalSource,ct)) return false;
                if (askAgain) Hint.Text="这一步未执行，请重新说。";
                invited=spokenOver=null;
                speech=guideHint=null;
                spokenTitle=null;
                return true;
            } : null,
            ListeningWindow=voiceEntry && originalSource!=null ? remaining =>
            {
                if (request!=originalSource || ct.IsCancellationRequested || !Following) return;
                originalSource.CancelAfter(remaining);
                sharedUntil=Environment.TickCount64+(long)remaining.TotalMilliseconds;
            } : null,
            TaskOnTracks=onTracks,
            CapturePixels=wire is QwenRtcConnection { SupportsPixels:true } && frame.Screen!=null && scopedSource==null
                ? VideoPixels : null,
            ScreenRevision = () => dispatch.ScreenRevision,
            Timeline = timeline,
            TakeWorkAreaDigest = () =>
            {
                // The sequential capture loop consumes exactly this sample.
                // Never let a capture in progress clear the last published identity.
                var sampled=sampledEditor;
                sampledEditor=null;
                observedEditor=sampled?.Surface;
                return sampled?.Digest;
            },
            InputCommitted = () => utterance?.Seal(),
            CurrentIntent = () => utterance,
            CompleteEditsLocally = true,
            CanSendAudioOffThread = desktopMic ? CanSendDesktopAudio : null,
            ReadMicrophoneOffThread = desktopMic,
            FrameSent = frameSent,
            ReplyCompleted = reply =>
            {
                if (reply == QwenReply.Summary && guideHint != null) guideHint = Hint.Text;
                if (reply is QwenReply.Empty or QwenReply.Invalid) utterance?.Cancel();
                if (reply == QwenReply.Explanation) utterance?.Complete();
                replyCompleted?.Invoke(reply);
            },
            CaptureUtteranceStart = CaptureStart,
            UtteranceStarted = () =>
            {
                if (Following) FollowForeground();
                BeginIntent(TargetAtSpeechStart(GetForegroundWindow()),dispatch.ScreenRevision,
                    Following ? WindowCatalog.TitleStamp(target) : null);
            },
            NextSkip = token => skips.Reader.ReadAsync(token).AsTask(),
            SpokenRequest = subtitles && decider != null ? value => speech = value : null,
            DraftHint = wire is IMossWire || guidance ? null : draft =>
            {
                if (draft != null && (Following && spokenTitle != WindowCatalog.TitleStamp(target) ||
                    !AcceptDelta())) draft = null;
                UpdateDraftHint(draft,ct);
            },
            ToolHint = wire is IMossWire ? null : hint =>
            {
                if (hint != null && !AcceptDelta()) return;
                UpdateToolCue(hint, ct);
            },
            Caption = subtitles ? text => UpdateCue(text == null || AcceptDelta() ? text : null, ct) : null,
            CaptionCorrected = subtitles ? text => CorrectCaption(text == null || AcceptDelta() ? text : null, ct) : null,
            CaptionCommitted = subtitles ? () => HoldCue(ct,recheck:true) : null,
            Level = desktopMic ? Meter : RenderLevel,
            Phase = state=>
            {
                if (!voiceInTask) SetPhase(state);
                else if (state==VoicePhase.RestartRequired && CollaborationOpen)
                {
                    CloseOverlay();
                    TaskStatus("语音已中断","按 Esc 结束，再点翼标继续");
                }
            },
            Observed = uploaded =>
            {
                if (uploaded && !voiceInTask && skipRequests==skips && !ct.IsCancellationRequested &&
                    firstSamples && LiveState.Text is WaitingForView or EarlySpeech or "正在看新画面")
                    RefreshListening();
            }
        };
        try
        {
            BeginFollowing(frame,subtitles,ct);
            if (wire is IMossWire moss)
                await (mossFactory?.Invoke(moss,trace) ?? new MossTurn(moss,trace))
                    .ConverseDesktopAsync(capture,RunPlan,MossVideo.Encode,ct,guidance);
            else
                await new QwenTurn(wire).ConverseDesktopAsync(capture,RunPlan,ct,guidance,detection);
            if (voiceInTask && taskVoice?.Stopped==true && IsVisible) Close();
            else if (voiceInTask) SettleTaskStrip(resumed:false);
        }
        finally
        {
            // A completed mark belongs to this session only. RetirePlan may
            // already have hidden the pixels at the start of a follow-up.
            if (drawing != null) InterruptPlan();
            utterance?.Cancel();
            utterance = null;
            screens = null;
            skips.Writer.TryComplete();
            skipRequests = null;
            Volatile.Write(ref localSkipUntil,0);
            EndSharing();
        }
    }
}
