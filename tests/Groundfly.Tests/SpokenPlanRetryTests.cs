using System.Diagnostics;
using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    internal static async Task SpokenPlanRetryChecks(Action<bool,string> check)
    {
        // Separate in-memory RTC peers. No socket, credentials or desktop.
        foreach (var group in new[] {
            new[]{"resume","revise","twice","off"},
            new[]{"manual","search","no-monitor","no-frame"},
            new[]{"partial","mixed","orphan","mismatch"},
            new[]{"moved","aba","expired","speech"},
            new[]{"moved-after","reused","overlap","changed-call"},
            new[]{"quota","revoked","window","incomplete"},
            new[]{"once","tainted","cancelled","frame-after"},
            new[]{"dispatched","unverified","pending-dispatch","no-evidence"},
            new[]{"malformed","audio","extra-part","error-final"},
            new[]{"page-controls","page-empty"},
        })
        {
            var results=await Task.WhenAll(group.Select(SpokenPlanRetry));
            for (int i=0;i<group.Length;i++)
                check(results[i],"one RTC continuation after an explicit spoken handback: "+group[i]);
        }
    }

    static async Task<bool> SpokenPlanRetry(string scenario)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var wire=peer.Tracks.Events;
        int expired=0,moved=0,reads=0,edits=0,frames=0,revoked=0,window=4;
        var timeline=new ScreenTimeline(()=>Stopwatch.GetTimestamp()+Volatile.Read(ref expired)*Stopwatch.Frequency*5);
        const string goal="Review the title when I tell you to continue";
        const string prose="I already typed it. type fake";
        const string edit="""{"steps":[{"action":"type","value":"fresh"}]}""";
        const string click="""{"steps":[{"action":"click","value":"a visible point","x":400,"y":300}]}""";
        bool inputFirst=scenario is "dispatched" or "unverified" or "pending-dispatch";
        Report? report=null;
        var voice=new TaskVoice(async (requested,control,token)=>
        {
            var planner=control.TrackPlanner!;
            planner.RetrySpokenPlan=scenario!="off";
            report=await RunAsync(requested,_=>
            {
                Interlocked.Increment(ref frames);
                return Task.FromResult(new View([255,216,(byte)Volatile.Read(ref edits),255,217],"Visible editor",true)
                {
                    ResultTitles=scenario=="search" ? [] : null,
                    PageControls=scenario=="page-controls" ? [new("link","Museum hours")] : scenario=="page-empty" ? [] : null,
                    Conflict=scenario is "page-controls" or "page-empty" ? _=>null : null,
                    StillCurrent=scenario=="no-monitor" ? null : _=>Task.FromResult(Volatile.Read(ref moved)==0),
                    ReadChangedView=scenario=="no-evidence" ? null : (_,_,current,_)=>
                    {
                        current();
                        Interlocked.Increment(ref reads);
                        return Task.FromResult(new Evidence(EvidenceSource.Control,"Blank title"));
                    }
                });
            },(turn,jpeg,cancel)=>planner.ProposeAsync(turn,jpeg,cancel.ThrowIfCancellationRequested,cancel),
            (step,_)=>
            {
                if (Interlocked.Increment(ref edits)!=1) throw new Exception("Repeated input");
                if (inputFirst && step is { Action:"click",Command.Point:not null })
                    return Task.FromResult(scenario=="unverified" ? Outcome.Unverified : Outcome.Dispatched);
                if (inputFirst || step.Action!="type" || step.Value!="fresh")
                    throw new Exception("Unexpected input");
                return Task.FromResult(Outcome.Done);
            },step=>
            {
                if (step.Value.Contains(prose)) throw new Exception("Prose escaped to the display");
            },token,control);
            await planner.CompleteAsync(report.Value,token);
        });
        var input=Source(wire,message=>
        {
            if (message.Contains(prose)) throw new Exception("Prose escaped to the microphone");
        }) with {
            TaskVoice=voice,TaskOnTracks=true,CompleteEditsLocally=true,
            CanShare=()=>Volatile.Read(ref revoked)==0,
            ScreenRevision=()=>Volatile.Read(ref window),Timeline=scenario=="no-frame" ? null : timeline
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(input,(plan,_)=>
        {
            if (plan.Steps is not [{Action:DesktopAction.Collaborate} invite])
                throw new Exception("Unexpected desktop request");
            voice.Begin(invite.Value);
            return Task.FromResult(Outcome.Done);
        },ct);
        var ids=new HashSet<string>();
        async Task<JsonElement> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (!peer.Outgoing.TryDequeue(out var sent) || sent.Packet.GetProperty("type").GetString()!=type ||
                sent.Packet.GetRawText().Contains(prose) || !ids.Add(sent.Packet.GetProperty("event_id").GetString()!))
            {
                if (run.IsCompleted) await run;
                throw new Exception("Expected a fresh "+type+" for "+scenario);
            }
            return sent.Packet;
        }
        async Task Create()
        {
            if ((await Next("response.create")).EnumerateObject().Count()!=2)
                throw new Exception("Unexpected input in response.create");
        }
        async Task Receipt(string id,string outcome,int frame=0)
        {
            var item=(await Next("conversation.item.create")).GetProperty("item");
            var data=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
            if (item.GetProperty("call_id").GetString()!="call-"+id || data.GetProperty("outcome").GetString()!=outcome ||
                item.GetProperty("type").GetString()!="function_call_output")
                throw new Exception("Unexpected receipt "+id+" for "+scenario);
            if (frame==0) return;
            var view=data.GetProperty("observation");
            if (view.GetProperty("frame").GetInt32()!=frame || outcome=="Resumed" &&
                (scenario=="no-evidence" ? data.TryGetProperty("current_view",out _) :
                    data.GetProperty("current_view").GetProperty("detail").GetString()!="Blank title"))
                throw new Exception("Wrong observation");
            await Create();
        }
        void Emit(object packet)=>wire.Reply(JsonSerializer.Serialize(packet));
        void Candidate(string id)
        {
            // The strict trial requires even the intermediate item ID to
            // match the one returned by response.done.
            var item=new {id="i",type="function_call",status="completed",name=PlanTool,call_id="call-"+id,arguments=edit};
            wire.Reply(Arguments(edit,id,item.call_id,item.id).GetRawText());
            Emit(new {type="response.done",response=new {id,status="completed",output=new[]{item}}});
        }
        void Handback(string id)
        {
            wire.Begin(id);
            wire.End(id);
            wire.Created(id);
            var arguments=scenario=="revise" ? """{"action":"revise","instruction":"Use fresh"}""" : """{"action":"resume"}""";
            var item=new {type="function_call",status="completed",name=TaskVoice.Tool,call_id="call-"+id,arguments};
            Emit(new {type="response.function_call_arguments.done",response_id=id,item.name,item.call_id,arguments});
            Emit(new {type="response.done",response=new {id,status="completed",output=new[]{item}}});
        }
        void Text(string id)
        {
            wire.Created(id);
            var item=new {id="reply",type="message",role="assistant",status="completed",
                content=new[] {new {type="text",text=prose}}};
            if (scenario is "resume" or "tainted")
                Emit(new {type="response.output_item.added",response_id=id,output_index=0,
                    item=new {id="reply",role="assistant",type="message",status="in_progress",content=Array.Empty<object>()}});
            if (scenario=="partial") wire.Reply(Fragment("{",id,"bad").GetRawText());
            if (scenario=="malformed")
                Emit(new {type="response.text.delta",response_id=id,call_id="other",item_id="reply",delta=""});
            if (scenario=="audio") Emit(new {type="response.audio.done",response_id=id,item_id="reply"});
            if (scenario is "resume" or "extra-part")
                Emit(new {type="response.content_part.added",response_id=id,item_id="reply",
                    content_index=0,part=new { type="text",text="" }});
            Emit(new {type="response.text.delta",response_id=id,item_id="reply",delta=prose});
            Emit(new {type="response.text.done",response_id=scenario=="orphan" ? "other" : id,
                item_id=scenario=="mismatch" ? "different" : "reply",text=prose});
            if (scenario is "resume" or "extra-part")
                Emit(new {type="response.content_part.done",response_id=id,item_id="reply",
                    content_index=scenario=="extra-part" ? 1 : 0,part=new { type="text",text=prose }});
            if (scenario is "resume" or "tainted")
                Emit(new {type="response.output_item.done",response_id=id,output_index=0,
                    item=new {item.id,item.type,item.status,item.role,
                        content=new[]{new {type="text",text=scenario=="tainted" ? "different" : prose}}}});
            object[] output=scenario=="mixed" ? [item,item] : [item];
            string status=scenario is "incomplete" or "cancelled" ? scenario : "completed";
            if (scenario=="error-final")
                Emit(new {type="response.done",response=new {id,status,output,error=new {code="quota"}}});
            else Emit(new {type="response.done",response=new {id,status,output}});
        }
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await Next("session.update");
            await wire.WaitUntil(()=>!peer.Tracks.Video.IsEmpty,ct);
            wire.Begin("invite");
            wire.End("invite");
            Proposal(wire,"invite",args:JsonSerializer.Serialize(new {steps=new[]{new {action="collaborate",value=goal}}}));
            await Next("session.update");
            wire.Reply("""{"type":"session.updated"}""");
            await Receipt("invite","Done",1);
            if (inputFirst)
            {
                Proposal(wire,"point",args:click);
                if (scenario=="unverified")
                {
                    await Receipt("point","Unverified");
                    await run;
                    return report is { Reason:Stop.Unverified } && peer.Outgoing.IsEmpty && edits==1 && reads==0;
                }
                await Receipt("point","Dispatched",2);
                if (scenario=="dispatched")
                {
                    Text("first");
                    await run;
                    return report is { Reason:Stop.Invalid } && peer.Outgoing.IsEmpty && edits==1 && reads==1;
                }
            }
            Proposal(wire,"hold",args:"""{"steps":[{"action":"await_user","value":"Tell me when ready"}]}""");
            var control=voice.Control;
            await wire.WaitUntil(()=>control.CanResume,ct);
            if (scenario=="manual")
            {
                if (!control.Resume(control.Revision)) return false;
            }
            else Handback("go");
            await Receipt(scenario=="manual" ? "hold" : "go","Resumed",inputFirst ? 3 : 2);
            if (scenario is "changed-call" or "twice" or "resume" or "revise" or
                "moved-after" or "reused" or "overlap" or "frame-after" or "once")
            {
                Text("first");
                await Create();
                if (reads!=1 || edits!=0 || frames!=2 || !peer.Outgoing.IsEmpty) return false;
                if (scenario is "resume" or "revise")
                {
                    wire.Created("fresh");
                    Candidate("fresh");
                    await Receipt("fresh","Done",3);
                    Proposal(wire,"finish",args:"""{"steps":[{"action":"finish","value":"Done"}]}""");
                    await Receipt("finish","Done");
                    await run;
                    return report is { Reason:Stop.Finished,Actions:1,Frames:3,Waits:1 } &&
                        edits==1 && reads==1 && peer.Outgoing.IsEmpty;
                }
                if (scenario=="twice")
                {
                    Text("again");
                    await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted,ct);
                    if (run.IsCompleted || !control.Paused || control.CanResume || control.TrackPlanner!.Capture ||
                        wire.MicClosed || !peer.Outgoing.IsEmpty || frames!=2) return false;
                    Handback("go2");
                    await Receipt("go2","Resumed",3);
                    Text("last");
                    await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted,ct);
                    return control.NeedsSpokenChoice && !run.IsCompleted && !wire.MicClosed &&
                        reads==2 && edits==0 && frames==3 && peer.Outgoing.IsEmpty;
                }
                if (scenario=="once")
                {
                    wire.Created("hold2");
                    const string args="""{"steps":[{"action":"await_user","value":"Choose a title"}]}""";
                    var call=new {id="choice",type="function_call",status="completed",name=PlanTool,
                        call_id="call-hold2",arguments=args};
                    wire.Reply(Arguments(args,"hold2",call.call_id,call.id).GetRawText());
                    Emit(new {type="response.done",response=new {id="hold2",status="completed",output=new[]{call}}});
                    await wire.WaitUntil(()=>control.CanResume || run.IsCompleted,ct);
                    if (!control.CanResume) return false;
                    Handback("go2");
                    await Receipt("go2","Resumed",3);
                    Text("last");
                    await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted || !peer.Outgoing.IsEmpty,ct);
                    return control.NeedsSpokenChoice && !run.IsCompleted && !wire.MicClosed &&
                        reads==2 && edits==0 && frames==3 && peer.Outgoing.IsEmpty;
                }
                if (scenario=="frame-after") timeline.Observe(4,Stopwatch.GetTimestamp(),[7,8]);
                if (scenario=="moved-after") Volatile.Write(ref moved,1);
                if (scenario=="reused") wire.Created("first");
                wire.Created("candidate");
                if (scenario=="overlap") wire.Begin("interrupt");
                if (scenario=="changed-call") wire.Reply(Fragment("{","candidate","old").GetRawText());
                Candidate("candidate");
            }
            else
            {
                if (scenario=="quota")
                {
                    Emit(new {type="error",error=new {code="insufficient_quota"}});
                    try { await run; return false; }
                    catch (InvalidDataException ex) when (ex.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit)
                    { return peer.Outgoing.IsEmpty && edits==0 && wire.MicClosed; }
                }
                if (scenario=="window") Volatile.Write(ref window,5);
                if (scenario=="revoked") Volatile.Write(ref revoked,1);
                if (scenario=="speech") wire.Begin("interrupt");
                if (scenario=="moved") Volatile.Write(ref moved,1);
                if (scenario=="expired") Volatile.Write(ref expired,1);
                if (scenario=="aba")
                {
                    timeline.Observe(4,Stopwatch.GetTimestamp(),[1,2,3]);
                    timeline.Observe(4,Stopwatch.GetTimestamp(),[255,216,255,217]);
                }
                Text("first");
            }
            await wire.WaitUntil(()=>control.NeedsSpokenChoice || run.IsCompleted || !peer.Outgoing.IsEmpty,ct);
            if (run.IsCompleted)
            {
                try { await run; }
                catch (InvalidDataException) when (scenario is "overlap" or "moved-after" or "reused" or "frame-after") { }
                catch (InvalidOperationException) when (scenario=="revoked") { }
            }
            return peer.Outgoing.IsEmpty && edits==(inputFirst ? 1 : 0) && frames==(inputFirst ? 3 : 2) &&
                reads==(scenario=="no-evidence" ? 0 : inputFirst ? 2 : 1) &&
                (run.IsCompleted || control.Paused && !wire.MicClosed);
        }
        finally
        {
            stop.Cancel();
            if (!run.IsCompleted)
                try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
