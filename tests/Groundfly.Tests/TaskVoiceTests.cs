using Groundfly.Core;
using System.Text.Json;
using static Groundfly.Core.Collaboration;

static partial class ConversationTests
{
    internal static async Task TaskVoiceChecks(Action<bool,string> check)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct=limit.Token;
        var wire=new Script();
        int captures=0,started=0,desktopPlans=0;
        bool stopped=false;
        var voice=new TaskVoice(async (goal,state,token)=>
        {
            if (goal!="陪我校对报告") throw new Exception("Lost goal");
            Interlocked.Increment(ref started);
            try { await Task.Delay(Timeout.Infinite,token); }
            finally { stopped=true; }
        });
        var capture=new LiveCapture(wire.Audio(),_=>
        {
            Interlocked.Increment(ref captures);
            return Task.FromResult(new byte[]{255,216,1,255,217});
        },()=>true,()=>{},_=>{}) { TaskVoice=voice, CompleteEditsLocally=true,Observed=_=>{} };
        var run=new QwenTurn(wire).ConverseDesktopAsync(capture,(plan,_)=>
        {
            if (plan.Steps is not [{ Action:DesktopAction.Collaborate } invite])
                throw new Exception("A control escaped into desktop commands");
            desktopPlans++;
            voice.Begin(invite.Value);
            return Task.FromResult(Outcome.Done);
        },ct);
        void Send(object packet)=>wire.Reply(JsonSerializer.Serialize(packet));
        void Begin(string id)
        {
            wire.Begin(id);
            wire.End(id);
            wire.Created(id);
        }
        void Tool(string id,string name,string args,string? finish=null)
        {
            var entry=new {type="function_call",status="completed",name,call_id="call"+id,arguments=finish??args};
            Send(new {type="response.function_call_arguments.done",response_id=id,name,entry.call_id,arguments=args});
            Send(new {type="response.done",response=new {id,status="completed",output=new[]{entry}}});
        }
        var update=JsonSerializer.SerializeToElement(TaskVoice.Configuration);
        check(update.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(["instructions","tools"]),
            "task handoff leaves the active audio pipeline and speech detector unchanged");
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append",1,ct);
        Begin("invite");
        Tool("invite","propose_steps","""{"steps":[{"action":"collaborate","value":"陪我校对报告"}]}""");
        await wire.WaitFor("session.update",2,ct);
        check(started==0 && voice.Active && !wire.MicClosed && wire.Instructions!.Contains("control_task"),
            "the original microphone stays open while the task control configuration is acknowledged");
        Send(new { type="session.updated" });
        await wire.WaitUntil(()=>started==1,ct);
        int before=captures;
        wire.Pcm.Writer.TryWrite(Sound);
        wire.Pcm.Writer.TryWrite(Sound);
        await wire.WaitFor("input_audio_buffer.append",3,ct);
        check(voice.Control.Paused,"a local voice onset holds the visual task before a server VAD event");
        Begin("hold");
        Tool("hold","control_task","""{"action":"pause"}""");
        await wire.WaitUntil(()=>wire.Receipts.Count==2,ct);
        check(voice.Control.Paused && !wire.MicClosed,"the user can speak again during a voice hold");
        Begin("corrupt");
        Tool("corrupt","control_task","""{"action":"pause"}""","""{"action":"resume"}""");
        Begin("wrong");
        Tool("wrong","propose_steps","""{"steps":[{"action":"click","value":"Send"}]}""");
        Begin("old");
        await wire.WaitUntil(()=>voice.Control.Revision>=4,ct);
        var newer=voice.Control.Pause();
        Tool("old","control_task","""{"action":"resume"}""");
        await wire.WaitUntil(()=>wire.Receipts.Count==3,ct);
        check(voice.Control.Paused && voice.Control.Revision==newer && wire.Receipts.Last()=="Rejected" && desktopPlans==1,
            "unpaired arguments, a different tool and a late resume cannot change the desktop or release a new hold");
        Begin("go");
        Tool("go","control_task","""{"action":"resume"}""");
        await wire.WaitUntil(()=>wire.Receipts.Count==4,ct);
        check(!voice.Control.Paused && !voice.Control.Resume(newer),"only the current hold can be released once");
        Begin("revise");
        Tool("revise","control_task","""{"action":"revise","instruction":"请换一个位置下"}""");
        await wire.WaitUntil(()=>wire.Receipts.Count==5,ct);
        check(!voice.Control.Paused && (await voice.Control.Ready(ct)).Update=="请换一个位置下",
            "a spoken amendment is a request for another observation, never an injected click");
        await Task.Delay(300,ct);
        check(captures==before && wire.Sent.Count(s=>s=="input_image_buffer.append")==1 && wire.MaxWrites==1,
            "audio continues without uploading duplicate images or concurrent writes after the handoff");
        Begin("stop");
        Tool("stop","control_task","""{"action":"stop"}""");
        await run.WaitAsync(ct);
        check(stopped && voice.Stopped && wire.MicClosed && desktopPlans==1 && started==1,
            "a voice stop closes the microphone and joins the visual task");
        await TaskSpeechBoundaries(check,ct);
        await InterventionRaces(check,ct);
    }

    static async Task TaskSpeechBoundaries(Action<bool,string> check,CancellationToken timeout)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var ct=limit.Token;
        var wire=new Script();
        var voice=new TaskVoice((_,_,_)=>Task.CompletedTask);
        voice.Begin("陪我检查清单");
        var mic=new PcmStream(Source(wire,_=>{}) with { TaskVoice=voice },voice.Capture);
        var listen=mic.ListenAsync(ct);
        await using var read=mic.ReadAll(ct).GetAsyncEnumerator(ct);
        async Task Audio(byte[] data,int count)
        {
            for (int i=0;i<count;i++)
            {
                wire.Pcm.Writer.TryWrite(data);
                if (!await read.MoveNextAsync()) throw new Exception("Audio ended");
            }
        }
        try
        {
            await Audio(Sound,2);
            voice.SpeechStarted(mic.TakeStart(0).Apply);
            await Audio(Quiet,5);
            await Audio(Sound,2);
            check(voice.Control.Revision==2 && mic.TakeContinuation(0,300)==null &&
                mic.TakeContinuation(0,5000)==null,"a later syllable cannot be claimed by a short or future VAD interval");
            mic.TakeContinuation(0,360)?.Invoke();
            check(voice.Apply("""{"action":"resume"}""")=="resumed" && !voice.Control.Paused &&
                mic.TakeContinuation(0,360)==null,"a single VAD item can cover a local syllable break exactly once");
            await Audio(Quiet,5);
            await Audio(Sound,2);
            voice.SpeechStarted(mic.TakeStart(560).Apply);
            await Audio(Quiet,5);
            await Audio(Sound,2);
            mic.TakeContinuation(560,840)?.Invoke();
            check(voice.Apply("""{"action":"resume"}""")=="ignored" && voice.Control.Paused,
                "a new sound after the server speech boundary blocks a delayed resume");
            voice.SpeechStarted(mic.TakeStart(840).Apply);
            voice.Control.Pause();
            long held=voice.Control.Revision;
            check(voice.Apply("""{"action":"pause"}""")=="paused" && voice.Control.Paused && held==voice.Control.Revision,
                "acknowledging an existing pause cannot release or replace its newer hold");
            foreach (var directive in new[]{"""{"action":"resume"}""","""{"action":"revise","instruction":"继续改稿"}""",
                """{"action":"stop"}"""})
            {
                await Audio(Quiet,5);
                long start=mic.Captured/16;
                await Audio(Sound,2);
                voice.SpeechStarted(mic.TakeStart(start).Apply);
                voice.Control.Pause(); // F8 or a new foreground window between syllables.
                await Audio(Quiet,5);
                await Audio(Sound,2);
                var continuation=mic.TakeContinuation(start,mic.Captured/16)
                    ?? throw new Exception("Missing second local onset in the same VAD interval");
                continuation();
                check(voice.Apply(directive)=="ignored" && voice.Control.Paused && !voice.Stopped,
                    "an old utterance cannot cross a manual hold by adding a syllable: "+directive);
            }
            await Audio(Quiet,5);
            long delayed=mic.Captured/16;
            await Audio(Sound,2);
            voice.Control.Pause();
            await Audio(Quiet,5);
            await Audio(Sound,2);
            check(mic.TakeStart(delayed) is { Skipped:true, Apply:null } && voice.Control.Paused,
                "a delayed VAD start cannot rebind to the second syllable after F8");
            await Audio(Quiet,5);
            long next=mic.Captured/16;
            await Audio(Sound,2);
            await Audio(Quiet,5);
            await Audio(Sound,2);
            var fresh=mic.TakeStart(next);
            check(!fresh.Skipped && fresh.Apply!=null,"a fresh utterance can still span two unclaimed onsets");
            voice.SpeechStarted(fresh.Apply);
            check(voice.Apply("""{"action":"resume"}""")=="resumed" && (await voice.Control.Ready(ct)).Update==null,
                "a separate utterance can resume without retaining the rejected amendment");
        }
        finally
        {
            limit.Cancel();
            try { await listen; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    static async Task InterventionRaces(Action<bool,string> check,CancellationToken ct)
    {
        foreach (var at in new[]{"capture","proposal","wait","preview"})
        {
            int captures=0, proposals=0, writes=0;
            List<string> shown=[];
            var control=new TaskIntervention();
            void Change()
            {
                long first=control.Pause(),second=control.Pause();
                if (control.Resume(first) || !control.Resume(second,"换一处")) throw new Exception("Invalid hold");
            }
            var result=await RunAsync("陪我检查选项",_=>{
                if (++captures==1 && at=="capture") Change();
                return Task.FromResult(new View([255,216,(byte)(writes+1),255,217],"same menu",true));
            },(turn,_,_)=>
            {
                proposals++;
                bool outdated=captures==1;
                if (outdated && at=="proposal") Change();
                using var info=JsonDocument.Parse(turn.Text);
                if (captures==2 && info.RootElement.GetProperty("user_update").GetString()!="换一处")
                    throw new Exception("Lost user guidance");
                if (captures>2 && info.RootElement.TryGetProperty("user_update",out _)) throw new Exception("Replayed guidance");
                return Task.FromResult(Decision.Decode(writes!=0 ? """{"steps":[{"action":"finish","value":"完成"}]}""" :
                    outdated ? at=="wait" ? """{"steps":[{"action":"wait","value":"请先选择"}]}""" :
                    """{"steps":[{"action":"click","value":"高级设置"}]}""" :
                    """{"steps":[{"action":"click","value":"显示设置"}]}"""));
            },(step,_)=>
            {
                if (at=="preview" && captures==1) { Change(); return Task.FromResult(Outcome.Stale); }
                if (step.Value!="显示设置") throw new Exception("Stale input");
                writes++;
                return Task.FromResult(Outcome.Done);
            },step=>
            {
                if (step.Waiting && at=="wait") Change();
                shown.Add(step.Value);
            },ct,control);
            check(captures==3 && proposals==(at=="capture"?2:3) && writes==1 &&
                result.Reason==Stop.Finished && (at=="preview" || !shown.Contains("高级设置")),
                "pause plus immediate resume takes a new observation even with identical pixels during "+at);
        }
    }
}
