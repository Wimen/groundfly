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
    CancellationTokenSource? request;
    TaskCompletionSource? approval;
    WindowNavigation.Point? guard;
    uint? foregroundInput;
    bool submitting;
    uint? providerTick;
    int version;
    internal static int PreviewMs { get; set; } = 430;
    Point? anchor;
    bool dragging, demoRunning;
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
            Command.Focus();
            watch.Start();
        };
        DpiChanged += (_, args) => FitDisplay(args.NewDpi.DpiScaleX);
        bool scheduled = false;
        void Reposition(object sender, SizeChangedEventArgs args)
        {
            // WPF can resize both the cards and the backing in one layout pass.
            // Position once, using the final physical pixels for this display.
            if (!IsLoaded || scheduled) return;
            scheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                scheduled = false;
                if (IsVisible) Position(pending?.Method == Mechanism.Switch ? null : pending?.Bounds);
            });
        }
        Cards.SizeChanged += Reposition;
        SizeChanged += Reposition;
        LocationChanged += (_, _) => UpdateGuideExclusion();
        watch.Tick += (_, _) =>
        {
            if ((sharing || pending != null || request != null || approval != null) && !DesktopScreen.CanInteract())
            {
                Close();
                return;
            }
            if (Following) FollowForeground();
            else if (!target.Visible) { Close(); return; }
            if (providerTick != null && !submitting && consent == null)
            {
                if (GetForegroundWindow() == new WindowInteropHelper(this).Handle) providerTick = null;
                else if (!OwnsFocus()) { Close(); return; }
            }
            if (pending != null && pending.Frame != target.Frame) Withdraw("位置已变化，请重新指示");
            if (guard != null && MouseTakenOver()) Withdraw("你已接管，后续操作已停止");
            if (sharedUntil > 0)
            {
                var seconds = Math.Max(0, (sharedUntil - Environment.TickCount64 + 999) / 1000);
                Seconds.Text = $"{seconds}s";
                Capsule.ToolTip = $"{app} · {sharedMode} · 剩余 {seconds} 秒{reviewStatus}\n{screenCount}";
            }
        };
        PreviewKeyUp += (_,e) =>
        {
            if (e.Key == Key.F9 && localRelease != null) { e.Handled = true; localRelease.TrySetResult(); }
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(Command, (_,_) =>
        {
            if (pending != null && !sharing && !submitting) Cancel("",keepReference:true);
        });
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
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
            if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control && dayExample)
            {
                e.Handled = true;
                if (!e.IsRepeat && !sharing) await ShowDayGuideAsync();
                return;
            }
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
                await SubmitAsync(Keyboard.Modifiers.HasFlag(ModifierKeys.Control),
                    manual:Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            }
        };
        Deactivated += (_, _) =>
        {
            if (!IsVisible || consent != null) return;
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
        Closed += (_, _) => { watch.Stop(); EndFollowing(); Cancel(""); };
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
    bool ArmPreview(bool switchingWindow = false)
    {
        DisarmPreview();
        var owner = GetForegroundWindow();
        if (RequireFreshReview || !OwnsFocus(owner) || !WindowNavigation.GetCursorPos(out var cursor)) return false;
        var input = LastInputTick();
        if (switchingWindow && Following && (owner != speechFocus.Owner || input == null || input != speechFocus.Tick))
            throw new OperationCanceledException();
        if (owner != new WindowInteropHelper(this).Handle)
        {
            if (target.Background || owner != target.Handle || input is not { } stamp) return false;
            // A UI Automation provider can keep the native foreground after
            // a write. WPF may still own keyboard focus. Use that exact input
            // epoch through CommitAsync, including in a window-only session.
            if (!switchingWindow && IsActive && providerTick == stamp) { guard = cursor; return true; }
            if (!Following) return false;
            foregroundInput = stamp;
        }
        else if (!IsActive) return false;
        guard = cursor;
        return true;
    }

    void DisarmPreview()
    {
        guard = null;
        foregroundInput = null;
    }

    bool MouseTakenOver() => guard is { } origin && (foregroundInput is { } stamp &&
        (!Following || GetForegroundWindow() != target.Handle || LastInputTick() != stamp) ||
        !WindowNavigation.GetCursorPos(out var now) ||
        Math.Abs(now.X - origin.X) > 10 || Math.Abs(now.Y - origin.Y) > 10 ||
        Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed);

    void MoveBar(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || submitting || demoRunning) return;
        dragging = true;
        try { DragMove(); }
        finally
        {
            dragging = false;
            if (IsVisible && GetWindowRect(new WindowInteropHelper(this).Handle, out var r))
            {
                anchor = new Point((r.Left+r.Right) / 2d, r.Top);
                Position();
            }
        }
    }

    void Pulse()
    {
        Orb.Submit();
        Trace.Play();
    }

    void FitDisplay(double scale)
    {
        var work = Native.WorkArea(target.Handle);
        if (!work.IsEmpty) FitWidth(work.Width / scale);
    }

    internal void FitWidth(double available)
    {
        Backing.Width = Math.Clamp(Math.Floor(available) - 8, 256, 480);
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

    void Position(Rect? avoid = null)
    {
        var frame = target.Frame;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (dragging || frame.IsEmpty || !GetWindowRect(hwnd, out var b)) return;
        var width = b.Right - b.Left;
        var height = b.Bottom - b.Top;
        var work = Native.WorkArea(target.Handle);
        if (work.IsEmpty) work = frame;
        // In the guided sample the entire walkthrough stays in the sample
        // window. Otherwise keep the same centre as the resting launcher.
        var area = demoRunning ? Rect.Intersect(frame,work) : work;
        if (area.IsEmpty) area = work;
        var footprint = CardBounds(new Rect(0, 0, width, height));
        var x = (anchor?.X ?? area.Left + area.Width / 2) - width / 2d;
        var y = anchor?.Y ?? area.Top + 2;
        if (demoRunning) y = area.Bottom - footprint.Height - 24;
        x = Math.Clamp(x, work.Left - footprint.X, Math.Max(work.Left - footprint.X, work.Right - width + footprint.X));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - footprint.Height));
        var obstacles = guideBounds ?? (avoid is { } rect ? [rect] : Array.Empty<Rect>());
        double Overlap(double top)
        {
            var bar = new Rect(x + footprint.X, top, footprint.Width, footprint.Height);
            return obstacles.Sum(item =>
            {
                // A full editor is not a small control. Keep its first lines clear.
                var focus = item.Height >= area.Height * .42
                    ? new Rect(item.Left, item.Top, item.Width, Math.Min(item.Height,80)) : item;
                var shared = Rect.Intersect(focus, bar);
                return shared.IsEmpty ? 0 : shared.Width * shared.Height;
            });
        }
        if (anchor == null && Overlap(y) > 0)
        {
            var opposite = demoRunning ? area.Top + 32 : area.Bottom - footprint.Height - 2;
            if (opposite >= work.Top && opposite + footprint.Height <= work.Bottom && Overlap(opposite) < Overlap(y)) y = opposite;
        }
        if (b.Left != (int)x || b.Top != (int)y)
            SetWindowPos(hwnd, -1, (int)x, (int)y, 0, 0, 0x0011);
        UpdateGuideExclusion();
    }

    Rect[]? guideBounds;
    void UpdateGuideExclusion()
    {
        if (VisibleGuide is { } guide && GetWindowRect(new WindowInteropHelper(this).Handle, out var b))
            guide.Avoid(CardBounds(b.Rect));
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
        ring = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Topmost = true, ShowActivated = false,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, IsHitTestVisible = false,
            Width = 20, Height = 20, Background = Brushes.Transparent,
            Content = content, Tag = layer
        };
        var h = new WindowInteropHelper(ring).EnsureHandle();
        SetStyle(h, -20, GetStyle(h, -20) | 0x08000020);
        if (desktopFrame != null && !DesktopScreen.Exclude(ring))
        {
            CloseOverlay();
            throw new InvalidOperationException("Unable to exclude the annotation layer");
        }
        ring.Show();
        if (!SetWindowPos(h, -1, (int)bounds.Left, (int)bounds.Top,
            (int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 0x0010))
        {
            Clear();
            throw new InvalidOperationException("Could not place overlay");
        }
        UpdateGuideExclusion();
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
    }

    void ShowMatch(DesktopMatch match, string prefix = "", bool manual = true, bool showLabel = true,
        bool keepMarker = false)
    {
        pending = match;
        ActionLabel.Text = showLabel ? prefix + match.Label : "";
        Position(match.Bounds);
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
        if (match.Board != null || match.ReadOnly && manual) WatchMarks([match]);
        Confirm.IsEnabled = manual && !match.ReadOnly;
        if (Confirm.IsEnabled && !demoRunning) ConfirmationAvailable?.Invoke(match);
    }

    void ShowGuide(IReadOnlyList<DesktopMatch> marks, string? explanation, Rect[] occupied)
    {
        Clear();
        pending = marks[0];
        guideBounds = marks.Select(m => m.Bounds).ToArray();
        ActionLabel.Text = marks.Count == 1 ? marks[0].Label : $"屏幕指引   ·   {marks.Count} 个位置";
        Hint.Text = explanation ?? "";
        Position();
        var projected = marks.Select(ProjectMark).ToArray();
        DrawOverlay(projected[0].Frame, new GuideLayer(projected, occupied), projected);
        WatchMarks(marks);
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
        HideWindowChoices();
        StopWatchingMarks();
        guideBounds = null;
        DisarmPreview();
        pending = null;
        Confirm.IsEnabled = false;
        InlineApproval(false);
        ActionLabel.Text = "";
        CloseOverlay();
    }

    internal event Action? PreviewRevoked;

    void InterruptPlan(bool keepReference = false)
    {
        if (!keepReference) ForgetReference();
        dispatch.Revoke(dispatchSession);
        if (pending is { ReadOnly: false }) PreviewRevoked?.Invoke();
        version++;
        SetCaption(null);
        RetireCue();
        approval?.TrySetCanceled();
        approval = null;
        Clear();
    }

    void Cancel(string message, bool keepReference = false)
    {
        var previous = request;
        request = null;
        InterruptPlan(keepReference);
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
            Placeholder.Text = dayExample ? "输入指令，或按 Ctrl+G 看指引" : "想让我做什么？";
            Cancel("", keepReference:true);
        }
    }

    async void Apply(object sender, RoutedEventArgs e) => await ConfirmAsync();

    async Task SubmitAsync(bool sendScreen = false, bool manual = false)
    {
        if (submitting || sharing || demoRunning || string.IsNullOrWhiteSpace(Command.Text)) return;
        var text = Command.Text;
        if (!sendScreen && (DayCommand(text) || DesktopPlan.GuideRequest(text) || InstantCommand.Parse(text) != null ||
            BoardPoint.Local(text) != null || DesktopCommand.Parse(text) != null))
            await PreviewAsync(direct:target.Desktop && !manual);
        else if (manual) Hint.Text = "无法在本机预览。按 Enter 选择是否发送给模型。";
        else await ShareAsync(ShareMode.Text);
    }

    internal async Task PreviewAsync(bool direct = false)
    {
        if (submitting || !IsVisible || demoRunning || sharing) return;
        Pulse();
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
        var command = intent?.Requested ?? BoardPoint.Local(Command.Text) ?? DesktopCommand.Parse(Command.Text);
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
            if (day)
            {
                await ReviewDaySteps(literal, source);
                return;
            }
            if (command?.Action == DesktopAction.Switch)
            {
                if (await OfferSwitch(command,source.Token,direct:direct) && guard != null &&
                    pending is { Method: Mechanism.Switch } unique)
                    await ApplyLocalAsync(unique,source);
                return;
            }
            var match = await LocateLocal(command!, intent, source.Token);
            if (request != source || source.IsCancellationRequested || !IsActive || target.Frame != match.Frame) return;
            if (match.AlreadySet) { Hint.Text = "已是所需状态，无需切换。"; return; }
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
        catch (BoardException ex)
        {
            if (request == source) Cancel(ex.Message);
        }
        catch (LocalMiss ex)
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
        source.CancelAfter(PreviewMs + 6000);
        try
        {
            await Task.Delay(PreviewMs,source.Token);
            if (request != source || !ReferenceEquals(pending,match) || guard == null) return;
            if (MouseTakenOver()) { Cancel("你已接管，操作已停止"); return; }
            var result = await CommitAsync(match,source.Token);
            if (request != source) return;
            if (result.Outcome == Outcome.Done) ReadyForText(result.Message + "，继续输入…");
            else Hint.Text = result.Message;
        }
        catch (BoardException) { throw; }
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
        var match = await Task.Run(() => selected.Locate(command, token), token).WaitAsync(token);
        if (selected != target) throw new OperationCanceledException();
        return match;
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
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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
        catch (BoardException ex)
        {
            if (request == source) Hint.Text = ex.Message;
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
        if (submitting || (!IsActive && retained == null) || !ReferenceEquals(pending,match) ||
            MouseTakenOver()) throw new InvalidOperationException();
        DisarmPreview();
        if (match.Destination is { } next) return await ActivateWindow(match,next,retained,ct);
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
            if (retained != null && (!Following || GetForegroundWindow() != target.Handle || LastInputTick() != retained))
                throw new OperationCanceledException();
            var inherited = GetForegroundWindow() == target.Handle ? retained ?? providerTick : null;
            var before = LastInputTick();
            if (match.Board != null)
            {
                StopWatchingMarks();
                CloseOverlay();
                inherited = before;
            }
            var selected = target;
            var source = retained != null && match.Board != null ? selected.Handle : hwnd;
            var result = await dispatch.RunAsync(step => selected.Commit(match, source, inherited, step),
                token, dispatchSession, DispatchStarted is { } started ? () => started(match) : null);
            RequireFreshReview = result.Outcome != Outcome.Done;
            // Cancellation may stop foreground recovery but cannot change a
            // completed readback into a report that nothing was dispatched.
            if (generation != version || token.IsCancellationRequested) return result;
            RememberScroll(selected,match,result);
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
