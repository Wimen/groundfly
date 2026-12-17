using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Only the genuine Windows Settings page may apply a system text-size change.
// The persisted value is independent readback, never a write mechanism.
internal static class SystemTextSize
{
    const string Page = "ms-settings:easeofaccess-display";
    const string Accessibility = @"HKEY_CURRENT_USER\Software\Microsoft\Accessibility";

    internal sealed record State(DesktopTarget Target, ControlScope Scope, Rect Slider, Rect ApplyButton,
        int Percent, int? RegistryPercent)
    {
        internal int SettingsPid { get; init; }
        internal string SliderId { get; init; } = "";
        internal string ButtonId { get; init; } = "";
    }
    internal sealed record Change(State Before, int Percent)
    {
        internal string Description => $"Windows 文字大小从 {Before.Percent}% 调到 {Percent}%";
    }

    internal static int? SavedPercent() => Registry.GetValue(Accessibility,"TextScaleFactor",null) switch
    {
        int n when n is >=100 and <=225 => n,
        null => null,
        _ => throw new InvalidOperationException("无法确认当前 Windows 文字大小。")
    };

    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint root, WindowProc visit, nint data);
    delegate bool WindowProc(nint window, nint data);

    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder name,ref int size);

    static bool Image(int pid,string name)
    {
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!Path.IsPathFullyQualified(windows) || pid<=0) return false;
        using var process=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
        var buffer=new StringBuilder(1024);
        int size=buffer.Capacity;
        return !process.IsInvalid && QueryFullProcessImageName(process,0,buffer,ref size) &&
            string.Equals(buffer.ToString(),Path.Combine(windows,name),StringComparison.OrdinalIgnoreCase);
    }

    internal static int SettingsProcess(DesktopTarget target)
    {
        const string settings=@"ImmersiveControlPanel\SystemSettings.exe";
        if (target.Background || !target.Visible) return 0;
        if (Image(target.Pid,settings)) return target.Pid;
        if (!Image(target.Pid,@"System32\ApplicationFrameHost.exe")) return 0;
        int app=0;
        EnumChildWindows(target.Handle,(child,_) =>
        {
            if (GetWindowThreadProcessId(child,out int pid)!=0 && pid!=target.Pid && Image(pid,settings))
            {
                app=pid;
                return false;
            }
            return true;
        },0);
        return app;
    }

    // A higher-integrity Settings process is visible but its controls
    // cannot be automated from this app. Skip the UIA loading wait when
    // Windows positively identifies this case. Unknown rights keep the
    // usual read and verification path. Request query access only.
    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int kind,nint data,int size,out int returned);

    // An administrator can have a restricted medium-integrity token.
    // TokenElevation does not distinguish that case. Compare only the
    // two mandatory Windows labels relevant to a standard desktop.
    static string? IntegrityLabel(int pid)
    {
        const uint QueryToken=8;
        const int TokenIntegrityLevel=25, Capacity=256;
        using var process=OpenProcess(0x1000,false,pid);
        if (process.IsInvalid || !OpenProcessToken(process,QueryToken,out var token)) return null;
        using (token)
        {
            nint data=Marshal.AllocHGlobal(Capacity);
            try
            {
                if (!GetTokenInformation(token,TokenIntegrityLevel,data,Capacity,out var size) ||
                    size<IntPtr.Size || size>Capacity) return null;
                return new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value;
            }
            finally { Marshal.FreeHGlobal(data); }
        }
    }

    // The Settings frame can be visible even when its controls are not
    // accessible to this user. This identity check only authorizes a hint.
    // No input, focus change or control access follows from it.
    internal static DesktopTarget? ForegroundSettings()
    {
        var hwnd=GetForegroundWindow();
        if (hwnd==0 || !DesktopScreen.CanInteract()) return null;
        try
        {
            var target=DesktopTarget.ForDesktop(hwnd);
            return SettingsProcess(target)!=0 && GetForegroundWindow()==hwnd ? target : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    internal static Applied Open(DesktopDispatch.Ticket ticket)
    {
        var ct=ticket.Token;
        ct.ThrowIfCancellationRequested();
        if (!DesktopScreen.CanInteract()) throw new InvalidOperationException("请先解锁 Windows 桌面。");
        ticket.Claim();
        try
        {
            using var launch=Process.Start(new ProcessStartInfo(Page) { UseShellExecute=true });
            long deadline=Environment.TickCount64+8000;
            while (Environment.TickCount64<deadline)
            {
                if (ct.WaitHandle.WaitOne(120)) ct.ThrowIfCancellationRequested();
                var hwnd=GetForegroundWindow();
                if (hwnd==0) continue;
                var settings=SettingsProcess(DesktopTarget.ForDesktop(hwnd));
                if (settings==0 || GetForegroundWindow()!=hwnd) continue;
                const string Medium="S-1-16-8192", High="S-1-16-12288";
                if (IntegrityLabel(settings)==High && IntegrityLabel(Environment.ProcessId)==Medium)
                    return new(Outcome.Stopped,"请在 Windows 设置中手动调整文字大小。");
                if (InputSurface.Available(hwnd) && GetForegroundWindow()==hwnd)
                    return new(Outcome.Done,"已打开 Windows 设置。");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or
            UnauthorizedAccessException) { }
        return new(Outcome.Unverified,"未能打开 Windows 文字大小设置。");
    }
    // Keep automation providers local to one worker. The preview contains
    // only primitive identities and bounds, never a stale COM interface.
    sealed record Controls(State View, RangeValuePattern Range, AutomationElement Button);
    sealed class Missing(string message) : InvalidOperationException(message);
    internal sealed class Changed() : InvalidOperationException("文字大小或设置窗口已变化，未执行操作。");

    static string Identity(AutomationElement element)
    {
        var id=element.GetRuntimeId();
        if (id.Length==0) throw new Missing("无法核对设置控件。");
        return string.Join(',',id);
    }

    // Windows gives this particular Apply button the resource identifier
    // "ButtonRemove". Bind the pair by their full setting IDs. Other controls
    // on the same page, e.g. display scale, are never candidates.
    const string Group = "SystemSettings_EaseOfAccess_Experience_TextScalingDesktop";

    static Controls Inspect(DesktopTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int pid=SettingsProcess(target);
        if (pid==0 || GetForegroundWindow()!=target.Handle || !InputSurface.Available(target.Handle))
            throw new Missing("请将 Windows 文字大小设置切回前台。");
        var scope=ControlScope.Read(target);
        var window=AutomationElement.FromHandle(target.Handle);
        if (window.Current.ProcessId!=target.Pid) throw new Missing("Windows 设置窗口已改变。");

        AutomationElement Find(string suffix,ControlType role)
        {
            var controls=window.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty,Group+suffix),
                new PropertyCondition(AutomationElement.ControlTypeProperty,role),
                new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
            ct.ThrowIfCancellationRequested();
            if (controls.Count!=1) throw new Missing("没有看到可用的 Windows 文字大小选项。");
            var info=controls[0].Current;
            var bounds=info.BoundingRectangle;
            if (info.ProcessId!=pid || bounds.IsEmpty || bounds.Width<1 || bounds.Height<1 || !scope.Client.Contains(bounds))
                throw new Missing("请将文字大小滑块和应用按钮完整显示在设置窗口中。");
            return controls[0];
        }
        var slider=Find("_Slider",ControlType.Slider);
        var apply=Find("_ButtonRemove",ControlType.Button);
        if (!slider.Current.IsEnabled || !slider.TryGetCurrentPattern(RangeValuePattern.Pattern,out var pattern) ||
            !apply.TryGetCurrentPattern(InvokePattern.Pattern,out _))
            throw new Missing("此设备不支持调整系统文字大小。");
        var range=(RangeValuePattern)pattern;
        var v=range.Current;
        if (v.IsReadOnly || v.Minimum!=100 || v.Maximum!=225 || v.Value!=Math.Round(v.Value) ||
            v.Value is <100 or >225) throw new Missing("无法确认系统文字大小的百分比。");
        int current=(int)v.Value;
        var view=new State(target,scope,slider.Current.BoundingRectangle,apply.Current.BoundingRectangle,current,SavedPercent())
        {
            SettingsPid=pid, SliderId=Identity(slider), ButtonId=Identity(apply)
        };
        if (scope!=ControlScope.Read(target) || GetForegroundWindow()!=target.Handle)
            throw new Missing("设置窗口已改变，请重新查看。");
        ct.ThrowIfCancellationRequested();
        return new(view,range,apply);
    }

    static bool Transient(Exception ex) => ex is Missing or ElementNotAvailableException or COMException;

    static void Pause(int ms, CancellationToken ct)
    {
        if (ct.WaitHandle.WaitOne(ms)) ct.ThrowIfCancellationRequested();
    }

    internal static State Observe(CancellationToken ct)
    {
        var target=DesktopTarget.ForDesktop(GetForegroundWindow());
        long deadline=Environment.TickCount64+7000;
        while (true)
        {
            try { return Inspect(target,ct).View; }
            catch (Exception ex) when (Transient(ex) && Environment.TickCount64<deadline)
            {
                Pause(140,ct);
            }
        }
    }

    internal static Change Plan(State state, int? targetPercent=null)
    {
        if ((state.RegistryPercent??100)!=state.Percent)
            throw new InvalidOperationException("设置中还有未应用的改动，请先处理。");
        int requested=targetPercent ?? checked(state.Percent+10);
        if (requested is <100 or >150)
            throw new ArgumentOutOfRangeException(nameof(targetPercent),"请指定 100% 到 150% 的文字大小。");
        if (requested==state.Percent) throw new InvalidOperationException($"文字大小已经是 {requested}%。");
        return new(state,requested);
    }

    static void Guard(State before, uint? tick, DesktopDispatch.Ticket ticket)
    {
        ticket.Token.ThrowIfCancellationRequested();
        if (tick==null || !ticket.InputCurrent || LastInputTick()!=tick || GetForegroundWindow()!=before.Target.Handle ||
            !InputSurface.Available(before.Target.Handle) || SettingsProcess(before.Target)!=before.SettingsPid ||
            ControlScope.Read(before.Target)!=before.Scope) throw new InvalidOperationException("你已接管，已停止调整文字大小。");
    }

    internal static Applied Apply(Change change, DesktopDispatch.Ticket ticket, Action<State>? verified=null)
    {
        var ct=ticket.Token;
        var before=change.Before;
        _=Plan(before,change.Percent);
        var tick=LastInputTick();
        var controls=Inspect(before.Target,ct);
        if (controls.View!=before || controls.Button.Current.IsEnabled) throw new Changed();
        Guard(before,tick,ticket);
        ticket.Claim();
        bool submitted=false;
        try
        {
            Guard(before,tick,ticket);
            controls.Range.SetValue(change.Percent);
            long deadline=Environment.TickCount64+2500;
            while (Environment.TickCount64<deadline)
            {
                Pause(80,ct);
                Guard(before,tick,ticket);
                var preview=Inspect(before.Target,ct);
                if (preview.View==before) continue;
                // The sample text can reflow its own page. The UIA elements,
                // owner window, scale and persisted value must stay the same.
                if (preview.View!=(before with { Percent=change.Percent, Slider=preview.View.Slider,
                    ApplyButton=preview.View.ApplyButton })) break;
                if (!preview.Button.Current.IsEnabled) continue;
                var invoke=(InvokePattern)preview.Button.GetCurrentPattern(InvokePattern.Pattern);
                if (preview.Range.Current.Value!=change.Percent || SavedPercent()!=before.RegistryPercent) break;
                Guard(before,tick,ticket);
                submitted=true;
                invoke.Invoke();
                return Verify(change,tick,ct,verified);
            }
        }
        catch (Exception ex) when (Transient(ex) || ex is InvalidOperationException or UnauthorizedAccessException) { }
        return new(Outcome.Unverified,submitted ? "已请求应用，请查看实际文字大小。" : "没有应用更改，请检查设置中的预览。");
    }

    // Windows may temporarily cover the desktop and reflow the entire page.
    // Read only after Apply. Never invoke Apply again on a delayed receipt.
    static Applied Verify(Change change, uint? tick, CancellationToken ct, Action<State>? verified)
    {
        var before=change.Before;
        long deadline=Environment.TickCount64+18000;
        int consecutive=0;
        while (Environment.TickCount64<deadline)
        {
            Pause(180,ct);
            try
            {
                var current=Inspect(before.Target,ct).View;
                if (current.SettingsPid!=before.SettingsPid || current.Scope.ProcessStart!=before.Scope.ProcessStart) break;
                if (current.Percent==change.Percent && (current.RegistryPercent??100)==change.Percent)
                {
                    if (++consecutive==2)
                    {
                        verified?.Invoke(current);
                        return new(Outcome.Done,$"Windows 文字大小已调整为 {current.Percent}%。") { GestureTick=tick };
                    }
                    continue;
                }
            }
            catch (Exception ex) when (Transient(ex)) { }
            consecutive=0;
        }
        return new(Outcome.Unverified,"没有同时核对到系统值和滑块，请查看设置。");
    }
}
