using Groundfly.Core;
using System.Text.Json;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    static async Task Drawings(Action<bool,string> check)
    {
        const string point="""{"steps":[{"action":"point","value":"Title","shape":"arrow","note":"先填这里","x":365,"y":491}]}""";
        const string edit="""{"steps":[{"action":"annotation","value":"text","mark":1,"text":"好了，接下来选日期。"}]}""";
        var note=Step("screen_note","你先选，我来核对。");
        var fields=StepSchema(JsonSerializer.SerializeToElement(TaskTools.Desktop.Configuration)).GetProperty("items").GetProperty("properties");
        var ordinary=StepSchema(JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true))).GetProperty("items").GetProperty("properties");
        foreach (string field in new[]{"note","shape","text","mark"})
            check(JsonElement.DeepEquals(fields.GetProperty(field),ordinary.GetProperty(field)),
                "a task and a single spoken annotation share the "+field+" field");
        foreach (var json in new[]{point,note,edit,Step("annotation","clear"),Step("point","Name")})
            check(TaskTools.Desktop.Decode(json) is { IsDrawing:true, Waiting:false, Terminal:false } drawing &&
                drawing.Command==DesktopPlan.Decode(json)?.Steps.Single() && WindowTask.Step.Decode(json)==null,
                "a task drawing uses the voice command decoder and cannot enter a window edit");
        foreach (string malformed in new[]{
            point.Replace("point","click"),point.Replace("point","type"),point.Replace("point","screen_note"),
            point.Replace("先填这里",new string('x',37)),point.Replace(",\"x\":365",""),
            point.Replace("491","491,\"mark\":1"),note.Replace("}]",",\"mark\":1}]"),
            edit.Replace("mark\":1","mark\":6"),edit.Replace("annotation","wait"),
            edit.Replace("annotation","finish"),edit.Replace("annotation","click"),
            Step("screen_note",new string('x',81)),Step("annotation","text"),Step("annotation","navigate")})
            check(TaskTools.Desktop.Decode(malformed)==null,"an invalid task drawing cannot grant another tool");

        var first=AnnotationScene.Note("你先来");
        var second=first.AppendNote("还差一个日期")!;
        var latest=second.AppendNote("我们再对一遍")!;
        var red=latest.Edit(new(DesktopAction.Annotation,"red"){MarkNumber=2})!;
        var revised=red.Edit(Decision.Decode(edit)!.Command!)!;
        var cleared=revised.Edit(new(DesktopAction.Annotation,"clear"){MarkNumber=2})!;
        check(first.Items is [{ Number:0 }] && latest.Items is [{ Number:1 },{Number:2},{Number:3}] &&
            red.Items[1].Style.Color==MarkColor.Red && red.Items[0].Style.Color==MarkColor.Default &&
            cleared.Items is [{ Number:1,Text:"好了，接下来选日期。" },{ Number:3 }] &&
            cleared.Items[0].Id==first.Items[0].Id && cleared.Items[1].Id==latest.Items[2].Id,
            "appending, revising and clearing notes preserves the other lines and their identities");
        check(latest.AppendNote("四")!.AppendNote("五")!.AppendNote("六")==null &&
            first.AppendNote("\n")==null && AnnotationScene.Guide([null]).AppendNote("内容")==null,
            "only a bounded note scene can be extended");

        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=limit.Token;
        var replies=new Queue<string>([note,edit,point,Wait,Fill,Finish]);
        var wire=new WindowTaskWire(_=>replies.Dequeue());
        var peer=new Peer(wire);
        await using var session=new QwenCollaboration(peer,wire.ConnectAsync,ct);
        var frames=new Queue<int>([1,1,1,1,1,2,3]);
        List<DesktopCommand> drawn=[];
        int writes=0;
        var report=await RunAsync("先标注，然后等我修改",_=>Task.FromResult(new View(Image(frames.Dequeue()),"window")
        {
            ShowDrawing=(command,token)=>{token.ThrowIfCancellationRequested();drawn.Add(command);return Task.FromResult(Outcome.Pointed);}
        }),(turn,bytes,token)=>
        {
            if (turn.Receipt=="Displayed")
                check(!turn.ChangedAfterDrawing && !turn.AfterVerifiedAction &&
                    !turn.Text.Contains("先填这里") && !turn.Text.Contains("你先选"),
                    "a hidden overlay has no verified edit or echoed caption in its receipt");
            return session.ProposeAsync(turn,bytes,()=>{},token);
        },(step,_)=>
        {
            if (step.Action!="type") throw new Exception("a drawing reached the desktop executor");
            writes++;
            return Task.FromResult(Outcome.Done);
        },_=>{},ct,new TaskIntervention());
        check(report==new Report(Stop.Finished,6,1,1) && writes==1 && drawn.Count==3 &&
            drawn[2].Shape==MarkerShape.Arrow && drawn[2].Note=="先填这里" &&
            peer.Outcomes.SequenceEqual(["Displayed","Displayed","Displayed","Changed","Done"]),
            "an overlay can be updated on unchanged pixels, kept through a wait, then followed by a genuine edit");

        var decision=Decision.Decode(point)!;
        var owner=new object();
        var fill=Decision.Decode(Fill)!;
        var anchor=new Turn(owner,1,"goal","",null,"Start");
        check(new Turn(owner,2,"goal","",decision,"Displayed").Follows(anchor,decision) &&
            !new Turn(owner,2,"goal","",decision,"Done").Follows(anchor,decision) &&
            !new Turn(owner,2,"goal","",decision,"HandedBack").Follows(anchor,decision) &&
            !new Turn(owner,2,"goal","",fill,"Displayed").Follows(anchor,fill),
            "a mark cannot supply a write or manual handback receipt");
        var noHost=await RunAsync("draw",_=>Task.FromResult(new View(Image(0),"window")),
            (_,_,_)=>Task.FromResult<Decision?>(decision),(_,_)=>throw new Exception("no host fallback"),
            _=>throw new Exception("a drawing was never displayed"),ct);
        check(noHost.Reason==Stop.Invalid,"a host without a drawing surface cannot substitute an application click");

        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool cancelled=false;
        try
        {
            await RunAsync("cancel",_=>Task.FromResult(new View(Image(1),"window")
            {
                ShowDrawing=async (_,token)=>{cancel.Cancel();await Task.Delay(100,token);return Outcome.Pointed;}
            }),(_,_,_)=>Task.FromResult<Decision?>(decision),(_,_)=>throw new Exception("no writes"),
                _=>throw new Exception("a cancelled preview cannot be displayed"),cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { cancelled=true; }
        check(cancelled,"cancelling while a mark is located prevents its presentation and continuation");
    }
}
