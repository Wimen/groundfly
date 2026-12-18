using Groundfly.Core;
using System.Text.Json;
using System.Threading.Channels;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    static async Task TaskReturnChecks(Action<bool,string> check)
    {
        var window=new ListeningWindow(10);
        check(window.AfterTask(180_010)==TimeSpan.FromSeconds(60) &&
            window.AfterTask(299_010)==TimeSpan.FromSeconds(1) &&
            window.AfterTask(300_010)==TimeSpan.Zero && !window.CanReturn(300_011),
            "task time can outlast an idle period without extending the five-minute listening ceiling");
        var expired=new ListeningWindow(0);
        check(expired.OnSpeech(60_000)==TimeSpan.Zero && expired.AfterTask(60_001)==TimeSpan.Zero,
            "a task cannot revive an already expired listening session");

        using (var stop=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var peer=new TaskPeer();
            var wire=peer.Tracks.Events;
            var voice=new TaskVoice((_,_,_)=>Task.CompletedTask);
            using var media=new LiveMedia(peer,Source(wire,_=>{}) with
            {
                TaskVoice=voice,
                CaptureUtteranceStart=()=>()=>throw new Exception("Desktop origin leaked into task control")
            });
            var listen=media.ListenAsync(stop.Token);
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await media.NextOnset(stop.Token);
            voice.Begin("Review the title");
            var onset=media.TakeStart(null);
            check(onset is {Skipped:true,Apply:null} && voice.Control.Paused && voice.Control.Revision==1 &&
                voice.Apply("""{"action":"resume"}""")=="ignored",
                "a pre-task desktop onset freezes the new task without granting a voice resume");
            stop.Cancel();
            try { await listen; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        string[] cases=["again","split","decline","missing","blocked","orphan","changed","speech","local","skip","wrong","timeout"];
        var results=await Task.WhenAll(cases.Select(ReturnOnTracks));
        for (int i=0;i<cases.Length;i++) check(results[i],"same-peer return to desktop listening: "+cases[i]);
        await InterruptedInvitation(false,check);
        await InterruptedInvitation(true,check);
    }

    static async Task InterruptedInvitation(bool local,Action<bool,string> check)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var wire=peer.Tracks.Events;
        var voice=new TaskVoice((_,_,_)=>throw new Exception("Interrupted task started"));
        var capture=Source(wire,_=>{}) with { TaskOnTracks=true,TaskVoice=voice,CompleteEditsLocally=true };
        var run=new QwenTurn(peer).ConverseDesktopAsync(capture,async (plan,token)=>
        {
            voice.Begin(plan.Steps[0].Value);
            // The host has approved. Delay delivery of that successful result
            // until the event reader sees an interruption on the other lane.
            try { await Task.Delay(Timeout.Infinite,token); } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            return Outcome.Done;
        },ct);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitUntil(()=>!peer.Tracks.Video.IsEmpty,ct);
        wire.Begin("invite");
        wire.End("invite");
        Proposal(wire,"invite",args:"""{"steps":[{"action":"collaborate","value":"Review the title"}]}""");
        await wire.WaitUntil(()=>voice.Active,ct);
        if (local) { wire.Pcm.Writer.TryWrite(Sound); wire.Pcm.Writer.TryWrite(Sound); }
        else wire.Begin("interrupt");
        await run.WaitAsync(ct);
        var item=peer.Outgoing.Last().Packet.GetProperty("item");
        var output=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
        check(peer.Outgoing.Count==2 && item.GetProperty("call_id").GetString()=="call-invite" &&
            output.GetProperty("outcome").GetString()=="Stopped" && peer.Tracks.Detaches==1 && wire.MicClosed,
            "an accepted invitation crossing a "+(local?"local onset":"server start")+" cannot strand live audio");
    }

    static async Task<bool> ReturnOnTracks(string scenario)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=stop.Token;
        var peer=new TaskPeer(playback:true);
        var tracks=peer.Tracks;
        var wire=tracks.Events;
        var skip=Channel.CreateBounded<bool>(1);
        int invites=0, windows=0, callbacks=0, ordinary=0;
        TaskIntervention? previous=null;
        Action? late=null;
        TaskVoice? voice=null;
        voice=new TaskVoice(async (goal,control,token)=>
        {
            if (ReferenceEquals(previous,control)) throw new Exception("Task control reused");
            previous=control;
            if (scenario=="again")
            {
                if (invites==1) late=voice!.Capture();
                else
                {
                    control.Pause();
                    late!();
                    if (voice!.Apply("""{"action":"resume"}""")!="ignored") throw new Exception("Retired onset resumed the new task");
                }
                if (!control.Resume(control.Revision)) throw new Exception("Lost hold");
            }
            var planner=control.TrackPlanner!;
            var report=await RunAsync(goal,_=>Task.FromResult(new View([255,216,1,255,217],"visible",true)),
                (turn,image,cancel)=>planner.ProposeAsync(turn,image,()=>cancel.ThrowIfCancellationRequested(),cancel),
                (_,_)=>throw new Exception("Unexpected task write"),_=>{},token,control);
            if (scenario!="missing") await planner.CompleteAsync(report,token);
        });
        var capture=Source(wire,_=>{}) with
        {
            TaskOnTracks=true, TaskVoice=voice, CompleteEditsLocally=true, ListeningWindow=_=>windows++,
            NextSkip=token=>skip.Reader.ReadAsync(token).AsTask(),
            ReturnToListening=()=>
            {
                if (!voice.Active || windows!=3*invites-1 || ++callbacks!=invites)
                    throw new Exception("Return did not precede the new listening window");
                return scenario!="decline";
            }
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(capture,(plan,_)=>
        {
            if (plan.Steps is [{Action:DesktopAction.Collaborate} invite])
            {
                invites++;
                voice.Begin(invite.Value);
            }
            else ordinary++;
            return Task.FromResult(Outcome.Done);
        },ct);
        async Task<JsonElement> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (!peer.Outgoing.TryDequeue(out var sent) || sent.Packet.GetProperty("type").GetString()!=type)
                throw new Exception("Missing "+type+" in "+scenario);
            return sent.Packet;
        }
        const string ack="""{"type":"session.updated"}""";
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            var initial=(await Next("session.update")).GetProperty("session");
            await wire.WaitUntil(()=>!tracks.Video.IsEmpty && !tracks.Audio.IsEmpty,ct);
            for (int i=1;i<=(scenario=="again"?2:1);i++)
            {
                if (i==1) wire.Begin("invite1");
                else wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"invite2","audio_start_ms":80}""");
                wire.End("invite"+i);
                Proposal(wire,"invite"+i,args:"""{"steps":[{"action":"collaborate","value":"Review the title"}]}""");
                await Next("session.update");
                wire.Reply(ack);
                await Next("conversation.item.create");
                await Next("response.create");
                if (scenario=="orphan") { wire.Created("finish"+i); wire.Created("orphan"); }
                Proposal(wire,"finish"+i,created:scenario=="orphan",args:scenario=="blocked"
                    ? """{"steps":[{"action":"blocked","value":"Unavailable"}]}"""
                    : """{"steps":[{"action":"finish","value":"Done"}]}""");
                if (scenario=="missing") break;
                await Next("conversation.item.create");
                if (scenario is "blocked" or "orphan") break;
                var update=(await Next("session.update")).GetProperty("session");
                if (!update.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(["instructions","modalities","tools"]) ||
                    update.EnumerateObject().Any(p=>!JsonElement.DeepEquals(p.Value,initial.GetProperty(p.Name))) ||
                    callbacks!=i-1 || !voice.Active || tracks.Detaches!=0 || wire.MicClosed) return false;
                switch (scenario)
                {
                    case "split":
                        wire.Pcm.Writer.TryWrite(Sound);
                        await wire.WaitUntil(()=>tracks.Audio.Count==2,ct);
                        wire.Reply(ack);
                        await wire.WaitUntil(()=>windows==3,ct);
                        wire.Pcm.Writer.TryWrite(Sound);
                        await wire.WaitUntil(()=>tracks.Audio.Count==3,ct);
                        break;
                    case "speech": wire.Begin("during-return"); break;
                    case "changed": voice.Control.Resume(voice.Control.Pause()); wire.Reply(ack); break;
                    case "skip": skip.Writer.TryWrite(true); break;
                    case "local": wire.Pcm.Writer.TryWrite(Sound); wire.Pcm.Writer.TryWrite(Sound); break;
                    case "wrong": wire.Reply("""{"type":"session.updated","session":{"modalities":["text"]}}"""); break;
                    case "timeout": break;
                    default: wire.Reply(JsonSerializer.Serialize(new {type="session.updated",session=update})); break;
                }
                if (scenario!="again") break;
                int frames=tracks.Video.Count;
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitUntil(()=>tracks.Audio.Count==i+1 && tracks.Video.Count>frames,ct);
                if (voice.Active || windows!=3*i || callbacks!=i || voice.Control.TrackPlanner!=null ||
                    tracks.Audio.Last().FirstSample!=640*i || tracks.Detaches!=0 || wire.MicClosed) return false;
            }
            if (scenario is "again" or "split")
            {
                if (scenario=="split") wire.Begin("old");
                else wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"old","audio_start_ms":0}""");
                wire.End("old");
                Proposal(wire,"old");
                wire.Begin("untimed");
                wire.End("untimed");
                Proposal(wire,"untimed");
                wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"future","audio_start_ms":999999}""");
                wire.End("future");
                Proposal(wire,"future");
                await wire.WaitUntil(()=>tracks.Silences>=invites+3 || !peer.Outgoing.IsEmpty,ct);
                if (!peer.Outgoing.IsEmpty) return false;
                if (scenario=="split")
                    wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"fresh","audio_start_ms":120}""");
                else
                {
                    wire.Pcm.Writer.TryWrite(Sound);
                    wire.Pcm.Writer.TryWrite(Sound);
                    await wire.WaitUntil(()=>tracks.Audio.Count==5,ct);
                    wire.Begin("fresh");
                }
                wire.End("fresh");
                Proposal(wire,"fresh");
                var reply=(await Next("conversation.item.create")).GetProperty("item");
                return reply.GetProperty("call_id").GetString()=="call-fresh" && ordinary==1 && windows==3*invites+2 &&
                    callbacks==invites && !voice.Active && tracks.Detaches==0 && !wire.MicClosed;
            }
            await run.WaitAsync(ct);
            return callbacks==(scenario=="decline"?1:0) && invites==1 && ordinary==0 && windows==2 &&
                peer.Outgoing.IsEmpty && tracks.Detaches==1 && wire.MicClosed;
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
