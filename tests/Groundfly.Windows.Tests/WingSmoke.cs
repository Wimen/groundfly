using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class FloatingTests
{
    // The shipping executable is launched exactly as a user would launch it.
    // No fixture switches, recordings, model requests or permission grants.
    internal static async Task<int> WingSmoke(string packagedExe)
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            !Environment.Is64BitProcess || !Path.IsPathFullyQualified(packagedExe)) return 2;
        packagedExe = Path.GetFullPath(packagedExe);
        if (!packagedExe.Equals(Path.GetFullPath("artifacts/app/Groundfly.exe"),StringComparison.OrdinalIgnoreCase) ||
            packagedExe.Equals(TypedFixture,StringComparison.OrdinalIgnoreCase) || !File.Exists(packagedExe)) return 2;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folder = Path.Combine(local,"Groundfly");
        var marker = Path.Combine(folder,"quick-start.dat");
        if (!Path.IsPathFullyQualified(local) || local.StartsWith(@"\\") ||
            Directory.Exists(folder) && (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                Directory.EnumerateFileSystemEntries(folder).Any()))
            throw new InvalidOperationException("The published app needs a clean hosted runner profile");

        void NoGrant()
        {
            if (File.Exists(Path.Combine(folder,"profile.dat")) || File.Exists(Path.Combine(folder,"desktop-voice.dat")))
                throw new InvalidOperationException("Unexpected credentials or voice permission on disk");
        }

        Process StartWing()
        {
            NoGrant();
            var start = new ProcessStartInfo(packagedExe) { UseShellExecute = false };
            foreach (var key in start.Environment.Keys.ToArray())
                if (key.StartsWith("GROUNDFLY_",StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("MOSS_",StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("DASHSCOPE_",StringComparison.OrdinalIgnoreCase)) start.Environment.Remove(key);
            return Process.Start(start) ?? throw new InvalidOperationException("Missing published process");
        }

        // Keep real input directed at a blank driver-owned surface. No user
        // document, browser, shell or editor is opened or inspected.
        var ready = new TaskCompletionSource<(Window,nint)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                // WPF schedules ContentRendered when the Window receives
                // content. A never-populated Window can show its frame alone
                // without raising the event that starts this test.
                var blank = new Window
                {
                    Title = "Wing smoke", Left = 24, Top = 180, Width = 330, Height = 185,
                    Content = new System.Windows.Controls.Border { Background = System.Windows.Media.Brushes.White }
                };
                blank.ContentRendered += (_,_) => ready.TrySetResult((blank,new WindowInteropHelper(blank).Handle));
                blank.ShowDialog();
            }
            catch (Exception error) { ready.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var (surface,target) = await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
        try
        {
            if (!IsWindowVisible(target) || GetWindowThreadProcessId(target,out var driver) == 0 ||
                driver != Environment.ProcessId)
                throw new InvalidOperationException("Expected a visible driver-owned surface before first launch");
            await Front(target);
            CheckHotkeys(false);
            using var home = StartWing();
            try
            {
                int owner = home.Id;
                await Wait(owner,"QuickStartTitle","用语音开始协作");
                await Wait(owner,"QuickSpeech","正在听");
                var examples = (await Wait(owner,"QuickExamples","打开浏览器")).Current.Name;
                if (!examples.Contains("把系统字体放大") || GetForegroundWindow() != target)
                    throw new InvalidOperationException("The spoken guide was incomplete or took focus");
                NoWingControls(owner,"QuickText","QuickTextSize","QuickBrowser","Key","Voice");
                await Click(owner,"CloseQuickStart");
                for (int i=0; i<40 && Find(owner,"QuickStartTitle") != null; i++) await Task.Delay(40);
                if (Find(owner,"QuickStartTitle") != null || GetForegroundWindow() != target)
                    throw new InvalidOperationException("Dismissing the quick guide changed focus or left it open");
                var place = (await Wait(owner,"OpenBar","配置语音")).Current.BoundingRectangle;
                await WingMenu(owner,"ShowQuickStart");
                await Wait(owner,"QuickVoice","配置语音");
                await Click(owner,"QuickVoice");
                var key = await SetupField(owner);
                key.SetFocus();
                await Task.Delay(90);
                GetWindowThreadProcessId(GetForegroundWindow(),out var focused);
                if (focused != owner || !key.Current.HasKeyboardFocus)
                    throw new InvalidOperationException("Expected foreground setup before pressing Escape");
                SendEscape();

                async Task AtRest(bool configured)
                {
                    await Wait(owner,"OpenBar",configured ? "开始语音协作" : "配置语音");
                    if (!SetCursorPos((int)place.Left,(int)(place.Bottom+place.Height*2)))
                        throw new InvalidOperationException("Could not leave the wing");
                    // Reopening the non-activating dock under the pointer
                    // can deliver a late MouseEnter before the 145 ms
                    // retraction timer. UIA also exposes each button in a
                    // separate read. Require the entire idle state to stay
                    // settled, even when ExitDock was absent on the first read.
                    var clock=Stopwatch.StartNew();
                    long? idleSince=null;
                    while (true)
                    {
                        var wing=Find(owner,"OpenBar")?.Current.BoundingRectangle ?? Rect.Empty;
                        bool exit=Find(owner,"ExitDock")!=null;
                        bool mic=Find(owner,"Voice")!=null;
                        bool settings=Find(owner,"ConfigDock")!=null;
                        long now=clock.ElapsedMilliseconds;
                        if (!wing.IsEmpty && wing==place && !exit && !mic && settings!=configured)
                        {
                            idleSince??=now;
                            if (now-idleSince>=200) break;
                        }
                        else idleSince=null;
                        if (now>=2500)
                            throw new InvalidOperationException($"Idle wing did not settle. Same bounds={wing==place}, "+
                                $"configured={configured}, settings={settings}, microphone={mic}, exit={exit}");
                        await Task.Delay(40);
                    }
                    NoWingControls(owner,"ExitDock","Voice","QuickStartTitle","Key","ShareOnce","MicrophoneIssue");
                    NoGrant();
                }

                await AtRest(false);
                await Front(target);
                place = await DragWing(owner,place,target);
                await AtRest(false);
                foreach (var source in new[] { "OpenBar", "Ctrl+Alt+G" })
                {
                    await StartFrom(owner,source,target,false);
                    await SetupField(owner);
                    await Click(owner,"CancelSetup");
                    await AtRest(false);
                }

                await Hover(owner,false);
                await Click(owner,"ConfigDock");
                await SaveSyntheticSetup(owner,await SetupField(owner),place);
                await Wait(owner,"DockGuide","打开记事本");
                await AtRest(true);
                await Hover(owner);
                await Click(owner,"ConfigDock");
                await Wait(owner,"EditCredentials");
                await Wait(owner,"TestConnection","测试连接");
                await Wait(owner,"Pace");
                await Wait(owner,"PointerMotion");
                await Wait(owner,"ClearSetup","清除本次配置");
                if (((TogglePattern)(await Wait(owner,"Playback")).GetCurrentPattern(TogglePattern.Pattern))
                    .Current.ToggleState != ToggleState.Off)
                    throw new InvalidOperationException("Unexpected audio playback default");
                await Click(owner,"CancelSetup");
                await AtRest(true);
                Console.WriteLine("PASS / published voice guide, drag, setup cancellation, session-only credentials and settings");

                foreach (var source in new[] { "OpenBar", "Voice", "Ctrl+Alt+G" })
                {
                    var issue = MicrophoneAccess.Check();
                    NoGrant();
                    await StartFrom(owner,source,target,true);
                    if (issue == Groundfly.Core.MicrophoneIssue.None)
                    {
                        await Wait(owner,"ShareOnce","允许并开始");
                        await Wait(owner,"Scope","查看整个桌面");
                        NoWingControls(owner,"MicrophoneIssue","QuickStartTitle","Key");
                        await Click(owner,"Decline");
                    }
                    else
                    {
                        await Wait(owner,"MicrophoneIssue");
                        NoWingControls(owner,"ShareOnce","QuickStartTitle","Key");
                        await Click(owner,"DismissMicrophoneHelp");
                    }
                    await AtRest(true);
                    Console.WriteLine($"PASS / published {source}, microphone status {issue}, cancelled back to idle");
                }

                await Front(target);
                await ExitLifecycle(home,target,StartWing);
                NoGrant();
                return 0;
            }
            finally { if (!home.HasExited) home.Kill(); }
        }
        finally
        {
            await surface.Dispatcher.InvokeAsync(surface.Close);
            // We required an empty disposable profile before the very first
            // launch. Leave the installer its own first-run experience.
            if (File.Exists(marker) && !File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) &&
                !File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint)) File.Delete(marker);
        }
    }

    static void NoWingControls(int owner, params string[] forbidden)
    {
        foreach (var id in forbidden.Concat(["Command","WindowTask","Snapshot","MossKey","DayDemo"]))
            if (Find(owner,id) != null)
                throw new InvalidOperationException($"Unexpected control on published voice path: {id}");
    }

    static async Task<AutomationElement> SetupField(int owner)
    {
        var key = await Wait(owner,"Key");
        await Wait(owner,"Base");
        await Wait(owner,"CancelSetup");
        if (!key.Current.IsPassword || ((TogglePattern)(await Wait(owner,"Remember")).GetCurrentPattern(TogglePattern.Pattern))
            .Current.ToggleState != ToggleState.Off)
            throw new InvalidOperationException("Setup did not default to masked session-only input");
        NoWingControls(owner,"OpenBar","QuickStartTitle","ShareOnce","MicrophoneIssue","Pace");
        return key;
    }

    static async Task StartFrom(int owner, string source, nint target, bool configured)
    {
        await Front(target);
        CheckHotkeys(true);
        if (source is "Voice" or "OpenBar")
        {
            await Hover(owner,configured);
            if (GetForegroundWindow() != target) throw new InvalidOperationException("Hover stole focus");
            await Click(owner,source);
            return;
        }

        if (source != "Ctrl+Alt+G" || GetForegroundWindow() != target ||
            GetWindowThreadProcessId(target,out var foreground) == 0 || foreground != Environment.ProcessId)
            throw new InvalidOperationException("Unexpected shortcut target");
        KeyboardInput[] chord = [
            new() { Type=1, Code=0x11 }, new() { Type=1, Code=0x12 }, new() { Type=1, Code=0x47 },
            new() { Type=1, Code=0x47, Flags=2 }, new() { Type=1, Code=0x12, Flags=2 }, new() { Type=1, Code=0x11, Flags=2 }
        ];
        int size = Marshal.SizeOf<KeyboardInput>();
        if (SendKeys(6,chord,size) != 6)
        {
            SendKeys(3,chord[3..],size);
            throw new InvalidOperationException("The summon shortcut could not be sent");
        }
    }

    static async Task WingMenu(int owner, string item)
    {
        var wing = (await Wait(owner,"OpenBar")).Current.BoundingRectangle;
        int x=(int)(wing.Left+wing.Width/2), y=(int)(wing.Top+wing.Height/2);
        await WaitHit(owner,x,y,true);
        await MoveTo(owner,x,y);
        await WaitHit(owner,x,y,true);
        if (!WindowNavigation.GetCursorPos(out var cursor) || cursor.X != x || cursor.Y != y ||
            SendInput(2,[new() { Flags=8 },new() { Flags=16 }],Marshal.SizeOf<MouseInput>()) != 2)
            throw new InvalidOperationException("Could not open the wing menu");
        await Click(owner,item);
    }

    static async Task<Rect> DragWing(int owner, Rect wing, nint target)
    {
        await Hover(owner,false);
        int x=(int)(wing.Left+wing.Width/2), y=(int)(wing.Top+wing.Height/2);
        int size=Marshal.SizeOf<MouseInput>();
        await WaitHit(owner,x,y,true);
        if (!WindowNavigation.GetCursorPos(out var cursor) || cursor.X != x || cursor.Y != y ||
            SendInput(1,[new() { Flags=2 }],size) != 1)
            throw new InvalidOperationException("Could not press the wing");
        try
        {
            for (int step=1; step<=18; step++)
            {
                await Task.Delay(30);
                if (!SetCursorPos(x-step*4,y+step*3))
                    throw new InvalidOperationException("The wing drag was interrupted");
            }
            await Task.Delay(100);
        }
        finally
        {
            if (SendInput(1,[new() { Flags=4 }],size) != 1)
                throw new InvalidOperationException("Could not release the wing");
        }
        await Task.Delay(180);
        var moved = (await Wait(owner,"OpenBar")).Current.BoundingRectangle;
        if (Math.Abs(moved.X - wing.X + 72) > 8 || Math.Abs(moved.Y - wing.Y - 54) > 8 ||
            GetForegroundWindow() != target)
            throw new InvalidOperationException("The wing did not follow the drag without taking focus");
        return moved;
    }
}
