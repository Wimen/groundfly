using System.Diagnostics;

namespace Groundfly.Core;

// Client-side phases. A partial transcript or function argument can only
// produce a Delta. There is deliberately no action payload on this event.
public enum IntentStage { Begin, Delta, Ready, Completed, Cancelled }
public enum FrameCheck { Current, Review, Stale }
public readonly record struct IntentProgress(long Id, IntentStage Stage, int Updates, ScreenStamp? Frame);
public readonly record struct ActionEvidence(long IntentId, int Step, ScreenStamp Frame, long LocalRevision, long LocatedAt);

// One user utterance on the session dispatcher. Keep the image that was
// available at the provider's input boundary, even if newer images arrive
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
    long? sealedAt;
    bool exact;
    int updates, steps;
    public IntentStage Stage { get; private set; }
    public bool Open => Stage is IntentStage.Begin or IntentStage.Delta;
    public bool Active => Open || Stage == IntentStage.Ready;
    public IntentProgress Progress => new(id, Stage, updates, frame);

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
        Publish(IntentStage.Ready);
        return result;
    }

    // Later steps keep the original image and get a fresh local observation
    // after any verified edit. Both are necessary to explain their origin.
    public ActionEvidence Locate(int step, long localRevision)
    {
        if (Stage != IntentStage.Ready || step < 1 || step > steps || frame == null)
            throw new InvalidOperationException("No complete proposal for this step");
        return new(id,step,frame,localRevision,clock());
    }

    public void Complete()
    {
        if (Active) Publish(IntentStage.Completed);
    }

    public void Cancel()
    {
        if (Active) Publish(IntentStage.Cancelled);
    }
}
