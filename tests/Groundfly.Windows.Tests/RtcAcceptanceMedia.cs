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
        string? lastVAD;
        bool stopped,answered;
        readonly HashSet<string> confirmedInputs=[];
        internal int BoundInputs;
        // Count each input once, independently of the planner. The server
        // can supply a buffer commit, a matching audio message, or both.
        void Confirm(string? id,bool message)
        {
            if(answered || id==null || id!=lastVAD || message && !stopped || !confirmedInputs.Add(id)) return;
            Interlocked.Increment(ref BoundInputs);
            test.Log(message ? "input acknowledged by user audio item" : "input acknowledged by buffer commit");
        }
        internal int AudioBlocks, Frames, Starts, Commits, Receipts;
        internal long HeardAt,StoppedAt;
        int offers,answers,sessions,updates,acks;
        JsonElement desktopConfig;
        internal bool Restored => Volatile.Read(ref acks)==3 && Volatile.Read(ref updates)==3 &&
            Volatile.Read(ref sessions)==1 && Volatile.Read(ref offers)==1 && Volatile.Read(ref answers)==1;
        public ValueTask DisposeAsync()=>host.DisposeAsync();

        // Compare local schema values only. Never emit instructions, media,
        // credentials, remote event bodies or tool arguments to the console.
        void Configuration(JsonElement session)
        {
            int index=Interlocked.Increment(ref updates);
            Require(Volatile.Read(ref acks)==index-1 && index is >=1 and <=3);
            var tools=session.GetProperty("tools").EnumerateArray()
                .Select(tool=>tool.GetProperty("function").GetProperty("name").GetString()).ToArray();
            if(index==1)
            {
                Require(tools.SequenceEqual(["propose_steps"]));
                desktopConfig=session.Clone();
            }
            else
            {
                Require(session.EnumerateObject().Select(p=>p.Name).Order()
                    .SequenceEqual(["instructions","modalities","tools"]));
                if(index==2)
                    Require(tools.SequenceEqual(["propose_steps","control_task","answer_user"]));
                else
                    Require(Volatile.Read(ref Receipts)==4 && test.taskReceipts==15 &&
                        session.EnumerateObject().All(p=>JsonElement.DeepEquals(p.Value,desktopConfig.GetProperty(p.Name))));
            }
            test.Log($"session configuration sent index={index} tools={tools.Length}");
        }

        void Acknowledged(JsonElement packet)
        {
            int index=Interlocked.Increment(ref acks);
            Require(index==Volatile.Read(ref updates));
            test.Log($"session configuration acknowledged index={index}");
            if(index!=3) return;
            if(!packet.TryGetProperty("session",out var server))
            {
                test.Log("desktop reset acknowledgment has no session echo");
                return;
            }
            // The real event reader decides whether to accept this ack.
            bool Matches(string key)=>server.ValueKind==JsonValueKind.Object &&
                (!server.TryGetProperty(key,out var value) || JsonElement.DeepEquals(value,desktopConfig.GetProperty(key)));
            test.Log($"desktop reset compatible tools={Matches("tools")} instructions={Matches("instructions")} "+
                $"modalities={Matches("modalities")}");
        }

        public async Task SendPixelsAsync(int id,ReadOnlyMemory<byte> bgrx,int width,int height,long stamp,CancellationToken ct)
        {
            await host.SendPixelsAsync(id,bgrx,width,height,stamp,ct).ConfigureAwait(false);
            int count=Interlocked.Increment(ref Frames);
            if(count==1) test.Log("first client pixels posted to WebView2");
            if(test.webTrial && count<=85) test.Log($"outgoing_frame={count} pcm_blocks={Volatile.Read(ref AudioBlocks)}");
        }
        public Task SendAsync(string envelope,CancellationToken ct)
        {
            using var message=JsonDocument.Parse(envelope);
            var data=message.RootElement;
            switch(data.GetProperty("type").GetString())
            {
                case "answer":
                    if(test.taskTrial) Require(Interlocked.Increment(ref answers)==1);
                    test.Log("signaling answer accepted");
                    break;
                case "audio":
                    if(Interlocked.Increment(ref AudioBlocks)==1) test.Log("first PCM block sent to WebView2");
                    break;
                case "event":
                    using(var body=JsonDocument.Parse(data.GetProperty("json").GetString()!))
                    {
                        var packet=body.RootElement;
                        if(test.webTrial && packet.GetProperty("type").GetString()=="response.create")
                            test.Log($"create_on_peer turn={Volatile.Read(ref test.webTurn)} receipts={Receipts}");
                        if(test.taskTrial && packet.GetProperty("type").GetString()=="session.update")
                            Configuration(packet.GetProperty("session"));
                        if(test.taskTrial && packet.GetProperty("type").GetString()=="response.create")
                        {
                            if(Restored)
                            {
                                Require(Receipts==5 && Interlocked.Increment(ref test.guideSummaries)==1);
                                test.Log("desktop guide summary requested");
                            }
                            else test.Log("task continuation requested count="+Interlocked.Increment(ref test.taskRequests));
                        }
                        if(packet.GetProperty("type").GetString()=="conversation.item.create")
                        {
                            using var result=JsonDocument.Parse(packet.GetProperty("item").GetProperty("output").GetString()!);
                            if(test.webTrial)
                            {
                                if(result.RootElement.TryGetProperty("current_view",out var view))
                                {
                                    test.Log("fresh_view_attached=true");
                                    if(Volatile.Read(ref test.webTurn) is 3 or 4)
                                        test.AnalyzeVisibleTargets(view);
                                }
                                test.Log("desktop_tool_outcome="+(result.RootElement.GetProperty("outcome").GetString() is
                                    "Done" or "Stopped" or "Rejected" or "Stale" or "Resumed" ?
                                    result.RootElement.GetProperty("outcome").GetString() : "other"));
                                if(Volatile.Read(ref Receipts)==0)
                                    Require(result.RootElement.GetProperty("outcome").GetString()=="Done");
                            }
                            else if(test.taskTrial)
                                test.CheckTaskReceipt(packet.GetProperty("item"),result.RootElement,Volatile.Read(ref Receipts)+1);
                            else
                            {
                                var expected=Volatile.Read(ref Receipts)==0 ? "Done" : "Pointed";
                                Require(result.RootElement.GetProperty("outcome").GetString()==expected);
                            }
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
                case "ready" or "offer":
                    if(test.taskTrial && data.GetProperty("type").GetString()=="offer")
                        Require(Interlocked.Increment(ref offers)==1);
                    test.Log("peer="+data.GetProperty("type").GetString());
                    break;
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
                                lastVAD=packet.RootElement.GetProperty("item_id").GetString();
                                stopped=answered=false;
                                break;
                            case "input_audio_buffer.speech_stopped":
                                stopped=packet.RootElement.GetProperty("item_id").GetString()==lastVAD;
                                Interlocked.Exchange(ref StoppedAt,test.clock.ElapsedMilliseconds);
                                break;
                            case "conversation.item.created" when packet.RootElement.TryGetProperty("item",out var item):
                                if(item.ValueKind!=JsonValueKind.Object) return original;
                                bool Field(string name,string? target) => target!=null && item.TryGetProperty(name,out var f) &&
                                    f.ValueKind==JsonValueKind.String && f.GetString()==target;
                                if(Field("type","message") && Field("role","user") && Field("id",lastVAD) &&
                                    (!item.TryGetProperty("status",out _) || Field("status","completed")) &&
                                    item.TryGetProperty("content",out var parts) && parts.ValueKind==JsonValueKind.Array &&
                                    parts.GetArrayLength()==1 && parts[0].ValueKind==JsonValueKind.Object &&
                                    parts[0].TryGetProperty("type",out var type) && type.ValueKind==JsonValueKind.String &&
                                    type.GetString()=="input_audio") Confirm(lastVAD,true);
                                return original;
                            case "input_audio_buffer.committed":
                                Interlocked.Increment(ref Commits);
                                Confirm(packet.RootElement.GetProperty("item_id").GetString(),false);
                                break;
                            case "response.created": answered=true; break;
                            case "session.created" or "session.updated" or "error" or
                                "response.function_call_arguments.done" or "response.done": break;
                            default: return original;
                        }
                        test.Log("server="+kind);
                        if(test.webTrial)
                        {
                            if(kind=="session.created") Require(Interlocked.Increment(ref sessions)==1);
                            if(kind=="input_audio_buffer.speech_started")
                                Require(Starts<=4 && Starts==Volatile.Read(ref test.webTurn));
                            if(kind=="response.done" && Volatile.Read(ref test.webTask)==0)
                                test.CheckWebProposal(packet.RootElement.GetProperty("response"),Starts,BoundInputs,Receipts);
                            else if(kind=="response.done")
                                test.CheckWebTask(packet.RootElement.GetProperty("response"));
                            if(kind=="error") test.Log("server_error="+Rejection(packet.RootElement));
                        }
                        if(test.taskTrial && kind=="session.created") Require(Interlocked.Increment(ref sessions)==1);
                        if(test.taskTrial && kind=="session.updated") Acknowledged(packet.RootElement);
                        if(test.taskTrial && kind=="error")
                            test.Log("task rejection class="+Rejection(packet.RootElement));
                        if(test.taskTrial && kind=="response.function_call_arguments.done")
                            test.TraceTaskTool(packet.RootElement);
                    }
                    break;
                case "failed":
                    var reason=RealtimeResponse.Str(data,"reason");
                    test.Log("peer_failed="+(reason is "channel_closed" or "channel_error" or "audio_backlog" or "audio_writer_stalled"
                        or "invalid_event" or "disconnected" or "audio_output_unavailable" or "media_before_ready"
                        or "audio_failed" or "video_failed" or "event_failed" or "suspension_failed"
                        or "unknown_command" or "invalid_ticket" ? reason : "other"));
                    break;
                case "stopped": test.Log("peer_stopped"); break;
                default: test.Log("unrecognized peer event"); break;
            }
            return original;
        }

        // Classify locally, even when a provider embeds the input or a call ID
        // in its explanation. Only these fixed labels may leave the process.
        static string Rejection(JsonElement packet)
        {
            if(!packet.TryGetProperty("error",out var error)) return "unknown";
            var detail=(error.ValueKind==JsonValueKind.Object
                ? string.Join(" ",error.EnumerateObject()
                    .Where(p=>p.Name is "type" or "code" or "param" or "message" or "status")
                    .Select(p=>p.Value.ToString()))
                : error.ToString()).ToLowerInvariant().Replace('_',' ');
            bool Has(params string[] patterns)=>patterns.Any(s=>detail.Contains(s,StringComparison.Ordinal));
            if(Has("rate limit","quota","billing","balance","欠费","限流")) return "quota_or_limit";
            if(Has("image","jpeg","video","picture","frame","图片","图像"))
            {
                if(Has("length","large","exceed","too big","size","大小")) return "image_size";
                if(Has("decode","corrupt","format","base64","编码")) return "image_encoding";
                if(Has("empty","no image","missing","not found","未收到","没有")) return "image_missing";
                if(Has("too many","maximum","频率","interval","second","frequency","fps")) return "image_cadence";
                if(Has("audio","音频","voice"))
                {
                    if(Has("append image before append audio","image before audio")) return "image_precedes_audio";
                    if(Has("before","first","prior","先","之前")) return "media_prerequisite";
                    if(Has("after","following","之后")) return "media_sequence";
                    if(Has("buffer","append","pcm","输入")) return "media_input";
                    if(Has("commit","final","end","vad")) return "media_boundary";
                    return "audio_and_image";
                }
                if(Has("前","after","before")) return "image_sequence";
                if(Has("resolution","width","height","pixels","分辨率")) return "image_dimensions";
                return "image_other";
            }
            if(Has("active response","response in progress","already responding")) return "response_busy";
            if(Has("tool","function call","call id","工具"))
            {
                if(Has("unknown call","no matching","not found","does not exist","not exist","not recognized",
                    "no corresponding","不存在","未找到")) return "unmatched_call";
                if(Has("duplicate","already answered","already processed","already provided","重复")) return "duplicate_output";
                if(Has("missing output","without output","no output","pending","unanswered","must be followed",
                    "did not have response","没有返回")) return "pending_output";
                if(Has("preceding","preceeding","previous","must follow","must be a response","immediately after",
                    "out of order","顺序")) return "output_order";
                if(Has("call id","callid")) return "call_reference";
                if(Has("function call output","tool output","tool result")) return "output_format";
                if(Has("schema","arguments","parameters")) return "tool_schema";
                return "tool_other";
            }
            if(Has("conversation.item.create")) return "item_rejected";
            if(Has("response.create")) return "response_rejected";
            if(Has("invalid","unsupported","parameter","参数")) return "invalid_request";
            return "unknown";
        }
    }

    // Use the normal off-thread capture, signal detection and real-time PCM
    // pacer. The only input is a pinned clip, with silence between requests.
    sealed class Replay(byte[][] clips,RtcAcceptance test) : MicrophoneInput
    {
        readonly ManualResetEvent stop=new(false);
        Thread? thread;
        internal int Requested,DeviceStarts,DeviceStops;
        internal long ClipStart,ClipEnd;
        protected override void Start()
        {
            Interlocked.Increment(ref DeviceStarts);
            thread=new Thread(Produce) { IsBackground=true,Name="RTC fixture audio" };
            thread.Start();
        }
        protected override void Stop()
        {
            Interlocked.Increment(ref DeviceStops);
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
