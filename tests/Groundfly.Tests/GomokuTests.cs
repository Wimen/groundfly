using Groundfly.Core;
using System.Text.Json;

static class GomokuTests
{
    static IntersectionGrid Board(string black = "", string white = "")
    {
        var grid = new IntersectionGrid(15, 0, 0, 560, 560, new string('.',225));
        foreach (var (stones,color) in new[]{(black,'B'),(white,'W')})
            foreach (string cell in stones.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                grid = Add(grid,BoardPoint.Parse(cell)!.Value,color);
        return grid;
    }

    static IntersectionGrid Add(IntersectionGrid grid, BoardPoint cell, char color)
    {
        if (!cell.Empty(grid)) throw new Exception("Occupied " + cell.Cell);
        var stones=grid.Cells.ToCharArray();
        stones[cell.Index] = color;
        return grid with { Cells = new string(stones) };
    }

    internal static void Run(Action<bool,string> check)
    {
        check(new[]{"陪我下五子棋","跟我玩一盘五子棋","我们来一局五子棋吧","我想和你下一盘五子棋，我先手","play gomoku"}
            .All(x=>GomokuMatch.Invitation(x)==GomokuSide.White),"an invitation defaults to the human playing black");
        check(new[]{"和我下五子棋，你先手","陪我下五子棋，我执白","play gomoku as black"}
            .All(x=>GomokuMatch.Invitation(x)==GomokuSide.Black),"an explicit request can reverse the sides");
        check(new[]{"不要陪我下五子棋","指一下五子棋","五子棋下在H8","怎么玩五子棋？","输入 跟我玩一盘五子棋","play gomoku then type"}
            .All(x=>GomokuMatch.Invitation(x)==null),"a question, quoted text, negation or specified move cannot authorize a match");
        const string json = """{"steps":[{"action":"play_gomoku","value":"white"}]}""";
        check(DesktopPlan.Decode(json)?.Steps is [{ Action:DesktopAction.PlayGomoku,Value:"white" }] &&
            DesktopPlan.DecodeForSession(json,true)==null && WindowTask.Step.Decode(json)==null &&
            DesktopPlan.Decode(json.Replace("white","H8"))==null &&
            DesktopPlan.Decode(json.Replace("}]","},{\"action\":\"click\",\"value\":\"棋盘 H8\"}]"))==null &&
            DesktopPlan.Decode(json.Replace("}]"," ,\"x\":20,\"y\":30}]"))==null,
            "a match is standalone, has a side only, and is excluded from guidance and typed window tasks");
        bool Offers(bool live, bool guide, bool task=false) =>
            JsonSerializer.Serialize(QwenTurn.PlanConfig(live,guideOnly:guide,windowTask:task)).Contains("\"play_gomoku\"");
        check(Offers(true,false) && !Offers(true,true) && !Offers(false,false) && !Offers(false,false,true),
            "only a live action session advertises match play");
        var white = new GomokuMatch(GomokuSide.White);
        var opening = Board();
        check(Enumerable.Range(0,40).All(_=>white.Observe(opening).Phase==GomokuPhase.Wait),
            "repeated observations never move while waiting for black");
        var first=Board("H8");
        var answer=white.Observe(first);
        check(answer.Phase==GomokuPhase.Reply && answer.Move?.Empty(first)==true &&
            white.Observe(first).Phase==GomokuPhase.Wait && white.Pending==answer.Move,
            "exactly one reply is proposed for an opponent move");
        var second=Add(first,answer.Move!.Value,'W');
        check(white.Acknowledge(second).Phase==GomokuPhase.Wait && white.Observe(second).Phase==GomokuPhase.Wait &&
            white.Observe(opening).Phase==GomokuPhase.Stopped && white.Observe(first).Phase==GomokuPhase.Stopped,
            "a verified reply yields the turn and a reset permanently stops it");
        var black=new GomokuMatch(GomokuSide.Black);
        check(black.Observe(opening).Move?.Cell=="H8" && black.Acknowledge(Board("I8")).Phase==GomokuPhase.Stopped,
            "a different actual position cannot acknowledge the proposed opening");
        foreach(var invalid in new[]{Board("A1","A2"),Board("A1 A2"),Board("","A1"),Board("A1") with { Left=2 },
            Board() with { Cells="." }, Board() with { Size=19 }})
        {
            var session=new GomokuMatch(GomokuSide.White);
            session.Observe(opening);
            check(session.Observe(invalid).Phase==GomokuPhase.Stopped,"changed geometry, colors or multiple stones retire play");
        }
        foreach(var (row,missing) in new[]{("A1 B1 C1 D1","E1"),("A1 A2 A4 A5","A3"),("A1 B2 D4 E5","C3"),("A5 B4 D2 E1","C3")})
        {
            var attack=Board(row,"H1 J3 F6");
            var block=new GomokuMatch(GomokuSide.White).Observe(attack);
            check(block.Blocking && block.Move?.Cell==missing,"protect against a four at "+missing);
            var game = new GomokuMatch(GomokuSide.Black);
            var equal=Add(attack, BoardPoint.Parse("O15")!.Value,'W');
            var move=game.Observe(equal);
            check(!move.Blocking && move.Move?.Cell==missing &&
                game.Acknowledge(Add(equal,move.Move.Value,'B')).Phase==GomokuPhase.Won,
                "complete a five at "+missing);
        }
        var race = Board("A1 B1 C1 D1 O15","A5 B5 C5 D5");
        check(new GomokuMatch(GomokuSide.White).Observe(race).Move?.Cell=="E5","win immediately before blocking");
        var finished=Board("A1 B1 C1 D1 E1","H4 H5 J6 L8");
        check(new GomokuMatch(GomokuSide.White).Observe(finished).Phase==GomokuPhase.Lost,
            "a completed opposing line never gets an extra reply");
        const string log = "落子记录 1. H8 (Black) 2. I8 (White) 3. G8 (Black) 4. I9 (White) 5. F8 (Black) 6. H9 (White) 7. E8 (Black) 8. J9 (White) 9. D8 (Black)";
        var prior=Board("H8 G8 F8 E8","I8 I9 H9 J9");
        check(GomokuMatch.ClosingMove(prior,log,'B')?.Cell=="D8","the final move agrees with the entire prior grid and the winning line");
        check(new[]{log.Replace("9.","8."), log.Replace("D8","D9"), log.Replace("I9","C9"), log.Replace("I9","H8"),
            log.Replace("(Black)","(White)"),log.Replace("D8","F8"),log[..^14], log+" 10. D9 (White)"}
            .All(text=>GomokuMatch.ClosingMove(prior,text,'B')==null) && GomokuMatch.ClosingMove(prior,log,'W')==null,
            "a resignation, stale log, wrong color, duplicate or extra move never confirms the final cell");
        var random = new Random(20261217);
        int total = 0;
        for (int id=0;id<24;id++)
        {
            var game=new GomokuMatch(id%2==0 ? GomokuSide.White : GomokuSide.Black);
            var grid=Board();
            var stage=game.Observe(grid);
            for (int n=0;n<225 && stage.Phase is GomokuPhase.Wait or GomokuPhase.Reply;n++)
            {
                if (stage.Phase==GomokuPhase.Wait)
                {
                    var choice=Enumerable.Range(0,225).Where(i=>grid.Cells[i]=='.').ToArray();
                    var i=choice[random.Next(choice.Length)];
                    grid=Add(grid,new BoardPoint(i%15,i/15),game.Opponent);
                    stage=game.Observe(grid);
                }
                else
                {
                    grid=Add(grid,stage.Move!.Value,game.Mine);
                    stage=game.Acknowledge(grid);
                }
                total++;
            }
            check(stage.Phase is GomokuPhase.Won or GomokuPhase.Lost or GomokuPhase.Draw &&
                game.Pending==null && game.Observe(grid).Phase==GomokuPhase.Stopped,
                $"randomized alternating game {id+1} terminates exactly once");
        }
        check(total>200,"over 200 alternating stones verified across both sides");
    }
}
