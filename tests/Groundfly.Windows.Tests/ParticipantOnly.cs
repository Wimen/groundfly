using System.Diagnostics;
using System.IO;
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
        }
        finally
        {
            if(Directory.Exists("handoff")) File.Open("handoff/stop",FileMode.CreateNew).Dispose();
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
            catch(TimeoutException) { p.Kill(entireProcessTree:true); }
        }
        return p.HasExited && p.ExitCode==0 ? 0 : 1;
    }
}
