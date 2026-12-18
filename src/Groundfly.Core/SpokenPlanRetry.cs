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

    // A content part can veto an otherwise clean omission. No part
    // authorizes a new request, a call, an annotation or desktop input.
    internal void ObserveRetryPart(JsonElement packet)
    {
        if (Str(packet,"type") is not ("response.content_part.added" or "response.content_part.done"
            or "response.audio.delta" or "response.audio.done" or "response.audio_transcript.delta"
            or "response.audio_transcript.done" or "response.mcp_call_arguments.delta"
            or "response.mcp_call_arguments.done")) return;
        lock (gate)
        {
            if (response!=null) evidence!.Part(packet,response.Id);
        }
    }

    sealed partial class ReplyEvidence
    {
        bool ambiguous,added,done,partAdded;
        string? itemId,finalItem,finalPart;
        static bool Field(JsonElement value,string name) => value.ValueKind==JsonValueKind.Object &&
            value.TryGetProperty(name,out var field) && field.ValueKind!=JsonValueKind.Null;
        static bool ContainsTool(JsonElement value) =>
            Field(value,"call_id") || Field(value,"arguments") || Field(value,"name");
        static bool InvalidIndex(JsonElement value,string name) => value.TryGetProperty(name,out var index) &&
            (index.ValueKind!=JsonValueKind.Number || !index.TryGetInt32(out var i) || i!=0);
        bool SameItem(JsonElement end)
        {
            var item=end.GetProperty("output")[0];
            return !Field(end,"error") && !Field(item,"error") &&
                (itemId==null || Str(item,"id")==itemId) && (tool || !ContainsTool(item));
        }
        internal void Part(JsonElement packet,string id)
        {
            if (Str(packet,"response_id")!=id || Str(packet,"type") is not
                ("response.content_part.added" or "response.content_part.done") ||
                !packet.TryGetProperty("part",out var part) || Str(part,"type")!="text" || ContainsTool(part))
            { ambiguous=true; return; }
            ObserveItem(packet);
            if (Str(packet,"type")=="response.content_part.added")
            {
                if (partAdded || finalPart!=null || text!=null || Str(part,"text") is {Length:>0}) ambiguous=true;
                partAdded=true;
            }
            else if (finalPart!=null || (finalPart=Str(part,"text"))==null) ambiguous=true;
        }
        internal bool PureText(JsonElement end) => !ambiguous && !tool && message && text!=null &&
            (!partAdded || finalPart!=null) && (finalPart==null || finalPart==text) &&
            (!added || done) && (finalItem==null || finalItem==text) && SameItem(end);

        internal bool SingleTool(JsonElement end,string arguments) =>
            !ambiguous && !tainted && tool && !message && !partAdded && finalPart==null && (!added || done) &&
            end.GetProperty("output").GetArrayLength()==1 &&
            Str(end.GetProperty("output")[0],"call_id")==call && SameItem(end) &&
            Matches(arguments) && (finalItem==null || finalItem==arguments);

        internal void ObserveItem(JsonElement packet)
        {
            if (ambiguous) return;
            var kind=Str(packet,"type");
            bool wrapper=kind is "response.output_item.added" or "response.output_item.done";
            if (done || InvalidIndex(packet,"output_index") || InvalidIndex(packet,"content_index") ||
                Field(packet,"error") || kind is "response.text.done" or "response.text.delta" && ContainsTool(packet))
            { ambiguous=true; return; }
            var item=wrapper && packet.TryGetProperty("item",out var content) ? content : packet;
            var id=Str(item,wrapper ? "id" : "item_id");
            if (id!=null && (itemId!=null && id!=itemId || !DesktopCommand.Literal(id,256)))
            { ambiguous=true; return; }
            itemId??=id;
            if (!wrapper) return;
            if (Str(item,"type")=="message" && (ContainsTool(item) || Str(item,"role")!="assistant"))
            { ambiguous=true; return; }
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
