using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal sealed partial class RtcAcceptance
{
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")] static extern nint GetWindow(nint handle, uint cmd);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint handle,uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint handle,uint attribute,out uint value,uint size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint handle,StringBuilder title,int capacity);

    static string AppFlags(IAppLaunch expected,long start,CancellationToken ct)
    {
        var h=GetForegroundWindow();
        if(h==0 || !expected.Matches(h) || GetWindowThreadProcessId(h,out int pid)==0)
            return $"foreground=False other_visible={h!=0 && IsWindowVisible(h)}";
        using var proc=Process.GetProcessById(pid);
        var windows=WindowCatalog.Find(expected.Name,ct,expected);
        bool surface=InputSurface.Available(h,out bool popup);
        var flags=GetStyle(h,-20);
        int attr=DwmGetWindowAttribute(h,14,out uint cloak,sizeof(uint));
        var caption=new StringBuilder(514);
        int count=GetWindowText(h,caption,caption.Capacity);
        var label=caption.ToString();
        bool unsafeText=label.Any(c=>char.IsControl(c) || c is >= '\u2028' and <= '\u202e' or >= '\u2066' and <= '\u2069');
        bool firstRun=new[]{"welcome","first run","first-run","get started","set up","sign in","setup","欢迎","首次","登录"}
            .Any(token=>label.Contains(token,StringComparison.OrdinalIgnoreCase));
        return $"foreground=True new_process={proc.StartTime.ToFileTimeUtc()>=start} root={GetAncestor(h,2)==h} "+
            $"visible={IsWindowVisible(h)} enabled={IsWindowEnabled(h)} iconic={IsIconic(h)} tool={(flags&0x80)!=0} "+
            $"no_activate={(flags&0x08000000)!=0} dwm={attr==0} cloaked={cloak!=0} owned={GetWindow(h,4)!=0} "+
            $"surface={surface} popup={popup} no_caption={count==0} too_long={count>512} "+
            $"blank_caption={string.IsNullOrWhiteSpace(label)} unsafe_caption={unsafeText} onboarding_hint={firstRun} "+
            $"same_foreground={h==GetForegroundWindow()} catalog={windows.Length} catalog_front={windows.Any(w=>w.Handle==h)}";
    }

    // Run only in an explicitly selected offline job on a disposable Windows
    // image. No model, microphone, screen capture, profile hooks or user input.
    internal static int EdgeOnly()
    {
        var probe=new RtcAcceptance();
        try
        {
            Require(OperatingSystem.IsWindows() && Environment.Is64BitProcess && Env("GITHUB_ACTIONS")=="true" &&
                Env("GITHUB_REPOSITORY")=="Wimen/groundfly" && Env("RUNNER_ENVIRONMENT")=="github-hosted" &&
                Env("RUNNER_OS")=="Windows" && Env("GITHUB_WORKFLOW")=="Native WebRTC voice check" &&
                Env("GITHUB_REF")=="refs/heads/test/rtc-publication" && Env("GITHUB_RUN_ATTEMPT")=="1" &&
                Env("GITHUB_EVENT_NAME")=="workflow_dispatch" && Env("GROUNDFLY_EDGE_ONLY")=="1" &&
                Env("DASHSCOPE_API_KEY")==null && Env("DASHSCOPE_BASE_URL")==null && Env("MOSS_API_KEY")==null);
            foreach(string name in Environment.GetEnvironmentVariables().Keys)
                if(!Allowed.Contains(name)) Environment.SetEnvironmentVariable(name,null);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Startup+=async (_,_)=>{
                int result=1;
                try
                {
                    await probe.DiagnoseEdge();
                    result=0;
                }
                catch(Exception ex) { probe.Failure(ex); }
                finally { app.Shutdown(result); }
            };
            return app.Run();
        }
        catch(Exception ex) { probe.Failure(ex); return 1; }
    }

    async Task DiagnoseEdge()
    {
        Stage("offline-edge-launch");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var ct=limit.Token;
        var edge=BrowserLaunch.Resolve("default",ct) ?? throw new InvalidOperationException();
        Require(edge.Name=="Edge" && BrowserLaunch.FixtureStart==null && DesktopScreen.CanInteract() &&
            WindowCatalog.Find(edge.Name,ct,edge).Length==0);
        // Query the same resolver that receives a Switch proposal. A missing
        // target must yield no launch capability, including for the default
        // browser. This path never submits a synthetic plan to a live model.
        string[] aliases=["浏览器","browser","Edge","msedge","Microsoft Edge"];
        Stage("offline-empty-switch");
        foreach(string alias in aliases)
        {
            var empty=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,alias),ct);
            Require(empty.Windows.Length==0 && empty.App==null);
        }
        Require(WindowCatalog.Find(edge.Name,ct,edge).Length==0 && attempts==0);
        Log("PASS five browser aliases with no windows, no launch offered");
        Stage("offline-edge-open");
        var owner=new Window { Title="Groundfly launch probe",Width=240,Height=110 };
        owner.Show();
        owner.Activate();
        await Task.Delay(450,ct);
        nint hwnd=new WindowInteropHelper(owner).Handle;
        Require(owner.IsActive && GetForegroundWindow()==hwnd);
        var dispatch=new DesktopDispatch();
        var opening=new WindowCatalog.Opening(edge);
        long start=DateTime.UtcNow.ToFileTimeUtc();
        var receipt=dispatch.RunAsync(ticket=>opening.Run(hwnd,ticket,null),ct,
            onClaim:()=>Interlocked.Increment(ref attempts));
        string? previous=null;
        long until=clock.ElapsedMilliseconds+9500;
        while(clock.ElapsedMilliseconds<until)
        {
            var state=AppFlags(edge,start,ct);
            if(state!=previous) Log(state);
            previous=state;
            await Task.Delay(110,ct);
        }
        var actual=await receipt;
        Log($"offline_result={actual.Outcome} claimed={attempts} verified={opening.Verified!=null} "+
            AppFlags(edge,start,ct));
        Require(attempts==1 && actual.Outcome==Outcome.Done && opening.Verified?.Handle==GetForegroundWindow());
        var opened=opening.Verified!;
        WindowChoice Identity(nint foreground)
        {
            var list=WindowCatalog.Find("default",ct,edge);
            Require(list is [var only] && !only.Minimized && only.Handle==opened.Handle &&
                only.Pid==opened.Pid && only.ProcessStart==opened.ProcessStart && only.ProcessStart>=start &&
                GetWindowThreadProcessId(only.Handle,out int pid)!=0 && pid==only.Pid &&
                edge.IsCurrent(ct) && edge.Matches(only.Handle) && InputSurface.Available(only.Handle));
            using var proc=Process.GetProcessById(opened.Pid);
            Require(!proc.HasExited && proc.StartTime.ToFileTimeUtc()==opened.ProcessStart &&
                proc.ProcessName.Equals("msedge",StringComparison.OrdinalIgnoreCase) &&
                GetForegroundWindow()==foreground);
            return list[0];
        }
        Stage("offline-edge-identity");
        Identity(opened.Handle);
        Log("PASS foreground Microsoft Edge matched a single newly started trusted browser window");
        // Model a new foreground application without creating any additional
        // browser, changing settings, sending input or dismissing first run.
        Stage("offline-return-to-owner");
        Require(owner.IsVisible && owner.Activate());
        await Task.Delay(420,ct);
        Require(owner.IsActive && GetForegroundWindow()==hwnd && InputSurface.Available(hwnd));
        var chosen=Identity(hwnd);
        Stage("offline-reuse-existing-edge");
        var reuse=await dispatch.RunAsync(ticket=>WindowCatalog.Activate(chosen,hwnd,ticket,"default",null,edge),
            ct,onClaim:()=>Interlocked.Increment(ref attempts));
        Log($"reuse_result={reuse.Outcome} claimed={attempts} "+AppFlags(edge,start,ct));
        Require(attempts==2 && reuse.Outcome==Outcome.Done);
        Identity(opened.Handle);
        await Task.Delay(850,ct);
        Identity(opened.Handle);
        Log("PASS same Edge HWND, PID, process creation time and trusted executable in the foreground");
        Stage("offline-browser-switch-aliases");
        Require(owner.IsVisible && owner.Activate());
        await Task.Delay(420,ct);
        Require(owner.IsActive && GetForegroundWindow()==hwnd && InputSurface.Available(hwnd));
        var retained=Identity(hwnd);
        // Capture no text. A titleless Edge is a useful first-run regression
        // but the same identity checks also apply on imaged PCs with captions.
        foreach(string alias in aliases)
        {
            var resolved=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,alias),ct);
            Log($"switch_alias={SwitchAlias(alias)} empty_caption={retained.Title.Length==0} "+
                $"candidates={resolved.Windows.Length} trusted_app={resolved.App is BrowserLaunch}");
            Require(resolved.App is BrowserLaunch { Name:"Edge" } app && app.IsCurrent(ct) &&
                app.Matches(opened.Handle) && resolved.Windows is [var single] && single==retained &&
                GetForegroundWindow()==hwnd);
        }
        foreach(string alias in new[]{"Chrome","Firefox"})
        {
            var absent=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,alias),ct);
            Require(absent.Windows.Length==0 && absent.App==null);
        }
        Stage("offline-browser-switch-execute");
        var selection=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,"浏览器"),ct);
        Require(selection.Windows is [var target] && target==retained && selection.App!=null);
        var switched=await dispatch.RunAsync(ticket=>WindowCatalog.Activate(selection.Windows[0],hwnd,ticket,
            "浏览器",null,selection.App),ct,onClaim:()=>Interlocked.Increment(ref attempts));
        Log($"alias_result={switched.Outcome} claimed={attempts} "+AppFlags(edge,start,ct));
        Require(attempts==3 && switched.Outcome==Outcome.Done);
        Identity(opened.Handle);
        await Task.Delay(850,ct);
        Identity(opened.Handle);
        Log("PASS Switch reused the original still-running browser via a trusted alias without opening another window");
    }
}
