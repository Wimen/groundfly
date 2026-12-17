using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;

static partial class MossLiveTests
{
    static readonly byte[] Jpeg = [255,216,255,217];
    static readonly byte[] Frame = [0x10,0,0,0x9d,1,0x2a,12,0,9,0,36];
    const string Edit = """{"steps":[{"action":"type","target":"Title","value":"Synthetic"}]}""";
    const string Point = """{"steps":[{"action":"point","value":"Title"}]}""";

    sealed class Script : IMossWire
    {
        readonly Channel<string> messages = Channel.CreateUnbounded<string>();
        internal readonly ConcurrentQueue<string> Trace = [];
        internal readonly ConcurrentQueue<string> Sent = [];
        internal readonly ConcurrentQueue<byte[]> Media = [];
        internal readonly ConcurrentQueue<string> Receipt = [];
        internal readonly Channel<bool> Skips = Channel.CreateBounded<bool>(1);
        internal readonly ConcurrentQueue<VoicePhase> Phases = [];
        internal readonly ConcurrentQueue<string?> Captions = [];
        internal readonly ConcurrentQueue<string> Status = [];
        internal readonly ConcurrentQueue<string?> Requests = [];
        internal readonly TaskCompletionSource Picture = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource? AllowPicture;
        internal JsonElement Configuration;
        internal volatile bool Stopped;
        internal bool Closed, Overlap;
        internal volatile bool Allowed = true;
        internal volatile bool Speaking;
        internal bool Background;
        internal int MicBlocks;
        int sending;
        internal int Turns, Interrupts;
        internal void Emit(string action,object data) => messages.Writer.TryWrite(JsonSerializer.Serialize(new {action,data}));

        internal void User(int i, bool valid=true)
        {
            string turn = "u"+i, run_id = "run"+i;
            Emit("input.speech.started",new {});
            Emit("input.transcript.updated",new {turn,text="Title edit",stable_text="Title"});
            Emit("input.speech.stopped",new {});
            Emit("input.transcript.done",new {turn,text="Title edit please"});
            Emit("input.completed",new {turn,outcome=valid ? "response" : "no_response",run_id});
            Emit("response.created",new {kind="speech",run_id});
        }
        internal void Tool(int i,string args=Edit,bool guide=false,bool single=false,string name="propose_steps",bool ticketOnly=false)
        {
            string response_id="tool"+i,call_id="c"+i;
            if (single)
                Emit("response.function_call_arguments.done",new {response_id,call_id,name,arguments=args});
            else if (ticketOnly)
            {
                var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(args));
                Emit("response.function_call_arguments.done",new {response_id,call_id,name,arguments=args,
                    task_id="task"+i,revision=1,execution_mode=guide ? "async_query" : "async_effect",
                    arguments_sha256=Convert.ToHexString(hash).ToLowerInvariant()});
                return;
            }
            else
                Emit("response.function_call_arguments.done",new {response_id,call_id,name,arguments=args,
                    task_id="task"+i,revision=1,execution_mode=guide ? "async_query" : "async_effect"});
            Emit("response.done",new {response=new {id=response_id,status="completed",output=new[]{
                new {type="function_call",status="completed",call_id,name,arguments=args}}}});
        }

        public async Task SendAsync(string json,CancellationToken ct)
        {
            if (Interlocked.Exchange(ref sending,1) != 0) Overlap = true;
            try
            {
                await Task.Yield();
                using var d = JsonDocument.Parse(json);
                var root = d.RootElement;
                var kind = root.GetProperty("action").GetString()!;
                Sent.Enqueue(kind);
                switch (kind)
                {
                    case "attach_session": Emit("session_attached",new { memory_scope="session",delegation="none" }); break;
                    case "session.update":
                        Configuration = root.GetProperty("session").Clone();
                        var name = Configuration.GetProperty("tools")[0].GetProperty("name").GetString();
                        Emit("session.updated",new {tools=new[]{name}});
                        break;
                    case "media.configure":
                        Emit("media.configured",new {playback="server",input_audio=new {format="pcm16",sample_rate=16000,channels=1},
                            video=new {stream=new {codec="vp8",max_long_side=960,bitrate_kbps=1200,fps=5}}});
                        break;
                    case "conversation.item.create":
                        var item = root.GetProperty("item");
                        var call_id = item.GetProperty("call_id").GetString();
                        Receipt.Enqueue(call_id+" "+item.GetProperty("output").GetString());
                        Emit("conversation.item.created",new {item=new {type="function_call_output",call_id}});
                        break;
                    case "session.close":
                        Closed = true;
                        Emit("session.closed",new {});
                        break;
                }
            }
            finally { Interlocked.Exchange(ref sending,0); }
        }

        public async Task SendBinaryAsync(byte[] bytes,CancellationToken ct)
        {
            if (Interlocked.Exchange(ref sending,1) != 0) Overlap = true;
            try
            {
                await Task.Yield();
                if (bytes[0] == 6 && AllowPicture != null) await AllowPicture.Task.WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                Media.Enqueue(bytes);
                if (bytes[0] == 6) Picture.TrySetResult();
            }
            finally { Interlocked.Exchange(ref sending,0); }
        }

        public Task<string> ReceiveAsync(CancellationToken ct) => messages.Reader.ReadAsync(ct).AsTask();
        internal async IAsyncEnumerable<byte[]> Mic([EnumeratorCancellation] CancellationToken ct=default)
        {
            var voice = new byte[1280];
            for (int i=0;i<640;i++) BinaryPrimitives.WriteInt16LittleEndian(voice.AsSpan(2*i),(short)((i%2)*12000-6000));
            try
            {
                while (true)
                {
                    yield return Speaking ? voice : Background ? SpeechOnsetTests.Background : new byte[1280];
                    Interlocked.Increment(ref MicBlocks);
                    await Task.Delay(12,ct);
                }
            }
            finally { Stopped=true; }
        }

        internal LiveCapture Input => new(Mic(),_=>Task.FromResult(Jpeg),()=>Allowed,()=>Interrupts++,Status.Enqueue)
        {
            Caption=Captions.Enqueue,SpokenRequest=Requests.Enqueue,Phase=Phases.Enqueue,
            NextSkip=token=>Skips.Reader.ReadAsync(token).AsTask()
        };

        internal Task Run(CancellationToken token,Func<DesktopPlan,CancellationToken,Task<Outcome>>? act=null,
            bool guide=false,MossStudy study=default,LiveCapture? source=null) =>
            new MossTurn(this,Trace.Enqueue) { Study=study }.ConverseDesktopAsync(source ?? Input,(plan,ct)=>
            {
                Interlocked.Increment(ref Turns);
                return act?.Invoke(plan,ct) ?? Task.FromResult(Outcome.Done);
            },(_,_,_)=>Frame,token,guide);

        internal async Task Ready()
        {
            await Picture.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Until(()=>Trace.Contains("frame 1"));
        }
    }

    static async Task Until(Func<bool> success)
    {
        using var timeout = new CancellationTokenSource(3000);
        while (!success()) await Task.Delay(8,timeout.Token);
    }

    static async Task End(CancellationTokenSource session,Task worker)
    {
        session.Cancel();
        try { await worker.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
    }

    static async Task WorkerAudio(Action<bool,string> check)
    {
        using var session = new CancellationTokenSource(6000);
        var wire = new Script();
        var mic = new ConversationTests.Device();
        int consultations = 0;
        var input = wire.Input with
        {
            Audio = mic, ReadMicrophoneOffThread = true,
            CanSendAudioOffThread = () => Interlocked.Increment(ref consultations) <= 2
        };
        var worker = new MossTurn(wire,wire.Trace.Enqueue).ConverseDesktopAsync(input,
            (_,_)=>Task.FromResult(Outcome.Done),(_,_,_)=>Frame,session.Token);
        for (int i=0; i<3; i++) mic.Push(new byte[1280]);
        bool rejected = false;
        try { await worker.WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (OperationCanceledException) when (!session.IsCancellationRequested) { rejected = true; }
        check(rejected && consultations==3 && !wire.Overlap && mic.Closed==1 &&
            wire.Media.Count(x=>x[0]==0)==2, "MOSS checks desktop permission on each queued audio block");
    }

    internal static async Task Run(Action<bool,string> check)
    {
        await WorkerAudio(check);
        await BindingOrders(check);
        await InitialFocus(check);
        await DelayedSpeech(check);
        await SpokenStop(check);
        await StudyContracts(check);
        await LiveDrawings(check);
        check(MossTurn.Screen(16000,Frame,100).AsSpan(0,10).SequenceEqual(new byte[]{6,128,62,0,0,0,0,0,0,1}),
            "MOSS screen header uses 16 kHz samples and little-endian flags");
        check(BinaryPrimitives.ReadInt64LittleEndian(MossTurn.Screen(16640,Frame,100).AsSpan(1)) == 16640,
            "MOSS 40 ms of PCM advances the next frame by 640 samples");
        bool rejected=false;
        try { MossVideoProfile.Parse(JsonSerializer.SerializeToElement(new {video=new {stream=new {codec="vp9"}}})); }
        catch (InvalidDataException e) { rejected=e.Data[nameof(FailureKind)] is FailureKind.Image; }
        check(rejected,"MOSS requires an available encoder for the negotiated codec");
        var low = MossVideoProfile.Parse(JsonSerializer.SerializeToElement(new {video=new {stream=new {
            codec="vp8",fps=2,max_long_side=640,bitrate_kbps=128}}}));
        check(low.ByteLimit==16000 && low.Interval(12800)==800 && low.LongSide==640,"MOSS enforces a lower negotiated media budget");

        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token);
            await wire.Ready();
            wire.Tool(0);
            wire.User(1,false);
            wire.Tool(1);
            wire.User(2);
            wire.Tool(2,ticketOnly:true);
            wire.Tool(2,ticketOnly:true);
            wire.Emit("response.ended",new {run_id="run2",status="completed"});
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            await End(session,worker);
            check(wire.Turns==1 && wire.Receipt.Count==1 && wire.Receipt.Single().Contains("c2 "),
                "MOSS ignores unprompted, no-response and duplicate tools");
            check(wire.Trace.Contains("async ticket verified") && !wire.Trace.Contains("tool pair verified"),
                "MOSS verified async event is complete without the optional response.done");
            check(!wire.Overlap && wire.Media.Any(b=>b.Length==1281 && b[0]==0) &&
                wire.Media.Any(b=>b[0]==6 && b[9]==1 && b[10..].SequenceEqual(Frame)),
                "MOSS tagged PCM and screen packets share a single sender");
            check(wire.Captions.Contains("Title edit") && !wire.Captions.Contains("TitleTitle edit") &&
                wire.Requests.Contains("Title edit please"),"MOSS stable text is a prefix and never prepended twice");
            check(wire.Closed && wire.Stopped && wire.Sent.Last()=="session.close",
                "MOSS stops capture and closes the socket after a confirmed receipt");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token,(_,_)=>Task.FromResult(Outcome.Pointed),guide:true);
            await wire.Ready();
            wire.User(1);
            wire.Tool(1,Edit,true);
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            check(wire.Turns==0 && wire.Receipt.Single().Contains("Rejected"),"MOSS guide mode rejects all writes locally");
            wire.User(2);
            wire.Tool(2,Point,true);
            await Until(()=>wire.Trace.Count(t=>t=="receipt confirmed")==2);
            wire.User(3);
            await Until(()=>wire.Trace.Count(t=>t=="transcript ready")==3);
            await End(session,worker);
            check(wire.Turns==1,"MOSS read-only proposal can run on the next genuine utterance");
            check(!wire.Phases.Contains(VoicePhase.Interrupted),
                "MOSS accepts a follow-up after a completed guide without a false cancellation");
        }
        foreach (bool noisy in new[] { false, true })
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script { Background = noisy };
            int committed=0;
            var worker=wire.Run(session.Token,async (_,ct)=>
            {
                if (wire.Turns==1) await Task.Delay(Timeout.Infinite,ct);
                ct.ThrowIfCancellationRequested();
                committed++;
                return Outcome.Done;
            });
            await wire.Ready();
            if (noisy) await Until(() => Volatile.Read(ref wire.MicBlocks) >= 22);
            wire.User(1);
            wire.Tool(1);
            await Until(()=>wire.Turns==1);
            wire.Speaking=true;
            await Until(()=>wire.Trace.Contains("receipt outcome Stopped"));
            wire.Speaking=false;
            wire.User(2);
            wire.Tool(2);
            wire.Emit("response.function_call.cancel_requested",new {call_id="c1",task_id="task1",revision=1});
            await Until(()=>wire.Trace.Count(x=>x=="receipt confirmed")==2);
            await End(session,worker);
            check(wire.Turns==2 && committed==1 && wire.Receipt.First().Contains("Stopped") && wire.Receipt.Last().Contains("c2 ") && wire.Interrupts>=2,
                "MOSS local onset cancels a pending write and a late cancellation cannot revoke the corrected request" +
                (noisy ? " over steady background" : " in quiet"));
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token,async (_,ct)=>{await Task.Delay(Timeout.Infinite,ct);return Outcome.Done;});
            await wire.Ready();
            wire.User(1);
            wire.Tool(1);
            await Until(()=>wire.Turns==1);
            wire.Emit("input.transcript.revised",new {turn="u1",text="Please stop"});
            await Until(()=>wire.Trace.Contains("transcript revised"));
            wire.Tool(1);
            await End(session,worker);
            check(wire.Receipt.Single().Contains("Stopped") && wire.Turns==1 && !wire.Trace.Contains("cancel sent"),
                "MOSS revisions retract old work and never manufacture a replacement");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token);
            await wire.Ready();
            wire.User(1);
            await Until(()=>wire.Trace.Contains("user response bound"));
            wire.Skips.Writer.TryWrite(true);
            await Until(()=>wire.Phases.Contains(VoicePhase.Interrupted));
            wire.Tool(1,ticketOnly:true);
            wire.Emit("response.interrupted",new {run_id="run1"});
            wire.User(2);
            wire.Tool(2,ticketOnly:true);
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            check(wire.Turns==1 && wire.Receipt.Single().Contains("c2 ") && !wire.Stopped,
                "MOSS F8 during inference invalidates the old request and leaves the next turn usable");
            await End(session,worker);
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token);
            await wire.Ready();
            wire.User(1);
            await Until(()=>wire.Trace.Contains("user response bound"));
            wire.Skips.Writer.TryWrite(true);
            await Until(()=>wire.Phases.Contains(VoicePhase.Interrupted));
            wire.User(2);
            wire.Tool(1,ticketOnly:true); // No run_id, old task during the new reply.
            await Until(()=>wire.Trace.Contains("overlapping unbound proposal ignored"));
            check(wire.Turns == 0 && wire.Receipt.IsEmpty,
                "an unbound late MOSS call cannot borrow the next utterance");
            wire.Emit("response.ended",new {run_id="run1",status="aborted"});
            wire.Tool(1,ticketOnly:true);
            wire.Tool(2,ticketOnly:true);
            await Until(()=>wire.Trace.Count(e=>e=="overlapping unbound proposal ignored")==3);
            check(wire.Turns==0 && wire.Status.Any(s=>s.Contains("Voice")),
                "an ambiguous socket blocks both anonymous orders and explains how to reconnect");
            Ticket(wire,3,run:"run2");
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            await End(session,worker);
            check(wire.Turns==1 && wire.Receipt.Single().Contains("c3 "),
                "only a fresh explicitly bound call can proceed after overlapping MOSS replies");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token,async (_,ct)=>{await Task.Delay(Timeout.Infinite,ct);return Outcome.Done;});
            await wire.Ready();
            wire.User(1);
            wire.Tool(1,ticketOnly:true);
            await Until(()=>wire.Turns==1);
            wire.Emit("response.function_call.cancel_requested",new {call_id="c1",task_id="task1",revision=1});
            await Until(()=>wire.Trace.Contains("cancel received"));
            await End(session,worker);
            check(wire.Receipt.IsEmpty && !wire.Trace.Contains("cancel sent"),
                "MOSS server-initiated cancellation cannot receive a stale response or a second cancellation");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token);
            await wire.Ready();
            wire.Allowed=false;
            try {await worker.WaitAsync(TimeSpan.FromSeconds(2));}
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException) {}
            check(wire.Stopped && wire.Closed && wire.Turns==0,"MOSS loss of capture permission ends the session without actions");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var status=new ConcurrentQueue<string>();
            var request=new MossTurn(wire,wire.Trace.Enqueue).ListenPlanAsync(wire.Mic(),Jpeg,status.Enqueue,(_,_,_)=>Frame,session.Token);
            await wire.Ready();
            await Until(()=>wire.Media.Any(p=>p[0]==0));
            wire.Emit("input.speech.started",new {});
            wire.Emit("input.speech.stopped",new {});
            // Hold back the transcript until the microphone has really stopped.
            await Until(()=>wire.Stopped);
            int count=wire.Media.Count(p=>p[0]==0);
            check(!request.IsCompleted && !wire.Closed && !status.Any(s=>s.Contains("可随时改口")),
                "MOSS single voice stops PCM at speech end and awaits a delayed transcript");
            wire.Emit("input.transcript.done",new {turn="u1",text="Explain this"});
            wire.Emit("input.completed",new {turn="u1",outcome="response",run_id="run1"});
            wire.Emit("response.created",new {kind="speech",run_id="run1"});
            wire.Emit("output.transcript.done",new {run_id="run1",text=Edit});
            wire.Emit("response.ended",new {run_id="run1",status="completed"});
            var plan=await request;
            check(plan?.Steps is [{ Action: DesktopAction.Explain, Value: Edit }] && wire.Receipt.IsEmpty &&
                wire.Media.Count(p=>p[0]==0)==count && wire.Closed && !status.Any(s=>s.Contains(Edit)),
                "MOSS single voice preserves a completed spoken reply as text even when it contains tool JSON");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script {AllowPicture=new(TaskCreationOptions.RunContinuationsAsynchronously)};
            var request=new MossTurn(wire,wire.Trace.Enqueue).ListenPlanAsync(wire.Mic(),Jpeg,_=>{},(_,_,_)=>Frame,session.Token);
            await Until(()=>wire.Trace.Contains("media ready"));
            wire.Emit("input.speech.started",new {});
            // Some replies have a final transcript without an earlier VAD stop.
            wire.Emit("input.transcript.done",new {turn="u1",text="Point to the title"});
            await Until(()=>wire.Stopped);
            wire.AllowPicture.SetResult();
            await wire.Ready();
            wire.Emit("input.completed",new {turn="u1",outcome="response",run_id="run1"});
            wire.Emit("response.created",new {kind="speech",run_id="run1"});
            wire.Tool(1,Point,single:true);
            check((await request)?.IsGuide == true && wire.Media.Count(p=>p[0]==6)==1,
                "MOSS single voice ends PCM at a final transcript without dropping an in-flight approved frame");
        }
        foreach (var (id,status,text,reason) in new[] { ("other","completed",Edit,"unbound"), ("run1","failed",Edit,"failed"),
            ("run1","completed",new string('x',257),"oversized"), ("run1","completed","hidden\ncommand","invalid") })
        {
            using var session=new CancellationTokenSource(6000);
            var wire=new Script();
            var request=new MossTurn(wire,wire.Trace.Enqueue).ListenPlanAsync(wire.Mic(),Jpeg,_=>{},(_,_,_)=>Frame,session.Token,true);
            await wire.Ready();
            wire.User(1);
            wire.Emit("output.transcript.done",new {run_id=id,text});
            wire.Emit("response.ended",new {run_id="run1",status});
            check(await request == null && wire.Receipt.IsEmpty && wire.Stopped,
                $"MOSS single voice refuses {reason} spoken replies");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var request=new MossTurn(wire,wire.Trace.Enqueue).ListenAsync(wire.Mic(),Jpeg,_=>{},
                (_,_)=>throw new InvalidOperationException("Spoken prose cannot edit a chart"),(_,_,_)=>Frame,session.Token);
            await wire.Ready();
            wire.User(1);
            wire.Emit("output.transcript.done",new {run_id="run1",text="""{"mode":"apply","kind":"bar"}"""});
            wire.Emit("response.ended",new {run_id="run1",status="completed"});
            check(await request == null && wire.Receipt.IsEmpty && wire.Stopped,
                "MOSS single chart never turns spoken prose into a goal");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var request=new MossTurn(wire,wire.Trace.Enqueue).ListenPlanAsync(wire.Mic(),Jpeg,_=>{},(_,_,_)=>Frame,session.Token,true);
            await wire.Ready();
            wire.User(1);
            wire.Tool(1,Point,single:true);
            var plan=await request;
            check(plan is {IsGuide:true} && wire.Closed && wire.Stopped && wire.Receipt.IsEmpty &&
                wire.Media.Count(b=>b[0]==6)==1,"MOSS one-shot returns a plan after sending exactly one approved frame");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var request=new MossTurn(wire,wire.Trace.Enqueue).ListenAsync(wire.Mic(),Jpeg,_=>{},
                (_,_)=>Task.FromResult(Outcome.Done),(_,_,_)=>Frame,session.Token);
            await wire.Ready();
            wire.User(1);
            wire.Tool(1,"""{"mode":"point","month":2}""",single:true,name:"chart_goal");
            var done=await request;
            check(done==Outcome.Done && wire.Receipt.Count==1 && wire.Trace.Contains("receipt confirmed") && wire.Stopped,
                "MOSS one-shot chart uses the chart-only grammar and waits for its receipt");
        }
    }
}
