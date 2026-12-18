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
    public enum Stop { Finished, Blocked, Invalid, Unverified, Limit, Unchanged }
    public readonly record struct Report(Stop Reason, int Frames, int Actions, int Waits)
    {
        // Count model-delegated waits separately. They have no extra tool
        // call or receipt and must never inflate the number of observations.
        public int Handoffs { get; init; }
    }
    // Optional capability evidence must come from the observed surface.
    // It may veto a proposal or certify a handoff. It cannot make a plan.
    public interface IEvidence
    {
        string? Conflict(Decision step);
        bool ConfirmsHandoff(IEvidence previous,Decision step);
    }
    // A checkpoint is only valid where a fresh read contains the complete
    // task state. In particular, a cleared text editor is not a checkpoint.
    public sealed record View(byte[] Image,string Facts,bool CompleteState=false,bool UserResumed=false)
    {
        // A read-only check can veto a contradiction, never replace the proposal.
        public Func<Decision,string?>? Conflict { get; init; }
        public IEvidence? Evidence { get; init; }
        // The host can compare the bound surface while inference is in
        // flight. A changed sample permanently retires the old observation,
        // even if A → B → A would look identical at the end.
        public Func<CancellationToken,Task<bool>>? StillCurrent { get; init; }
        // The user may already have acted while a standalone wait was in
        // flight. Do not present a prompt that refers to an old screen.
        public Func<CancellationToken,Task<bool>>? WaitStillCurrent { get; init; }
    }
    static readonly JsonSerializerOptions Json=new() { Encoder=JavaScriptEncoder.Create(UnicodeRanges.All) };

    // Session-local bookkeeping survives a transport rotation. Keep the
    // sequence of acknowledged action *kinds*, never field contents, user
    // text, screenshots, provider IDs, draft strings or unissued proposals.
    internal sealed class Progress
    {
        readonly List<string> verified=[];
        internal void Applied(Decision step) => verified.Add(step.Action);
        internal int Delegated { get; set; }
        internal int Satisfied { get; set; }
        internal object Snapshot(int frame,int waits) => new
        {
            version=frame, verified=verified.ToArray(), waits, handed_back=Delegated, already_satisfied=Satisfied
        };
    }

    internal sealed class ChangedBeforeRequest : Exception { }

    public enum Phase { Observed, Proposed, Withheld, Presented, Waiting, Verified, Uncertain, Ended }
    public readonly record struct Transition(int Frame,Phase Stage,long ObservedAt,long At,int Verified);

    public sealed class Turn
    {
        public int Number { get; }
        internal long Intervention { get; init; }
        public bool Reconsidering => Receipt=="Rejected";
        internal bool CompleteState { get; }
        internal bool AfterVerifiedAction => CompleteState && Receipt=="Done" && last?.Command!=null;
        internal TaskTools Tools => TaskTools.For(goal);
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
        internal Turn(object session,int number,string goal,string facts,Decision? last,string receipt,bool completeState=false,string? userUpdate=null,bool waited=false,object? progress=null)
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
            if (progress!=null) data["progress"]=progress;
            if (userUpdate!=null) data["user_update"]=userUpdate;
            if (waited) data["waited"]=true;
            Text=JsonSerializer.Serialize(data,Json);
        }

        internal bool Follows(Turn previous, Decision step) =>
            ReferenceEquals(previous.session,session) && previous.goal==goal && ReferenceEquals(last,step) &&
            Number==previous.Number+1 && Number<=MaxFrames &&
            (previous.Refused!=null ? Receipt=="Rejected" && ReferenceEquals(previous.Refused,step) :
                !step.Terminal && (step.Waiting ? Receipt is "Changed" or "Resumed" : Receipt is "Done" or "Stale" or "HandedBack" or "AlreadySatisfied"));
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
        Action<Decision> display,CancellationToken ct,TaskIntervention? control=null,Action<Decision>? handoff=null,
        Action<Transition>? trace=null)
    {
        if (!DesktopCommand.Literal(goal,256)) throw new ArgumentException("Missing task goal",nameof(goal));
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(Seconds));
        var token=budget.Token;
        int frames=0,actions=0,waits=0,handoffs=0;
        var progress=new Progress();
        long observedAt=0;
        void Stage(Phase stage) => trace?.Invoke(new(frames,stage,observedAt,Stopwatch.GetTimestamp(),actions));
        Report End(Stop reason)
        {
            Stage(Phase.Ended);
            return new(reason,frames,actions,waits) { Handoffs=handoffs };
        }
        object session=new();
        Decision? last=null;
        View? prior=null;
        string receipt="Start";
        string? conflict=null;
        int objections=0;
        long? lastRevision=null;
        bool handedOff=false,refreshView=false;
        while (frames<MaxFrames)
        {
            token.ThrowIfCancellationRequested();
            var (revision,update)=control==null ? (0L,(string?)null) : await control.Ready(token);
            bool interrupted=lastRevision.HasValue && revision!=lastRevision;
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
            if (current.Facts.Length>4096) return End(Stop.Invalid);
            // An explicit resume needs a new decision even if no pixels
            // changed. Never replay a confirmed or uncertain input.
            bool resume=current.UserResumed && receipt=="Stale";
            if (interrupted && last?.Waiting==true && receipt=="Changed") receipt="Resumed";
            resume|=interrupted && (receipt=="Stale" || receipt=="Resumed" || handedOff);
            if (!resume && !refreshView && conflict==null && prior!=null && Equals(prior.Evidence,current.Evidence) &&
                current.Facts==prior.Facts && current.Image.AsSpan().SequenceEqual(prior.Image))
            {
                if (!handedOff && last?.Waiting!=true) return End(Stop.Unchanged);
                await Task.Delay(180,token);
                continue;
            }
            // The wait belongs to the model's *original* call. Keep its
            // Done receipt and identity until another observation is needed.
            // Do not fabricate a second wait proposal or consume a frame.
            if (!handedOff && !interrupted && receipt=="Done" && last?.WaitAfter==true &&
                prior is { CompleteState:true,Evidence:{ } before } &&
                current is { CompleteState:true,Evidence:{ } after } && after.ConfirmsHandoff(before,last))
            {
                prior=current;
                handedOff=true;
                waits++;
                handoffs++;
                Stage(Phase.Waiting);
                handoff?.Invoke(last);
                continue;
            }
            var facts=conflict==null ? current.Facts : current.Facts+" 上次建议没有执行。核对结果："+conflict;
            observedAt=captureStart;
            frames++;
            var turn=new Turn(session,frames,goal,facts,last,receipt,current.CompleteState,update,handedOff,
                progress.Snapshot(frames,waits))
                { Intervention=revision,CanCheck=current.Conflict!=null || current.Evidence!=null || current.StillCurrent!=null };
            Stage(Phase.Observed);
            handedOff=false;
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
                step=await proposal.WaitAsync(token);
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
            Stage(Phase.Proposed);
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
            if (step.WaitAfter && (!current.CompleteState || current.Evidence==null)) return End(Stop.Invalid);
            // Only unissued proposals can be reconsidered on an unchanged
            // screen. The new frame still spends budget and gets a new ID.
            conflict=step.Action=="blocked" ? null : current.Conflict?.Invoke(step) ?? current.Evidence?.Conflict(step);
            if (conflict!=null)
            {
                if (++objections>2 || !DesktopCommand.Literal(conflict,160) || !turn.Reject(step)) return End(Stop.Invalid);
                receipt="Rejected";
                Stage(Phase.Withheld);
                continue;
            }
            objections=0;
            if (!step.Terminal && (frames>=MaxFrames || !step.Waiting && actions>=MaxActions)) return End(Stop.Limit);
            if (step.RequiresResume && control==null) return End(Stop.Invalid);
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
            if (outcome==Outcome.Pointed && step.Action=="click" && !Decision.IsBoardTarget(step.Value) &&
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
            if (outcome!=Outcome.Done)
            {
                Stage(outcome==Outcome.Unverified ? Phase.Uncertain : Phase.Withheld);
                return End(Stop.Unverified);
            }
            progress.Applied(step);
            receipt="Done";
            actions++;
            Stage(Phase.Verified);
        }
        return End(Stop.Limit);
    }
}
