using Groundfly.Core;
using Groundfly.Windows;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

static partial class Program
{
    // The desktop connection receives a neutral image and synthetic audio
    // only. The separate image conversation uses BrowserMatch.Restricted.
    sealed class MatchSpeech(bool online,bool interrupt)
    {
        static byte[] Clip(string file,string sha)=>LoadFixture(file+".wav",sha);
        readonly byte[] invitation=Clip("board-match","8261BCB987F5E18F4D53A1E281E73BA16229A330B49E6477DB88CADE72E4EACB");
        readonly byte[] hold=Clip("task-pause","C40C50770F96E872EE5C527658D57202B930E9D6F8471AEA5518541390E63D02");
        readonly byte[] resume=Clip("task-continue","428DE102D2167DE511CF9819D6D88AA59EFC4C59011DE25A401D9F4758D05CF3");
        readonly byte[] stop=Clip("task-stop","03AB13F09AB0833096B972BEA59F9E8D6F2DF60AE6A1E950352C659046D1D20B");
        readonly Rehearsal? offline=online ? null : new Rehearsal();
        int requested=1;
        long sent,paused;
        bool closed;

        public void InterruptPreview()
        {
            if (interrupt && requested==1) requested=2;
        }
        public void EndGame()
        {
            if (!interrupt || requested!=3) throw new PracticeFailure("missing continuation");
            requested=4;
        }

        async IAsyncEnumerable<byte[]> Input(SessionWire wire,DesktopBar bar,
            [EnumeratorCancellation] CancellationToken ct=default)
        {
            int turn=0,offset=0;
            byte[]? playing=null;
            var silence=new byte[FrameSize];
            try
            {
                for (int n=0;n<5;n++) { await Task.Delay(40,ct); yield return silence; }
                while (true)
                {
                    await Task.Delay(40,ct);
                    if (requested==2 && wire.Receipts==2 && Environment.TickCount64-paused>1200)
                    {
                        if (paused==0 || bar.Highlighted || !bar.TaskResume.IsEnabled)
                            throw new PracticeFailure("voice hold did not revoke the pending click");
                        if (wire.Outcomes.Last()!="Done") throw new PracticeFailure("voice hold receipt not accepted");
                        Answer("HELD");
                        requested=3;
                    }
                    if (playing==null && requested>turn)
                    {
                        turn++;
                        playing=turn switch { 1=>invitation, 2=>hold, 3=>resume, 4=>stop, _=>throw new InvalidOperationException() };
                        offset=0;
                        sent=Environment.TickCount64;
                        Mark($"voice test clip {turn} started");
                    }
                    if (playing==null) { yield return silence; continue; }
                    var part=new byte[FrameSize];
                    Array.Copy(playing,offset,part,0,Math.Min(playing.Length-offset,FrameSize));
                    offset+=FrameSize;
                    yield return part;
                    if (offset<playing.Length) continue;
                    Mark($"voice test clip {turn} ended");
                    offline?.Speech(turn);
                    playing=null;
                }
            }
            finally { closed=true; }
        }

        public async Task Run(DesktopBar bar,Func<string,TaskIntervention,CancellationToken,Task> task,CancellationToken ct)
        {
            var layout=await Task.Run(DesktopScreen.Capture,ct);
            var image=SyntheticSurface(false);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(interrupt ? 80 : Collaboration.Seconds+12));
            using var client=online ? new DashScopeWire() : null;
            using var cancel=limit.Token.Register(()=>client?.Dispose());
            var wire=new SessionWire((IRealtimeWire?)client ?? offline!,s=>Mark("voice "+s)) { Continuous=true };
            if (client!=null) await ConnectForTest(client,limit.Token);
            int initialImages=0;
            Mark(online ? "live voice and isolated visual planner" : "offline voice and visual rehearsal");
            await bar.RunDesktopSessionAsync(wire,Input(wire,bar),layout,true,limit.Token,
                scopedSource:_=>Task.FromResult(image),spokenTask:async (goal,control,token)=>
                {
                    if (bar.TaskMic.Visibility!=System.Windows.Visibility.Visible || !bar.CurrentTarget.Background || closed || wire.Images==0 ||
                        !goal.Contains("五子棋") || !goal.Contains("浏览器") || !goal.Contains("我先"))
                        throw new PracticeFailure("missing live invitation or microphone indicator");
                    initialImages=wire.Images;
                    void Watch()
                    {
                        if (control.Paused && requested==2 && paused==0)
                        {
                            paused=Environment.TickCount64;
                            Mark($"interruption held after {paused-sent} ms from first PCM block");
                        }
                    }
                    control.Changed+=Watch;
                    try { await task(goal,control,token); }
                    finally { control.Changed-=Watch; }
                });
            limit.Token.ThrowIfCancellationRequested();
            int expected=interrupt ? 4 : 1;
            if (!closed || bar.TaskMic.IsVisible || wire.Images!=initialImages || initialImages==0 ||
                wire.SpeechStarts!=expected || wire.SpeechCommits!=expected || wire.Responses!=expected ||
                wire.Receipts!=(interrupt ? 3 : 1) || wire.Outcomes.Any(s=>s!="Done") || !wire.LastWasTool ||
                interrupt && (requested!=4 || paused==0 || bar.IsVisible))
                throw new PracticeFailure("incomplete voice sequence or microphone lifetime");
            Mark($"PASS / one voice stream, {expected} spoken requests, no desktop frames after transfer, audio closed");
        }

        sealed class Rehearsal : IRealtimeWire
        {
            readonly Channel<string> packets=Channel.CreateUnbounded<string>();
            public Rehearsal()=>Emit(new {type="session.created"});
            void Emit(object data)=>packets.Writer.TryWrite(JsonSerializer.Serialize(data));
            public Task<string> ReceiveAsync(CancellationToken ct)=>packets.Reader.ReadAsync(ct).AsTask();
            public Task SendAsync(string json,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                using var doc=JsonDocument.Parse(json);
                if (RealtimeResponse.Str(doc.RootElement,"type")=="session.update") Emit(new {type="session.updated"});
                return Task.CompletedTask;
            }
            public void Speech(int turn)
            {
                string id="response"+turn, audio="test"+turn;
                string args=turn switch
                {
                    1=>"""{"steps":[{"action":"collaborate","value":"打开浏览器，陪我下一盘五子棋，我先手。"}]}""",
                    2=>"""{"action":"pause"}""",
                    3=>"""{"action":"resume"}""",
                    4=>"""{"action":"stop"}""",
                    _=>throw new InvalidOperationException()
                };
                var call=new {type="function_call",call_id="call"+turn,status="completed",
                    name=turn==1 ? "propose_steps" : "control_task",arguments=args};
                Emit(new {type="input_audio_buffer.speech_started",item_id=audio});
                Emit(new {type="input_audio_buffer.speech_stopped",item_id=audio});
                Emit(new {type="input_audio_buffer.committed",item_id=audio});
                Emit(new {type="response.created",response=new {id}});
                Emit(new {type="response.function_call_arguments.done",response_id=id,call.call_id,call.name,call.arguments});
                Emit(new {type="response.done",response=new {id,status="completed",output=new[]{call}}});
            }
        }
    }
}
