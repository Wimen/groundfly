using System.Diagnostics;
using System.Security.Cryptography;

namespace Groundfly.Core;

// Local Stopwatch ticks. Sent means the socket write completed or the
// media adapter accepted the frame. Neither proves attention. VerifiedAt is the
// start of the latest matching sample at bind time, even after deduplication.
public sealed record ScreenStamp(int Sequence, long Revision, long CaptureStarted, long Sent, long VerifiedAt);

// One per live connection. Retain only numeric evidence and SHA-256 digests
// of the source image, before any wire-format or video encoding.
public sealed class ScreenTimeline
{
    readonly Lock gate = new();
    readonly Func<long> clock;
    readonly List<Write> writes = [];
    Observation? observed;
    long changedAt, workGeneration;

    public ScreenTimeline() : this(Stopwatch.GetTimestamp) { }
    internal ScreenTimeline(Func<long> clock) => this.clock = clock;

    internal sealed class Observation(ScreenTimeline owner, long revision, long started, byte[] digest,int width,int height,byte[]? area)
    {
        internal long Revision => revision;
        internal long Started => started;
        internal long WorkGeneration { get; set; }
        ReadOnlySpan<byte> Digest => digest;
        (int,int) Size => (width,height);
        internal bool Matches(Observation other) => revision == other.Revision && Size == other.Size && Digest.SequenceEqual(other.Digest);
        readonly byte[]? workArea = area is { Length:32 } ? (byte[])area.Clone() : null;
        internal bool SameWork(Observation other) => workArea!=null && other.workArea!=null &&
            revision==other.Revision && Size==other.Size && workArea.AsSpan().SequenceEqual(other.workArea);
        internal void Publish(long sent, bool current) => owner.Publish(this, sent, current);
    }

    sealed record Write(ScreenStamp Stamp, Observation Sample, bool Valid);

    internal Observation? Observe(long revision, long started, ReadOnlySpan<byte> data,int width=0,int height=0,byte[]? workArea=null)
    {
        var sample = new Observation(this, revision, started, SHA256.HashData(data),width,height,workArea);
        lock (gate)
        {
            if (observed != null && (revision < observed.Revision || started < observed.Started)) return null;
            if (observed == null || !observed.Matches(sample)) changedAt = started;
            if (observed == null || !observed.SameWork(sample)) workGeneration++;
            sample.WorkGeneration=workGeneration;
            return observed = sample;
        }
    }

    void Publish(Observation sample, long sent, bool current)
    {
        lock (gate)
        {
            if (sent < sample.Started || writes.Count > 0 &&
                (sample.Started <= writes[^1].Stamp.CaptureStarted || sent < writes[^1].Stamp.Sent)) return;
            var stamp = new ScreenStamp(writes.Count + 1, sample.Revision, sample.Started, sent, sample.Started);
            // A takeover or transient image change during the write cannot
            // retract bytes. Preserve their original revision for audit.
            writes.Add(new(stamp, sample, current && sample.Started >= changedAt));
        }
    }

    // Take both the exact and the fallback decision under one lock. A
    // successful write on a media worker can race the input boundary. It
    // must never be used to fill in a frame the user did not yet have.
    internal (ScreenStamp? Frame, bool Exact) AtBoundary(long revision, long bound)
    {
        lock (gate)
        {
            if (writes.Count == 0 || !writes[^1].Valid) return (null,false);
            var sent = writes[^1].Stamp;
            if (sent.Revision != revision || sent.Sent > bound)
                return (null,false);
            return Fresh(revision,bound)
                ? (sent with { VerifiedAt = observed!.Started }, true)
                : (sent, false);
        }
    }

    public ScreenStamp? Latest
    {
        get { lock (gate) return writes.Count == 0 ? null : writes[^1].Stamp; }
    }

    internal static readonly TimeSpan Freshness=TimeSpan.FromSeconds(2.5);

    bool Fresh(long revision,long now)
    {
        if (observed == null || observed.Revision != revision || writes.Count == 0 ||
            !writes[^1].Valid || !writes[^1].Sample.Matches(observed)) return false;
        return now >= observed.Started && now >= writes[^1].Stamp.Sent &&
            Stopwatch.GetElapsedTime(observed.Started, now) <= Freshness;
    }

    public ScreenStamp? Bind(long revision)
    {
        lock (gate) return Fresh(revision,clock()) ? writes[^1].Stamp with { VerifiedAt = observed!.Started } : null;
    }

    public bool IsCurrent(ScreenStamp stamp, long revision)
    {
        // A → B → A can leave the window, revision and final bytes identical.
        // Only an observation bound after the last change is still current.
        // Keep the earlier digest for comparison and manual review.
        lock (gate) return Fresh(revision,clock()) && Matches(stamp, revision) &&
            stamp.VerifiedAt >= changedAt && stamp.VerifiedAt <= observed!.Started;
    }

    // Supplementary evidence for a single focused native edit. Never
    // reclassify the complete frame. Each sample since the original write
    // must carry the same work area and editor identity, even on A → B → A.
    internal bool WorkAreaCurrent(ScreenStamp stamp,long revision,long? boundary=null)
    {
        lock (gate)
        {
            long now=boundary ?? clock();
            if (observed==null || observed.Revision!=revision || stamp.Revision!=revision ||
                stamp.Sequence<1 || stamp.Sequence>writes.Count || !writes[^1].Valid ||
                stamp.Sent>now || writes[^1].Stamp.Sent>now ||
                observed.Started>now || Stopwatch.GetElapsedTime(observed.Started,now)>Freshness)
                return false;
            var bound=writes[stamp.Sequence-1];
            return bound.Valid && bound.Stamp.Revision==revision &&
                bound.Stamp.CaptureStarted==stamp.CaptureStarted && bound.Stamp.Sent==stamp.Sent &&
                bound.Sample.WorkGeneration==workGeneration && writes[^1].Sample.WorkGeneration==workGeneration &&
                bound.Sample.SameWork(observed) && writes[^1].Sample.SameWork(observed);
        }
    }

    // A caller may compare an earlier write after further frames or a long
    // review. Image equality alone makes no assertion about freshness.
    public bool SameImage(ScreenStamp stamp, long revision)
    {
        lock (gate) return Matches(stamp, revision);
    }

    bool Matches(ScreenStamp stamp, long revision)
    {
        if (observed == null || stamp.Revision != revision || stamp.Sequence <= 0 || stamp.Sequence > writes.Count)
            return false;
        var write = writes[stamp.Sequence - 1];
        return write.Valid && write.Stamp.Revision == revision && write.Stamp.CaptureStarted == stamp.CaptureStarted &&
            write.Stamp.Sent == stamp.Sent && write.Sample.Matches(observed);
    }
}
