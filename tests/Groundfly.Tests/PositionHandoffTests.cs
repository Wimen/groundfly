using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    // A position hold has no tool of its own. Only a new spoken control
    // may replace the withheld call ID. Never replay the attempted input.
    static async Task PositionOnTracks(Action<bool,string> check)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(13));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var tracks=peer.Tracks;
        var wire=tracks.Events;
        int reads=0,inputs=0,restored=0;
        Report? result=null;
        var voice=new TaskVoice(async (goal,control,token)=>
        {
            var planner=control.TrackPlanner!;
            var report=await RunAsync(goal,_=>
            {
                int n=Interlocked.Increment(ref reads);
                return Task.FromResult(new View([255,216,(byte)n,255,217],"surface"+n)
                {
                    ParticipantAfterDispatch=n==2 ? 1 : null,
                    Conflict=step=>n>1 && step.Action=="click" ? "已有图形" : null,
                    StillCurrent=_=>Task.FromResult(true),
                    ReadChangedView=(_,_,_,_)=>Task.FromResult(new Evidence(EvidenceSource.Video,"image"+n))
                });
            },(turn,image,cancel)=>planner.ProposeAsync(turn,image,cancel.ThrowIfCancellationRequested,cancel),
            (step,_)=>
            {
                if (step.Action!="click" || Interlocked.Increment(ref inputs)!=1)
                    throw new Exception("Unexpected click replay");
                return Task.FromResult(Outcome.Dispatched);
            },_=>{},token,control);
            result=report;
            await planner.CompleteAsync(report,token);
        });
        var input=Source(wire,_=>{}) with {
            TaskVoice=voice,TaskOnTracks=true,CompleteEditsLocally=true,
            ReturnToListening=()=>Interlocked.Increment(ref restored)==1
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(input,(plan,_)=>
        {
            if (plan.Steps is not [{ Action:DesktopAction.Collaborate } start])
                throw new Exception("Unexpected desktop action");
            voice.Begin(start.Value);
            return Task.FromResult(Outcome.Done);
        },ct);
        async Task<JsonElement> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (peer.Outgoing.TryDequeue(out var sent) && sent.Packet.GetProperty("type").GetString()==type)
                return sent.Packet;
            if (run.IsCompleted) await run;
            throw new Exception("Expected "+type+" during position handback");
        }
        async Task Receipt(string id,string outcome,int frame=0)
        {
            var item=(await Next("conversation.item.create")).GetProperty("item");
            var data=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
            if (item.GetProperty("call_id").GetString()!="call-"+id ||
                data.GetProperty("outcome").GetString()!=outcome ||
                data.TryGetProperty("observation",out var view)!=(frame!=0))
                throw new Exception("Wrong receipt for "+id);
            if (frame==0) return;
            if (view.GetProperty("frame").GetInt32()!=frame || frame>1 &&
                data.GetProperty("current_view").GetProperty("detail").GetString()!="image"+frame)
                throw new Exception("Observation did not follow the actual dispatch");
            if (frame==5)
                check(view.GetProperty("previous").GetString()=="Rejected" &&
                    view.GetProperty("progress").GetProperty("visual_inputs").GetInt32()==1 &&
                    !view.TryGetProperty("hold_released",out _) && !view.GetRawText().Contains("Blue dot"),
                    "spoken handback owns the next frame while the rejected gesture stays rejected");
            await Next("response.create");
        }
        const string ack="""{"type":"session.updated"}""";
        const string click="""{"steps":[{"action":"click","value":"Blue dot","x":454,"y":378}]}""";
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            await Next("session.update");
            await wire.WaitUntil(()=>!tracks.Video.IsEmpty,ct);
            wire.Begin("start");
            wire.End("start");
            Proposal(wire,"start",args:"""{"steps":[{"action":"collaborate","value":"Take turns marking the diagram"}]}""");
            await Next("session.update");
            wire.Reply(ack);
            await Receipt("start","Done",1);
            Proposal(wire,"first",args:click);
            await Receipt("first","Dispatched",2);
            Proposal(wire,"repeat1",args:click);
            await Receipt("repeat1","Rejected",3);
            Proposal(wire,"repeat2",args:click);
            await Receipt("repeat2","Rejected",4);
            Proposal(wire,"repeat3",args:click);
            await wire.WaitUntil(()=>voice.Control.NeedsPositionHelp || run.IsCompleted,ct);
            int count=tracks.Video.Count;
            wire.Pcm.Writer.TryWrite(Quiet);
            await wire.WaitUntil(()=>tracks.Audio.Count==2,ct);
            await Task.Delay(620,ct);
            check(voice.Control.Paused && voice.Control.CanResume && !wire.MicClosed &&
                reads==4 && count==tracks.Video.Count && peer.Outgoing.IsEmpty && inputs==1,
                "three withheld position attempts pause video and observation while preserving microphone input");
            wire.Begin("go");
            wire.End("go");
            wire.Created("go");
            var call=new { type="function_call",status="completed",name=TaskVoice.Tool,call_id="call-go",
                arguments="""{"action":"resume"}""" };
            wire.Reply(JsonSerializer.Serialize(new {type="response.function_call_arguments.done",response_id="go",
                call.name,call.call_id,call.arguments}));
            wire.Reply(JsonSerializer.Serialize(new {type="response.done",
                response=new {id="go",status="completed",output=new[]{call}}}));
            await Receipt("go","Resumed",5);
            Proposal(wire,"finish",args:"""{"steps":[{"action":"finish","value":"Done"}]}""");
            await Receipt("finish","Done");
            await Next("session.update");
            wire.Reply(ack);
            await wire.WaitUntil(()=>!voice.Active || run.IsCompleted,ct);
            check(result==new Report(Stop.Finished,5,0,1) && inputs==1 && reads==5 && restored==1 &&
                peer.Outgoing.IsEmpty && !wire.MicClosed && !run.IsCompleted && tracks.Video.Count>count,
                "voice resumes a stalled visual task on the original peer without duplicate input");
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
