namespace Groundfly.Core;

public interface IChartSurface
{
    bool IsActive { get; }
    Chart Read();
    void Preview(Target target);
    void ClearPreview();
    bool TryClick(Target target);
}

public enum Outcome { Done, Pointed, Stopped, Duplicate, Rejected, LostFocus, Stale, Unverified }

// All calls must be on the owning UI dispatcher. There is no await between
// checking the generation, re-resolving the target, and dispatching one click.
public sealed class ControlLoop(IChartSurface surface, Func<Task> previewDelay)
{
    long generation;
    bool consumed;

    public long Interrupt()
    {
        generation++;
        consumed = false;
        surface.ClearPreview();
        return generation;
    }

    public bool Current(long ticket) => generation == ticket;

    public async Task<Outcome> RunAsync(long ticket, Goal goal, CancellationToken ct = default)
    {
        if (!Current(ticket) || ticket <= 0) return Outcome.Stopped;
        if (consumed) return Outcome.Duplicate;
        consumed = true;
        var steps = goal.Targets.ToArray();
        if (!Enum.IsDefined(goal.Mode) || steps.Length is < 1 or > 3 ||
            steps.Any(t => !Enum.IsDefined(t)) || steps.Distinct().Count() != steps.Length ||
            (goal.Mode == Mode.Apply && steps.GroupBy(t => (int)t / 2).Any(g => g.Count() > 1)))
            return Outcome.Rejected;

        try
        {
            foreach (var target in steps)
            {
                if (!Current(ticket) || ct.IsCancellationRequested) return Outcome.Stopped;
                if (!surface.IsActive) return Outcome.LostFocus;
                var before = surface.Read();
                var expected = before.With(target);
                if (goal.Mode == Mode.Apply && before == expected) continue;
                surface.Preview(target);
                try { await previewDelay().WaitAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Outcome.Stopped; }
                if (!Current(ticket) || ct.IsCancellationRequested) return Outcome.Stopped;
                if (!surface.IsActive) return Outcome.LostFocus;
                if (surface.Read() != before) return Outcome.Stale;
                if (goal.Mode == Mode.Point) continue;
                if (!surface.TryClick(target)) return Outcome.Stale;
                if (surface.Read() != expected) return Outcome.Unverified;
            }
            return goal.Mode == Mode.Point ? Outcome.Pointed : Outcome.Done;
        }
        finally
        {
            if (Current(ticket)) surface.ClearPreview();
        }
    }
}
