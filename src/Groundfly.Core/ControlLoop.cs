namespace Groundfly.Core;

public interface IChartSurface
{
    bool IsActive { get; }
    Chart Read();
    void Preview(Target target);
    void Preview(MonthEdit month);
    void ClearPreview();
    bool TryClick(Target target);
    bool TryEdit(MonthEdit month);
}

public enum Outcome { Done, Pointed, Stopped, Duplicate, Rejected, LostFocus, Stale, Unverified, Dispatched }

// All calls must be on the owning UI dispatcher. There is no await between
// checking the generation, re-resolving the target, and dispatching one edit.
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
        var month = goal.Edit;
        if (!Enum.IsDefined(goal.Mode) || steps.Length > 3 ||
            (month is null ? steps.Length == 0 : !month.Valid || steps.Length != 0 ||
                (goal.Mode == Mode.Point) != (month.Count == null)) ||
            steps.Any(t => !Enum.IsDefined(t)) || steps.Distinct().Count() != steps.Length ||
            (goal.Mode == Mode.Apply && steps.GroupBy(t => (int)t / 2).Any(g => g.Count() > 1)))
            return Outcome.Rejected;

        try
        {
            for (int i = 0; i < (month == null ? steps.Length : 1); i++)
            {
                if (!Current(ticket) || ct.IsCancellationRequested) return Outcome.Stopped;
                if (!surface.IsActive) return Outcome.LostFocus;
                var before = surface.Read();
                var expected = goal.Mode == Mode.Point ? before :
                    month is { } change ? before.With(change) : before.With(steps[i]);
                if (goal.Mode == Mode.Apply && before == expected) continue;
                if (month != null) surface.Preview(month);
                else surface.Preview(steps[i]);
                try { await previewDelay().WaitAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Outcome.Stopped; }
                if (!Current(ticket) || ct.IsCancellationRequested) return Outcome.Stopped;
                if (!surface.IsActive) return Outcome.LostFocus;
                if (surface.Read() != before) return Outcome.Stale;
                if (goal.Mode == Mode.Point) continue;
                if (!(month != null ? surface.TryEdit(month) : surface.TryClick(steps[i]))) return Outcome.Stale;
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
