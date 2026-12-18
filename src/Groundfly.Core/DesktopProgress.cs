namespace Groundfly.Core;

// One accepted desktop proposal. Only the dispatch worker and the session
// dispatcher share this state. There is no instruction text or target data.
internal sealed class DesktopProgress
{
    enum Step { Guide, Proposed, Dispatched, Verified, Satisfied, Unknown }
    readonly Lock gate = new();
    readonly Step[] steps;
    ActionEvidence? located;
    int? frame;
    bool closed;

    internal DesktopProgress(DesktopPlan plan) => steps = plan.Steps.Select(command =>
        command.DrawsOnly || command.Action is DesktopAction.Explain or DesktopAction.Point
            ? Step.Guide : Step.Proposed).ToArray();

    internal void Ready(int sequence)
    {
        lock (gate) if (!closed) frame = sequence;
    }

    internal void Locate(ActionEvidence evidence)
    {
        lock (gate) if (!closed)
            located = evidence.Step >= 1 && evidence.Step <= steps.Length ? evidence : null;
    }

    internal void Dispatched(ActionEvidence evidence)
    {
        // Match the whole claim, including turn, step, source frame, local
        // revision and lookup instant. A stale lookup has no authority.
        lock (gate)
        {
            if (closed || evidence != located) return;
            ref var step = ref steps[evidence.Step-1];
            if (step == Step.Proposed) step = Step.Dispatched;
        }
    }

    internal void ReadBack(Outcome result)
    {
        // The executor serializes steps. Only its first readback for the
        // current dispatch counts. A cancelled worker may finish much later.
        lock (gate)
        {
            if (closed || located is not { } evidence) return;
            ref var step = ref steps[evidence.Step-1];
            if (step == Step.Dispatched)
                step = result == Outcome.Done ? Step.Verified : Step.Unknown;
            // An issued ticket can complete as Unknown before its worker's
            // diagnostic notification runs. This cannot count as verified.
            else if (step == Step.Proposed && result == Outcome.Unverified)
                step = Step.Unknown;
        }
    }

    internal void AlreadySatisfied(int index)
    {
        lock (gate)
        {
            if (closed || located?.Step != index) return;
            ref var step = ref steps[index-1];
            if (step == Step.Proposed) step = Step.Satisfied;
        }
    }

    internal DesktopStatus Close(Outcome result, bool interrupted)
    {
        lock (gate)
        {
            closed = true;
            located = null;
            int expected = steps.Count(s => s != Step.Guide);
            int dispatched = steps.Count(s => s is Step.Dispatched or Step.Verified or Step.Unknown);
            int applied = steps.Count(s => s == Step.Verified);
            int satisfied = steps.Count(s => s == Step.Satisfied);
            bool incomplete = applied + satisfied < expected;
            bool uncertain = result == Outcome.Unverified || dispatched > applied ||
                incomplete && result is Outcome.Done or Outcome.Pointed;
            return new(expected,dispatched,applied,satisfied,
                incomplete && (interrupted || result == Outcome.Stopped),uncertain,frame);
        }
    }
}

internal readonly record struct DesktopStatus(int Expected, int Dispatched, int Applied, int AlreadySatisfied,
    bool Cancelled, bool Uncertain, int? LocalFrameSequence)
{
    // Explicit scalar allowlist. Neither an application message nor a clock,
    // user transcript, native identity or screen content goes into a receipt.
    internal void AppendTo(Dictionary<string,object> output)
    {
        output["expected"] = Expected;
        output["dispatched"] = Dispatched;
        output["applied"] = Applied;
        output["already_satisfied"] = AlreadySatisfied;
        output["partial"] = Applied + AlreadySatisfied > 0 && Applied + AlreadySatisfied < Expected;
        output["cancelled"] = Cancelled;
        output["uncertain"] = Uncertain;
        if (LocalFrameSequence is int sequence) output["local_frame_sequence"] = sequence;
    }
}
