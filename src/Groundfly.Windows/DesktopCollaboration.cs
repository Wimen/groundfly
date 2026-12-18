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
    internal bool CollaborationOpen => TaskStrip.Visibility == Visibility.Visible;
    internal event Action<Collaboration.Decision>? CollaborationStep;
    internal event Action<Collaboration.Decision>? CollaborationHandoff;
    internal event Action<Collaboration.Decision,Applied>? CollaborationReceipt;
    const int LeaveTaskKey = 0x474D;
    nint taskHandle;
    bool taskEscape,taskSkip;
    Func<nint,bool>? adoptDuringTask;
    TaskIntervention? taskControl;
    bool awaitingVoiceReturn;
    (long Id, TaskIntervention.Answer Answer)? taskNote;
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
            DropNotes();
            RetireTaskGuide();
            if (taskControl is { } active) active.Pause();
            // Between the last receipt and the acknowledged tool reset,
            // the reader must still be able to veto returning to listening.
            else skipRequests?.Writer.TryWrite(true);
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
        DropNotes();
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

    void TaskStatus(string title,string detail,bool wrap=false)
    {
        taskNote=null;
        awaitingVoiceReturn=false;
        System.Windows.Automation.AutomationProperties.SetHelpText(TaskTitle,"");
        TaskTitle.TextWrapping=wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        TaskTitle.Text=title;
        TaskDetail.Text=detail;
        TaskDetail.Visibility=detail.Length>0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowAnswer(TaskIntervention.Answer answer,bool painted)
    {
        string title=painted ? answer.Watching ? "等你操作" : "已暂停" : answer.Text;
        string detail=painted ? answer.Watching ? "" : "说「继续」后重新查看" :
            answer.Watching ? "等你操作" : "已暂停 · 说「继续」后重新查看";
        string help=painted ? answer.Text : "";
        if (TaskTitle.Text==title && TaskDetail.Text==detail &&
            System.Windows.Automation.AutomationProperties.GetHelpText(TaskTitle)==help) return;
        TaskStatus(title,detail,wrap:!painted);
        System.Windows.Automation.AutomationProperties.SetHelpText(TaskTitle,help);
    }

    // A note may run out of room at this DPI or be displaced by another
    // overlay. Keep its fallback in sync with this exact line after layout.
    void SyncAnswerNote()
    {
        if (taskNote is not { } current || !CollaborationOpen || !IsVisible ||
            taskControl?.Revision!=current.Answer.Revision) return;
        ShowAnswer(current.Answer,VisibleNotes is { IsVisible:true } layer &&
            layer.Lines.Any(line=>line.Id==current.Id));
        taskNote=current;
    }

    // A voice handoff is already authorized for desktop preview. A typed
    // goal gets its own preview, never inherited from microphone permissions.
    async Task RunSpokenTaskAsync(string goal,CloudProfile profile,TaskIntervention control,CancellationToken ct)
    {
        if (control.TrackPlanner is { } live)
        {
            var report=await RunCollaborationAsync(goal,live.ProposeAsync,ct,control:control,
                observer:new TaskScreenReader(profile));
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
                DesktopDispatch.InputChanged or LocalMiss => ex.Message,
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
        CancellationToken token,Func<CollaborationView,byte[]>? restrict=null,TaskIntervention? control=null,
        TaskScreenReader? observer=null)
    {
        if (request!=null || !IsVisible || dispatch.Busy || RequireFreshReview || CollaborationOpen)
            throw new InvalidOperationException("Another desktop action is active");
        using var source=CancellationTokenSource.CreateLinkedTokenSource(token);
        request=source;
        var ct=source.Token;
        var host=taskHandle=new WindowInteropHelper(this).Handle;
        CollaborationView? seen=null;
        bool waitingForUser=false;
        bool spoken=control!=null;
        control??=new TaskIntervention();
        string? explicitWait=null;
        EditorDraft? draft=null;
        bool mayRebase=false;
        bool desktopVideo=control.TrackPlanner!=null && restrict==null;
        var visualHistory=new VisualHistory();
        var browser=desktopVideo && observer!=null ? new TaskBrowser(goal) : null;
        var motion=desktopVideo && observer!=null ? new WebMotion() : null;
        if (observer!=null && control.TrackPlanner==null) throw new InvalidOperationException("Missing task peer");
        CancellationTokenSource? baseline=null;
        void ForgetBaseline()
        {
            baseline?.Cancel();
            baseline?.Dispose();
            baseline=null;
        }
        void RememberBaseline(CollaborationView view)
        {
            if (observer==null) return;
            ForgetBaseline();
            // Bound canvases always need actual pixels. Avoid scanning
            // unrelated controls that the reader will deliberately ignore.
            if (visualHistory.Surface!=null) return;
            baseline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            _=observer.RememberAsync(view,baseline.Token);
        }
        bool leaveResult=false;
        long observed=control.Revision;
        using var participant=new CanvasHandoff(Read,Interrupted,ct,visualHistory);
        bool Interrupted()=>!control.Current(observed);
        string StopHint()=>!spoken ? "按 Esc 随时结束" : "随时说「暂停」 · Esc 结束";
        // A window-bound fixture or unresolved dispatch stays scoped.
        bool AdoptUserWindow(nint owner)
        {
            if (owner==host || !IsVisible || request!=source || ct.IsCancellationRequested ||
                !voiceInTask || !desktopVideo ||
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
            RetireTaskGuide();
            CloseOverlay();
            draft=null;
            mayRebase=false;
            waitingForUser=false;
            guideBounds=null;
            AdoptForeground(next);
            return true;
        }

        void OnControl()
        {
            void Changed()
            {
                if (ct.IsCancellationRequested || request!=source || !IsVisible) return;
                ForgetBaseline();
                if (observed!=control.Revision || control.Paused)
                {
                    participant.Clear();
                    motion?.Reset();
                }
                bool paused=control.Paused;
                if (spoken)
                {
                    TaskMic.ToolTip=paused ? "画面已暂停，麦克风仍在听。说「继续」重新查看。" : "语音和画面协作中 · 按 Esc 结束";
                    System.Windows.Automation.AutomationProperties.SetName(TaskMic,paused ? "暂停看屏，仍在听" : "桌面语音协作中");
                }
                // Re-arm the manual control for this hold only.
                DismissPage();
                TaskResume.IsEnabled=false;
                resumeStamp=control.Revision;
                CloseOverlay();
                if (control.EndingTask) TaskStatus("正在结束任务",dispatch.Busy ? "正在核对最后一步" : "");
                else if (control.NeedsPositionHelp)
                {
                    TaskStatus("没找准位置，这次没点","请接手这一步，然后说「继续」",wrap:true);
                    TaskResume.IsEnabled=control.CanResume;
                }
                else if (control.NeedsSpokenChoice && explicitWait=="页面已切换")
                    TaskStatus(explicitWait,"说「继续」查看当前页面，或重新指定目标",wrap:true);
                else if (control.NeedsSpokenChoice && explicitWait==null && browser?.BoundPage!=true)
                    TaskStatus("这次没收到下一步",control.RepeatControl ? "请再说一次，或按 Esc 结束" : "说「继续」或告诉我下一步",wrap:true);
                else if (control.NeedsSpokenChoice && browser is { BoundPage:true,HasResults:false })
                    TaskStatus("这屏没有可选标题","说「往下看」，或滚动后说「继续」",wrap:true);
                else if (control.RepeatSpokenChoice)
                    TaskStatus("还没打开网页","请再说一次要打开的标题或序号",wrap:true);
                else if (control.RepeatControl)
                    TaskStatus("这次没听明白","请再说一次，或按 Esc 结束",wrap:true);
                else if (control.NeedsSpokenChoice && explicitWait!=null)
                    TaskStatus(explicitWait,explicitWait=="页面选项有变化" ?
                        "请重新说出要选的内容" : "请重新说出要打开的标题",wrap:true);
                else if (control.NeedsSpokenChoice)
                    TaskStatus("还没打开网页","说出想打开的标题，或说「继续」",wrap:true);
                else if (paused)
                {
                    TaskStatus(explicitWait??"协作已暂停",spoken ? "说「继续」或直接改口" : "点「继续」后重新查看",wrap:true);
                    TaskResume.IsEnabled=control.CanResume;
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

        void OnAnswer(TaskIntervention.Answer answer)
        {
            void Show()
            {
                if (ct.IsCancellationRequested || request!=source || !IsVisible || taskControl!=control ||
                    control.Revision!=answer.Revision || !DesktopScreen.CanInteract()) return;
                // A question never causes a capture or a control lookup.
                // The existing window preview is only used to place text.
                long? noteId=null;
                if (answer.PreferMargin && desktopVideo && !dispatch.Busy && !RequireFreshReview &&
                    seen is { Frame:{ } frame, Stamp.Title:int title } && seen.Target==target && seen.Stamp==TaskStamp())
                {
                    DrawNotes(new(DesktopAction.ScreenNote,answer.Text),frame,title);
                    if (VisibleNotes?.Scene.Items.LastOrDefault() is { } item && item.Text==answer.Text)
                    {
                        noteId=item.Id;
                    }
                }
                // Avoid expanding the bar across a browser hit-test point
                // while the transparent note finishes its first layout.
                ShowAnswer(answer,noteId!=null);
                if (noteId is long id)
                {
                    taskNote=(id,answer);
                    Dispatcher.InvokeAsync(SyncAnswerNote,System.Windows.Threading.DispatcherPriority.Loaded);
                }
                FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            }
            if (Dispatcher.CheckAccess()) Show();
            else Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,Show);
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
                seen.Layout is { } layout && !layout.SameAs(DesktopScreen.Current()) ||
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
                    var frame=await Task.Run(()=>CollaborationView.Read(selected,dispatch.ScreenRevision,
                        restrict!=null,desktopVideo,cancel),cancel).WaitAsync(TimeSpan.FromSeconds(5),cancel);
                    Check();
                    control.CheckObservation(observed);
                    return frame;
                }
                catch (CollaborationView.Moving ex) when (ex.InputChanged && waitingForUser)
                {
                    // A person can aim or keep typing throughout a wait.
                    // Never publish an image captured across their input.
                    retry=0;
                    await Task.Delay(120,cancel);
                }
                catch (CollaborationView.Moving) when (retry<7)
                {
                    retry++;
                    await Task.Delay(120,cancel);
                }
            }
        }

        // Repeating text outside the target may otherwise retire every
        // observation. Never relax a write, a browser lookup or a receipt.
        Task<bool> SameObservation(CollaborationView before,CollaborationView next,CancellationToken cancel,
            Rect? protectedArea=null) => motion==null ? Task.FromResult(before.Equivalent(next)) :
                motion.SameAsync(before,next,cancel,protectedArea);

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
            // Browser titles can settle while an inference is outstanding.
            // Retire its proposal, then re-read. Never authorize a write
            // from a prior title, even when every client pixel is identical.
            if (browser!=null && seen.Target==target && !dispatch.Busy &&
                seen.Stamp.Revision==dispatch.ScreenRevision &&
                seen.Stamp.Title!=WindowCatalog.TitleStamp(target) &&
                BrowserWindow.IsBrowser(target,chromiumOnly:true)) return false;
            Current();
            var original=seen;
            try
            {
                var sample=await Task.Run(()=>CollaborationView.Read(original.Target,dispatch.ScreenRevision,
                    false,desktopVideo,cancel),cancel).WaitAsync(TimeSpan.FromSeconds(5),cancel);
                Check();
                if (!Interrupted() && browser?.BoundPage==true)
                    return await browser.SameResults(original,sample,cancel) && !Interrupted();
                return !Interrupted() && await SameObservation(original,sample,cancel) && !Interrupted();
            }
            catch (CollaborationView.Moving) { return false; }
        }

        async Task<Collaboration.View> Observe(CancellationToken cancel)
        {
            if (observed!=control.Revision)
            {
                motion?.Reset();
                // A manual Continue can give the non-activating strip focus.
                // The only permissible return is to our same task window.
                participant.Clear();
                observed=control.Revision;
                control.CheckObservation(observed);
                if (browser?.ReadingResults==true || browser?.ReadingPage==true && !control.RestoringWait) waitingForUser=false;
                browser?.Resume(control.PendingInstruction(observed));
                mayRebase=true;
                if (!target.Background && GetForegroundWindow()==host)
                {
                    // Answering a question cannot authorize a focus change.
                    if (control.RestoringWait) control.Hold(observed);
                    else if (!SetForegroundWindow(target.Handle)) throw new LocalMiss("请切回原窗口再继续。");
                }
                seen=null;
            }
            var next=await Read(cancel);
            CollaborationView? first=null;
            bool same=seen!=null && await SameObservation(seen,next,cancel);
            bool checkingPage=browser?.NeedsLandingCheck(next.Frame?.Scope)==true;
            if (checkingPage || seen!=null && !same && (waitingForUser || browser?.ReadingResults!=true))
            {
                if (waitingForUser && !Interrupted())
                {
                    CloseOverlay();
                    TaskStatus("正在看你的操作","");
                }
                // Do not interrupt a long edit just because it crossed an
                // animation timeout. Wait for both pixels and input to settle.
                bool editing=waitingForUser;
                for (int retry=0;;retry++)
                {
                    await Task.Delay(editing ? 350 : 115,cancel);
                    var stable=await Read(cancel);
                    if ((!editing && !participant.Active || next.Tick==stable.Tick) && await SameObservation(next,stable,cancel))
                    {
                        first=next;
                        next=stable;
                        break;
                    }
                    next=stable;
                    if (!editing && retry==9)
                    {
                        // A loading browser page must not end the voice
                        // session. Require explicit handback and a stable
                        // pair even after the next revision clears 'seen'.
                        if (browser!=null && next.Frame?.Scope is { } movingScope &&
                            BrowserWindow.IsBrowser(next.Target,chromiumOnly:true))
                        {
                            control.CheckObservation(observed);
                            browser.HandBack(movingScope);
                            var message=await browser.CheckLandingAsync(next,cancel);
                            control.CheckObservation(observed);
                            explicitWait=message ?? BrowserSearch.Moving;
                            control.Hold(observed);
                            control.CheckObservation(observed);
                        }
                        throw new LocalMiss("画面仍在变化，请稍后再试。");
                    }
                }
            }
            if (waitingForUser) browser?.DiscardChoices();
            if (browser!=null && !waitingForUser)
            {
                if (checkingPage)
                {
                    string? reason=await browser.CheckLandingAsync(next,cancel);
                    control.CheckObservation(observed);
                    if (reason==null)
                    {
                        var current=await Read(cancel);
                        if (next.Tick!=current.Tick || !await SameObservation(next,current,cancel))
                            reason=BrowserSearch.Moving;
                        else next=current;
                    }
                    control.CheckObservation(observed);
                    if (reason!=null)
                    {
                        explicitWait=reason;
                        control.Hold(observed);
                        control.CheckObservation(observed);
                    }
                    browser.AcceptLanding(next.Frame!.Scope!.Value);
                }
                bool linked=browser.ReadingPage;
                bool searching=browser.ReadingResults || linked;
                await browser.ReadAsync(next,cancel);
                if (searching)
                {
                    // Reading accessible controls may outlast a redirect. Offer
                    // an up-to-date view and only IDs still bound to it.
                    next=await Read(cancel);
                    browser.Recheck(next);
                    if (browser.Reordered())
                    {
                        explicitWait=linked ? "页面选项有变化" :
                            browser.ReadingResults ? "搜索结果有变化" : "页面已切换";
                        control.RecheckSelection(observed);
                        control.CheckObservation(observed);
                    }
                    if (browser.ReadingResults && !browser.HasResults && browser.Next==null)
                    {
                        explicitWait=browser.Interruption ?? (browser.BoundPage ?
                            "没找到可核对的链接，请打开你想用的页面" : "还没看清搜索页，请确认当前标签页");
                        control.Hold(observed);
                        control.CheckObservation(observed);
                    }
                }
            }
            // A caret blink must not wake a waiting model. A rejected
            // proposal or explicit handback always gets a fresh observation.
            if (waitingForUser && seen!=null && (same || next.Equivalent(seen))) next=seen with { Tick=next.Tick };
            var before=seen;
            if (notes!=null || taskGuide!=null)
                ObserveDrawings(next,seen==null || !ReferenceEquals(next.Frame,seen.Frame) && !next.Equivalent(seen));
            seen=next;
            Current();
            int? handoff=null;
            if (participant.Active)
            {
                handoff=await participant.ObserveAsync(first,seen,cancel);
                Current();
            }
            visualHistory.Observe(seen.Frame?.Scope,seen.Stamp.Title,seen.Layout);
            // Keep the normal local change check available after a question.
            // Explicit pauses never enter this observation path.
            if (control.RestoringWait && waitingForUser)
            {
                var surface=visualHistory.Surface;
                for (int attempt=0;!participant.Restore(seen,surface);attempt++)
                {
                    // A transient overlay can cover the renderer while the
                    // answer is laid out. Never adopt intervening input as a
                    // gesture, or listen on a different document or frame.
                    if (attempt<2)
                    {
                        await Task.Delay(80,cancel);
                        var fresh=await Read(cancel);
                        Current();
                        if (fresh.Tick==seen.Tick && fresh.Equivalent(seen)) continue;
                    }
                    explicitWait="请切回原页面";
                    control.Hold(observed);
                    control.CheckObservation(observed);
                }
                RememberBaseline(seen);
            }
            var image=restrict!=null ? restrict(seen) : seen.Frame!.Jpeg;
            bool monitored=restrict==null && !seen.Target.Background;
            var scene=seen;
            async Task<Collaboration.Evidence> Changed(QwenVideoFrame video,Collaboration.ReadFocus focus,
                Action current,CancellationToken active)
            {
                current();
                if (browser?.BoundPage==true)
                    return new(Collaboration.EvidenceSource.Control,browser.Evidence);
                long version=observed;
                try
                {
                    return await observer!.ReadAsync(before,scene,video,focus,current,active,
                        canvas:visualHistory.Surface!=null);
                }
                catch (Exception ex) when (TaskScreenReader.Unavailable(ex) && !active.IsCancellationRequested &&
                    control.Current(version))
                {
                    // The image could not be checked. Preserve the task and
                    // microphone without letting the last spoken view decide.
                    explicitWait="没看清这次变化";
                    control.Hold(version);
                    control.CheckObservation(version);
                    throw;
                }
            }
            string? Conflict(Collaboration.Decision step)
            {
                if (TaskBrowser.Handles(step.Command))
                    return browser==null ? "当前会话无法进行网页搜索。" : browser.Conflict(step.Command!,scene);
                if (browser?.BoundPage==true && !step.RequiresResume && step.Action!="blocked" &&
                    !(step.Command is { Action:DesktopAction.Scroll,Value:"down" } && browser.Next!=null))
                    return browser.Evidence;
                if (step.Command?.Point is not { } point) return null;
                if (!desktopVideo || scene.Frame?.Scope is not { } scope)
                    return "当前画面无法标注。请使用控件名称，或等待用户操作。";
                if (CollaborationView.Project(scope,scene.Layout,scene.Stamp.Revision,point)==null)
                    return "所选位置不在前台应用的可见区域。请重新查看完整画面，或等待用户操作。";
                return step.Action=="click" ? visualHistory.Conflict(point) : null;
            }
            return new(image,seen.Facts+visualHistory.Facts()+browser?.Facts)
            {
                ResultTitles=browser?.Titles,
                PageControls=browser?.PageControls,
                ParticipantAfterDispatch=handoff,
                ShowDrawing=monitored ? (command,active)=>ShowTaskDrawing(scene,command,StillCurrent,active) : null,
                ReadChangedView=observer==null ? null : Changed,
                Conflict=Conflict,
                StillCurrent=monitored ? StillCurrent : null,
                WaitStillCurrent=monitored ? null : WaitStillCurrent
            };
        }

        void Comment(string text,DesktopMatch? guide=null)
        {
            if (guide==null && (notes!=null || taskGuide!=null && ring?.Tag==taskGuide.Layer)) return;
            if (seen?.Frame is not { Scope:{ } scope } frame) return;
            var caption=new TaskCue(text,frame,scope.Client,guide?.Bounds ?? visualHistory.Surface?.Surface ?? Rect.Empty,guide);
            caption.Painted+=cue=>CuePainted?.Invoke(cue);
            // Keep the original sentence available for screen readers and
            // the listening handoff. Hide the visual duplicate only after
            // a real placement, and restore it if no clear margin remains.
            if (guide==null) caption.PlacementChanged+=cue=>
                Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(ActiveTaskCue,cue) || !CollaborationOpen ||
                        !IsVisible || TaskDetail.Text!=cue.Text) return;
                    TaskDetail.Visibility=cue.ScreenBounds.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
                    System.Windows.Automation.AutomationProperties.SetHelpText(TaskTitle,
                        cue.ScreenBounds.IsEmpty ? "" : cue.Text);
                });
            DrawOverlay(frame.Bounds,caption,guide==null ? null : [guide]);
        }

        void Display(Collaboration.Decision step)
        {
            Check();
            if (Interrupted()) return;
            Current();
            if (!step.IsDrawing && !step.Waiting) RetireTaskGuide();
            waitingForUser=step.Waiting;
            if (step.Waiting) mayRebase=true;
            ForgetBaseline();
            switch (step.Action)
            {
                case "point": TaskStatus(step.Command!.Note ?? "看这里",StopHint()); break;
                case "screen_note": TaskStatus(step.Value,StopHint()); break;
                case "annotation": TaskStatus(step.Value=="clear" ? "已清除标注" : "已更新标注",StopHint()); break;
                case "await_user":
                    explicitWait=step.Value;
                    TaskStatus(step.Value,spoken ? "说「继续」或点继续" : "点「继续」后重新查看",wrap:true);
                    break;
                case "wait":
                    TaskStatus("等你操作",step.Value);
                    participant.Restore(seen!,visualHistory.Surface);
                    RememberBaseline(seen!);
                    Comment(step.Value);
                    break;
                case "finish":
                    TaskStatus("协作完成",step.Value);
                    Comment(step.Value);
                    leaveResult=true;
                    break;
                case "blocked": TaskStatus("协作已停止",step.Value+" · 调整后请重新开始"); break;
                case "open_link":
                case "choose_option":
                    var page=seen?.Frame?.Scope is { } owner ? browser?.Pick(step.Command!,owner,seen.Tick) : null;
                    TaskStatus(page?.Title ?? step.Command!.Label,page?.Domain ?? StopHint(),wrap:true);
                    break;
                case "open_result":
                    var row=seen?.Frame?.Scope is { } scope ? browser?.Find(step.Command!,scope,seen.Tick) : null;
                    TaskStatus(row==null ? "打开搜索结果" : "打开 "+row.Domain,row?.Title ?? StopHint());
                    break;
                case "click" when step.Command?.Point!=null: TaskStatus("正在定位",step.Value); break;
                default: TaskStatus(step.Command!.Label,"按 Esc 可随时结束"); break;
            }
            CollaborationStep?.Invoke(step);
        }

        Outcome PauseAction(Collaboration.Decision step,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            CloseOverlay();
            Current();
            control.Hold(observed);
            CollaborationReceipt?.Invoke(step,new(Outcome.Stale,""));
            return Outcome.Stale;
        }

        async Task<Outcome> Act(Collaboration.Decision step,CancellationToken cancel)
        {
            participant.Clear();
            Current();
            if (Interrupted()) return Outcome.Stale;
            var view=seen!;
            var selected=target;
            var command=step.Command;
            if (view.Tick is not { } tick) return Outcome.Stale;
            if (tick!=LastInputTick()) return PauseAction(step,cancel);
            if (command==null || command.Point!=null && (command.Action!=DesktopAction.Click || !spoken || !desktopVideo))
                return Outcome.Rejected;
            DesktopMatch match;
            VisualClick? canvas=null;
            BrowserSearch.Result? result=null;
            TaskBrowser.PageProposal? proposal=null;
            TaskBrowser.PageProposal.Confirmation? confirmation=null;
            var scroll=command is { Action:DesktopAction.Scroll,Value:"down" } ? browser?.Next : null;
            bool web=TaskBrowser.Handles(command) || scroll!=null;
            bool launch=command.ChangesForeground;
            if (web)
            {
                if (browser==null || view.Frame?.Scope is not { } scope ||
                    (scroll==null ? browser.Conflict(command,view)!=null : !scroll.Current(scope,tick)))
                    return Outcome.Stale;
                if (command.Action==DesktopAction.WebSearch)
                {
                    // On first run the foreground browser can be a setup
                    // wizard with no tabs. Never type into it or pick defaults.
                    using var ready=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    ready.CancelAfter(3200);
                    var check=ready.Token;
                    bool available=false;
                    try { available=await Task.Run(()=>BrowserSearch.IsReady(selected,check),check).WaitAsync(check); }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
                    cancel.ThrowIfCancellationRequested();
                    Current();
                    if (tick!=LastInputTick()) return PauseAction(step,cancel);
                    if (!available)
                    {
                        explicitWait="先完成浏览器设置，或切到有地址栏的窗口";
                        return PauseAction(step,cancel);
                    }
                }
                if (TaskBrowser.IsPageChoice(command))
                {
                    proposal=browser.Pick(command,scope,tick);
                    if (proposal==null) return Outcome.Stale;
                }
                result=browser.Find(command,scope,tick);
                if (command.Action==DesktopAction.OpenResult && result==null) return Outcome.Stale;
                match=new(result==null ? command : command with {Target=result.Title},
                    scope.Frame,proposal?.Row.Bounds ?? result?.Bounds ?? scroll?.Bounds ?? scope.Client,[],Mechanism.Navigate)
                    {Scope=scope,TaskStamp=view.Stamp};
            }
            else if (launch)
            {
                if (!selected.Desktop) return Outcome.Rejected;
                var (choices,application)=await Task.Run(()=>ResolveSwitch(command,cancel),cancel).WaitAsync(cancel);
                if (choices.Length>1)
                {
                    explicitWait="有多个窗口，请切到你要用的那个";
                    return PauseAction(step,cancel);
                }
                if (command.Action==DesktopAction.Switch)
                {
                    if (choices.Length!=1 || choices[0].Handle==selected.Handle) return Outcome.Rejected;
                }
                else if (application?.CanPreview!=true) return Outcome.Rejected;
                match=new(command,selected.Frame,selected.Frame,[],Mechanism.Switch)
                    { Application=application,Destination=choices.SingleOrDefault(),RequireUniqueDestination=true };
            }
            else
            {
                if (selected.Background || view.Frame==null) return Outcome.Rejected;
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
                var native=await Task.Run(()=>command.Point!=null ? view.Guide(command) :
                    selected.Locate(command,cancel,verified),cancel).WaitAsync(TimeSpan.FromSeconds(5),cancel);
                Current();
                if (tick!=LastInputTick()) return PauseAction(step,cancel);
                if (native==null) return PauseAction(step,cancel);
                if (native.ReadOnly!=(command.Point!=null)) return Outcome.Rejected;
                if (native.AlreadySet) return Outcome.Duplicate;
                bool guide=native.ReadOnly || !native.CanRunWithConsent;
                if (guide && (command.Action!=DesktopAction.Click || !spoken || control.TrackPlanner==null))
                    return Outcome.Rejected;
                match=native.ReadOnly ? native : new WindowStepGuard(view.Frame,[],view.Stamp).Bind(native);
                if (guide && command.Point!=null && observer!=null && desktopVideo && view.Stamp.Title!=null)
                {
                    using var bind=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    bind.CancelAfter(1400);
                    var lookup=bind.Token;
                    try
                    {
                        canvas=await Task.Run(()=>VisualClick.Bind(view,command,lookup),lookup).WaitAsync(lookup);
                    }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
                    Current();
                    if (tick!=LastInputTick()) return PauseAction(step,cancel);
                    if (canvas!=null && canvas.Area!=match.Bounds) return Outcome.Rejected;
                }
                if (guide && canvas==null)
                {
                    // The user owns the click. An unlabelled location or a
                    // button with arbitrary effects is never a dispatch ticket.
                    var fresh=await Read(cancel);
                    Current();
                    if (tick!=LastInputTick()) return PauseAction(step,cancel);
                    if (!await SameObservation(view,fresh,cancel,match.Bounds) ||
                        GetForegroundWindow()!=selected.Handle) return Outcome.Stale;
                    var prompt=command.Value.Length<=20 ? $"请点击「{command.Value}」" : "请点击圈出的位置";
                    explicitWait=prompt;
                    if (!control.Hold(observed))
                    {
                        explicitWait=null;
                        return Outcome.Stale;
                    }
                    draft=null;
                    if (control.Paused && control.Revision==observed+1 && request==source && IsVisible &&
                        selected==target && GetForegroundWindow()==selected.Handle && !cancel.IsCancellationRequested)
                    {
                        Comment(prompt,match);
                        CollaborationHandoff?.Invoke(step);
                    }
                    return Outcome.Pointed;
                }
            }
            Current();
            if (tick!=LastInputTick()) return PauseAction(step,cancel);
            if (Interrupted()) return Outcome.Stale;
            var expected=observed;
            if (proposal!=null)
            {
                var approved=await ApprovePageAsync(proposal,match,selected,control,expected,source,cancel);
                cancel.ThrowIfCancellationRequested();
                if (Interrupted()) return Outcome.Stale;
                if (approved is not uint approval || approval!=LastInputTick())
                {
                    explicitWait="尚未确认，请检查当前页面";
                    return PauseAction(step,cancel);
                }
                tick=approval;
                TaskStatus("正在核对",proposal.Title);
            }
            var evidence=new DesktopDispatch.PreviewInput(tick,()=>!control.Current(expected) ? null : LastInputTick());
            int preview=proposal==null ? PreviewTiming.For(command.Action,PreviewMs) : 0;
            if (canvas!=null) TaskStatus(command.Value,StopHint());
            if (proposal==null && !launch && command.Action!=DesktopAction.WebSearch) DrawOverlay(match.Frame,new DesktopMarker(
                canvas==null ? MarkerShape.Box : MarkerShape.Circle,match),[match]);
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
            limit.CancelAfter(TimeSpan.FromSeconds(web ? 32 : 8));
            Applied receipt;
            try
            {
                if (launch)
                {
                    if (GetForegroundWindow()!=host && (!TaskForeground() || !SetForegroundWindow(host))) return Outcome.Stale;
                    receipt=await ActivateWindow(match,null,evidence,cancel);
                }
                else
                {
                    var fresh=await Read(cancel);
                    if (!evidence.Current) return PauseAction(step,cancel);
                    if (proposal!=null)
                    {
                        confirmation=await browser!.ConfirmAsync(proposal,view,fresh,tick,cancel);
                        if (Interrupted()) return Outcome.Stale;
                        if (confirmation==null || !evidence.Current)
                        {
                            explicitWait="页面已变化，请核对后继续";
                            return PauseAction(step,cancel);
                        }
                    }
                    else if (result!=null || scroll!=null)
                    {
                        if (!await browser!.SameResults(view,fresh,cancel)) return Outcome.Stale;
                    }
                    else if (canvas==null ? !view.Equivalent(fresh) :
                        !await SameObservation(view,fresh,cancel,canvas.Surface)) return Outcome.Stale;
                    Current();
                    if (Interrupted()) return Outcome.Stale;
                    var permit=new BrowserSearch.InputPermit(control,expected,dispatch,view.Stamp.Revision);
                    receipt=await dispatch.RunAsync(ticket=>command.Action switch
                        {
                            DesktopAction.WebSearch=>BrowserSearch.Search(selected,command.Value,ticket,permit),
                            DesktopAction.OpenResult=>BrowserSearch.Open(selected,result!,ticket,permit),
                            DesktopAction.OpenLink when confirmation!=null=>BrowserSearch.OpenLink(
                                selected,confirmation.Current,confirmation.Choice,ticket,permit,confirmed:true),
                            DesktopAction.ChooseOption when confirmation!=null=>BrowserSearch.ChooseOption(
                                selected,confirmation.Current,confirmation.Choice,ticket,permit,confirmed:true),
                            DesktopAction.OpenLink or DesktopAction.ChooseOption=>throw new DesktopDispatch.InputChanged(),
                            DesktopAction.Scroll when scroll!=null=>BrowserSearch.NextPage(selected,scroll,ticket,permit),
                            _=>canvas==null ? selected.Commit(match,selected.Handle,tick,ticket) : canvas.Send(ticket)
                        },
                        limit.Token,dispatchSession,DispatchStarted is { } started ? ()=>started(match) : null,
                        view.Stamp.Revision,evidence);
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
            if ((command.Action==DesktopAction.OpenResult || proposal!=null) &&
                receipt is { Outcome:Outcome.Unverified, CanReview:true, GestureTick:{ } navigationTick } &&
                !Interrupted() && navigationTick==LastInputTick() && !limit.IsCancellationRequested &&
                target==selected && selected.Handle==GetForegroundWindow() && request==source && IsVisible)
            {
                // Redirects and verification screens require handback.
                // Do not repeat the open or retain the old result IDs.
                browser!.HandBack(view.Frame!.Scope!.Value);
                explicitWait=receipt.Message;
                if (control.Hold(observed))
                {
                    draft=null;
                    CollaborationReceipt?.Invoke(step,receipt);
                    return Outcome.Pointed;
                }
                explicitWait=null;
            }
            if (receipt.Outcome==Outcome.Unverified) RequireFreshReview=true;
            Check();
            if (canvas!=null && receipt is { Outcome:Outcome.Unverified,CanReview:true,GestureTick:{ } sent } &&
                sent!=tick && !Interrupted() && LastInputTick()==sent && !limit.IsCancellationRequested)
            {
                // The input batch was accepted. Require independent stable
                // pixels before giving the planner a new observation. Never
                // resubmit a gesture whose outcome remains uncertain.
                TaskStatus("正在核对画面","");
                try
                {
                    await Task.Delay(210,limit.Token);
                    var first=await Read(limit.Token);
                    await Task.Delay(160,limit.Token);
                    var second=await Read(limit.Token);
                    if (VisualChange.Observed(view,first,second,canvas.Surface,canvas.Area,sent,out var region) &&
                        !Interrupted() && !limit.IsCancellationRequested && dispatch.ScreenRevision==second.Stamp.Revision)
                    {
                        participant.Arm(second,canvas.Canvas);
                        visualHistory.Record(view.Frame!.Scope!.Value,view.Stamp.Title!.Value,view.Layout!,
                            canvas.Canvas,command.Point!.Value,region);
                        RequireFreshReview=false;
                        receipt=new(Outcome.Dispatched,"点击处的画面已变化。");
                    }
                }
                catch (Exception e) when (!cancel.IsCancellationRequested && e is
                    OperationCanceledException or CollaborationView.Moving or TimeoutException)
                {
                    // Keep the original uncertain receipt and review gate.
                }
            }
            mayRebase=false;
            if (web && receipt.Outcome==Outcome.Done)
                browser!.Complete(command,match.Scope!.Value,receipt.SearchStamp,receipt.LandingStamp);
            else if (command.Action is not DesktopAction.Scroll) browser?.Retire();
            draft=receipt.Outcome==Outcome.Done ? match.Edit?.Verified(match) : null;
            CollaborationReceipt?.Invoke(step,receipt);
            if (receipt.Outcome==Outcome.Done) await Task.Delay(160,cancel);
            return receipt.Outcome;
        }

        try
        {
            Check();
            BeginTaskStrip(host);
            TaskStatus("正在看屏幕","");
            taskControl=control;
            if (desktopVideo) adoptDuringTask=AdoptUserWindow;
            control.Changed+=OnControl;
            control.Answered+=OnAnswer;
            if (control.Paused) OnControl();
            if (!control.Paused && !target.Background && GetForegroundWindow()!=target.Handle && !SetForegroundWindow(target.Handle))
                throw new LocalMiss("无法切回原窗口。");
            var report=await Collaboration.RunAsync(goal,Observe,(turn,jpeg,cancel)=>
            {
                Current();
                if (taskGuide==null) CloseOverlay();
                TaskStatus(turn.Reconsidering ? "再看一下" : browser?.HasResults==true ? "正在查看搜索结果" :
                    participant.Active ? "正在核对画面" : waitingForUser ? "正在看你的操作" : "正在看屏幕","");
                return propose(turn,jpeg,Current,cancel);
            },Act,Display,ct,control);
            if (report.Reason==Collaboration.Stop.Cancelled)
            {
                // The original desktop tools still need their acknowledgment.
                // Speaking during that reset can close the connection.
                TaskStatus("任务已结束","");
                awaitingVoiceReturn=true;
            }
            else if (report.Reason is not (Collaboration.Stop.Finished or Collaboration.Stop.Blocked))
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
            RetireTaskGuide();
            DropNotes();
            adoptDuringTask=null;
            control.Changed-=OnControl;
            control.Answered-=OnAnswer;
            ForgetBaseline();
            taskControl=null;
            // F8 remains live while a spoken task hands the peer back.
            // ResumeListening or EndSharing releases it at the boundary.
            if (!voiceEntry || !voiceInTask || !sharing) EndTaskSkip();
            DismissPage();
            TaskResume.IsEnabled=false;
            draft=null;
            if (!leaveResult) CloseOverlay();
            if (request==source) request=null;
            if (!CollaborationOpen) EndTaskKeys();
        }
    }
}
