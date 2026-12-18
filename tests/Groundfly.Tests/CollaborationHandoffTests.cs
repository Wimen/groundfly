using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    const string Visual="""{"steps":[{"action":"click","value":"右侧蓝色圆点","x":738,"y":425}]}""";

    static void VisualDecisions(Action<bool,string> check)
    {
        var tools=TaskTools.Desktop;
        foreach (int x in new[]{0,1000,738})
        foreach (int y in new[]{1000,0,425})
        {
            var json=Visual.Replace("738",x.ToString()).Replace("425",y.ToString());
            var expected=new DesktopCommand(DesktopAction.Click,"右侧蓝色圆点",Point:new(x,y));
            check(tools.Decode(json)?.Command==expected && DesktopPlan.Decode(json)?.Steps.Single()==expected &&
                WindowTask.Step.Decode(json)==null,
                $"full-frame click ({x},{y}) is lossless and cannot expand the narrow window grant");
        }
        foreach (string malformed in new[]{
            Visual.Replace(",\"x\":738",""),Visual.Replace(",\"y\":425",""),
            Visual.Replace("738","-1"),Visual.Replace("425","1001"),Visual.Replace("738","1.5"),
            Visual.Replace("425","\"425\""),Visual.Replace("738","null"),Visual.Replace("425","true"),
            Visual.Replace("425","425,\"x\":738"),Visual.Replace("738","738,\"y\":425"),
            Visual.Replace("425","425,\"target\":\"圆点\""),Visual.Replace("425","425,\"note\":\"打开\""),
            Visual.Replace("425","425,\"wait_after\":true"),Visual.Replace("右侧蓝色圆点"," "),
            Visual.Replace("右侧蓝色圆点",new string('a',81)),Visual.Replace("\"value\"","\"target\""),
            Visual.Replace("click","type").Replace("425","425,\"target\":\"标题\"")})
            check(tools.Decode(malformed)==null && Decision.Decode(malformed)==null,
                "a partial or ambiguous point cannot turn into an ordinary click: "+malformed);
        foreach (string other in new[]{"check","uncheck","type","append","new_line","replace_last","switch",
            "open_app","scroll","wait","await_user","finish","blocked"})
            check(tools.Decode(Visual.Replace("click",other))==null,"a point cannot grant "+other);
    }

    static async Task Handoffs(Action<bool,string> check)
    {
        VisualDecisions(check);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=stop.Token;
        foreach (string goal in new[]{"我们轮流选择图形","陪我下五子棋，我先下，你执白","校对下一份报告"})
        {
            // Even a previously recognized phrase must exercise the same
            // wire, schema, model decisions, holds and receipts as an editor.
            var control=new TaskIntervention();
            var views=new Queue<byte>([1,1,2,3,3,4]);
            var answers=new Queue<string>([Wait,Visual,Step("wait","请继续"),Finish]);
            var wire=new WindowTaskWire(_=>answers.Dequeue());
            wire.Observe=e=>
            {
                if (e.GetProperty("type").GetString()=="session.update")
                    check(JsonElement.DeepEquals(e.GetProperty("session"),JsonSerializer.SerializeToElement(TaskTools.Desktop.Configuration)),
                        "all requests advertise the same desktop model instructions and fields");
            };
            var peer=new Peer(wire);
            List<string> shown=[];
            int suggested=0;
            await using var session=new QwenCollaboration(peer,wire.ConnectAsync,ct);
            var report=await RunAsync(goal,_=>Task.FromResult(new View(Image(views.Dequeue()),"surface")),
                (turn,image,token)=>
                {
                    using var doc=JsonDocument.Parse(turn.Text);
                    var text=doc.RootElement;
                    check(text.GetProperty("goal").GetString()==goal && ReferenceEquals(turn.Tools,TaskTools.Desktop) &&
                        !text.TryGetProperty("waited",out _) && image[2]==turn.Number,
                        "the exact user goal and changed frames reach a single unmodified planner");
                    if (turn.Number==3)
                    {
                        var progress=text.GetProperty("progress");
                        check(turn.Receipt=="HandedBack" && progress.GetProperty("handed_back").GetInt32()==1 &&
                            progress.GetProperty("verified").GetArrayLength()==0,
                            "visual guidance waits for the user's action and never claims an assistant write");
                    }
                    return session.ProposeAsync(turn,image,()=>{},token);
                },(step,_)=>{
                    if (++suggested!=1 || step.Command?.Point!=new ImagePoint(738,425) || step.Value!="右侧蓝色圆点")
                        throw new Exception("Host invented or changed a point");
                    long revision=control.Revision;
                    if (!control.Hold(revision) || !control.Resume(control.Revision) || control.Hold(revision))
                        throw new Exception("A stale guidance hold overrode a newer intervention");
                    return Task.FromResult(Outcome.Pointed);
                },step=>shown.Add(step.Action),session.Token,control);
            check(report==new Report(Stop.Finished,4,0,3) && suggested==1 && views.Count==0 && answers.Count==0 &&
                shown.SequenceEqual(["wait","click","wait","finish"]) &&
                peer.Outcomes.SequenceEqual(["Changed","HandedBack","Changed"]) &&
                wire is { Images:4,Requests:4,Receipts:3 },
                "only a new model decision can assign the next turn, without inferring an action or a result");
        }

        foreach (var outcome in new[]{Outcome.Pointed,Outcome.Unverified,Outcome.Stale,Outcome.Done,Outcome.Dispatched})
        {
            int calls=0;
            var report=await RunAsync("核对图形",_=>Task.FromResult(new View(Image(++calls),"surface")),
                (turn,_,_)=>Task.FromResult(turn.Tools.Decode(turn.Number==1 ? Visual : Step("blocked","请核对"))),
                (_,_)=>Task.FromResult(outcome),_=>{},ct,new TaskIntervention());
            check(report==(outcome==Outcome.Stale ? new Report(Stop.Blocked,2,0,0) : new Report(Stop.Unverified,1,0,0)),
                "a visual suggestion cannot be credited or resumed without user handback: "+outcome);
        }
        var missing=await RunAsync("核对图形",_=>Task.FromResult(new View(Image(1),"surface")),
            (turn,_,_)=>Task.FromResult(turn.Tools.Decode(Visual)),(_,_)=>throw new Exception("No handback available"),
            _=>throw new Exception("Invalid cue"),ct);
        check(missing==new Report(Stop.Invalid,1,0,0),"a visual suggestion requires a handback channel");

        foreach (var scenario in new[]{"reply","repeat","animation","second turn","pause"})
        {
            int calls=0, inputs=0;
            var flow=new TaskIntervention();
            var trace=new List<Transition>();
            var messages=new List<string>();
            var report=await RunAsync("我们轮流标记图形",_=>Task.FromResult(new View(Image(++calls),"surface")
            {
                ReadChangedView=(_,_,_,_)=>throw new Exception("Only the RTC planner conducts a read"),
                StillCurrent=_=>Task.FromResult(true),
                ParticipantInput=scenario=="second turn" && calls==3
            }),(turn,_,_)=>
            {
                messages.Add(turn.Receipt);
                if (turn.Receipt=="Dispatched")
                {
                    using var data=JsonDocument.Parse(turn.Text);
                    var progress=data.RootElement.GetProperty("progress");
                    check(progress.GetProperty("visual_inputs").GetInt32()==inputs &&
                        progress.GetProperty("verified").GetArrayLength()==0,
                        "a local pixel change does not verify the goal: "+scenario);
                }
                return Task.FromResult(turn.Tools.Decode((scenario,turn.Number) switch
                {
                    (_,1) => Visual,
                    ("repeat",2) => Visual.Replace("738","780"),
                    ("animation" or "second turn",2) => Wait,
                    ("animation" or "second turn",3) => Visual.Replace("738","701"),
                    _ => Finish
                }));
            },(_,_)=>{
                inputs++;
                if (scenario=="pause") flow.Pause();
                return Task.FromResult(Outcome.Dispatched);
            },_=>{},ct,flow,trace.Add);
            check(report.Actions==0 && report.Reason==(scenario=="pause" ? Stop.Unverified : Stop.Finished) &&
                inputs==(scenario=="second turn" ? 2 : 1) &&
                trace.All(t=>t.Stage!=Phase.Verified) &&
                messages.Contains("Rejected")== (scenario is "animation" or "repeat") &&
                messages.Count(s=>s=="Dispatched")== (scenario=="pause" ? 0 : inputs),
                "a visual gesture requires a fresh observation and a separate handoff: "+scenario);
        }

        foreach (bool early in new[]{false,true})
        {
            var before=new View(Image(1),"first");
            var during=new View(Image(2),"waiting"){WaitStillCurrent=_=>Task.FromResult(false)};
            var after=new View(Image(3),"updated");
            Queue<View> views=early ? new([before,after]) : new([before,during,after]);
            Queue<string> answers=early ? new([Fill,Finish]) : new([Fill,Wait,Finish]);
            List<string> receipts=[];
            int writes=0;
            var report=await RunAsync("帮我校对",_=>Task.FromResult(views.Dequeue()),
                (turn,_,_)=>{receipts.Add(turn.Receipt);return Task.FromResult(turn.Tools.Decode(answers.Dequeue()));},
                (_,_)=>{writes++;return Task.FromResult(Outcome.Done);},
                step=>{if (step.Waiting) throw new Exception("stale cue");},ct);
            check(report==new Report(Stop.Finished,early?2:3,1,0) && writes==1 &&
                receipts.SequenceEqual(early ? ["Start","Done"] : new[]{"Start","Done","Changed"}),
                "an early edit suppresses obsolete waiting prompts without a duplicate action, early="+early);
        }
        await ReentrantHandoff(ct,check);
    }

    static async Task ReentrantHandoff(CancellationToken ct,Action<bool,string> check)
    {
        foreach (var at in new[]{"handoff","wait","preview","typed resume","escape"})
        {
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var control=new TaskIntervention();
            int reads=0,proposals=0,calls=0;
            bool guiding=at is "handoff" or "escape";
            void Intervene()
            {
                long stamp=control.Pause();
                if (!control.Resume(stamp,"继续")) throw new Exception("cannot continue");
            }
            var run=RunAsync("与我协作",_=>{
                reads++;
                return Task.FromResult(new View(Image(1),"same text",false,reads>1 && at=="typed resume"));
            },(turn,_,_)=>{
                if (++proposals==1) return Task.FromResult(turn.Tools.Decode(guiding ? Visual : at=="wait" ? Wait : Fill));
                if (proposals!=2 || turn.Receipt!=(guiding ? "HandedBack" : at=="wait" ? "Resumed" : "Stale"))
                    throw new Exception("stale or extra receipt");
                return Task.FromResult(turn.Tools.Decode(Step("blocked","下一步由你决定")));
            },(_,_)=>{
                calls++;
                if (!guiding) return Task.FromResult(Outcome.Stale);
                if (!control.Hold(control.Revision)) throw new Exception("missing hold");
                return Task.FromResult(Outcome.Pointed);
            },step=>{if (!step.Terminal && at is "preview" or "wait") Intervene();},
            stop.Token,control,trace:change=>
            {
                if (!guiding || change.Stage!=Phase.Waiting) return;
                if (at=="escape") stop.Cancel();
                else if (!control.Resume(control.Revision)) throw new Exception("missing handback");
            });
            if (at=="escape")
            {
                try { await run; throw new Exception("Escape ignored"); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                check(calls==1 && proposals==1 && reads==1,"Escape at a handoff revokes the next observation");
                continue;
            }
            var report=await run;
            check(report.Reason==Stop.Blocked && report.Waits==(guiding || at=="wait" ? 1 : 0) &&
                calls==(guiding || at=="typed resume" ? 1 : 0) && reads==2 && proposals==2,
                "reentrant pause and continue deliver one fresh turn on unchanged pixels during "+at);
        }
    }
}
