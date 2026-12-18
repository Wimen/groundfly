using System.Diagnostics;
using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

public static partial class Collaboration
{
    // Both the regular sampler and the extra preflight compare against
    // the original observation. A transient failure is irreversible.
    sealed class ResumeMonitor(Func<CancellationToken,Task<bool>> sample)
    {
        readonly SemaphoreSlim gate=new(1);
        bool current=true;

        internal async Task<bool> CheckAsync(CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                if (!current) return false;
                current=false;
                return current=await sample(ct).WaitAsync(ct);
            }
            finally { gate.Release(); }
        }
    }
}

internal sealed partial class LiveMedia
{
    // Shared by all tasks on this particular connection.
    int spent;
    internal bool ClaimPlanRetry() => Interlocked.Exchange(ref spent,1)==0;
    internal ScreenStamp? ResumeFrame(QwenVideoFrame video) =>
        input.Timeline?.Latest is { } stamp && stamp.CaptureStarted==video.CaptureStarted &&
        stamp.Revision==video.Revision && SameResumeFrame(stamp) ? stamp : null;

    internal bool SameResumeFrame(ScreenStamp stamp) =>
        peer!=null && VideoAuthorized && stopVideo?.IsCancellationRequested!=true &&
        input.CanShare() && input.ScreenRevision?.Invoke() is { } revision &&
        input.Timeline?.IsCurrent(stamp,revision)==true;
}

public sealed partial class QwenTrackPlanner
{
    // Opt-in only for controlled protocol trials. A second response.create
    // without a new input is not guaranteed to work by the provider.
    internal bool RetrySpokenPlan { get; set; }
    static readonly TimeSpan ResponseLimit=TimeSpan.FromSeconds(18);
    bool cleanOmission,retrying;

    async Task<Collaboration.Decision?> RetryOnceAsync(Collaboration.Turn turn,ScreenStamp stamp,
        long started,Action check,CancellationToken ct)
    {
        // This never creates a new turn. Only the original, explicitly
        // resumed hold may use its already delivered observation again.
        if (turn is not { Receipt:"Resumed", HasSearchPage:false, RecheckResume:{ } recheck } ||
            accepted?.Waiting!=true || turn.Number>=Collaboration.MaxFrames) return null;

        bool Current() => !ct.IsCancellationRequested && !turn.Moved.IsCancellationRequested &&
            Volatile.Read(ref spokenCall)==null && guard() && cleanLane?.Invoke()==true &&
            media.Quiet && control.SpokenResume(turn.Intervention) && media.SameResumeFrame(stamp) &&
            Stopwatch.GetElapsedTime(started)<ResponseLimit;
        void RequireCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidDataException("Spoken handback expired");
            check();
        }
        if (!Current() || !await recheck(ct) || !Current() || !media.ClaimPlanRetry()) return null;
        check();
        TaskCompletionSource<Collaboration.Decision?> next=new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Check the same observation after the writer acquires its lane.
        // Never resend function_call_output or synthesize a user message.
        await media.SendAsync(QwenTurn.Packet("response.create"),ct,()=>
        {
            RequireCurrent();
            lock (gate)
            {
                if (pending!=null || response!=null || submitted!=null || preceding!=null)
                    throw new InvalidDataException("Unsettled RTC request");
                pending=next;
                submitted=turn;
                retrying=true;
                cleanOmission=discarded=false;
            }
        });
        RequireCurrent();
        var remaining=ResponseLimit-Stopwatch.GetElapsedTime(started);
        if (remaining<=TimeSpan.Zero) throw new TimeoutException("Spoken handback expired");
        var result=await next.Task.WaitAsync(remaining,ct);
        retrying=false;
        RequireCurrent();
        if (!await recheck(ct)) throw new InvalidDataException("Spoken handback view changed");
        RequireCurrent();
        return result;
    }

    sealed partial class ReplyEvidence
    {
        bool ambiguous,added,done;
        string? itemId,finalItem;
        bool SameItem(JsonElement end) => itemId==null || Str(end.GetProperty("output")[0],"id")==itemId;
        internal bool PureText(JsonElement end) => !ambiguous && !tool && message && text!=null &&
            (!added || done) && (finalItem==null || finalItem==text) && SameItem(end);

        internal bool SingleTool(JsonElement end,string arguments) =>
            !ambiguous && !tainted && tool && !message && (!added || done) &&
            end.GetProperty("output").GetArrayLength()==1 &&
            Str(end.GetProperty("output")[0],"call_id")==call && SameItem(end) &&
            Matches(arguments) && (finalItem==null || finalItem==arguments);

        internal void ObserveItem(JsonElement packet)
        {
            if (ambiguous) return;
            var kind=Str(packet,"type");
            bool wrapper=kind is "response.output_item.added" or "response.output_item.done";
            if (done || packet.TryGetProperty("output_index",out var index) &&
                (index.ValueKind!=JsonValueKind.Number || !index.TryGetInt32(out var i) || i!=0))
            { ambiguous=true; return; }
            var item=wrapper && packet.TryGetProperty("item",out var content) ? content : packet;
            var id=Str(item,wrapper ? "id" : "item_id");
            if (id!=null && (itemId!=null && id!=itemId || !DesktopCommand.Literal(id,256)))
            { ambiguous=true; return; }
            itemId??=id;
            if (!wrapper) return;
            if (kind=="response.output_item.added")
            {
                if (added || tool || message) ambiguous=true;
                added=true;
                return;
            }
            done=true;
            if (Str(item,"status")!="completed") { ambiguous=true; return; }
            if (Str(item,"type")=="function_call") finalItem=Str(item,"arguments");
            else if (Str(item,"type")=="message" && Str(item,"role")=="assistant" &&
                item.TryGetProperty("content",out var parts) && parts.ValueKind==JsonValueKind.Array &&
                parts.GetArrayLength()==1 && Str(parts[0],"type")=="text")
                finalItem=Str(parts[0],"text");
            if (finalItem==null) ambiguous=true;
        }
    }
}
