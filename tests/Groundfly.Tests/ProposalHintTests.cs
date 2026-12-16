using Groundfly.Core;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

static partial class ConversationTests
{
    const string PlanTool = "propose_steps";
    const string FirstField = """{"steps":[{"action":"type","target":"会议主题","value":"项目}复盘"}""";
    const string BothFields = FirstField + """,{"action":"check","value":"显示议程"}]}""";

    static JsonElement Fragment(string delta, string id = "r", string call = "c", string item = "i", int index = 0) =>
        JsonSerializer.SerializeToElement(new { type = "response.function_call_arguments.delta",
            response_id = id, call_id = call, item_id = item, output_index = index, delta });

    static JsonElement Arguments(string args, string id = "r", string call = "c", string item = "i") =>
        JsonSerializer.SerializeToElement(new { type = "response.function_call_arguments.done",
            response_id = id, item_id = item, output_index = 0, call_id = call, name = PlanTool, arguments = args });

    static void HintParser(Action<bool,string> check)
    {
        List<TargetHint?> marks = [];
        var hint = new ProposalHint(PlanTool, marks.Add);
        foreach (var c in FirstField[..^1]) hint.Append(Fragment(c.ToString()));
        check(marks.Count == 0, "a brace inside a partial string never finishes a streamed step");
        hint.Append(Fragment("}"));
        hint.Append(Fragment(BothFields[FirstField.Length..]));
        hint.Complete(Arguments(BothFields));
        check(marks is [{ Label:"会议主题", Shape:MarkerShape.Box }],
            "a complete first step reveals the named field exactly once, never its value or a second mark");
        hint.Clear();
        hint.Clear();
        check(marks is [not null,null], "retirement of a speculative tool marker is idempotent");

        foreach (var input in new[] {
            """{"steps":[{"action":"type","value":"text"}]}""",
            """{"steps":[{"action":"key","value":"tab"}]}""",
            """{"steps":[{"action":"switch","value":"Browser"}]}""",
            """{"steps":[{"action":"point","value":"one","value":"two"}]}""",
            """{"steps":[{"action":"explain","value":"comment"}]}""",
            """{"steps":[{"action":"click","value":"label","x":10}]}""",
            """{"steps":[{"action":"point","value":"\uD800"}]}""",
            new string(' ',4097) + FirstField,
            """{"other":[{"action":"click","value":"something"}]}"""
        })
            new ProposalHint(PlanTool, marks.Add).Append(Fragment(input));
        check(marks.Count == 2, "malformed, oversized and unnamed steps never leak a label or a payload");

        foreach (var other in new[] { Fragment(" ",call:"new"), Fragment(" ",item:"new"), Fragment(" ",index:1) })
        {
            marks.Clear();
            hint = new(PlanTool,marks.Add);
            hint.Append(Fragment(FirstField));
            hint.Append(other);
            hint.Complete(Arguments(BothFields));
            check(marks is [not null,null], "a changed call, item or output slot retires the first marker");
        }
        marks.Clear();
        hint = new(PlanTool,marks.Add);
        hint.Append(Fragment(FirstField));
        hint.Complete(Arguments(BothFields.Replace("会议主题","会议地点")));
        check(marks is [not null,null], "a revised proposal cannot silently redirect a provisional marker");

        marks.Clear();
        hint = new(PlanTool,marks.Add);
        hint.Complete(Arguments("""{"steps":[{"action":"point","shape":"arrow","value":"标题","x":4,"y":1,"note":"note"}]}"""));
        check(marks is [{ Label:"标题", Shape:MarkerShape.Arrow }],
            "complete arguments can hint without deltas, excluding raw coordinates and annotations");
    }

    static async Task StreamedHints(Action<bool,string> check, CancellationToken timeout)
    {
        var wire = new Script();
        var skips = Channel.CreateBounded<bool>(1);
        var marks = new ConcurrentQueue<TargetHint?>();
        var actions = new ConcurrentQueue<DesktopPlan>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var capture = Source(wire,_=>{}) with {
            ToolHint = marks.Enqueue,
            NextSkip = ct => skips.Reader.ReadAsync(ct).AsTask()
        };
        var run = new QwenTurn(wire).ConverseDesktopAsync(capture, (plan,_) =>
        {
            actions.Enqueue(plan);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        void Begin(string id)
        {
            wire.Begin("u" + id);
            wire.End("u" + id);
            wire.Created(id);
        }
        void End(string id, string call, string args)
        {
            var item = new { type = "function_call", status = "completed", name = PlanTool, call_id = call, arguments = args };
            wire.Reply(JsonSerializer.Serialize(new { type = "response.done", response =
                new { id, status = "completed", output = new[] { item } } }));
        }
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,timeout);
            Begin("cancel");
            wire.Reply(Fragment(FirstField, "cancel","old").GetRawText());
            await wire.WaitUntil(() => marks.Count == 1,timeout);
            check(actions.IsEmpty && wire.Receipts.IsEmpty && !wire.AskedForCaptions, "no ASR, action or receipt for a partial tool");
            skips.Writer.TryWrite(true);
            await wire.WaitUntil(() => marks.Count == 2,timeout);
            check(marks.Last() == null, "F8 clears the early marker before arguments finish");

            Begin("bad");
            wire.Reply(Fragment(FirstField,"cancel","old").GetRawText());
            wire.Reply(Arguments(BothFields,"cancel","old").GetRawText());
            End("cancel","old",BothFields);
            wire.Reply(Arguments(BothFields,"bad","changed").GetRawText());
            await wire.WaitUntil(() => marks.Count >= 3,timeout);
            End("bad","changed",BothFields.Replace("会议主题","会议地点"));
            await wire.WaitUntil(() => marks.Count >= 4,timeout);
            check(marks.Count == 4 && marks.Last() == null && actions.IsEmpty && wire.Receipts.IsEmpty,
                "late deltas are ignored and conflicting final arguments withdraw the early mark");

            Begin("good");
            wire.Reply(Fragment(FirstField,"good","current").GetRawText());
            wire.Reply(Arguments(BothFields,"good","current").GetRawText());
            await wire.WaitUntil(() => marks.Count >= 5,timeout);
            check(actions.IsEmpty, "even complete arguments alone cannot dispatch a plan");
            End("good","current",BothFields);
            await wire.WaitFor("response.create",1,timeout);
            check(marks.Count == 6 && marks.Last() == null && actions.Count == 1 &&
                actions.Single().Steps.Count == 2 && wire.Receipts.Single() == "Done",
                "the final matching response dispatches both freshly decoded steps exactly once");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
