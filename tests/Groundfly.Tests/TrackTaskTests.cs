using Groundfly.Core;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    // Keep the existing media sinks, but retain the complete control envelopes
    // and the last video write at each send. No second wire or provider.
    sealed class TaskPeer(bool playback=false) : IQwenLiveConnection, IQwenSpokenConnection
    {
        internal readonly TrackPeer Tracks = new(playback:playback);
        public bool Playback => playback;
        public Task SilenceAsync(CancellationToken ct) => Tracks.SilenceAsync(ct);
        internal readonly ConcurrentQueue<(JsonElement Packet,QwenVideoFrame Last)> Outgoing = new();
        public Task<string> ReceiveAsync(CancellationToken ct) => Tracks.ReceiveAsync(ct);
        public Task SendAudioAsync(QwenAudioBlock block,CancellationToken ct) => Tracks.SendAudioAsync(block,ct);
        public Task SendVideoAsync(QwenVideoFrame image,CancellationToken ct) => Tracks.SendVideoAsync(image,ct);
        public Task SuspendVideoAsync(CancellationToken ct) => Tracks.SuspendVideoAsync(ct);
        public Task SendAsync(string json,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Outgoing.Enqueue((JsonSerializer.Deserialize<JsonElement>(json),Tracks.Video.LastOrDefault()));
            return Task.CompletedTask;
        }
    }

    internal static async Task TrackTaskChecks(Action<bool,string> check)
    {
        var idle=new ListeningWindow(4500);
        check(idle.OnSpeech(64500)==TimeSpan.Zero && idle.OnSpeech(64501)==TimeSpan.Zero,
            "video alone cannot keep idle sharing open or revive an expired session");
        var active=new ListeningWindow(0);
        check(active.OnSpeech(59_999)==TimeSpan.FromSeconds(60) && active.OnSpeech(110_000)==TimeSpan.FromSeconds(60),
            "a second voice request can finish beyond the old one-minute wall");
        foreach (var at in new[]{160_000,210_000,250_000}) active.OnSpeech(at);
        check(active.OnSpeech(289_000)==TimeSpan.FromSeconds(11) && active.OnSpeech(300_000)==TimeSpan.Zero,
            "even continuous speech cannot extend open listening past its ceiling");
        var stale=new ListeningWindow(5_000);
        check(stale.OnSpeech(4_999)==TimeSpan.Zero && stale.OnSpeech(5_001)==TimeSpan.Zero,
            "a reversed local clock cannot revive an expired deadline");
        foreach (var scenario in new[]{"complete","manual","revise","pause-click","pause-go","stale-go","vad","duplicate","revision","visual",
            "read-control","read-moved","read-paused","drawing"})
            await ContinueOnTracks(scenario,check);
        await TrackInputChecks(check);
        await TaskReturnChecks(check);
        await TaskAsideChecks(check);
        await PositionOnTracks(check);
    }

    static async Task ContinueOnTracks(string scenario,Action<bool,string> check)
    {
        const string secret="LOCAL-DRAFT-792";
        var request=scenario=="visual" ? "陪我下五子棋，我先下，你执白" : "Review the title";
        const string click="""{"steps":[{"action":"click","value":"Edit"}]}""";
        const string finish="""{"steps":[{"action":"finish","value":"Done"}]}""";
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var ct=stop.Token;
        var peer=new TaskPeer();
        var tracks=peer.Tracks;
        var wire=tracks.Events;
        int screen=0, polls=0, invites=0, writes=0, guides=0;
        var turns=new ConcurrentQueue<(long Started,JsonElement Data)>();
        bool observe=scenario.StartsWith("read-",StringComparison.Ordinal);
        int reads=0,cancelled=0;
        async Task<Evidence> Read(QwenVideoFrame video,ReadFocus focus,Action current,CancellationToken cancel)
        {
            current();
            if (!video.Jpeg.Span.SequenceEqual(Image(102)) || focus.OutcomeOnly || !focus.Text.Contains(request) || !focus.Text.Contains("screen changes"))
                throw new Exception("Wrong published pixels or missing focus");
            if (Interlocked.Increment(ref reads)==1 && scenario!="read-control")
            {
                try { await Task.Delay(Timeout.Infinite,cancel); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    if (!turns.TryDequeue(out _)) throw new Exception("Missing retired observation");
                    Interlocked.Increment(ref cancelled);
                    throw;
                }
            }
            return new(scenario=="read-control" ? EvidenceSource.Control : EvidenceSource.Video,"new visible label");
        }
        var windows=new List<TimeSpan>();
        var shown=new ConcurrentQueue<string>();
        Report? result=null;
        static byte[] Image(int tag)=>[255,216,(byte)tag,255,217];
        var voice=new TaskVoice(async (goal,control,token)=>
        {
            var planner=control.TrackPlanner ?? throw new Exception("Missing live task planner");
            var report=await RunAsync(goal,_=>
            {
                Interlocked.Increment(ref polls);
                var state=Volatile.Read(ref screen);
                return Task.FromResult(new View(Image(state),"surface-"+state,true)
                {
                    ShowDrawing=scenario=="drawing" ? (command,active)=>
                    {
                        active.ThrowIfCancellationRequested();
                        if ((++guides) switch
                        {
                            1=>command is { Action:DesktopAction.ScreenNote, Value:"我先标出来。" },
                            2=>command is { Action:DesktopAction.Point, Shape:MarkerShape.Arrow, Note:"从这里开始" },
                            3=>command is { Action:DesktopAction.Annotation, Value:"red", MarkNumber:1 },
                            _=>false
                        }) return Task.FromResult(Outcome.Pointed);
                        throw new Exception("Unexpected task annotation");
                    } : null,
                    ReadChangedView=observe ? Read : null,
                    StillCurrent=scenario=="read-moved" ? _=>Task.FromResult(Volatile.Read(ref reads)!=1 || Volatile.Read(ref cancelled)!=0) : null
                });
            },(turn,image,cancel)=>
            {
                turns.Enqueue((Stopwatch.GetTimestamp(),JsonSerializer.Deserialize<JsonElement>(turn.Text)));
                return planner.ProposeAsync(turn,image,()=>cancel.ThrowIfCancellationRequested(),cancel);
            },(step,_)=>
            {
                if (scenario=="visual")
                {
                    if (step.Command!=new DesktopCommand(DesktopAction.Click,"右上方",Point:new(815,125)) ||
                        Interlocked.Increment(ref guides)!=1 || !control.Hold(control.Revision))
                        throw new Exception("RTC changed the model's visual point or failed to pause");
                    return Task.FromResult(Outcome.Pointed);
                }
                if (scenario is not ("complete" or "manual" or "revise" or "pause-click" or "pause-go" or "stale-go") || step.Action!="type" || step.Value!=secret ||
                    Interlocked.Increment(ref writes)!=1) throw new Exception("Stale or unexpected task write");
                Volatile.Write(ref screen,4);
                return Task.FromResult(Outcome.Done);
            },step=>shown.Enqueue(step.Action), token,control);
            result=report;
            await planner.CompleteAsync(report,token);
        });
        var capture=Source(wire,_=>{}) with
        {
            TaskVoice=voice, TaskOnTracks=true, CompleteEditsLocally=true,
            ListeningWindow=windows.Add,
            Snapshot=_=>Task.FromResult(Image(100+Volatile.Read(ref screen)))
        };
        var run=new QwenTurn(peer).ConverseDesktopAsync(capture,(plan,_)=>
        {
            if (++invites!=1 || plan.Steps is not [{ Action:DesktopAction.Collaborate } invite])
                throw new Exception("Task action escaped into the desktop callback");
            voice.Begin(invite.Value);
            return Task.FromResult(Outcome.Done);
        },ct,vad:QwenVad.Server);

        async Task<(JsonElement Packet,QwenVideoFrame Last)> Next(string type)
        {
            await wire.WaitUntil(()=>!peer.Outgoing.IsEmpty || run.IsCompleted,ct);
            if (!peer.Outgoing.TryDequeue(out var sent))
            {
                await run;
                throw new Exception("Missing RTC event: "+type);
            }
            if (sent.Packet.GetProperty("type").GetString()!=type ||
                sent.Packet.GetRawText().Contains(secret,StringComparison.Ordinal))
                throw new Exception("Unexpected RTC task packet or echoed edit");
            return sent;
        }
        async Task Receipt(string id,int frame=0,string previous="",int? pixels=null)
        {
            var (packet,last)=await Next("conversation.item.create");
            var item=packet.GetProperty("item");
            var output=JsonSerializer.Deserialize<JsonElement>(item.GetProperty("output").GetString()!);
            if (item.GetProperty("type").GetString()!="function_call_output" || item.GetProperty("call_id").GetString()!="call-"+id ||
                output.GetProperty("outcome").GetString()!=(frame<=1 ? "Done" : previous))
                throw new Exception("Wrong receipt for "+id);
            if (frame==0)
            {
                if (!output.GetProperty("turn_complete").GetBoolean() || output.EnumerateObject().Count()!=2)
                    throw new Exception("Incomplete terminal receipt");
                return;
            }
            var observation=output.GetProperty("observation");
            if (scenario=="visual" && !item.GetProperty("output").GetString()!.Contains(request,StringComparison.Ordinal))
                throw new Exception("Chinese instructions were escaped inside function_call_output");
            bool supplemented=observe && frame==2;
            if (supplemented)
            {
                var proof=output.GetProperty("current_view");
                check(proof.GetProperty("frame").GetInt32()==frame && proof.GetProperty("detail").GetString()=="new visible label" &&
                    proof.GetProperty("source").GetString()==(scenario=="read-control" ? "control" : "video"),
                    "only fresh evidence is bound to the original pending call: "+scenario);
            }
            if (!turns.TryDequeue(out var turn) || !JsonElement.DeepEquals(observation,turn.Data) ||
                output.GetProperty("next_tool").GetString()!=PlanTool ||
                output.EnumerateObject().Count()!=(supplemented ? 4 : 3) || last.CaptureStarted<turn.Started ||
                !last.Jpeg.Span.SequenceEqual(Image(100+(pixels??frame))) ||
                observation.GetProperty("frame").GetInt32()!=frame || observation.GetProperty("goal").GetString()!=request ||
                observation.GetProperty("facts").GetString()!="surface-"+(pixels??frame) ||
                observation.GetProperty("previous").GetString()!=previous)
                throw new Exception("Wrong task frame or observation for "+id);
            if (previous=="Resumed")
                check(scenario=="revise" ? observation.GetProperty("user_update").GetString()=="Use the new title"
                    : !observation.TryGetProperty("user_update",out _),
                    "only accepted spoken revisions add the new instruction to resumed video: "+scenario);
            if (previous=="HandedBack")
            {
                var progress=observation.GetProperty("progress");
                check(progress.GetProperty("verified").GetArrayLength()==0 &&
                    progress.GetProperty("handed_back").GetInt32()==1,
                    "RTC handback gets a fresh observation without claiming a verified assistant action");
            }
            await Next("response.create");
        }
        void Reply(string id,string name,string args,string? call=null)
        {
            wire.Created(id);
            var entry=new {type="function_call",status="completed",name,call_id=call??"call-"+id,arguments=args};
            wire.Reply(JsonSerializer.Serialize(new {type="response.function_call_arguments.done",response_id=id,name,entry.call_id,arguments=args}));
            wire.Reply(JsonSerializer.Serialize(new {type="response.done",response=new {id,status="completed",output=new[]{entry}}}));
        }
        try
        {
            wire.Open();
            wire.Pcm.Writer.TryWrite(Quiet);
            var setup=(await Next("session.update")).Packet.GetProperty("session");
            await wire.WaitUntil(()=>!tracks.Video.IsEmpty && !tracks.Audio.IsEmpty,ct);
            wire.Begin("invite");
            wire.End("invite");
            Proposal(wire,"invite",args:JsonSerializer.Serialize(new {steps=new[]{new { action="collaborate",value=request }}}));
            var update=(await Next("session.update")).Packet.GetProperty("session");
            var generic=JsonSerializer.SerializeToElement(TaskTools.Live.Configuration);
            var prompt=update.GetProperty("instructions").GetString()!;
            var rules=generic.GetProperty("instructions").GetString()!;
            int start=prompt.IndexOf(rules,StringComparison.Ordinal);
            if (!JsonElement.DeepEquals(update.GetProperty("tools")[0],generic.GetProperty("tools")[0]) ||
                start<0 || !prompt[(start+rules.Length)..].Contains("control_task",StringComparison.Ordinal) ||
                !prompt[(start+rules.Length)..].Contains("\"action\":\"revise\"",StringComparison.Ordinal) ||
                setup.GetProperty("instructions").GetString()!.Contains("棋") ||
                setup.GetProperty("turn_detection").GetProperty("type").GetString()!="server_vad" ||
                !update.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(["instructions","modalities","tools"]) ||
                !update.GetProperty("modalities").EnumerateArray().Select(m=>m.GetString()).SequenceEqual(["text"]) ||
                !update.GetProperty("tools").EnumerateArray().Select(t=>t.GetProperty("function").GetProperty("name").GetString())
                    .Order().SequenceEqual(["answer_user","control_task","propose_steps"]) || polls!=0 || tracks.Detaches!=0)
                throw new Exception("Task handoff altered VAD, detached media or started without acknowledgment");
            Volatile.Write(ref screen,1);
            wire.Reply("""{"type":"session.updated"}""");
            await Receipt("invite",1,"Start");

            if (scenario=="drawing")
            {
                Proposal(wire,"note",args:"""{"steps":[{"action":"screen_note","value":"我先标出来。"}]}""");
                await Receipt("note",2,"Displayed",1);
                Proposal(wire,"point",args:"""{"steps":[{"action":"point","value":"Name","shape":"arrow","note":"从这里开始","x":303,"y":417}]}""");
                await Receipt("point",3,"Displayed",1);
                Proposal(wire,"tint",args:"""{"steps":[{"action":"annotation","value":"red","mark":1}]}""");
                await Receipt("tint",4,"Displayed",1);
                Proposal(wire,"wait",args:"""{"steps":[{"action":"wait","value":"填好我再看。"}]}""");
                await wire.WaitUntil(()=>shown.Count==4,ct);
                check(voice.Active && !voice.Control.Paused && !wire.MicClosed && peer.Outgoing.IsEmpty && writes==0,
                    "RTC overlays leave the microphone and video open without entering the input executor");
                Volatile.Write(ref screen,2);
                await Receipt("wait",5,"Changed",2);
                Proposal(wire,"finished",args:finish);
                await Receipt("finished");
            }
            else if (observe)
            {
                Proposal(wire,"wait",args:"""{"steps":[{"action":"wait","value":"until screen changes"}]}""");
                await wire.WaitUntil(()=>Volatile.Read(ref polls)>=3,ct);
                check(reads==0 && peer.Outgoing.IsEmpty && writes==0,
                    "no supplemental reads at start or while waiting on unchanged pixels: "+scenario);
                Volatile.Write(ref screen,2);
                if (scenario=="read-paused")
                {
                    await wire.WaitUntil(()=>Volatile.Read(ref reads)==1,ct);
                    long hold=voice.Control.Pause();
                    await wire.WaitUntil(()=>Volatile.Read(ref cancelled)==1,ct);
                    check(peer.Outgoing.IsEmpty && !wire.MicClosed && voice.Control.Paused && reads==1,
                        "takeover cancels an in-flight screen read without sending its receipt");
                    if (!voice.Control.Resume(hold)) throw new Exception("Manual handback failed");
                }
                await Receipt("wait",2,scenario=="read-paused" ? "Resumed" : "Changed");
                check(reads==cancelled+1 && cancelled==(scenario=="read-control" ? 0 : 1) && writes==0,
                    "only a completed current observation can advance the waiting task: "+scenario);
                Proposal(wire,"finished",args:finish);
                await Receipt("finished");
            }
            else if (scenario=="vad")
            {
                // Neither response carries the originating audio ID. A new
                // speech commit cannot inherit the unbound visual request.
                wire.Begin("override");
                wire.End("override");
                Proposal(wire,"late",args:click);
            }
            else if (scenario=="duplicate")
                Reply("duplicate","propose_steps",click,"call-invite");
            else if (scenario=="visual")
            {
                Proposal(wire,"wait",args:"""{"steps":[{"action":"wait","value":"请先操作"}]}""");
                await wire.WaitUntil(()=>shown.Count==1,ct);
                Volatile.Write(ref screen,2);
                await Receipt("wait",2,"Changed");
                Proposal(wire,"guide",args:"""{"steps":[{"action":"click","value":"右上方","x":815,"y":125}]}""");
                await wire.WaitUntil(()=>voice.Control.Paused,ct);
                check(guides==1 && writes==0 && peer.Outgoing.IsEmpty && !wire.MicClosed,
                    "RTC visual guidance waits for explicit handback on the original microphone");
                Volatile.Write(ref screen,3);
                wire.Begin("go");
                wire.End("go");
                Reply("go","control_task","""{"action":"resume"}""");
                await Receipt("go",3,"HandedBack");
                Proposal(wire,"finished",args:finish);
                await Receipt("finished");
            }
            else if (scenario=="revision")
            {
                long hold=voice.Control.Pause();
                Volatile.Write(ref screen,2);
                if (!voice.Control.Resume(hold)) throw new Exception("Resume failed");
                Proposal(wire,"late",args:click);
                await Receipt("late",2,"Stale");
                Proposal(wire,"verified",args:finish);
                await Receipt("verified");
            }
            else
            {
                Proposal(wire,"wait",args:"""{"steps":[{"action":"wait","value":"Open the editor"}]}""");
                await wire.WaitUntil(()=>Volatile.Read(ref polls)>=3,ct);
                check(peer.Outgoing.IsEmpty && writes==0 && shown.SequenceEqual(["wait"]),
                    "an unchanged application remains under observation without another tool request");
                Volatile.Write(ref screen,2);
                await Receipt("wait",2,"Changed");
                Proposal(wire,"hold",args:"""{"steps":[{"action":"await_user","value":"Say when ready"}]}""");
                await wire.WaitUntil(()=>voice.Control.Paused,ct);
                int frames=tracks.Video.Count, before=polls;
                Volatile.Write(ref screen,3);
                wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitUntil(()=>tracks.Audio.Count==2,ct);
                await Task.Delay(600,ct); // straddle a complete 500 ms video interval
                check(before==polls && frames==tracks.Video.Count && tracks.Detaches==0 && peer.Outgoing.IsEmpty &&
                    tracks.Audio.Last().FirstSample==640 && !wire.MicClosed,
                    "await_user stops observation and video publication while the same microphone continues");
                if (scenario is "pause-click" or "pause-go" or "stale-go")
                {
                    wire.Begin("pause");
                    await wire.WaitUntil(()=>!voice.Control.CanResume,ct);
                    check(voice.Control.Paused && !voice.Control.Resume(voice.Control.Revision),
                        "a manual click cannot answer a retired tool during a new utterance: "+scenario);
                    if (scenario=="stale-go") voice.Control.Pause(); // F8 after speech began
                    wire.End("pause");
                    Reply("pause","control_task",scenario=="stale-go" ? """{"action":"resume"}""" : """{"action":"pause"}""");
                    if (scenario=="stale-go")
                    {
                        var rejection=(await Next("conversation.item.create")).Packet.GetProperty("item");
                        check(rejection.GetProperty("call_id").GetString()=="call-pause" &&
                            JsonSerializer.Deserialize<JsonElement>(rejection.GetProperty("output").GetString()!)
                                .GetProperty("outcome").GetString()=="Rejected" &&
                            !voice.Control.CanResume && !voice.Control.Resume(voice.Control.Revision),
                            "a late resume cannot restore a retired manual tool after F8");
                    }
                    else
                    {
                        await wire.WaitUntil(()=>voice.Control.CanResume,ct);
                        check(peer.Outgoing.IsEmpty && voice.Control.Paused && !wire.MicClosed,
                            "a confirmed pause keeps its own control pending on the same microphone: "+scenario);
                    }
                }
                if (scenario is "manual" or "pause-click")
                {
                    if (!voice.Control.CanResume || !voice.Control.Resume(voice.Control.Revision))
                        throw new Exception("Manual handback failed");
                    await Receipt(scenario=="manual" ? "hold" : "pause",3,"Resumed");
                }
                else
                {
                    wire.Begin("go");
                    wire.End("go");
                    Reply("go","control_task",scenario=="revise"
                        ? """{"action":"revise","instruction":"Use the new title"}"""
                        : """{"action":"resume"}""");
                    await Receipt("go",3,"Resumed");
                }
                Proposal(wire,"edit",args:"""{"steps":[{"action":"type","value":"LOCAL-DRAFT-792"}]}""");
                await Receipt("edit",4,"Done");
                Proposal(wire,"finished",args:finish);
                await Receipt("finished");
            }
            await run.WaitAsync(ct);
            check(windows.Count==2 && windows.All(t=>t==TimeSpan.FromSeconds(60)),
                "only the accepted initial utterance renews listening, never task audio, video or receipts: "+scenario);
            bool correct=scenario switch
            {
                "read-control" or "read-moved" or "read-paused" => result==new Report(Stop.Finished,2,0,1) &&
                    writes==0 && shown.SequenceEqual(["wait","finish"]),
                "complete" or "manual" or "revise" or "pause-click" or "pause-go" or "stale-go"=>result==new Report(Stop.Finished,4,1,2) && writes==1 && shown.SequenceEqual(["wait","await_user","type","finish"]),
                "drawing"=>result==new Report(Stop.Finished,5,0,1) && guides==3 && writes==0 &&
                    shown.SequenceEqual(["screen_note","point","annotation","wait","finish"]),
                "visual"=>result==new Report(Stop.Finished,3,0,2) && guides==1 && writes==0 && shown.SequenceEqual(["wait","click","finish"]),
                "revision"=>result==new Report(Stop.Finished,2,0,0) && shown.SequenceEqual(["finish"]),
                "duplicate"=>result?.Reason==Stop.Invalid && shown.IsEmpty,
                _=>result==null && shown.IsEmpty
            };
            check(correct && invites==1 && peer.Outgoing.IsEmpty && turns.IsEmpty && tracks.Detaches==1 && wire.MicClosed,
                "one RTC session preserves response ownership, fresh desktop frames, minimal receipts and final stop: "+scenario);
        }
        finally
        {
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
