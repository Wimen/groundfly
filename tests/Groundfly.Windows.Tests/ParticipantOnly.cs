using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using Groundfly.Windows;
using Groundfly.Core;
using static Groundfly.Windows.Native;

internal sealed partial class RtcAcceptance
{
    internal static async Task<int> ParticipantOnly()
    {
        Require(OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
            Env("GITHUB_ACTIONS")=="true" && Env("GITHUB_REPOSITORY")=="Wimen/groundfly" &&
            Env("RUNNER_ENVIRONMENT")=="github-hosted" && Env("RUNNER_OS")=="Windows" &&
            Env("GITHUB_WORKFLOW")=="Native WebRTC voice check" && Env("GITHUB_EVENT_NAME")=="workflow_dispatch" &&
            Env("GITHUB_REF")=="refs/heads/test/web-trial" && Env("GITHUB_RUN_ATTEMPT")=="1" &&
            Env("GROUNDFLY_WEB_APPROVED")=="1" && Env("DASHSCOPE_API_KEY")==null &&
            Env("DASHSCOPE_BASE_URL")==null && Env("MOSS_API_KEY")==null && !Directory.Exists("handoff"));
        foreach (string name in Environment.GetEnvironmentVariables().Keys)
            if (!Allowed.Contains(name)) Environment.SetEnvironmentVariable(name,null);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(97));
        var ct=stop.Token;
        await using var edge=new IsolatedEdge(observe:true);
        var target=await BrowserResultFixture.Launch(edge,ct);
        Require(await Task.Run(()=>BrowserSearch.IsReady(target,ct),ct));
        var control=new TaskIntervention();
        var dispatch=new DesktopDispatch();
        int searches=0;
        BrowserSearch.FixtureAllowsSearch=words=>words=="五子棋" && ++searches==1;
        BrowserSearch.FixtureAllowsDestination=_=>false;
        var permit=new BrowserSearch.InputPermit(control,control.Revision,dispatch,dispatch.ScreenRevision);
        var outcome=await dispatch.RunAsync(t=>BrowserSearch.Search(target,"五子棋",t,permit),ct,
                expectedRevision:permit.ObservedScreen);
        Require(outcome.Outcome==Outcome.Done && searches==1);
        await Task.Delay(2950,ct);
        Require(edge.Owns(target.Handle) && GetForegroundWindow()==target.Handle);
        var state=new TaskBrowser("五子棋");
        var view=CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct);
        Require(outcome.SearchStamp!=null);
        state.Complete(new(DesktopAction.WebSearch,"五子棋"),view.Frame!.Scope!.Value,outcome.SearchStamp);
        await state.ReadAsync(view,ct);
        Console.WriteLine($"search_before_user rows={state.Titles?.Length} active={state.ReadingResults} bound={state.BoundPage}");
        int port=await edge.ObserverPortAsync(ct);
        var info=new ProcessStartInfo("python") { UseShellExecute=false, CreateNoWindow=true };
        foreach(var value in new[] { "-B","tests/browser/user_handoff.py",port.ToString(),
            target.Pid.ToString(),target.Handle.ToString() }) info.ArgumentList.Add(value);
        using var p=Process.Start(info) ?? throw new InvalidOperationException();
        try
        {
            while(!p.HasExited && !File.Exists("handoff/ready") && !File.Exists("handoff/failed")) await Task.Delay(90,ct);
            if(p.HasExited || File.Exists("handoff/failed") || !await Task.Run(()=>IsBoard(target),ct)) return 1;
            Console.WriteLine("PASS / participant chose a real search result and prepared a board without a move");
            await Task.Delay(2700,ct);
            Require(edge.Owns(target.Handle) && GetForegroundWindow()==target.Handle);
            for(int n=0;n<2;n++)
            {
                var sample=CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct);
                var scope=sample.Frame!.Scope!.Value;
                var result=await Task.Run(()=>BrowserSearch.Inspect(target,ct,"五子棋",outcome.SearchStamp),ct);
                var check=await Task.Run(()=>BrowserSearch.CheckLanding(target,scope,sample.Tick,ct),ct);
                var delay=Stopwatch.StartNew();
                state.Resume(null);
                await state.ReadAsync(sample,ct);
                state.Recheck(sample);
                Console.WriteLine($"resume sample={n} duration_ms={delay.ElapsedMilliseconds} scope_equal={scope==view.Frame!.Scope} tick={sample.Tick!=null} left={result.Left} found={result.Found!=null} blocked={result.Interruption!=null} pending={check!=null} reading={state.ReadingResults} bound={state.BoundPage}");
                await Task.Run(()=>InspectOuter(target),ct);
                if(!state.ReadingResults) break;
            }
            Require(!state.ReadingResults && !state.BoundPage && !state.Reordered());
            Console.WriteLine("PASS / an explicit handback retires the old browser search");
        }
        finally
        {
            if(Directory.Exists("handoff")) File.Open("handoff/stop",FileMode.CreateNew).Dispose();
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
            catch(TimeoutException) { p.Kill(entireProcessTree:true); }
        }
        return p.HasExited && p.ExitCode==0 ? 0 : 1;
    }

    static void InspectOuter(DesktopTarget target)
    {
        var root=AutomationElement.FromHandle(target.Handle);
        foreach(var (kind,prop,val) in new[]{(ControlType.TabItem,SelectionItemPattern.IsSelectedProperty,true),
            (ControlType.Document,AutomationElement.IsOffscreenProperty,false)})
        {
            var matches=root.FindAll(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,kind),
                new PropertyCondition(prop,val)));
            Console.WriteLine($"targets role={kind.ProgrammaticName} count={matches.Count}");
            if(kind==ControlType.Document)
            {
                var scope=ControlScope.Read(target);
                var valid=ChromiumAccessibility.RendererFor(scope,out var active);
                var point=new System.Windows.Point(scope.Client.Left+scope.Client.Width/2,scope.Client.Top+scope.Client.Height/2);
                var leaf=AutomationElement.FromPoint(point);
                AutomationElement? hit=null;
                while(leaf!=null && !Automation.Compare(root,leaf))
                {
                    if(leaf.Current.ControlType==ControlType.Document) hit=leaf;
                    leaf=TreeWalker.RawViewWalker.GetParent(leaf);
                }
                var ids=new HashSet<string>();
                Console.WriteLine($"target renderer={valid && active!=0} atPoint={hit!=null} ownroot={leaf!=null}");
                foreach(AutomationElement d in matches.Cast<AutomationElement>().Take(6))
                {
                    var parent=TreeWalker.RawViewWalker.GetParent(d);
                    var window=parent?.Current.NativeWindowHandle??0;
                    var ok=d.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is "https://playgomokuonline.com/zh-hans/play/";
                    bool unique=ids.Add(string.Join('.',d.GetRuntimeId()));
                    bool current=hit!=null && Automation.Compare(d,hit);
                    var retired=window!=0 && ChromiumAccessibility.RetiredRenderer(scope,window);
                    Console.WriteLine($"target doc unique={unique} bound={ok} current={current} enabled={parent?.Current.IsEnabled} retired={retired} same={window==active} clipped={parent?.Current.IsOffscreen} native={window!=0}");
                }
            }
            foreach(AutomationElement item in matches.Cast<AutomationElement>().Take(5))
            {
                var info=item.Current;
                var node=item;
                int depth=0;
                string status="deep";
                for(;depth<32;depth++)
                {
                    var next=TreeWalker.RawViewWalker.GetParent(node);
                    if(next==null) { status="none"; break; }
                    if(next.Current.ControlType==ControlType.Document) { status="inside"; break; }
                    if(Automation.Compare(root,next)) { status="outer"; break; }
                    node=next;
                }
                Console.WriteLine($"target active={!info.IsOffscreen} same_pid={info.ProcessId==target.Pid} enabled={info.IsEnabled} level={depth} parent={status} width={(int)info.BoundingRectangle.Width} height={(int)info.BoundingRectangle.Height}");
            }
        }
    }
}
