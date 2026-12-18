using Groundfly.Core;
using System.Text.Json;
using System.Threading.Channels;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    static async Task TaskReturnChecks(Action<bool,string> check)
    {
        using (var stop=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        using (var retired=new CancellationTokenSource())
        {
            var peer=new TaskPeer();
            using var media=new LiveMedia(peer,Source(peer.Tracks.Events,_=>{}));
            var planner=new QwenTrackPlanner("choose",new(),media,"pending",()=>true);
            planner.Start();
            var first=new Turn(new object(),1,"choose","search",null,"Initial") { Moved=retired.Token };
            byte[] jpeg=[255,216,255,217];
            int checkedTitle=0;
            var delayed=planner.ProposeAsync(first,jpeg,()=>
            {
                if (++checkedTitle>1) throw new Exception("The old title is no longer valid");
            },stop.Token);
            retired.Cancel();
            planner.FrameWritten(new(jpeg,System.Diagnostics.Stopwatch.GetTimestamp(),1));
            try { await delayed; throw new Exception("Retired observation advanced"); }
            catch (MovedBeforeReceipt) { }
            check(checkedTitle==1 && planner.Capture && peer.Outgoing.IsEmpty,
                "a view retired during fresh RTC capture preserves the pending call without sending a receipt");
        }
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
        string[] cases=["intervene-at-finish","again","split","decline","missing","blocked","orphan","changed","speech","local","skip","wrong","timeout"];
        var results=await Task.WhenAll(cases.Select(ReturnOnTracks));
        for (int i=0;i<cases.Length;i++) check(results[i],"same-peer return to desktop listening: "+cases[i]);
        await InterruptedInvitation(false,check);
        await InterruptedInvitation(true,check);

        string[] recovery=["text","text-only","unsupported","after-edit","overlap","pause","revised","bad-ack",
            "partial","mixed","wrong-text","wrong-id","duplicate-id","duplicate-text","bad-role","cancelled","empty",
            "malformed","duplicate-key","duplicate-call","mismatched-call","unverified","provider-error"];
        var outcomes=await Task.WhenAll(recovery.Select(DiscardOnTracks));
        for (int i=0;i<recovery.Length;i++) check(outcomes[i],"non-action on an RTC continuation: "+recovery[i]);
        string[] choiceCases=["revise","resume","twice","end","partial","overlap","moved","wrong-id","duplicate",
            "missed","misrouted","bad-final","bad-revision","reused-call","reshuffle","reject","empty-viewport","empty-end",
            "page-continue","page-twice","page-end","page-after-wait","page-after-hold",
            "controls","controls-missing","controls-uncertain","controls-redirect"];
        var choices=await Task.WhenAll(choiceCases.Select(SpokenChoice));
        for (int i=0;i<choiceCases.Length;i++) check(choices[i],"RTC visible selection after text: "+choiceCases[i]);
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
            if (scenario=="intervene-at-finish")
            {
                voice!.SpeechStarted(null);
                if (voice.Apply("""{"action":"revise","instruction":"A later request"}""","latest")!="revised")
                    throw new Exception("Late control did not bind");
            }
            if (scenario!="missing") await planner.CompleteAsync(report,token);
        });
        var capture=Source(wire,_=>{}) with
        {
            TaskOnTracks=true, TaskVoice=voice, CompleteEditsLocally=true, ListeningWindow=_=>windows++,
            NextSkip=token=>skip.Reader.ReadAsync(token).AsTask(),
            ReturnToListening=()=>
            {
                if (!voice.Active || voice.Control.TrackPlanner?.NeedsNewRequest!=false || windows!=3*invites-1 || ++callbacks!=invites)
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
                if (scenario is "missing" or "intervene-at-finish") break;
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

    // A final text message is deliberately shaped like a valid operation.
    // No sentence, JSON snippet or stale receipt can enter desktop execution.
    static async Task<bool> DiscardOnTracks(string scenario)
    {
        const string text="""{"steps":[{"action":"type","value":"NEVER-TYPE-THIS"}]}""";
        const string rejected="""{"steps":[{"action":"scroll","value":"sideways"}]}""";
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var wire=peer.Tracks.Events;
        bool rearm=scenario is "text" or "text-only" or "unsupported" or "after-edit";
        int resets=0,writes=0,ordinary=0,invites=0;
        var voice=new TaskVoice(async (goal,control,token)=>
        {
            var planner=control.TrackPlanner!;
            var result=await RunAsync(goal,_=>Task.FromResult(new View([255,216,(byte)writes,255,217],"editor")),
                (turn,image,cancel)=>planner.ProposeAsync(turn,image,cancel.ThrowIfCancellationRequested,cancel),
                (step,_)=>
                {
                    if (scenario is not ("after-edit" or "unverified") || ++writes!=1 || step.Value!="Title")
                        throw new Exception("Unexpected task write");
                    return Task.FromResult(scenario=="unverified" ? Outcome.Unverified : Outcome.Done);
                },_=>{},token,control);
            if (result.Reason!=(scenario=="unverified" ? Stop.Unverified : Stop.Invalid))
                throw new Exception("A non-action cannot complete the task");
            await planner.CompleteAsync(result,token);
        });
        var input=Source(wire,message=>
        {
            if (message.Contains("NEVER-TYPE-THIS")) throw new Exception("Untrusted continuation displayed");
        }) with
        {
            TaskOnTracks=true, TaskVoice=voice, CompleteEditsLocally=true,
            ReturnToListening=()=>
            {
                if (!rearm || voice.Control.TrackPlanner?.NeedsNewRequest!=true) throw new Exception("Unsafe return: "+scenario);
                ++resets;
                return true;
            }
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(input,(plan,_)=>
        {
            if (plan.Steps is [{Action:DesktopAction.Collaborate} invite])
            {
                if (++invites!=1) throw new Exception("Task replayed");
                voice.Begin(invite.Value);
            }
            else if (++ordinary!=1 || plan.Steps is not [{Action:DesktopAction.Point,Value:"New request"}])
                throw new Exception("Unprompted desktop action");
            return Task.FromResult(Outcome.Done);
        },ct);
        async Task<JsonElement> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (!peer.Outgoing.TryDequeue(out var sent) || sent.Packet.GetProperty("type").GetString()!=type ||
                sent.Packet.GetRawText().Contains("NEVER-TYPE-THIS")) throw new Exception("Unexpected "+type+" in "+scenario);
            return sent.Packet;
        }
        async Task Receipt(string id,string outcome)
        {
            var item=(await Next("conversation.item.create")).GetProperty("item");
            var report=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
            if (item.GetProperty("call_id").GetString()!="call-"+id || report.GetProperty("outcome").GetString()!=outcome)
                throw new Exception("Incorrect or repeated receipt: "+scenario);
        }
        void Emit(object packet) => wire.Reply(JsonSerializer.Serialize(packet));
        const string ack="""{"type":"session.updated"}""";
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            var setup=(await Next("session.update")).GetProperty("session");
            await wire.WaitUntil(()=>!peer.Tracks.Video.IsEmpty && !peer.Tracks.Audio.IsEmpty,ct);
            wire.Begin("start");
            wire.End("start");
            Proposal(wire,"start",args:"""{"steps":[{"action":"collaborate","value":"Review the title"}]}""");
            await Next("session.update");
            wire.Reply(ack);
            await Receipt("start","Done");
            await Next("response.create");
            if (scenario=="after-edit")
            {
                Proposal(wire,"edit",args:"""{"steps":[{"action":"type","value":"Title"}]}""");
                await Receipt("edit","Done");
                await Next("response.create");
            }
            const string id="unexpected";
            wire.Created(id);
            if (scenario=="provider-error")
            {
                wire.Reply("""{"type":"error","error":{"code":"insufficient_quota"}}""");
                try { await run.WaitAsync(ct); return false; }
                catch (InvalidDataException error) when (error.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit)
                {
                    return resets==0 && ordinary==0 && writes==0 && peer.Outgoing.IsEmpty && wire.MicClosed;
                }
            }
            if (scenario is "unsupported" or "malformed" or "duplicate-key" or "duplicate-call" or "unverified")
            {
                var args=scenario switch
                {
                    "malformed"=>"{",
                    "duplicate-key"=>"""{"steps":[{"action":"scroll","value":"a","value":"b"}]}""",
                    "unverified"=>"""{"steps":[{"action":"type","value":"Title"}]}""",
                    _=>rejected
                };
                wire.Reply(Fragment(args,id,"call-"+id).GetRawText());
                if (scenario=="duplicate-call") wire.Reply(Arguments(args,id,"call-"+id).GetRawText());
                Proposal(wire,id,created:true,args:args);
                if (scenario!="duplicate-call") await Receipt(id,scenario=="unverified" ? "Unverified" : "Rejected");
            }
            else
            {
                if (scenario=="overlap") wire.Begin("correction");
                if (scenario=="pause") voice.Control.Pause();
                if (scenario=="revised") voice.Control.Resume(voice.Control.Pause(),"换个位置");
                if (scenario=="partial") wire.Reply(Fragment("{",id,"call-partial").GetRawText());
                if (scenario=="mixed") wire.Reply(Arguments(rejected,id,"call-partial").GetRawText());
                if (scenario=="duplicate-id") wire.Created(id);
                if (scenario=="mismatched-call") wire.Reply(Arguments(rejected,"other","call-other").GetRawText());
                if (scenario!="text-only")
                {
                    Emit(new { type="response.text.delta",response_id=id,delta=text });
                    Emit(new { type="response.text.done",response_id=scenario=="wrong-id" ? "other" : id,
                        text=scenario=="wrong-text" ? "different" : text });
                    if (scenario=="duplicate-text") Emit(new { type="response.text.done",response_id=id,text });
                }
                var message=new {type="message",role=scenario=="bad-role" ? "user" : "assistant",status="completed",
                    content=new[]{new {type="text",text=scenario=="empty" ? "" : text}}};
                Emit(new {type="response.done",response=new {id,status=scenario=="cancelled" ? "cancelled" : "completed",
                    output=new[]{message}}});
            }
            if (rearm || scenario=="bad-ack")
            {
                var update=(await Next("session.update")).GetProperty("session");
                if (update.EnumerateObject().Count()!=3 ||
                    update.EnumerateObject().Any(p=>!JsonElement.DeepEquals(p.Value,setup.GetProperty(p.Name)))) return false;
                wire.Reply(scenario=="bad-ack" ? """{"type":"session.updated","session":{"instructions":"other"}}""" : ack);
            }
            if (!rearm)
            {
                await run.WaitAsync(ct);
                return resets==0 && ordinary==0 && writes==(scenario=="unverified" ? 1 : 0) &&
                    peer.Outgoing.IsEmpty && wire.MicClosed && peer.Tracks.Detaches==1 &&
                    (scenario!="pause" || voice.Control.Paused);
            }
            await wire.WaitUntil(()=>!voice.Active || run.IsCompleted,ct);
            if (run.IsCompleted || !peer.Outgoing.IsEmpty || ordinary!=0 || resets!=1 || voice.Control.TrackPlanner!=null) return false;
            int videos=peer.Tracks.Video.Count;
            wire.Pcm.Writer.TryWrite(Sound);
            wire.Pcm.Writer.TryWrite(Sound);
            await wire.WaitUntil(()=>peer.Tracks.Audio.Count==3 && peer.Tracks.Video.Count>videos,ct);
            wire.Begin("fresh");
            wire.End("fresh");
            Proposal(wire,"fresh",args:"""{"steps":[{"action":"point","value":"New request"}]}""");
            await Receipt("fresh","Done");
            return invites==1 && resets==1 && ordinary==1 && writes==(scenario=="after-edit" ? 1 : 0) &&
                !wire.MicClosed && peer.Tracks.Detaches==0 && peer.Outgoing.IsEmpty;
        }
        finally
        {
            stop.Cancel();
            if (!run.IsCompleted)
                try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
