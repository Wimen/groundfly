using System.Diagnostics;
using System.Text.Json;
using Groundfly.Core;
using Groundfly.Windows;

internal sealed partial class RtcAcceptance
{
    // Transparent observation below QwenRtcConnection. Event payloads, IDs,
    // candidates, SDP and media buffers are never copied into diagnostics.
    sealed class TracePeer(RtcHost host,RtcAcceptance test) : QwenRtcConnection.IRawPeer
    {
        int receiptId;
        internal int AudioBlocks, Frames, Starts, Commits, Receipts;
        internal long HeardAt,StoppedAt;
        public ValueTask DisposeAsync()=>host.DisposeAsync();

        public async Task SendPixelsAsync(int id,ReadOnlyMemory<byte> bgrx,int width,int height,long stamp,CancellationToken ct)
        {
            await host.SendPixelsAsync(id,bgrx,width,height,stamp,ct).ConfigureAwait(false);
            if(Interlocked.Increment(ref Frames)==1) test.Log("first client pixels posted to WebView2");
        }
        public Task SendAsync(string envelope,CancellationToken ct)
        {
            using var message=JsonDocument.Parse(envelope);
            var data=message.RootElement;
            switch(data.GetProperty("type").GetString())
            {
                case "answer": test.Log("signaling answer accepted"); break;
                case "audio":
                    if(Interlocked.Increment(ref AudioBlocks)==1) test.Log("first PCM block sent to WebView2");
                    break;
                case "event":
                    using(var body=JsonDocument.Parse(data.GetProperty("json").GetString()!))
                    {
                        var packet=body.RootElement;
                        if(packet.GetProperty("type").GetString()=="conversation.item.create")
                        {
                            using var result=JsonDocument.Parse(packet.GetProperty("item").GetProperty("output").GetString()!);
                            var expected=Volatile.Read(ref Receipts)==0 ? "Done" : "Pointed";
                            Require(result.RootElement.GetProperty("outcome").GetString()==expected);
                            Volatile.Write(ref receiptId,data.GetProperty("id").GetInt32());
                        }
                    }
                    break;
            }
            return host.SendAsync(envelope,ct);
        }
        public async Task<string> ReceiveAsync(CancellationToken ct)
        {
            string original=await host.ReceiveAsync(ct).ConfigureAwait(false);
            using var message=JsonDocument.Parse(original);
            var data=message.RootElement;
            switch(data.GetProperty("type").GetString())
            {
                case "ready" or "offer": test.Log("peer="+data.GetProperty("type").GetString()); break;
                case "ack":
                    if(Volatile.Read(ref receiptId)==data.GetProperty("id").GetInt32() && receiptId!=0 &&
                        (!data.TryGetProperty("dropped",out var dropped) || dropped.ValueKind==JsonValueKind.False))
                    {
                        Volatile.Write(ref receiptId,0);
                        test.Log("local tool receipt posted turn="+Interlocked.Increment(ref Receipts));
                    }
                    break;
                case "event":
                    using(var packet=JsonDocument.Parse(data.GetProperty("json").GetString()!))
                    {
                        string? kind=packet.RootElement.GetProperty("type").GetString();
                        switch(kind)
                        {
                            case "input_audio_buffer.speech_started":
                                Interlocked.Exchange(ref HeardAt,test.clock.ElapsedMilliseconds);
                                Interlocked.Increment(ref Starts);
                                break;
                            case "input_audio_buffer.speech_stopped":
                                Interlocked.Exchange(ref StoppedAt,test.clock.ElapsedMilliseconds);
                                break;
                            case "input_audio_buffer.committed": Interlocked.Increment(ref Commits); break;
                            case "session.created" or "session.updated" or "error" or "response.created" or
                                "response.function_call_arguments.done" or "response.done": break;
                            default: return original;
                        }
                        test.Log("server="+kind);
                    }
                    break;
                default: test.Log("unrecognized peer event"); break;
            }
            return original;
        }
    }

    // Use the normal off-thread capture, signal detection and real-time PCM
    // pacer. The only input is a pinned clip, with silence between requests.
    sealed class Replay(byte[][] clips,RtcAcceptance test) : MicrophoneInput
    {
        readonly ManualResetEvent stop=new(false);
        Thread? thread;
        internal int Requested;
        internal long ClipStart,ClipEnd;
        protected override void Start()
        {
            thread=new Thread(Produce) { IsBackground=true,Name="RTC fixture audio" };
            thread.Start();
        }
        protected override void Stop()
        {
            stop.Set();
            thread?.Join();
            stop.Dispose();
        }
        void Produce()
        {
            try
            {
                var silence=new byte[1280];
                long due=test.clock.ElapsedMilliseconds;
                int turn=0,offset=0;
                while(!stop.WaitOne(0))
                {
                    var requested=Volatile.Read(ref Requested);
                    if(requested>turn)
                    {
                        offset=0;
                        turn=requested;
                        Interlocked.Exchange(ref ClipStart,test.clock.ElapsedMilliseconds);
                        test.Log($"turn={turn} synthetic audio starts");
                    }
                    var block=silence;
                    if(turn>0 && offset<clips[turn-1].Length)
                    {
                        var clip=clips[turn-1];
                        block=new byte[silence.Length];
                        int count=Math.Min(block.Length,clip.Length-offset);
                        Array.Copy(clip,offset,block,0,count);
                        offset+=count;
                        if(offset==clip.Length)
                        {
                            Interlocked.Exchange(ref ClipEnd,test.clock.ElapsedMilliseconds+count/32);
                            test.Log($"turn={turn} final speech block");
                        }
                    }
                    Capture(block);
                    due+=40;
                    if(stop.WaitOne((int)Math.Clamp(due-test.clock.ElapsedMilliseconds,0,40))) break;
                }
            }
            catch(Exception error) { Stopped(error); }
        }
    }
}
