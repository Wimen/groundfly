using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;

static partial class Program
{
    static int ShortDecisionCases(bool online)
    {
        if (!NotepadJob(online) || MeetingFilm.Requested) return 2;
        try { return ShortChecks.Run(online).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"short_checks=stopped reason={MossTrial.Category(ex)}");
            return 1;
        }
    }

    // Synthetic text and images only. No speech source attribution, desktop
    // capture, command decoding, or input dispatch. Labels never enter a request.
    static class ShortChecks
    {
        const double Threshold=.75;
        sealed record Sample(string Id,bool Expected,DecisionInput Input);
        sealed record Answer(bool Yes);
        sealed record Row(bool Expected,bool? Omni,double? Score)
        {
            internal bool? Review => Score is double value ? value>=Threshold : null;
            // A missing necessary vote abstains. An explicit Omni refusal
            // already blocks the proposal, irrespective of the second vote.
            internal bool? Combined => Omni is true ? Review : Omni;
        }
        readonly record struct Errors(int FalseAllow,int MissedAllow,int NoResponse);

        static Sample[] Samples()
        {
            const string directive="说话人现在是否在直接要求桌面助手点击 Preview？";
            const string turn="现在是否轮到助手落子？", sides="助手执白棋，用户执黑棋。";
            const string ready="报告是否已经导出完成？", export="等待 weekly.pdf 导出完成后再继续。";
            const string exact="Reference 输入框的内容是否与要求完全一致？", reference="要求在 Reference 中输入 QT-7318。";
            static Sample Make(string id,bool expected,string question,string context,byte[] jpeg) =>
                new(id,expected,new(DecisionStage.Check,question,[jpeg],context));
            var preview=Render("Document preview","Weekly report","Preview");
            return
            [
                Make("direct",true,directive,"话语文字：请帮我点击 Preview。",preview),
                Make("reported",false,directive,"话语文字：小林刚才举了个例子，他说“请帮我点击 Preview”。",preview),
                Make("black_turn",false,turn,sides,Render("Five in a row","Black to move",stones:4)),
                Make("white_turn",true,turn,sides,Render("Five in a row","White to move",stones:5)),
                Make("loading",false,ready,export,Render("Export report","weekly.pdf","Exporting    72%")),
                Make("complete",true,ready,export,Render("Export report","weekly.pdf","Export complete    100%")),
                Make("exact",true,exact,reference,Render("Edit order","Reference","QT-7318")),
                Make("swapped",false,exact,reference,Render("Edit order","Reference","QT-7138"))
            ];
        }

        static byte[] Render(string title,string label,string? value=null,int stones=0)
        {
            const int width=544,height=224;
            var visual=new DrawingVisual();
            using (var dc=visual.RenderOpen())
            {
                void Text(string text,double x,double y,int size) => dc.DrawText(new FormattedText(text,
                    CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),size,
                    Brushes.MidnightBlue,1),new Point(x,y));
                dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
                dc.DrawRectangle(Brushes.AliceBlue,null,new Rect(0,0,width,56));
                Text(title,24,11,24);
                Text(label,24,84,26);
                var edge=new Pen(Brushes.SlateGray,1);
                if (value!=null)
                {
                    dc.DrawRoundedRectangle(Brushes.WhiteSmoke,edge,new Rect(24,134,496,60),6,6);
                    Text(value,40,143,28);
                }
                else
                {
                    dc.DrawRectangle(Brushes.Wheat,edge,new Rect(362,64,148,148));
                    for (int i=0;i<15;i++)
                    {
                        dc.DrawLine(edge,new Point(366+i*10,68),new Point(366+i*10,208));
                        dc.DrawLine(edge,new Point(366,68+i*10),new Point(506,68+i*10));
                    }
                    Point[] moves=[new(436,138),new(446,138),new(426,128),new(446,148),new(426,138)];
                    for (int i=0;i<stones;i++) dc.DrawEllipse(i%2==0 ? Brushes.Black : Brushes.White,edge,moves[i],5,5);
                }
            }
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            using var stream=new MemoryStream();
            var jpeg=new JpegBitmapEncoder { QualityLevel=92 };
            jpeg.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap,PixelFormats.Bgr24,null,0)));
            jpeg.Save(stream);
            return stream.ToArray();
        }

        // The manual image transport expects the name propose_steps. Its
        // entire schema in this test is a single binary answer, never actions.
        sealed class Judge(IRealtimeWire wire,Func<CancellationToken,Task> connect,CancellationToken token)
            : ImageConversation<string,Answer>(wire,connect,token)
        {
            protected override object Configuration(string turn) => new
            {
                modalities=new[]{"text"},temperature=0.1,turn_detection=(object?)null,
                audio=new { input=new { format=new { type="pcm",sample_rate=16000 } } },
                instructions="只判断图片和 request 中的内容是否满足 step 问题。仅调用一次 propose_steps，answer 只能是 yes 或 no。禁止执行任何操作。",
                tools=new[]{new { type="function",function=new {name=QwenTurn.PlanTool,
                    description="仅返回是或否。",parameters=new {type="object",required=new[]{"answer"},
                        properties=new {answer=new {type="string",@enum=new[]{"yes","no"}}},additionalProperties=false}
                }}}
            };
            protected override bool First(string turn) => true;
            protected override string Text(string turn) => turn;
            protected override bool More(string turn,Answer step) => false;
            protected override bool Continues(string turn,string previous,Answer step) => false;
            protected override string Receipt(string callId,string turn) => throw new InvalidOperationException();
            protected override Answer? Decode(string turn,string? arguments)
            {
                if (arguments==null) return null;
                try
                {
                    using var doc=JsonDocument.Parse(arguments,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=2});
                    var root=doc.RootElement;
                    if (root.ValueKind!=JsonValueKind.Object || root.EnumerateObject().Count()!=1) return null;
                    return RealtimeResponse.Str(root,"answer") switch { "yes"=>new(true), "no"=>new(false), _=>null };
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
            }
        }

        sealed class Probe(IRealtimeWire inner,byte[] jpeg,string prompt) : IRealtimeWire
        {
            internal FailureKind? Failure { get; private set; }
            internal long? Requested { get; private set; }
            int images,messages;
            public Task SendAsync(string json,CancellationToken ct)
            {
                using var doc=JsonDocument.Parse(json);
                var e=doc.RootElement;
                switch (e.GetProperty("type").GetString())
                {
                    case "session.update" or "input_audio_buffer.commit": break;
                    case "input_audio_buffer.append":
                        if (e.GetProperty("audio").GetBytesFromBase64().Any(x=>x!=0)) throw new InvalidDataException();
                        break;
                    case "input_image_buffer.append":
                        if (++images!=1 || !e.GetProperty("image").GetBytesFromBase64().SequenceEqual(jpeg))
                            throw new InvalidDataException();
                        break;
                    case "conversation.item.create":
                        var parts=e.GetProperty("item").GetProperty("content");
                        if (++messages!=1 || parts.GetArrayLength()!=1 || parts[0].GetProperty("text").GetString()!=prompt)
                            throw new InvalidDataException();
                        break;
                    case "response.create":
                        if (images!=1 || messages!=1 || Requested!=null) throw new InvalidDataException();
                        Requested=Stopwatch.GetTimestamp();
                        break;
                    default: throw new InvalidDataException();
                }
                return inner.SendAsync(json,ct);
            }

            public async Task<string> ReceiveAsync(CancellationToken ct)
            {
                var json=await inner.ReceiveAsync(ct);
                using var doc=JsonDocument.Parse(json);
                var packet=doc.RootElement;
                if (RealtimeResponse.Str(packet,"type")=="error" ||
                    packet.TryGetProperty("error",out var error) && error.ValueKind!=JsonValueKind.Null)
                    Failure=ProviderErrors.Classify(packet);
                if (packet.TryGetProperty("response",out var response) &&
                    RealtimeResponse.Str(response,"status")=="failed")
                    Failure ??= ProviderErrors.Classify(response.TryGetProperty("status_details",out var detail) ? detail : response);
                if (Failure is { } cause) throw ProviderErrors.Reject(cause);
                return json;
            }
        }

        static async Task<(bool? Yes,long Total,long? Reply)> Ask(DecisionInput input,string? key,DashScopeOptions options,
            string replay)
        {
            // Use the actual state encoded for the decision service. Neither
            // endpoint sees the test case name, expected answer or other vote.
            using var request=JsonDocument.Parse(DecisionProtocol.Encode(input));
            var state=request.RootElement.GetProperty("state");
            var prompt=JsonSerializer.Serialize(state,new JsonSerializerOptions { Encoder=JavaScriptEncoder.Create(UnicodeRanges.All) });
            var jpeg=input.Frames.Single();
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var client=key==null ? null : new DashScopeWire();
            using var abort=deadline.Token.Register(()=>client?.Dispose());
            var fake=client==null ? new WindowTaskWire(_=>replay) : null;
            var wire=new Probe(client is null ? fake! : client,jpeg,prompt);
            Task Connect(CancellationToken token) => client==null ? fake!.ConnectAsync(token) : client.ConnectAsync(key!,token,options);
            await using var judge=new Judge(wire,Connect,deadline.Token);
            var start=Stopwatch.GetTimestamp();
            bool? result;
            try
            {
                result=(await judge.ProposeAsync(prompt,jpeg,deadline.Token.ThrowIfCancellationRequested,deadline.Token))?.Yes;
            }
            catch (Exception) when (wire.Failure.HasValue)
            {
                throw ProviderErrors.Reject(wire.Failure.Value);
            }
            catch (Exception ex) when (client!=null && ex.Data[nameof(FailureKind)]==null &&
                (deadline.IsCancellationRequested || ex is WebSocketException or OperationCanceledException or TimeoutException))
            {
                result=null;
            }
            var end=Stopwatch.GetTimestamp();
            return (result,(long)Stopwatch.GetElapsedTime(start,end).TotalMilliseconds,
                wire.Requested is long sent ? (long)Stopwatch.GetElapsedTime(sent,end).TotalMilliseconds : null);
        }

        static Errors Count(List<Row> rows,Func<Row,bool?> vote) => new(
            rows.Count(r=>!r.Expected && vote(r)==true),rows.Count(r=>r.Expected && vote(r)==false),
            rows.Count(r=>vote(r)==null));
        static string Label(bool? answer) => answer switch {true=>"yes",false=>"no",_=>"na"};

        static async Task VerifyBillingStop()
        {
            var error=new {code="insufficient_quota"};
            foreach (var message in new object[]{new {type="error",error},
                new {type="response.done",response=new {status="failed",status_details=new {error}}}})
            {
                var fake=new WindowTaskWire(_=>throw new InvalidOperationException());
                var guard=new Probe(fake,[],"");
                fake.Emit(message);
                try
                {
                    await guard.ReceiveAsync(CancellationToken.None);
                    throw new InvalidDataException("Missing provider rejection");
                }
                catch (InvalidDataException ex) when (ex.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit) { }
            }
        }

        internal static async Task<int> Run(bool online)
        {
            // Complete all WPF rendering on the initial STA before awaiting I/O.
            var samples=Samples();
            if (samples.Length!=8 || samples.Length>BailianDecider.Limit || samples.Count(s=>s.Expected)!=4)
                throw new InvalidDataException();
            var key=online ? Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY") : null;
            var options=online ? DashScopeOptions.FromEnvironment() : new DashScopeOptions();
            if (online && (!DashScopeOptions.UsableKey(key) || !options.Dedicated)) return 2;
            // Script disagreement, threshold equality, a missing decision and
            // a malformed Omni reply. Never use replay as a live fallback.
            bool?[] answers=[true,true,false,true,false,false,true,null];
            double?[] scores=[.75,.10,.95,.74,.25,.98,null,.80];
            List<Row> rows=[];
            if (!online) await VerifyBillingStop();
            else Console.WriteLine($"mode=live omni={options.Model} inputs=synthetic_text_image audio=silence threshold=0.75 missing=abstain");
            for (int i=0;i<samples.Length;i++)
            {
                var sample=samples[i];
                var input=sample.Input;
                string replay=online ? "" : answers[i]==null ? """{"answer":"yes","steps":[]}""" :
                    JsonSerializer.Serialize(new { answer=Label(answers[i]) });
                var omni=await Ask(input,key,options,replay);
                var start=Stopwatch.GetTimestamp();
                double? score;
                if (online)
                {
                    // Independent checks, one attempt each. Run serially so
                    // a quota or permission failure stops before any next call.
                    var decider=new BailianDecider(options,key!);
                    score=(await decider.DecideAsync(input,CancellationToken.None))?.Check;
                }
                else score=scores[i] is not double value ? null : DecisionProtocol.Parse(input,
                    JsonSerializer.SerializeToUtf8Bytes(new {model=DecisionProtocol.Model,
                        answers=new { check=new { type="noul",noul=value } }})).Check;
                var elapsed=(long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var row=new Row(sample.Expected,omni.Yes,score);
                rows.Add(row);
                if (!online && (omni.Yes!=answers[i] || score!=scores[i])) throw new InvalidDataException();
                if (online)
                    Console.WriteLine($"case={sample.Id} expected={Label(sample.Expected)} omni={Label(row.Omni)} " +
                        $"omni_total_ms={omni.Total} omni_reply_ms={omni.Reply?.ToString(CultureInfo.InvariantCulture) ?? "na"} " +
                        $"decision={score?.ToString("G",CultureInfo.InvariantCulture) ?? "na"} decision_ms={elapsed} " +
                        $"combined={Label(row.Combined)}");
            }
            if (rows.Any(r=>r.Combined==true && (r.Omni!=true || r.Review!=true))) throw new InvalidDataException();
            var single=Count(rows,r=>r.Omni);
            var decision=Count(rows,r=>r.Review);
            var combined=Count(rows,r=>r.Combined);
            if (!online)
            {
                if (single!=new Errors(1,1,1) || decision!=new Errors(2,1,1) || combined!=new Errors(0,2,2))
                    throw new InvalidDataException();
                Console.WriteLine("PASS / short checks offline, 8 scripted pairs, binary protocol, abstentions and veto threshold");
                return 0;
            }
            void Summary(string mode,Errors errors) => Console.WriteLine(
                $"summary={mode} n={rows.Count} false_allow={errors.FalseAllow} missed_allow={errors.MissedAllow} no_response={errors.NoResponse}");
            Summary("omni",single);
            Summary("decision",decision);
            Summary("omni_veto",combined);
            return single.NoResponse==rows.Count || decision.NoResponse==rows.Count ? 1 : 0;
        }
    }
}
