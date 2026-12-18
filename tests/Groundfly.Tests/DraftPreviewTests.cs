using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;

static partial class ConversationTests
{
    const string Streamed = """{"steps":[{"action":"type","target":"会议主题","value":"项目}复盘"}]}""";

    static void DraftParser(Action<bool,string> check)
    {
        foreach (var (json,value) in new[]
        {
            ("""{"steps":[{"action":"append","value":"会议📅é"}]}""","会议📅é"),
            ("""{"steps":[{"action":"new_line","value":"\u4F1A\u8BAE\uD83D\uDCC5e\u0301"}]}""","会议📅é"),
            ("""{"steps":[{"action":"replace_last","value":"a\"b\\c\/d。"}]}""","a\"b\\c/d。"),
            (""" { "steps" : [ { "action" : "type" , "target" : "会议主题" , "value" :  "标题" } ] } ""","标题")
        })
        {
            var bytes=Encoding.UTF8.GetBytes(json);
            bool full=false;
            for (int length=1; length<=bytes.Length; length++)
            {
                if (!DraftStream.Read(bytes.AsSpan(0,length),out var part) ||
                    part?.Excerpt is { } text && (!value.StartsWith(text,StringComparison.Ordinal) ||
                    text.Contains('\ufffd') || char.IsHighSurrogate(text[^1])))
                    throw new InvalidOperationException($"broken UTF-8 or escape at byte {length}");
                if (length<bytes.Length-3 && part?.Excerpt==value) full=true;
            }
            check(full,"complete UTF-8 scalars and split JSON escapes appear before the action is closed");
        }

        List<DraftHint?> samples=[];
        DraftStream Start() { samples.Clear(); return new("r",PlanTool,samples.Add,_=>true); }
        var stream = Start();
        foreach (var c in Streamed) stream.Append(Fragment(c.ToString()));
        stream.Complete(Arguments(Streamed));
        check(samples.Count(h=>h?.Stage==DraftStage.Begin)==1 &&
            samples.Any(h=>h is { Stage:DraftStage.Delta,Kind:DraftKind.Input,Target:"会议主题",Excerpt:"项目}" }) &&
            samples.Last() is { Stage:DraftStage.Ready,Excerpt:"项目}复盘" } ready &&
            !ready.ToString()!.Contains("项目") && !JsonSerializer.Serialize(ready).Contains("Excerpt"),
            "one begin, escaped incremental content, complete read-only state and no serialized draft content");
        stream.Clear();
        stream.Clear();
        stream.Append(Fragment(Streamed));
        check(samples.Last()==null && samples.Count(h=>h==null)==1,"preview retirement is idempotent and terminal");
        stream=Start();
        stream.Append(Fragment("""{"steps":[{"value":"hidden","action":"typ"""));
        check(samples.Count==0,"no value before the action token is complete");
        stream.Append(Fragment("""e","target":"密码"}]}"""));
        check(samples.All(h=>h?.Excerpt==null),"a late password target never exposes a value");
        stream=Start();
        stream.Append(Fragment("""{"steps":[{"action":"type","value":"hidden"""));
        check(samples.Last() is { Characters:6,Excerpt:null },"an unresolved type target exposes only progress");
        stream.Append(Fragment("\",\"target\":\"Password\"}]}"));
        check(samples.Last()==null && samples.All(h=>h?.Excerpt==null),"late sensitive fields withdraw progress");
        stream=Start();
        stream.Append(Fragment("""{"steps":[{"action":"append","value":"s"""));
        stream.Append(Fragment("k"));
        stream.Append(Fragment("-untrusted"));
        check(samples.Last()==null && samples.All(h=>h?.Excerpt==null),"split credential prefixes are never previewed");
        stream=Start();
        stream.Append(Fragment("""{"steps":[{"action":"append","value":"Hello wor"""));
        check(samples.Last()?.Excerpt=="Hello ","a partial ASCII token waits for a boundary");
        stream.Append(Fragment("ld\"}]}"));
        check(samples.Last()?.Excerpt=="Hello world","closing a safe text token reveals its final word");
        foreach (var invalid in new[] {
            """{"steps":[{"action":"explain","value":"guess"}]}""",
            """{"steps":[{"action":"append","value":"\uD800"}]}""",
            """{"steps":[{"action":"append","value":"an\nedit"}]}""",
            """{"steps":[{"action":"type","target":"api key","value":"bad"}]}""",
            """{"steps":[{"action":"type","target":"口令","value":"bad"}]}""",
            """{"steps":[{"action":"append","value":"sk-test"}]}""",
            """{"steps":[{"action":"new_line","value":"123456"}]}""",
            """{"steps":[{"action":"type","action":"append","value":"bad"}]}""",
            """{"steps":[{"action":"append","value":"bad","value":"dup"}]}""",
            """{"steps":[{"action":"append","target":"unknown","value":"bad"}]}""",
            """{"steps":[{"action":"append","value":null}]}""",
            """{"other":[{"action":"append","value":"bad"}]}""",
            new string(' ',4097)+Streamed,Streamed.Replace("项目}复盘",new string('a',257))
        })
        {
            Start().Append(Fragment(invalid));
            check(samples.Count==0,"no speculative content for a malformed, protected or non-writing step");
        }
        foreach (var bad in new[] { Fragment(" ",call:"wrong"),Fragment(" ",item:"wrong"),Fragment(" ",id:"wrong"),
            Fragment(" ",index:1),Fragment(" ",call:""),Fragment(new string(' ',4096)) })
        {
            stream=Start();
            stream.Append(Fragment(Streamed));
            stream.Append(bad);
            stream.Complete(Arguments(Streamed));
            check(samples.Last()==null && samples.All(h=>h?.Stage!=DraftStage.Ready),"an inconsistent stream is withdrawn");
        }
        foreach (var bad in new[] { Arguments(Streamed,id:"wrong"),Arguments(Streamed,call:"wrong"),
            Arguments(Streamed,item:"wrong"),Arguments(Streamed.Replace("项目","修改")),Arguments(Streamed[..^1]) })
        {
            stream=Start();
            stream.Append(Fragment(Streamed));
            stream.Complete(bad);
            check(samples.Last()==null && samples.All(h=>h?.Stage!=DraftStage.Ready),"mismatched final arguments retire the sample");
        }
        stream=Start();
        stream.Append(Fragment(Streamed.Replace("项目}复盘",new string('会',20)+"📅")));
        check(samples.Last() is { Characters:21,Excerpt:{ Length:20 } tail } && tail.StartsWith("…") && tail.EndsWith("📅"),
            "the status slot keeps at most eighteen whole trailing graphemes");
        stream=Start();
        stream.Append(Fragment(FirstField));
        stream.Append(Fragment(BothFields[FirstField.Length..]));
        stream.Complete(Arguments(BothFields));
        check(samples.Last()?.Stage==DraftStage.Ready && samples.All(h=>h?.Excerpt!="显示议程"),
            "later steps can never redirect a first-step draft");
        new DraftStream("r",PlanTool,_=>throw new InvalidOperationException(),_=>true).Append(Fragment(Streamed));
    }

    static async Task StreamedDrafts(Action<bool,string> check,CancellationToken timeout)
    {
        var wire = new Script();
        var skips = Channel.CreateUnbounded<bool>();
        var samples = new ConcurrentQueue<DraftHint?>();
        var actions = new ConcurrentQueue<DesktopPlan>();
        bool retiredBeforeAction=false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var capture = Source(wire,_=>{}) with
        {
            DraftHint=samples.Enqueue, CompleteEditsLocally=true,
            NextSkip = ct=>skips.Reader.ReadAsync(ct).AsTask()
        };
        var run = new QwenTurn(wire).ConverseDesktopAsync(capture,(plan,_)=>
        {
            retiredBeforeAction = samples.LastOrDefault()==null;
            actions.Enqueue(plan);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        void Start(string id)
        {
            wire.Begin("u"+id);
            wire.End("u"+id);
            wire.Created(id);
        }
        void End(string id,string call,string args)
        {
            var output = new { type="function_call",status="completed",name=PlanTool,call_id=call,arguments=args };
            wire.Reply(JsonSerializer.Serialize(new { type="response.done",response =
                new { id,status="completed",output=new[]{output} } }));
        }
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,timeout);
            Start("first");
            wire.Reply(Fragment(Streamed[..^6],"first","a").GetRawText());
            await wire.WaitUntil(()=>samples.LastOrDefault()?.Excerpt=="项目}",timeout);
            check(actions.IsEmpty && wire.Receipts.IsEmpty && !wire.AskedForCaptions,"a draft never requires ASR or dispatches keystrokes");
            skips.Writer.TryWrite(true);
            await wire.WaitUntil(()=>samples.LastOrDefault()==null,timeout);
            var count=samples.Count;
            Start("second");
            wire.Reply(Fragment(Streamed,"first","a").GetRawText());
            wire.Reply(Arguments(Streamed,"first","a").GetRawText());
            End("first","a",Streamed);
            wire.Reply(Fragment(Streamed,"second","b").GetRawText());
            wire.Reply(Arguments(Streamed,"second","b").GetRawText());
            await wire.WaitUntil(()=>samples.LastOrDefault()?.Stage==DraftStage.Ready,timeout);
            check(samples.Count==count+3 && actions.IsEmpty && wire.Receipts.IsEmpty,
                "F8 retires the preview, rejects late fragments and keeps even ready arguments reversible");
            End("second","b",Streamed);
            await wire.WaitUntil(()=>wire.Receipts.Count==1,timeout);
            check(retiredBeforeAction && actions.Count==1 && actions.Single().Steps.Single().Value=="项目}复盘",
                "the actual complete matching response owns the only execution");
            count=samples.Count;
            Start("replay");
            wire.Reply(Fragment(Streamed,"replay","a").GetRawText());
            wire.Reply(Arguments(Streamed,"replay","a").GetRawText());
            End("replay","a",Streamed.Replace("会议主题","别处"));
            Start("closing");
            wire.Reply(Fragment(Streamed,"closing","c").GetRawText());
            await wire.WaitUntil(()=>samples.LastOrDefault()?.Excerpt=="项目}复盘",timeout);
            check(samples.Count==count+2 && actions.Count==1,"a call ID already seen before cancellation cannot preview a second response");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        check(samples.LastOrDefault()==null && actions.Count==1,"session shutdown retires an unfinished text preview");

        samples.Clear();
        wire = new Script();
        using var guide = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        bool rejected=false;
        capture=Source(wire,_=>{}) with { DraftHint=samples.Enqueue,ReplyCompleted=r=>rejected=r==QwenReply.Invalid };
        run = new QwenTurn(wire).ConverseDesktopAsync(capture,(_,_)=>throw new InvalidOperationException(),
            guide.Token,guideOnly:true);
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitFor("input_image_buffer.append",1,timeout);
            Start("guide");
            wire.Reply(Fragment(Streamed,"guide","g").GetRawText());
            wire.Reply(Arguments(Streamed,"guide","g").GetRawText());
            End("guide","g",Streamed);
            await wire.WaitUntil(()=>rejected,timeout);
            check(samples.IsEmpty && wire.Receipts.IsEmpty,"guide-only mode never offers a draft or accepts the edit");
        }
        finally
        {
            guide.Cancel();
            try { await run; } catch (OperationCanceledException) when (guide.IsCancellationRequested) { }
        }
    }
}
