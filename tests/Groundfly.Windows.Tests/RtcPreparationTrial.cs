using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Reflection;
using Groundfly.Core;
using Groundfly.Windows;

// Offline. No endpoint, provider client, speech capture, desktop capture,
// peer start/offer or signaling. Do not log paths, process ids or raw events.
internal sealed partial class RtcAcceptance
{
    internal static async Task<int> LocalPreparationOnly()
    {
        var probe=new RtcAcceptance();
        try
        {
            var mode = Env("GROUNDFLY_LOCAL_STAGE");
            Require(OperatingSystem.IsWindows() && Environment.Is64BitProcess && Env("GITHUB_ACTIONS")=="true" &&
                Env("GITHUB_REPOSITORY")=="Wimen/groundfly" && Env("RUNNER_ENVIRONMENT")=="github-hosted" &&
                Env("RUNNER_OS")=="Windows" && Env("GITHUB_WORKFLOW")=="Native WebRTC voice check" &&
                Env("GITHUB_REF")=="refs/heads/test/native-app-open" && Env("GITHUB_RUN_ATTEMPT")=="1" &&
                Env("GITHUB_EVENT_NAME")=="workflow_dispatch" && Env("GROUNDFLY_LOCAL_READY_ONLY")=="1" &&
                Env("DASHSCOPE_API_KEY")==null && Env("DASHSCOPE_BASE_URL")==null && Env("MOSS_API_KEY")==null);
            foreach(string key in Environment.GetEnvironmentVariables().Keys)
                if(!Allowed.Contains(key)) Environment.SetEnvironmentVariable(key,null);
            if(mode is "approved" or "profile-only" or "fresh") return probe.AppQuit(mode);
            if(mode=="local-offers") return await RtcHostTests.Run();
            Require(mode=="timing");
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(125));
            await probe.MeasureLocalOnly(limit.Token);
            return 0;
        }
        catch(Exception ex) { probe.Failure(ex); return 1; }
    }

    sealed record Usage(int Pid,long Private,long Working,long CpuMs);
    static List<Usage> Children()
    {
        List<Usage> all=[];
        foreach(var child in Process.GetProcessesByName("msedgewebview2"))
        using(child)
        {
            try { all.Add(new(child.Id,child.PrivateMemorySize64,child.WorkingSet64,(long)child.TotalProcessorTime.TotalMilliseconds)); }
            catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return all;
    }

    async Task MeasureLocalOnly(CancellationToken ct)
    {
        var original=Children().Select(x=>x.Pid).ToHashSet();
        var profiles=Directory.GetDirectories(Path.GetTempPath(),"groundfly-peer-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Usage> Extra()=>Children().Where(x=>!original.Contains(x.Pid)).ToList();
        int Profiles()=>Directory.GetDirectories(Path.GetTempPath(),"groundfly-peer-*").Count(x=>!profiles.Contains(x));
        static async Task Ready(RtcHost host,CancellationToken token)
        {
            using var packet=JsonDocument.Parse(await host.ReceiveAsync(token));
            Require(packet.RootElement.GetProperty("type").ValueEquals("ready") && packet.RootElement.EnumerateObject().Count()==1);
        }
        async Task VerifyCleanup(string label,long start)
        {
            long limit=clock.ElapsedMilliseconds+7500;
            while(clock.ElapsedMilliseconds<limit && (Profiles()!=0 || Extra().Count!=0)) await Task.Delay(150,ct);
            Log($"cleanup={label} elapsed_ms={clock.ElapsedMilliseconds-start} profiles={Profiles()} webview_processes={Extra().Count}");
            Require(Profiles()==0 && Extra().Count==0);
        }
        async Task Idle(RtcHost host)
        {
            await Task.Delay(850,ct);
            var before=Extra();
            var start=clock.ElapsedMilliseconds;
            using var quiet=CancellationTokenSource.CreateLinkedTokenSource(ct);
            quiet.CancelAfter(TimeSpan.FromSeconds(3));
            try { await host.ReceiveAsync(quiet.Token); throw new InvalidOperationException(); }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested && quiet.IsCancellationRequested) {}
            var after=Extra();
            var cpu=after.Sum(x=>Math.Max(0,x.CpuMs-(before.FirstOrDefault(y=>y.Pid==x.Pid)?.CpuMs ?? 0)));
            Log($"idle_ms={clock.ElapsedMilliseconds-start} cpu_ms={cpu} children={after.Count} private_mib={after.Sum(x=>x.Private)/1048576} "+
                $"working_sets_mib={after.Sum(x=>x.Working)/1048576} profiles={Profiles()} no_extra_message=True");
            Require(Profiles()==1 && after.Count>0);
        }
        Stage("environment-guard");
        foreach(string name in new[]{"DASHSCOPE_API_KEY","MOSS_API_KEY"})
        {
            Environment.SetEnvironmentVariable(name,"local-marker");
            try { Require(!await new RtcPreparation().Prepare(false)); }
            finally { Environment.SetEnvironmentVariable(name,null); }
        }
        Require(Extra().Count==0 && Profiles()==0);
        Stage("prepare-before-first-use");
        var preparation=new RtcPreparation();
        long before=Process.GetCurrentProcess().PrivateMemorySize64;
        long begin=clock.ElapsedMilliseconds;
        var ready=preparation.Prepare(false);
        Require(ReferenceEquals(ready,preparation.Prepare(false)));
        Require(await ready.WaitAsync(ct));
        Log($"local_preroll_ready_ms={clock.ElapsedMilliseconds-begin} profiles={Profiles()}");
        for(int i=0;i<8;i++) { await CheckSockets(Extra()); await Task.Delay(320,ct); }
        Log($"unclaimed_profiles={Profiles()} webviews={Extra().Count} driver_private_delta_mib={(Process.GetCurrentProcess().PrivateMemorySize64-before)/1048576}");
        long claim=clock.ElapsedMilliseconds;
        var claimed=await preparation.TakeAsync(false,ct);
        await using(claimed)
        {
            await Ready(claimed,ct);
            Log($"claimed_ready_ms={clock.ElapsedMilliseconds-claim} profiles={Profiles()}");
            Require(Profiles()==1);
            await Idle(claimed);
            await preparation.StopAsync(closing:true);
            Require(claimed.Matches(false) && !await preparation.Prepare(false));
            begin=clock.ElapsedMilliseconds;
        }
        await VerifyCleanup("prepared-claimed",begin);

        Stage("early-close");
        var early=new RtcPreparation();
        var opening=early.Prepare(false);
        await Task.Delay(100,ct);
        begin=clock.ElapsedMilliseconds;
        await early.StopAsync(closing:true).WaitAsync(ct);
        Require(opening.IsCompleted && !await early.Prepare(false));
        await VerifyCleanup("early-close",begin);

        Stage("idle-expiration");
        var expired=new RtcPreparation(2600);
        var warming=expired.Prepare(false);
        Require(await warming.WaitAsync(ct));
        await Task.Delay(2750,ct);
        begin=clock.ElapsedMilliseconds;
        await expired.StopAsync(closing:true).WaitAsync(ct);
        await VerifyCleanup("idle-expiration",begin);

        Stage("cancel-before-claim");
        var canceled=new RtcPreparation();
        Require(await canceled.Prepare(false).WaitAsync(ct));
        begin=clock.ElapsedMilliseconds;
        try { await canceled.TakeAsync(false,new CancellationToken(true)); throw new InvalidOperationException(); }
        catch(OperationCanceledException) {}
        await canceled.StopAsync(closing:true).WaitAsync(ct);
        await VerifyCleanup("cancel-before-claim",begin);

        Stage("mismatched-playback");
        var stale = new RtcPreparation();
        Require(await stale.Prepare(false).WaitAsync(ct));
        var other = await stale.TakeAsync(true,ct);
        await using (other)
        {
            await Ready(other,ct);
            await stale.StopAsync(closing:true).WaitAsync(ct);
            Require(other.Matches(true) && !other.Matches(false) && Profiles()==1);
            begin=clock.ElapsedMilliseconds;
        }
        await VerifyCleanup("mismatched-playback",begin);

        foreach(string run in new[]{"cold-after-use","repeat"})
        {
            Stage("create-"+run);
            long stop=0;
            long start=clock.ElapsedMilliseconds;
            var host=await RtcHost.CreateAsync(ct);
            await using(host)
            {
                await Ready(host,ct);
                Log($"ready={run} elapsed_ms={clock.ElapsedMilliseconds-start} profiles={Profiles()}");
                if(run=="repeat") await Idle(host);
                stop=clock.ElapsedMilliseconds;
            }
            await VerifyCleanup(run,stop);
        }
        Log("PASS local ready timing, no RTC start command, sampled no extra events, clean shutdown");
    }
    static async Task CheckSockets(List<Usage> webviews)
    {
        Require(webviews.Count==0);
        var matching=webviews.Select(v=>v.Pid).Append(Environment.ProcessId).ToHashSet();
        using var netstat=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netstat.exe"),"-ano")
        {
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true
        }) ?? throw new InvalidOperationException();
        string lines=await netstat.StandardOutput.ReadToEndAsync();
        await netstat.WaitForExitAsync();
        Require(netstat.ExitCode==0);
        int tcp=0,udp=0,loop=0,client=0,established=0,https=0,syn=0;
        foreach(var row in lines.Split('\n'))
        {
            var cells=row.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(cells.Length<4 || !int.TryParse(cells[^1],out int pid) || !matching.Contains(pid)) continue;
            if(cells[0]=="TCP" && cells[3]!="LISTENING")
            {
                ++tcp;
                if(cells[2].StartsWith("127.") || cells[2].StartsWith("[::1]:")) ++loop;
                if(pid==Environment.ProcessId) ++client;
                if(cells[2].EndsWith(":443")) ++https;
                if(cells[3]=="ESTABLISHED") ++established;
                if(cells[3]=="SYN_SENT") ++syn;
            }
            if(cells[0]=="UDP") ++udp;
        }
        Console.WriteLine($"rtc-window idle TCP_non_listeners={tcp} UDP_bindings={udp} loopback={loop} driver={client} https={https} established={established} pending={syn}");
        Require(tcp==0 && udp==0);
    }

    int AppQuit(string mode)
    {
        Stage("desktop-quit-"+mode);
        var original=Children().Select(x=>x.Pid).ToHashSet();
        var profiles=Directory.GetDirectories(Path.GetTempPath(),"groundfly-peer-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Usage> Extra()=>Children().Where(x=>!original.Contains(x.Pid)).ToList();
        int Profiles()=>Directory.GetDirectories(Path.GetTempPath(),"groundfly-peer-*").Count(x=>!profiles.Contains(x));
        Require(QuickStartWindow.MarkSeen() && !ProfileStore.IsSaved && !VoiceGrant.Exists);
        if(mode!="fresh")
        {
            var record=new CloudProfile("sk-isolated-desktop-only",new DashScopeOptions(
                baseUrl:"https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1"));
            Require(ProfileStore.Save(record));
            var area=new Rect(0,0,1280,720);
            if(mode=="approved") Require(VoiceGrant.Remember(record,new DesktopScreen.Layout(area,(1,area)),Permission.Guide));
        }
        var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
        bool ok=false;
        long start=0;
        app.Startup+=async (_,_) =>
        {
            try
            {
                var manager=new DesktopHost();
                long show=clock.ElapsedMilliseconds;
                Require(manager.Start());
                long started=clock.ElapsedMilliseconds;
                long before=Process.GetCurrentProcess().PrivateMemorySize64;
                Log($"dock_visible_mode={mode} show_ms={started-show} private_mib={before/1048576}");
                if(mode=="approved")
                {
                    var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                    var reservation=(RtcPreparation)typeof(DesktopHost).GetField("preparation",flags)!.GetValue(manager)!;
                    var host=(RtcHost)typeof(RtcPreparation).GetField("waiting",flags)!.GetValue(reservation)!;
                    Require(await host.Prepared.WaitAsync(TimeSpan.FromSeconds(20)));
                    long prepared=clock.ElapsedMilliseconds;
                    var impact=(Process.GetCurrentProcess().PrivateMemorySize64-before)/1048576;
                    Log($"first_dock_local_environment_ms={prepared-started} private_delta_mib={impact} profiles={Profiles()} webviews={Extra().Count}");
                    Require(Profiles()==1 && Extra().Count==0);
                    for(int i=0;i<8;i++)
                    {
                        await CheckSockets(Extra());
                        await Task.Delay(275);
                    }
                }
                else
                {
                    await Task.Delay(950);
                    Require(Profiles()==0 && Extra().Count==0);
                }
                Log($"dock_mode={mode} profiles={Profiles()} child_processes={Extra().Count}");
                ok=true;
            }
            catch(Exception ex) { Failure(ex); }
            finally
            {
                start=clock.ElapsedMilliseconds;
                if(app.MainWindow!=null) app.MainWindow.Close();
                else app.Shutdown(1);
            }
        };
        int result=app.Run();
        Log($"after_exit={mode} elapsed_ms={clock.ElapsedMilliseconds-start} profiles={Profiles()} child_processes={Extra().Count}");
        Require(ok && result==0 && Profiles()==0 && Extra().Count==0);
        return result;
    }
}
