using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal static partial class DesktopFollowTests
{
    // Exercise the actual task strip and excluded text layer in a held
    // window. Only the decoded controls are scripted. No model or device.
    static async Task TaskAsideOverlay(DesktopTarget window)
    {
        await TaskAsideOverlay(window,resumed:true);
        await TaskAsideOverlay(window,resumed:false);
        Console.WriteLine("PASS / task strip waits for reset and distinguishes a return to voice from a closed session");
    }

    static async Task TaskAsideOverlay(DesktopTarget window,bool resumed)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var ct=stop.Token;
        var bar=new DesktopBar(DesktopTarget.ForDesktop(window.Handle));
        var wire=new FakeWire("desktop");
        var voice=new TaskVoice((_,_,_)=>throw new InvalidOperationException());
        const string goal="Review the heading";
        voice.Begin(goal);
        var control=voice.Control;
        using var media=new LiveMedia(wire,new LiveCapture(wire.Audio(),_=>throw new InvalidOperationException(),
            ()=>true,()=>{},_=>{}));
        control.TrackPlanner=new(goal,control,media,"invite",()=>true);
        int claims=0,proposals=0;
        bar.DispatchStarted+=_=>Interlocked.Increment(ref claims);
        Task<Collaboration.Report>? run=null;
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(300,ct);
            await FocusTestBar(bar);
            if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Cannot exclude the task strip");
            run=bar.RunCollaborationAsync(goal,(_,_,_,_)=>
            {
                if (++proposals!=1) throw new InvalidOperationException("A question resumed the task");
                return Task.FromResult(Collaboration.Decision.Decode("""{"steps":[{"action":"await_user","value":"等你说继续。"}]}"""));
            },ct,control:control);
            while (!control.CanResume && !run.IsCompleted) await Task.Delay(20,ct);
            if (run.IsCompleted) throw new InvalidOperationException("No active task hold");
            async Task ExpectAnswer(string text,bool painted,int lines)
            {
                bool Matches() => bar.TaskTitle.Text==(painted ? "已暂停" : text) &&
                    AutomationProperties.GetHelpText(bar.TaskTitle)==(painted ? text : "") &&
                    bar.TaskTitle.TextWrapping==(painted ? TextWrapping.NoWrap : TextWrapping.Wrap) &&
                    bar.VisibleNotes?.Lines.Count==lines;
                for (int i=0;i<50 && !Matches();i++) await Task.Delay(25,ct);
                if (!control.Paused || !bar.TaskResume.IsEnabled || !Matches() ||
                    bar.VisibleNotes?.IsHitTestVisible!=false || Native.GetForegroundWindow()!=window.Handle)
                    throw new InvalidOperationException("A side question disturbed the pause, text or foreground");
            }
            async Task Question(string id,string args,string expected,int lines,bool painted=true)
            {
                voice.SpeechStarted(null);
                if (voice.Apply(args,id,answerOnly:true)!="answered") throw new InvalidOperationException("Unanswered task question");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await ExpectAnswer(expected,painted,lines);
            }
            await Question("one","""{"display":"screen_note","text":"这里先留空。"}""","这里先留空。",1);
            var layer=bar.VisibleNotes!;
            // A displaced note must remain readable, then disappear from
            // the strip again once the same line has somewhere to go.
            layer.AvoidTargets([new Rect(-32768,-32768,65536,65536)]);
            await ExpectAnswer("这里先留空。",false,0);
            layer.AvoidTargets([]);
            await ExpectAnswer("这里先留空。",true,1);
            await Question("two","""{"display":"reply","text":"等你确认后再继续。"}""","等你确认后再继续。",1,false);
            await Question("three","""{"display":"screen_note","text":"日期稍后再填。"}""","日期稍后再填。",2);
            if (layer!=bar.VisibleNotes || layer.Scene.Items[0].Text!="这里先留空。")
                throw new InvalidOperationException("A new note replaced its predecessor");
            voice.SpeechStarted(null);
            if (voice.Apply("""{"action":"end_task"}""","end")!="ending" ||
                (await run).Reason!=Collaboration.Stop.Cancelled || bar.VisibleNotes!=null || claims!=0 ||
                proposals!=1 || wire.Sent.Count!=0 || await Task.Run(()=>Read(window),ct)!="")
                throw new InvalidOperationException("Task close left an overlay or changed the application");
            // A reset may take several seconds. The old strip must not
            // invite a new utterance while speech still vetoes the reset.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!bar.CollaborationOpen || bar.TaskTitle.Text!="任务已结束" || bar.TaskDetail.Text!="" ||
                bar.TaskDetail.IsVisible || bar.TaskResume.IsEnabled)
                throw new InvalidOperationException("Task end prematurely advertised another request");
            bar.SettleTaskStrip(resumed);
            if (resumed ? bar.CollaborationOpen || !bar.ComposerCard.IsVisible :
                !bar.CollaborationOpen || bar.TaskTitle.Text!="语音已结束" || !bar.TaskDetail.IsVisible ||
                !bar.TaskDetail.Text.Contains("翼标") || bar.TaskResume.IsEnabled || bar.ComposerCard.IsVisible)
                throw new InvalidOperationException("Task return left misleading voice controls");
            Console.WriteLine("PASS / held task displays independent answers and notes without input or new inference");
        }
        finally
        {
            stop.Cancel();
            if (bar.IsVisible) bar.Close();
            if (run!=null) try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    // Use a second process and the actual bar, speaking over a scripted
    // connection. No sound device or outside network is involved.
    internal static async Task DrawingSession(DesktopBar bar, WindowFrame frame)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var replay = new Replay();
        var wire = new SessionWire(replay,_=>{});
        var progress = new List<IntentProgress>();
        bar.IntentChanged += progress.Add;
        int prompts = 0, claims = 0;
        void Prompt(DesktopMatch _) => prompts++;
        void Applied(DesktopMatch _) => Interlocked.Increment(ref claims);
        bar.ConfirmationAvailable += Prompt;
        bar.DispatchStarted += Applied;
        var session = bar.RunDesktopSessionAsync(wire,replay.Audio(),frame,false,stop.Token,guidance:true);

        async Task Wait(Func<bool> ready)
        {
            while (!session.IsCompleted && !ready()) await Task.Delay(12,stop.Token);
            if (session.IsCompleted)
            {
                await session;
                throw new InvalidOperationException("The annotation session ended before its next turn");
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }

        try
        {
            await Wait(()=>bar.CurrentViewSent && bar.LiveState.Text == "正在听");
            if (!bar.SharingNotice.IsVisible || !bar.Voice.IsVisible || bar.ShareStatus.Text != "共享中" ||
                bar.Capsule.ToolTip is string tip && (tip.Contains("tokens") || tip.Contains("看屏") || tip.Contains(" ms")) ||
                !AutomationProperties.GetHelpText(bar.LiveState).Contains("只做指引") ||
                bar.LiveState.ToolTip is not string scope || !scope.Contains("当前窗口") ||
                !Equals(bar.SharingNotice.ToolTip,scope) || bar.LiveState.Text.Contains("窗口"))
                throw new InvalidOperationException("Share scope is missing from help or leaked into the status line");

            string[] steps = [
                """{"action":"screen_note","value":"听得见"}""",
                """{"action":"annotation","value":"larger"}""",
                """{"action":"annotation","value":"red"}""",
                """{"action":"annotation","value":"text","text":"Ready"}""",
                """{"action":"annotation","value":"bottom_left"}"""
            ];
            ScreenNote? original = null;
            for (int i=0; i<steps.Length; i++)
            {
                replay.BeginDrawing(i);
                await Wait(()=>progress.Count(e=>e.Stage==IntentStage.Begin) == i+1);
                if (original != null && bar.VisibleDrawing != original)
                    throw new InvalidOperationException("The current note flashed off during a spoken follow-up");
                replay.FinishDrawing(i,steps[i]);
                await Wait(()=>wire.Receipts == i+1);
                original ??= bar.VisibleDrawing as ScreenNote;
                if (original == null || bar.VisibleDrawing != original || original.NoteBounds.IsEmpty ||
                    original.Id <= 0 || bar.VisibleScene!.Items.Single().Id != original.Id ||
                    !bar.Highlighted || !bar.IsActive || bar.Ready || prompts != 0 || claims != 0)
                    throw new InvalidOperationException("A note was replaced, invisible or turned into input");
            }
            if (original is not { Text:"Ready", CurrentStyle:{ SizeStep:1, Color:MarkColor.Red },
                Placement:MarkPlacement.BottomLeft } || !wire.Outcomes.All(result=>result=="Pointed"))
                throw new InvalidOperationException("Lost a note edit across turns");

            bar.CancelLivePlan();
            if (bar.Highlighted || bar.VisibleDrawing != null || !bar.LivePanel.IsVisible || bar.CurrentViewSent)
                throw new InvalidOperationException("F8 did not retire the old note and its frame");
            await Wait(()=>bar.CurrentViewSent && !bar.CanSkip);
            replay.BeginDrawing(5);
            replay.FinishDrawing(5,steps[1]);
            await Wait(()=>wire.Receipts == 6);
            if (wire.Outcomes.Last() != "Rejected" || bar.Ready || bar.Highlighted || prompts != 0 || claims != 0)
                throw new InvalidOperationException("A follow-up revived a note after takeover");
            Console.WriteLine("PASS / continuous voice replay edits one note in place, with no input or revival after F8");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            bar.IntentChanged -= progress.Add;
            bar.ConfirmationAvailable -= Prompt;
            bar.DispatchStarted -= Applied;
        }
    }
}
