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
    internal event Action<Collaboration.Decision,Applied>? CollaborationReceipt;
    const int LeaveTaskKey = 0x474D;
    nint taskHandle;
    bool taskEscape;
    TaskCompletionSource? resumeObservation;
    TaskIntervention? taskControl;
    long resumeStamp;

    void ResumeObservation(object sender,RoutedEventArgs e)
    {
        if (CollaborationOpen && IsVisible && TaskResume.IsEnabled && TaskForeground())
        {
            if (taskControl!=null) taskControl.Resume(resumeStamp);
            else resumeObservation?.TrySetResult();
        }
    }

    bool TaskForeground()
    {
        var owner=GetForegroundWindow();
        return Activating(owner) || target.Visible && (TargetIsFront(owner) || owner==taskHandle);
    }

    void LeaveTask(object sender, RoutedEventArgs e) => Close();

    nint TaskKey(nint hwnd,int message,nint id,nint data,ref bool handled)
    {
        if (message==0x0312 && id==LeaveTaskKey && CollaborationOpen)
        {
            handled=true;
            Close();
        }
        return 0;
    }

    void EndTaskKeys()
    {
        if (taskHandle==0) return;
        if (taskEscape) UnregisterHotKey(taskHandle,LeaveTaskKey);
        HwndSource.FromHwnd(taskHandle)?.RemoveHook(TaskKey);
        taskHandle=0;
    }

    void BeginTaskStrip(nint host)
    {
        taskHandle=host;
        HwndSource.FromHwnd(host).AddHook(TaskKey);
        taskEscape=RegisterHotKey(host,LeaveTaskKey,0x4000,0x1b);
        if (!taskEscape) throw new LocalMiss("Esc 被其他程序占用，未开始协作。");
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
            Cancel("按 Esc 回到悬浮条，点击「配置」填写 API Key。");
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
        bool visited=false, opened=false, resumed=false, rechecking=false, waitingForPlayer=false;
        // Show a confirmed click immediately even while the planner is
        // still considering its next wait. Only it may issue that wait.
        string? justPlayed=null,closingLabel=null;
        char? playing=Collaboration.AssistantSide(goal);
        bool here=Collaboration.CurrentBoard(goal);
        var subject=Rect.Empty;
        bool leaveResult=false;
        long observed=control?.Revision ?? 0;
        bool Interrupted()=>control?.Current(observed)==false;
        void OnControl()
        {
            void Changed()
            {
                if (ct.IsCancellationRequested || request!=source || !IsVisible || control==null) return;
                bool paused=control.Paused;
                // Re-arm the manual control for this hold only.
                TaskResume.IsEnabled=false;
                resumeStamp=control.Revision;
                if (paused)
                {
                    CloseOverlay();
                    TaskStatus("协作已暂停","说「继续」或「结束协作」");
                    TaskResume.IsEnabled=true;
                }
                else TaskStatus("正在重新查看","按 Esc 随时结束");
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
                try
                {
                    // Accessibility can take longer to initialize on the
                    // first cold browser tab. Never retry a timed-out input.
                    int seconds=opened && !visited ? 12 : 5;
                    var frame=await Task.Run(()=>CollaborationView.Read(selected,dispatch.ScreenRevision,
                        visited,restrict!=null,cancel,offerExisting:playing!=null && !opened && !visited,
                        boundExisting:page?.Existing==true),cancel).WaitAsync(TimeSpan.FromSeconds(seconds),cancel);
                    Check();
                    if (here && frame.Board==null && frame.Page?.Result==null)
                        throw new LocalMiss("请在当前页选择本机双人模式，完整显示 15×15 木色棋盘。");
                    if (page!=null && (frame.Page?.DocumentId!=page.DocumentId || frame.Page.Existing!=page.Existing ||
                        frame.Page.Scope!=page.Scope ||
                        frame.Page.Viewport!=page.Viewport)) throw new LocalMiss("当前标签页发生变化。");
                    return frame;
                }
                catch (CollaborationView.Moving ex) when (ex.InputChanged && waitingForPlayer)
                {
                    // Let the player aim for as long as the task is active.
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

        async Task<Collaboration.View> Observe(CancellationToken cancel)
        {
            if (control!=null && observed!=control.Revision)
            {
                // A manual Continue can give the non-activating strip focus.
                // The only permissible return is to our same task window.
                observed=control.Revision;
                if (!target.Background && GetForegroundWindow()==host && !SetForegroundWindow(target.Handle))
                    throw new LocalMiss("请切回原窗口再继续。");
                seen=null;
            }
            var next=await Read(cancel);
            if (seen!=null && !next.Equivalent(seen))
            {
                // Ignore an intermediate animation or partially typed value.
                for (int retry=0;retry<10;retry++)
                {
                    await Task.Delay(115,cancel);
                    var stable=await Read(cancel);
                    if (next.Equivalent(stable)) { next=stable; break; }
                    next=stable;
                    if (retry==9) throw new LocalMiss("画面仍在变化，请稍后再试。");
                }
            }
            // Deduplicate while waiting. A rejected proposal must get the
            // newly sampled image and input timestamp even on the same board.
            if (!rechecking && seen!=null && next.Equivalent(seen)) next=seen;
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
            var fresh=resumed;
            resumed=false;
            if (playing is { } side && seen.Page is { } current && (seen.Board!=null || current.Result!=null))
            {
                var evidence=new BoardTurn(side,current.Turn,current.Result,seen.Board?.Grid);
                return new(image,seen.Facts+role,true,fresh) { Conflict=step=>
                {
                    string? conflict=evidence.Conflict(step);
                    rechecking=conflict!=null;
                    return conflict;
                }};
            }
            return new(image,seen.Facts+role,false,fresh);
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
                        if (request==source && IsVisible && ActiveTaskCue==cue && !cue.ScreenBounds.IsEmpty)
                            TaskStatus("轮到你了",control==null ? "按 Esc 结束对局" : "语音协作中 · Esc 结束");
                    });
            };
            DrawOverlay(frame.Bounds,caption,move==null ? null : [move]);
        }

        void Display(Collaboration.Decision step)
        {
            Current();
            if (Interrupted()) return;
            justPlayed=null;
            waitingForPlayer=step.Waiting && seen?.Board!=null;
            switch (step.Action)
            {
                case "wait":
                    TaskStatus("等你操作",step.Value);
                    Comment(step.Value,waiting:true);
                    break;
                case "finish":
                    TaskStatus("协作完成",step.Value);
                    Comment(step.Value);
                    leaveResult=true;
                    break;
                case "blocked": TaskStatus("需要你帮忙",step.Value); break;
                case "visit": TaskStatus("正在访问",step.Value); break;
                case "select": TaskStatus("选择选项",step.Value); break;
                default: TaskStatus(step.Command!.Label,"按 Esc 可随时结束"); break;
            }
            CollaborationStep?.Invoke(step);
        }

        async Task<Outcome> PauseMove(Collaboration.Decision step,CancellationToken cancel)
        {
            // The user moved during inference or preview. Retire the point
            // before offering to resume. Resume only authorizes a new look.
            CloseOverlay();
            Current();
            if (control!=null)
            {
                if (!Interrupted()) control.Pause();
                CollaborationReceipt?.Invoke(step,new(Outcome.Stale,""));
                return Outcome.Stale;
            }
            var gate=resumeObservation=new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskStatus("已暂停落子","继续后会重新看棋盘");
            TaskResume.IsEnabled=true;
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            CollaborationReceipt?.Invoke(step,new(Outcome.Stale,""));
            try { await gate.Task.WaitAsync(cancel); }
            finally
            {
                resumeObservation=null;
                TaskResume.IsEnabled=false;
                if (IsVisible) FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            }
            cancel.ThrowIfCancellationRequested();
            Current();
            if (GetForegroundWindow()!=target.Handle && !SetForegroundWindow(target.Handle))
                throw new LocalMiss("请切回棋盘再继续。");
            seen=null;
            resumed=true;
            return Outcome.Stale;
        }

        async Task<Outcome> Act(Collaboration.Decision step,CancellationToken cancel)
        {
            Current();
            if (Interrupted()) return Outcome.Stale;
            var view=seen!;
            var selected=target;
            var command=step.Command;
            DesktopMatch? match=null;
            bool launch=command?.Action==DesktopAction.OpenApp;
            if (launch)
            {
                if (here || !selected.Desktop || opened || visited) return Outcome.Rejected;
                var (choices,application)=await Task.Run(()=>ResolveSwitch(command!,cancel),cancel).WaitAsync(cancel);
                if (application?.CanPreview!=true || choices.Length>1) return Outcome.Rejected;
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
                var native=await Task.Run(()=>selected.Locate(command,cancel),cancel).WaitAsync(TimeSpan.FromSeconds(5),cancel);
                if (!native.CanRunWithConsent || native.AlreadySet || native.ReadOnly || native.Board!=null)
                    return Outcome.Rejected;
                match=new WindowStepGuard(view.Frame,[],view.Stamp).Bind(native);
            }
            Current();
            if (view.Tick is not { } tick) return Outcome.Stale;
            if (tick!=LastInputTick()) return match?.Board!=null ? await PauseMove(step,cancel) : Outcome.Stale;
            if (Interrupted()) return Outcome.Stale;
            var expected=observed;
            var evidence=new DesktopDispatch.PreviewInput(tick,()=>control?.Current(expected)==false ? null : LastInputTick());
            if (match?.Board!=null && BoardPoint.Parse(match.Command.Value) is { } move)
            {
                // The preview and the input use the very same model point.
                // Give the message a full reading interval after layout.
                var line=$"我下 {move.Cell}。";
                string stopHint=control==null ? "移动鼠标暂停 · Esc 结束" : "说「暂停」 · Esc 结束";
                TaskStatus(line,stopHint);
                Comment(line,match);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Current();
                if (ActiveTaskCue?.FirstPaint>0) TaskStatus("准备落子",stopHint);
                long until=Environment.TickCount64+Math.Max(MoveNoticeMs,PreviewMs);
                while (until>Environment.TickCount64)
                {
                    await Task.Delay((int)Math.Clamp(until-Environment.TickCount64,1,50),cancel);
                    if (!evidence.Current) return await PauseMove(step,cancel);
                }
            }
            else
            {
                if (match!=null && !launch)
                    DrawOverlay(match.Frame,new DesktopMarker(MarkerShape.Box,match),[match]);
                await Task.Delay(PreviewMs,cancel);
            }
            CloseOverlay();
            Current();
            if (match?.Board!=null && !evidence.Current) return await PauseMove(step,cancel);
            if (Interrupted()) return Outcome.Stale;
            evidence.Check();
            if (!launch && GetForegroundWindow()!=selected.Handle) return Outcome.Stale;
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(step.Action=="visit" ? 22 : 8));
            Applied receipt;
            if (launch)
            {
                if (GetForegroundWindow()!=host && (!TaskForeground() || !SetForegroundWindow(host))) return Outcome.Stale;
                receipt=await ActivateWindow(match!,null,evidence,cancel);
                opened=receipt.Outcome==Outcome.Done;
            }
            else
            {
                if (match?.Board==null && !view.Equivalent(await Read(cancel))) return Outcome.Stale;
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
            Check();
            if (receipt.Outcome==Outcome.Unverified) RequireFreshReview=true;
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
                    waitingForPlayer=true;
                    justPlayed=$"已下 {placed.Cell}";
                    if (!Interrupted()) TaskStatus(justPlayed,control==null ? "按 Esc 结束对局" : "语音协作中 · Esc 结束");
                }
            }
            CollaborationReceipt?.Invoke(step,receipt);
            if (receipt.Outcome==Outcome.Done) await Task.Delay(160,cancel);
            return receipt.Outcome;
        }

        try
        {
            Check();
            BeginTaskStrip(host);
            TaskStatus("正在查看",control==null ? "按 Esc 随时结束" : "随时说「暂停」");
            if (control!=null)
            {
                taskControl=control;
                control.Changed+=OnControl;
                if (control.Paused) OnControl();
            }
            if (!target.Background && GetForegroundWindow()!=target.Handle && !SetForegroundWindow(target.Handle))
                throw new LocalMiss("无法切回原窗口。");
            var report=await Collaboration.RunAsync(goal,Observe,(turn,jpeg,cancel)=>
            {
                Current();
                CloseOverlay();
                if (!turn.Reconsidering && justPlayed!=null && seen?.Page?.Turn==
                    (playing=='W' ? "黑方回合" : "白方回合"))
                    TaskStatus(justPlayed,control==null ? "按 Esc 结束对局" : "语音协作中 · Esc 结束");
                else TaskStatus(turn.Reconsidering ? "正在重新核对棋盘" : seen?.Page?.Result!=null ?
                    "正在核对结果" : seen?.Board!=null ? "正在看棋盘" : "正在查看","按 Esc 随时结束");
                return propose(turn,jpeg,Current,cancel);
            },Act,Display,ct,control);
            if (report.Reason is not (Collaboration.Stop.Finished or Collaboration.Stop.Blocked))
                TaskStatus("协作已停止",report.Reason switch
                {
                    Collaboration.Stop.Limit => "需要更多步骤，请重新开始。",
                    Collaboration.Stop.Unverified => "请核对当前结果，不会重复操作。",
                    _ => "未收到可核对的新步骤。"
                });
            return report;
        }
        finally
        {
            if (control!=null)
            {
                control.Changed-=OnControl;
                taskControl=null;
                TaskResume.IsEnabled=false;
            }
            if (!leaveResult) CloseOverlay();
            if (request==source) request=null;
            if (!CollaborationOpen) EndTaskKeys();
        }
    }
}
