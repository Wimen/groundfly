using Groundfly.Core;

// Only the Qwen transport goes through SessionWire. MOSS reports fixed events
// from its own protocol implementation, including the server's receipt ACK.
sealed class PracticeTrace(SessionWire? qwen, Action<string> log)
{
    readonly List<string> outcomes = [];
    int frames, confirmed, cancellations;
    QwenReply? lastReply;

    internal void Reply(QwenReply reply)
    {
        lastReply = reply;
        log($"matched Qwen reply {reply}");
    }
    bool proposed, paired, caption;

    internal int Frames => qwen?.Images ?? frames;
    internal bool Caption => qwen != null ? qwen.Captions != 0 : caption;
    internal IReadOnlyList<string> Receipts => qwen?.Outcomes ?? outcomes;

    internal void Moss(string eventName)
    {
        switch (eventName)
        {
            case "MOSS usage unavailable": break;
            case string s when System.Text.RegularExpressions.Regex.IsMatch(s,
                @"\AMOSS usage audio_ms=[0-9]{1,10} video_ms=[0-9]{1,10} searches=[0-9]{1,10}\z"): break;
            case "first caption" or "first stable caption": caption = true; break;
            case "tool proposal received": proposed = true; break;
            case "tool pair verified" or "async ticket verified": paired = true; break;
            case "cancel sent" or "cancel received": cancellations++; break;
            case "receipt confirmed":
                if (confirmed < outcomes.Count) confirmed++;
                break;
            case "session attached" or "session ready" or "media ready" or "transcript ready" or
                "tool pair rejected" or "reply completed" or "reply failed" or "reply aborted" or
                "receipt sent" or "interrupted" or "session closed" or "closing socket without final usage" or
                "local onset" or "speech started" or "speech stopped" or "no response" or "input completed" or
                "response started" or "reply audio announced" or "non-user response" or "user response bound" or "unbound proposal ignored" or
                "overlapping unbound proposal ignored" or
                "tool announcement accepted" or "tool announcement rejected" or "unbound tool summary" or
                "invalid proposal or mode" or "transcript revised" or "reply interrupted" or "spoken reply" or
                "async digest verified" or "no async digest" or "different tool response namespace" or
                "tool response carries run identity" or "missing turn" or "no stable text" or "tool without task" or
                "too many unresolved responses" or "explicit run binding" or "missing explicit run binding":
                break;
            default:
                const string receipt = "receipt outcome ";
                const string step = "proposal step ";
                if (eventName.StartsWith(step,StringComparison.Ordinal) &&
                    Enum.TryParse<DesktopAction>(eventName.AsSpan(step.Length),out var act) && Enum.IsDefined(act))
                    log($"proposal step {act}");
                else if (eventName.StartsWith("frame ", StringComparison.Ordinal) &&
                    int.TryParse(eventName.AsSpan(6), out int n) && n > 0)
                {
                    frames++;
                    log($"frame {n}");
                }
                else if (eventName.StartsWith(receipt, StringComparison.Ordinal) &&
                    Enum.TryParse<Outcome>(eventName.AsSpan(receipt.Length), out var status) && Enum.IsDefined(status))
                {
                    outcomes.Add(status.ToString());
                    log($"receipt outcome {status}");
                }
                return; // Never forward unknown provider text.
        }
        log(eventName);
    }

    internal bool Finished(int turns)
    {
        if (qwen != null)
        {
            // Late and unbound response.done packets must not end a new turn.
            return lastReply switch
            {
                QwenReply.Empty => throw new PracticeFailure("empty reply without an operation"),
                QwenReply.Explanation => throw new PracticeFailure("text reply without an operation"),
                QwenReply.Invalid => throw new PracticeFailure("unusable reply"),
                QwenReply.Summary or QwenReply.LocalReceipt => qwen.Receipts == turns,
                _ => false
            };
        }
        // An async effect may speak before or after it has been applied.
        // A completed spoken reply alone is never a successful tool call.
        return outcomes.Count > 0 && outcomes[^1] != "Stopped" && confirmed >= outcomes.Count;
    }

    internal void Check(int corrections)
    {
        if (qwen == null)
        {
            if (!proposed) throw new PracticeFailure("no tool proposal");
            if (!paired) throw new PracticeFailure("unverified tool ticket");
            if (confirmed < outcomes.Count) throw new PracticeFailure("missing receipt confirmation");
        }
        if (Receipts.Count == 0) throw new PracticeFailure("no action receipt");
        if (corrections > 0)
        {
            // MOSS can cancel a superseded tool instead of sending Stopped.
            if (Receipts.Count + cancellations != corrections + 1 || Receipts[^1] != "Done" ||
                Receipts.Take(Receipts.Count - 1).Any(status => status != "Stopped"))
                throw new PracticeFailure("missing interruption or revised receipt");
        }
        else if (!Receipts.SequenceEqual(["Done"])) throw new PracticeFailure("meeting action did not complete");
        if (Frames < 2) throw new PracticeFailure("missing follow-up frame");
    }
}

// Constructed only from fixed fixture diagnostics. Never print a provider
// exception message, a transcript, a proposed value or a URL in a live job.
sealed class PracticeFailure(string reason) : Exception(reason);
