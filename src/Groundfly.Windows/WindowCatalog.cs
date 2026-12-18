using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal sealed record WindowChoice(nint Handle, int Pid, long ProcessStart, string App, string Title, bool Minimized)
{
    // Captions can contain document names. Keep them out of record diagnostics.
    public override string ToString() => App;
}

// A one-shot, local lookup for an explicit switch request. Never cache open
// windows or read descendant controls. Matching a caption is not authorization.
internal static class WindowCatalog
{
    const int MaxTitle = 512;
    const uint Root = 2, Cloaked = 14;
    const int ToolWindow = 0x80, NoActivate = 0x08000000, ShowNoActivate = 4;
    delegate bool Visitor(nint hwnd, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit, nint data);
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder text, int capacity);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out uint value, uint size);

    internal static bool Matches(string request, string app, string windowClass, string title)
    {
        var name = request.ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.Ordinal)) name = name[..^4];
        var process = app.ToLowerInvariant();
        bool chromium = windowClass == "Chrome_WidgetWin_1";
        if (InstantCommand.BrowserAlias(name) is { } browser)
            return browser switch
            {
                "default" => process == "firefox" && windowClass == "MozillaWindowClass" ||
                    chromium && process is "chrome" or "msedge" or "brave" or "opera" or "vivaldi",
                "edge" => process == "msedge" && chromium,
                "chrome" => process == "chrome" && chromium,
                "firefox" => process == "firefox" && windowClass == "MozillaWindowClass",
                _ => false
            };
        // An unrelated window named "Word" must not impersonate an app alias.
        return InstalledApps.Product(name) switch
        {
            "记事本" => process == "notepad" && windowClass == "Notepad",
            "Excel" => process == "excel" && windowClass == "XLMAIN",
            "Word" => process == "winword" && windowClass == "OpusApp",
            "PowerPoint" => process == "powerpnt" && windowClass == "PPTFrameClass",
            "画图" => process == "mspaint" && windowClass == "MSPaintApp",
            "计算器" => (process is "calc" or "calculatorapp") && windowClass == "CalcFrame",
            "文件资源管理器" => process == "explorer" && windowClass is "CabinetWClass" or "ExploreWClass",
            _ => process == name || request == title
        };
    }

    // Display aliases use the same process and native class checks as
    // matching. Identity, title comparisons and diagnostics retain raw names.
    internal static string DisplayName(nint handle,string app)
    {
        var label = app.ToLowerInvariant() switch
        {
            "notepad" => "记事本", "msedge" => "Edge", "chrome" => "Chrome",
            "excel" => "Excel", "winword" => "Word", "explorer" => "文件资源管理器",
            _ => null
        };
        if (label == null) return app;
        var cls = new StringBuilder(256);
        return GetClassName(handle,cls,cls.Capacity) > 0 && Matches(label,app,cls.ToString(),"") ? label : app;
    }

    static bool Plain(string value) => value.Length is > 0 and <= MaxTitle &&
        !string.IsNullOrWhiteSpace(value) && !value.Any(c => char.IsControl(c) || c is
            >= '\u2028' and <= '\u202e' or >= '\u2066' and <= '\u2069');

    // A tab can change without a new HWND or new editor geometry. Retain
    // only a process-local comparison value, never log or send a title.
    internal static int? TitleStamp(DesktopTarget app)
    {
        if (app.Background || app.Pid == Environment.ProcessId) return null;
        var buffer = new StringBuilder(1024);
        return GetWindowText(app.Handle,buffer,buffer.Capacity) > 0
            ? buffer.ToString().GetHashCode(StringComparison.Ordinal) : null;
    }

    static WindowChoice? Read(nint hwnd, string? request = null, IAppLaunch? application = null)
    {
        if (hwnd == 0 || hwnd == GetShellWindow() || GetAncestor(hwnd, Root) != hwnd ||
            GetWindowThreadProcessId(hwnd, out int pid) == 0 || pid == Environment.ProcessId ||
            !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd) || (GetStyle(hwnd, -20) & (ToolWindow | NoActivate)) != 0 ||
            DwmGetWindowAttribute(hwnd, Cloaked, out uint cloaked, sizeof(uint)) != 0 || cloaked != 0) return null;

        // An app launch is matched by identity. Skip unrelated captions.
        if (application != null && !application.Matches(hwnd)) return null;
        // Cross-process GetWindowText reads the top-level caption from Windows.
        // Reserve an extra character so a truncated caption can never match.
        var buffer = new StringBuilder(MaxTitle + 2);
        // A first-run Chromium window may already own the foreground but
        // have no caption. Only a verified browser executable and native
        // class can supply identity in that case. Never match by empty text.
        int length = GetWindowText(hwnd, buffer, buffer.Capacity);
        if (length > MaxTitle || length == 0 && application is not BrowserLaunch &&
            (request == null || InstantCommand.BrowserAlias(request) == null)) return null;
        string title = buffer.ToString();
        if (length != 0 && !Plain(title)) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            var app = process.ProcessName;
            if (request != null)
            {
                buffer.Clear();
                if (GetClassName(hwnd, buffer, buffer.Capacity) == 0 ||
                    !Matches(request, app, buffer.ToString(), title)) return null;
                if (length==0 && ResolveBrowser(app,CancellationToken.None)?.Matches(hwnd)!=true) return null;
            }
            long start = process.StartTime.ToFileTimeUtc();
            if (process.HasExited || GetWindowThreadProcessId(hwnd, out int current) == 0 || current != pid) return null;
            return new(hwnd, pid, start, app, title, IsIconic(hwnd));
        }
        catch (Exception e) when (e is Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null; // Exited or inaccessible process.
        }
    }

    internal static BrowserLaunch? ResolveBrowser(string process,CancellationToken ct)
    {
        var id=InstantCommand.BrowserAlias(process);
        return id is "edge" or "chrome" or "firefox" ? BrowserLaunch.Resolve(id,ct) : null;
    }

    static List<nint> CurrentDesktop(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var handles = new List<nint>();
        // Never let managed cancellation unwind through the native callback.
        bool complete = EnumWindows((hwnd, _) => { handles.Add(hwnd); return !ct.IsCancellationRequested; }, 0);
        ct.ThrowIfCancellationRequested();
        if (!complete) throw new InvalidOperationException("暂时无法读取当前桌面的窗口。");
        return handles;
    }

    internal static WindowChoice[] Find(string request, CancellationToken ct, IAppLaunch? application = null)
    {
        ct.ThrowIfCancellationRequested();
        request = request.Trim();
        if (!Plain(request) || !DesktopScreen.CanInteract()) return [];
        var choices = new List<WindowChoice>();
        foreach (var hwnd in CurrentDesktop(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (Read(hwnd, application == null ? request : null, application) is { } match) choices.Add(match);
        }
        ct.ThrowIfCancellationRequested();
        return DesktopScreen.CanInteract() ? choices.ToArray() : [];
    }

    // Only a live, automatic switch can start in an external foreground app.
    // A manually chosen destination still requires the foreground bar.
    internal sealed record VoiceSource(DesktopTarget Owner, ControlScope? Scope, uint Tick)
    {
        public override string ToString() => nameof(VoiceSource);
    }

    static bool Focused(nint foreground, VoiceSource? source)
    {
        if (foreground == 0 || GetForegroundWindow() != foreground || !DesktopScreen.CanInteract()) return false;
        if (source is { Owner.Background: true })
            return source.Owner.Desktop && source.Scope == null && (foreground == GetShellWindow() ||
                foreground == source.Owner.Handle) && LastInputTick() == source.Tick;
        if (!InputSurface.Available(foreground)) return false;
        if (source == null)
            return GetWindowThreadProcessId(foreground, out int pid) != 0 && pid == Environment.ProcessId &&
                GetForegroundWindow() == foreground;
        var app = source.Owner;
        return app.Desktop && app.Handle == foreground && app.Visible &&
            ControlScope.Read(app) == source.Scope && GetForegroundWindow() == foreground &&
            LastInputTick() == source.Tick;
    }

    // A browser can hand a new tab to a different process. Verify the
    // foreground identity instead of trusting a process creation result.
    internal sealed class Opening(IAppLaunch app)
    {
        // A cold browser can take several seconds to create a window.
        // Never launch twice. A takeover ends the check immediately.
        int ObservationMs => app is BrowserLaunch ? 12000 : 6500;
        internal int TimeoutMs => ObservationMs+2500;
        volatile bool issued;
        internal WindowChoice? Verified { get; private set; }
        internal bool Activating(nint hwnd) => issued && hwnd != 0 && app.Matches(hwnd);

        // A background browser has not established intent by taking focus.
        // Require the exact new process and one stable, interactive window.
        internal static bool CanRaise((int Pid,long Start) child, WindowChoice first, WindowChoice[] current,
            uint? originalInput, uint? input) =>
            originalInput != null && originalInput == input && !first.Minimized &&
            (first.Pid,first.ProcessStart) == child && current is [var only] && SameActivation(first,only,true);

        internal Applied Run(nint foreground, DesktopDispatch.Ticket ticket, VoiceSource? source)
        {
            var ct = ticket.Token;
            if (!Focused(foreground,source) || !app.IsCurrent(ct) || Find(app.Name,ct,app).Length != 0 ||
                !Focused(foreground,source)) throw new OperationCanceledException();

            var input = LastInputTick();
            ticket.Claim();
            var unknown = new Applied(Outcome.Unverified, $"请检查 {app.Name} 是否已打开，不会重复启动。");
            if (ct.IsCancellationRequested || !ticket.InputCurrent || !Focused(foreground,source)) return unknown;
            issued = true;
            (int Pid,long Start)? child = null;
            if (app is BrowserLaunch browser) child = browser.StartTracked();
            else app.Open();
            var clock = Stopwatch.StartNew();
            long nextCheck = 800;
            WindowChoice? requested = null;
            bool sawWindow = false, arrived = false;
            while (!ct.IsCancellationRequested && ticket.InputCurrent &&
                clock.ElapsedMilliseconds < ObservationMs && DesktopScreen.CanInteract())
            {
                var current = GetForegroundWindow();
                // Even a transient foreground change ends permission to
                // bring a background window forward. Passive checks continue.
                if (current != foreground) child = null;
                if (current != 0 && current != foreground)
                {
                    if (!app.Matches(current)) return unknown;
                    arrived = true;
                    if (Read(current,application:app) is { Minimized:false } first && InputSurface.Available(current) &&
                        !ct.WaitHandle.WaitOne(70) && GetForegroundWindow() == current &&
                        Read(current,application:app) is { Minimized:false } second && first.Pid == second.Pid &&
                        first.ProcessStart == second.ProcessStart && app.Matches(current) &&
                        (requested == null || SameActivation(requested,second,true)) &&
                        InputSurface.Available(current) && GetForegroundWindow() == current &&
                        ticket.InputCurrent && !ct.IsCancellationRequested)
                    {
                        Verified = second;
                        return new(Outcome.Done,$"已打开 {app.Name}。");
                    }
                }
                else if (child is { } started && clock.ElapsedMilliseconds >= nextCheck)
                {
                    nextCheck = clock.ElapsedMilliseconds + 300;
                    var windows = Find(app.Name,ct,app);
                    // Consume the opportunity on the first non-empty lookup.
                    // Never choose another window after a mismatch or refusal.
                    if (windows.Length != 0) { sawWindow = true; child = null; }
                    if (windows is [var candidate] && (candidate.Pid,candidate.ProcessStart) == started &&
                        !candidate.Minimized && InputSurface.Available(candidate.Handle) &&
                        !ct.WaitHandle.WaitOne(70) && GetForegroundWindow() == foreground &&
                        app.IsCurrent(ct) && CanRaise(started,candidate,Find(app.Name,ct,app),input,LastInputTick()) &&
                        app.Matches(candidate.Handle) && InputSurface.Available(candidate.Handle) &&
                        Focused(foreground,source) && GetForegroundWindow() == foreground &&
                        LastInputTick() == input && ticket.InputCurrent &&
                        !ct.IsCancellationRequested && clock.ElapsedMilliseconds < ObservationMs)
                    {
                        // Windows can leave the new window behind the bar.
                        // Ask once and verify using the normal foreground path.
                        requested = candidate;
                        SetForegroundWindow(candidate.Handle);
                    }
                }
                if (ct.WaitHandle.WaitOne(40)) break;
            }
            if (app is not BrowserLaunch || ct.IsCancellationRequested || !ticket.InputCurrent ||
                clock.ElapsedMilliseconds < ObservationMs)
                return unknown;
            if (arrived) return new(Outcome.Unverified,$"{app.Name} 窗口尚未就绪，请检查后再继续。");
            if (sawWindow) return new(Outcome.Unverified,$"{app.Name} 未到前台，请从任务栏切换。");
            return new(Outcome.Unverified,$"尚未看到 {app.Name} 窗口，不会重复启动。");
        }
    }

    // After a unique app request, Chromium may finish loading a tab as its
    // window comes forward. The tab title did not select that app. A window
    // picked by caption or from a list must still match every original field.
    internal static bool SameActivation(WindowChoice expected, WindowChoice observed, bool browserByName) =>
        observed == expected || browserByName && observed == (expected with { Title = observed.Title });

    internal static Applied Activate(WindowChoice choice, nint foreground, DesktopDispatch.Ticket ticket,
        string? uniqueRequest = null, VoiceSource? source = null, IAppLaunch? application = null,
        bool switchOnly = false)
    {
        var ct = ticket.Token;
        ct.ThrowIfCancellationRequested();
        bool OwnsFocus() => ticket.InputCurrent && Focused(foreground,source);
        // A second matching window may have appeared during the preview.
        bool StillSelected() => uniqueRequest == null ? source == null && CurrentDesktop(ct).Contains(choice.Handle) :
            Find(uniqueRequest,ct,switchOnly && application is BrowserLaunch ? null : application)
                is [var only] && only == choice;
        WindowChoice? ReadSelected() => Read(choice.Handle,
            switchOnly && choice.Title.Length==0 && application==null ? choice.App : null,application);
        if (!OwnsFocus() || application != null && (!application.IsCurrent(ct) || !application.Matches(choice.Handle)) ||
            !StillSelected() || ReadSelected() != choice || !OwnsFocus())
            throw new InvalidOperationException("窗口或前台已变化，请重新选择。");

        ticket.Claim();
        var clock = Stopwatch.StartNew();
        var restored = choice with { Minimized = false };
        var unknown = new Applied(Outcome.Unverified, "未能确认窗口已到前台，请核对当前应用。");
        bool InTime() => !ct.IsCancellationRequested && clock.ElapsedMilliseconds < 1000;
        bool Pause() => InTime() && !ct.WaitHandle.WaitOne(Math.Clamp(1000 - (int)clock.ElapsedMilliseconds, 0, 20));

        // Restore without activating. There is at most one focus request, and
        // no retry or redirection to a different HWND if Windows refuses it.
        if (ReadSelected() != choice || !OwnsFocus() || !InTime()) return unknown;
        if (choice.Minimized)
        {
            if (!ShowWindowAsync(choice.Handle, ShowNoActivate)) return unknown;
            while (IsIconic(choice.Handle))
                if (!OwnsFocus() || !Pause()) return unknown;
            if (ReadSelected() != restored || !OwnsFocus()) return unknown;
        }
        if (!InTime() || !ticket.InputCurrent) return unknown;
        bool browserByName = application is BrowserLaunch && uniqueRequest != null &&
            InstantCommand.BrowserAlias(uniqueRequest) != null;
        // The foreground response and the target becoming interactive are
        // separate events. Observe the change without issuing another request.
        bool requested = choice.Handle == foreground || SetForegroundWindow(choice.Handle);
        bool arrived = false;
        long? readyAt = null;
        bool Current() => InTime() && ticket.InputCurrent && (source == null || LastInputTick() == source.Tick)
            && DesktopScreen.CanInteract();
        do
        {
            if (!Current()) return unknown;
            var current = GetForegroundWindow();
            if (current == choice.Handle)
            {
                arrived = true;
                bool available = InputSurface.Available(current, out var popup);
                if (popup || !IsWindowEnabled(current)) return unknown;
                var observed = ReadSelected();
                if (observed != null && !SameActivation(restored, observed, browserByName)) return unknown;
                if (GetForegroundWindow() != current || !Current()) return unknown;
                if (available && observed != null)
                {
                    readyAt ??= clock.ElapsedMilliseconds;
                    if (clock.ElapsedMilliseconds - readyAt.Value >= 30)
                        return new Applied(Outcome.Done, "已切换窗口。");
                }
                else readyAt = null;
            }
            else if (arrived || current != 0 && current != foreground) return unknown;
            else if (!requested && current == foreground && clock.ElapsedMilliseconds >= 100 && OwnsFocus())
                return new Applied(Outcome.Unverified, "Windows 未切换窗口，请从任务栏手动切换。");
        } while (Pause());
        return unknown;
    }
}
