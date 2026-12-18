using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    internal TaskCue? ActiveTaskCue => ring?.Tag as TaskCue;
    internal event Action<TaskCue>? CuePainted;
    internal const int MoveNoticeMs=1050;
    internal bool CollaborationOpen => TaskStrip.Visibility == Visibility.Visible;
    internal event Action<Collaboration.Decision>? CollaborationStep;
    internal event Action<Collaboration.Decision>? CollaborationHandoff;
    internal event Action<Collaboration.Decision,Applied>? CollaborationReceipt;
    const int LeaveTaskKey = 0x474D;
    nint taskHandle;
    bool taskEscape,taskSkip;
    Func<nint,bool>? adoptDuringTask;
    TaskIntervention? taskControl;
    long resumeStamp;

    void ResumeObservation(object sender,RoutedEventArgs e)
    {
        if (CollaborationOpen && IsVisible && TaskResume.IsEnabled && TaskForeground())
        {
            taskControl?.Resume(resumeStamp);
        }
    }

    bool TaskForeground()
    {
        var owner=GetForegroundWindow();
        return Activating(owner) || target.Visible && (TargetIsFront(owner) || owner==taskHandle)
            || adoptDuringTask?.Invoke(owner)==true;
    }

    void LeaveTask(object sender, RoutedEventArgs e) => Close();

    nint TaskKey(nint hwnd,int message,nint id,nint data,ref bool handled)
    {
        if (message==0x0312 && id==StopTurnKey && taskSkip && CollaborationOpen)
        {
            handled=true;
            // F8 vetoes even a resume currently being decoded. Advance
            // the generation on every non-repeated manual intervention.
            taskControl?.Pause();
        }
        if (message==0x0312 && id==LeaveTaskKey && CollaborationOpen)
        {
            handled=true;
            Close();
        }
        return 0;
    }

    void EndTaskSkip()
    {
        if (taskSkip && taskHandle!=0) UnregisterHotKey(taskHandle,StopTurnKey);
        taskSkip=false;
    }

    void EndTaskKeys()
    {
        if (taskHandle==0) return;
        if (taskEscape) UnregisterHotKey(taskHandle,LeaveTaskKey);
        EndTaskSkip();
        HwndSource.FromHwnd(taskHandle)?.RemoveHook(TaskKey);
        taskHandle=0;
    }

    void BeginTaskStrip(nint host)
    {
        taskHandle=host;
        HwndSource.FromHwnd(host).AddHook(TaskKey);
        taskEscape=RegisterHotKey(host,LeaveTaskKey,0x4000,0x1b);
        if (!taskEscape) throw new LocalMiss("Esc 被其他程序占用，未开始协作。");
        if (voiceInTask) taskSkip=RegisterHotKey(host,StopTurnKey,0x4000,0x77);
        ComposerCard.Visibility=Visibility.Collapsed;
        // The task strip takes over the microphone indicator and stop key.
        // Do not leave a second, orphaned notice below the hidden composer.
        LivePanel.Visibility=Visibility.Collapsed;
        TaskStrip.Visibility=Visibility.Visible;
        providerTick=null;
        lastWrite=null;
        FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    void TaskStatus(string title,string detail)
    {
        TaskTitle.Text=title;
        TaskDetail.Text=detail;
        TaskDetail.Visibility=detail.Length>0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // A voice handoff is already authorized for desktop preview. A typed
    // goal gets its own preview, never inherited from microphone permissions.
    async Task RunSpokenTaskAsync(string goal,CloudProfile profile,TaskIntervention control,CancellationToken ct)
    {
        if (control.TrackPlanner is { } live)
        {
            var report=await RunCollaborationAsync(goal,live.ProposeAsync,ct,control:control);
            await live.CompleteAsync(report,ct);
            return;
        }
        // The installed voice path may only continue on its original RTC
        // peer. A missing track planner cannot silently create a WSS session.
        if (voiceEntry) throw new InvalidOperationException("Missing live peer");
        await using var planner=NewPlanner(profile,ct);
        await RunCollaborationAsync(goal,planner.ProposeAsync,planner.Token,control:control);
    }

    static QwenCollaboration.Continuous NewPlanner(CloudProfile profile,CancellationToken ct) =>
        new(()=>
        {
            var session=new ProviderSession(profile);
            return new(session.Wire,session.ConnectAsync,session);
        },ct);

    async Task StartContinuousAsync(string goal,CloudProfile? voice=null)
    {
        if (!IsVisible || dispatch.Busy || RequireFreshReview)
        {
            Hint.Text="请先核对上一步的结果。";
            return;
        }
        var profile=voice ?? CloudProfile.ForDesktop();
        if (profile==null || profile.IsMoss)
        {
            Cancel("按 Esc 回到悬浮条，点「配置」完成语音设置。");
            return;
        }
        Cancel("正在准备协作…");
        using var source=new CancellationTokenSource();
        request=source;
        var ct=source.Token;
        try
        {
            if (target.Desktop) ExcludeControls();
            if (voice==null)
            {
                var selected=target;
                var frame=await Task.Run(()=>selected.Background ? DesktopScreen.Capture() :
                    WindowFrame.Capture(selected),ct).WaitAsync(TimeSpan.FromSeconds(5),ct);
                bool Current()=>request==source && IsVisible && IsActive && selected==target &&
                    !ct.IsCancellationRequested && (selected.Background ? DesktopScreen.IsCurrent(frame) : frame.IsClientCurrent(selected));
                if (!Current() || Review(frame,profile,ShareMode.Continuous,Permission.Preview,Current)==null || !Current())
                {
                    if (request==source) Cancel("已取消协作");
                    return;
                }
            }
            request=null;
            await using var planner=NewPlanner(profile,ct);
            await RunCollaborationAsync(goal,planner.ProposeAsync,planner.Token);
        }
        catch (Exception ex)
        {
            if (!IsVisible) return;
            StepFailed?.Invoke(ex);
            var reason=ex switch
            {
                BoardException or DesktopDispatch.InputChanged or LocalMiss => ex.Message,
                OperationCanceledException => "已停止，未执行后续操作。",
                _ => "暂时无法继续，请检查当前窗口和连接。"
            };
            if (CollaborationOpen) TaskStatus("协作已停止",reason);
            else Hint.Text=reason;
        }
        finally
        {
            if (request==source) request=null;
            if (!CollaborationOpen) EndFollowing();
        }
    }

    internal async Task<Collaboration.Report> RunCollaborationAsync(string goal,
        Func<Collaboration.Turn,byte[],Action,CancellationToken,Task<Collaboration.Decision?>> propose,
        CancellationToken token,Func<CollaborationView,byte[]>? restrict=null,TaskIntervention? control=null)
    {
        if (request!=null || !IsVisible || dispatch.Busy || RequireFreshReview || CollaborationOpen)
            throw new InvalidOperationException("Another desktop action is active");
        using var source=CancellationTokenSource.CreateLinkedTokenSource(token);
        request=source;
        var ct=source.Token;
        var host=taskHandle=new WindowInteropHelper(this).Handle;
        CollaborationView? seen=null;
        BrowserControls.Settings? page=null;
        bool visited=false, opened=false, rechecking=false, waitingForUser=false;
        bool spoken=control!=null;
        control??=new TaskIntervention();
        string? explicitWait=null;
        EditorDraft? draft=null;
        bool mayRebase=false;
        // A pixel receipt confirms one move. A fresh observation on the same
        // page must still confirm a human turn before we offer the handoff.
        Collaboration.Decision? verifiedMove=null;
        string? closingLabel=null;
        char? playing=Collaboration.AssistantSide(goal);
        bool here=Collaboration.CurrentBoard(goal);
        var subject=Rect.Empty;
        bool leaveResult=false;
        long observed=control.Revision;
        bool Interrupted()=>!control.Current(observed);
        string StopHint()=>!spoken ? "按 Esc 随时结束" : "随时说「暂停」 · Esc 结束";
        string Sides()=>playing=='W' ? "你执黑，我执白" : "我执黑，你执白";
        BoardTurn? BoardAt(CollaborationView? view) =>
            playing is { } side && view?.Page is { } current && (view.Board!=null || current.Result!=null)
            ? new(side,current.Turn,current.Result,view.Board?.Grid) : null;
        // Only an approved full-desktop conversation can cross surfaces.
        // A window-bound fixture, board or unresolved dispatch stays scoped.
        bool AdoptUserWindow(nint owner)
        {
            if (owner==host || !IsVisible || request!=source || ct.IsCancellationRequested ||
                !voiceInTask || control.TrackPlanner==null || playing!=null || restrict!=null ||
                !target.Desktop || dispatch.Busy || RequireFreshReview || !DesktopScreen.CanInteract()) return false;
            // Alt+Tab can briefly leave no foreground HWND. Win+D can
            // transfer focus to the shell. Neither is a desktop write target.
            if (owner!=0 && (GetWindowThreadProcessId(owner,out var pid)==0 || pid==Environment.ProcessId)) return false;
            DesktopTarget next;
            try { next=DesktopTarget.ForDesktop(owner); }
            catch (InvalidOperationException) { return false; }
            if (!next.Visible || owner!=GetForegroundWindow() ||
                next.Background && owner!=0 && owner!=GetShellWindow() && owner!=next.Handle) return false;
            if (target.Background && next.Background && control.Paused) return true;
            // No text prefix, control handle or proposed click transfers to
            // the new app. Keep the goal and verified progress, then wait
            // for explicit handback before the first new video observation.
            explicitWait=next.Background ? "切换应用后，说「继续」" : "已切换窗口，等你继续";
            control.Pause();
            CloseOverlay();
            draft=null;
            mayRebase=false;
            waitingForUser=false;
            opened=false;
            guideBounds=null;
            AdoptForeground(next);
            return true;
        }

        void OnControl()
        {
            void Changed()
            {
                if (ct.IsCancellationRequested || request!=source || !IsVisible) return;
                bool paused=control.Paused;
                if (spoken)
                {
                    TaskMic.ToolTip=paused ? "画面已暂停，麦克风仍在听。说「继续」重新查看。" : "语音和画面协作中 · 按 Esc 结束";
                    System.Windows.Automation.AutomationProperties.SetName(TaskMic,paused ? "暂停看屏，仍在听" : "桌面语音协作中");
                }
                // Re-arm the manual control for this hold only.
                TaskResume.IsEnabled=false;
                resumeStamp=control.Revision;
                if (paused)
                {
                    CloseOverlay();
                    TaskStatus(explicitWait??"协作已暂停",spoken ? "说「继续」或直接改口 · Esc 结束" : "点「继续」后重新查看 · Esc 结束");
                    TaskResume.IsEnabled=true;
                }
                else
                {
                    explicitWait=null;
                    TaskStatus("正在重新查看","按 Esc 随时结束");
                }
                FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            }
            if (Dispatcher.CheckAccess()) Changed();
            else Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,Changed);
        }

        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (request!=source || !IsVisible || !TaskForeground() || !DesktopScreen.CanInteract())
                throw new OperationCanceledException();
        }

        void Current()
        {
            Check();
            control.CheckObservation(observed);
            if (seen==null || seen.Target!=target || dispatch.Busy || seen.Stamp!=TaskStamp() ||
                !target.Background && seen.Frame?.IsClientCurrent(target)!=true)
                throw new LocalMiss("窗口发生变化，已停止本次协作。");
        }

        async Task<CollaborationView> Read(CancellationToken cancel)
        {
            var selected=target;
            int retry=0;
            while (true)
            {
                Check();
                control.CheckObservation(observed);
                try
                {
                    // Accessibility can take longer to initialize on the
                    // first cold browser tab. Never retry a timed-out input.
                    int seconds=opened && !visited ? 12 : 5;
                    var frame=await Task.Run(()=>CollaborationView.Read(selected,dispatch.ScreenRevision,
                        visited,restrict!=null,cancel,offerExisting:playing!=null && !opened && !visited,
                        boundExisting:page?.Existing==true,inspectBoard:playing!=null),cancel).WaitAsync(TimeSpan.FromSeconds(seconds),cancel);
                    Check();
                    control.CheckObservation(observed);
                    if (here && frame.Board==null && frame.Page?.Result==null)
                        throw new LocalMiss("请在当前页选择本机双人模式，完整显示 15×15 木色棋盘。");
                    if (page!=null && (frame.Page?.DocumentId!=page.DocumentId || frame.Page.Existing!=page.Existing ||
                        frame.Page.Scope!=page.Scope ||
                        frame.Page.Viewport!=page.Viewport)) throw new LocalMiss("当前标签页发生变化。");
                    return frame;
                }
                catch (CollaborationView.Moving ex) when (ex.InputChanged && waitingForUser)
                {
                    // A person can aim or keep typing throughout a wait.
                    // Never publish an image captured across their input.
                    retry=0;
                    await Task.Delay(120,cancel);
                }
                catch (Exception ex) when (retry<7 && ex is BoardException or CollaborationView.Moving)
                {
                    retry++;
                    await Task.Delay(120,cancel);
                }
            }
        }

        async Task<bool> WaitStillCurrent(CancellationToken cancel)
        {
            if (Interrupted()) return false;
            var proposed=seen!;
            waitingForUser=true;
            // A click from another device or automation need not advance
            // LastInputInfo. Re-observe before showing a delayed invitation.
            var now=await Read(cancel);
            return !Interrupted() && now.Equivalent(proposed);
        }

        // Do not drive a second model call from a compositor tick. Sampling
        // while the planner thinks can only invalidate the pending proposal.
        async Task<bool> StillCurrent(CancellationToken cancel)
        {
            if (Interrupted() || seen==null) return false;
            Current();
            var original=seen;
            try
            {
                var sample=await Task.Run(()=>CollaborationView.Read(original.Target,dispatch.ScreenRevision,
                    false,false,cancel,inspectBoard:false),cancel).WaitAsync(TimeSpan.FromSeconds(5),cancel);
                Check();
                return !Interrupted() && original.Equivalent(sample);
            }
            catch (CollaborationView.Moving) { return false; }
        }

        async Task<Collaboration.View> Observe(CancellationToken cancel)
        {
            if (observed!=control.Revision)
            {
                // A manual Continue can give the non-activating strip focus.
                // The only permissible return is to our same task window.
                observed=control.Revision;
                mayRebase=true;
                if (!target.Background && GetForegroundWindow()==host && !SetForegroundWindow(target.Handle))
                    throw new LocalMiss("请切回原窗口再继续。");
                seen=null;
                verifiedMove=null;
            }
            var next=await Read(cancel);
            // BoardMove has already seen the exact visual change twice.
            // A third, independently scoped read with the new turn is enough
            // to let the user act. Other changes still need to settle.
            bool confirmed=verifiedMove!=null && BoardAt(seen) is { } before &&
                BoardAt(next)?.ConfirmsHandoff(before,verifiedMove)==true;
            if (!confirmed && seen!=null && !next.Equivalent(seen))
            {
                if (waitingForUser && !Interrupted())
                {
                    CloseOverlay();
                    TaskStatus(next.Page?.Result!=null ? "正在核对结果" :
                        next.Board!=null ? "正在看棋盘" : "正在看你的修改",StopHint());
                }
                // Do not interrupt a long edit just because it crossed an
                // animation timeout. Wait for both pixels and input to settle.
                bool editing=waitingForUser && next.Page==null;
                for (int retry=0;;retry++)
                {
                    await Task.Delay(editing ? 350 : 115,cancel);
                    var stable=await Read(cancel);
                    if ((!editing || next.Tick==stable.Tick) && next.Equivalent(stable)) { next=stable; break; }
                    next=stable;
                    if (!editing && retry==9) throw new LocalMiss("画面仍在变化，请稍后再试。");
                }
            }
            if (!confirmed) verifiedMove=null;
            // Deduplicate while waiting. A rejected proposal must get the
            // newly sampled image and input timestamp even on the same board.
            if (!rechecking && seen!=null && next.Equivalent(seen)) next=seen with { Tick=next.Tick };
            rechecking=false;
            seen=next;
            Current();
            if (seen.Page!=null) { visited=true; page=seen.Page; }
            if (closingLabel!=null && BoardTurn.ResultLabel(seen.Page?.Result)!=closingLabel)
                throw new LocalMiss("结束提示已变化，请核对结果。");
            if (seen.Board!=null)
            {
                var area=new Rect(seen.Board.Position(new(0,0)),seen.Board.Position(new(14,14)));
                double border=area.Width/14;
                area.Inflate(border,border);
                subject=area;
                guideBounds=[area];
                anchor=new Point(area.X+area.Width/2,WorkArea(target.Handle).Top+3);
                SchedulePosition();
            }
            var image=restrict!=null ? restrict(seen) : seen.PlanningImage();
            // The board adapter can reconstruct all occupied points and
            // the current turn without retaining previous screenshots.
            var role=playing switch { 'W'=>"助手执白，用户执黑。", 'B'=>"助手执黑，用户执白。", _=>"" };
            if (BoardAt(seen) is { } evidence)
            {
                return new(image,seen.Facts+role,true) { Evidence=evidence,WaitStillCurrent=WaitStillCurrent,Conflict=step=>
                {
                    string? conflict=evidence.Conflict(step);
                    rechecking=conflict!=null;
                    return conflict;
                }};
            }
            bool monitored=playing==null && restrict==null && !seen.Target.Background;
            return new(image,seen.Facts+role)
            {
                StillCurrent=monitored ? StillCurrent : null,
                WaitStillCurrent=monitored ? null : WaitStillCurrent
            };
        }

        void Comment(string text,DesktopMatch? move=null,bool waiting=false)
        {
            if (seen?.Frame is not { Scope:{ } scope } frame) return;
            var available=seen.Page?.Viewport ?? scope.Client;
            var caption=new TaskCue(text,frame,available,subject,move);
            caption.Painted+=cue=>
            {
                CuePainted?.Invoke(cue);
                // Keep the complete instruction in the bar if the page has
                // no clear margin. Once it is actually legible on the page,
                // the bar only needs to show whose turn it is and how to stop.
                if (waiting && seen.Board!=null)
                    Dispatcher.BeginInvoke(()=>
                    {
                        if (request==source && IsVisible && !Interrupted() && ActiveTaskCue==cue && !cue.ScreenBounds.IsEmpty)
                            TaskStatus("轮到你了",!spoken ? "按 Esc 结束对局" : "语音协作中 · Esc 结束");
                    });
            };
            DrawOverlay(frame.Bounds,caption,move==null ? null : [move]);
        }

        void Handoff(Collaboration.Decision move)
        {
            Check();
            if (Interrupted()) return;
            Current();
            if (!ReferenceEquals(move,verifiedMove) || seen?.Board==null)
                throw new LocalMiss("棋盘已变化，请核对当前回合。");
            verifiedMove=null;
            waitingForUser=true;
            TaskStatus("轮到你了",StopHint());
            Comment("轮到你了。",waiting:true);
            CollaborationHandoff?.Invoke(move);
        }

        void Display(Collaboration.Decision step)
        {
            Check();
            if (Interrupted()) return;
            Current();
            verifiedMove=null;
            waitingForUser=step.Waiting;
            if (step.Waiting) mayRebase=true;
            switch (step.Action)
            {
                case "await_user":
                    explicitWait=step.Value;
                    TaskStatus(step.Value,spoken ? "说「继续」或点继续" : "点「继续」后重新查看");
                    break;
                case "wait":
                    TaskStatus("等你操作",step.Value);
                    Comment(step.Value,waiting:true);
                    break;
                case "finish":
                    TaskStatus("协作完成",step.Value);
                    Comment(step.Value);
                    leaveResult=true;
                    break;
                case "blocked": TaskStatus("协作已停止",step.Value+" · 调整后请重新开始"); break;
                case "open_app" when playing!=null: TaskStatus("正在打开浏览器",Sides()+" · Esc 结束"); break;
                case "visit": TaskStatus("正在打开棋盘",step.Value); break;
                case "select": TaskStatus(step.Value=="与朋友对战" ? "切换到双人模式" : "正在设置棋盘",step.Value); break;
                default: TaskStatus(step.Command!.Label,"按 Esc 可随时结束"); break;
            }
            CollaborationStep?.Invoke(step);
        }

        Outcome PauseAction(Collaboration.Decision step,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            CloseOverlay();
            Current();
            if (!Interrupted()) control.Pause();
            CollaborationReceipt?.Invoke(step,new(Outcome.Stale,""));
            return Outcome.Stale;
        }

        async Task<Outcome> Act(Collaboration.Decision step,CancellationToken cancel)
        {
            Current();
            if (Interrupted()) return Outcome.Stale;
            var view=seen!;
            var selected=target;
            var command=step.Command;
            if (view.Tick is not { } tick) return Outcome.Stale;
            if (tick!=LastInputTick()) return PauseAction(step,cancel);
            DesktopMatch? match=null;
            bool launch=command?.ChangesForeground==true;
            if (launch)
            {
                if (here || !selected.Desktop || playing!=null && (opened || visited)) return Outcome.Rejected;
                var (choices,application)=await Task.Run(()=>ResolveSwitch(command!,cancel),cancel).WaitAsync(cancel);
                if (command!.Action==DesktopAction.Switch)
                {
                    if (playing!=null || choices.Length!=1 || choices[0].Handle==selected.Handle) return Outcome.Rejected;
                }
                else if (application?.CanPreview!=true || choices.Length>1) return Outcome.Rejected;
                match=new(command!,target.Frame,target.Frame,[],Mechanism.Switch)
                    { Application=application,Destination=choices.SingleOrDefault(),RequireUniqueDestination=true };
            }
            else if (step.Action is "select" or "visit")
            {
                if (here || view.Page?.Existing==true || !BrowserWindow.IsBrowser(selected,true) || step.Action=="visit" && visited ||
                    step.Action=="select" && (view.Page==null || view.Board!=null || view.Page.Result!=null))
                    return Outcome.Rejected;
            }
            else if (view.Page!=null)
            {
                if (view.Board is not { } board || command?.Action!=DesktopAction.Click ||
                    BoardPoint.Parse(command.Value) is not { Color:{ } color } cell ||
                    playing!=null && playing!=color || (color=='W' ? "白方回合" : "黑方回合")!=view.Page.Turn)
                    return Outcome.Rejected;
                playing=color;
                match=board.Locate(cell,command);
            }
            else
            {
                if (selected.Background || command==null || view.Frame==null) return Outcome.Rejected;
                EditorDraft? verified=null;
                if (command.ContinuesText)
                {
                    if (draft==null) return Outcome.Rejected;
                    var prior=draft;
                    verified=await Task.Run(()=>prior.TryContinue(selected,cancel),cancel)
                        .WaitAsync(TimeSpan.FromSeconds(3),cancel);
                    if (verified==null || !mayRebase && !ReferenceEquals(verified,prior) ||
                        command.Action==DesktopAction.ReplaceLast && !verified.Draft.CanReplaceLast)
                    {
                        draft=null;
                        throw new LocalMiss("编辑内容或插入点已变化，保留你的修改。");
                    }
                    draft=verified;
                }
                var native=await Task.Run(()=>selected.Locate(command,cancel,verified),cancel).WaitAsync(TimeSpan.FromSeconds(5),cancel);
                Current();
                if (tick!=LastInputTick()) return PauseAction(step,cancel);
                if (native.ReadOnly || native.Board!=null) return Outcome.Rejected;
                if (native.AlreadySet) return Outcome.Duplicate;
                if (!native.CanRunWithConsent)
                {
                    if (command.Action!=DesktopAction.Click || playing!=null || !spoken || control.TrackPlanner==null)
                        return Outcome.Rejected;
                    // A button with arbitrary effects belongs to the user.
                    // Avoid a generic invocation or a fabricated success.
                    explicitWait=$"请你点击「{command.Value}」";
                    draft=null;
                    CloseOverlay();
                    control.Pause();
                    return Outcome.Pointed;
                }
                match=new WindowStepGuard(view.Frame,[],view.Stamp).Bind(native);
            }
            Current();
            if (tick!=LastInputTick()) return PauseAction(step,cancel);
            if (Interrupted()) return Outcome.Stale;
            var expected=observed;
            var evidence=new DesktopDispatch.PreviewInput(tick,()=>!control.Current(expected) ? null : LastInputTick());
            int preview=PreviewMs;
            if (match?.Board!=null && BoardPoint.Parse(match.Command.Value) is { } move)
            {
                // The preview and the input use the very same model point.
                // Give the message a full reading interval after layout.
                var line=$"我下 {move.Cell}。";
                string stopHint=!spoken ? "移动鼠标暂停 · Esc 结束" : "说「暂停」 · Esc 结束";
                TaskStatus(line,stopHint);
                Comment(line,match);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Current();
                if (ActiveTaskCue?.FirstPaint>0) TaskStatus("准备落子",stopHint);
                preview=Math.Max(MoveNoticeMs,preview);
            }
            else
            {
                if (match!=null && !launch)
                    DrawOverlay(match.Frame,new DesktopMarker(MarkerShape.Box,match),[match]);
            }
            long until=Environment.TickCount64+preview;
            while (until>Environment.TickCount64)
            {
                await Task.Delay((int)Math.Clamp(until-Environment.TickCount64,1,50),cancel);
                if (!evidence.Current) return PauseAction(step,cancel);
            }
            CloseOverlay();
            Current();
            if (!evidence.Current) return PauseAction(step,cancel);
            if (Interrupted()) return Outcome.Stale;
            if (!launch && GetForegroundWindow()!=selected.Handle) return Outcome.Stale;
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(step.Action=="visit" ? 22 : 8));
            Applied receipt;
            try
            {
                if (launch)
                {
                    if (GetForegroundWindow()!=host && (!TaskForeground() || !SetForegroundWindow(host))) return Outcome.Stale;
                    receipt=await ActivateWindow(match!,null,evidence,cancel);
                    opened=receipt.Outcome==Outcome.Done;
                }
                else
                {
                    if (match?.Board==null)
                    {
                        var fresh=await Read(cancel);
                        if (!evidence.Current) return PauseAction(step,cancel);
                        if (!view.Equivalent(fresh)) return Outcome.Stale;
                    }
                    Current();
                    if (Interrupted()) return Outcome.Stale;
                    receipt=await dispatch.RunAsync(ticket=>step.Action switch
                    {
                        "visit" => BrowserControls.Visit(selected,ticket),
                        "select" => BrowserControls.Select(selected,step.Value,ticket),
                        _ when match!.Board!=null => BoardMove.Play(selected,match,selected.Handle,tick,ticket,true),
                        _ => selected.Commit(match!,selected.Handle,tick,ticket)
                    },limit.Token,dispatchSession,match!=null && DispatchStarted is { } started ? ()=>started(match) : null,
                        view.Stamp.Revision,evidence);
                    if (step.Action=="visit" && receipt.Outcome==Outcome.Done) visited=true;
                }
            }
            catch (DesktopDispatch.InputChanged)
            {
                // An exception from a claimed ticket becomes Unknown. Only
                // the pre-claim race may return here and wait for handback.
                return PauseAction(step,cancel);
            }
            // A claimed UIA call may outlive this bar. Record uncertainty
            // before any visibility, cancellation or foreground check.
            if (receipt.Outcome==Outcome.Unverified) RequireFreshReview=true;
            Check();
            mayRebase=false;
            draft=receipt.Outcome==Outcome.Done && match!=null ? match.Edit?.Verified(match) : null;
            if (receipt.Outcome==Outcome.Done && match?.Board!=null &&
                BoardPoint.Parse(step.Value) is { Color:{ } colorPlayed } placed)
            {
                if (receipt.BoardEvidence is BoardEvidence.ResultOnly or BoardEvidence.MoveList)
                {
                    // A banner on a covered board authorizes a final read
                    // only. Never let it lead to another mouse gesture.
                    closingLabel=colorPlayed=='W' ? "白方获胜！" : "黑方获胜！";
                    if (!Interrupted()) TaskStatus("正在核对结果","按 Esc 结束对局");
                }
                else if (receipt.BoardEvidence==BoardEvidence.Pixels)
                {
                    waitingForUser=true;
                    verifiedMove=step;
                    if (!Interrupted()) TaskStatus($"已下 {placed.Cell}",!spoken ? "按 Esc 结束对局" : "语音协作中 · Esc 结束");
                }
            }
            CollaborationReceipt?.Invoke(step,receipt);
            if (receipt.Outcome==Outcome.Done && receipt.BoardEvidence==BoardEvidence.None) await Task.Delay(160,cancel);
            return receipt.Outcome;
        }

        try
        {
            Check();
            BeginTaskStrip(host);
            if (playing!=null) TaskStatus("准备和你下五子棋",Sides()+" · Esc 结束");
            else TaskStatus("正在查看当前窗口",StopHint());
            taskControl=control;
            if (control.TrackPlanner!=null && playing==null && restrict==null) adoptDuringTask=AdoptUserWindow;
            control.Changed+=OnControl;
            if (control.Paused) OnControl();
            if (!target.Background && GetForegroundWindow()!=target.Handle && !SetForegroundWindow(target.Handle))
                throw new LocalMiss("无法切回原窗口。");
            var report=await Collaboration.RunAsync(goal,Observe,(turn,jpeg,cancel)=>
            {
                Current();
                CloseOverlay();
                if (turn.Reconsidering) TaskStatus(playing==null ? "正在重新核对" : "正在重新核对棋盘",StopHint());
                else if (seen?.Page?.Result!=null) TaskStatus("正在核对结果",StopHint());
                // Legacy proposals omit wait_after. Let the player move as
                // soon as the page confirms their turn, even while the model
                // considers its next wait. A late wait is revalidated above.
                else if (verifiedMove!=null) TaskStatus("轮到你了",StopHint());
                else if (seen?.Board!=null) TaskStatus("正在看棋盘",Sides()+" · Esc 结束");
                else if (playing!=null) TaskStatus(seen?.Page!=null ? "正在检查对局设置" :
                    opened ? "浏览器已打开" : "准备和你下五子棋",Sides()+" · Esc 结束");
                else TaskStatus("正在查看当前窗口",StopHint());
                return propose(turn,jpeg,Current,cancel);
            },Act,Display,ct,control,Handoff);
            if (report.Reason is not (Collaboration.Stop.Finished or Collaboration.Stop.Blocked))
                TaskStatus("协作已停止",report.Reason switch
                {
                    Collaboration.Stop.Limit => "需要更多步骤，请重新开始。",
                    Collaboration.Stop.Unverified => "请核对当前结果，不会重复操作。",
                    Collaboration.Stop.Unchanged => "画面没有变化，请确认当前窗口。",
                    _ => "没能确定下一步，请换个说法再试。"
                });
            return report;
        }
        finally
        {
            adoptDuringTask=null;
            control.Changed-=OnControl;
            taskControl=null;
            // A result strip still owns Escape, but no task can consume F8.
            // Normal listening reclaims that key only after a successful reset.
            EndTaskSkip();
            TaskResume.IsEnabled=false;
            draft=null;
            if (!leaveResult) CloseOverlay();
            if (request==source) request=null;
            if (!CollaborationOpen) EndTaskKeys();
        }
    }
}
