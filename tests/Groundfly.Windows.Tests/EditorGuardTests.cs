using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal static class EditorGuardTests
{
    const string Owner = "负责人", Notes = "会议记录", Existing = "测试人员", First = "项目复盘",
        Add = "，周五", Revised = "，周四", Manual = "手动修改";
    static readonly DesktopCommand Start = new(DesktopAction.Fill,First,Notes);
    static readonly DesktopCommand Append = new(DesktopAction.Append,Add);
    static readonly DesktopCommand Revise = new(DesktopAction.ReplaceLast,Revised);

    static string State(string owner, string body, string? previous) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes($"{owner}\0{body}\0{previous}")));

    // Independent WPF app. Report the state of both fields, including the
    // detached document, without using the executor's own UIA readback.
    internal static int Fixture()
    {
        static TextBox Field(string label, string value)
        {
            var field = new TextBox { Height = 38, Text = value };
            AutomationProperties.SetName(field,label);
            return field;
        }
        var owner = Field(Owner,Existing);
        var body = Field(Notes,"");
        TextBox? detached = null;
        var region = new Grid { Children = { body } };
        var window = new Window
        {
            // The test bar owns keyboard input throughout draft and review.
            ShowActivated = false, Title = "Groundfly draft fixture", Width = 460, Height = 245, Left = 60, Top = 110,
            Content = new StackPanel { Margin = new Thickness(24), Children =
                { new TextBlock { Text = Owner },owner,new TextBlock { Text = Notes },region } }
        };
        var app = new Application();
        window.Loaded += async (_,_) =>
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Console.WriteLine(new WindowInteropHelper(window).Handle);
            while (await Task.Run(Console.ReadLine) is { } command)
            {
                switch (command)
                {
                    case "inspect": break;
                    case "duplicate": AutomationProperties.SetName(owner,Notes); break;
                    case "distinct": AutomationProperties.SetName(owner,Owner); break;
                    case "protect":
                        var password = new PasswordBox { Height=36 };
                        AutomationProperties.SetName(password,Notes);
                        region.Children.Add(password);
                        break;
                    case "unprotect": region.Children.RemoveAt(1); break;
                    case "foreign": body.Text = Manual; break;
                    case "restore": body.Text = First; break;
                    case "clear": body.Clear(); break;
                    case "swap":
                        detached = body;
                        region.Children.Clear();
                        body = Field(Notes,detached.Text);
                        region.Children.Add(body);
                        break;
                    default: app.Shutdown(1); return;
                }
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Console.WriteLine(State(owner.Text,body.Text,detached?.Text));
            }
            app.Shutdown();
        };
        return app.Run(window);
    }

    static void Require(bool ok, string stage)
    {
        if (!ok) throw new InvalidOperationException("WPF editor guard failed at " + stage);
    }

    internal static async Task Run()
    {
        if (!DayRecorder.Allowed)
        {
            Console.WriteLine("SKIP / WPF editor dispatch requires the isolated Windows validation desktop");
            return;
        }
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            start.ArgumentList.Add(typeof(EditorGuardTests).Assembly.Location);
        start.ArgumentList.Add("--editor-guard-fixture");
        foreach (var key in new[] { "MOSS_API_KEY","DASHSCOPE_API_KEY","DASHSCOPE_BASE_URL","GROUNDFLY_PROVIDER" })
            start.Environment.Remove(key);
        using var child = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = limit.Token;
        DesktopBar? bar = null;
        try
        {
            var hwnd = nint.Parse(await child.StandardOutput.ReadLineAsync(ct) ?? throw new InvalidDataException());
            var target = DesktopTarget.ForDesktop(hwnd);
            Require(!target.Background && target.Pid == child.Id && !child.HasExited,"fixture identity");
            await DraftDisplayTests.Run(new DesktopTarget(hwnd),ct);
            bar = new DesktopBar(target);
            bar.Show();
            await FixtureFocus.AcquireAsync(bar,ct);
            int claims = 0, withdrawn = 0;
            bar.PreviewRevoked += () => withdrawn++;
            bar.DispatchStarted += _ => Interlocked.Increment(ref claims);
            string? detached = null;

            async Task Inspect(string value, string action = "inspect")
            {
                await child.StandardInput.WriteLineAsync(action);
                Require(await child.StandardOutput.ReadLineAsync(ct) == State(Existing,value,detached),action);
            }
            async Task Step(DesktopCommand command, string expected, Outcome outcome, int writes)
            {
                int before = claims;
                Require(bar.IsActive && bar.IsVisible && !bar.Ready,"bar before " + command.Action);
                var result = await bar.ExecutePlanAsync(new([command]),true,ct);
                Require(result == outcome && claims == before + writes && !bar.Ready &&
                    bar.CurrentMatch == null, $"{command.Action}, outcome {result}, claims {claims-before}");
                await Inspect(expected);
            }
            async Task<DesktopMatch> Preview()
            {
                bar.Command.Text = "追加 ，未确认";
                await bar.PreviewAsync().WaitAsync(ct);
                Require(bar.Ready && bar.CurrentMatch is { Method:Mechanism.Fill, Edit.Prior:not null } &&
                    bar.CurrentCommand?.Action == DesktopAction.Append,"continuation preview");
                return bar.CurrentMatch!;
            }

            await Inspect("");
            Require(await Task.Run(()=>target.CanShowDraft(Notes,ct),ct) &&
                !await Task.Run(()=>target.CanShowDraft(null,ct),ct),"draft requires a unique verified editor");
            await Inspect("","protect");
            Require(!await Task.Run(()=>target.CanShowDraft(Notes,ct),ct),"a protected field suppresses the draft");
            await Inspect("","unprotect");
            await Step(new(DesktopAction.Fill,First),"",Outcome.Rejected,0);
            await Step(Start with { Target = Owner },"",Outcome.Rejected,0);
            await Inspect("","duplicate");
            await Step(Start,"",Outcome.Rejected,0);
            await Inspect("","distinct");
            await Step(Start,First,Outcome.Done,1);
            Console.WriteLine("PASS / two WPF editors, anonymous and duplicate labels rejected, named blank verified");

            await Preview();
            bar.Command.Clear();
            await bar.ConfirmAsync();
            Require(claims == 1 && withdrawn == 1 && !bar.Ready && bar.CurrentMatch == null,"withdrawn continuation");
            await Inspect(First);
            await Step(Append,First+Add,Outcome.Done,1);
            await Step(Revise,First+Revised,Outcome.Done,1);
            await Step(Revise,First+Revised,Outcome.Done,0);
            await Step(new(DesktopAction.NewLine,"下一句"),First+Revised,Outcome.Rejected,0);
            Console.WriteLine("PASS / canceled continuation, verified suffix revision, no duplicate edit or unsupported line break");

            await Preview();
            await Inspect(Manual,"foreign");
            await bar.ConfirmAsync().WaitAsync(ct);
            Require(claims == 3 && !bar.Ready && bar.CurrentMatch == null,"user edit during preview");
            await Step(Append,Manual,Outcome.Rejected,0);
            await Inspect("","clear");
            await Step(Start,First,Outcome.Done,1);
            var old = await Preview();
            detached = First;
            await Inspect(First,"swap");
            var fresh = await Task.Run(() => target.Controls(ct,Notes).Points(new(DesktopAction.Point,Notes)).Single(),ct);
            Require(fresh.Bounds == old.Bounds && !fresh.Id.SequenceEqual(old.Id),"new peer at identical bounds");
            await bar.ConfirmAsync().WaitAsync(ct);
            Require(claims == 4 && !bar.Ready && bar.CurrentMatch == null,"replaced editor");
            await Step(Revise,First,Outcome.Rejected,0);
            Console.WriteLine("PASS / manual change and same-position document replacement both revoke an old approval");

            await Inspect("","clear");
            await Step(Start,First,Outcome.Done,1);
            await Inspect(Manual,"foreign");
            await Step(Append,Manual,Outcome.Rejected,0);
            await Inspect(First,"restore");
            await Step(Append,First,Outcome.Rejected,0);
            await Inspect("","clear");
            await Step(Start,First,Outcome.Done,1);
            Console.WriteLine("PASS / rejected text change cannot be revived by restoring the old value");
            var race = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Dispatch probes run synchronously on the worker. Complete the
            // child's user edit between claim and SetValue, never on the STA.
            bar.DispatchStarted += _ =>
            {
                try { Inspect(Manual,"foreign").GetAwaiter().GetResult(); race.TrySetResult(); }
                catch (Exception error) { race.TrySetException(error); }
            };
            await Step(Append,Manual,Outcome.Unverified,1);
            await race.Task.WaitAsync(ct);
            await Inspect(First,"restore"); // Identical text alone must not revive a draft.
            await Step(Revise,First,Outcome.Rejected,0);
            Console.WriteLine("PASS / user input at dispatch preserved, ambiguous receipt did not grant a fresh draft");
        }
        finally
        {
            if (bar?.IsVisible == true) bar.Close();
            if (!child.HasExited) child.Kill();
        }
    }
}
