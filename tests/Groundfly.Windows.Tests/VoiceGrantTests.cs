using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

// Exercise the same modal and quick-start paths with a generated chart.
// No desktop pixels, microphone, service connection or user profile are needed.
static class VoiceGrantTests
{
    const string Key = "sk-isolated-desktop-only";
    static readonly CloudProfile Qwen = new(Key, new DashScopeOptions(
        baseUrl:"https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1"));
    static readonly CloudProfile Moss = new("sk-isolated-experiment", new DashScopeOptions(), true);

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException($"Voice grant: {reason}");
    }

    static readonly Rect Display = new(0,0,1280,720);
    static readonly DesktopScreen.Layout Monitors = new(Display, (1,Display));

    // Reopen just the encrypted action mode in a separate process with an
    // independent test folder. No persisted credentials or device required.
    internal static int VerifyInChild(string folder)
    {
        var data = Convert.FromBase64String(Console.ReadLine() ?? "");
        if (data.Length is 0 or > 32768) return 2;
        File.WriteAllBytes(Path.Combine(folder,"desktop-voice.dat"),data);
        return VoiceGrant.Read(Qwen,Monitors)?.Mode == Permission.Guide && !ProfileStore.IsSaved ? 0 : 1;
    }

    static async Task CheckRestart(byte[] grant)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Groundfly.Windows.Tests.exe"))
        {
            UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true,
            ArgumentList = { "--verify-grant" }
        };
        foreach (var name in new[] { "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "MOSS_API_KEY" }) info.Environment.Remove(name);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Could not start the verifier");
        try
        {
            await child.StandardInput.WriteLineAsync(Convert.ToBase64String(grant));
            child.StandardInput.Close();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check(child.ExitCode == 0, "fresh process could not read the stored mode");
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    internal static async Task Run(MainWindow owner)
    {
        using var files = ProfileStore.UseTemporaryDirectoryForTests();
        var previous = CloudProfile.Override;
        var jpeg = owner.CaptureBoard();
        using var buffer = new MemoryStream(jpeg);
        var preview = BitmapFrame.Create(buffer, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var area = Display;
        var one = new DesktopScreen.Layout(area, (1,area));
        var again = new DesktopScreen.Layout(area, (712,area));
        var left = new Rect(0,0,(int)area.Width/2,area.Height);
        var two = new DesktopScreen.Layout(area,(1,left),(2,new Rect(left.Width,0,area.Width-left.Width,area.Height)));
        var frame = new WindowFrame(jpeg,preview,area) { Screen = one };
        Check(!VoiceGrant.Exists && VoiceGrant.Read(Qwen, one) == null, "start with no permission");
        var invitation=new DesktopCommand(DesktopAction.Collaborate,"我们一起做这个任务");
        Check(DesktopBar.CanObserveAgain(invitation,FrameCheck.Review,true) &&
            !DesktopBar.CanObserveAgain(invitation,FrameCheck.Stale,true) &&
            !DesktopBar.CanObserveAgain(invitation,FrameCheck.Review,false) &&
            !DesktopBar.CanObserveAgain(invitation with { Target="target" },FrameCheck.Review,true) &&
            !DesktopBar.CanObserveAgain(invitation with { Point=new(1,2) },FrameCheck.Review,true) &&
            Enum.GetValues<DesktopAction>().All(action=>action==DesktopAction.Collaborate ||
                !DesktopBar.CanObserveAgain(invitation with { Action=action },FrameCheck.Review,true)),
            "only a payload-free task invitation on live tracks can reobserve a changed frame");
        var dispatch = new DesktopDispatch();
        var bar = new DesktopBar(DesktopTarget.ForDesktop(0),dispatch:dispatch);

        async Task<DesktopBar.ShareChoice?> Review(ShareMode mode = ShareMode.Live,
            Action<VoicePermissionDialog>? approve = null, bool expectDialog = true, bool current = true,
            CloudProfile? provider = null, WindowFrame? image = null, Action<ShareDialog>? adjust = null)
        {
            bool shown = false;
            var inspect = bar.Dispatcher.InvokeAsync(() =>
            {
                if (bar.OwnedWindows.OfType<Window>().SingleOrDefault() is not { } dialog) return;
                shown = true;
                try
                {
                    if (dialog is VoicePermissionDialog first)
                    {
                        Check(first.Approve.IsEnabled && !first.Approve.IsDefault, "explicit product permission");
                        if (approve == null) return;
                        approve(first);
                        first.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    else if (dialog is ShareDialog options && adjust != null)
                    {
                        adjust(options);
                        options.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var actual = image ?? frame;
            var profile = provider ?? Qwen;
            bool desktopVoice = mode == ShareMode.Live && actual.Screen != null;
            var result = desktopVoice ? bar.AuthorizeVoice(actual.Screen!,profile,() => current) : null;
            if (!desktopVoice || adjust != null && result != null)
                result = bar.Review(actual,profile,mode,result?.Mode,() => current);
            await inspect.Task;
            Check(shown == expectDialog, $"unexpected dialog for {mode}");
            return result;
        }

        try
        {
            bar.Show();
            bar.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(await Review() == null && !VoiceGrant.Exists, "dismissal never grants access");
            Check(await Review(approve: _ => { }, current:false) == null && !VoiceGrant.Exists,
                "a stale preview cannot be remembered");
            var first = await Review(approve: dialog =>
            {
                Check(dialog.RememberNote.IsVisible, "first-run scope must be visible");
                dialog.Mode.SelectedIndex = 1;
            });
            Check(first == new DesktopBar.ShareChoice(Permission.Guide) && VoiceGrant.Exists &&
                !ProfileStore.IsSaved, "voice authorization must not opt into key storage");
            var path = Directory.GetFiles(files.Folder).Single();
            var original = File.ReadAllBytes(path);
            await CheckRestart(original);
            Check(original.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Key)) < 0 &&
                original.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Qwen.RealtimeEndpoint.Host)) < 0,
                "no plaintext credentials or host");
            Check(VoiceGrant.Read(Qwen,again)?.Mode == Permission.Guide, "stable layout across new monitor handles");
            Check(VoiceGrant.Read(Qwen,two) == null && VoiceGrant.Read(Moss,one) == null &&
                VoiceGrant.Read(new CloudProfile(Key+"2", Qwen.Options), one) == null &&
                VoiceGrant.Read(new CloudProfile(Key,new DashScopeOptions("sg")), one) == null &&
                VoiceGrant.Read(new CloudProfile(Key,new DashScopeOptions()), one) == null &&
                VoiceGrant.Read(new CloudProfile(Key,new DashScopeOptions(model:DashScopeWire.EarlierModel,
                    baseUrl:Qwen.Options.BaseUrl)), one) == null, "different display, account, service, model or endpoint");
            Check(await Review(expectDialog:false) == new DesktopBar.ShareChoice(Permission.Guide),
                "next tap keeps guide mode and drops both paid options");
            Check(await Review(current:false,expectDialog:false) == null, "stale grant cannot start a session");
            var client = frame with { Screen=null, Scope=new ControlScope(42,21,999,true,area,area,96) };
            Check(await Review(ShareMode.Steps,image:client) == null, "a remembered voice grant cannot start a typed task");
            var task = await Review(ShareMode.Steps,image:client,adjust: dialog =>
            {
                Check(dialog.ModeChoice == Permission.Ask && !dialog.Mode.IsVisible && !dialog.More.IsVisible &&
                    !dialog.DecisionOptIn.IsEnabled && dialog.Scope.Text.Contains("麦克风关闭"),
                    "a window task shows a separate manual grant without voice or optional services");
            });
            Check(task == new DesktopBar.ShareChoice(Permission.Ask) &&
                VoiceGrant.Read(Qwen,one)?.Mode == Permission.Guide, "a typed task never inherits or overwrites voice permission");
            const string goal = "等我输入一串数字，等我清空后倒序填回来";
            Check(DesktopBar.TypedMode(goal,true,false)==ShareMode.Request &&
                DesktopBar.TypedMode(goal,true,true)==ShareMode.Text &&
                DesktopBar.TypedMode(goal,false,false)==ShareMode.Text &&
                DesktopBar.TypedMode(new string('a',257),true,false)==ShareMode.Text,
                "only a normal desktop send can offer a sustained task");
            Check(await Review(ShareMode.Request)==null &&
                await Review(ShareMode.Request,current:false,adjust:_=>{})==null,
                "a dismissed or outdated typed preview grants no access, even with voice authorization");
            var request=await Review(ShareMode.Request,adjust: dialog =>
            {
                Check(dialog.ScopeNote.Text.Contains("麦克风关闭") && dialog.Summary.Text.Contains("当前窗口") &&
                    dialog.Summary.Text.Contains("你要求打开的应用") && dialog.Summary.Text.Contains("任务结束") &&
                    dialog.ModeChoice==Permission.Preview && dialog.MayContinue && dialog.Explanation.Text.Contains("自动执行") &&
                    dialog.Snapshot.IsVisible &&
                    dialog.Approve.IsEnabled && !dialog.Approve.IsDefault && !dialog.LiveOptions.IsVisible,
                    "typed preview names follow-up scope and duration without microphone access");
                dialog.Mode.SelectedIndex=(int)Permission.Ask;
                Check(!dialog.MayContinue, "manual review never allows sustained collaboration");
                dialog.Mode.SelectedIndex=(int)Permission.Guide;
                Check(!dialog.MayContinue, "guidance never allows sustained collaboration");
                dialog.Mode.SelectedIndex=(int)Permission.Preview;
                dialog.DecisionOptIn.IsChecked=true;
                Check(!dialog.MayContinue, "separate review cannot be bypassed by sustained collaboration");
                dialog.DecisionOptIn.IsChecked=false;
            });
            Check(request==new DesktopBar.ShareChoice(Permission.Preview,MayContinue:true) &&
                VoiceGrant.Read(Qwen,one)?.Mode==Permission.Guide,
                "typed consent belongs only to this request and does not rewrite voice permission");
            Check(await Review(ShareMode.Request,adjust: d=>d.DecisionOptIn.IsChecked=true)
                ==new DesktopBar.ShareChoice(Permission.Preview,ReviewSteps:true) &&
                await Review(ShareMode.Request,adjust: d=>d.Mode.SelectedIndex=(int)Permission.Guide)
                ==new DesktopBar.ShareChoice(Permission.Guide) &&
                await Review(ShareMode.Request,provider:Moss,adjust:_=>{}) is { MayContinue:false } &&
                await Review(ShareMode.Request,image:client,adjust:_=>{}) is { MayContinue:false } &&
                await Review(ShareMode.Text,adjust:_=>{}) is { MayContinue:false },
                "guide, extra review, MOSS, window and forced one-image requests never grant a transfer");
            bar.Activate();
            bar.Command.Text=goal;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var origin=DesktopBar.RequestOrigin.Capture(bar,goal)!;
            var transfer=new DesktopCommand(DesktopAction.Collaborate,goal);
            Check(origin.Current() && !origin.Take(transfer with { Value="another goal" }) &&
                !origin.Take(transfer with { Action=DesktopAction.Fill }) && origin.Take(transfer) &&
                !origin.Take(transfer), "an exact, current and authorized typed goal can transfer only once");
            origin=DesktopBar.RequestOrigin.Capture(bar,goal)!;
            dispatch.InvalidateScreen();
            Check(!origin.Take(transfer), "a changed screen revision revokes handoff on the same desktop");
            origin=DesktopBar.RequestOrigin.Capture(bar,goal)!;
            dispatch.RequireFreshReview=true;
            Check(!origin.Take(transfer), "a late review requirement blocks automatic handoff");
            dispatch.RequireFreshReview=false;
            origin=DesktopBar.RequestOrigin.Capture(bar,goal)!;
            bar.Command.Text="changed";
            Check(!origin.Take(transfer), "a changed request revokes transfer even with the same source window");
            bar.Command.Clear();
            var temporary = await Review(adjust: dialog =>
            {
                Check(dialog.ModeChoice == Permission.Guide &&
                    dialog.PartialSpeech.IsChecked == false && dialog.DecisionOptIn.IsChecked == false,
                    "Shift preserves the saved mode and requests no extra services");
                dialog.Mode.SelectedIndex = 2;
                dialog.PartialSpeech.IsChecked = true;
                dialog.DecisionOptIn.IsChecked = true;
            });
            Check(temporary == new DesktopBar.ShareChoice(Permission.Preview,true,true) && VoiceGrant.Read(Qwen,one)?.Mode == Permission.Guide,
                "Shift changes this session only");
            Check(await Review(ShareMode.Text) == null && await Review(ShareMode.Once) == null &&
                await Review(provider:Moss) == null && await Review(image:frame with { Screen=two }) == null &&
                await Review(image:frame with { Screen=null }) == null &&
                await Review(expectDialog:false) == new DesktopBar.ShareChoice(Permission.Guide),
                "one-shot sends, windows, provider changes and new screens never reuse or overwrite the grant");
            Check(!VoiceGrant.Remember(Moss,one,Permission.Preview) &&
                !VoiceGrant.Remember(Qwen,one,(Permission)42), "no MOSS automatic edits or unknown modes");
            File.WriteAllBytes(path,original[..^1]);
            Check(await Review() == null, "damaged record prompts again");
            File.WriteAllBytes(path,original);
            Check(VoiceGrant.Read(Qwen,one)?.Mode == Permission.Guide, "reloaded permission");
            Console.WriteLine("PASS / explicit grant, separate Windows process, repeat microphone tap, guide-only preservation, Shift override and separate paid options");

            bar.Close();
            // A key entered just for one session is gone on restart. The
            // stored voice grant must still be removable without a new key.
            CloudProfile.Override = null;
            var setup = new ConnectionDialog(new ConnectionDefaults(null, _ => null)) { Owner = owner, FirstRun = true };
            var revoke = setup.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    Check(setup.ResetVoice.IsVisible && !setup.Preferences.IsVisible && !ProfileStore.IsSaved &&
                        setup.Key.Password.Length == 0, "revoke without re-entering a session-only key");
                    await DesktopTests.SaveWindow(setup,"settings-voice-grant-no-key");
                    setup.ResetVoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!setup.ResetVoice.IsVisible && !VoiceGrant.Exists && !ProfileStore.IsSaved &&
                        CloudProfile.Override == null, "revocation in setup never saves or enables a profile");
                }
                finally { setup.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            setup.ShowDialog();
            await revoke.Task.Unwrap();
            Check(VoiceGrant.Remember(Qwen,one,Permission.Guide), "restore grant for saved-key settings");
            CloudProfile.Override = Qwen;
            Check(ProfileStore.Save(Qwen), "save isolated profile");
            var settings = new ConnectionDialog { Owner = owner };
            var inspect = settings.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    Check(settings.ResetVoice.IsVisible && settings.Pace.Items.OfType<ListBoxItem>()
                        .Select(x => x.Content as string).SequenceEqual(new[] { "慢", "正常", "快" }) &&
                        !settings.ReviewStatus.Text.Contains("计费"), "settings show revoke and three speed options");
                    await DesktopTests.SaveWindow(settings, "settings-voice-grant");
                    settings.ResetVoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!settings.ResetVoice.IsVisible && !VoiceGrant.Exists &&
                        ProfileStore.Load()?.Key == Key, "revoke immediately without deleting credentials");
                }
                finally { settings.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            settings.ShowDialog();
            await inspect.Task.Unwrap();
            Check(VoiceGrant.Remember(Moss,one,Permission.Ask) &&
                VoiceGrant.Read(Moss,one)?.Mode == Permission.Ask &&
                ProfileStore.Forget() && !VoiceGrant.Exists &&
                !Directory.EnumerateFileSystemEntries(files.Folder).Any(), "forget removes both records");
            Console.WriteLine("PASS / DPAPI voice mode, key-independent storage, grant revocation, changed account and display scope");
        }
        finally
        {
            if (bar.IsVisible) bar.Close();
            CloudProfile.Override = previous;
        }
    }
}
