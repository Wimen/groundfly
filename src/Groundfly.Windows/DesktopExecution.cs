using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    internal event Action<Exception>? StepFailed;
    // In-process probes are only attached by the Windows test harness.
    internal event Action<DesktopMatch>? ConfirmationAvailable;
    internal event Action<DesktopMatch>? DispatchStarted;

    async Task<Rect[]> FreeSpaceAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(420);
        var token = timeout.Token;
        try { return await Task.Run(() => target.Obstacles(token),token).WaitAsync(token); }
        catch (Exception) { return []; } // Geometry is optional, the validated marks are not.
    }
    // Keep a numbered guide and all its label exclusions on one UIA tree.
    // A provider can be rebuilding its tree when a window first becomes
    // active. Retry only an incomplete or missing read, never an input.
    static async Task<(DesktopMatch[] Marks, Rect[] Obstacles)> ReadGuideAsync(
        DesktopTarget app, DesktopCommand[] points, Action check, CancellationToken ct)
    {
        var names = points.Select(p=>p.Value).ToArray();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(3800);
        var token = timeout.Token;
        for (int attempt=0; ; attempt++)
        {
            check();
            var snapshot = await Task.Run(() => ControlReader.Read(app,true,token,requested:names),token).WaitAsync(token);
            check();
            if (!snapshot.IsCurrent(app)) throw new InvalidOperationException("Guide window changed");
            if (snapshot.Complete)
            {
                var groups = points.Select(snapshot.Points).ToArray();
                if (groups.Any(set=>set.Length>1))
                    throw new LocalMiss("有多个同名控件，请先指出其中一个。");
                if (groups.All(set=>set.Length==1))
                {
                    var marks = groups.Select(set=>set[0] with { Scope=snapshot.Scope }).ToArray();
                    if (marks.Select(m=>m.Bounds).Distinct().Count()!=marks.Length)
                        throw new LocalMiss("有两个标记指向同一个位置，请换个说法。");
                    return (marks,snapshot.Obstacles);
                }
                if (attempt!=0) throw new LocalMiss($"未找到第 {Array.FindIndex(groups,g=>g.Length==0)+1} 个位置，请核对前台应用。");
            }
            else if (attempt!=0) throw new LocalMiss("应用的控件列表还没准备好，请稍后再试。");
            await Task.Delay(95,token);
        }
    }

    sealed class StaleView(string reason = "position") : InvalidOperationException(reason);

    DesktopMatch WithEvidence(DesktopMatch match, LiveIntent? intent, int step)
    {
        if (intent == null) return match;
        // An approximate point has no local UIA identity to check against
        // changed pixels. Ask again instead of marking a stale coordinate.
        if (match.ReadOnly && match.Id.Length == 0 &&
            intent.Check(dispatch.ScreenRevision) != FrameCheck.Current) throw new StaleView();
        return match with
        {
            Evidence = intent.Locate(step,dispatch.ScreenRevision),
            WindowTitleAtLookup = WindowCatalog.TitleStamp(target)
        };
    }

    // A changing shell taskbar can leave every application pixel intact.
    // Never extend this proof to points, other controls, multi-step plans,
    // search fields or a previously populated document.
    bool SameEditor(LiveIntent intent,DesktopMatch match)
    {
        if (editBinding is not { } bound || bound.Intent!=intent ||
            match is not { Method:Mechanism.StandardEdit, SearchInput:false, ReadOnly:false,
                Command: { Action:DesktopAction.Fill, Target:null, Point:null },
                Edit:{ Before:"", Start:0, Prior:null } edit, Evidence:{ Step:1 } } ||
            match.Id.Length==0 || match.Scope!=bound.Surface.Scope || match.Bounds!=bound.Surface.Editor ||
            edit.Handle!=bound.Surface.Focus || !intent.WorkAreaCurrent(dispatch.ScreenRevision)) return false;
        return EditorSurface.TryBind(target,bound.Layout)==bound.Surface;
    }

    bool ReviewNeeded(LiveIntent intent,DesktopMatch match)
    {
        var state=intent.Check(dispatch.ScreenRevision);
        // Expiry cannot be turned into a new confirmation opportunity.
        if (state==FrameCheck.Stale) throw new StaleView("expired");
        return state==FrameCheck.Review && !SameEditor(intent,match);
    }

    void CheckEvidence(DesktopMatch match, bool automatic)
    {
        if (match.TaskStamp is { } task && task != TaskStamp())
            throw new LocalMiss("窗口标题或内容已变化，已撤下这一步。");
        if (match.Evidence is not { } proof) return;
        if (utterance is not { Stage:IntentStage.Ready } intent || intent.Progress.Id != proof.IntentId)
            throw new StaleView("turn");
        if (dispatch.ScreenRevision != proof.LocalRevision) throw new StaleView("revision");
        // A browser can finish loading a tab during the preview of another
        // installed app. The worker still checks source ownership and input,
        // then looks up the same unique destination again before dispatch.
        if (match.WindowTitleAtLookup != WindowCatalog.TitleStamp(target) &&
            !(automatic && IndependentLaunch(match))) throw new StaleView("title");
        // After a verified first edit the new target is resolved from the
        // updated UI, while the original utterance stamp remains attached.
        if (proof.LocalRevision != proof.Frame.Revision || !automatic) return;
        var state = intent.Check(proof.LocalRevision);
        if (state == FrameCheck.Stale) throw new StaleView("expired");
        // Named launches and switches use no coordinates. The dispatch worker
        // rechecks the installation or exact unique window and input ownership.
        bool namedWindow = match is { Method:Mechanism.Switch, RequireUniqueDestination:true,
            Command:{ Point:null, Target:null } } && match is
            ({ Command.Action:DesktopAction.OpenApp, Application.CanPreview:true } or
             { Command.Action:DesktopAction.Switch, Destination:not null, Application:null or BrowserLaunch });
        if (state == FrameCheck.Review && !namedWindow && !SameEditor(intent,match)) throw new StaleView("pixels");
    }

    // Every step resolves a new target. A subsequent user command, microphone
    // onset or focus loss invalidates outstanding confirmations and previews.
    internal async Task<Outcome> ExecutePlanAsync(DesktopPlan plan, bool allowSimple, CancellationToken ct,
        Action<DesktopMatch>? preview = null, Action<Applied>? applied = null, DesktopReview? review = null, bool guidance = false,
        LiveIntent? intent = null, WindowStepGuard? windowTask = null, DisplayBinding? displays = null)
    {
        if (plan.Steps.Count is < 1 or > DesktopPlan.Limit) return Outcome.Rejected;
        // Match invitations have their own foreground and session checks.
        if (plan.Steps.Any(s => s.Action is DesktopAction.Collaborate or DesktopAction.TextSize)) return Outcome.Rejected;
        if (windowTask != null && (allowSimple || review != null || intent != null || guidance || plan.Steps is not
            [{ Action: DesktopAction.Fill or DesktopAction.Check or DesktopAction.Uncheck or DesktopAction.Click or DesktopAction.Scroll }]))
            return Outcome.Rejected;
        if (plan.Steps.Any(s => s.DrawsOnly))
        {
            if (plan.Steps.Count == 1) return await UpdateDrawingAsync(plan.Steps[0], ct);
            InterruptPlan();
            return Outcome.Rejected;
        }
        var carry = !guidance && !dispatch.Busy && CanHoldFor(plan.Steps[0]);
        if (carry) SetCaption(null); // Carry pixels only, never transcript text into a review.
        else InterruptPlan();
        if (guidance && !plan.ReadOnly)
        {
            Hint.Text = "本次仅作指引，未执行操作。";
            return Outcome.Rejected;
        }
        if (!plan.ReadOnly && dispatch.Busy)
        {
            Hint.Text = ProviderBusy;
            return Outcome.Unverified;
        }
        if (plan.Steps.Any(s => s.ChangesForeground))
        {
            if (plan.Steps.Count != 1) return Outcome.Rejected;
            return await RunSwitch(plan.Steps[0],ct,preview,applied,allowSimple && review == null);
        }
        int ticket = version;
        var selected = target;
        var frame = selected.Frame;
        bool touched = false, issued = false;
        int refreshed = -1;
        string? explanation = null;
        ResultGate? resultGate = null;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (ticket != version || selected != target) throw new OperationCanceledException();
            if (!OwnsFocus()) throw new InvalidOperationException($"No foreground consent ({FocusOwner()})");
            if (frame.IsEmpty) throw new InvalidOperationException("Target unavailable");
            if (frame != target.Frame) throw new InvalidOperationException("Target frame changed");
            if (displays != null && !issued &&
                (dispatch.ScreenRevision != displays.Map.Revision || !displays.Current())) throw new StaleView();
        }
        try
        {
            // Resolve the entire read-only scene before drawing any of it. A
            // stale or missing target invalidates all numbers in the guide.
            if (plan.IsGuide)
            {
                var points = plan.Steps.Where(s=>s.Action == DesktopAction.Point).ToArray();
                if (!selected.Background && review == null && points.Length > 1 &&
                    points.All(s => s.Point == null))
                {
                    var scene = await ReadGuideAsync(selected,points,Check,ct);
                    Check();
                    if (intent != null)
                        for (int j=0; j<scene.Marks.Length; j++) scene.Marks[j] = WithEvidence(scene.Marks[j],intent,j+1);
                    ShowGuide(scene.Marks,plan.Steps.LastOrDefault(s=>s.Action==DesktopAction.Explain)?.Value,scene.Obstacles);
                    foreach (var mark in scene.Marks) preview?.Invoke(mark);
                    return Outcome.Pointed;
                }
                var space = FreeSpaceAsync(ct);
                var marks = new List<DesktopMatch>();
                foreach (var point in points)
                {
                    Check();
                    var match = await ResolvePoint(point, review, Check, ct, displays);
                    Check();
                    if (!match.ReadOnly || match.Frame != frame || marks.Any(m => m.Bounds == match.Bounds))
                        throw new InvalidOperationException("Guide targets must be distinct");
                    marks.Add(WithEvidence(match,intent,marks.Count+1));
                }
                var occupied = await space;
                Check();
                ShowGuide(marks, plan.Steps.LastOrDefault(s => s.Action == DesktopAction.Explain)?.Value, occupied);
                foreach (var mark in marks) preview?.Invoke(mark);
                return Outcome.Pointed;
            }
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                Check();
                var step = plan.Steps[i];
                var prefix = plan.Steps.Count > 1 ? $"{i + 1}/{plan.Steps.Count}    " : "";
                if (step.Action == DesktopAction.Explain)
                {
                    explanation = step.Value;
                    Hint.Text = explanation;
                    continue;
                }
                if (!carry) Clear();
                // Keep the last verified result visible during a fresh lookup.
                // A fleeting "locating" message between two edits just flashes.
                if (i == 0 || refreshed == i || !issued) Hint.Text = "正在定位…";
                if (LivePanel.IsVisible) ShowPhase("核对中", working: true);
                DesktopMatch match;
                bool mismatch = false;
                try
                {
                    match = step.Action == DesktopAction.Point ? await ResolvePoint(step, review, Check, ct, displays) :
                        await LocateAsync(step, ct);
                }
                catch (InvalidOperationException ex) when (windowTask == null && ex is not EditorIssue && step.Action == DesktopAction.Fill && step.Target != null)
                {
                    // A verbatim label is preferred. An alternative can only be
                    // offered for explicit review if there is one blank editor.
                    Check();
                    if (carry) { RetireCue(); carry = false; }
                    match = await LocateAsync(step with { Target = null }, ct);
                    mismatch = true;
                }
                Check();
                if (displays != null && step.Point is { } pixel &&
                    (issued || !match.ReadOnly && !displays.Hits(pixel, match.Bounds))) throw new StaleView();
                match = WithEvidence(match,intent,i+1);
                if (windowTask != null) match = windowTask.Bind(match);
                if (!match.ReadOnly) resultGate?.Verify(match);
                bool keepMarker = carry && !match.AlreadySet && HandOffCue(match);
                if (carry && !keepMarker) RetireCue();
                carry = false;
                if (match.AlreadySet)
                {
                    intent?.AlreadySatisfied(i + 1);
                    touched = true;
                    Hint.Text = prefix + match.SatisfiedLabel;
                    continue;
                }
                bool changed = !issued && intent != null && ReviewNeeded(intent,match);
                var automatic = allowSimple && !changed && !mismatch && refreshed != i && match.CanRunWithConsent && ArmPreview();
                ShowMatch(match, prefix, manual: false, keepMarker: keepMarker);
                preview?.Invoke(match);
                if (match.ReadOnly)
                {
                    Hint.Text = "已标出位置，没有点击。";
                    if (plan.Steps.Skip(i + 1).Any(s => s.Action != DesktopAction.Explain))
                    {
                        // Leave an intermediate pointer visible for the current pace.
                        // The next action will have its own cancellable preview.
                        await Task.Delay(Math.Max(PreviewTiming.Transition, PreviewMs), ct);
                    }
                    continue;
                }
                WindowFrame? before = null;
                string? manualReason = allowSimple && !automatic && InputSinceSpeech(Native.GetForegroundWindow(),Native.LastInputTick())
                    ? "刚才有新输入，请核对当前页面后确认。" :
                    changed ? "画面有变化，请核对当前目标。" : null;
                var previewDelay = automatic ? Task.Delay(PreviewTiming.For(step.Action, PreviewMs), ct) : Task.CompletedTask;
                if (review != null)
                {
                    Hint.Text = "正在复核，尚未执行";
                    before = await ReviewFrame(Check, ct);
                    if (match.Scope is not { } scope || !before.Matches(scope))
                        throw new InvalidOperationException("Review target changed");
                    var result = await review.Ask(DecisionStage.Before, step, [before.Jpeg], Check, ct);
                    if (result?.NeedsNewPlan == true)
                    {
                        InterruptPlan();
                        Hint.Text = "画面已变化，旧计划已停止。请按当前画面重新指示。";
                        if (issued) RequireFreshReview = true;
                        return issued ? Outcome.Unverified : Outcome.Stale;
                    }
                    if (!review.CanAutomate(result))
                    {
                        automatic = false;
                        manualReason = result == null ? "决策复核不可用，请手动核对后确认。" :
                            "本步需要你确认。请核对目标和操作内容。";
                    }
                }
                if (automatic)
                {
                    if (LivePanel.IsVisible) ShowPhase("预览中");
                    Hint.Text = LivePanel.IsVisible ? "即将执行" : "即将执行 · Esc 停止";
                    await previewDelay;
                }
                else
                {
                    DisarmPreview();
                    Hint.Text = demoRunning ? "正在预览，尚未写入" :
                        mismatch ? $"未找到「{step.Target}」。蓝框标出唯一的空白输入框，请核对后确认。" :
                        refreshed == i ? "窗口内容变化，已重新定位。请核对新位置，再次确认。" :
                        RequireFreshReview ? "此前的操作可能已生效。请核对当前窗口，再确认这一步。" :
                        manualReason ?? "";
                    if (LivePanel.IsVisible) ShowPhase("等你确认");
                    Confirm.IsEnabled = !demoRunning;
                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    approval = gate;
                    if (!demoRunning) ConfirmationAvailable?.Invoke(match);
                    await gate.Task.WaitAsync(ct);
                    if (approval == gate) approval = null;
                }
                Check();
                if (automatic && !issued && intent != null &&
                    ReviewNeeded(intent,match))
                {
                    // A visual change during the short countdown must not
                    // inherit automatic approval. Resolve once for review.
                    refreshed = i;
                    i--;
                    Clear();
                    continue;
                }
                if (windowTask != null)
                {
                    CheckEvidence(match, false);
                    windowTask.CheckApproval(await ReviewFrame(Check, ct));
                }
                if (before != null)
                {
                    var latest = await ReviewFrame(Check, ct);
                    if (DesktopReview.Change(before, latest) >= .035)
                    {
                        // Discard an old approval. Refresh only the uncommitted
                        // step, once; no previous write can be repeated.
                        if (refreshed == i) throw new InvalidOperationException("Unstable layout");
                        refreshed = i;
                        i--;
                        Clear();
                        continue;
                    }
                    before = latest;
                }
                if (LivePanel.IsVisible) ShowPhase("核对中", working: true);
                var next = plan.Steps.Skip(i+1).FirstOrDefault(s => s.Action is not (DesktopAction.Point or DesktopAction.Explain));
                resultGate = ResultGate.NeedsUpdate(match,next)
                    ? await ResultGate.BeforeAsync(selected,match,next!,ct) : null;
                Check();
                var receipt = await CommitAsync(match, ct);
                touched = issued = true;
                if (receipt.CanReview && review != null && before != null && !ct.IsCancellationRequested &&
                    ticket == version && match.Method is Mechanism.Invoke or Mechanism.Navigate)
                {
                    // The provider already received the gesture. Losing focus
                    // during verification must not report a clean cancellation
                    // or invite the caller to repeat it.
                    try
                    {
                        receipt = await CheckEffect(review, match, before, Check, ct);
                        RequireFreshReview = receipt.Outcome != Outcome.Done;
                    }
                    catch (Exception ex) when (ProviderErrors.Explain(ex) == null)
                    {
                        if (ticket == version)
                        {
                            InterruptPlan();
                            Hint.Text = "已发出操作，无法核对结果。后续步骤已停止。";
                        }
                        applied?.Invoke(receipt);
                        return Outcome.Unverified;
                    }
                }
                applied?.Invoke(receipt);
                if (receipt.Outcome != Outcome.Done)
                {
                    if (ticket == version) Hint.Text = receipt.Message;
                    return Outcome.Unverified;
                }
                // A completed edit remains verified if its provider took focus.
                // Only subsequent steps require a still-active session.
                if (i + 1 < plan.Steps.Count) Check();
                if (ticket == version) Hint.Text = prefix + receipt.Message;
                if (i + 1 < plan.Steps.Count)
                {
                    // A native value or checkbox readback and the focus check
                    // already fenced this edit. Drain posted UI work, then
                    // resolve the next control from scratch. Navigating and
                    // layout-changing gestures still need time to settle.
                    if (resultGate != null)
                    {
                        Hint.Text = "已输入，正在等新结果…";
                        await ControlWatch.WaitForStableAsync(selected,next!,ct,resultGate,Check);
                    }
                    else if (match.Method is Mechanism.Fill or Mechanism.Toggle)
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    else await ControlWatch.WaitForStableAsync(selected, plan.Steps[i + 1], ct);
                }
            }
            if (explanation != null) Hint.Text = explanation;
            return touched ? Outcome.Done : Outcome.Pointed;
        }
        catch (DesktopDispatch.InputChanged changed)
        {
            if (issued) RequireFreshReview = true;
            if (ticket == version) Withdraw(changed.Message);
            return issued ? Outcome.Unverified : Outcome.Stopped;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || ticket != version)
        {
            if (issued) RequireFreshReview = true;
            if (ticket == version)
            {
                InterruptPlan();
                if (issued) Hint.Text = "已完成部分操作，后续步骤已停止。请核对窗口。";
            }
            return issued ? Outcome.Unverified : Outcome.Stopped;
        }
        catch (Exception failure)
        {
            if (issued) RequireFreshReview = true;
            if (ProviderErrors.Explain(failure) != null)
            {
                if (ticket == version) InterruptPlan();
                throw;
            }
            StepFailed?.Invoke(failure);
            if (ticket == version)
            {
                InterruptPlan();
                Hint.Text = failure is StaleView ? "画面已变化，旧操作已撤下。请重新指示。" :
                    failure is ResultGate.Unchanged
                    ? (issued ? "已输入，未能确认新结果。请核对列表，尚未点击。" : "未能核对候选列表，请重新指示。")
                    : failure is EditorIssue edit ? edit.Message :
                    failure is LookupTimeout slow ? (issued ? "定位超时，后续已停止。请核对已完成的操作。" : slow.Message) :
                    failure is LocalMiss absent ? absent.Message :
                    "窗口或控件已变化，或找不到唯一目标。已停止后续操作，请核对结果。";
            }
            return issued ? Outcome.Unverified : Outcome.Rejected;
        }
    }
}
