using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Groundfly.Core;

// One image per decision. Only locally verified operations advance the task.
// A provider conversation may retain earlier frames within this grant.
public static class WindowTask
{
    public const int MaxSteps = 4;
    public const int MaxImages = MaxSteps + 1;
    public const int Seconds = 60;

    public enum Stop { Finished, Blocked, Invalid, Duplicate, Unchanged, Limit, NotVerified }
    public readonly record struct Report(Stop Reason, int Verified);

    public sealed class Turn
    {
        // Keep non-ASCII labels readable inside the user message. The outer
        // wire packet will apply its own JSON encoding.
        static readonly JsonSerializerOptions Format = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
        public int Number { get; }
        internal string Text { get; }
        // Only RunAsync owns and advances this list. Bind a continuation to
        // the actual task and its previous receipt, even for identical goals.
        readonly List<string> history;
        internal bool Follows(Turn previous, DesktopCommand command) =>
            ReferenceEquals(history, previous.history) && Number == previous.Number + 1 &&
            history.Count == Number - 1 && history[^1] == command.Label;

        internal Turn(string goal, List<string> verified)
        {
            history = verified;
            Number = verified.Count + 1;
            Text = JsonSerializer.Serialize(new { goal, verified, remaining = MaxSteps - verified.Count }, Format);
        }
    }

    public sealed class Step
    {
        internal DesktopCommand? Command { get; }
        internal bool Finished { get; }
        Step(DesktopCommand? command, bool finished) => (Command, Finished) = (command, finished);

        // This narrower vocabulary applies only to an opted-in window task.
        // A finish signal has no route into the ordinary desktop executor.
        internal static Step? Decode(string? arguments)
        {
            if (arguments is not { Length: > 0 and <= 4096 }) return null;
            try
            {
                using var doc = JsonDocument.Parse(arguments, new JsonDocumentOptions
                    { AllowDuplicateProperties = false, MaxDepth = 4 });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                    !root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array ||
                    steps.GetArrayLength() != 1) return null;
                var item = steps[0];
                if (item.ValueKind != JsonValueKind.Object ||
                    item.EnumerateObject().Any(p => p.Name is not ("action" or "target" or "value"))) return null;
                if (RealtimeResponse.Str(item, "action") == "finish")
                {
                    if (item.TryGetProperty("target", out _)) return null;
                    return RealtimeResponse.Str(item, "value") switch
                    {
                        "done" => new(null, true),
                        "blocked" => new(null, false),
                        _ => null
                    };
                }
                // Qwen sometimes echoes the same checkbox label in both
                // fields. Never prefer one name over another. The regular
                // decoder still enforces the label limit and action rules.
                if (RealtimeResponse.Str(item, "action") is "check" or "uncheck" or "click" &&
                    item.TryGetProperty("target", out _))
                {
                    if (RealtimeResponse.Str(item, "value") is not { } label ||
                        RealtimeResponse.Str(item, "target") != label) return null;
                    item = JsonSerializer.SerializeToElement(new { action = RealtimeResponse.Str(item,"action"), value = label });
                }
                var command = DesktopPlan.DecodeStep(item);
                return command switch
                {
                    { Action: DesktopAction.Fill or DesktopAction.Check or DesktopAction.Uncheck or DesktopAction.Scroll }
                        => new(command, false),
                    { Action: DesktopAction.Click } when BoardPoint.Parse(command.Value) == null => new(command, false),
                    _ => null
                };
            }
            catch (JsonException) { return null; }
            catch (InvalidOperationException) { return null; } // Invalid UTF-16 escape in a JSON string.
        }
    }

    // A click can be an alias for a checkbox. Do not let a change of verb,
    // case or replacement text turn the same target into another attempt.
    static string Key(DesktopCommand step) => step.Action switch
    {
        DesktopAction.Fill => "edit/" + step.Target,
        DesktopAction.Scroll => "scroll/" + step.Value,
        _ => "control/" + step.Value
    };

    public static async Task<Report> RunAsync(string goal,
        Func<CancellationToken, Task<byte[]>> observe,
        Func<Turn, byte[], CancellationToken, Task<Step?>> propose,
        Func<DesktopCommand, CancellationToken, Task<Outcome>> apply,
        CancellationToken ct)
    {
        if (!DesktopCommand.Literal(goal, 800)) throw new ArgumentException("Invalid request", nameof(goal));
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(Seconds));
        var token = budget.Token;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var verified = new List<string>(MaxSteps);
        byte[]? previous = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var frame = await observe(token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            QwenTurn.CheckImage(frame);
            if (previous != null && previous.AsSpan().SequenceEqual(frame))
                return new(Stop.Unchanged, verified.Count);

            var next = await propose(new Turn(goal, verified), frame, token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (next == null) return new(Stop.Invalid, verified.Count);
            if (next.Command is not { } command)
                return new(next.Finished ? Stop.Finished : Stop.Blocked, verified.Count);
            if (verified.Count == MaxSteps) return new(Stop.Limit, verified.Count);
            if (!seen.Add(Key(command))) return new(Stop.Duplicate, verified.Count);

            // The Windows dispatch gate owns cancellation across a native
            // call. Never abandon its receipt and start another observation.
            var outcome = await apply(command, token);
            if (outcome != Outcome.Done) return new(Stop.NotVerified, verified.Count);
            verified.Add(command.Label);
            previous = frame;
        }
    }
}
