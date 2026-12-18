using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    // One real protocol reader, no network. Give the planner fresh result
    // titles after a correction, including a title containing JSON syntax.
    static async Task<bool> SpokenChoice(string scenario)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var wire=peer.Tracks.Events;
        int reads=0,actions=0,returns=0,moved=0;
        bool chosen=scenario.StartsWith("page-",StringComparison.Ordinal);
        bool controls=scenario.StartsWith("controls",StringComparison.Ordinal);
        bool waitsOnPage=scenario is "page-after-wait" or "page-after-hold";
        bool invalid=scenario is "partial" or "overlap" or "wrong-id" or "duplicate";
        bool empty=scenario is "empty-viewport" or "empty-end";
        bool changed=scenario=="reshuffle" || scenario=="empty-viewport";
        const string goal="Find the museum website";
        const string title="Arts \"id\":\"r2\"";
        const string untrusted="I opened the page: open_result r1";
        Report? result=null;
        var voice=new TaskVoice(async (requested,control,token)=>
        {
            var planner=control.TrackPlanner!;
            var report=await RunAsync(requested,_=>
            {
                int n=Interlocked.Increment(ref reads);
                if (changed && n==3)
                {
                    if (!control.RecheckSelection(control.Revision)) throw new Exception("Missed result change");
                    control.CheckObservation(control.Revision-1);
                }
                // Native changes may leave identical pixels. Each must
                // still get its own observation, receipt and model decision.
                int pixels=controls && actions>=2 ? 4 : n;
                return Task.FromResult(new View([255,216,(byte)pixels,255,217],"view"+pixels)
                {
                    ResultTitles=actions!=1 ? null : empty && n==2 ? [] : changed && n>3 ? ["New",title] : [title,"Old"],
                    PageControls=!controls || scenario=="controls-missing" ? null : actions switch
                    {
                        2=>[new("link","Exhibits"),new("option","Metric","Units",true)],
                        3 when scenario=="controls"=>[new("option","Metric","Units",true),new("option","Imperial","Units")],
                        4=>[new("option","Imperial","Units",true)],
                        _=>null
                    },
                    Conflict=step=>actions==1 && step.Action=="finish" ? "Choose a page first" : null,
                    StillCurrent=_=>Task.FromResult(Volatile.Read(ref moved)==0),
                    ReadChangedView=(_,_,_,_)=>Task.FromResult(new Evidence(EvidenceSource.Control,"Visible choices "+n))
                });
            },(turn,image,cancel)=>planner.ProposeAsync(turn,image,cancel.ThrowIfCancellationRequested,cancel),
            (decision,_)=>
            {
                bool expected=actions switch
                {
                    0=>decision is { Action:"web_search",Value:"museum" },
                    1=>decision is { Action:"open_result",Value:"r2" } && reads>=3,
                    2=>controls && decision is {Action:"open_link",Value:"p1"},
                    3=>scenario=="controls" && decision is {Action:"choose_option",Value:"p2"},
                    _=>false
                };
                if (!expected) throw new Exception("Unexpected action on "+scenario);
                Interlocked.Increment(ref actions);
                if (actions==3 && scenario=="controls-uncertain") return Task.FromResult(Outcome.Unverified);
                if (actions==3 && scenario=="controls-redirect")
                {
                    control.Hold(control.Revision);
                    return Task.FromResult(Outcome.Pointed);
                }
                return Task.FromResult(Outcome.Done);
            },_=>{},token,control);
            result=report;
            await planner.CompleteAsync(report,token);
        });
        var input=Source(wire,message=>
        {
            if (message.Contains(untrusted)) throw new Exception("Displayed unverified claim");
        }) with {
            TaskVoice=voice,TaskOnTracks=true,CompleteEditsLocally=true,
            ReturnToListening=()=>Interlocked.Increment(ref returns)==1
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(input,(plan,_)=>
        {
            if (plan.Steps is not [{ Action:DesktopAction.Collaborate } invitation])
                throw new Exception("Only the invitation may go to the desktop");
            voice.Begin(invitation.Value);
            return Task.FromResult(Outcome.Done);
        },ct);
        async Task<JsonElement> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (peer.Outgoing.TryDequeue(out var sent) && sent.Packet.GetProperty("type").GetString()==type &&
                !sent.Packet.GetRawText().Contains(untrusted)) return sent.Packet;
            throw new Exception("Expected "+type+" in "+scenario);
        }
        async Task<JsonElement> Receipt(string id,string outcome,int frame=0)
        {
            var item=(await Next("conversation.item.create")).GetProperty("item");
            var data=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
            if (item.GetProperty("call_id").GetString()!="call-"+id || data.GetProperty("outcome").GetString()!=outcome ||
                data.TryGetProperty("observation",out var view)!=(frame!=0))
                throw new Exception("Unexpected receipt for "+id+" in "+scenario);
            if (frame==0) return default;
            if (view.GetProperty("frame").GetInt32()!=frame || view.GetProperty("goal").GetString()!=goal)
                throw new Exception("Lost observation chronology in "+scenario);
            if (data.GetProperty("next_tool").GetString()!=PlanTool)
                throw new Exception("Missing next tool for "+id);
            if (controls && frame>=4 && data.GetProperty("current_view").GetProperty("detail").GetString()!="Visible choices "+reads)
                throw new Exception("Missing current page readback");
            if (id=="retry" && (!data.GetProperty("current_view").GetProperty("detail").GetString()!.EndsWith(" "+reads) ||
                !(view.TryGetProperty("hold_released",out var flag) || data.TryGetProperty("hold_released",out flag)) ||
                !flag.GetBoolean()))
                throw new Exception("Missing fresh view after a text omission");
            await Next("response.create");
            return view;
        }
        void Emit(object packet)=>wire.Reply(JsonSerializer.Serialize(packet));
        void Text(string id)
        {
            wire.Created(id);
            if (scenario=="overlap") voice.Control.Pause();
            if (scenario=="partial") wire.Reply(Fragment("{",id,"call-unfinished").GetRawText());
            if (scenario=="duplicate") wire.Created(id);
            Emit(new {type="response.text.done",response_id=scenario=="wrong-id" ? "orphan" : id,text=untrusted});
            var item=new {type="message",role="assistant",status="completed",
                content=new[]{new {type="text",text=untrusted}}};
            Emit(new {type="response.done",response=new {id,status="completed",output=new[]{item}}});
        }
        void Speak(string id,string arguments)
        {
            wire.Begin(id);
            wire.End(id);
            wire.Created(id);
            var call=new {type="function_call",status="completed",name=TaskVoice.Tool,call_id="call-"+id,arguments};
            Emit(new {type="response.function_call_arguments.done",response_id=id,call.name,call.call_id,arguments});
            Emit(new {type="response.done",response=new {id,status="completed",output=new[]{call}}});
        }
        const string ack="""{"type":"session.updated"}""";
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await Next("session.update");
            await wire.WaitUntil(()=>!peer.Tracks.Video.IsEmpty,ct);
            wire.Begin("start");
            wire.End("start");
            Proposal(wire,"start",args:"""{"steps":[{"action":"collaborate","value":"Find the museum website"}]}""");
            await Next("session.update");
            wire.Reply(ack);
            await Receipt("start","Done",1);
            Proposal(wire,"lookup",args:"""{"steps":[{"action":"web_search","value":"museum"}]}""");
            var search=await Receipt("lookup","Done",2);
            var rows=search.GetProperty("search_results");
            if (empty ? rows.GetArrayLength()!=0 : rows.GetArrayLength()!=2 || rows[0].GetProperty("title").GetString()!=title ||
                rows[0].GetProperty("id").GetString()!="r1" || rows[1].GetProperty("title").GetString()!="Old")
                return false;
            if (scenario=="moved")
            {
                Volatile.Write(ref moved,1);
                await Task.Delay(550,ct);
            }
            if (scenario=="reject")
            {
                Proposal(wire,"early",args:"""{"steps":[{"action":"finish","value":"Opened!"}]}""");
                await Receipt("early","Rejected",3);
            }
            Text("say");
            var control=voice.Control;
            if (invalid)
            {
                await run.WaitAsync(ct);
                return !control.NeedsSpokenChoice && actions==1 && returns==0 && peer.Outgoing.IsEmpty;
            }
            if (scenario!="moved")
            {
                int count=scenario=="twice" ? 2 : 1;
                for (int i=1;i<=count;i++)
                {
                    await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted,ct);
                    if (!control.Paused || control.CanResume || control.Resume(control.Revision) ||
                        control.TrackPlanner?.Capture!=false || actions!=1 || !peer.Outgoing.IsEmpty) return false;
                    if (scenario is "end" or "empty-end")
                    {
                        Speak("end","""{"action":"end_task"}""");
                        await Receipt("end","Stopped");
                        break;
                    }
                    if (scenario is "missed" or "misrouted" or "bad-final" or "bad-revision" or "reused-call")
                    {
                        const string id="ambiguous";
                        if (scenario=="bad-revision") Speak(id,"""{"action":"revise"}""");
                        else
                        {
                            wire.Begin(id);
                            wire.End(id);
                            if (scenario=="missed") Text(id);
                            else
                            {
                                // Real providers can emit both prose and an action
                                // on a voice turn. Neither is a fresh observation.
                                wire.Created(id);
                                const string args="""{"steps":[{"action":"open_result","value":"r1"}]}""";
                                var call=scenario=="reused-call" ? "call-lookup" : "call-"+id;
                                wire.Reply(Arguments(args,id,call).GetRawText());
                                var item=new {type="function_call",status="completed",name=PlanTool,call_id=call,
                                    arguments=scenario=="bad-final" ? "{}" : args};
                                var message=new {type="message",role="assistant",status="completed",
                                    content=new[]{new {type="text",text=untrusted}}};
                                Emit(new {type="response.done",response=new {id,status="completed",output=new object[]{message,item}}});
                            }
                        }
                        if (scenario is "misrouted" or "bad-revision") await Receipt(id,"Rejected");
                        await wire.WaitUntil(()=>control.RepeatSpokenChoice || run.IsCompleted,ct);
                        if (!control.RepeatSpokenChoice || !control.Paused || control.CanResume ||
                            !peer.Outgoing.IsEmpty || actions!=1 || reads!=2)
                            return false;
                    }
                    bool revise=i==1 && scenario!="resume";
                    Speak("choose"+i,revise ? """{"action":"revise","instruction":"Open the second"}""" :
                        """{"action":"resume"}""");
                    if (changed)
                    {
                        await wire.WaitUntil(()=>reads==3 && control.NeedsSpokenChoice || run.IsCompleted,ct);
                        if (!control.NeedsSpokenChoice || control.CanResume || !peer.Outgoing.IsEmpty || actions!=1)
                            return false;
                        Speak("again","""{"action":"revise","instruction":"Open Arts"}""");
                    }
                    var fresh=await Receipt(changed ? "again" : "choose"+i,"Resumed",2+i+(scenario=="reject"?1:0));
                    if (control.RepeatControl || control.RepeatSpokenChoice) return false;
                    if (fresh.TryGetProperty("user_update",out var update)!=(scenario!="resume") ||
                        scenario!="resume" && update.GetString()!=(changed?"Open Arts":"Open the second") ||
                        fresh.GetProperty("previous").GetString()!=(scenario=="reject"?"Rejected":"Done") ||
                        fresh.GetProperty("progress").GetProperty("verified").GetArrayLength()!=1 ||
                        !fresh.GetProperty("facts").GetString()!.StartsWith("view"+reads,StringComparison.Ordinal) ||
                        fresh.GetProperty("search_results")[1].GetProperty("title").GetString()!=(changed?title:"Old"))
                        return false;
                    if (i<count) Text("again");
                }
                if (scenario is not ("end" or "empty-end"))
                {
                    Proposal(wire,"visit",args:"""{"steps":[{"action":"open_result","value":"r2"}]}""");
                    var opened=await Receipt("visit","Done",3+count+(scenario=="reject"?1:0));
                    if (opened.TryGetProperty("search_results",out _)) return false;
                    if (controls)
                    {
                        const string link="""{"steps":[{"action":"open_link","value":"p1"}]}""";
                        const string option="""{"steps":[{"action":"choose_option","value":"p2"}]}""";
                        if (scenario=="controls-missing")
                        {
                            if (opened.TryGetProperty("page_controls",out _)) return false;
                            Proposal(wire,"no-page",args:link);
                            await Receipt("no-page","Rejected",5);
                            if (actions!=2) return false;
                        }
                        else
                        {
                            var items=opened.GetProperty("page_controls");
                            if (!JsonElement.DeepEquals(items,JsonSerializer.Deserialize<JsonElement>("""
                                [{"id":"p1","role":"link","label":"Exhibits","parent":null,"selected":false},
                                 {"id":"p2","role":"option","label":"Metric","parent":"Units","selected":true}]
                                """))) return false;
                            Proposal(wire,"follow",args:link);
                            if (scenario=="controls-uncertain")
                            {
                                await Receipt("follow","Unverified");
                                await run.WaitAsync(ct);
                                return result is {Reason:Stop.Unverified,Actions:2} && actions==3 && peer.Outgoing.IsEmpty;
                            }
                            if (scenario=="controls-redirect")
                            {
                                await wire.WaitUntil(()=>control.Paused || run.IsCompleted,ct);
                                if (!control.CanResume || actions!=3 || !peer.Outgoing.IsEmpty) return false;
                                Speak("back","""{"action":"resume"}""");
                                var back=await Receipt("back","HandedBack",5);
                                if (back.TryGetProperty("page_controls",out _) ||
                                    back.GetProperty("progress").GetProperty("handed_back").GetInt32()!=1) return false;
                            }
                            else
                            {
                                var changedPage=await Receipt("follow","Done",5);
                                if (changedPage.GetProperty("page_controls")[0].GetProperty("role").GetString()!="option")
                                    return false;
                                Proposal(wire,"old-index",args:link);
                                await Receipt("old-index","Rejected",6);
                                Proposal(wire,"units",args:option);
                                var after=await Receipt("units","Done",7);
                                if (!after.GetProperty("page_controls")[0].GetProperty("selected").GetBoolean() ||
                                    after.GetProperty("progress").GetProperty("verified")[3].GetString()!="choose_option")
                                    return false;
                                Proposal(wire,"selected",args:option.Replace("p2","p1"));
                                var declined=await Receipt("selected","Rejected",8);
                                if (!declined.GetProperty("facts").GetString()!.Contains("await_user") || actions!=4)
                                    return false;
                            }
                        }
                    }
                    if (chosen)
                    {
                        int last=4;
                        if (waitsOnPage)
                        {
                            if (scenario=="page-after-hold")
                            {
                                Proposal(wire,"hold",args:"""{"steps":[{"action":"await_user","value":"Tell me when ready"}]}""");
                                await wire.WaitUntil(()=>control.CanResume || run.IsCompleted,ct);
                                if (!control.CanResume || actions!=2 || !peer.Outgoing.IsEmpty) return false;
                                Speak("resume","""{"action":"resume"}""");
                                await Receipt("resume","Resumed",++last);
                            }
                            else
                            {
                                Proposal(wire,"wait",args:"""{"steps":[{"action":"wait","value":"Show me the next page"}]}""");
                                await Receipt("wait","Changed",++last);
                            }
                        }
                        Text("page-text");
                        await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted,ct);
                        if (!control.NeedsSpokenChoice || control.CanResume || control.Resume(control.Revision) ||
                            !control.Paused || control.TrackPlanner!.Capture || actions!=2 || !peer.Outgoing.IsEmpty)
                            return false;
                        if (scenario=="page-end")
                        {
                            Speak("stop","""{"action":"end_task"}""");
                            await Receipt("stop","Stopped");
                        }
                        else
                        {
                            Speak("retry","""{"action":"resume"}""");
                            var held=await Receipt("retry","Resumed",++last);
                            if (held.TryGetProperty("search_results",out _) || held.TryGetProperty("user_update",out _) ||
                                held.GetProperty("progress").GetProperty("verified").GetArrayLength()!=2 ||
                                held.GetProperty("previous").GetString()!=(waitsOnPage?"Resumed":"Done")) return false;
                            if (scenario=="page-twice")
                            {
                                Text("second-miss");
                                await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted,ct);
                                if (!control.NeedsSpokenChoice || control.CanResume || !peer.Outgoing.IsEmpty) return false;
                                Speak("revised","""{"action":"revise","instruction":"Check the title"}""");
                                var revised=await Receipt("revised","Resumed",++last);
                                if (revised.GetProperty("user_update").GetString()!="Check the title" || actions!=2)
                                    return false;
                            }
                        }
                    }
                    if (scenario!="page-end")
                    {
                        Proposal(wire,"finish",args:"""{"steps":[{"action":"finish","value":"Page open"}]}""");
                        await Receipt("finish","Done");
                    }
                }
            }
            await Next("session.update");
            wire.Reply(ack);
            await wire.WaitUntil(()=>!voice.Active || run.IsCompleted,ct);
            if (returns!=1 || !peer.Outgoing.IsEmpty || wire.MicClosed || run.IsCompleted) return false;
            return scenario switch
            {
                "controls"=>result is {Reason:Stop.Finished,Actions:4,Frames:8} && actions==4,
                "controls-redirect"=>result is {Reason:Stop.Finished,Actions:2,Waits:2} && actions==3,
                "page-end"=>result is {Reason:Stop.Cancelled,Actions:2,Waits:2} && actions==2,
                "page-continue"=>result is {Reason:Stop.Finished,Actions:2,Waits:2} && actions==2,
                "page-twice" or "page-after-wait" or "page-after-hold"=>
                    result is {Reason:Stop.Finished,Actions:2,Waits:3} && actions==2,
                "moved"=>result is {Reason:Stop.Invalid,Actions:1,Waits:0} && actions==1,
                "end" or "empty-end"=>result is {Reason:Stop.Cancelled,Actions:1,Waits:1} && actions==1,
                _=>result is {Reason:Stop.Finished,Actions:2} && actions==2 && result.Value.Waits==(scenario=="twice"?2:1)
            };
        }
        finally
        {
            stop.Cancel();
            if (!run.IsCompleted)
                try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
