using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static class CollaborationTests
{
    const string Wait = """{"steps":[{"action":"wait","value":"请先输入"}]}""";
    const string Fill = """{"steps":[{"action":"type","value":"42"}]}""";
    const string Finish = """{"steps":[{"action":"finish","value":"已核对"}]}""";
    static byte[] Image(int state) => [255,216,(byte)state,255,217];
    static string Step(string action,string value) => JsonSerializer.Serialize(new {steps=new[] { new {action,value} }});

    internal static async Task Run(Action<bool,string> check)
    {
        Routing(check);
        History(check);
        await Conversation(check);
        await Binding(check);
        await Boundaries(check);
        await Interrupt(check);
    }

    static void Routing(Action<bool,string> check)
    {
        check(new[]{"陪我下五子棋","跟我玩一盘五子棋","我们来一局五子棋吧","我想和你下一盘五子棋，我先手",
            "打开浏览器，然后陪我下五子棋，你先手","陪我下五子棋，我执白","play gomoku as black"}
            .All(x=>Collaboration.Goal(x)==x),"route the invitation verbatim, including requested side or opening order");
        check(new string?[]{null,"持续协作：","不要陪我下五子棋","指一下五子棋","五子棋下在H8","怎么玩五子棋？",
            "输入 跟我玩一盘五子棋","play gomoku then type","collaborate "+new string('a',256)}
            .All(x=>Collaboration.Goal(x)==null),"negations, quotes, questions and single moves do not start a session");
        const string goal="等我输入，再核对结果";
        check(new[]{"持续协作 ","持续协作：","collaborate "}.All(x=>Collaboration.Goal(x+goal)==goal),
            "an explicit ongoing goal works outside a game");
        var json=Step("collaborate",goal);
        check(DesktopPlan.Decode(json)?.Steps is [{Action:DesktopAction.Collaborate,Value:goal}] &&
            DesktopPlan.DecodeForSession(json,true)==null && WindowTask.Step.Decode(json)==null &&
            Decision.Decode(json)==null && DesktopPlan.Decode(Step("play_gomoku","white"))==null &&
            DesktopPlan.Decode(Step("collaborate","black"))==null &&
            DesktopPlan.Decode(json.Replace("}]","},{\"action\":\"click\",\"value\":\"OK\"}]"))==null &&
            DesktopPlan.Decode(json.Replace("}]",",\"target\":\"Other\"}]"))==null &&
            DesktopPlan.Decode(json.Replace("}]",",\"x\":20,\"y\":30}]"))==null,
            "a collaboration request is standalone, cannot nest and never grants a coordinate or a guide action");
        bool Offers(bool live,bool guide,bool task=false)
        {
            var config=JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(live,guideOnly:guide,windowTask:task));
            return StepSchema(config).GetProperty("items").GetProperty("properties").GetProperty("action")
                .GetProperty("enum").EnumerateArray().Any(x=>x.GetString()=="collaborate");
        }
        check(Offers(true,false) && !Offers(true,true) && !Offers(false,false) && !Offers(false,false,true),
            "only live desktop action sessions offer collaboration");

        check(Decision.Decode(Wait) is {Waiting:true,Terminal:false,Command:null} &&
            Decision.Decode(Finish) is {Waiting:false,Terminal:true,Command:null} &&
            Decision.Decode(Step("blocked","缺少目标")) is {Terminal:true,Command:null} &&
            DesktopPlan.Decode(Wait)==null && DesktopPlan.Decode(Finish)==null,
            "waiting, finishing and reporting blocked have no desktop command");
        check(Decision.Decode(Step("open_app","edge"))?.Command is {Action:DesktopAction.OpenApp,Value:"edge"} &&
            Decision.Decode(Step("visit","playgomokuonline.com")) is {Action:"visit",Command:null} &&
            Decision.Decode(Step("select","与朋友对战")) is {Action:"select",Command:null} &&
            Decision.Decode("""{"steps":[{"action":"type","target":"Subject","value":"Friday"}]}""")?.Command
                == new DesktopCommand(DesktopAction.Fill,"Friday","Subject"),
            "navigation, menu selection and named editors preserve the model's specific decision");
        const string named="""{"steps":[{"action":"select","value":"与朋友对战","target":"游戏模式"}]}""";
        const string cell="""{"steps":[{"action":"click","value":"K11 白子","target":"棋盘"}]}""";
        check(Decision.Decode(named) is { Action:"select",Value:"与朋友对战" } &&
            Decision.Decode(named.Replace("游戏模式","棋盘大小"))==null &&
            Decision.Decode(named.Replace("与朋友对战","对战AI"))==null &&
            Decision.Decode(Step("select","对战AI"))==null,"accept a redundant exact menu label but reject a different option or menu");
        check(Decision.Decode(cell)?.Command==new DesktopCommand(DesktopAction.Click,"棋盘 K11 白子") &&
            Decision.Decode(cell.Replace("棋盘","确定"))==null && Decision.Decode(cell.Replace(" 白子",""))==null,
            "only a board-qualified colored click can carry a redundant board target");
        string?[] invalid=[null,"{}",Wait+Wait,PlanTests.Good,Wait.Replace("请先输入",@"\ud800"),
            """{"steps":[{"action":"type","value":"a","value":"b"}]}""",
            """{"steps":[{"action":"wait","value":"text","target":"Title"}]}""",
            """{"steps":[{"action":"click","value":"Entry","x":0,"y":0}]}""",
            """{"steps":[{"action":"finish","value":"ok"}],"reason":true}""",
            Step("finish"," "),Step("blocked",new string('a',81)),Step("select",new string('x',65)),
            Step("type",new string('x',257)),Step("open_app","notepad"),Step("visit","playgomokuonline.com.evil"),
            Step("scroll","left"),Step("key","enter"),Step("switch","Edge"),Step("type","a\nb")];
        foreach (var (index,sample) in invalid.Index())
            check(Decision.Decode(sample)==null,$"reject malformed or out-of-scope collaboration decision {index+1}");
    }

    static JsonElement StepSchema(JsonElement config) => config.GetProperty("tools")[0].GetProperty("function")
        .GetProperty("parameters").GetProperty("properties").GetProperty("steps");

    static void History(Action<bool,string> check)
    {
        const string log="落子记录 1. H8 (Black) 2. I8 (White) 3. G8 (Black) 4. I9 (White) 5. F8 (Black) 6. H9 (White) 7. E8 (Black) 8. J9 (White) 9. D8 (Black)";
        var cells=new string('.',225).ToCharArray();
        foreach (var point in new[]{"H8","G8","F8","E8"}) cells[BoardPoint.Parse(point)!.Value.Index]='B';
        foreach (var point in new[]{"I8","I9","H9","J9"}) cells[BoardPoint.Parse(point)!.Value.Index]='W';
        var prior=new IntersectionGrid(15,0,0,560,560,new string(cells));
        check(BoardHistory.ClosingMove(prior,log,'B')?.Cell=="D8" &&
            BoardHistory.ClosingMove(prior,log.Replace("D8","D9"),'B')?.Cell=="D9",
            "verify the recorded coordinate against its visible prefix without requiring or inferring five in a row");
        check(new string?[]{null,log.Replace("9.","8."),log.Replace("I9","C9"),log.Replace("I9","H8"),
            log.Replace("(Black)","(White)"),log.Replace("D8","F8"),log[..^14],log+" 10. D9 (White)"}
            .All(text=>BoardHistory.ClosingMove(prior,text,'B')==null) && BoardHistory.ClosingMove(prior,log,'W')==null,
            "a stale log, wrong color, duplicate or extra move never confirms a final cell");
    }

    // The window-task peer accepts only Done. Handle all collaboration receipts
    // here, preserving the raw outcome and checking the exact outstanding call.
    sealed class Peer(WindowTaskWire wire) : IRealtimeWire
    {
        internal readonly List<string> Outcomes=[];
        public Task<string> ReceiveAsync(CancellationToken ct) => wire.ReceiveAsync(ct);
        public Task SendAsync(string json,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var doc=JsonDocument.Parse(json);
            var e=doc.RootElement;
            if (e.GetProperty("type").GetString()!="conversation.item.create" ||
                e.GetProperty("item").GetProperty("type").GetString()!="function_call_output")
                return wire.SendAsync(json,ct);
            var item=e.GetProperty("item");
            if (item.GetProperty("call_id").GetString()!="call-"+wire.Requests || ++wire.Receipts!=wire.Requests)
                throw new Exception("receipt does not belong to the last decision");
            using var output=JsonDocument.Parse(item.GetProperty("output").GetString()!);
            Outcomes.Add(output.RootElement.GetProperty("outcome").GetString()!);
            return Task.CompletedTask;
        }
    }

    static async Task Conversation(Action<bool,string> check)
    {
        const string goal="等我输入，再等我清空，倒序填回并核对";
        // The two repeats are fresh captures of unchanged documents. Neither
        // should consume a model request or return a receipt prematurely.
        Queue<byte> screen=new([0,0,1,1,0,2]);
        Queue<string> replies=new([Wait,Step("wait","请清空"),Fill,Finish]);
        List<byte> images=[];
        List<string> prompts=[],displayed=[];
        int writes=0,guards=0;
        var wire=new WindowTaskWire(image=>{images.Add(image[2]); return replies.Dequeue();});
        wire.Observe=e=>
        {
            if (e.GetProperty("type").GetString()=="session.update")
            {
                var schema=StepSchema(e.GetProperty("session"));
                var actions=schema.GetProperty("items").GetProperty("properties").GetProperty("action")
                    .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).ToHashSet();
                check(schema.GetProperty("minItems").GetInt32()==1 && schema.GetProperty("maxItems").GetInt32()==1 &&
                    actions.SetEquals(["open_app","visit","select","type","check","uncheck","scroll","click",
                        "wait","finish","blocked"]),"the Qwen session requests one decision from the collaboration action set");
            }
            if (e.GetProperty("type").GetString()=="conversation.item.create")
                prompts.Add(e.GetProperty("item").GetProperty("content")[0].GetProperty("text").GetString()!);
        };
        var peer=new Peer(wire);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var planner=new QwenCollaboration(peer,wire.ConnectAsync,timeout.Token);
        var report=await RunAsync(goal,_=>Task.FromResult(new View(Image(screen.Dequeue()),"Notepad")),
            (turn,image,ct)=>planner.ProposeAsync(turn,image,()=>guards++,ct),
            (step,_)=>{
                if (screen.Count!=1 || step.Command!=new DesktopCommand(DesktopAction.Fill,"42"))
                    throw new Exception("premature or wrong edit");
                writes++;
                return Task.FromResult(Outcome.Done);
            },step=>displayed.Add(step.Action),planner.Token);
        check(report==new Report(Stop.Finished,4,1,2) && writes==1 && screen.Count==0 &&
            displayed.SequenceEqual(["wait","wait","type","finish"]) && images.SequenceEqual(new byte[]{0,1,0,2}) &&
            wire is {Connections:1,Setups:1,Images:4,Requests:4,Receipts:3} && guards>=12,
            "a single Qwen conversation uploads only changed observations and dispatches no input while waiting");
        string[] prior=["Start","Changed","Changed","Done"];
        check(peer.Outcomes.SequenceEqual(prior.Skip(1)) && prompts.Count==4 && prompts.Select((text,i)=>
        {
            using var doc=JsonDocument.Parse(text);
            var m=doc.RootElement;
            return m.GetProperty("goal").GetString()==goal && m.GetProperty("frame").GetInt32()==i+1 &&
                m.GetProperty("facts").GetString()=="Notepad" && m.GetProperty("previous").GetString()==prior[i];
        }).All(x=>x),"one original goal, ordered observations and call-bound Changed, Changed, Done receipts");
    }

    static async Task Binding(Action<bool,string> check)
    {
        // Two click proposals at different positions. The stale first proposal
        // has no effect. Only the model may replace it on the next observation.
        Queue<string> replies=new([Step("click","棋盘 B6 白子"),Step("click","棋盘 N4 白子"),Wait,Finish]);
        var wire=new WindowTaskWire(_=>replies.Dequeue());
        var peer=new Peer(wire);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var planner=new QwenCollaboration(peer,wire.ConnectAsync,timeout.Token);
        List<string> attempts=[];
        int reads=0;
        var report=await RunAsync("陪我下五子棋",_=>Task.FromResult(new View(Image(1),$"observed {++reads}")),
            (turn,image,ct)=>planner.ProposeAsync(turn,image,()=>{},ct),(step,_)=>{
                attempts.Add(step.Command!.Value);
                return Task.FromResult(attempts.Count==1 ? Outcome.Stale : Outcome.Done);
            },_=>{},planner.Token);
        check(report==new Report(Stop.Finished,4,1,1) && attempts.SequenceEqual(["棋盘 B6 白子","棋盘 N4 白子"]) &&
            peer.Outcomes.SequenceEqual(["Stale","Done","Changed"]) && wire is {Connections:1,Images:4,Requests:4},
            "changed facts trigger new decisions, and a stale proposal cannot claim a verified move");

        foreach (var fault in new[]{"session","goal","copy","skip","receipt","forged wait"})
        {
            bool waiting=fault=="forged wait";
            var remote=new WindowTaskWire(_=>waiting ? Wait : Fill);
            await using var session=new QwenCollaboration(remote,remote.ConnectAsync,timeout.Token);
            object owner=new();
            var first=new Turn(owner,1,"goal","before",null,"Start");
            var decision=await session.ProposeAsync(first,Image(1),()=>{},session.Token);
            var next=new Turn(fault=="session" ? new object() : owner,fault=="skip" ? 3 : 2,
                fault=="goal" ? "different" : "goal","after",fault=="copy" ? Decision.Decode(Fill) : decision,
                fault=="receipt" ? "Changed" : "Done");
            try
            {
                await session.ProposeAsync(next,Image(2),()=>{},session.Token);
                throw new Exception("accepted an unrelated continuation");
            }
            catch (InvalidOperationException) { }
            check(session.Token.IsCancellationRequested && remote is {Receipts:0,Images:1,Requests:1},
                "reject a forged continuation before sending a receipt or second image: "+fault);
        }
    }

    static async Task Boundaries(Action<bool,string> check)
    {
        int reads=0, attempts=0, displayed=0;
        Task<Report> Scenario(Func<int,string> response,Outcome result=Outcome.Done,bool frozen=false,string facts="")
        {
            reads=attempts=displayed=0;
            return RunAsync("test",_=>Task.FromResult(new View(Image(frozen ? 1 : ++reads),facts)),
                (turn,_,_)=>Task.FromResult(Decision.Decode(response(turn.Number))),
                (_,_)=>{attempts++; return Task.FromResult(result);},_=>displayed++,CancellationToken.None);
        }
        check(await Scenario(_=>Step("blocked","no field"))==new Report(Stop.Blocked,1,0,0) && attempts==0,
            "blocked is terminal and carries no desktop edit");
        check(await Scenario(n=>n==1 ? Fill : PlanTests.Good)==new Report(Stop.Invalid,2,1,0) && attempts==1,
            "an invalid next proposal preserves the previous receipt without dispatching again");
        check(await Scenario(_=>Fill,facts:new string('x',4097))==new Report(Stop.Invalid,0,0,0) && displayed==0,
            "oversized observation facts are rejected before planning");
        foreach (var outcome in Enum.GetValues<Outcome>().Where(x=>x is not (Outcome.Done or Outcome.Stale)))
            check(await Scenario(_=>Fill,outcome)==new Report(Stop.Unverified,1,0,0) && attempts==1 && reads==1,
                "unverified collaboration stops without retry or fabricated progress after "+outcome);
        foreach (var result in new[]{Outcome.Done,Outcome.Stale})
            check(await Scenario(_=>Fill,result,true)==new Report(Stop.Unchanged,1,result==Outcome.Done ? 1 : 0,0) &&
                attempts==1,"a frozen frame cannot repeat an operation after "+result);
        check(await Scenario(_=>Fill)==new Report(Stop.Limit,MaxActions+1,MaxActions,0) &&
            attempts==MaxActions && displayed==attempts,"no preview or dispatch beyond the action budget");
        check(await Scenario(n=>n<=MaxActions ? Fill : Finish)==new Report(Stop.Finished,MaxActions+1,MaxActions,0),
            "a final observation may confirm success after the last allowed edit");
        check(await Scenario(_=>Wait)==new Report(Stop.Limit,MaxFrames,0,MaxFrames-1) &&
            displayed==MaxFrames-1 && attempts==0,"a series of distinct observations cannot wait beyond its frame limit");
        check(await Scenario(_=>Fill,Outcome.Stale)==new Report(Stop.Limit,MaxFrames,0,0) && attempts==MaxFrames-1,
            "stale operations cannot evade the observation limit");
        check(await Scenario(n=>n==MaxFrames ? Finish : Wait)==new Report(Stop.Finished,MaxFrames,0,MaxFrames-1),
            "the last observation can finish a goal without another edit");

        int rejected=0;
        foreach (var invalid in new[]{" ",new string('x',257),"a\nb"})
        {
            try
            {
                await RunAsync(invalid,_=>throw new Exception("unexpected capture"),(_,_,_)=>throw new Exception(),
                    (_,_)=>throw new Exception(),_=>throw new Exception(),CancellationToken.None);
                throw new Exception("accepted invalid goal");
            }
            catch (ArgumentException ex) when (ex.ParamName=="goal") { rejected++; }
        }
        check(rejected==3,"missing, oversized and multi-line goals fail before any observation");
    }

    static async Task Interrupt(Action<bool,string> check)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int displays=0,writes=0;
        Task<Outcome> Write(Decision _,CancellationToken ct)
        {
            writes++;
            return Task.FromResult(Outcome.Done);
        }
        var stalled=new WindowTaskWire(_=>Fill){Pause=true};
        await using var planner=new QwenCollaboration(stalled,stalled.ConnectAsync,stop.Token);
        var pending=RunAsync("test",_=>Task.FromResult(new View(Image(1),"")),
            (turn,image,ct)=>planner.ProposeAsync(turn,image,()=>{},ct),Write,_=>displays++,planner.Token);
        stop.Cancel();
        try { await pending; throw new Exception("expected takeover"); }
        catch (OperationCanceledException) { }
        check(stalled is {Images:1,Requests:1,Receipts:0} && writes==0 && displays==0,
            "takeover during a pending Qwen reply releases the reader without preview or input");

        using var cancel=new CancellationTokenSource();
        var late=new TaskCompletionSource<Decision?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var interrupted=RunAsync("test",_=>Task.FromResult(new View(Image(1),"")),(_,_,_)=>late.Task,
            Write,_=>displays++,cancel.Token);
        cancel.Cancel();
        try { await interrupted; throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { }
        late.SetResult(Decision.Decode(Fill));
        check(interrupted.IsCanceled && displays==0 && writes==0,"a late proposal after cancellation cannot reach the UI");

        using var revoke=new CancellationTokenSource();
        try
        {
            await RunAsync("test",_=>Task.FromResult(new View(Image(1),"")),(_,_,_)=>Task.FromResult(Decision.Decode(Fill)),
                Write,_=>{displays++; revoke.Cancel();},revoke.Token);
            throw new Exception("expected revoked preview");
        }
        catch (OperationCanceledException) { }
        check(displays==1 && writes==0,"a takeover at preview cancels input before dispatch");

        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var denied=new WindowTaskWire(_=>Fill);
        await using var guarded=new QwenCollaboration(denied,denied.ConnectAsync,budget.Token);
        try
        {
            await guarded.ProposeAsync(new Turn(new object(),1,"goal","",null,"Start"),Image(1),
                ()=>{ if (denied.Setups==1) throw new OperationCanceledException(); },guarded.Token);
            throw new Exception("uploaded a revoked frame");
        }
        catch (OperationCanceledException) { }
        check(!budget.IsCancellationRequested && denied is {Setups:1,Images:0,Requests:0} &&
            guarded.Token.IsCancellationRequested,"recheck the foreground grant before sending even the first frame");

        var idle=new WindowTaskWire(_=>Wait);
        await using var watching=new QwenCollaboration(idle,idle.ConnectAsync,budget.Token);
        try
        {
            await RunAsync("test",_=>Task.FromResult(new View(Image(1),"")),
                (turn,image,ct)=>watching.ProposeAsync(turn,image,()=>{},ct),Write,
                _=>idle.Emit(new {type="response.created"}),watching.Token);
            throw new Exception("accepted unsolicited response");
        }
        catch (OperationCanceledException) { }
        check(!budget.IsCancellationRequested && watching.Token.IsCancellationRequested && writes==0 &&
            idle is {Images:1,Requests:1,Receipts:0},"unsolicited model output during wait revokes the conversation");
    }
}
