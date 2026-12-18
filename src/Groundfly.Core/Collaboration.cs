using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Groundfly.Core;

// One persistent goal. The model chooses when to wait, when to act, and
// when the task is over. The host can reject a decision but cannot replace it.
public static partial class Collaboration
{
    public const int MaxFrames=36, MaxActions=16, Seconds=180;
    public enum Stop { Finished, Blocked, Invalid, Unverified, Limit, Unchanged, Cancelled }
    public readonly record struct Report(Stop Reason, int Frames, int Actions, int Waits);
    // Evidence for a silent continuation. It has no tool, target or dispatch
    // authority. Only an already published video frame may leave this boundary.
    public enum EvidenceSource { Control, Video }
    public readonly record struct Evidence(EvidenceSource Source,string Detail);
    // While a dispatched action still owns the handoff the model may
    // inspect its effect, but it cannot send another application input.
    public readonly record struct ReadFocus(string Text, bool OutcomeOnly);
    public delegate Task<Evidence> ReadChange(QwenVideoFrame video,ReadFocus focus,Action check,CancellationToken ct);
    public sealed record PageControl(string Role,string Label,string? Parent=null,bool Selected=false);
    // A checkpoint is only valid where a fresh read contains the complete
    // task state. In particular, a cleared text editor is not a checkpoint.
    public sealed record View(byte[] Image,string Facts,bool CompleteState=false,bool UserResumed=false)
    {
        // Null means no verified search page. An empty array means we are
        // still on that page, with no selectable headings in the viewport.
        // Link identities and invocation authority stay in the browser host.
        public string[]? ResultTitles { get; init; }
        // A subsequent verified page has a separate set of temporary IDs.
        // The browser owns the URL, element identity and dispatch permission.
        public PageControl[]? PageControls { get; init; }
        // A visual reaction alone (e.g. animation) cannot grant a second
        // pointer action. This is local evidence, never sent to the model.
        public bool ParticipantInput { get; init; }
        // The host saw another participant's input and a stable local
        // change after this completed visual dispatch. One-based, scoped
        // to this task. Never accept a dispatch number from a tool.
        public int? ParticipantAfterDispatch { get; init; }
        // An overlay belongs to this observation. It never reaches the
        // application executor, even on a host without a drawing surface.
        public Func<DesktopCommand,CancellationToken,Task<Outcome>>? ShowDrawing { get; init; }
        public ReadChange? ReadChangedView { get; init; }
        // A read-only check can veto a contradiction, never replace the proposal.
        public Func<Decision,string?>? Conflict { get; init; }
        // The host can compare the bound surface while inference is in
        // flight. A changed sample permanently retires the old observation,
        // even if A → B → A would look identical at the end.
        public Func<CancellationToken,Task<bool>>? StillCurrent { get; init; }
        // The user may already have acted while a standalone wait was in
        // flight. Do not present a prompt that refers to an old screen.
        public Func<CancellationToken,Task<bool>>? WaitStillCurrent { get; init; }
    }
    internal static readonly JsonSerializerOptions Json=new() { Encoder=JavaScriptEncoder.Create(UnicodeRanges.All) };

    // Session-local bookkeeping survives a transport rotation. Keep the
    // sequence of acknowledged action *kinds*, never field contents, user
    // text, screenshots, provider IDs, draft strings or unissued proposals.
    internal sealed class Progress
    {
        readonly List<string> verified=[];
        internal void Applied(Decision step) => verified.Add(step.Action);
        internal int Delegated { get; set; }
        internal int Satisfied { get; set; }
        internal int Dispatched { get; set; }
        internal object Snapshot(int frame,int waits) => new
        {
            version=frame, verified=verified.ToArray(), waits, handed_back=Delegated, already_satisfied=Satisfied,
            visual_inputs=Dispatched
        };
    }

    internal sealed class ChangedBeforeRequest : Exception { }
    internal sealed class MovedBeforeReceipt : Exception { }
    internal sealed class AwaitSpokenChoice : Exception { }

    public enum Phase { Observed, Proposed, Withheld, Presented, Waiting, Verified, Uncertain, Ended, Dispatched }
    public readonly record struct Transition(int Frame,Phase Stage,long ObservedAt,long At,int Verified);

    public sealed class Turn
    {
        public int Number { get; }
        internal long Intervention { get; init; }
        internal ReadChange? ReadChangedView { get; init; }
        internal CancellationToken Moved { get; init; }
        public bool Reconsidering => Receipt=="Rejected";
        internal bool CompleteState { get; }
        internal bool ChangedAfterDrawing { get; init; }
        internal bool ParticipantActed { get; init; }
        internal bool OutcomeOnly => Receipt=="Dispatched" && !ParticipantActed;
        internal bool HasSearchPage { get; }
        internal bool Monitored { get; init; }
        internal Func<CancellationToken,Task<bool>>? RecheckResume { get; init; }
        // No input or uncertain delivery can be recovered from prose.
        // Only a task already under active observation can request a new
        // spoken turn after an otherwise clean response without a tool.
        internal bool CanAskAgain => HasSearchPage || Monitored && ReadChangedView!=null &&
            Receipt is "Resumed" or "Changed" or "Done" or "HandedBack" or "Displayed";
        internal bool AfterVerifiedAction => CompleteState && Receipt=="Done" && last?.Command!=null;
        internal TaskTools Tools => TaskTools.Desktop;
        internal bool HasGoal(string requested) => goal==requested;
        internal string Text { get; }
        internal string Receipt { get; }
        internal bool CanCheck { get; init; }
        internal Decision? Refused { get; private set; }
        internal bool Reject(Decision step)
        {
            if (!CanCheck || step.Action=="blocked" || Refused!=null) return false;
            Refused=step;
            return true;
        }
        readonly object session;
        readonly string goal;
        readonly Decision? last;
        internal Turn(object session,int number,string goal,string facts,Decision? last,string receipt,bool completeState=false,
            string? userUpdate=null,object? progress=null,string[]? titles=null,PageControl[]? controls=null)
        {
            this.session=session;
            this.goal=goal;
            this.last=last;
            Receipt=receipt;
            Number=number;
            CompleteState=completeState && last!=null && receipt is "Changed" or "Done" or "Stale" or "Rejected" or "Resumed";
            // Never copy a proposed edit into the next observation. A task
            // that relies on reading text must use the current pixels and
            // the provider's own history, including after a verified write.
            var data=new Dictionary<string,object>
            {
                ["goal"]=goal, ["frame"]=number, ["facts"]=facts, ["previous"]=receipt
            };
            if (CompleteState && receipt!="Rejected" && last!.Action is "wait" or "click")
                data["lastAction"]=new { action=last.Action,value=last.Value };
            // Only the pause was resolved. It says nothing about completion
            // of the user's work. Never echo the old request or a page title.
            if (receipt=="Resumed" && last?.RequiresResume==true) data["hold_released"]=true;
            if (progress!=null) data["progress"]=progress;
            if (userUpdate!=null) data["user_update"]=userUpdate;
            HasSearchPage=titles!=null;
            if (titles!=null)
                data["search_results"]=titles.Select((title,i)=>new {id="r"+(i+1),title});
            if (controls!=null)
                data["page_controls"]=controls.Select((row,i)=>new
                {
                    id="p"+(i+1),role=row.Role,label=row.Label,parent=row.Parent,selected=row.Selected
                });
            Text=JsonSerializer.Serialize(data,Json);
        }

        // The prior observation consumed its own response, but no tool was
        // called. A new VAD control must supply a new ID and fresh pixels.
        internal bool Revisits(Turn omitted) =>
            omitted.CanAskAgain && (omitted.HasSearchPage || Monitored && ReadChangedView!=null) &&
            ReferenceEquals(session,omitted.session) && goal==omitted.goal &&
            Number==omitted.Number+1 && Number<=MaxFrames && Intervention>omitted.Intervention &&
            ReferenceEquals(last,omitted.last) &&
            (Receipt==omitted.Receipt || last?.Waiting==true && omitted.Receipt=="Changed" && Receipt=="Resumed");

        internal bool Follows(Turn previous, Decision step) =>
            ReferenceEquals(previous.session,session) && previous.goal==goal && ReferenceEquals(last,step) &&
            Number==previous.Number+1 && Number<=MaxFrames &&
            (previous.Refused!=null ? Receipt=="Rejected" && ReferenceEquals(previous.Refused,step) :
                !step.Terminal && (step.Waiting ? Receipt is "Changed" or "Resumed" :
                    step.IsDrawing ? Receipt is "Displayed" or "Stale" :
                    Receipt is "Done" or "Stale" or "HandedBack" or "AlreadySatisfied" ||
                    Receipt=="Dispatched" && step.Command is { Action:DesktopAction.Click, Point:not null }));
    }

    // At most one local comparison runs at a time. No transient frame
    // backlog, parallel model request or repeated input is created here.
    static async Task<bool> MonitorAsync(View view,Task<Decision?> proposal,TaskIntervention? control,
        long revision,CancellationToken ct)
    {
        if (view.StillCurrent==null) return true;
        while (!proposal.IsCompleted)
        {
            if (await Task.WhenAny(proposal,Task.Delay(300,ct))==proposal) break;
            ct.ThrowIfCancellationRequested();
            if (control?.Current(revision)==false || !await view.StillCurrent(ct).WaitAsync(ct)) return false;
        }
        // Recheck when a result races a sample or arrives before the timer.
        return !proposal.IsCompletedSuccessfully || control?.Current(revision)!=false &&
            await view.StillCurrent(ct).WaitAsync(ct);
    }

    // The client owns sampling, geometry and receipts. It cannot produce a
    // decision in response to a visual change. A wait never dispatches input.
    public static async Task<Report> RunAsync(string goal,
        Func<CancellationToken,Task<View>> observe,
        Func<Turn,byte[],CancellationToken,Task<Decision?>> propose,
        Func<Decision,CancellationToken,Task<Outcome>> execute,
        Action<Decision> display,CancellationToken ct,TaskIntervention? control=null,
        Action<Transition>? trace=null)
    {
        if (!DesktopCommand.Literal(goal,256)) throw new ArgumentException("Missing task goal",nameof(goal));
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(Seconds));
        var token=budget.Token;
        int frames=0,actions=0,waits=0;
        var progress=new Progress();
        long observedAt=0;
        void Stage(Phase stage) => trace?.Invoke(new(frames,stage,observedAt,Stopwatch.GetTimestamp(),actions));
        Report End(Stop reason)
        {
            Stage(Phase.Ended);
            return new(reason,frames,actions,waits);
        }
        object session=new();
        Decision? last=null;
        // A fresh local frame does not mean a silent tool continuation
        // used it. Keep one local edit identity until another action or a
        // fresh user turn. Never include its text in progress or receipts.
        DesktopCommand? verifiedEdit=null;
        View? prior=null;
        string receipt="Start";
        string? conflict=null;
        int objections=0, retiredReads=0;
        long? lastRevision=null;
        bool refreshView=false;
        // A verified control edit and a batch of mouse messages are different
        // evidence. Allow one visual input per handoff. Even a second tool
        // with a different point needs a new turn from the participant.
        long? pendingHandoff=null;
        while (frames<MaxFrames)
        {
            token.ThrowIfCancellationRequested();
            var (revision,update)=control==null ? (0L,(string?)null) : await control.Ready(token);
            if (control?.Ending!=null) return End(Stop.Cancelled);
            bool interrupted=lastRevision.HasValue && revision!=lastRevision;
            if (interrupted && update!=null) verifiedEdit=null;
            var captureStart=Stopwatch.GetTimestamp();
            View current;
            try { current=await observe(token).WaitAsync(token); }
            catch (TaskIntervention.Superseded) when (control?.Current(revision)==false)
            {
                refreshView=true;
                continue;
            }
            token.ThrowIfCancellationRequested();
            if (control?.Current(revision)==false) continue;
            QwenTurn.CheckImage(current.Image);
            var controls=current.PageControls?.ToArray();
            if (controls!=null && (current.ResultTitles!=null || control?.TrackPlanner==null ||
                current.StillCurrent==null || current.ReadChangedView==null || current.Conflict==null ||
                !TaskSearch.ValidControls(controls))) return End(Stop.Invalid);
            if (current.Facts.Length>4096 || current.ResultTitles is { } titles &&
                (titles.Length>10 || titles.Any(t=>!DesktopCommand.Literal(t,160))))
                return End(Stop.Invalid);
            // A question during a visual wait is not permission to act.
            // Establish a new baseline, including edits made during speech,
            // and wait for a subsequent change before asking for a decision.
            if (control?.TakeWaitBaseline(revision)==true)
            {
                if (last?.Action!="wait" || receipt!="Changed") return End(Stop.Invalid);
                // The host has discarded pre-question evidence and is now
                // watching for a new change against this exact baseline.
                if (pendingHandoff!=null && current.ParticipantAfterDispatch==null) pendingHandoff=revision;
                prior=current;
                lastRevision=revision;
                refreshView=false;
                await Task.Delay(180,token);
                continue;
            }
            // An explicit resume needs a new decision even if no pixels
            // changed. Never replay a confirmed or uncertain input.
            bool resume=current.UserResumed && receipt=="Stale";
            if (interrupted && last?.Waiting==true && receipt=="Changed") receipt="Resumed";
            resume|=interrupted && (receipt=="Stale" || receipt=="Resumed");
            // The capture/release confirmation can finish after the picture
            // containing the edit has already been shown. Only the pending
            // dispatch can wake once on that additional evidence. A plain
            // input tick still requires a distinct post-wait picture below.
            bool participant=pendingHandoff==revision && current.ParticipantAfterDispatch==progress.Dispatched &&
                current.StillCurrent!=null && current.ReadChangedView!=null;
            if (!participant && !resume && !refreshView && conflict==null && prior!=null &&
                current.Facts==prior.Facts && current.Image.AsSpan().SequenceEqual(prior.Image))
            {
                if (last?.Waiting!=true) return End(Stop.Unchanged);
                await Task.Delay(180,token);
                continue;
            }
            control?.Watch(revision,false);
            var facts=conflict==null ? current.Facts : current.Facts+" 上次建议没有执行。核对结果："+conflict;
            // A user can act during post-click readback, before a wait
            // even exists. A general input tick is insufficient here.
            // Consume the proof only after this observation stays fresh.
            if (participant) facts+=" 顺序已确认：先是你的点击，之后又观察到参与者操作及局部画面变化。本帧已包含两次变化。请按 current_view 核对当前轮次与结束状态，不要再等待已经发生的那次操作。";
            observedAt=captureStart;
            frames++;
            using var moved=current.ReadChangedView==null ? null : new CancellationTokenSource();
            // The trial's on-demand check shares the monitor. Never run two
            // window reads in parallel or forget a failed sample.
            Func<CancellationToken,Task<bool>>? recheck=null;
            if (control?.TrackPlanner is { RetrySpokenPlan:true } && control.SpokenResume(revision) &&
                receipt=="Resumed" && last?.Waiting==true && pendingHandoff==null &&
                current.ParticipantAfterDispatch==null && current.ResultTitles==null && controls==null &&
                current.ReadChangedView!=null && current.StillCurrent!=null)
            {
                recheck=new ResumeMonitor(current.StillCurrent).CheckAsync;
                current=current with { StillCurrent=recheck };
            }
            var turn=new Turn(session,frames,goal,facts,last,receipt,current.CompleteState,update,
                progress.Snapshot(frames,waits),current.ResultTitles,controls)
            {
                Intervention=revision,CanCheck=current.Conflict!=null || current.StillCurrent!=null || current.ShowDrawing!=null,
                ParticipantActed=participant,Monitored=current.StillCurrent!=null,
                RecheckResume=recheck,
                ChangedAfterDrawing=receipt=="Displayed" && prior!=null &&
                    (interrupted || participant || current.Facts!=prior.Facts || !current.Image.AsSpan().SequenceEqual(prior.Image)),
                ReadChangedView=current.ReadChangedView,Moved=moved?.Token ?? default
            };
            Stage(Phase.Observed);
            refreshView=false;
            Decision? step;
            bool fresh;
            try
            {
                var proposal=propose(turn,current.Image,token);
                try { fresh=await MonitorAsync(current,proposal,control,revision,token); }
                catch (TaskIntervention.Superseded) when (control?.Current(revision)==false)
                {
                    // Drain the corresponding proposal. It still owns its
                    // tool call and cannot be rebound to the next surface.
                    fresh=false;
                }
                if (!fresh) moved?.Cancel();
                step=await proposal.WaitAsync(token);
                retiredReads=0;
            }
            catch (AwaitSpokenChoice) when (control?.Current(revision)==false)
            {
                // Count this response against the observation budget, never
                // as a proposal or an action. Only new speech can restart it.
                waits++;
                Stage(Phase.Waiting);
                refreshView=true;
                continue;
            }
            catch (MovedBeforeReceipt) when (moved?.IsCancellationRequested==true)
            {
                // The old call is still pending. Re-sample without sending
                // an obsolete description or consuming a second call ID.
                Stage(Phase.Withheld);
                if (++retiredReads>=3) return End(Stop.Unchanged);
                --frames;
                refreshView=true;
                continue;
            }
            catch (Exception ex) when (ex is ChangedBeforeRequest or TaskIntervention.Superseded &&
                control?.Current(revision)==false)
            {
                // Not even a receipt went out. No wire frame was consumed,
                // and the prior call must stay available on resume.
                Stage(Phase.Withheld);
                --frames;
                refreshView=true;
                continue;
            }
            token.ThrowIfCancellationRequested();
            if (step==null) return End(Stop.Invalid);
            // The single outstanding proposal has now been attributed and
            // drained. Even a late finish cannot replace a spoken task end.
            if (control?.Ending!=null) return End(Stop.Cancelled);
            Stage(Phase.Proposed);
            bool repeat=receipt=="Displayed" && !turn.ChangedAfterDrawing && step.IsDrawing &&
                step.Command==last?.Command && step.Action!="annotation";
            bool handoff=last?.Waiting==true && prior!=null &&
                (receipt=="Resumed" || receipt=="Changed" && current.ParticipantInput && current.ParticipantAfterDispatch==null &&
                    !current.Image.AsSpan().SequenceEqual(prior.Image));
            prior=current;
            last=step;
            lastRevision=revision;
            if (control?.Current(revision)==false || !fresh)
            {
                Stage(Phase.Withheld);
                // Explicit holds suspend observation, not a location on a
                // particular screen. Respect one even while the user edits,
                // but suppress the stale cue and never overrule a newer turn.
                if (step.RequiresResume && control==null) return End(Stop.Invalid);
                if (step.RequiresResume && control!.Hold(revision))
                {
                    waits++;
                    receipt="Changed";
                    conflict=null;
                    Stage(Phase.Waiting);
                    continue;
                }
                // The proposal may finish after pause and even after resume.
                // Settle its call without rendering or executing its payload.
                if (step.Terminal)
                {
                    if (!turn.Reject(step) || ++objections>2) return End(Stop.Unchanged);
                    conflict="画面已变化。请根据这次的新画面核对结果。";
                    receipt="Rejected";
                    continue;
                }
                receipt=step.Waiting ? control?.Current(revision)==false ? "Resumed" : "Changed" : "Stale";
                refreshView=true;
                conflict=null;
                continue;
            }
            control?.Consume(revision);
            if (handoff || participant) pendingHandoff=null;
            // Only unissued proposals can be reconsidered on an unchanged
            // screen. The new frame still spends budget and gets a new ID.
            conflict=step.Action=="blocked" ? null : current.Conflict?.Invoke(step);
            bool pageAction=step.Command?.Action is DesktopAction.OpenLink or DesktopAction.ChooseOption;
            if (pageAction)
            {
                // Only the reply to this live observation can name one of
                // its rows. A number from a spoken turn grants nothing.
                if (control?.TrackPlanner?.Owns(turn,step)!=true) return End(Stop.Invalid);
                if (controls==null || !controls.AsSpan().SequenceEqual(current.PageControls) ||
                    !TaskSearch.Matches(controls,step.Command!))
                    conflict="本次没有执行。请核对新画面中的编号、类型和当前选项。若只看见当前值，请用 await_user 请用户展开或自行选择。";
            }
            // A participant moved before we could even announce a wait.
            // Reconcile one conflicting wait against another fresh read.
            // The proof has now been consumed. A second wait is final, and
            // an explicit voice-only hold is never reconsidered.
            if (participant && receipt=="Dispatched" && step.Action=="wait" && objections==0)
                conflict="上次点击后，参与者已经操作，先核对最新画面中的当前操作者和进度。轮到你时完成你的一步；仍须等待时说明还在等什么。";
            if (repeat) conflict="这条标注已显示。请等待用户或继续下一步。";
            if (pendingHandoff!=null && !step.Terminal && !step.IsDrawing && !step.Waiting)
                conflict="上一次点击已经发出。请先核对最新画面，等待对方操作或结束，不要重复点击。";
            if (conflict==null && control!=null && turn.CanCheck && verifiedEdit!=null &&
                step.Command==verifiedEdit)
                conflict="相同输入已核对成功，本轮没有重复写入。请核对剩余目标，不确定时请用户接手。";
            if (conflict!=null)
            {
                if (!DesktopCommand.Literal(conflict,160) || !turn.Reject(step)) return End(Stop.Invalid);
                receipt="Rejected";
                Stage(Phase.Withheld);
                if (++objections>2)
                {
                    // A complete but repeatedly vetoed visual proposal never
                    // touched the desktop. Keep the original task and stop
                    // observing until explicit handback. This grants no
                    // participant proof or retry of an uncertain dispatch.
                    if (control==null || step.Command is not { Action:DesktopAction.Click,Point:not null } ||
                        current.ReadChangedView==null || current.StillCurrent==null || current.Conflict==null ||
                        pendingHandoff!=null || frames>=MaxFrames || progress.Dispatched==0)
                        return End(Stop.Invalid);
                    if (control.HoldForPosition(revision))
                    {
                        waits++;
                        Stage(Phase.Waiting);
                    }
                    objections=0;
                    refreshView=true;
                    conflict="目标位置未能核对，点击没有发出。用户已重新交回控制，请重新看图确认是否已经完成这一步，不要重放旧指令。";
                }
                continue;
            }
            if (!step.IsDrawing) objections=0;
            if (!step.Terminal && (frames>=MaxFrames || !step.Waiting && !step.IsDrawing &&
                actions+progress.Dispatched>=MaxActions)) return End(Stop.Limit);
            if (step.IsDrawing)
            {
                if (current.ShowDrawing==null) return End(Stop.Invalid);
                Outcome result;
                try { result=await current.ShowDrawing(step.Command!,token).WaitAsync(token); }
                catch (TaskIntervention.Superseded) when (control?.Current(revision)==false) { result=Outcome.Stale; }
                token.ThrowIfCancellationRequested();
                if (result==Outcome.Stale || control?.Current(revision)==false)
                {
                    Stage(Phase.Withheld);
                    receipt="Stale";
                }
                else if (result==Outcome.Pointed)
                {
                    objections=0;
                    Stage(Phase.Presented);
                    display(step);
                    receipt="Displayed";
                }
                else
                {
                    if (result!=Outcome.Rejected || ++objections>2 || !turn.Reject(step)) return End(Stop.Invalid);
                    conflict="未显示这条标注。请重新确认位置或标注编号，也可以直接等待用户。";
                    Stage(Phase.Withheld);
                    receipt="Rejected";
                }
                // Capture exclusion means a successful drawing does not
                // change app pixels. The model still owes the next decision.
                refreshView=true;
                continue;
            }
            // The same coordinate can be presented as a guide or bound to
            // a verified canvas by the host. It is never a verified edit.
            bool visual=step.Command?.Point!=null;
            if ((step.RequiresResume || visual) && control==null) return End(Stop.Invalid);
            if (step.Waiting && current.WaitStillCurrent!=null)
            {
                bool relevant;
                try { relevant=await current.WaitStillCurrent(token).WaitAsync(token); }
                catch (TaskIntervention.Superseded) when (control?.Current(revision)==false) { relevant=false; }
                token.ThrowIfCancellationRequested();
                if (!relevant || control?.Current(revision)==false)
                {
                    // The wire still needs its own response to this wait.
                    // The user supplied the change before the cue appeared.
                    // A hold is valid even though the surface cue is not.
                    if (step.RequiresResume && control!.Hold(revision))
                    {
                        waits++;
                        Stage(Phase.Waiting);
                    }
                    receipt="Changed";
                    refreshView=true;
                    continue;
                }
            }
            Stage(Phase.Presented);
            display(step);
            token.ThrowIfCancellationRequested();
            if (step.Terminal) return End(step.Action=="finish" ? Stop.Finished : Stop.Blocked);
            if (step.Waiting)
            {
                waits++;
                // Do not poll or upload during an explicit hold. A later
                // revision wakes Ready and forces a new image even if equal.
                if (step.RequiresResume) control!.Hold(revision);
                else
                {
                    if (pendingHandoff!=null && current.ParticipantAfterDispatch==null) pendingHandoff=revision;
                    control?.Watch(revision,true);
                }
                Stage(Phase.Waiting);
                receipt="Changed";
                continue;
            }
            if (control?.Current(revision)==false) { receipt="Stale"; Stage(Phase.Withheld); continue; }
            Outcome outcome;
            try { outcome=await execute(step,token); }
            catch (TaskIntervention.Superseded) when (control?.Current(revision)==false)
            {
                // The final preflight was revoked before an input claim.
                outcome=Outcome.Stale;
            }
            if (outcome==Outcome.Stale) { receipt="Stale"; Stage(Phase.Withheld); continue; }
            // A human action never counts as our own verified write. Wait
            // for explicit handback, then let a fresh view settle the step.
            if (outcome==Outcome.Pointed && (pageAction || step.Action is "click" or "open_result") &&
                control!=null && control.Revision!=revision)
            {
                receipt="HandedBack";
                progress.Delegated++;
                refreshView=true;
                waits++;
                Stage(Phase.Waiting);
                continue;
            }
            if (outcome==Outcome.Duplicate && control!=null &&
                step.Action is "type" or "check" or "uncheck" or "append" or "new_line" or "replace_last")
            {
                if (receipt=="AlreadySatisfied") return End(Stop.Unchanged);
                receipt="AlreadySatisfied";
                progress.Satisfied++;
                refreshView=true;
                Stage(Phase.Withheld);
                continue;
            }
            if (visual && step.Action=="click" && outcome==Outcome.Dispatched && current.ReadChangedView!=null &&
                current.StillCurrent!=null && control?.Current(revision)==true)
            {
                // Local appearance changed. Only a new observation can tell
                // the planner whether that change met the user's goal.
                progress.Dispatched++;
                pendingHandoff=revision;
                verifiedEdit=null;
                receipt="Dispatched";
                refreshView=true;
                Stage(Phase.Dispatched);
                continue;
            }
            if (visual || outcome!=Outcome.Done)
            {
                Stage(outcome==Outcome.Unverified ? Phase.Uncertain : Phase.Withheld);
                return End(Stop.Unverified);
            }
            verifiedEdit=step.Command is { WritesText:true } edit ? edit : null;
            progress.Applied(step);
            receipt="Done";
            // A verified navigation or native selection can change the
            // available controls without changing the sampled pixels.
            if (pageAction) refreshView=true;
            actions++;
            Stage(Phase.Verified);
        }
        return End(Stop.Limit);
    }
}
