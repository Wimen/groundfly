using Groundfly.Core;
using System.Text.Json;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    static async Task SharedEditing(Action<bool,string> check)
    {
        var manual=TaskTools.Desktop;
        CheckScope();
        SearchScope(check);
        await PageScope(check);
        await WaitSemantics(check);
        await UserWindowChange(check);
        await UserOwnedSteps(check);
        await RepeatedEdit(check);
        void CheckScope()
        {
            var setup=JsonSerializer.SerializeToElement(manual.Configuration);
            var config=setup.GetProperty("instructions").GetString()!;
            var fields=StepSchema(setup).GetProperty("items").GetProperty("properties");
            check(!config.Contains("棋") && !config.Contains("playgomoku") &&
                !fields.TryGetProperty("wait_after",out _),
                "the planner has no site workflow or special conditional handoff");
            // Validate examples against the actual tool parser. They are
            // guidance for the peer, never a phrase classifier on the host.
            var examples=config.Split('\n',StringSplitOptions.TrimEntries)
                .Select(manual.Decode).OfType<Decision>().Where(d=>d.Waiting).ToArray();
            check(examples is [{ RequiresResume:true,Command:null },{ RequiresResume:false,Command:null }] &&
                examples[0].Value!=examples[1].Value,
                "the shared tool shows a valid explicit handback and a separate visual wait");
            var help=fields.GetProperty("action").GetProperty("description").GetString()!;
            check(help.Contains("await_user") && help.Replace("await_user","").Contains("wait"),
                "the action field distinguishes explicit handback from a screen-only condition");
            foreach (var name in new[]{"x","y"})
            {
                var axis=fields.GetProperty(name);
                check(axis.GetProperty("type").GetString()=="integer" && axis.GetProperty("minimum").GetInt32()==0 &&
                    axis.GetProperty("maximum").GetInt32()==1000,"the visual "+name+" axis uses the desktop range");
            }
            foreach (var token in new[]{Step("open_app","notepad"),Step("open_app","Word"),Step("open_app","Excel"),
                Step("open_app","文件资源管理器"),Step("open_app","PowerPoint"),Step("append","下一句"),Step("new_line","标题"),
                Step("replace_last","正文"),Fill})
                check(manual.Decode(token)!=null,"editing capabilities remain available: "+token);
            var hold=Step("await_user","等你确认");
            check(manual.Decode(hold) is {RequiresResume:true,Command:null},
                "explicit user control is available on every surface and cannot issue an action");
            foreach (var token in new[]{Step("select","与朋友对战"),Step("visit","playgomokuonline.com"),
                """{"steps":[{"action":"click","value":"棋盘 G7 白子","wait_after":true}]}""",
                """{"steps":[{"action":"click","value":"G7 白子","target":"棋盘"}]}"""})
                check(manual.Decode(token)==null && Decision.Decode(token)==null,"no site-specific action: "+token);
            foreach (var label in new[]{"D5","棋盘 D5 白子","任意按钮"})
                check(manual.Decode(Step("click",label))?.Command==new DesktopCommand(DesktopAction.Click,label),
                    "a plain label cannot inject a coordinate or switch the action vocabulary");
        }

        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(7));
        var token=budget.Token;
        var control=new TaskIntervention();
        TaskCompletionSource held=new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Transition> trace=[];
        List<string> proposals=[];
        List<string> writes=[];
        int reads=0,screen=0;
        TextDraft? draft=null;
        const string first="项目进度";
        const string human="：已验收";
        var operations=new[]{Step("type",first),Step("await_user","等你补充"),Step("new_line","旧句"),
            Step("new_line","周四复核"),Finish};
        var workflow=RunAsync("先写标题，等我说好了，再另起一行继续",_=>{
            ++reads;
            return Task.FromResult(new View(Image(screen),"文档窗口"));
        },(turn,_,_)=>{
            proposals.Add(turn.Text);
            if (turn.Number==3)
            {
                long correction=control.Pause();
                if (!control.Resume(correction,"下一行改成周四复核")) throw new InvalidOperationException();
            }
            return Task.FromResult(turn.Tools.Decode(operations[turn.Number-1]));
        },(step,_)=>{
            writes.Add(step.Action);
            draft=draft==null ? TextDraft.Start(step.Value) : draft.Continue(step.Command!,true,out int _);
            ++screen;
            return Task.FromResult(draft==null ? Outcome.Unverified : Outcome.Done);
        },_=>{},token,control,trace:change=>
        {
            trace.Add(change);
            if (change.Stage==Phase.Waiting) held.TrySetResult();
        });
        await held.Task.WaitAsync(token);
        int captures=reads;
        draft=draft!.WithUserAppend(first+human);
        await Task.Delay(225,token);
        check(reads==captures && control.Paused && writes.SequenceEqual(["type"]) &&
            draft is { CanReplaceLast:false } && !control.Resume(control.Revision-1),
            "an explicit hold captures no new view and cannot be released with a retired revision");
        // Even if the screen cannot reveal a changed field, an explicit
        // Continue always needs its own re-observation.
        check(control.Resume(control.Revision),"current manual Continue accepted");
        var report=await workflow.WaitAsync(token);
        using var last=JsonDocument.Parse(proposals[^1]);
        var progress=last.RootElement.GetProperty("progress");
        check(report==new Report(Stop.Finished,5,2,1) && writes.SequenceEqual(["type","new_line"]) &&
            draft!.Text==first+human+"\r\n周四复核" && proposals[2].Contains("Resumed") &&
            proposals[3].Contains("Stale") && proposals[3].Contains("下一行改成周四复核") &&
            proposals.All(p=>!p.Contains(first) && !p.Contains(human) && !p.Contains("旧句")),
            "interrupt, revise and verify in one editing task without replay or echo of old text");
        var observed=proposals.Select(p=>JsonSerializer.Deserialize<JsonElement>(p)).ToArray();
        check(observed[2].GetProperty("hold_released").GetBoolean() &&
            observed.Count(p=>p.TryGetProperty("hold_released",out _))==1 &&
            observed[2].GetProperty("progress").GetProperty("verified").GetArrayLength()==1 &&
            !proposals[2].Contains("等你补充"),
            "only the observation following a released voice hold signals the handback, without claiming a user edit");
        check(progress.GetProperty("version").GetInt32()==5 && progress.GetProperty("waits").GetInt32()==1 &&
            progress.GetProperty("verified").EnumerateArray().Select(s=>s.GetString()).SequenceEqual(["type","new_line"]) &&
            trace.Count(t=>t.Stage==Phase.Withheld)==1 && trace.Count(t=>t.Stage==Phase.Verified)==2 &&
            trace.All(t=>t.ObservedAt<=t.At) && trace[^1].Stage==Phase.Ended,
            "a versioned task snapshot includes only verified operations and tracks distinct proposal and readback phases");

        foreach (var cancelled in new[]{Fill,Finish,Wait})
        {
            int samples=0,issued=0;
            List<string> displayed=[];
            TaskCompletionSource<Decision?> late=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var race=await RunAsync("在我改完后核对",_=>Task.FromResult(new View(Image(1),"文档窗口")
            {
                StillCurrent=_=>
                {
                    // A transient change arrives during inference. The view
                    // has gone back to A by the time the old tool resolves.
                    if (++samples!=1) return Task.FromResult(true);
                    late.SetResult(manual.Decode(cancelled));
                    return Task.FromResult(false);
                }
            }),(turn,_,_)=>
            {
                if (turn.Number==1) return late.Task;
                if (turn.Number!=2 || turn.Receipt!=(cancelled==Fill ? "Stale" : cancelled==Wait ? "Changed" : "Rejected"))
                    throw new InvalidOperationException("Unexpected receipt after supersession");
                return Task.FromResult(manual.Decode(Finish));
            },(_,_)=>{++issued;return Task.FromResult(Outcome.Done);},step=>displayed.Add(step.Value),token,control);
            check(issued==0 && race==new Report(Stop.Finished,2,0,0) && samples==2 &&
                displayed.SequenceEqual(["已核对"]),"A to B to A invalidates pending action, invitation or claimed finish: "+cancelled);
        }
    }

    // Replay model decisions against different surfaces and languages. The
    // host has no phrase matcher and never infers completion from inactivity.
    static async Task WaitSemantics(Action<bool,string> check)
    {
        var tools=TaskTools.Desktop;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ct=limit.Token;
        foreach (string goal in new[]{"等我改完","列表出现也等我确认","Hold this until I hand it back","改動由我確認"})
        foreach (bool late in new[]{false,true})
        {
            var gate=new TaskIntervention();
            int reads=0;
            List<string> presented=[];
            List<string> outcomes=[];
            var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run=RunAsync(goal,_=>Task.FromResult(new View(Image((byte)++reads),"changing")
            {
                StillCurrent=_=>Task.FromResult(late || reads!=1),
                WaitStillCurrent=_=>Task.FromResult(false)
            }),(turn,_,_)=>
            {
                outcomes.Add(turn.Receipt);
                return Task.FromResult(tools.Decode(turn.Number==1 ? Step("await_user","stale cue") : Finish));
            },(_,_)=>throw new InvalidOperationException("A pause cannot write"),s=>presented.Add(s.Value),
                ct,gate,trace:stage=>{if (stage.Stage==Phase.Waiting) held.TrySetResult();});
            await held.Task.WaitAsync(ct);
            var stamp=gate.Revision;
            await Task.Yield();
            check(gate.Paused && reads==1 && !gate.Resume(stamp-1) && gate.Resume(stamp),
                $"a changed surface obeys explicit handback without making another observation ({goal}, late={late})");
            var report=await run.WaitAsync(ct);
            check(report==new Report(Stop.Finished,2,0,1) && reads==2 &&
                outcomes.SequenceEqual(["Start","Resumed"]) && presented.SequenceEqual(["已核对"]),
                $"fresh observation resumes only from a current hold without showing stale instructions ({goal}, late={late})");
        }

        // The same words can yield a visual wait if an observable condition
        // is available. Only the provider can decide the marker is sufficient.
        var evidence=new Queue<byte>([1,2,2,3]);
        var views=new List<byte>();
        var result=await RunAsync("等我改完",_=>Task.FromResult(new View(Image(evidence.Dequeue()),"editor")),
            (turn,image,_)=>
            {
                views.Add(image[2]);
                return Task.FromResult(tools.Decode(turn.Number<3 ? Wait : Finish));
            },(_,_)=>throw new InvalidOperationException("No inferred edits"),_=>{},ct,new TaskIntervention());
        check(result==new Report(Stop.Finished,3,0,2) && views.SequenceEqual(new byte[]{1,2,3}),
            "a partial edit can result in another model wait and an idle sample cannot complete the goal");
    }

    static async Task UserOwnedSteps(Action<bool,string> check)
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var ct=budget.Token;
        var control=new TaskIntervention();
        TaskCompletionSource<long> paused=new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0,calls=0;
        Turn? previous=null;
        Decision? prior=null;
        var task=RunAsync("Help me check the options",_=>
        {
            ++reads;
            return Task.FromResult(new View(Image(2),"same"));
        },(turn,_,_)=>
        {
            if (previous!=null && !turn.Follows(previous,prior!)) throw new Exception("broken receipt chain");
            previous=turn;
            prior=TaskTools.Desktop.Decode(turn.Number switch
            {
                1=>Step("click","Options"),
                2 when turn.Receipt=="HandedBack"=>Step("check","Show grid"),
                3 when turn.Receipt=="AlreadySatisfied"=>Finish,
                _=>throw new Exception("wrong handback receipt")
            });
            return Task.FromResult(prior);
        },(step,_)=>
        {
            ++calls;
            if (step.Action=="click")
            {
                paused.TrySetResult(control.Pause());
                return Task.FromResult(Outcome.Pointed);
            }
            return Task.FromResult(Outcome.Duplicate);
        },_=>{},ct,control);
        var stamp=await paused.Task.WaitAsync(ct);
        check(!task.IsCompleted && reads==1 && !control.Resume(stamp-1) && control.Resume(stamp),
            "a user-owned button suspends the task until explicit handback");
        var report=await task.WaitAsync(ct);
        using var d=JsonDocument.Parse(previous!.Text);
        var progress=d.RootElement.GetProperty("progress");
        check(report==new Report(Stop.Finished,3,0,1) && calls==2 && reads==3 &&
            progress.GetProperty("verified").GetArrayLength()==0 && progress.GetProperty("handed_back").GetInt32()==1 &&
            progress.GetProperty("already_satisfied").GetInt32()==1,
            "manual handback and a satisfied checkbox each get a fresh observation without claiming a write");
        var blocked=await RunAsync("Check once",_=>Task.FromResult(new View(Image(1),"same")),
            (_,_,_)=>Task.FromResult(TaskTools.Desktop.Decode(Step("check","Show grid"))),
            (_,_)=>Task.FromResult(Outcome.Duplicate),_=>{},ct,control);
        check(blocked==new Report(Stop.Unchanged,2,0,0),
            "an unchanged checkbox cannot trigger an endless loop of duplicate plans");
    }

    static async Task RepeatedEdit(Action<bool,string> check)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ct=limit.Token;
        foreach (var action in new[]{"type","append","new_line","replace_last"})
        {
            var control=new TaskIntervention();
            int reads=0,changes=0,shown=0,rejected=0;
            var proposals=new Queue<string>([Step(action,"ONE-3391"),Step(action,"ONE-3391"),
                Step(action,"ONE-3391"),Step(action,"TWO"),Finish]);
            Turn? before=null;
            Decision? last=null;
            var report=await RunAsync("Complete the draft",
                _=>Task.FromResult(new View(Image(++reads),"active editor"){Conflict=_=>null}),
                (turn,_,_)=>
                {
                    if (before!=null && !turn.Follows(before,last!)) throw new Exception("Lost receipt identity");
                    if (turn.Receipt=="Rejected")
                    {
                        if (!turn.Text.Contains("重复写入") || turn.Text.Contains("ONE-3391"))
                            throw new Exception("Receipt must report the withheld repeat without its text");
                        rejected++;
                    }
                    before=turn;
                    return Task.FromResult(last=TaskTools.Desktop.Decode(proposals.Dequeue()));
                },
                (_,_)=>{ changes++; return Task.FromResult(Outcome.Done); },
                step=>{ if (!step.Terminal) shown++; },ct,control);
            check(report==new Report(Stop.Finished,5,2,0) && shown==2 && changes==2 && rejected==2,
                $"a changed frame cannot replay a verified {action} or expose the text in the rejection");
        }
    }

    static async Task UserWindowChange(Action<bool,string> check)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct=limit.Token;
        var tools=TaskTools.Desktop;
        var swap=Step("switch","Edge");
        check(tools.Decode(swap)?.Command?.Action==DesktopAction.Switch,
            "a sustained task may request a named switch to a running window");

        foreach (var moment in new[]{"capture","before-send","waiting-for-model","preview"})
        {
            var control=new TaskIntervention();
            var pause=new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads=0,actions=0,turns=0;
            var shown=new List<string>();
            string lastOutcome="";
            bool first=true;
            void Take(string when)
            {
                if (!first || moment!=when) return;
                first=false;
                long version=control.Revision;
                pause.SetResult(control.Pause());
                control.CheckObservation(version);
                throw new Exception("A stale window survived takeover");
            }
            var task=RunAsync("核对另一窗口",_=>
            {
                int app=++reads;
                Take("capture");
                return Task.FromResult(new View(Image((byte)app),"surface"+app)
                {
                    StillCurrent=_=>{Take("waiting-for-model"); return Task.FromResult(true);}
                });
            },(turn,image,_)=>
            {
                Take("before-send");
                ++turns;
                if (!first && (image[2]!=2 || !turn.Text.Contains("surface2") || !turn.Text.Contains("继续核对")))
                    throw new Exception("New observation did not replace the old surface");
                lastOutcome=turn.Receipt;
                return Task.FromResult(tools.Decode(first ? Fill : Finish));
            },(_,_)=>{
                Take("preview");
                ++actions;
                return Task.FromResult(Outcome.Done);
            },step=>shown.Add(step.Action),ct,control);
            long hold=await pause.Task.WaitAsync(ct);
            await Task.Delay(20,ct);
            check(reads==1 && actions==0 && !task.IsCompleted && !control.Resume(hold-1) &&
                control.Resume(hold,"继续核对"),"user takes over, observation freezes during "+moment);
            var report=await task.WaitAsync(ct);
            bool sent=moment is "waiting-for-model" or "preview";
            check(report.Reason==Stop.Finished && reads==2 && actions==0 && turns==(sent ? 2 : 1) &&
                report.Frames==turns && lastOutcome==(sent ? "Stale" : "Start") &&
                shown.SequenceEqual(moment=="preview" ? ["type","finish"] : new[]{"finish"}),
                "after "+moment+" only a new surface and current instruction can settle the task");
        }
    }
}
