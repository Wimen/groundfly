using System.Diagnostics;
using System.Text.Json;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal static class BrowserLaunchTests
{
    // Edge can become foreground before the first tab has a final title.
    // Observe one full screen interval on the same surface before simulating
    // the next request. Never retry an instruction rejected by CheckEvidence.
    internal static async Task WaitForEdgeAsync(DesktopBar bar, DesktopTarget browser, IsolatedEdge edge,
        Task session, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        (int? Title, ControlScope Scope)? previous = null;
        long since = 0, sampled = 0;
        while (clock.ElapsedMilliseconds < 6000)
        {
            ct.ThrowIfCancellationRequested();
            if (session.IsCompleted) { await session; throw new InvalidOperationException("Voice session ended early"); }
            if (bar.CurrentTarget != browser || !edge.Owns(browser.Handle) || GetForegroundWindow() != browser.Handle)
                throw new InvalidOperationException("Isolated Edge lost foreground");
            var sample = (Title:WindowCatalog.TitleStamp(browser), Scope:ControlScope.Read(browser));
            long now = clock.ElapsedMilliseconds;
            // A stalled dispatcher is not evidence that the window was stable.
            if (previous is not { } last || last != sample || now - sampled > 250) since = now;
            previous = sample;
            sampled = now;
            if (sample.Title != null && now - since >= 1250 && bar.CurrentViewSent && !bar.CanSkip) return;
            await Task.Delay(80,ct);
        }
        throw new TimeoutException("Edge title, geometry or desktop feed did not settle");
    }

    internal static async Task NewTab()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly")
            throw new InvalidOperationException("Requires the disposable Windows validation host");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct=stop.Token;
        foreach (var page in new[]{"edge://newtab/","chrome://new-tab-page/"})
            if (!BrowserControls.NativeNewTabUrl(page)) throw new InvalidOperationException("Native page rejected");
        foreach (var page in new[]{"https://example.org/","about:blank","edge://newtab/settings","edge://newtab/?x","chrome-extension://id/"})
            if (BrowserControls.NativeNewTabUrl(page)) throw new InvalidOperationException("Non-native page accepted");
        if (!BrowserControls.EdgeStartPage("https://ntp.msn.com/edge/ntp?locale=abcd") ||
            new[]{"https://ntp.msn.com.example.org/edge/ntp","https://example.org@ntp.msn.com/edge/ntp",
                "http://ntp.msn.com/edge/ntp","https://ntp.msn.com/account"}.Any(BrowserControls.EdgeStartPage))
            throw new InvalidOperationException("Invalid native new-tab host");
        await using var edge=new IsolatedEdge(observe:true);
        var app=BrowserLaunch.Resolve("edge",ct) ?? throw new InvalidOperationException();
        app.Open();
        nint current;
        do
        {
            await Task.Delay(100,ct);
            current=GetForegroundWindow();
        } while (!edge.Owns(current) || !app.Matches(current));
        var browser=DesktopTarget.ForDesktop(current);
        await Task.Delay(1400,ct);
        var dispatch=new DesktopDispatch();
        var result=await dispatch.RunAsync(ticket=>BrowserControls.NewTab(browser,ticket),ct);
        var root=AutomationElement.FromHandle(current);
        foreach (AutomationElement control in root.FindAll(TreeScope.Descendants,new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit))))
        {
            var type=control.Current.ControlType.ProgrammaticName;
            var v=control.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
            var category=v==null ? "absent" : v=="" ? "empty" : BrowserControls.NativeNewTabUrl(v) ? "native" :
                v=="about:blank" ? "blank" : v.StartsWith("edge://") ? "internal" : BrowserControls.EdgeStartPage(v) ? "msn-start" :
                Uri.TryCreate(v,UriKind.Absolute,out var url) ? url.Host switch {
                    "ntp.msn.com" => "msn", "www.msn.com" => "msn-home", "www.bing.com" => "bing",_=>"foreign" } : "other";
            var selected=control.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) as bool?;
            Console.WriteLine($"TAB / {type} selected {selected} value {category} offscreen {control.Current.IsOffscreen} " +
                $"browser {control.Current.ProcessId==browser.Pid} focused {control.Current.HasKeyboardFocus}");
        }
        if (result.Outcome!=Outcome.Done || result.GestureTick==null || Native.LastInputTick()!=result.GestureTick ||
            !edge.Owns(current) || GetForegroundWindow()!=current)
            throw new InvalidOperationException($"New tab outcome {result.Outcome}. {result.Message}");
        Console.WriteLine("PASS / same Edge window, original page retained and one native new tab selected");
    }

    internal static async Task Run()
    {
        var first = new WindowChoice((nint)1,42,1234,"msedge","",false);
        var ready = first with { Title = "Ready" };
        bool CanRaise(WindowChoice[] windows, uint? tick = 8) =>
            WindowCatalog.Opening.CanRaise((42,1234),first,windows,8,tick);
        if (!CanRaise([ready]) || CanRaise([]) || CanRaise([ready,first]) ||
            CanRaise([ready],9) || CanRaise([ready],null) ||
            WindowCatalog.Opening.CanRaise((42,1234),first,[ready],null,null) ||
            WindowCatalog.Opening.CanRaise((41,1234),first,[ready],8,8) ||
            WindowCatalog.Opening.CanRaise((42,4567),first,[ready],8,8) ||
            CanRaise([ready with { Handle = (nint)2 }]) || CanRaise([ready with { Minimized = true }]) ||
            CanRaise([ready with { Pid = 43 }]) || CanRaise([ready with { ProcessStart = 1235 }]))
            throw new InvalidOperationException("Browser foreground recovery lost identity, uniqueness or user input");
        if (BrowserLaunch.Resolve("cmd.exe",CancellationToken.None) != null ||
            BrowserLaunch.Resolve("https://example.com",CancellationToken.None) != null)
            throw new InvalidOperationException("A browser choice escaped the fixed aliases");
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Console.WriteLine("SKIP / app launches require the isolated Windows validation desktop");
            return;
        }
        try { await DesktopFollowTests.OpenApps(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL / app launch: {ex.GetType().Name} at {DesktopFollowTests.OpenStage}");
            throw;
        }
    }
}

internal static partial class DesktopFollowTests
{
    internal static string OpenStage { get; private set; } = "setup";

    // Reuse the offline voice wire to drive the same full desktop share
    // over real foreground changes. No local microphone or account needed.
    internal static async Task OpenApps()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = stop.Token;
        if (WindowCatalog.Find("记事本",ct).Length != 0)
            throw new InvalidOperationException("Expected a desktop without other Notepad windows");
        await using var edge = new IsolatedEdge();
        Process? note = null;
        var bar = new DesktopBar(DesktopTarget.ForDesktop(0));
        var approvals = 0;
        int claims = 0;
        bar.DispatchStarted += _ => Interlocked.Increment(ref claims);
        bar.StepFailed += failure =>
        {
            var code = failure.GetType().Name == "StaleView" ? failure.Message : failure.GetType().Name;
            Console.Error.WriteLine($"Launch check: {OpenStage} reason={code} site={failure.TargetSite?.Name} " +
                $"focus={bar.FocusOwner()} active={bar.IsActive} view={bar.CurrentViewSent}");
        };
        void Launched(int pid) => note = Process.GetProcessById(pid);
        InstalledApps.Started += Launched;
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(200,ct);
            await FocusTestBar(bar);
            OpenStage = "local launch preview";
            bar.Command.Text = "从桌面打开 Edge";
            await bar.PreviewAsync();
            if (!bar.CurrentTarget.Background || !bar.Ready || edge.Started ||
                bar.CurrentMatch is not { Application.Name:"Edge", Destination:null } ||
                bar.CurrentCommand?.Action != DesktopAction.OpenApp) throw new InvalidOperationException();
            bar.Command.Text = "";
            if (bar.Ready || edge.Started) throw new InvalidOperationException();
            OpenStage = "guide and switch";
            var open = new DesktopPlan([new(DesktopAction.OpenApp,"edge")]);
            var existing = new DesktopPlan([new(DesktopAction.Switch,"Edge")]);
            if (await bar.ExecutePlanAsync(open,true,ct,guidance:true) != Outcome.Rejected ||
                await bar.ExecutePlanAsync(existing,true,ct) != Outcome.Rejected ||
                bar.Ready || claims != 0 || edge.Started)
                throw new InvalidOperationException("A switch or guide launched an application");
            Console.WriteLine("PASS / typed app preview, withdrawal, guidance and switch-only requests left Edge closed");

            OpenStage = "desktop stream";
            if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException();
            var frame = await Task.Run(DesktopScreen.Capture,ct);
            var replay = new Replay();
            var wire = new SessionWire(replay,_=>{});
            var previews = new List<DesktopMatch>();
            int starts = 0;
            bar.IntentChanged += e => { if (e.Stage==IntentStage.Begin) starts++; };
            var session = bar.RunDesktopSessionAsync(wire,replay.Audio(),frame,true,ct,previews.Add,receipt =>
            {
                if (receipt.Outcome != Outcome.Unverified) return;
                var reason = receipt.Message.StartsWith("尚未看到",StringComparison.Ordinal) ? "no-window" :
                    receipt.Message.Contains("未到前台",StringComparison.Ordinal) ? "background" :
                    receipt.Message.Contains("窗口尚未就绪",StringComparison.Ordinal) ? "not-ready" :
                    receipt.Message.Contains("任务栏",StringComparison.Ordinal) ? "refused" :
                    receipt.Message.Contains("到前台",StringComparison.Ordinal) ? "unstable" : "interrupted";
                Console.Error.WriteLine($"Launch unverified phase={reason} started={edge.Started} " +
                    $"edge-in-front={edge.Owns(GetForegroundWindow())}");
            });

            async Task Wait(Func<bool> state)
            {
                while (!state())
                {
                    if (session.IsCompleted) { await session; throw new InvalidOperationException(); }
                    await Task.Delay(16,ct);
                }
            }
            async Task Step(int index, string action, string value, bool skip = false)
            {
                OpenStage = $"{index} fresh frame";
                await Wait(()=>bar.CurrentViewSent && !bar.CanSkip);
                replay.BeginDrawing(index);
                await Wait(()=>starts==index+1);
                OpenStage = $"{index} preview";
                replay.FinishDrawing(index,JsonSerializer.Serialize(new { action,value }));
                await Wait(()=>previews.Count==index+1 || wire.Receipts>index);
                if (previews.Count != index+1 || previews[index].Evidence == null) throw new InvalidOperationException();
                if (skip) bar.CancelLivePlan();
                else if (bar.Ready)
                {
                    approvals++;
                    await FocusTestBar(bar);
                    await bar.ConfirmAsync();
                }
                OpenStage = $"{index} receipt";
                await Wait(()=>wire.Receipts==index+1);
                var outcome = wire.Outcomes[index];
                Console.WriteLine($"App request {index} {action} outcome={outcome} claims={claims} approvals={approvals}");
                if (outcome != (skip ? "Stopped" : "Done") || claims != index)
                {
                    Console.Error.WriteLine($"Launch receipt: focus={bar.FocusOwner()} active={bar.IsActive} " +
                        $"view={bar.CurrentViewSent} started={edge.Started}");
                    throw new InvalidOperationException();
                }
            }
            try
            {
                await Step(0,"open_app","edge",skip:true);
                if (edge.Started || !bar.CurrentTarget.Background) throw new InvalidOperationException();
                await Step(1,"open_app","edge");
                var browser = bar.CurrentTarget;
                OpenStage = "Edge identity";
                if (!edge.Owns(browser.Handle) || GetForegroundWindow()!=browser.Handle ||
                    !BrowserWindow.IsBrowser(browser) || previews[1].Destination!=null) throw new InvalidOperationException();
                OpenStage = "Edge settling";
                await BrowserLaunchTests.WaitForEdgeAsync(bar,browser,edge,session,ct);
                foreach (var alias in new[]{"浏览器","browser","default","Edge","Microsoft Edge","msedge"})
                {
                    var (matches,identity)=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,alias),ct);
                    if (matches is not [var match] || match.Handle!=browser.Handle ||
                        identity is not BrowserLaunch || !identity.Matches(browser.Handle))
                        throw new InvalidOperationException("Browser switch lost the original Edge window");
                }
                var missing=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,"Microsoft Notepad"),ct);
                if (missing.Windows.Length!=0 || missing.App!=null)
                    throw new InvalidOperationException("Missing window provided a launch target");
                await Step(2,"open_app","记事本");
                var editor = bar.CurrentTarget;
                OpenStage = "Notepad identity";
                if (note is not { HasExited:false } launched || launched.Id != editor.Pid ||
                    GetForegroundWindow()!=editor.Handle || WindowCatalog.Find("记事本",ct) is not [var only] ||
                    only.Handle!=editor.Handle || launched.StartTime.ToFileTimeUtc()!=only.ProcessStart ||
                    previews[2].Destination!=null) throw new InvalidOperationException();
                foreach (var alias in new[]{"记事本","Windows 记事本","Microsoft Notepad","notepad"})
                {
                    var (matches,identity)=DesktopBar.ResolveSwitch(new(DesktopAction.Switch,alias),ct);
                    if (matches is not [var editorMatch] || editorMatch!=only || identity?.Matches(editor.Handle)!=true)
                        throw new InvalidOperationException("App alias selected a different editor");
                }
                if (await Task.Run(()=>Read(editor),ct)!="")
                    throw new InvalidOperationException();
                await Step(3,"type","开局记录");
                OpenStage = "Notepad readback";
                if (await Task.Run(()=>Read(editor),ct)!="开局记录") throw new InvalidOperationException();
                await Step(4,"open_app","edge");
                OpenStage = "reuse";
                if (bar.CurrentTarget.Handle!=browser.Handle || GetForegroundWindow()!=browser.Handle ||
                    previews[4].Destination?.Handle!=browser.Handle || !edge.Owns(browser.Handle) ||
                    await Task.Run(()=>Read(editor),ct)!="开局记录") throw new InvalidOperationException();
                Console.WriteLine("PASS / F8 blocked launch, desktop opened Edge, opened Notepad, wrote and verified text and reused Edge");

                OpenStage = "independent launch guard";
                var independent = previews[2] with { RequireUniqueDestination=true };
                if (!DesktopBar.IndependentLaunch(independent) ||
                    DesktopBar.IndependentLaunch(independent with { Application=null }) ||
                    DesktopBar.IndependentLaunch(independent with { RequireUniqueDestination=false }) ||
                    DesktopBar.IndependentLaunch(independent with { Command=new(DesktopAction.Switch,"记事本") }) ||
                    DesktopBar.IndependentLaunch(independent with { Command=new(DesktopAction.OpenApp,"记事本",Point:new(1,2)) }) ||
                    DesktopBar.IndependentLaunch(previews[3]))
                    throw new InvalidOperationException("Launch exception reached a page-dependent gesture");
                OpenStage = "movement before launch preview";
                await Wait(()=>bar.CurrentViewSent && !bar.CanSkip);
                replay.BeginDrawing(5);
                await Wait(()=>starts==6);
                var input=LastInputTick();
                FloatingTests.MoveDuringSpeech(browser);
                await Wait(()=>input!=LastInputTick());
                replay.FinishDrawing(5,"""{"action":"open_app","value":"记事本"}""");
                await Wait(()=>bar.Ready || wire.Receipts>5);
                if (!bar.Ready || previews.Count!=6 || previews[5].RequireUniqueDestination || claims!=4)
                    throw new InvalidOperationException("Movement must keep the choice without launching");
                bar.CancelLivePlan();
                await Wait(()=>wire.Receipts==6);
                if (wire.Outcomes[5]!="Stopped" || claims!=4 || GetForegroundWindow()!=browser.Handle)
                    throw new InvalidOperationException("A withdrawn approval switched windows");
                Console.WriteLine("PASS / moving before the launch preview offered a cancellable choice without stealing focus");
            }
            finally
            {
                stop.Cancel();
                try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        finally
        {
            InstalledApps.Started -= Launched;
            if (bar.IsVisible) bar.Close();
            using (note)
            {
                if (note is { HasExited:false })
                {
                    note.Kill();
                    await note.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
        }
    }
}
