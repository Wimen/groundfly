using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar : Window
{
    DesktopTarget target;
    internal DesktopTarget CurrentTarget => target;
    readonly DesktopDispatch dispatch;
    readonly object dispatchSession = new();
    const string CheckingWindow = "正在核对窗口与控件…";
    const string ProviderBusy = "上一步仍在等待应用响应。请核对窗口，暂不执行新操作。";
    bool RequireFreshReview
    {
        get => dispatch.RequireFreshReview;
        set => dispatch.RequireFreshReview = value;
    }
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(100) };
    string app = "";
    Window? ring;
    DesktopMatch? pending;
    EditorDraft? lastWrite;
    CancellationTokenSource? request;
    TaskCompletionSource? approval;
    WindowNavigation.Point? guard;
    uint? foregroundInput;
    DesktopDispatch.PreviewInput? previewInput;
    bool submitting;
    uint? providerTick;
    int version;
    internal static int PreviewMs { get; set; } = PacePreference.Load();
    Point? anchor;
    bool dragging;
#if GROUNDFLY_FIXTURES
    bool demoRunning;
#else
    static bool demoRunning => false;
    static bool DayCommand(string _) => false;
#endif
    internal bool Highlighted => ring?.IsVisible == true;
    internal GuideLayer? VisibleGuide => ring?.Tag as GuideLayer;
    internal bool HasVirtualPointer => ring?.Content is Grid panel && panel.Children.OfType<PointerTrail>().Any();
    Point? lastStop;
    Rect lastWindow;
    long lastPointed;
    internal bool Ready => !demoRunning && pending != null && Confirm.IsEnabled;
    internal DesktopCommand? CurrentCommand => pending?.Command;

    internal DesktopBar(DesktopTarget initialTarget, Point? anchor = null, DesktopDispatch? dispatch = null)
    {
        this.dispatch = dispatch ?? new();
        this.anchor = anchor;
        // Event handlers below outlive the first application. Read the
        // current target field on every tick, including after a switch.
        target = initialTarget;
        InitializeComponent();
        Confirm.IsEnabled = false;
        DescribeTarget();
        Loaded += (_, _) =>
        {
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            Position();
            Activate();
            if (voiceEntry) Voice.Focus(); else Command.Focus();
            watch.Start();
        };
        DpiChanged += (_, args) =>
        {
            FitDisplay(args.NewDpi.DpiScaleX);
            SchedulePosition();
        };
        Cards.SizeChanged += (_, _) => SchedulePosition();
        SizeChanged += (_, _) => SchedulePosition();
        LocationChanged += (_, _) => UpdateGuideExclusion();
        watch.Tick += (_, _) =>
        {
            CheckNotes();
            if (CollaborationOpen)
            {
                SyncAnswerNote();
                if (!changingSettings && (!TaskForeground() || !DesktopScreen.CanInteract())) Close();
                return;
            }
            if ((sharing || pending != null || drawing != null || request != null || approval != null) && !DesktopScreen.CanInteract())
            {
                Close();
                return;
            }
            if (Following)
            {
                FollowForeground();
                ShowSkipControl();
            }
            else if (!target.Visible) { Close(); return; }
            if (providerTick != null && !submitting && !prompting)
            {
                if (GetForegroundWindow() == new WindowInteropHelper(this).Handle) providerTick = null;
                else if (!OwnsFocus()) { Close(); return; }
            }
            if (pending != null && pending.Frame != target.Frame) Withdraw("位置已变化，请重新指示");
            if (drawing is { } old && !DrawingBelongsHere(old))
            {
                if (old.HiddenAt != null) drawing = null;
                else Withdraw("位置已变化，请重新指示");
            }
            if (guard != null && InputTakenOver()) Withdraw("你已接管，后续操作已停止");
            if (sharedUntil > 0)
            {
                var seconds = Math.Max(0, (sharedUntil - Environment.TickCount64 + 999) / 1000);
                if (!windowTaskActive) ShareStatus.Text = seconds <= 10 ? "即将结束" : "共享中";
                Capsule.ToolTip = $"{sharedMode} · Esc 结束{reviewStatus}";
            }
        };
        PreviewKeyUp += (_,e) =>
        {
            if (e.Key == Key.F9 && localRelease != null) { e.Handled = true; localRelease.TrySetResult(); }
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(Command, (_,_) =>
        {
            if (pending != null && !CanKeepDrawing && !sharing && !submitting) Cancel("",keepReference:true);
        });
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
            if (CollaborationOpen) return;
            if (voiceEntry)
            {
                if (e.Key == Key.F8 && CanSkip)
                {
                    e.Handled=true;
                    if (!e.IsRepeat) CancelLivePlan();
                }
                return;
            }
            if (demoRunning) { e.Handled = true; return; }
            if (e.Key == Key.F9 && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat && !sharing && !submitting && localRelease == null)
                    await LocalSpeechAsync(PushSpeech.ListenAsync);
                return;
            }
            if (localRelease != null) { e.Handled = true; return; }
            if (e.Key == Key.Space && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                e.Handled = true;
                if (!e.IsRepeat && !sharing) await ShareAsync(ShareMode.Once);
                return;
            }
#if GROUNDFLY_FIXTURES
            if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control && dayExample)
            {
                e.Handled = true;
                if (!e.IsRepeat && !sharing) await ShowDayGuideAsync();
                return;
            }
#endif
            if (e.Key == Key.F8 && CanSkip)
            {
                e.Handled = true;
                if (!e.IsRepeat) CancelLivePlan();
                return;
            }
            if (e.Key == Key.Enter && Command.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                if (e.IsRepeat || submitting || sharing || string.IsNullOrWhiteSpace(Command.Text)) return;
                if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    await ShareAsync(ShareMode.Steps);
                    return;
                }
                await SubmitAsync(Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
                    manual:Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            }
        };
        Deactivated += (_, _) =>
        {
            if (!IsVisible || prompting || CollaborationOpen) return;
            if (Following)
            {
                Dispatcher.BeginInvoke(FollowForeground);
                return;
            }
            if (!submitting) { Close(); return; }
            // An automation provider may briefly take focus while being invoked.
            Dispatcher.BeginInvoke(() =>
            {
                var foreground = GetForegroundWindow();
                // A local provider can transfer focus via a temporary HWND
                // during an issued gesture. Leave readback to the worker.
                // CommitAsync closes this bar before any subsequent step if
                // it has lost focus. Explicit user cancellation still wins.
                if (submitting && !sharing && this.dispatch.ReadingBack(dispatchSession)) return;
                if (IsVisible && !IsActive && !Activating(foreground) && (!submitting ||
                    (foreground != 0 && foreground != target.Handle && foreground != new WindowInteropHelper(this).Handle))) Close();
            });
        };
        Closed += (_, _) => { watch.Stop(); DropNotes(); EndTaskKeys(); EndFollowing(); Cancel(""); };
    }

    // Some UIA providers transfer native foreground ownership during a
    // successful edit, even while WPF reports the bar active. Only retain
    // that exact target while the user's OS input timestamp is unchanged.
    bool OwnsFocus() => OwnsFocus(GetForegroundWindow());

    bool OwnsFocus(nint owner)
    {
        if (!IsVisible || owner == 0) return false;
        if (Following && TargetIsFront(owner)) return true;
        if (!IsActive) return false;
        return owner == new WindowInteropHelper(this).Handle ||
            (owner == target.Handle && providerTick != null && LastInputTick() == providerTick);
    }

    // WPF can still regard this thread's window as active when Windows has
    // already given another process the foreground. A passive live session
    // must leave its retry notice on the wing, without taking focus back.
    internal bool PassiveDesktop => target.Desktop && IsVisible &&
        (!IsActive || GetForegroundWindow() != new WindowInteropHelper(this).Handle);

    internal string FocusOwner()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return "none";
        if (foreground == new WindowInteropHelper(this).Handle) return "bar";
        if (foreground == target.Handle) return "target";
        if (ring != null && foreground == new WindowInteropHelper(ring).Handle) return "marker";
        GetWindowThreadProcessId(foreground, out var pid);
        return pid == Environment.ProcessId ? "own process" : pid == target.Pid ? "target process" : "other process";
    }

    // A live session can follow the user's app after the bar yields focus.
    // Keep it there. A new key or pointer gesture withdraws that preview.
    bool ArmPreview(bool switchingWindow = false, bool fromDesktop = false)
    {
        DisarmPreview();
        var owner = GetForegroundWindow();
        if (RequireFreshReview || !OwnsFocus(owner) || !WindowNavigation.GetCursorPos(out var cursor)) return false;
        var input = LastInputTick();
        // A gesture before the preview may be a deliberate intervention or
        // just pointer movement. Keep the choice on the bar, never auto-run
        // it. A change of owner still retires the original voice turn.
        if (InputSinceSpeech(owner,input)) return false;
        if (owner != new WindowInteropHelper(this).Handle)
        {
            if (target.Background && !fromDesktop || !TargetIsFront(owner) || input is not { } stamp) return false;
            // A UI Automation provider can keep the native foreground after
            // a write. WPF may still own keyboard focus. Use that exact input
            // epoch through CommitAsync, including in a window-only session.
            if (switchingWindow || !IsActive || providerTick != stamp)
            {
                if (!Following) return false;
                foregroundInput = stamp;
            }
        }
        else if (!IsActive) return false;
        if (Following && input is { } tick) previewInput = new(tick, LastInputTick);
        guard = cursor;
        return true;
    }

    void DisarmPreview()
    {
        guard = null;
        foregroundInput = null;
        previewInput = null;
    }

    bool InputTakenOver() => guard is { } origin && (
        previewInput != null && (!Following || !previewInput.Current) ||
        foregroundInput != null && !TargetIsFront(GetForegroundWindow()) ||
        !WindowNavigation.GetCursorPos(out var now) ||
        Math.Abs(now.X - origin.X) > 10 || Math.Abs(now.Y - origin.Y) > 10 ||
        Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed);

    void MoveBar(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || submitting || demoRunning) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(hwnd, out var before)) return;
        dragging = true;
        try { DragMove(); }
        finally
        {
            dragging = false;
            if (IsVisible && GetWindowRect(hwnd, out var r) && (before.Left != r.Left || before.Top != r.Top))
            {
                anchor = new Point((r.Left+r.Right) / 2d, r.Top);
                parked = null;
                FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
                Position();
            }
        }
    }

    void Pulse()
    {
        Orb.Submit();
        Trace.Play();
    }

    // Both the dock and DragMove supply physical screen coordinates. A
    // deliberate drag onto another display takes priority over app focus.
    Rect BarWorkArea() => !demoRunning && anchor is { } at ? Native.WorkArea(at) : Native.WorkArea(target.Handle);

    void FitDisplay(double scale)
    {
        var work = BarWorkArea();
        if (!work.IsEmpty) FitWidth(work.Width / scale);
    }

    internal void FitWidth(double available)
    {
        // Keep the stop button in the same place from listening through
        // preview. Voice needs less room than the test host's text editor.
        int width = CollaborationOpen
            ? (PageAction.IsEnabled || TaskApply.IsEnabled || TaskRestore.IsEnabled || TaskResume.IsEnabled ? 398 : 326)
            : voiceEntry ? 388 : 480;
        Backing.Width = Math.Clamp(Math.Floor(available) - 8, 256, width);
    }

    // Exclude the visible cards and their shadows, not the transparent
    // backing. In particular, a compact voice pill must not push a guide
    // label away from a nearby control.
    Rect CardBounds(Rect host)
    {
        if (Cards.ActualWidth <= 0 || Cards.ActualHeight <= 0) return host;
        var dpi = VisualTreeHelper.GetDpi(Cards);
        var width = Math.Min(host.Width, Math.Ceiling((Cards.ActualWidth + 32) * dpi.DpiScaleX));
        var height = Math.Min(host.Height, Math.Ceiling((Cards.ActualHeight + 24) * dpi.DpiScaleY));
        return new(host.X + (host.Width - width) / 2, host.Y, width, height);
    }

    bool scheduled;
    Point? parked;

    // DPI, cards and backing can change together. Place once, after layout,
    // using the current proposal, including when the last one was removed.
    void SchedulePosition()
    {
        if (!IsLoaded || scheduled) return;
        scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            scheduled = false;
            if (IsVisible) Position();
        });
    }

    void Position()
    {
        var frame = target.Frame;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (dragging || frame.IsEmpty || !GetWindowRect(hwnd, out var b)) return;
        var width = b.Right - b.Left;
        var height = b.Bottom - b.Top;
        var work = BarWorkArea();
        if (work.IsEmpty) work = frame;
        // In the guided sample the entire walkthrough stays in the sample
        // window. Otherwise keep the same centre as the resting launcher.
        var area = demoRunning ? Rect.Intersect(frame,work) : work;
        if (area.IsEmpty) area = work;
        var footprint = CardBounds(new Rect(0, 0, width, height));
        var x = (anchor?.X ?? area.Left + area.Width / 2) - width / 2d;
        var y = anchor?.Y ?? area.Top + 2;
        if (demoRunning) y = area.Bottom - footprint.Height - 24;
        var obstacles = guideBounds ?? (pending is { Method: not Mechanism.Switch } ? [pending.Bounds] : Array.Empty<Rect>());
        var preferred = new Rect(new Point(x + footprint.X, y), footprint.Size);
        var scale = VisualTreeHelper.GetDpi(Cards).DpiScaleY;
        var limit = demoRunning && area.Width >= footprint.Width && area.Height >= footprint.Height ? area : work;
        var placed = BarPlacement.Place(limit, preferred, obstacles, scale, parked);
        parked = obstacles.Length != 0 && placed != BarPlacement.Place(limit, preferred, [], scale) ? placed : null;
        int left = (int)Math.Round(placed.X - footprint.X), top = (int)placed.Y;
        if (b.Left != left || b.Top != top)
            SetWindowPos(hwnd, -1, left, top, 0, 0, 0x0011);
        UpdateGuideExclusion();
    }

    Rect[]? guideBounds;
    void UpdateGuideExclusion()
    {
        if (ring==null && notes==null || !GetWindowRect(new WindowInteropHelper(this).Handle, out var b)) return;
        var card=CardBounds(b.Rect);
        if (ring?.Tag is MarkLayer guide) guide.Avoid(card);
        notes?.Layer.Avoid(card);
    }

    void DrawOverlay(Rect bounds, FrameworkElement layer, IReadOnlyList<DesktopMatch>? targets = null)
    {
        CloseOverlay();
        FrameworkElement content = layer;
        if (targets != null)
        {
            var origin = new Point(bounds.Left + bounds.Width / 2,bounds.Bottom - 30);
            if (lastStop is { } prior && lastWindow == bounds && Environment.TickCount64 - lastPointed < 6000)
                origin = prior;
            else if (Orb.IsVisible && PresentationSource.FromVisual(Orb) != null)
            {
                var center = Orb.PointToScreen(new Point(Orb.ActualWidth/2, Orb.ActualHeight/2));
                origin = new Point(Math.Clamp(center.X,bounds.Left,bounds.Right), Math.Clamp(center.Y,bounds.Top,bounds.Bottom));
            }
            lastWindow = bounds;
            content = new Grid { ClipToBounds = true, IsHitTestVisible = false,
                Children = { layer, new PointerTrail(origin,targets) } };
        }
        ring=OpenOverlay(bounds,layer,content);
        notes?.Layer.AvoidTargets(targets?.Select(m=>m.Bounds).ToArray() ?? []);
        UpdateGuideExclusion();
    }

    Window OpenOverlay(Rect bounds,FrameworkElement layer,FrameworkElement content)
    {
        var overlay = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Topmost = true, ShowActivated = false,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, IsHitTestVisible = false,
            Width = 20, Height = 20, Background = Brushes.Transparent,
            Content = content, Tag = layer
        };
        try
        {
            var h = new WindowInteropHelper(overlay).EnsureHandle();
            SetStyle(h, -20, GetStyle(h, -20) | 0x08000020);
            if (desktopFrame != null && !DesktopScreen.Exclude(overlay))
                throw new InvalidOperationException("Unable to exclude the annotation layer");
            overlay.Show();
            if (!SetWindowPos(h, -1, (int)bounds.Left, (int)bounds.Top,
                (int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 0x0010))
                throw new InvalidOperationException("Could not place overlay");
            return overlay;
        }
        catch { overlay.Close(); throw; }
    }

    void CloseOverlay()
    {
        if (ring?.Content is Grid panel && panel.Children.OfType<PointerTrail>().FirstOrDefault() is { } trail)
        {
            // Start the next motion at the last visible tip, even if a slow
            // model held this marker in place for several seconds.
            lastStop = trail.Tip;
            lastPointed = Environment.TickCount64;
        }
        ring?.Close();
        ring = null;
        notes?.Layer.AvoidTargets([]);
    }

    void ShowMatch(DesktopMatch match, string prefix = "", bool manual = true, bool showLabel = true,
        bool keepMarker = false)
    {
        pending = match;
        guideBounds = match.Method == Mechanism.StandardEdit
            ? [BarPlacement.DraftBounds(match, ClassicEdit.Caret(match, placement: true))] : null;
        ActionLabel.Text = showLabel ? prefix + match.Label : "";
        Position();
        if (!keepMarker)
        {
            if (match.Method is Mechanism.Navigate or Mechanism.Scroll)
                DrawOverlay(match.Frame, new DesktopMarker(MarkerShape.Box));
            else
            {
                var visible = ProjectMark(match);
                DrawOverlay(visible.Frame, new DesktopMarker(visible.Command.Shape,visible), [visible]);
            }
        }
        if (match.ReadOnly && manual) WatchMarks([match]);
        Confirm.IsEnabled = manual && !match.ReadOnly;
        if (Confirm.IsEnabled && !demoRunning) ConfirmationAvailable?.Invoke(match);
    }

    void ShowGuide(IReadOnlyList<DesktopMatch> marks, string? explanation, Rect[] occupied,
        AnnotationScene? scene = null, bool replay = true)
    {
        Clear();
        pending = marks[0];
        guideBounds = marks.Select(m => m.Bounds).ToArray();
        ActionLabel.Text = marks.Count == 1 ? marks[0].Label : $"屏幕指引   ·   {marks.Count} 个位置";
        Hint.Text = explanation ?? "";
        Position();
        var projected = marks.Select(ProjectMark).ToArray();
        var layer = new GuideLayer(projected, occupied);
        scene ??= AnnotationScene.Guide(marks.Select(m=>m.Command.Note).ToArray());
        layer.Update(scene.Items);
        DrawOverlay(projected[0].Frame, layer, replay ? projected : null);
        WatchMarks(marks);
        RememberDrawing(marks, occupied, true, scene);
    }

    // If the exact action already fits in the editor, reuse that line for
    // confirmation. A model proposal, fallback, or clipped value always gets
    // its own complete review. There is only one approval control.
    void InlineApproval(bool inline)
    {
        if (EntryAction.Children.Contains(Confirm) == inline) return;
        if (inline)
        {
            ReviewRow.Children.Remove(Confirm);
            EntryAction.Children.Add(Confirm);
            ActionLabel.Text = "";
        }
        else
        {
            EntryAction.Children.Remove(Confirm);
            ReviewRow.Children.Insert(0, Confirm);
        }
        Verifying.Visibility = Visibility.Collapsed;
        Confirm.Margin = inline ? new Thickness(2,0,0,0) : new Thickness(12,0,-6,0);
        Voice.Visibility = inline ? Visibility.Collapsed : Visibility.Visible;
    }

    bool resetting;
    void ReadyForText(string message)
    {
        resetting = true;
        try { Command.Clear(); }
        finally { resetting = false; }
        Hint.Text = ActionLabel.Text = "";
        Placeholder.Text = message;
        if (IsVisible && IsActive && EntryPanel.IsVisible) Command.Focus();
    }

    void Clear()
    {
        drawing = null;
        HideWindowChoices();
        StopWatchingMarks();
        guideBounds = null;
        DisarmPreview();
        pending = null;
        Confirm.IsEnabled = false;
        InlineApproval(false);
        ActionLabel.Text = "";
        CloseOverlay();
        if (parked != null) SchedulePosition();
    }

    internal event Action? PreviewRevoked;

    void InterruptPlan(bool keepReference = false, bool keepDrawing = false)
    {
        var remembered = keepDrawing || keepReference ? drawing : null;
        if (!keepReference) ForgetReference();
        dispatch.Revoke(dispatchSession);
        if (pending is { ReadOnly: false }) PreviewRevoked?.Invoke();
        version++;
        SetCaption(null);
        RetireCue();
        approval?.TrySetCanceled();
        approval = null;
        Clear();
        if (remembered != null)
            drawing = remembered with { HiddenAt = remembered.HiddenAt ?? Environment.TickCount64 };
    }

    void Cancel(string message, bool keepReference = false, bool keepDrawing = false)
    {
        var previous = request;
        request = null;
        InterruptPlan(keepReference, keepDrawing);
        previous?.Cancel();
        Hint.Text = message;
    }

    void Changed(object sender, TextChangedEventArgs e)
    {
        if (Placeholder == null) return;
        if (Voice != null && Voice.IsChecked != true) ComposerMode();
        Placeholder.Visibility = Command.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded && !resetting)
        {
            Placeholder.Text =
#if GROUNDFLY_FIXTURES
                dayExample ? "输入指令，或按 Ctrl+G 看指引" :
#endif
                "试试「打开浏览器」";
            if (!CanKeepDrawing) Cancel("", keepReference:true);
        }
    }

    async void Apply(object sender, RoutedEventArgs e) => await ConfirmAsync();

    async void StartSteps(object sender, RoutedEventArgs e)
    {
        if (!sharing && localRelease == null && !string.IsNullOrWhiteSpace(Command.Text))
            await ShareAsync(ShareMode.Steps);
    }

    async Task SubmitAsync(bool sendScreen = false, bool manual = false)
    {
        if (submitting || sharing || demoRunning || CollaborationOpen || string.IsNullOrWhiteSpace(Command.Text)) return;
        var text = Command.Text;
        var goal = Collaboration.Goal(text);
        // A complete local command has already passed its own grammar.
        // Check the inner request too if an explicit task prefix was used.
        if (goal!=text.Trim() && InstantCommand.UnsupportedLaunch(goal ?? text))
            Cancel("只支持按名称打开应用，不能附带网址、文件路径或参数。试试「打开浏览器」。");
        else if (!sendScreen && (MarkStyle.Parse(text) != null || MarkStyle.NoteRequest(text) || DayCommand(text) || DesktopPlan.GuideRequest(text) || InstantCommand.Parse(text) != null ||
            TextSizeRequest.Parse(text) != null || goal != null || DesktopCommand.Parse(text) != null))
            await PreviewAsync(direct:target.Desktop && !manual);
        else if (manual) Hint.Text = "无法在本机预览。按 Enter 选择是否发送给模型。";
        else await ShareAsync(TypedMode(text,target.Desktop,sendScreen));
    }

    // A local command always wins. Otherwise Enter and the send button may
    // offer a task, while Ctrl+Enter is deliberately a one-image request.
    internal static ShareMode TypedMode(string text,bool desktop,bool singleImage) =>
        !singleImage && desktop && DesktopCommand.Literal(text.Trim(),256) ? ShareMode.Request : ShareMode.Text;

    internal async Task PreviewAsync(bool direct = false)
    {
        if (submitting || !IsVisible || demoRunning || sharing || CollaborationOpen) return;
        if (TextSizeRequest.Parse(Command.Text) is { } size)
        {
            if (direct) await ChangeTextSizeAsync(size);
            else Cancel("按 Enter 查看 Windows 文字大小，确认后再应用。");
            return;
        }
        if (Collaboration.Goal(Command.Text) is { } goal)
        {
            if (direct) await StartContinuousAsync(goal);
            else Cancel("按 Enter 预览持续协作，按 Esc 随时结束。");
            return;
        }
        Pulse();
        if ((MarkStyle.Parse(Command.Text) ?? MarkStyle.Note(Command.Text)) is { } display)
        {
            await LocalDrawingAsync(display);
            return;
        }
        if (MarkStyle.NoteRequest(Command.Text))
        {
            Hint.Text = "请输入 1 到 80 个字，例如「屏幕便签 下午三点开会」。";
            return;
        }
        var intent = InstantCommand.Parse(Command.Text);
        Cancel("", keepReference:intent is { RepeatScroll:true } or { Adjacent:not null });
        var literal = Command.Text.Trim();
        var guide = DesktopPlan.ParseGuide(Command.Text);
        if (DesktopPlan.GuideRequest(Command.Text) && guide == null)
        {
            Hint.Text = "用「指引 名称：说明；名称：说明」标出 1 到 5 个位置。";
            return;
        }
        var day = DayCommand(literal);
        var command = intent?.Requested ?? DesktopCommand.Parse(Command.Text);
        if (dispatch.Busy && guide == null && command?.Action != DesktopAction.Point)
        {
            Hint.Text = ProviderBusy;
            return;
        }
        if (command == null && !day && guide == null) { Hint.Text = "请用「指出 名称」「点击 名称」「输入 内容」「向下滚动」或「按键 tab」"; return; }
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        request = source;
        try
        {
            if (guide != null)
            {
                source.CancelAfter(TimeSpan.FromSeconds(12));
                if (await ExecutePlanAsync(guide, false, source.Token) == Outcome.Pointed && request == source)
                    ReadyForText($"已标出 {guide.Steps.Count} 个位置，继续输入…");
                return;
            }
#if GROUNDFLY_FIXTURES
            if (day)
            {
                await ReviewDaySteps(literal, source);
                return;
            }
#endif
            if (command?.ChangesForeground == true)
            {
                if (await OfferSwitch(command,source.Token,direct:direct) && guard != null &&
                    pending is { Method: Mechanism.Switch } unique)
                    await ApplyLocalAsync(unique,source);
                return;
            }
            var match = await LocateLocal(command!, intent, source.Token);
            if (request != source || source.IsCancellationRequested || !IsActive || target.Frame != match.Frame) return;
            if (match.AlreadySet) { Hint.Text = match.SatisfiedLabel; return; }
            if (match.ReadOnly)
            {
                await ShowLocalPoint(match, source, intent?.PopupOnly == true);
                return;
            }
            bool inline = match.Label == literal && Command.LineCount is >= 1 and <= 3;
            bool automatic = direct && match.CanRunWithConsent && ArmPreview();
            ShowMatch(match, manual:!automatic, showLabel:!inline);
            if (automatic)
            {
                await ApplyLocalAsync(match,source);
                return;
            }
            Hint.Text = "";
            if (Ready && inline)
                InlineApproval(true);
        }
        catch (EditorIssue ex)
        {
            if (request == source) Cancel(ex.Message);
        }
        catch (LocalMiss ex)
        {
            if (request == source) Cancel(ex.Message);
        }
        catch (LookupTimeout ex)
        {
            if (request == source) Cancel(ex.Message);
        }
        catch (Exception)
        {
            if (request == source) Cancel("没有找到唯一可用目标，请核对名称或空白输入框。");
        }
        finally { if (request == source) request = null; }
    }

    async Task ApplyLocalAsync(DesktopMatch match, CancellationTokenSource source)
    {
        Hint.Text = match.Destination?.Title ?? "即将执行 · Esc 停止";
        var preview = PreviewTiming.For(match.Command.Action, PreviewMs);
        source.CancelAfter(preview + (match.Application != null ? 9500 : 6000));
        try
        {
            await Task.Delay(preview,source.Token);
            if (request != source || !ReferenceEquals(pending,match) || guard == null) return;
            if (InputTakenOver()) { Cancel("你已接管，操作已停止"); return; }
            var result = await CommitAsync(match,source.Token);
            if (request != source) return;
            if (result.Outcome == Outcome.Done) ReadyForText(result.Message + "，继续输入…");
            else Hint.Text = result.Message;
        }
        catch (Exception)
        {
            if (request == source) Cancel("操作已停止，请核对窗口。不会自动重试。");
        }
    }

    async Task<DesktopMatch> LocateAsync(DesktopCommand command, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var selected = target;
        var prior = lastWrite;
        try
        {
            var read = Task.Run(() => selected.Locate(command, token, prior), token);
            var match = await AwaitLookup(read,token,ct);
            if (selected != target) throw new OperationCanceledException();
            return match;
        }
        catch (EditorIssue ex) when (ex.InvalidatesDraft)
        {
            // A document which changed and changed back must not silently
            // regain an earlier continuation. Do not retire a newer edit.
            if (ReferenceEquals(prior,lastWrite)) lastWrite = null;
            throw;
        }
    }

    internal async Task ConfirmAsync()
    {
        if (submitting || !Ready || !IsActive || pending == null) return;
        if (approval != null)
        {
            if (LivePanel.IsVisible) ShowPhase("核对中", working: true);
            Hint.Text = CheckingWindow;
            Confirm.IsEnabled = false;
            approval.TrySetResult();
            return;
        }
        var match = pending;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(match.Application != null ? 10 : 5));
        request = source;
        try
        {
            var result = await CommitAsync(match, source.Token);
            if (request == source)
            {
                if (result.Outcome == Outcome.Done) ReadyForText(result.Message + "，继续输入…");
                else Hint.Text = result.Message;
            }
        }
        catch (Exception)
        {
            if (request == source) Hint.Text = "目标发生变化或应用未响应，请检查窗口。不会自动重试。";
        }
        finally { if (request == source) request = null; }
    }

    async Task<Applied> CommitAsync(DesktopMatch match, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var retained = foregroundInput;
        var input = previewInput;
        if (submitting || (!IsActive && retained == null) || !ReferenceEquals(pending,match))
            throw new InvalidOperationException();
        if (InputTakenOver()) throw new DesktopDispatch.InputChanged();
        bool automatic = guard != null;
        CheckEvidence(match,automatic);
        DisarmPreview();
        if (match.Edit?.Prior is { } draft && !ReferenceEquals(draft,lastWrite))
            throw EditorIssue.Changed();
        if (match.Method == Mechanism.Switch) return await ActivateWindow(match,retained,input,ct);
        int generation = version;
        var hwnd = new WindowInteropHelper(this).Handle;
        Confirm.IsEnabled = false;
        submitting = true;
        Pulse();
        if (EntryAction.Children.Contains(Confirm)) Verifying.Visibility = Visibility.Visible;
        else Hint.Text = CheckingWindow;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        try
        {
            // Keep the non-activating marker in place until dispatch. Closing
            // an overlay can change foreground ownership on some desktops.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            token.ThrowIfCancellationRequested();
            if (generation != version || !ReferenceEquals(pending,match)) throw new OperationCanceledException();
            if (!OwnsFocus()) throw new InvalidOperationException($"Review window lost focus ({FocusOwner()})");
            if ((input != null && !Following) || (retained != null && GetForegroundWindow() != target.Handle))
                throw new OperationCanceledException();
            input?.Check();
            var inherited = GetForegroundWindow() == target.Handle ? retained ?? providerTick : null;
            var before = LastInputTick();
            CheckEvidence(match,automatic);
            var selected = target;
            // A cancelled worker may finish after the bar has moved on. Only
            // publish a new text context from an accepted, verified receipt.
            lastWrite = null;
            var result = await dispatch.RunAsync(step => selected.Commit(match, hwnd, inherited, step),
                token, dispatchSession, DispatchStarted is { } started ? () => started(match) : null,
                match.Evidence?.LocalRevision ?? match.TaskStamp?.Revision, input);
            RequireFreshReview = result.Outcome != Outcome.Done;
            // Cancellation may stop foreground recovery but cannot change a
            // completed readback into a report that nothing was dispatched.
            if (generation != version || token.IsCancellationRequested) return result;
            if (result.Outcome == Outcome.Done && selected == target)
                lastWrite = match.Edit?.Verified(match);
            RememberScroll(selected,match,result);
            if (match.Method == Mechanism.Navigate)
            {
                // Navigation owns its one foreground handoff. Never take it
                // back a second time after the user resumes typing.
                providerTick = null;
                // Allow the posted WPF activation to drain in text mode.
                if (!Following && !IsActive && IsVisible) await Task.Delay(100);
                if (result.CanReview && result.GestureTick is { } tick && tick == LastInputTick() &&
                    Following && livePlan != null && speechFocus == (hwnd,before) && GetForegroundWindow() == hwnd)
                    speechFocus = (hwnd,tick);
                return result;
            }
            if (retained.HasValue) return result;
            try
            {
                await RestoreFocusAsync(match, hwnd, result.GestureTick ?? before, generation, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            return result;
        }
        finally
        {
            if (ReferenceEquals(pending, match)) Clear();
            submitting = false;
            if (!Following && IsVisible && !IsActive) Close();
        }
    }

    async Task RestoreFocusAsync(DesktopMatch match, nint hwnd, uint? before, int generation, CancellationToken token)
    {
        // Wait for a provider's posted focus transfer before restoring
        // the bar. Never take focus back from a third application.
        await Task.Delay(100, token);
        for (int i=0; IsVisible && generation == version && i<8 && before.HasValue && LastInputTick() == before; i++)
        {
            token.ThrowIfCancellationRequested();
            var owner = GetForegroundWindow();
            if (owner == hwnd && IsActive) break;
            if (owner != 0 && owner != hwnd && owner != target.Handle) break;
            if (owner == target.Handle && target.Frame == match.Frame && InputSurface.Available(target.Handle))
            {
                SetForegroundWindow(hwnd);
                if (GetForegroundWindow() == hwnd && !IsActive) Activate();
            }
            // Posted activation can arrive one dispatcher tick after
            // the native ownership change. Never replay an edit here.
            await Task.Delay(40, token);
        }
        if (generation == version)
            providerTick = IsActive && GetForegroundWindow() == target.Handle && before == LastInputTick() &&
                match.Method != Mechanism.Navigate ? before : null;
    }
}
