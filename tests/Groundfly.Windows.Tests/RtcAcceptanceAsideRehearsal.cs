using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;
using Groundfly.Windows;

internal sealed partial class RtcAcceptance
{
    // Offline-only dress rehearsal for the test driver. The live entry point
    // never selects this path, including on provider or transport errors.
    internal static async Task RehearseAside()
    {
        Require(DayRecorder.Allowed && Env("GITHUB_REF")=="refs/heads/test/voice-aside" &&
            Env("GITHUB_EVENT_NAME")=="workflow_dispatch" && Env("GITHUB_REPOSITORY")=="Wimen/groundfly" &&
            Env("GROUNDFLY_RTC_WINDOW_LIVE")==null && Env("DASHSCOPE_API_KEY")==null);
        var test=new RtcAcceptance { aside=true,taskTrial=true,offline=true };
        test.Log("OFFLINE rehearsal with scripted provider events, no network or model");
        try
        {
            await test.IsolatedWindow(false,async (document,bar,dispatch,clips,ct)=>
            {
                var peer=new ScriptedPeer(clips,document.RehearsalLabel);
                var trace=new TracePeer(peer,test);
                await using var connection=await QwenRtcConnection.OpenAsync(trace,
                    (offer,_)=>Task.FromResult(offer),ct);
                await test.ConverseAside(connection,trace,document,bar,dispatch,clips,ct);
            });
            test.Log("PASS OFFLINE scripted four-turn driver rehearsal");
        }
        catch(Exception e) { test.Failure(e); throw; }
    }

    sealed partial class Document
    {
        internal string RehearsalLabel() => Volatile.Read(ref blueName) ?? throw new InvalidOperationException();
    }

    // Inject a scripted server only after the exact pinned PCM reached the
    // local transport. Honor the physical pause between successive clips.
    sealed class ScriptedPeer : QwenRtcConnection.IRawPeer
    {
        readonly Channel<string> outgoing=Channel.CreateUnbounded<string>();
        readonly byte[][] clips;
        readonly Func<string> label;
        int turn,offset,milliseconds,start,silence,response;
        internal ScriptedPeer(byte[][] clips,Func<string> label)
        {
            this.clips=clips;
            this.label=label;
            Emit(new { type="ready" });
        }
        void Emit(object packet)=>Require(outgoing.Writer.TryWrite(JsonSerializer.Serialize(packet)));
        void Reply(object body)=>Emit(new { type="event",json=JsonSerializer.Serialize(body) });
        void Tool(string name,object input)
        {
            string id="response-"+(++response),call_id="call-"+response;
            var arguments=JsonSerializer.Serialize(input);
            var call=new {type="function_call",name,call_id,arguments,status="completed"};
            Reply(new {type="response.created",response=new {id}});
            Reply(new {type="response.function_call_arguments.done",response_id=id,name,call_id,arguments});
            Reply(new {type="response.done",response=new {id,status="completed",output=new[]{call}}});
        }
        void Plan(object step)=>Tool("propose_steps",new { steps=new[]{step} });
        void Audio(byte[] pcm)
        {
            Require(pcm.Length==1280);
            int now=milliseconds;
            milliseconds+=40;
            if(turn>=clips.Length) return;
            bool quiet=!pcm.AsSpan().ContainsAnyExcept((byte)0);
            if(offset==0 && quiet) return;
            string item_id="speech-"+turn;
            var clip=clips[turn];
            if(offset<clip.Length)
            {
                if(offset==0) start=now;
                int count=Math.Min(pcm.Length,clip.Length-offset);
                Require(pcm.AsSpan(0,count).SequenceEqual(clip.AsSpan(offset,count)));
                offset+=count;
                if(now-start==320)
                    Reply(new {type="input_audio_buffer.speech_started",item_id,audio_start_ms=start});
                return;
            }
            Require(quiet);
            if(++silence<10) return;
            Reply(new {type="input_audio_buffer.speech_stopped",item_id,audio_end_ms=now});
            Reply(new {type="input_audio_buffer.committed",item_id});
            silence=offset=0;
            switch(++turn)
            {
                case 1: Plan(new {action="collaborate",value="我们来持续协作，等我说可以了，再帮我核对会议主题。"}); break;
                case 2: Tool("control_task",new {action="query",screen_note="日期稍后再填。"}); break;
                case 3: Tool("control_task",new {action="end_task"}); break;
                case 4: Plan(new {action="point",value=label(),shape="circle"}); break;
            }
        }
        public Task SendAsync(string envelope,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var message=JsonDocument.Parse(envelope);
            var data=message.RootElement;
            if(data.TryGetProperty("id",out var id)) Emit(new {type="ack",id=id.GetInt32()});
            switch(data.GetProperty("type").GetString())
            {
                case "start": Emit(new {type="offer",sdp="local"}); break;
                case "answer": Reply(new {type="session.created"}); break;
                case "audio": Audio(data.GetProperty("pcm").GetBytesFromBase64()); break;
                case "event":
                    using(var body=JsonDocument.Parse(data.GetProperty("json").GetString()!))
                    {
                        switch(body.RootElement.GetProperty("type").GetString())
                        {
                            case "session.update":
                                Reply(new {type="session.updated",session=body.RootElement.GetProperty("session")});
                                break;
                            case "response.create" when turn==1:
                                Plan(new { action="await_user",value="等你说可以了。" });
                                break;
                        }
                    }
                    break;
            }
            return Task.CompletedTask;
        }
        public Task SendPixelsAsync(int id,ReadOnlyMemory<byte> pixels,int width,int height,long stamp,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Require(pixels.Length==width*height*4);
            Emit(new {type="ack",id});
            return Task.CompletedTask;
        }
        public Task<string> ReceiveAsync(CancellationToken ct)=>outgoing.Reader.ReadAsync(ct).AsTask();
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
