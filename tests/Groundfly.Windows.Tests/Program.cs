using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using NAudio.Wave;

// Windows test executable only. Desktop recording is restricted to hosted offline fixtures.
static partial class Program
{
    const string FixtureHash = "EC9BEA4FBBFD877D06D1C4ADC826410C4CECA245169779CC631A46E9D011EC1D";
    const int FrameSize = 1280; // 40 ms at 16 kHz, mono, 16-bit
    static readonly Stopwatch Clock = new();
    static readonly Lock markGate = new(), clockGate = new();
    static readonly Queue<(long At, int Step, long End)> claims = new(4);
    static int sequence;
    static string phase = "initialization";

    // Called between the native dispatch claim and the actual input. The
    // worker records just three numbers and never waits on console output.
    static void RecordClaim(int step, long speechEnd)
    {
        lock (clockGate) claims.Enqueue((Clock.ElapsedMilliseconds, step, speechEnd));
    }

    static void Mark(string stage)
    {
        lock (markGate)
        {
            long now;
            (long At, int Step, long End)[] pending;
            lock (clockGate)
            {
                now = Clock.ElapsedMilliseconds;
                pending = claims.ToArray();
                claims.Clear();
            }
            foreach (var claim in pending)
                Write(claim.At, $"dispatch {claim.Step}, speech end to dispatch {claim.At - claim.End} ms");
            phase = stage;
            Write(now, stage);
        }
        static void Write(long ms, string label) =>
            Console.WriteLine($"{ms,6} ms  #{++sequence:D4}  {label}");
    }

    [STAThread]
    static int Main(string[] args)
    {
        using var profileIsolation = ProfileStore.UseTemporaryDirectoryForTests();
        if (args is ["--verify-grant"]) return VoiceGrantTests.VerifyInChild(profileIsolation.Folder);
        if (args is ["--rtc-window-live"]) return RtcAcceptance.Run();
        if (args is ["--rtc-window-live","--fixture"]) return RtcAcceptance.Fixture();
        if (args is ["--rtc-host"]) return RtcHostTests.Run().GetAwaiter().GetResult();
        if (args is ["--accessibility-fixture"]) return ChromiumAccessibilityTests.Fixture();
        if (args is ["--accessibility-checks"]) return ChromiumAccessibilityTests.Run();
        if (args is ["--dispatch-checks"])
        {
            DesktopDispatchTests.Run().GetAwaiter().GetResult();
            VisualPointerTests.Run().GetAwaiter().GetResult();
            CanvasPixelsTests.Run().GetAwaiter().GetResult();
            BrowserPermitTests.Run().GetAwaiter().GetResult();
            BrowserPageTests.Run();
            BrowserOptionTests.Run();
            VisualChangeTests.Run();
            WebMotionTests.Run();
            KeyDeliveryTests.Run().GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--text-size"] or ["--text-size-live"]) return TextSizeTrial(args[0]=="--text-size-live");
        if (args is ["--text-size-apply"])
        {
            SystemTextSizeTests.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--text-size-probe"])
        {
            SystemTextSizeTests.DiagnoseAsync().GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--canvas-handback"]) return BrowserResultFixture.CheckHandback();
        if (args is ["--search-results"])
        {
            BrowserResultFixture.Run().GetAwaiter().GetResult();
            BrowserResultFixture.RunPageLinks().GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--new-tab"])
        {
            BrowserLaunchTests.NewTab().GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--window-task-fixture"]) return WindowTaskScenario.Fixture();
        if (args is ["--window-task-qwen"]) return WindowTaskScenario.Start(imagesOnly:true, live:true);
        if (args is ["--window-task"] or ["--window-task-images"])
            return WindowTaskScenario.Start(args[0] == "--window-task-images");
        if (args is ["--window-task-checks"])
        {
            var test = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var owner = new Window();
            new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
            MarkStyleTests.Run();
            WindowTaskChecks.Run(owner);
            owner.Close();
            test.Shutdown();
            return 0;
        }
        if (args is ["--short-checks"] or ["--short-checks-qwen"])
            return ShortDecisionCases(args[0]=="--short-checks-qwen");
        if (args is ["--collaboration-notepad"] or ["--collaboration-notepad-qwen"])
            return CollaborationNotepad(args[0]=="--collaboration-notepad-qwen");
        if (args is ["--autocomplete-fixture"]) return AutocompleteTests.Fixture();
        if (args is ["--focus-fixture"]) return DesktopFollowTests.PageFixture();
        if (args is ["--controls-fixture"]) return ControlSnapshotTests.Fixture();
        if (args is ["--editor-guard-fixture"]) return EditorGuardTests.Fixture();
        if (args is ["--native-edit-fixture"]) return NativeEditingTests.Fixture();
        if (args is ["--native-edit"]) return NativeEditingTests.Run().GetAwaiter().GetResult();
        if (args is ["--guide"] or ["--offline"]) MossVideoTests.Run();
        if (args is ["--guide-moss"]) return DayTests.Run(true,true,true);
        if (args is ["--guide"] or ["--guide-live"]) return DayTests.Run(args[0] == "--guide-live",true);
        if (args is ["--day"] or ["--day-live"]) return DayTests.Run(args[0] == "--day-live");
        if (args is ["--wing-smoke", var packagedExe]) return FloatingTests.WingSmoke(packagedExe).GetAwaiter().GetResult();
        if (args is ["--floating"]) return FloatingTests.Run().GetAwaiter().GetResult();
        if (args is ["--fixture-office"]) return FloatingTests.FixtureOffice().GetAwaiter().GetResult();
        if (args is ["--fixture-text-size"]) return FloatingTests.FixtureTextSize().GetAwaiter().GetResult();
        if (args is ["--spoken-tour"]) return SpokenTour();
        if (args is ["--tour"]) return DayTests.Tour().GetAwaiter().GetResult();
        if (args is ["--practice-moss"] or ["--redirect-moss"] or ["--dual-moss"])
            return Practice(true, redirect: args[0] == "--redirect-moss", dual: args[0] == "--dual-moss", moss: true);
        if (args is ["--redirect-twice"] or ["--redirect-twice-live"] or ["--redirect-twice-moss"])
            return Practice(args[0] != "--redirect-twice", redirect: true, moss: args[0] == "--redirect-twice-moss", repeat: true);
        if (args is ["--cancel-plan"]) return Practice(false, true, true);
        if (args is ["--launch"] or ["--launch-live"]) return SpokenLaunch(args[0] == "--launch-live");
        if (args is ["--notepad"]) return NotepadTests.Run();
        if (args is ["--notepad-draft"] or ["--notepad-draft-live"]) return SpokenNotepad(args[0] == "--notepad-draft-live",draft:true);
        if (args is ["--notepad-voice"] or ["--notepad-voice-live"]) return SpokenNotepad(args[0] == "--notepad-voice-live");
        if (args is ["--pause"] or ["--pause-live"]) return Practice(args[0] == "--pause-live",direct:true,pause:true);
        if (args is ["--direct"] or ["--direct-live"]) return Practice(args[0] == "--direct-live",direct:true);
        if (args is ["--redirect-quiet"] or ["--redirect-quiet-live"])
            return Practice(args[0] == "--redirect-quiet-live", redirect: true, direct: true);
        if (args is ["--redirect-ambient"] or ["--redirect-ambient-live"])
            return Practice(args[0] == "--redirect-ambient-live", redirect: true, direct: true, ambient: true);
        if (args is ["--redirect"] or ["--redirect-live"]) return Practice(args[0] == "--redirect-live", true);
        if (args is ["--dual"] or ["--dual-live"]) return Practice(args[0] == "--dual-live", dual:true);
        if (args is ["--practice"] or ["--practice-live"]) return Practice(args[0] == "--practice-live");
        if (args is ["--speech-vision"] or ["--speech-vision-live"] or ["--speech-vision-moss"])
            return DesktopTests.Run(args[0] != "--speech-vision", spokenVision: true, moss: args[0] == "--speech-vision-moss");
        if (args is ["--speech-move"] or ["--speech-move-live"] or ["--speech-move-moss"])
            return DesktopTests.Run(args[0] != "--speech-move", spokenVision: true, moss: args[0] == "--speech-move-moss", change: VisionChange.MoveAndRename);
        if (args is ["--speech-switch"] or ["--speech-switch-live"] or ["--speech-switch-moss"])
            return DesktopTests.Run(args[0] != "--speech-switch", spokenVision: true,
                moss: args[0] == "--speech-switch-moss", change: VisionChange.Reassign);
        if (args is ["--speech-position"] or ["--speech-position-live"])
            return DesktopTests.Run(args[0] == "--speech-position-live", spokenVision: true, change: VisionChange.PositionOnly);
        if (args is ["--vision"] or ["--vision-live"]) return DesktopTests.Run(args[0] == "--vision-live", true);
        if (args is ["--desktop"] or ["--desktop-text-live"]) return DesktopTests.Run(args[0] == "--desktop-text-live");
        if (args is not (["--chart-workspace"] or ["--excel-installed"] or ["--offline"] or ["--live"] or ["--correction"] or ["--correction-live"])) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new MainWindow(smoke: args[0] != "--excel-installed", previewMs: args[0] switch
        {
            "--chart-workspace" => 720, "--excel-installed" => 1100, "--correction" or "--correction-live" => 850, _ => 120
        });
        // The offline chart uses its own visual tree and a fake workbook.
        // Let the user's application keep keyboard focus during this replay.
        if (args is ["--chart-workspace"] or ["--correction"]) window.ShowActivated = false;
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (args[0] is "--chart-workspace" or "--excel-installed")
                {
                    if (args[0] == "--chart-workspace") await ChartWorkspaceTests.Run(window);
                    else await ChartWorkspaceTests.Installed(window);
                    app.Shutdown(0);
                    return;
                }
                if (args[0] == "--offline")
                {
                    // Independent fixtures clean up their windows. Keep the other
                    // diagnostics even when one of them fails on a hosted desktop.
                    var failures = new List<Exception>();
                    async Task CheckOffline(string name,Func<Task> scenario)
                    {
                        try { await scenario(); }
                        catch (Exception error)
                        {
                            Console.Error.WriteLine($"FAIL / {name} ({error.GetType().Name})");
                            failures.Add(error);
                        }
                    }
                    await CheckOffline(nameof(ProfileStoreTests), () => { ProfileStoreTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(AnnotationTests), () => { AnnotationTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(VisualPointerTests), VisualPointerTests.Run);
                    await CheckOffline(nameof(VisualChangeTests), () => { VisualChangeTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(WebMotionTests), () => { WebMotionTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(MarkStyleTests), () => { MarkStyleTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(ReviewShadowTests), () => { ReviewShadowTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(PushSpeechTests), () => PushSpeechTests.Run());
                    await CheckOffline(nameof(WindowCatalogTests), () => WindowCatalogTests.Run());
                    if (DayRecorder.Allowed) await CheckOffline(nameof(WindowTaskScenario), WindowTaskScenario.Run);
                    await CheckOffline(nameof(WindowTaskChecks), () => { WindowTaskChecks.Run(window); return Task.CompletedTask; });
                    await CheckOffline(nameof(ClientGeometryTests), () => { ClientGeometryTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(InputSurfaceTests), () => InputSurfaceTests.Run(window));
                    await CheckOffline(nameof(ControlSnapshotTests), () => ControlSnapshotTests.Run());
                    await CheckOffline(nameof(EditorGuardTests), EditorGuardTests.Run);
                    await CheckOffline(nameof(AutocompleteTests), AutocompleteTests.Run);
                    await CheckOffline(nameof(ControlWatchTests), () => ControlWatchTests.Run());
                    await CheckOffline(nameof(ScreenCaptureTests), () => ScreenCaptureTests.Run());
                    await CheckOffline(nameof(DesktopVoiceReadinessTests), () => { DesktopVoiceReadinessTests.Run(); return Task.CompletedTask; });
                    await CheckOffline(nameof(DesktopFollowTests), () => DesktopFollowTests.Run());
                    await CheckOffline(nameof(SettingsTests), () => SettingsTests.Run(window));
                    await CheckOffline(nameof(MicrophoneAccessTests), () => MicrophoneAccessTests.Run(window));
                    await CheckOffline(nameof(VoiceGrantTests), () => VoiceGrantTests.Run(window));
                    await CheckOffline(nameof(InstalledAppsTests), () => Task.Run(InstalledAppsTests.Run));
                    await CheckOffline(nameof(BrowserLaunchTests), BrowserLaunchTests.Run);
                    await CheckOffline(nameof(ProviderSettingsTests), () => ProviderSettingsTests.Run(window));
                    await CheckOffline(nameof(ChangedControlTests), () => { ChangedControlTests.Run(); return Task.CompletedTask; });
                    if (failures.Count > 0) throw new AggregateException(failures);
                }
                if (args[0].StartsWith("--correction")) await CheckCorrection(window, args[0] == "--correction-live");
                else await Check(window, args[0] == "--live");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                if (args[0] is "--chart-workspace" or "--offline") Console.Error.WriteLine(ex);
                // Never print raw WebSocket messages, host names, headers or exception bodies.
                Console.Error.WriteLine($"FAIL at {phase} ({ex.GetType().Name})");
                app.Shutdown(1);
            }
        };
        return app.Run(window);
    }

    static byte[] LoadFixture(string name = "orange-bar.wav", string hash = FixtureHash)
    {
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name));
        if (Convert.ToHexString(SHA256.HashData(file)) != hash) throw new InvalidDataException();
        using var reader = new WaveFileReader(new MemoryStream(file));
        if (reader.WaveFormat is not { Encoding: WaveFormatEncoding.Pcm, SampleRate: 16000,
                Channels: 1, BitsPerSample: 16 } || reader.Length is < 32000 or > 160000)
            throw new InvalidDataException();
        byte[] pcm = new byte[reader.Length];
        reader.ReadExactly(pcm);
        return pcm;
    }

    static async IAsyncEnumerable<byte[]> Replay(byte[] pcm, FakeWire? fake, Action? start=null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var silence = new byte[FrameSize];
        // Start with 200 ms of quiet so the chart reaches the model before speech.
        for (int i = 0; i < 5; i++) yield return await Frame(silence);
        start?.Invoke();
        Mark("sending synthetic speech");
        for (int offset = 0; offset < pcm.Length; offset += FrameSize)
        {
            var part = new byte[FrameSize];
            Array.Copy(pcm, offset, part, 0, Math.Min(FrameSize, pcm.Length - offset));
            yield return await Frame(part);
        }
        Mark("speech sent, waiting for VAD");
        fake?.AudioPlayed();
        // Bound the audio budget independently of the whole-session timeout.
        for (int i = 0; i < 100; i++) yield return await Frame(silence);
        await Task.Delay(Timeout.Infinite, ct);

        async Task<byte[]> Frame(byte[] data)
        {
            await Task.Delay(40, ct);
            return data;
        }
    }

    static async Task Check(MainWindow window, bool live)
    {
        Clock.Start();
        Mark(live ? "LIVE / one WebSocket session" : "OFFLINE / simulated server events");
        var pcm = LoadFixture();
        var image = window.CaptureBoard();
        if (window.Read() != new Chart() || window.ClickCount != 0) throw new InvalidOperationException();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(live ? 14 : 25));
        using var client = live ? new DashScopeWire() : null;
        using var hardStop = timeout.Token.Register(() => client?.Dispose());
        var fake = live ? null : new FakeWire("replay");
        if (client != null)
        {
            Mark("checking DASHSCOPE_API_KEY");
            var key = Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY");
            if (!DashScopeOptions.UsableKey(key)) throw new InvalidOperationException();
            Mark("validating DashScope connection settings");
            var options = DashScopeOptions.FromEnvironment();
            Mark(options.Dedicated ? "connecting to dedicated endpoint" : "connecting to public endpoint");
            await client.ConnectAsync(key!, timeout.Token, options);
        }

        Mark("configuring semantic VAD");
        IRealtimeWire wire = client is null ? fake! : client;
        var loop = new ControlLoop(window, () => Task.Delay(120));
        var ticket = loop.Interrupt();
        var result = await new QwenTurn(wire).ListenAsync(Replay(pcm, fake), image, Mark, async (goal, ct) =>
        {
            Mark("validating chart_goal");
            if (goal.Mode != Mode.Apply || goal.Targets.Count != 2 ||
                !goal.Targets.Contains(Target.Bar) || !goal.Targets.Contains(Target.Orange))
                throw new InvalidDataException();
            var outcome = await loop.RunAsync(ticket, goal, ct);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Mark("checking WPF state and orange pixels");
            if (outcome != Outcome.Done || window.ClickCount != 2 ||
                window.Read() != new Chart(Target.Bar, Target.Bottom, Target.Orange)) throw new InvalidDataException();
            window.CaptureBoard(verifyBars: true);
            Mark("sending tool result and waiting for completion");
            return outcome;
        }, timeout.Token);
        if (result != Outcome.Done) throw new InvalidDataException();
        if (fake != null && (fake.Sent.Count(t => t == "input_audio_buffer.append") < 5 + (pcm.Length + FrameSize - 1) / FrameSize ||
            !fake.Sent.Where(t => t != "input_audio_buffer.append").SequenceEqual(
                ["session.update", "input_image_buffer.append", "conversation.item.create", "response.create"])))
            throw new InvalidDataException();
        Mark(live ? "PASS / live model, two WPF actions and receipt" : "PASS / offline replay and two WPF actions");
    }
}
