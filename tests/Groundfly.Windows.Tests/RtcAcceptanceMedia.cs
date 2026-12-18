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
                    Require(tools.SequenceEqual(["propose_steps","control_task"]));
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
            if(test.scaledTrial)
            {
                // Scale only the transport copy. Do not crop or modify any
                // scene contents, timestamps, capture or action evidence.
                Require(test.openTrial && width==1024 && height==768);
                var raw=System.Windows.Media.Imaging.BitmapSource.Create(width,height,96,96,
                    System.Windows.Media.PixelFormats.Bgra32,null,bgrx.ToArray(),width*4);
                var scaled=new System.Windows.Media.Imaging.TransformedBitmap(raw,
                    new System.Windows.Media.ScaleTransform(0.625,0.625));
                var view=new System.Windows.Media.Imaging.FormatConvertedBitmap(scaled,
                    System.Windows.Media.PixelFormats.Bgra32,null,0);
                width=view.PixelWidth; height=view.PixelHeight;
                Require(width==640 && height==480);
                var packed=new byte[width*height*4];
                view.CopyPixels(packed,width*4,0);
                bgrx=packed;
            }
            if(test.openTrial && Volatile.Read(ref Frames)<10) InspectFrame(bgrx.Span,width,height);
            await host.SendPixelsAsync(id,bgrx,width,height,stamp,ct).ConfigureAwait(false);
            if(Interlocked.Increment(ref Frames)==1) test.Log("first client pixels posted to WebView2");
        }
        // Only classify contrast and whether the sampled pixels change. Never
        // serialize or log pixel values, colors, fingerprints or screenshots.
        int? lastSample;
        void InspectFrame(ReadOnlySpan<byte> bgrx,int width,int height)
        {
            Require(bgrx.Length==width*height*4);
            int low=255,high=0,color=0;
            var sample=new HashCode();
            for(int i=0;i<bgrx.Length;i+=4*101)
            {
                int light=(bgrx[i]+bgrx[i+1]*2+bgrx[i+2])/4;
                low=Math.Min(low,light);
                high=Math.Max(high,light);
                if(light>=12) color++;
                sample.Add(light);
            }
            int stamp=sample.ToHashCode();
            test.Log($"source_pixels_before_RtcHost={width}x{height} black={high<12} mostly_black={color<width*height/1010} "+
                $"flat={high-low<12} changed={lastSample!=null && lastSample!=stamp}");
            lastSample=stamp;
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
                            if(test.taskTrial)
                                test.CheckTaskReceipt(packet.GetProperty("item"),result.RootElement,Volatile.Read(ref Receipts)+1);
                            else
                            {
                                var expected=test.openTrial || Volatile.Read(ref Receipts)==0 ? "Done" : "Pointed";
                                if (test.openTrial)
                                {
                                    var raw=result.RootElement.GetProperty("outcome").GetString();
                                    test.Log("tool_result="+(Enum.TryParse<Outcome>(raw,out var outcome) ? outcome.ToString() : "Invalid"));
                                }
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
                        if(test.openTrial && kind=="response.done")
                            test.CheckOpenProposal(packet.RootElement.GetProperty("response"),Starts,BoundInputs,Receipts);
                        if(test.taskTrial && kind=="session.created") Require(Interlocked.Increment(ref sessions)==1);
                        if(test.taskTrial && kind=="session.updated") Acknowledged(packet.RootElement);
                        if(test.openTrial && kind=="error")
                            test.Log("open rejection class="+OpenRejection(packet.RootElement));
                        if(test.taskTrial && kind=="error")
                            test.Log("task rejection class="+Rejection(packet.RootElement));
                        if(test.taskTrial && kind=="response.function_call_arguments.done")
                            test.TraceTaskTool(packet.RootElement);
                    }
                    break;
                default: test.Log("unrecognized peer event"); break;
            }
            return original;
        }

        // Classify locally, even when a provider embeds the input or a call ID
        // in its explanation. Only these fixed labels may leave the process.
        static string OpenRejection(JsonElement packet)
        {
            // Some signaling gateways return the error at the top level or
            // place a structured provider reason in a nested field.
            bool nested=packet.TryGetProperty("error",out var error);
            var detail=(nested ? error : packet).ToString().ToLowerInvariant().Replace('_',' ');
            bool Has(params string[] patterns)=>patterns.Any(s=>detail.Contains(s,StringComparison.Ordinal));
            string category=Has("quota","throttl","balance","concurrency","limit exceed","rate limit","billing",
                    "insufficient","欠费","限流","arrear","额度","payment") ? "quota_or_limit" :
                Has("moderation","inappropriate","sensitive","safety","inspection","content filter","policy") ? "content_filter" :
                Has("auth","workspace","permission","forbidden","access denied") ? "permission" :
                Has("timeout","timed out","deadline","超时") ? "timeout" :
                Has("webrtc","connection","socket","network","closed","transport","peer","disconnect") ? "transport" :
                Has("internal","service unavailable","server error","overload","busy","backend","upstream") ? "service" :
                Has("image","video","resolution","frame","jpeg") ? "vision" :
                Has("audio","vad","pcm","voice","speech","silence") ? "audio" :
                Has("input","output","decod","encode","transcod","codec") ? "media" :
                Has("model","inference","generat","algorithm") ? "inference" :
                Has("session","expired") ? "session" : Rejection(packet);
            // Probe known categories only. Never include values or other
            // substrings of an error response, even if it resembles a number.
            string[] words=["frame","keyframe","key frame","i frame","drop","missing","empty","no frame","no video",
                "no valid","no available","not found","not enough","not received","not available","too many","few",
                "count","number","length","duration","minimum","min ","max ","less","short","exceed","large","small",
                "first","last","fps","interval","rate","frequency","timestamp","buffer","range","chunk","bytes","size",
                "pixel","width","height","resolution","screen","image","video","audio","speech","sound","voice","vad",
                "media","stream","stopped","silence","timeout","wait","detect","black","white","frozen","freeze","static",
                "duplicate","same","repeat","quality","channel","codec","h264","vp8","decode","encode","format","base64",
                "input","output","content","filter","safety","policy","request","service","model","internal","invalid",
                "append","before","after","expected","started","end","commit","buffered","clear","order","precede","require",
                "cancel","unsupported","busy","limit","quota","billing","balance","permission","forbidden","auth",
                "画面","视频","图像","帧","时长","超时","分辨率","大小","长宽","黑屏","不足","无效","限流","欠费","配额"];
            string[] codes=["400","401","402","403","408","409","413","415","422","429","500","502","503","504"];
            var probe=string.Join(",",words.Where(word=>Has(word)));
            var code=nested && error.ValueKind==JsonValueKind.Object && error.TryGetProperty("code",out var c) &&
                codes.Contains(c.ToString()) ? codes.Single(x=>x==c.ToString()) : "other";
            string limits="";
            if(nested && error.ValueKind==JsonValueKind.Object)
            {
                foreach(var field in error.EnumerateObject())
                {
                    if(field.Name is not ("type" or "message" or "code" or "param" or "status" or "detail" or "reason")) continue;
                    var value=field.Value.ToString().ToLowerInvariant();
                    if(!value.Contains("max") || !value.Contains("frame") || !value.Contains("length")) continue;
                    string[] allowed=["256","512","640","768","1024","1280","2048","4096","8192","16384",
                        "32768","65535","65536","102400","128000","131072","192000","194560","196608","200000",
                        "204800","256000","262144","307200","512000","524288","786432","1000000","1048576",
                        "2097152","3145728","4194304","8388608","16777216"];
                    string[] units=["byte","pixel","dimension","length","width","height","kb","kib","mb","mib",
                        "payload","packet","channel","websocket","exceed","larger","longer","size","limit"];
                    var found=System.Text.RegularExpressions.Regex.Matches(value,@"[0-9]+")
                        .Select(m=>m.Value).ToHashSet(StringComparer.Ordinal);
                    limits=" fixed_units="+string.Join(",",units.Where(u=>value.Contains(u)))+
                        " fixed_limits="+string.Join(",",allowed.Where(found.Contains));
                    break;
                }
            }
            bool imageFirst=Has("append image before append audio","append image before audio");
            return (nested ? "nested_" : "envelope_")+category+" fixed_status="+code+" fixed_flags="+probe+
                " image_before_audio="+imageFirst+limits;
        }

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
