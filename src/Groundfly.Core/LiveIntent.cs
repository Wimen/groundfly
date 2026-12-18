using System.Diagnostics;

namespace Groundfly.Core;

// Client-side phases. A partial transcript or function argument can only
// produce a Delta. There is deliberately no action payload on this event.
public enum IntentStage { Begin, Delta, Ready, Completed, Cancelled }
public enum FrameCheck { Current, Review, Stale }
public readonly record struct IntentProgress(long Id, IntentStage Stage, int Updates, ScreenStamp? Frame)
{
    // Capture age and age of the last matching local sample are different
    // when an unchanged screen was deduplicated. Both use local ticks only.
    public long? ReadyAt { get; init; }
    public TimeSpan? CaptureToReady => ReadyAt is long ready && Frame is { } frame
        ? Stopwatch.GetElapsedTime(frame.CaptureStarted,ready) : null;
    public TimeSpan? VerifiedToReady => ReadyAt is long ready && Frame is { } frame
        ? Stopwatch.GetElapsedTime(frame.VerifiedAt,ready) : null;
}

public readonly record struct ActionEvidence(long IntentId, int Step, ScreenStamp Frame, long LocalRevision, long LocatedAt)
{
    // Location ends before UI painting and the user intervention window.
    public TimeSpan CaptureToLocation => Stopwatch.GetElapsedTime(Frame.CaptureStarted,LocatedAt);
}

// One user utterance on the session dispatcher. Keep the image that was
// available at the local end-of-speech boundary, even if newer images arrive
// during inference. An upload is not an acknowledgement of model attention.
public sealed class LiveIntent
{
    static long nextId;
    readonly long id = Interlocked.Increment(ref nextId);
    readonly ScreenTimeline timeline;
    readonly Action<IntentProgress>? observer;
    readonly Func<long> clock;
    readonly long revision;
    ScreenStamp? frame;
    DesktopProgress? progress;
    long? sealedAt, readyAt;
    bool exact, workBound;
    int updates, steps;
    public IntentStage Stage { get; private set; }
    public bool Open => Stage is IntentStage.Begin or IntentStage.Delta;
    public bool Active => Open || Stage == IntentStage.Ready;
    public IntentProgress Progress => new(id, Stage, updates, frame) { ReadyAt = readyAt };

    public LiveIntent(ScreenTimeline timeline, long revision, Action<IntentProgress>? observer = null)
        : this(timeline, revision, observer, Stopwatch.GetTimestamp) { }

    internal LiveIntent(ScreenTimeline timeline, long revision, Action<IntentProgress>? observer, Func<long> clock)
    {
        this.timeline = timeline;
        this.revision = revision;
        this.observer = observer;
        this.clock = clock;
        Publish(IntentStage.Begin);
    }

    void Publish(IntentStage stage)
    {
        Stage = stage;
        observer?.Invoke(Progress);
    }

    public void Delta()
    {
        if (!Open) return;
        ++updates;
        Publish(IntentStage.Delta);
    }

    public void Seal()
    {
        if (!Open || sealedAt != null) return;
        var boundary = clock();
        (frame,exact) = timeline.AtBoundary(revision,boundary);
        workBound = frame!=null && timeline.WorkAreaCurrent(frame,revision,boundary);
        sealedAt = boundary;
    }

    public FrameCheck Check(long current)
    {
        if (!Active || sealedAt is not { } bound || frame == null || revision != current ||
            frame.Sent > bound || frame.VerifiedAt > bound ||
            Stopwatch.GetElapsedTime(frame.VerifiedAt,bound) > TimeSpan.FromSeconds(2.5) ||
            Stopwatch.GetElapsedTime(bound,clock()) > TimeSpan.FromSeconds(12))
            return FrameCheck.Stale;
        return exact && timeline.IsCurrent(frame,current) ? FrameCheck.Current : FrameCheck.Review;
    }

    // Does not grant input or override a stale, absent or cancelled turn.
    public bool WorkAreaCurrent(long current) => workBound && frame!=null &&
        Check(current)!=FrameCheck.Stale && timeline.WorkAreaCurrent(frame,current);

    internal DesktopProgress? Track(DesktopPlan plan)
    {
        if (!Open || sealedAt == null || progress != null || plan.ReadOnly ||
            plan.Steps.Count is < 1 or > DesktopPlan.Limit ||
            plan.Steps.Any(s => s.Action is DesktopAction.Collaborate or DesktopAction.TextSize)) return null;
        return progress = new(plan);
    }

    public FrameCheck Ready(DesktopPlan plan, long current)
    {
        if (!Open) return FrameCheck.Stale;
        var result = Check(current);
        if (result == FrameCheck.Stale || plan.Steps.Count is < 1 or > DesktopPlan.Limit)
        {
            Cancel();
            return FrameCheck.Stale;
        }
        steps = plan.Steps.Count;
        readyAt = clock();
        progress?.Ready(frame!.Sequence);
        Publish(IntentStage.Ready);
        return result;
    }

    // Later steps keep the original image and get a fresh local observation
    // after any verified edit. Both are necessary to explain their origin.
    public ActionEvidence Locate(int step, long localRevision)
    {
        if (Stage != IntentStage.Ready || step < 1 || step > steps || frame == null)
            throw new InvalidOperationException("No complete proposal for this step");
        var evidence = new ActionEvidence(id,step,frame,localRevision,clock());
        progress?.Locate(evidence);
        return evidence;
    }

    // The claim runs on the dispatch worker. A cancellation can still leave
    // a completed readback or an uncertain result for the original step.
    public void Dispatched(ActionEvidence evidence) => progress?.Dispatched(evidence);
    public void ReadBack(Outcome result) => progress?.ReadBack(result);
    public void AlreadySatisfied(int step) => progress?.AlreadySatisfied(step);

    public void Complete()
    {
        if (Active) Publish(IntentStage.Completed);
    }

    public void Cancel()
    {
        if (Active) Publish(IntentStage.Cancelled);
    }
}
