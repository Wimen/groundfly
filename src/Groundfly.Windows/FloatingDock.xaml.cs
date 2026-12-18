using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// This is an inert launcher, not a capture session. WM_MOUSEACTIVATE and
// WS_EX_NOACTIVATE keep the user's app in front while the pill is being clicked.
public partial class FloatingDock : Window
{
    readonly Func<nint, bool, bool> start;
    readonly Action restore;
    readonly Action? quit;
    WindowNavigation.Point? origin;
    FrameworkElement? pressed;
    Rect startRect;
    bool moved;
    bool? configured;
    bool shortcutAvailable = true;
#if GROUNDFLY_FIXTURES
    // The gallery never calls SetConfigured. A resident test host must
    // explicitly opt into its keyboard path when the profile is refreshed.
    bool typedFixture = true;
#endif
    internal bool VoiceReady => configured == true;
    bool expanded;
    bool introduced;
    (object? Tip, string Help, object? MicTip, string MicHelp)? previousHelp;
    bool noticePending;
    readonly DispatcherTimer introduction = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer retract = new() { Interval = TimeSpan.FromMilliseconds(145) };
    string status = "待机";
    internal Point? Anchor { get; private set; }
    nint Handle => new WindowInteropHelper(this).Handle;

    internal FloatingDock(Func<nint, bool, bool> start, Action restore, Action? quit = null)
    {
        this.start = start;
        this.restore = restore;
        this.quit = quit;
        InitializeComponent();
#if GROUNDFLY_FIXTURES
        DescribeWing();
        State.MouseEnter += (_,_) => { if (origin == null) State.Text = "打字"; };
        State.MouseLeave += (_,_) => State.Text = status;
#endif
        Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
        Top = SystemParameters.WorkArea.Top + 2;
        SourceInitialized += (_, _) =>
        {
            SetStyle(Handle, -20, GetStyle(Handle, -20) | 0x08000080);
            HwndSource.FromHwnd(Handle).AddHook(KeepFocus);
        };
        Capsule.MouseEnter += (_,_) => UpdateActions();
        Capsule.MouseLeave += (_,_) =>
        {
            if (pressed is { IsMouseCaptured: false }) { pressed = null; origin = null; }
            UpdateActions();
        };
        ExitDock.MouseLeave += (_,_) => { if (pressed == ExitDock) moved = true; };
        IsKeyboardFocusWithinChanged += (_,_) => UpdateActions();
        introduction.Tick += (_,_) =>
        {
            noticePending = false;
            EndIntroduction();
        };
        retract.Tick += (_,_) =>
        {
            retract.Stop();
            if (!Capsule.IsMouseOver && !IsKeyboardFocusWithin && pressed == null) Expand(false);
        };
        IsVisibleChanged += (_,_) =>
        {
            if (!IsVisible)
            {
                origin = null;
                pressed = null;
                retract.Stop();
                if (previousHelp is { } original)
                {
                    InputButton.ToolTip = original.Tip;
                    AutomationProperties.SetHelpText(InputButton,original.Help);
                    Voice.ToolTip = original.MicTip;
                    AutomationProperties.SetHelpText(Voice,original.MicHelp);
                    previousHelp = null;
                }
                noticePending = false;
                EndIntroduction();
                Expand(false);
                return;
            }
            status = State.Text = "待机";
            if (configured == null) Orb.Submit();
            else UpdateActions();
        };
    }

#if GROUNDFLY_FIXTURES
    internal void SetConfigured(bool ready, bool typedFixture = false)
    {
        this.typedFixture = typedFixture;
        if (typedFixture)
        {
            FirstHint.Text = "悬停翼标，点麦克风\n试试「打开记事本」";
            AutomationProperties.SetName(FirstHint,FirstHint.Text.Replace("\n","，"));
        }
        Configure(ready);
    }
#else
    internal void SetConfigured(bool ready) => Configure(ready);
#endif

    void Configure(bool ready)
    {
        if (configured == null)
        {
            Actions.Margin = new Thickness(0);
            State.Visibility = Orb.Visibility = Visibility.Collapsed;
            Wing.Visibility = Visibility.Visible;
            InputButton.Focusable = Voice.Focusable = true;
            // ToggleButton normally calls Focus() on a mouse press, even
            // on a non-activating HWND. Keep keyboard/UIA activation and
            // route physical taps through the same guard as the wing.
            Voice.PreviewMouseLeftButtonDown += Grab;
            Voice.PreviewMouseLeftButtonUp += Release;
            Voice.LostMouseCapture += CancelDrag;
            Voice.Width = Voice.Height = 34;
            Voice.Margin = new Thickness(0,0,4,0);
            Voice.ToolTip = DesktopBar.MicHint;
            AutomationProperties.SetHelpText(Voice,DesktopBar.MicHint);
            // Reserve room for the expanded controls without moving or
            // resizing the native window on hover, including at 125% DPI.
            Width = Capsule.Margin.Left + Wing.Width + ConfigDock.Width + ConfigDock.Margin.Right +
                Voice.Width + Voice.Margin.Right + ExitDock.Width + ExitDock.Margin.Right + Capsule.Margin.Right;
            Height = Capsule.Margin.Top + Wing.Height + Capsule.Margin.Bottom;
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Wing.Width) / 2 - Capsule.Margin.Left;
        }
        if (!introduced && ready)
        {
            introduced = true;
            // A saved profile at launch needs no tutorial. The first
            // explicit setup returns here without activating the dock.
            if (configured == false)
            {
                FirstHint.Visibility = Visibility.Visible;
                RevealLabel(FirstHint);
                introduction.Interval = TimeSpan.FromSeconds(3);
                introduction.Start();
            }
        }
        configured = ready;
        DescribeWing();
        ConfigLabel.Text = ready ? "设置" : "配置";
        // Keep setup discoverable before the first key. Afterwards the
        // microphone is the closest target and preferences are secondary.
        ConfigDock.Width = ready ? 34 : 60;
        ConfigLabel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        SettingsIcon.Margin = ready ? default : new Thickness(0,0,4,0);
        PreferencesItem.Header = ready ? "设置" : "配置语音";
        AutomationProperties.SetName(ConfigDock, ConfigLabel.Text);
        ConfigDock.Foreground = (Brush)FindResource(ready ? "Muted" : "Blue");
        ConfigDock.Background = ready ? Brushes.Transparent : (Brush)FindResource("Mist");
        ConfigDock.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        Voice.Visibility = Visibility.Collapsed;
        UpdateActions();
    }

    // Do not take focus away from the app on a voice failure. Reuse the
    // space reserved for hover controls, keeping the wing stationary. The
    // message remains accessible on hover until the next use of the dock.
    internal void ShowNotice(string message)
    {
        if (configured != true || !IsVisible) return;
        previousHelp ??= (InputButton.ToolTip,AutomationProperties.GetHelpText(InputButton),
            Voice.ToolTip,AutomationProperties.GetHelpText(Voice));
        var label = message.Replace("\n","，");
        AutomationProperties.SetHelpText(InputButton,label + "。" + previousHelp.Value.Help);
        InputButton.ToolTip = label + "\n" + previousHelp.Value.Tip;
        AutomationProperties.SetHelpText(Voice,label + "。" + previousHelp.Value.MicHelp);
        Voice.ToolTip = label + "\n" + previousHelp.Value.MicTip;
        EndIntroduction();
        FirstHint.Text = message;
        AutomationProperties.SetName(FirstHint,label);
        noticePending = true;
        RevealNotice();
    }

    // A quick failure can return while the pointer is still over the
    // microphone. Count the five seconds only while the label has room.
    void RevealNotice()
    {
        if (!noticePending || expanded || !IsVisible) return;
        FirstHint.Visibility = Visibility.Visible;
        RevealLabel(FirstHint);
        introduction.Interval = TimeSpan.FromSeconds(5);
        introduction.Start();
    }

    // A second launch should help locate the existing instance. Do not
    // change focus, reveal controls or clear a more useful error message.
    internal void Identify()
    {
        if (!IsVisible || configured == null || expanded || pressed != null || previousHelp != null && FirstHint.IsVisible) return;
        EndIntroduction();
        DockRunning.Visibility = Visibility.Visible;
        RevealLabel(DockRunning);
        introduction.Interval = TimeSpan.FromSeconds(5);
        introduction.Start();
    }

    void EndIntroduction()
    {
        introduction.Stop();
        FirstHint.Visibility = Visibility.Collapsed;
        DockRunning.Visibility = Visibility.Collapsed;
    }

    // Delay only dismissal. During a quick diagonal pass to the microphone,
    // a brief excursion across a rounded corner should not close its target.
    void UpdateActions()
    {
        retract.Stop();
        if (configured == null || !IsVisible || pressed != null) return;
        if (Capsule.IsMouseOver || IsKeyboardFocusWithin) Expand(true);
        else if (expanded) retract.Start();
    }

    internal void Expand(bool show)
    {
        if (configured == null || show == expanded) return;
        expanded = show;
        EndIntroduction();
        Voice.Visibility = show && configured.Value ? Visibility.Visible : Visibility.Collapsed;
        ConfigDock.Visibility = show || !configured.Value ? Visibility.Visible : Visibility.Collapsed;
        ExitDock.Visibility = show && quit != null ? Visibility.Visible : Visibility.Collapsed;
        var fade = show ? Reveal() : null;
        Voice.BeginAnimation(OpacityProperty,fade);
        if (configured.Value) ConfigDock.BeginAnimation(OpacityProperty,fade);
        ExitDock.BeginAnimation(OpacityProperty,fade);
        if (!show) RevealNotice();
    }

    static DoubleAnimation? Reveal() => PointerTrail.Animated
        ? new DoubleAnimation(.12,1,TimeSpan.FromMilliseconds(105)) { FillBehavior = FillBehavior.Stop }
        : null;

    static void RevealLabel(UIElement label)
    {
        var fade = Reveal();
        label.BeginAnimation(OpacityProperty,fade);
        // A layered window can keep the previous narrow dirty rectangle.
        // With motion off, refresh the revealed label after layout instead.
        if (fade == null) _ = label.Dispatcher.InvokeAsync(label.InvalidateVisual,DispatcherPriority.ContextIdle);
    }

    internal void SettingsShortcut(bool available)
    {
        PreferencesItem.InputGestureText = available ? "Ctrl+Alt+Shift+G" : "";
        var hint = available ? "语音设置 · Ctrl+Alt+Shift+G" : "语音设置";
        ConfigDock.ToolTip = hint;
        AutomationProperties.SetHelpText(ConfigDock, hint);
    }

    internal static nint KeepFocus(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message != 0x21) return 0;
        handled = true;
        return 3;
    }

    void OpenVoice(object? sender, EventArgs e) => Open(true);
    void OpenWing(object sender, RoutedEventArgs e) => Open(false);

    // Physical clicks, assistive technology and the microphone all use
    // one launch path. A tap before setup must not open a dormant bar.
    void Open(bool microphone)
    {
        bool voice = true;
#if GROUNDFLY_FIXTURES
        if (typedFixture) voice = microphone;
#endif
        if (voice && configured == false) { restore(); return; }
        if (start(GetForegroundWindow(),voice)) return;
        if (configured == true) ShowNotice("暂时无法打开\n请回到应用再试");
        else status = State.Text = "重试";
    }

    void Restore(object sender, RoutedEventArgs e) => restore();
    void ExitApp(object sender, RoutedEventArgs e)
    {
        if (sender != ExitDock || ExitDock.IsVisible) (quit ?? restore)();
    }
    internal void ShortcutUnavailable()
    {
        shortcutAvailable = false;
        DescribeWing();
    }

    void DescribeWing()
    {
        var action = VoiceReady ? "开始语音协作" : "配置语音";
#if GROUNDFLY_FIXTURES
        if (typedFixture) action = "输入指令";
#endif
        var hint = action + (shortcutAvailable ? " · Ctrl+Alt+G" : "") + "\n拖动移位，右键查看快速上手或退出";
        AutomationProperties.SetName(InputButton,action);
        InputButton.ToolTip = hint;
        AutomationProperties.SetHelpText(InputButton,hint);
    }

    void Grab(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!WindowNavigation.GetCursorPos(out var mouse) || !GetWindowRect(Handle, out var box)) return;
        // A non-activating HWND may be denied capture. An in-place tap must
        // still work if the pointer remains inside the control.
        pressed = (FrameworkElement)sender;
        pressed.CaptureMouse();
        moved = false;
        origin = mouse;
        startRect = box.Rect;
    }

    bool DragDistance(WindowNavigation.Point from, WindowNavigation.Point mouse)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return Math.Abs(mouse.X - from.X) >= SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX ||
            Math.Abs(mouse.Y - from.Y) >= SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY;
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (pressed is not { } source || sender != source ||
            origin is not { } from || e.LeftButton != MouseButtonState.Pressed ||
            !WindowNavigation.GetCursorPos(out var mouse)) return;
        if (sender == ExitDock)
        {
            // Dragging away cancels the exit, even if the pointer returns.
            moved |= DragDistance(from, mouse);
            return;
        }
        // If the inactive window cannot capture the mouse, follow a slow
        // drag only while the pointer remains over the original control.
        if (!source.IsMouseCaptured && !source.IsMouseOver) return;
        if (!moved)
        {
            if (!DragDistance(from, mouse)) return;
            moved = true;
            source.Cursor = Cursors.SizeAll;
            State.Text = status;
        }
        SetWindowPos(Handle, -1, (int)startRect.Left + mouse.X - from.X, (int)startRect.Top + mouse.Y - from.Y, 0,0,0x11);
    }

    void CancelDrag(object sender, MouseEventArgs e)
    {
        origin = null;
        pressed = null;
        ((FrameworkElement)sender).Cursor = Cursors.Hand;
        UpdateActions();
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        if (origin is not { } from) return;
        origin = null;
        e.Handled = true;
        var button = (FrameworkElement)sender;
        bool inside = pressed == button && new Rect(button.RenderSize).Contains(e.GetPosition(button));
        pressed = null;
        button.ReleaseMouseCapture();
        UpdateActions();
        if (!moved)
        {
            // Capture may fail on a non-activating HWND. Never treat a
            // drag, or a release over an adjacent control, as a tap.
            if (!inside || !WindowNavigation.GetCursorPos(out var mouse) || DragDistance(from, mouse)) return;
            if (button == ConfigDock) restore();
            else if (button == ExitDock) quit?.Invoke();
            else Open(button == Voice);
            return;
        }
        if (button == ExitDock) return;
        var work = WorkArea(Handle);
        if (work.IsEmpty || !GetWindowRect(Handle, out var bounds)) return;
        var r = bounds.Rect;
        SetWindowPos(Handle,-1,(int)Math.Clamp(r.Left,work.X,Math.Max(work.X,work.Right-r.Width)),
            (int)Math.Clamp(r.Top,work.Y,Math.Max(work.Y,work.Bottom-r.Height)),0,0,0x11);
        if (GetWindowRect(Handle,out var placed))
            Anchor = new Point(configured == null ? (placed.Left + placed.Right) / 2d :
                InputButton.PointToScreen(new Point(InputButton.ActualWidth / 2,0)).X, placed.Top);
    }
}
