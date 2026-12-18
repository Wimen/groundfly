using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.WindowTask;

static class WindowTaskTests
{
    const string First = """{"steps":[{"action":"check","value":"Details"}]}""";
    const string Finish = """{"steps":[{"action":"finish","value":"done"}]}""";
    const string Blocked = """{"steps":[{"action":"finish","value":"blocked"}]}""";
    static byte[] Image(byte state) => [255, 216, state, 255, 217];

    public static async Task Run(Action<bool, string> check)
    {
        check(DesktopPlan.Decode(Finish) == null && DesktopPlan.Decode(Blocked) == null,
            "task finish signals do not extend voice or ordinary text permissions");
        const string mirror = """{"steps":[{"action":"check","value":"Show details","target":"Show details"}]}""";
        foreach (var action in new[] { "check", "uncheck", "click" })
        {
            string same = mirror.Replace("check",action);
            check(Step.Decode(same)?.Command == Step.Decode(First.Replace("check",action).Replace("Details","Show details"))?.Command
                && Step.Decode(same)?.Command is { Value:"Show details", Target:null } && DesktopPlan.Decode(same)==null,
                "only the task decoder canonicalizes an identical repeated label for " + action);
            check(Step.Decode(same.Replace("\"target\":\"Show details\"", "\"target\":\"Other button\""))==null,
                "different task names of equal length are ambiguous");
        }
        foreach (var invalid in new string?[]
        {
            null, "done", "{}", PlanTests.Good, First + First, First.Replace("Details",@"\ud800"), First.Replace("check","key"),
            """{"steps":[{"action":"open_app","value":"notepad"}]}""",
            First.Replace("check","switch"), First.Replace("check","append"), First.Replace("check","explain"),
            First.Replace("check","point"), First.Replace("check","replace_last"),
            First.Replace("check","screen_note"),
            """{"steps":[{"action":"annotation","value":"clear"}]}""",
            """{"steps":[{"action":"annotation","value":"text","text":"Hello","mark":1}]}""",
            """{"steps":[{"action":"key","value":"tab"}]}""",
            """{"steps":[{"action":"click","value":"OK","x":5,"y":7}]}""",
            """{"steps":[{"action":"check","value":"Save","x":5,"y":7}]}""",
            """{"steps":[{"action":"click","value":"OK","value":"Next"}]}""",
            """{"steps":[{"action":"finish","value":"done","target":"A"}]}""",
            mirror.Replace("check","scroll"), mirror.Replace("Show details","").Replace("check","click"),
            mirror.Replace("Show details",new string('a',81)), mirror.Replace("\"target\"", "\"target\":null,\"target\""),
            Finish.Replace("done","yes"), Finish.Replace("done","done "),"[\"done\"]"
        })
            check(Step.Decode(invalid) == null, "task rejects non-single, ambiguous and out-of-scope proposals");

        await Simulate(false, check);
        await Simulate(true, check);
        await Boundaries(check);
        await Interrupt(check);
        await Replies(check);
        await Session(check);
        await ReviewInterrupted(check);
    }

    // The second field's identity does not exist until the first native
    // receipt. A precomputed sequence or a reused image cannot pass.
    static async Task Simulate(bool moss, Action<bool, string> check)
    {
        const string goal = "展开详情，把新出现的字段填成周五";
        byte state = 0;
        int observed = 0, sent = 0, guards = 0, proposals = 0, writes = 0;
        string? label = null;
        var name = moss ? "MOSS" : "Qwen";
        string scripted = "";
        var qwen = new WindowTaskWire(_ => scripted);
        await using var planner = qwen.Open();
        Task<byte[]> Observe(CancellationToken token)
        {
            if (observed++ != writes) throw new Exception("capture before verified receipt");
            return Task.FromResult(Image(state));
        }
        async Task<Step?> Propose(Turn turn, byte[] jpeg, CancellationToken token)
        {
            var code = jpeg[2];
            if (turn.Number != ++proposals || code != state) throw new Exception("wrong observation");
            var args = code switch
            {
                0 => First,
                255 => Finish,
                _ => JsonSerializer.Serialize(new { steps = new[] { new { action="type",target="Field "+code,value="周五" } } })
            };
            string? prompt = null;
            byte[]? pixels = null;
            void Inspect(JsonElement e)
            {
                var kind = e.GetProperty(moss ? "action" : "type").GetString();
                if (kind == "session.update")
                {
                    var tool = e.GetProperty("session").GetProperty("tools")[0];
                    if (!moss) tool = tool.GetProperty("function");
                    var schema = tool.GetProperty("parameters").GetProperty("properties").GetProperty("steps");
                    var fields = schema.GetProperty("items").GetProperty("properties");
                    var actions = fields.GetProperty("action").GetProperty("enum").EnumerateArray().Select(v=>v.GetString());
                    if (schema.GetProperty("maxItems").GetInt32() != 1 || fields.EnumerateObject().Count() != 3 ||
                        !actions.SequenceEqual(["type","check","uncheck","click","scroll","finish"]))
                        throw new Exception("wrong task schema");
                }
                if (kind == "input_image_buffer.append") pixels = e.GetProperty("image").GetBytesFromBase64();
                if (kind != "conversation.item.create" ||
                    e.GetProperty("item").GetProperty("type").GetString() == "function_call_output") return;
                sent++;
                var items = e.GetProperty("item").GetProperty("content");
                if (moss) pixels = Convert.FromBase64String(items[0].GetProperty("image_url").GetString()!.Split(',')[1]);
                prompt = items[moss ? 1 : 0].GetProperty("text").GetString();
            }
            Step? next;
            if (moss)
            {
                var wire = new MossTestWire { Observe = Inspect };
                wire.Setup();
                wire.Emit("conversation.item.created", new { });
                wire.Emit("response.function_call_arguments.done", new { response_id="r",call_id="c",name="propose_steps",arguments=args });
                wire.Emit("response.done", new { response=new { id="r",status="completed",output=new[] { new {
                    type="function_call",status="completed",call_id="c",name="propose_steps",arguments=args } } } });
                wire.End();
                next = await new MossTurn(wire).PlanStepAsync(turn, jpeg, () => guards++, token);
                if (wire.Binary.Count != 0 || wire.Events.Last() != "session.close") throw new Exception("task media");
            }
            else
            {
                scripted = args;
                qwen.Observe = Inspect;
                next = await planner.ProposeAsync(turn, jpeg, () => guards++, token);
            }
            using var input = JsonDocument.Parse(prompt!);
            var user = input.RootElement;
            var history = user.GetProperty("verified").EnumerateArray().Select(p=>p.GetString()).ToArray();
            check(prompt!.Contains(goal) && user.GetProperty("goal").GetString() == goal && user.GetProperty("remaining").GetInt32() == MaxSteps-writes &&
                history.Length == writes && (writes < 1 || history[0] == "勾选 Details") &&
                (writes < 2 || history[1] == $"在「{label}」输入 周五") && pixels!.SequenceEqual(Image(state)),
                name + " uses only the approved goal, verified steps and current image");
            return next;
        }
        async Task<Outcome> Apply(DesktopCommand command, CancellationToken token)
        {
            await Task.Yield();
            if (state == 0 && command is { Action: DesktopAction.Check, Value: "Details" })
            {
                state = (byte)Random.Shared.Next(1,255);
                label = "Field " + state;
            }
            else if (state != 255 && command is { Action: DesktopAction.Fill, Value: "周五" } && command.Target == label)
                state = 255;
            else throw new Exception("action out of order");
            writes++;
            return Outcome.Done;
        }
        var result = await RunAsync(goal, Observe, Propose, Apply, planner.Token);
        check(result == new Report(Stop.Finished,2) && writes == 2 && observed == 3 && sent == 3 &&
            state == 255 && guards >= (moss ? 3 : 9), name + " observes a newly revealed target and verifies two writes");
        if (!moss) check(qwen is { Connections:1, Setups:1, Images:3, Requests:3, Receipts:2 },
            "one Qwen connection and manual configuration, fresh image per decision, two verified receipts");
    }

    static async Task Session(Action<bool,string> check)
    {
        static Task<Report> Run(QwenWindowSession session, Func<DesktopCommand,CancellationToken,Task<Outcome>> apply)
        {
            byte i = 0;
            return RunAsync("test", _ => Task.FromResult(Image(++i)),
                (turn,image,ct) => session.ProposeAsync(turn,image,()=>ct.ThrowIfCancellationRequested(),ct),
                apply, session.Token);
        }

        var wire = new WindowTaskWire(image => image[2] == MaxImages ? Finish : First.Replace("Details","Item " + image[2]));
        await using var session = wire.Open();
        int writes = 0;
        var result = await Run(session, (_,_) =>
        {
            if (wire.Receipts != writes || wire.Images != ++writes)
                throw new Exception("Sent a receipt or frame before verification");
            return Task.FromResult(Outcome.Done);
        });
        check(result == new Report(Stop.Finished, MaxSteps) && writes == MaxSteps &&
            wire is { Connections:1, Setups:1, Images:MaxImages, Requests:MaxImages, Receipts:MaxSteps },
            "five Qwen decisions use one connection with no summary or extra finish receipt");
        try { await Run(session, (_,_) => throw new Exception("reused finished session")); throw new Exception("expected failure"); }
        catch (InvalidOperationException) { }
        check(wire.Connections == 1 && wire.Images == MaxImages, "a closed grant cannot start another task");

        foreach (var prefix in new[] { "img-", "resp-", "call-" })
        {
            var stale = new WindowTaskWire(_ => First) { Rewrite = packet => packet.Replace(prefix+"2",prefix+"1") };
            await using var planner = stale.Open();
            int actions = 0;
            try
            {
                await Run(planner, (_,_) => { actions++; return Task.FromResult(Outcome.Done); });
                throw new Exception("Accepted reused " + prefix);
            }
            catch (Exception ex) when (ex is InvalidDataException or OperationCanceledException) { }
            check(actions == 1 && stale.Receipts == 1 && stale.Connections == 1 && planner.Token.IsCancellationRequested,
                "a repeated " + prefix + " identifier stops the task without replay");
        }

        var auto = new WindowTaskWire(_ => First)
        {
            Rewrite = packet => packet.Contains("session.updated")
                ? """{"type":"session.updated","session":{"turn_detection":{"type":"server_vad"}}}""" : packet
        };
        await using var automatic = auto.Open();
        try
        {
            await Run(automatic, (_,_) => throw new Exception("automatic VAD write"));
            throw new Exception("accepted server VAD");
        }
        catch (Exception ex) when (ex is InvalidDataException or OperationCanceledException) { }
        check(auto is { Connections:1, Setups:1, Images:0 }, "no window image if Qwen keeps voice detection enabled");

        var rejected = new WindowTaskWire(_ => First);
        await using var refused = rejected.Open();
        check(await Run(refused, (_,_) => Task.FromResult(Outcome.Unverified)) == new Report(Stop.NotVerified,0) &&
            rejected is { Images:1, Requests:1, Receipts:0 }, "no receipt, follow-up or retry for an unverified write");
        try
        {
            await refused.ProposeAsync(new Turn("test",["勾选 Details"]), Image(2), ()=>{}, refused.Token);
            throw new Exception("accepted a forged receipt");
        }
        catch (InvalidOperationException) { }
        check(rejected.Receipts == 0 && rejected.Images == 1, "another task cannot claim an outstanding tool call");

        var blocked = new WindowTaskWire(_ => First) { Pause = true };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await using var stalled = blocked.Open(stop.Token);
        var pending = Run(stalled, (_,_) => throw new Exception("late write"));
        try
        {
            await stalled.ProposeAsync(new Turn("second",[]), Image(2), ()=>{}, stalled.Token);
            throw new Exception("accepted overlapping user input");
        }
        catch (InvalidOperationException) { }
        stop.Cancel();
        try { await pending; throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { }
        check(blocked is { Requests:1, Images:1, Receipts:0 }, "one pending request, cancellation releases a stalled reader");
    }

    static async Task ReviewInterrupted(Action<bool,string> check)
    {
        foreach (var fault in new[] { "disconnect", "response.created", "input_image_buffer.rejected", "session.created", "input_audio_buffer.speech_started" })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var wire = new WindowTaskWire(_ => First);
            await using var planner = wire.Open(timeout.Token);
            int approvals = 0;
            try
            {
                await RunAsync("test", _ => Task.FromResult(Image(1)), (turn,image,ct) =>
                    planner.ProposeAsync(turn,image,()=>{},ct), async (_,token) =>
                    {
                        approvals++;
                        if (fault == "disconnect") wire.Disconnect();
                        else wire.Emit(new { type = fault });
                        await Task.Delay(Timeout.Infinite, token);
                        return Outcome.Done;
                    }, planner.Token);
                throw new Exception("kept disconnected approval");
            }
            catch (OperationCanceledException) { }
            check(!timeout.IsCancellationRequested && approvals == 1 && planner.Token.IsCancellationRequested &&
                wire is { Connections:1, Images:1, Receipts:0 }, "withdraw pending approval on " + fault);
        }
    }

    static async Task Boundaries(Action<bool,string> check)
    {
        int frames = 0, proposals = 0, attempts = 0;
        async Task<Report> Scenario(Func<int,string> reply, Outcome receipt = Outcome.Done, bool frozen = false)
        {
            frames = proposals = attempts = 0;
            return await RunAsync("test", _ => Task.FromResult(Image((byte)(frozen ? 1 : ++frames))),
                (_,_,_) => Task.FromResult(Step.Decode(reply(++proposals))),
                (_,_) => { attempts++; return Task.FromResult(receipt); }, CancellationToken.None);
        }
        foreach (var reason in Enum.GetValues<Outcome>().Where(o => o != Outcome.Done))
            check(await Scenario(_=>First,reason) == new Report(Stop.NotVerified,0) && frames == 1 && attempts == 1,
                "no new capture or retry after " + reason);
        check(await Scenario(_=>First,frozen:true) == new Report(Stop.Unchanged,1) && proposals == 1 && attempts == 1,
            "no additional upload for identical frames");
        check(await Scenario(i=>i == 1 ? First : First.Replace("check","click").Replace("Details","details")) ==
            new Report(Stop.Duplicate,1) && attempts == 1, "a click cannot replay a verified checkbox change");
        check(await Scenario(i=>$$"""{"steps":[{"action":"type","target":"Title","value":"{{i}}"}]}""") ==
            new Report(Stop.Duplicate,1) && attempts == 1, "changing the value does not allow a second write to one field");
        check(await Scenario(i=>First.Replace("Details","Item "+i)) == new Report(Stop.Limit,MaxSteps) &&
            frames == MaxImages && proposals == MaxImages && attempts == MaxSteps, "final image cannot authorize an extra action");
        check(await Scenario(i=>i==1 ? First : PlanTests.Good) == new Report(Stop.Invalid,1) && attempts == 1,
            "invalid second proposal preserves the first receipt");
        check(await Scenario(_=>Blocked) == new Report(Stop.Blocked,0) && attempts == 0, "blocked goal never writes");
        check(await Scenario(_=>Finish) == new Report(Stop.Finished,0) && attempts == 0, "model finish does not invent receipts");
    }

    static async Task Replies(Action<bool,string> check)
    {
        var turn = new Turn("test", []);
        var spoof = new MossTestWire();
        spoof.Setup();
        spoof.Emit("conversation.item.created",new { });
        spoof.Emit("output.transcript.done",new { text=First });
        spoof.Emit("response.ended",new { status="completed" });
        spoof.End();
        check(await new MossTurn(spoof).PlanStepAsync(turn,Image(1),()=>{},CancellationToken.None) == null,
            "task ignores a JSON-shaped MOSS transcript");
        var mixed = new WindowTaskWire(_ => PlanTests.ExplicitCheck);
        await using var session = mixed.Open();
        check(await session.ProposeAsync(turn,Image(1),()=>{},session.Token) == null,
            "task refuses a valid ordinary two-step Qwen plan as a whole");

        var mismatched = new MossTestWire();
        mismatched.Setup();
        mismatched.Emit("conversation.item.created",new { });
        mismatched.Emit("response.function_call_arguments.done",
            new { response_id="r",call_id="c",name="propose_steps",arguments=First });
        mismatched.Emit("response.done",new { response=new { id="r",status="completed",output=new[] {
            new { type="function_call",status="completed",call_id="c",name="propose_steps",arguments=Finish } } } });
        mismatched.End();
        check(await new MossTurn(mismatched).PlanStepAsync(turn,Image(1),()=>{},CancellationToken.None) == null,
            "task rejects mismatched tool arguments even when the second packet says done");
    }

    static async Task Interrupt(Action<bool,string> check)
    {
        using var cancel = new CancellationTokenSource();
        var delayed = new TaskCompletionSource<Step?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int actions = 0;
        var pending = RunAsync("test", _ => Task.FromResult(Image(1)), (_,_,_)=>delayed.Task,
            (_,_)=>{ actions++; return Task.FromResult(Outcome.Done); }, cancel.Token);
        cancel.Cancel();
        try { await pending; throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { }
        delayed.SetResult(Step.Decode(First));
        check(actions == 0 && pending.IsCanceled, "late proposal after takeover never reaches dispatch");

        using var revoke = new CancellationTokenSource();
        int reads = 0;
        try
        {
            await RunAsync("test",_=>{ reads++; return Task.FromResult(Image(1)); },
                (_,_,_)=>Task.FromResult(Step.Decode(First)),
                (_,_)=>{ revoke.Cancel(); return Task.FromResult(Outcome.Done); },revoke.Token);
            throw new Exception("expected cancellation");
        }
        catch (OperationCanceledException) { }
        check(reads == 1, "closing a task at readback prevents the next capture");

        var turn = new Turn("test", []);
        var wire = new WindowTaskWire(_ => First);
        await using var session = wire.Open();
        try
        {
            await session.ProposeAsync(turn, Image(1), () =>
            {
                if (wire.Setups == 1) throw new OperationCanceledException();
            }, session.Token);
            throw new Exception("expected scope rejection");
        }
        catch (OperationCanceledException) { }
        check(wire.Setups == 1 && wire.Images == 0, "Qwen checks scope after setup before uploading the image");
        var moss = new MossTestWire();
        moss.Setup();
        moss.End();
        try
        {
            await new MossTurn(moss).PlanStepAsync(turn, Image(1), () => throw new OperationCanceledException(), CancellationToken.None);
            throw new Exception("expected scope rejection");
        }
        catch (OperationCanceledException) { }
        check(!moss.Events.Contains("conversation.item.create") && moss.Events.Last() == "session.close",
            "MOSS checks scope before sending the image or text and still closes");
    }
}
