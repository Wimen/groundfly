using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    const string Conditional="""{"steps":[{"action":"click","value":"棋盘 G7 白子","wait_after":true}]}""";

    static View Position(params string[] points)
    {
        char[] cells=new string('.',225).ToCharArray();
        foreach (var (i,p) in points.Index())
            cells[BoardPoint.Parse(p)!.Value.Index]=i%2==0 ? 'B' : 'W';
        var board=new BoardTurn('W',points.Length%2==0 ? "黑方回合" : "白方回合",null,
            new(15,0,0,420,420,new(cells)));
        return new View(Image(points.Length),board.Turn,true) { Evidence=board };
    }

    static async Task Handoffs(Action<bool,string> check)
    {
        var move=Decision.Decode(Conditional)!;
        var before=Position("H8");
        var after=Position("H8","G7");
        var reply=Position("H8","G7","B8");
        var result=new View(Image(4),"白方获胜！",true) { Evidence=new BoardTurn('W',"","白方获胜！",null) };
        var config=StepSchema(JsonSerializer.SerializeToElement(TaskTools.Board.Configuration)).GetProperty("items").GetProperty("properties");
        check(config.GetProperty("wait_after").GetProperty("type").GetString()=="boolean" &&
            move is { WaitAfter:true,Waiting:false,Action:"click" } &&
            Decision.Decode(Conditional.Replace("棋盘 G7","G7").Replace("\"value\"","\"target\":\"棋盘\",\"value\""))==move &&
            Decision.Decode(Conditional.Replace("true","false")) is { WaitAfter:false } &&
            DesktopPlan.Decode(Conditional)==null && WindowTask.Step.Decode(Conditional)==null,
            "only the sustained visual planner can request a conditional handoff on a colored click");
        foreach (var invalid in new[]{Conditional.Replace(" 白子",""),Conditional.Replace("click","type"),
            Conditional.Replace("click","wait"),Conditional.Replace("true","null"),Conditional.Replace("true","1"),
            Conditional.Replace("true","\"true\""),Conditional.Replace("棋盘 G7 白子","OK"),
            Conditional.Replace("true","true,\"x\":100,\"y\":200"),Conditional.Replace("true","true,\"target\":\"OK\""),
            Conditional.Replace("true","true,\"wait_after\":false")})
            check(Decision.Decode(invalid)==null,"a conditional wait cannot smuggle another target, field or action: "+invalid);

        static BoardTurn Board(View view) => (BoardTurn)view.Evidence!;
        var b=Board(before);
        var a=Board(after);
        var black=Decision.Decode(Conditional.Replace("G7 白子","H8 黑子"))!;
        check(a.ConfirmsHandoff(b,move) && (b with {Assistant='B'}).ConfirmsHandoff(
            Board(Position()) with {Assistant='B'},black),"exact visual delta and matching user turn work for both sides");
        foreach (var bad in new[]{b,a with {Assistant='B'},a with {Result="黑方获胜！"},a with {Turn="白方回合"},
            a with {Turn=""},a with {Grid=null},a with {Grid=a.Grid! with {Left=3}},Board(Position("H8","A1")),
            Board(Position("H7","G7")),Board(reply),Board(Position())})
            check(!bad.ConfirmsHandoff(b,move),"an unknown, changed or terminal board cannot offer a stale handoff");

        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=stop.Token;
        string finish=Step("finish","白方获胜！");
        string second=Conditional.Replace("G7","D9");
        Queue<View> views=new([Position(),before,after,after,reply,result]);
        Queue<string> answers=new([Step("wait","你先下黑，我执白。"),Conditional,second,finish]);
        var wire=new WindowTaskWire(_=>answers.Dequeue());
        var peer=new Peer(wire);
        List<string> shown=[];
        int writes=0,yields=0;
        Decision? verified=null;
        await using var session=new QwenCollaboration(peer,wire.ConnectAsync,ct);
        var report=await RunAsync("陪我下五子棋",_=>Task.FromResult(views.Dequeue()),
            (turn,image,token)=>
            {
                using var doc=JsonDocument.Parse(turn.Text);
                var text=doc.RootElement;
                if (turn.Number==3)
                    check(text.GetProperty("previous").GetString()=="Done" && text.GetProperty("waited").GetBoolean() &&
                        text.GetProperty("lastAction").GetProperty("value").GetString()==move.Value && image[2]==3,
                        "the model gets its exact click receipt plus a fresh view of the human reply");
                else if (text.TryGetProperty("waited",out _)) throw new Exception("unexpected handoff");
                return session.ProposeAsync(turn,image,()=>{},token);
            },
            (step,_)=>{writes++;verified=step;return Task.FromResult(Outcome.Done);},
            step=>shown.Add(step.Action),session.Token,handoff:step=>
            {
                yields++;
                check(ReferenceEquals(step,verified) && writes==1 && wire.Requests==2 && wire.Receipts==1,
                    "verified reply hands the turn back before another inference or receipt");
            });
        check(report==new Report(Stop.Finished,4,2,2){Handoffs=1} && yields==1 && writes==2 &&
            shown.SequenceEqual(["wait","click","click","finish"]) && views.Count==0 &&
            peer.Outcomes.SequenceEqual(["Changed","Done","Done"]) && wire is { Images:4,Requests:4,Receipts:3 },
            "a model wait plus a delegated wait and a terminal banner use four requests, with no fabricated model event");

        foreach (bool early in new[]{false,true})
        {
            // Either the human already moved on the first readback, or a
            // delayed legacy wait arrives after the human has played.
            var legacy=after with { WaitStillCurrent=_=>Task.FromResult(false) };
            views=early ? new([before,reply,result]) : new([before,legacy,reply,result]);
            answers=early ? new([Conditional,second,finish]) :
                new([Step("click",move.Value),Step("wait","轮到你了"),second,finish]);
            List<string> receipts=[];
            writes=0;
            report=await RunAsync("与我对弈",_=>Task.FromResult(views.Dequeue()),
                (turn,_,_)=>{receipts.Add(turn.Receipt);return Task.FromResult(Decision.Decode(answers.Dequeue()));},
                (_,_)=>{writes++;return Task.FromResult(Outcome.Done);},
                step=>{if(step.Waiting) throw new Exception("stale cue");},ct,
                handoff:_=>throw new Exception("late handoff"));
            check(report==new Report(Stop.Finished,early?3:4,2,0) && writes==2 &&
                receipts.SequenceEqual(early ? ["Start","Done","Done"] : new[]{"Start","Done","Changed","Done"}),
                "a quick human reply cannot trigger a stale prompt, second wait or duplicate click, early="+early);
        }

        foreach (var outcome in new[]{Outcome.Unverified,Outcome.Stale,Outcome.Done})
        {
            views=new([before,after]);
            int asked=0,held=0;
            var control=new TaskIntervention();
            report=await RunAsync("陪我下棋",_=>Task.FromResult(views.Dequeue()),(_,_,_)=>
                Task.FromResult(Decision.Decode(++asked==1 ? Conditional : Step("blocked","请核对棋盘"))),
                (_,_)=>{
                    if (outcome==Outcome.Done) control.Resume(control.Pause(),"改一下");
                    return Task.FromResult(outcome);
                },_=>{},ct,control,_=>held++);
            check(held==0 && report.Handoffs==0 && asked==(outcome==Outcome.Unverified ? 1 : 2) &&
                report.Actions==(outcome==Outcome.Done ? 1 : 0),
                "no delegated wait on an uncertain click, a stale click or an intervention during readback, "+outcome);
        }
        await ReentrantHandoff(before,after,ct,check);
    }

    static async Task ReentrantHandoff(View before,View after,CancellationToken ct,Action<bool,string> check)
    {
        foreach (var at in new[]{"handoff","wait","preview","typed resume","escape"})
        {
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var control=new TaskIntervention();
            int reads=0,proposals=0,writes=0;
            bool board=at is "handoff" or "escape";
            void Intervene()
            {
                long stamp=control.Pause();
                if (!control.Resume(stamp,"继续")) throw new Exception("cannot continue");
            }
            var run=RunAsync("与我协作",_=>{
                reads++;
                return Task.FromResult(board ? reads==1 ? before : after :
                    new View(Image(1),"same text",false,reads>1 && at=="typed resume"));
            },(turn,_,_)=>{
                if (++proposals==1) return Task.FromResult(Decision.Decode(board ? Conditional : at=="wait" ? Wait : Fill));
                if (proposals!=2 || turn.Receipt!=(board ? "Done" : at=="wait" ? "Resumed" : "Stale"))
                    throw new Exception("stale or extra receipt");
                return Task.FromResult(Decision.Decode(Step("blocked","下一步由你决定")));
            },(_,_)=>{writes++;return Task.FromResult(board ? Outcome.Done : Outcome.Stale);},
            step=>{if (!step.Terminal && at is "preview" or "wait") Intervene();},
            stop.Token,control,_=>{if (at=="escape") stop.Cancel(); else Intervene();});
            if (at=="escape")
            {
                try { await run; throw new Exception("Escape ignored"); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                check(writes==1 && proposals==1 && reads==2,"Escape at a handoff revokes the next observation");
                continue;
            }
            var report=await run;
            check(report.Reason==Stop.Blocked && report.Waits==(board || at=="wait" ? 1 : 0) &&
                writes==(board || at=="typed resume" ? 1 : 0) && reads==(board ? 3 : 2) && proposals==2,
                "reentrant pause and continue deliver one fresh turn on unchanged pixels during "+at);
        }
    }
}
