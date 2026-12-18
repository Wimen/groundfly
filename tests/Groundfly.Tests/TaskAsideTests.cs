using Groundfly.Core;
using System.Collections.Concurrent;
using System.Text.Json;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    static async Task TaskAsideChecks(Action<bool,string> check)
    {
        var peer=new TaskPeer();
        var voice=new TaskVoice((_,_,_)=>Task.CompletedTask);
        voice.Begin("Review the document");
        using var media=new LiveMedia(peer,Source(peer.Tracks.Events,_=>{}));
        var control=voice.Control;
        control.TrackPlanner=new(voice.Goal,control,media,"invite",()=>true);
        var answers=new List<TaskIntervention.Answer>();
        control.Answered+=answers.Add;
        foreach (var bad in new[]
        {
            """{"display":"reply"}""",
            """{"text":"missing destination"}""",
            """{"display":"type","text":"open"}""",
            """{"action":"resume"}""",
            """{"action":"revise","instruction":"click"}""",
            """{"action":"stop"}""",
            """{"display":"reply","text":"a","screen_note":"b"}""",
            """{"display":"reply","text":"a","instruction":"click"}""",
            """{"action":"query","instruction":"open_app"}""",
            """{"display":"reply","text":"\ud800"}""",
            """{"display":"reply","text":"a","text":"b"}""",
            """{"display":"screen_note","text":" "}""",
            """{"display":"screen_note","text":"a","x":10,"y":20}""",
            """{"action":"end_task","instruction":"resume"}""",
            JsonSerializer.Serialize(new {display="reply",text=new string('x',81)})
        })
        {
            voice.SpeechStarted(null);
            check(voice.Apply(bad,"invalid",answerOnly:true)=="ignored" && control.Paused && !control.CanResume && control.RepeatControl &&
                answers.Count==0 && control.Ending==null,"reject an ambiguous side question or task end: "+bad);
        }
        foreach (var bad in new[]
        {
            """{"action":"end_task","instruction":"resume"}""",
            """{"action":"resume","instruction":"open the previous row"}""",
            """{"action":"resume","instruction":""}""",
            """{"action":"revise","instruction":""}""",
            """{"action":"query","reply":"retired format"}""",
            """{"display":"reply","text":"on control tool"}"""
        })
        {
            voice.SpeechStarted(null);
            check(voice.Apply(bad,"invalid")=="ignored" && control.Paused && !control.CanResume &&
                control.RepeatControl && answers.Count==0 && !voice.Stopped && control.Ending==null,
                "malformed task controls preserve the hold and cannot issue a side answer: "+bad);
        }
        // A final response cannot change the tool named by the argument packet.
        foreach (var name in new[]{TaskVoice.Tool,TaskVoice.AnswerTool})
        {
            var response=new RealtimeResponse("id",TaskVoice.Tool,TaskVoice.AnswerTool);
            var packet=JsonSerializer.SerializeToElement(new {response_id="id",name,call_id="call",arguments="{}"});
            var swapped=new {status="completed",type="function_call",call_id="call",arguments="{}",
                name=name==TaskVoice.Tool ? TaskVoice.AnswerTool : TaskVoice.Tool};
            var end=JsonSerializer.SerializeToElement(new {id="id",status="completed",output=new[]{swapped}});
            check(response.Record(packet) && response.MatchedTool==name && response.Finish(end)==null,
                "a task tool cannot switch identity at completion: "+name);
            check(!new RealtimeResponse("id",QwenTurn.PlanTool).Record(packet),
                "a silent visual continuation rejects spoken tools: "+name);
        }
        voice.SpeechStarted(null);
        control.Pause();
        check(voice.Apply("""{"action":"end_task"}""","old")=="ignored" && control.Paused && control.Ending==null &&
            !control.RepeatControl,
            "a newer F8 vetoes a late soft end");
        voice.SpeechStarted(null);
        control.Pause();
        check(!voice.MissingDirective() && !control.RepeatControl && control.Paused,
            "a missing spoken control cannot replace a newer F8 hold");
        const string literal="""{"action":"click","value":"Open"}""";
        voice.SpeechStarted(null);
        check(voice.Apply(JsonSerializer.Serialize(new {display="reply",text=literal}),"reply",answerOnly:true)=="answered" &&
            answers.Single().Text==literal && control.CanResume && control.Paused && peer.Outgoing.IsEmpty,
            "an answer resembling a desktop tool remains inert text");
        if (!control.Resume(control.Revision)) throw new Exception("Could not restart visual wait");
        control.Watch(control.Revision,true);
        voice.SpeechStarted(null);
        check(voice.Apply("""{"display":"reply","text":"先看这里。"}""","focus",answerOnly:true)=="answered" &&
            control.RestoringWait && control.Hold(control.Revision) && !control.RestoringWait && control.CanResume,
            "a focus conflict can veto the passive return before a new baseline is captured");
        string[] cases=["query-wait","query-wait-chain","query-hold","query-pause","query-f8","query-chain","query-pending","query-veto",
            "end-wait","end-hold","end-pending","end-terminal","end-unverified","end-write","end-veto","end-bad-ack","hard-stop"];
        var results=await Task.WhenAll(cases.Select(AsideOnTracks));
        for (int i=0;i<cases.Length;i++) check(results[i],"RTC task question or end: "+cases[i]);
    }

    // Drive real VAD and function envelopes on the original duplex reader.
    // The visual planner must never see a question as a task instruction.
    static async Task<bool> AsideOnTracks(string scenario)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var tracks=peer.Tracks;
        var wire=tracks.Events;
        bool write=scenario is "end-write" or "end-unverified" or "end-veto";
        bool hold=scenario is "query-hold" or "query-chain" or "end-hold";
        bool pending=scenario is "query-pending" or "end-pending" or "end-terminal";
        int polls=0,screen=1,writes=0,restores=0,ordinary=0;
        bool returning=false;
        int listening=0;
        var answers=new ConcurrentQueue<TaskIntervention.Answer>();
        var readback=new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        Report? result=null;
        const string goal="Review the heading";
        var voice=new TaskVoice(async (requested,control,token)=>
        {
            var planner=control.TrackPlanner!;
            control.Answered+=answers.Enqueue;
            var report=await RunAsync(requested,_=>
            {
                int state=Volatile.Read(ref screen);
                Interlocked.Increment(ref polls);
                return Task.FromResult(new View([255,216,(byte)state,255,217],"view-"+state));
            },(turn,image,active)=>planner.ProposeAsync(turn,image,()=>active.ThrowIfCancellationRequested(),active),
            (step,active)=>
            {
                if (!write || step.Action!="type" || Interlocked.Increment(ref writes)!=1)
                    throw new Exception("A query or end reached the desktop");
                return readback.Task.WaitAsync(active);
            },_=>{},token,control);
            result=report;
            if (report.Reason==Stop.Cancelled) Volatile.Write(ref returning,true);
            await planner.CompleteAsync(report,token);
        });
        var capture=Source(wire,_=>{}) with
        {
            TaskOnTracks=true,TaskVoice=voice,CompleteEditsLocally=true,
            ReturnToListening=()=>Interlocked.Increment(ref restores)==1,
            Phase=phase=>
            {
                if (phase==VoicePhase.Listening && Volatile.Read(ref returning))
                    Interlocked.Increment(ref listening);
            }
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(capture,(plan,_)=>
        {
            if (plan.Steps is [{Action:DesktopAction.Collaborate} invite]) voice.Begin(invite.Value);
            else Interlocked.Increment(ref ordinary);
            return Task.FromResult(Outcome.Done);
        },ct);
        async Task<JsonElement> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (!peer.Outgoing.TryDequeue(out var sent) || sent.Packet.GetProperty("type").GetString()!=type)
                throw new Exception("Unexpected task traffic, expected "+type+" in "+scenario);
            return sent.Packet;
        }
        async Task Receipt(string id,string outcome,bool observe=false)
        {
            var item=(await Next("conversation.item.create")).GetProperty("item");
            var data=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
            if (item.GetProperty("call_id").GetString()!="call-"+id || data.GetProperty("outcome").GetString()!=outcome ||
                data.TryGetProperty("observation",out var view)!=observe) throw new Exception("Wrong receipt: "+scenario);
            if (!observe) return;
            if (view.GetProperty("goal").GetString()!=goal || view.TryGetProperty("user_update",out _) ||
                view.GetProperty("previous").GetString()!=outcome || view.GetProperty("frame").GetInt32()!=2 ||
                view.GetProperty("progress").GetProperty("verified").GetArrayLength()!=0)
                throw new Exception("Question changed the goal or advanced progress: "+scenario);
            await Next("response.create");
        }
        void Control(string id,string args,string name=TaskVoice.Tool)
        {
            wire.End(id);
            wire.Created(id);
            var call=new {type="function_call",status="completed",name,call_id="call-"+id,arguments=args};
            wire.Reply(JsonSerializer.Serialize(new {type="response.function_call_arguments.done",response_id=id,
                call.name,call.call_id,call.arguments}));
            wire.Reply(JsonSerializer.Serialize(new {type="response.done",response=new {id,status="completed",output=new[]{call}}}));
        }
        void Answer(string id,string args)=>Control(id,args,TaskVoice.AnswerTool);
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            var original=(await Next("session.update")).GetProperty("session");
            await wire.WaitUntil(()=>!tracks.Video.IsEmpty,ct);
            wire.Begin("invite");
            wire.End("invite");
            Proposal(wire,"invite",args:JsonSerializer.Serialize(new {steps=new[]{new {action="collaborate",value=goal}}}));
            var active=(await Next("session.update")).GetProperty("session");
            var properties=active.GetProperty("tools")[1].GetProperty("function").GetProperty("parameters").GetProperty("properties");
            var actions=properties.GetProperty("action").GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).ToArray();
            var answerTool=active.GetProperty("tools")[2].GetProperty("function");
            var fields=answerTool.GetProperty("parameters").GetProperty("properties");
            if (actions.Contains("query") || !actions.Contains("end_task") || properties.EnumerateObject().Count()!=2 ||
                answerTool.GetProperty("name").GetString()!=TaskVoice.AnswerTool ||
                !fields.EnumerateObject().Select(x=>x.Name).Order().SequenceEqual(["display","text"])) return false;
            wire.Reply("""{"type":"session.updated"}""");
            await Next("conversation.item.create");
            await Next("response.create");
            var control=voice.Control;
            if (pending)
            {
                // Once identified, the old proposal may finish during or
                // after a spoken turn. It never inherits the new authority.
                wire.Created("initial");
                if (scenario=="query-pending")
                {
                    wire.Begin("during");
                    Answer("during","""{"display":"reply","text":"等你确认。"}""");
                    await wire.WaitUntil(()=>!answers.IsEmpty,ct);
                    if (!control.CanResume || answers.Single().Watching || !peer.Outgoing.IsEmpty) return false;
                }
            }
            else
            {
                Proposal(wire,"initial",args:write ? """{"steps":[{"action":"type","value":"Title"}]}""" :
                    hold ? """{"steps":[{"action":"await_user","value":"等你说继续。"}]}""" :
                    """{"steps":[{"action":"wait","value":"等你选好。"}]}""");
                await wire.WaitUntil(()=>write ? writes==1 : hold ? control.CanResume : polls>=3,ct);
                if (scenario is "query-pause" or "query-f8")
                {
                    if (scenario=="query-f8") control.Pause();
                    else
                    {
                        wire.Begin("pause");
                        Control("pause","""{"action":"pause"}""");
                    }
                    await wire.WaitUntil(()=>control.CanResume,ct);
                    hold=true;
                }
            }
            if (!pending && scenario.StartsWith("query",StringComparison.Ordinal))
            {
                wire.Begin("aside");
                await wire.WaitUntil(()=>control.Paused && !control.CanResume,ct);
                if (scenario=="query-veto") control.Pause();
                int before=polls;
                Volatile.Write(ref screen,2); // a change inside the utterance is not a handback
                Answer("aside",hold ? """{"display":"reply","text":"还在等你确认。"}""" :
                    """{"display":"screen_note","text":"这里先留空。"}""");
                if (scenario=="query-veto")
                {
                    await Receipt("aside","Rejected");
                    if (!control.Paused || control.CanResume || !answers.IsEmpty) return false;
                }
                else
                {
                    await wire.WaitUntil(()=>!answers.IsEmpty,ct);
                    if (!answers.TryDequeue(out var answer) || answer.OnScreen==hold || answer.Watching==hold || answer.PreferMargin==hold ||
                        answer.Text!=(hold ? "还在等你确认。" : "这里先留空。") || answer.Revision!=control.Revision) return false;
                    if (hold)
                    {
                        if (scenario=="query-chain")
                        {
                            wire.Begin("again");
                            Answer("again","""{"display":"screen_note","text":"这里先留空。"}""");
                            await wire.WaitUntil(()=>!answers.IsEmpty,ct);
                            if (answers.Single() is not { Watching:false,OnScreen:true } || !control.Paused) return false;
                        }
                        int frames=tracks.Video.Count;
                        await Task.Delay(600,ct);
                        if (!control.CanResume || polls!=before || tracks.Video.Count!=frames ||
                            !peer.Outgoing.IsEmpty || !control.Resume(control.Revision)) return false;
                    }
                    else
                    {
                        await wire.WaitUntil(()=>polls>=before+3 || !peer.Outgoing.IsEmpty,ct);
                        if (control.Paused || !peer.Outgoing.IsEmpty || writes!=0) return false;
                        if (scenario=="query-wait-chain")
                        {
                            // A follow-up spoken question supersedes only the previous
                            // question. Neither change during speech can hand over input.
                            wire.Begin("again");
                            await wire.WaitUntil(()=>control.Paused && !control.CanResume,ct);
                            before=polls;
                            Volatile.Write(ref screen,3);
                            Answer("again","""{"display":"reply","text":"还没看到数据。"}""");
                            await wire.WaitUntil(()=>!answers.IsEmpty,ct);
                            if (!answers.TryDequeue(out var followup) || !followup.Watching || followup.OnScreen || !followup.PreferMargin ||
                                followup.Revision<=answer.Revision || followup.Revision!=control.Revision ||
                                control.PendingInstruction(followup.Revision)!=null) return false;
                            await wire.WaitUntil(()=>polls>=before+3 || !peer.Outgoing.IsEmpty,ct);
                            if (control.Paused || !peer.Outgoing.IsEmpty || writes!=0) return false;
                        }
                        Volatile.Write(ref screen,scenario=="query-wait-chain" ? 4 : 3);
                    }
                    await Receipt(scenario is "query-chain" or "query-wait-chain" ? "again" : "aside",hold ? "Resumed" : "Changed",true);
                    Proposal(wire,"second",args:"""{"steps":[{"action":"await_user","value":"等你继续。"}]}""");
                    await wire.WaitUntil(()=>control.CanResume,ct);
                }
            }
            wire.Begin("end");
            Control("end",scenario=="hard-stop" ? """{"action":"stop"}""" : """{"action":"end_task"}""");
            if (scenario=="hard-stop")
            {
                await run.WaitAsync(ct);
                return voice.Stopped && wire.MicClosed && restores==0 && peer.Outgoing.IsEmpty;
            }
            if (pending)
            {
                await wire.WaitUntil(()=>control.Ending!=null,ct);
                if (!peer.Outgoing.IsEmpty || run.IsCompleted) return false;
                Proposal(wire,"initial",created:true,args:scenario=="end-terminal" ?
                    """{"steps":[{"action":"finish","value":"完成"}]}""" :
                    """{"steps":[{"action":"click","value":"编辑"}]}""");
            }
            if (write)
            {
                await wire.WaitUntil(()=>control.Ending!=null,ct);
                if (!control.Paused || control.CanResume || control.Resume(control.Revision) ||
                    !peer.Outgoing.IsEmpty || run.IsCompleted) return false;
                if (scenario=="end-veto") control.Pause();
                readback.TrySetResult(scenario=="end-unverified" ? Outcome.Unverified : Outcome.Done);
                if (scenario is "end-veto" or "end-unverified")
                {
                    await run.WaitAsync(ct);
                    return wire.MicClosed && restores==0 && peer.Outgoing.IsEmpty && writes==1;
                }
            }
            await Receipt("end","Stopped");
            var update=(await Next("session.update")).GetProperty("session");
            if (result?.Reason!=Stop.Cancelled || result?.Actions!=(write?1:0) || voice.Stopped || !voice.Active ||
                !JsonElement.DeepEquals(original.GetProperty("tools"),update.GetProperty("tools")) ||
                restores!=0 || listening!=0 || wire.MicClosed || tracks.Detaches!=0) return false;
            if (scenario=="end-bad-ack")
            {
                wire.Reply("""{"type":"session.updated","session":{"tools":[]}}""");
                await run.WaitAsync(ct);
                return wire.MicClosed && restores==0 && listening==0 && ordinary==0 && peer.Outgoing.IsEmpty;
            }
            wire.Reply(JsonSerializer.Serialize(new {type="session.updated",session=update}));
            await wire.WaitUntil(()=>!voice.Active && Volatile.Read(ref listening)>0,ct);
            if (listening!=1 || restores!=1) return false;
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitUntil(()=>tracks.Audio.Count==3,ct);
            wire.Begin("next");
            wire.End("next");
            Proposal(wire,"next");
            await Receipt("next","Done");
            return restores==1 && ordinary==1 && tracks.Detaches==0 && !wire.MicClosed && peer.Outgoing.IsEmpty;
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
