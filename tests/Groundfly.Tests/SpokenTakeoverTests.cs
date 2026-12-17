using Groundfly.Core;
using System.Collections.Concurrent;
using System.Text.Json;

static partial class ConversationTests
{
    static void Proposal(Script wire,string id, bool created=false, string args=BothFields)
    {
        var call = "call-" + id;
        if (!created) wire.Created(id);
        wire.Reply(Arguments(args,id,call).GetRawText());
        var item = new { type = "function_call", status = "completed", name = PlanTool, call_id = call, arguments = args };
        wire.Reply(JsonSerializer.Serialize(new { type = "response.done", response =
            new { id, status = "completed", output = new[] { item } } }));
    }

    static async Task SpokenStop(Action<bool,string> check,CancellationToken ct)
    {
        foreach (var (option,name) in new[]{(QwenVad.Semantic,"semantic_vad"),(QwenVad.SemanticEc,"semantic_vad_ec"),
            (QwenVad.Server,"server_vad")})
        {
            var session = JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true,vad:option));
            var vad = session.GetProperty("turn_detection");
            check(vad.GetProperty("type").GetString()==name && vad.EnumerateObject().Count()==1 &&
                session.GetProperty("input_audio_transcription").ValueKind==JsonValueKind.Null &&
                JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(false,vad:option)).GetProperty("turn_detection").ValueKind==JsonValueKind.Null,
                $"the {name} experiment changes only the detector and keeps captions opt-in");
        }

        check(new[]{"停一下。"," 等一下 ","请停止操作！","先暂停","Cancel.","PLEASE STOP"}
            .All(SpeechCue.Withdraw),"only a complete stop phrase can veto a turn");
        check(new string?[]{null,"","点击取消","暂停音乐","输入 等一下","停一下，然后点保存","停止？","「停止」",
            "Please stop playback","cancel subscription","Click Cancel","暂停\n输入"}
            .All(s=>!SpeechCue.Withdraw(s)),"quoted controls, dictation and compound requests are not standalone stops");

        check(new[] { "点击收藏，改成。", "点击日落，然后点击松林，改为。", "切到日历，换成…", "勾选显示议程, 换为！" }
            .All(SpeechCue.IncompleteCorrection), "an incomplete final Mandarin correction vetoes a preceding action");
        check(new string?[] { null, "", "改成", "点击「换为」", "点击改成", "点击收藏，改成点击帮助", "输入标题，改为。",
            "追加 句末，改成。", "请帮我输入，换成。", "切到日历，改为？", "怎么把时间改为。" }
            .All(line => !SpeechCue.IncompleteCorrection(line)),
            "a quoted label, dictated literal, question or complete correction is not an unfinished action");

        var wire = new Script();
        var phases = new ConcurrentQueue<VoicePhase>();
        var replies = new ConcurrentQueue<QwenReply>();
        var captions = new ConcurrentQueue<string?>();
        var actions = new ConcurrentQueue<CancellationToken>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var capture = Source(wire,_=>{}) with
        {
            Phase=phases.Enqueue, ReplyCompleted=replies.Enqueue, Caption=captions.Enqueue
        };
        var run = new QwenTurn(wire).ConverseDesktopAsync(capture,async (_,token)=>
        {
            actions.Enqueue(token);
            if (actions.Count==1) await Task.Delay(Timeout.Infinite,token);
            return Outcome.Done;
        },stop.Token);
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,ct);

            wire.Begin("A");
            wire.Final("A","请停一下。");
            wire.End("A");
            Proposal(wire,"a");
            wire.Begin("B");
            wire.End("B");
            wire.Created("b");
            wire.Final("B","取消操作");
            Proposal(wire,"b",created:true);
            await wire.WaitUntil(()=>phases.Count(p=>p==VoicePhase.Interrupted)==2,ct);
            check(replies.IsEmpty && actions.IsEmpty && wire.Receipts.IsEmpty,
                "a final stop before commit or during inference retires the matching reply");

            wire.Begin("revision");
            wire.End("revision");
            wire.Created("revision");
            wire.Final("revision","点击收藏，改为。");
            Proposal(wire,"revision",created:true);
            await wire.WaitUntil(()=>phases.Count(p=>p==VoicePhase.Interrupted)==3,ct);
            check(replies.IsEmpty && actions.IsEmpty && wire.Receipts.IsEmpty,
                "an unfinished correction retires the old proposal while the model is thinking");

            wire.Begin("C");
            wire.Delta("C","停","一下");
            wire.End("C");
            Proposal(wire,"c");
            await wire.WaitUntil(()=>actions.Count==1,ct);
            wire.Final("C","等一下！");
            await wire.WaitFor("conversation.item.create",1,ct);
            check(actions.First().IsCancellationRequested && wire.Receipts.SequenceEqual(["Stopped"]) &&
                !wire.Sent.Contains("response.create") && captions.Contains("停一下"),
                "a partial stop does not cancel but a late matching final revokes the pending preview");

            wire.Begin("D");
            wire.Final("C","停一下");
            wire.Delta("D","点击收藏，","改为");
            wire.Delta("D","暂停","");
            wire.Final("D","请在备注里输入暂停");
            wire.End("D");
            Proposal(wire,"d");
            await wire.WaitFor("response.create",1,ct);
            wire.Text("done","已记录");
            await wire.WaitUntil(()=>replies.Contains(QwenReply.Summary),ct);
            check(actions.Count==2 && wire.Receipts.SequenceEqual(["Stopped","Done"]) &&
                replies.SequenceEqual([QwenReply.Proposal,QwenReply.Proposal,QwenReply.Summary]) &&
                !wire.MicClosed,"late stop and revised partial cannot prevent the next independent operation");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task MissingCorrection(Action<bool,string> check,CancellationToken ct)
    {
        using var empty = JsonDocument.Parse("""{"output":[{"type":"message","content":[{"type":"text","text":" \n "}]}]}""");
        check(LiveConversation<DesktopPlan>.Reply(empty.RootElement)==null,
            "a whitespace-only reply cannot hide the invitation to speak again");
        foreach (var result in new[]{QwenReply.Empty,QwenReply.Explanation,QwenReply.Invalid})
        {
            var wire = new Script();
            var replies = new ConcurrentQueue<QwenReply>();
            var messages = new ConcurrentQueue<string>();
            int attempted = 0;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var capture = Source(wire,messages.Enqueue) with { ReplyCompleted=replies.Enqueue };
            var run = new QwenTurn(wire).ConverseDesktopAsync(capture,async (_,token)=>
            {
                if (Interlocked.Increment(ref attempted)==1) await Task.Delay(Timeout.Infinite,token);
                return Outcome.Done;
            },stop.Token);
            try
            {
                wire.Open();
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitFor("input_image_buffer.append",1,ct);
                wire.Begin("old");
                wire.End("old");
                Proposal(wire,"one");
                await wire.WaitUntil(()=>replies.Count==1,ct);
                if (result==QwenReply.Empty)
                {
                    wire.Pcm.Writer.TryWrite(Sound);
                    wire.Pcm.Writer.TryWrite(Sound);
                    await wire.WaitFor("conversation.item.create",1,ct);
                }
                wire.Begin("revision");
                wire.End("revision");
                wire.Created("two");
                wire.Reply("""{"type":"response.done","response":{"id":"one","status":"completed","output":[]}}""");
                wire.Reply("""{"type":"response.done","response":{"id":"unknown","status":"completed","output":[]}}""");
                var item = new { type="message", content=new[]{new { type="text", text="请指定位置" }} };
                wire.Reply(JsonSerializer.Serialize(new { type="response.done", response=new {
                    id="two", status=result==QwenReply.Invalid ? "failed" : "completed",
                    output=result==QwenReply.Explanation ? [item] : Array.Empty<object>() }}));
                await wire.WaitUntil(()=>replies.Count==2,ct);
                check(replies.SequenceEqual([QwenReply.Proposal,result]) && attempted==1 &&
                    wire.Receipts.SequenceEqual(["Stopped"]) && !wire.Sent.Contains("response.create") &&
                    (result==QwenReply.Explanation ? messages.Last().Contains("未执行新操作 · Qwen · 请指定位置") :
                        messages.Last().Contains("请再说一次")),
                    $"a matched {result} correction is visible without retries or false completion");

                wire.Begin("fresh");
                wire.End("fresh");
                Proposal(wire,"three");
                await wire.WaitFor("response.create",1,ct);
                wire.Text("four","已完成");
                await wire.WaitUntil(()=>replies.Count==4,ct);
                check(replies.Last()==QwenReply.Summary && messages.Last()=="Qwen · 已完成" &&
                    wire.Receipts.SequenceEqual(["Stopped","Done"]) && attempted==2,
                    $"a valid request after {result} still receives its own summary");
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }
}

static partial class MossLiveTests
{
    static async Task SpokenStop(Action<bool,string> check)
    {
        foreach (var final in new[]{"先停一下。","点击日落，然后点击松林，改成。"})
            await VerifyStop(check,final);
    }

    static async Task VerifyStop(Action<bool,string> check,string final)
    {
        using var session=new CancellationTokenSource(6000);
        var wire=new Script();
        var worker=wire.Run(session.Token);
        try
        {
            await wire.Ready();
            wire.Emit("input.speech.started",new {});
            wire.Emit("input.transcript.done",new {turn="u1",text=final});
            wire.Emit("input.completed",new {turn="u1",outcome="response",run_id="run1"});
            wire.Emit("response.created",new {kind="speech",run_id="run1"});
            Ticket(wire,1,"run1",args:Edit);
            wire.User(2);
            Ticket(wire,2,"run2",args:Edit);
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            check(wire.Phases.Contains(VoicePhase.Interrupted) && wire.Turns==1 &&
                wire.Receipt.Single().Contains("c2 ") && !wire.Stopped,
                (final.StartsWith('先') ? "a MOSS stop" : "an unfinished MOSS correction") +
                " vetoes a late tool, preserving a fresh, explicitly bound turn");
        }
        finally { await End(session,worker); }
    }
}
