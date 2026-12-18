using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    internal static byte[] RtcClip(bool visual) => visual
        ? LoadFixture("speech-vision.wav","41FA908AAF55F370571897F0C1268F6D61B9554B1C1C5C30ED227E9227F3B1E7")
        : LoadFixture("initial-title.wav","0AE9A1ED5CFF21E1E748C540765C775BDDD8C27DA978F6BBF76349C2176E39C3");
}

// One explicitly authorized trial on a disposable runner. No microphone,
// desktop capture, file-backed recording or retry. The silent variant permits
// one extra read-only observation of the isolated document.
internal sealed partial class RtcAcceptance
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    string stage = "environment";
    int attempts;
    bool aside,offline;
    void Log(string label) => Console.WriteLine($"{(offline ? "rtc-scripted-offline" : "rtc-window")} {clock.ElapsedMilliseconds,6} ms {label}");
    void Stage(string value) { stage = value; Log("stage=" + value); }
    static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException();
    }

    static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    // WebView2 starts its own browser and utility processes. Strip the parent
    // environment too, before creating either the UI or a media peer.
    static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemRoot","WINDIR","SystemDrive","ComSpec","OS","PATH","PATHEXT","TEMP","TMP","LOCALAPPDATA",
        "USERPROFILE","APPDATA","ProgramData","ProgramFiles","ProgramFiles(x86)","ProgramW6432",
        "CommonProgramFiles","CommonProgramFiles(x86)","CommonProgramW6432","NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE","DOTNET_ROOT","DOTNET_ROOT_X64"
    };

    (CloudProfile Profile,bool Visual) Configure()
    {
        aside=Env("GROUNDFLY_RTC_ASIDE")=="1";
        Require(OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
            Env("GITHUB_ACTIONS")=="true" && Env("GITHUB_REPOSITORY")=="Wimen/groundfly" &&
            Env("RUNNER_ENVIRONMENT")=="github-hosted" && Env("RUNNER_OS")=="Windows" &&
            Env("GITHUB_WORKFLOW")=="Native WebRTC voice check" && Env("GITHUB_EVENT_NAME")=="workflow_dispatch" &&
            Env("GITHUB_REF")==(aside ? "refs/heads/test/voice-aside" : "refs/heads/main") && Env("GITHUB_RUN_ATTEMPT")=="1" &&
            Env("GROUNDFLY_RTC_WINDOW_LIVE")=="1" && Env("GROUNDFLY_RTC_VISUAL_FOLLOWUP") is null or "" or "0" or "1");
        bool visual=Env("GROUNDFLY_RTC_VISUAL_FOLLOWUP")=="1";
        Require(Env("GROUNDFLY_RTC_TASK_TRIAL") is null or "" or "0" or "1");
        taskTrial=Env("GROUNDFLY_RTC_TASK_TRIAL")=="1";
        Require(!taskTrial || !visual);
        silent=Env("GROUNDFLY_RTC_SILENT") switch
        {
            null or "" or "off" => null,
            "control" or "video" when taskTrial => Env("GROUNDFLY_RTC_SILENT"),
            _ => throw new InvalidOperationException()
        };
        Require(!aside || taskTrial && !visual && silent==null);
        var options=DashScopeOptions.FromConsole(Env("DASHSCOPE_BASE_URL") ?? "");
        Environment.SetEnvironmentVariable("DASHSCOPE_BASE_URL", options.BaseUrl);
        var profile=CloudProfile.ForDesktop() ?? throw new InvalidOperationException();
        Require(!profile.IsMoss && !profile.ConflictingKeys && profile.UseRtc &&
            profile.DashScopeKey!=null && profile.Options.RtcEndpoint==options.RtcEndpoint);
        foreach (string name in Environment.GetEnvironmentVariables().Keys)
            if (!Allowed.Contains(name)) Environment.SetEnvironmentVariable(name,null);
        Require(Env("DASHSCOPE_API_KEY")==null && Env("DASHSCOPE_BASE_URL")==null);
        return (profile,visual);
    }

    internal static int Run()
    {
        var probe = new RtcAcceptance();
        try
        {
            var (profile,visual)=probe.Configure();
            var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Startup += async (_,_) =>
            {
                int result=1;
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await probe.Exercise(profile,visual);
                    probe.Log(probe.aside ? "PASS independent note, task end and fresh voice guide on one peer, zero writes" :
                        probe.silent!=null ? "PASS one utterance, new visible code, verified input and return to listening" :
                        probe.taskTrial ? "PASS task, spoken handback and a new desktop guide on one peer" :
                        visual ? "PASS edit and fresh visual circle on one peer" : "PASS verified edit on one peer");
                    result=0;
                }
                catch(Exception error) { probe.Failure(error); }
                finally { app.Shutdown(result); }
            };
            return app.Run();
        }
        catch(Exception error) { probe.Failure(error); return 1; }
    }

    void Failure(Exception error)
    {
        // Only enum names and local counters. Native errors, provider messages,
        // event payloads, transcripts and identifiers stay out of CI.
        string reason=error.Data[nameof(FailureKind)] is FailureKind kind ? kind.ToString() : error switch
        {
            MediaStartupException { MissingRuntime:true } => "MissingWebView2",
            MediaStartupException => "PeerStartup",
            OperationCanceledException => "Cancelled",
            TimeoutException => "Timeout",
            HttpRequestException => "Signaling",
            InvalidDataException => "Protocol",
            IOException => "MediaIO",
            _ => "Guard"
        };
        if(error.Data[typeof(MediaStage)] is MediaStage media) Log("media="+media);
        Log($"FAIL stage={stage} category={reason} native_dispatches={attempts}");
    }

    Task Exercise(CloudProfile profile,bool visual) =>
        IsolatedWindow(visual,async (document,bar,dispatch,clips,token)=>
        {
            Stage("webview2");
            bool playback=profile.Playback;
            var host=await RtcHost.CreateAsync(token,playback);
            var trace=new TracePeer(host,this);
            Stage("signaling");
            // Same peer, key, options and playback policy as DesktopMedia.
            await using var connection=await QwenRtcConnection.OpenAsync(trace,profile.Options,
                profile.DashScopeKey!,token,playback);
            Require(connection.SupportsPixels);
            if (aside) await ConverseAside(connection,trace,document,bar,dispatch,clips,token);
            else if (silent!=null) await ConverseSilent(connection,trace,document,bar,dispatch,clips,profile,token);
            else if (taskTrial) await ConverseTask(connection,trace,document,bar,dispatch,clips,token);
            else await Converse(connection,trace,document,bar,dispatch,clips,token);
        });

    async Task IsolatedWindow(bool visual,
        Func<Document,DesktopBar,DesktopDispatch,byte[][],CancellationToken,Task> exercise)
    {
        Stage("fixture-start");
        byte[][] clips=aside ? Program.RtcAsideClips() : silent!=null ? [Program.RtcVisibleClip()] : taskTrial ? Program.RtcTaskClips() :
            visual ? [Program.RtcClip(false),Program.RtcClip(true)] : [Program.RtcClip(false)];
        using var child=StartFixture(silent,aside);
        try
        {
            using var warmup=new CancellationTokenSource(TimeSpan.FromSeconds(16));
            string? line=await child.StandardOutput.ReadLineAsync(warmup.Token);
            var target=new DesktopTarget(nint.Parse(line ?? "0"));
            Require(child.Id==target.Pid && !target.Desktop && target.Visible);
            var scope=ControlScope.Read(target);
            var dispatch=new DesktopDispatch();
            var bar=new DesktopBar(target,dispatch:dispatch);
            try
            {
                Stage("preflight");
                bar.PrepareVoiceEntry();
                bar.Show();
                bar.Activate();
                var hwnd=new WindowInteropHelper(bar).Handle;
                await Task.Delay(300,warmup.Token);
                Require(bar.IsActive && Native.GetForegroundWindow()==hwnd && DesktopScreen.CanInteract());
                var document=new Document(child,target,scope,hwnd);
                await document.ValidateBlank(warmup.Token);
                AudioWorkers.Prepare();
                using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(55));
                await exercise(document,bar,dispatch,clips,budget.Token);
            }
            finally { if (bar.IsVisible) bar.Close(); }
        }
        finally
        {
            child.StandardInput.Close();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
            finally { if(!child.HasExited) child.Kill(); }
        }
        Stage("fixture-exit");
        Require(child.ExitCode==0);
    }
}
