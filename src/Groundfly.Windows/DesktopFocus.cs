using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    const int StopShareKey = 0x4753, StopTurnKey = 0x4754;
    const uint ForegroundChanged = 3;
    delegate void ForegroundHandler(nint hook,uint kind,nint window,int control,int child,uint thread,uint when);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint first,uint last,nint module,
        ForegroundHandler callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(nint handle,uint affinity);

    volatile WindowFrame? desktopFrame;
    ForegroundHandler? foregroundHandler;
    nint foregroundHook, hotkeyHandle;
    bool stopKey, skipKey, excluded, followingCaptions;
    CancellationToken followingToken;
    (nint Owner, uint? Tick) speechFocus;
    bool voiceInTask;
    internal bool Following => !voiceInTask && desktopFrame != null && !followingToken.IsCancellationRequested;

    void DescribeTarget()
    {
        app = "桌面";
        if (!target.Background)
        {
            try
            {
                using var process = Process.GetProcessById(target.Pid);
                app = WindowCatalog.DisplayName(target.Handle,process.ProcessName);
            }
            catch (Exception) { app = "前台应用"; }
        }
        Orb.ToolTip = $"当前应用 {app}，按住拖动";
        Voice.ToolTip = target.Desktop ? MicHint : $"打开 Voice · 先预览 {app} 的共享范围";
    }

    bool FrameCurrent(WindowFrame frame) => target.Desktop
        ? frame.Scope == null && frame.Screen?.Bounds == frame.Bounds && DesktopScreen.IsCurrent(frame)
        : frame.IsClientCurrent(target);

    DesktopMatch ProjectMark(DesktopMatch match) =>
        target.Desktop && match.ReadOnly ? match with { Frame = DesktopScreen.Bounds } : match;

    bool TargetIsFront(nint owner) => owner != 0 && (owner == target.Handle ||
        target.Background && owner == GetShellWindow());
    [DllImport("user32.dll")] static extern nint GetShellWindow();

    // Only called after the user asks to share. Standby and local commands
    // remain visible to screen recorders. Never capture our own captions.
    void ExcludeControls()
    {
        if (excluded) return;
        if (!DesktopScreen.Exclude(this))
            throw new InvalidOperationException("Unable to exclude the assistant surface");
        excluded = true;
    }

    // A WPF ToolTip owns a separate HWND. Excluding the bar from capture
    // does not exclude that popup. A stationary pointer over a changing
    // label could otherwise invalidate the very edit we were previewing.
    // Leave the inline instructions and accessibility names intact.
    void AllowHoverTips(bool enabled)
    {
        foreach (var item in new FrameworkElement[] { Capsule, Orb, Voice, LiveState, SharingNotice,
            SkipNow, Steps, TaskMic, TaskTitle, TaskRestore, StopTaskButton })
            ToolTipService.SetIsEnabled(item,enabled);
    }

    void BeginFollowing(WindowFrame approved,bool subtitles,CancellationToken ct,bool afterTask=false)
    {
        if (!target.Desktop) return;
        if (!DesktopScreen.IsCurrent(approved)) throw new InvalidOperationException("Display layout changed");
        ExcludeControls();
        if (afterTask)
        {
            // The microphone worker requires the original grant continuously.
            // Do not clear desktopFrame, even briefly, to re-arm these hooks.
            if (!voiceInTask || !ReferenceEquals(desktopFrame,approved) || hotkeyHandle!=0 || taskHandle!=0)
                throw new InvalidOperationException("Invalid task return");
            voiceInTask=false;
        }
        else if (desktopFrame != null) return;
        AllowHoverTips(false);
        followingToken = ct;
        followingCaptions = subtitles;
        desktopFrame = approved;
        hotkeyHandle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hotkeyHandle).AddHook(HandleStopKeys);
        stopKey = RegisterHotKey(hotkeyHandle,StopShareKey,0x4000,0x1b);
        skipKey = RegisterHotKey(hotkeyHandle,StopTurnKey,0x4000,0x77);
        ShowStopControls();
        foregroundHandler = (_,_,window,_,_,_,_) =>
        {
            if (!Following || window == 0 || !IsVisible || Activating(window)) return;
            ObserveForeground(window);
        };
        // Out-of-context on this dispatcher. Ignore our own confirmation UI.
        foregroundHook = SetWinEventHook(ForegroundChanged,ForegroundChanged,0,foregroundHandler,0,0,2);
        FollowForeground(); // The regular 100 ms watch also covers a missed notification.
    }

    internal void ObserveForeground(nint window)
    {
        // Windows can queue A > B > A while the UI thread is busy. Follow the
        // actual owner, but still retire the old turn on a transient detour,
        // even when no target or preview has arrived yet.
        if (!Following || window == 0 || window == hotkeyHandle || Activating(window)) return;
        var original = target;
        bool detour = !TargetIsFront(window);
        FollowForeground();
        if (!detour || target != original) return;
        if (CanSkip || utterance?.Active == true || pending != null || drawing != null)
            Withdraw("已切换应用，上一条操作已撤下");
        else InvalidateView();
    }

    nint HandleStopKeys(nint hwnd,int message,nint id,nint l,ref bool handled)
    {
        if (message != 0x0312 || !Following) return 0;
        if (stopKey && id == StopShareKey) { handled = true; Close(); }
        else if (skipKey && id == StopTurnKey) { handled = true; CancelLivePlan(); }
        return 0;
    }

    void Withdraw(string message)
    {
        if (!Following) { Cancel(message); return; }
        if (CanSkip) CancelLivePlan();
        else { InvalidateView(); InterruptPlan(); }
        Hint.Text = message;
    }

    // Following can retain the last application while Windows transfers
    // foreground ownership. That cache is not an utterance target. A later
    // recovery of the previous window cannot retroactively bind this turn.
    (DesktopTarget? Target, nint Owner, uint? Tick) SpeechOrigin(nint owner) =>
        !Following || target.Visible && OwnsFocus(owner) ? (target,owner,LastInputTick()) : default;

    internal DesktopTarget? TargetAtSpeechStart(nint owner) => BindSpeech(SpeechOrigin(owner));

    DesktopTarget? BindSpeech((DesktopTarget? Target, nint Owner, uint? Tick) origin)
    {
        speechFocus = (origin.Owner, origin.Tick);
        return origin.Target;
    }

    // Switching tabs or replacing a document can leave HWND, process and
    // geometry unchanged. Only retain the OS input timestamp, never key data.
    bool InputSinceSpeech(nint owner, uint? tick) => Following &&
        (owner != speechFocus.Owner || tick == null || tick != speechFocus.Tick);

    void FollowForeground()
    {
        if (!Following || !IsVisible) return;
        var owner = GetForegroundWindow();
        if (owner == 0 || owner == hotkeyHandle || Activating(owner) || owner == target.Handle && target.Visible) return;
        if (GetWindowThreadProcessId(owner,out var pid) == 0 || pid == Environment.ProcessId) return;
        DesktopTarget next;
        try { next = DesktopTarget.ForDesktop(owner); }
        catch (InvalidOperationException) { return; } // The foreground window has already gone away.
        if (next.Handle == target.Handle && next.Pid == target.Pid) return;
        var hadWork = CanSkip || pending != null;
        Withdraw(hadWork ? "已切换应用，上一条操作已撤下" : "");
        AdoptForeground(next);
        if (!hadWork && firstSamples) ShowPhase("正在看新画面",working:true);
    }

    void AdoptForeground(DesktopTarget next)
    {
        DropNotes();
        providerTick = null;
        learning?.Cancel();
        learning = null;
        vocabulary = [];
        lastWrite = null;
        drawing = null;
        Volatile.Write(ref target,next);
        dispatch.InvalidateScreen();
        DescribeTarget();
        Voice.ToolTip = "停止桌面和麦克风共享";
        if (followingCaptions) _ = LearnControlsAsync(followingToken);
        if (anchor == null) Position();
    }

    void EndFollowing(bool keepAudio=false)
    {
        // Keep the original display grant for the audio worker. The task owns
        // focus and Escape from here, so stop following unrelated windows.
        voiceInTask=keepAudio;
        if (!keepAudio)
        {
            desktopFrame = null;
            if (!voiceEntry) AllowHoverTips(true);
        }
        speechFocus = default;
        followingCaptions = false;
        ShowStopControls();
        if (foregroundHook != 0) UnhookWinEvent(foregroundHook);
        foregroundHook = 0;
        foregroundHandler = null;
        if (hotkeyHandle != 0)
        {
            if (stopKey) UnregisterHotKey(hotkeyHandle,StopShareKey);
            if (skipKey) UnregisterHotKey(hotkeyHandle,StopTurnKey);
            HwndSource.FromHwnd(hotkeyHandle)?.RemoveHook(HandleStopKeys);
            hotkeyHandle = 0;
        }
        if (keepAudio) return;
        if (excluded && IsVisible)
            SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle,0);
        excluded = false;
    }
}
