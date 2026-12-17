using Groundfly.Core;
using System.Net;
using System.Text;
using System.Text.Json;

static class DecisionTests
{
    const string BaseUrl = "https://test-only.cn-beijing.maas.aliyuncs.com/compatible-mode/v1";
    const string Before = """{"model":"decision-model","answers":{"risk":{"type":"score","score":0.92,"confidence":0.81},"needs_replan":{"type":"noul","noul":0.025}},"usage":{"input_tokens":125}}""";
    const string After = """{"model":"decision-model","answers":{"step_done":{"type":"noul","noul":0.99},"needs_replan":{"type":"noul","noul":0.01}}}""";
    const string Target = """{"model":"decision-model","answers":{"target":{"type":"choice","choice":"c2","confidence":0.93,"probabilities":{"c1":0.07,"c2":0.91,"none":0.02}}}}""";
    static readonly byte[] Jpeg = [255,216,255,217];
    static readonly DecisionInput Pre = new(DecisionStage.Before, "勾选 移到明天", [Jpeg]);
    static readonly DecisionInput Post = new(DecisionStage.After, "点击 预览", [Jpeg,Jpeg]);
    static readonly DecisionInput Pick = new(DecisionStage.Target, "预览", [Jpeg], "第二行的预览", ["第一行","第二行"]);

    sealed class MockHandler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Count++;
            return respond(message, token);
        }
    }

    static Task<HttpResponseMessage> Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });

    public static async Task Run(Action<bool,string> check)
    {
        var options = new DashScopeOptions(baseUrl: BaseUrl);
        var speech = Pre with { Spoken = true, Request = "请改期" };
        var spokenReply = Before.Replace("\"answers\":{", "\"answers\":{\"addressed_to_agent\":{\"type\":\"noul\",\"noul\":0.99},\"intent_complete\":{\"type\":\"noul\",\"noul\":0.97},");
        static DecisionResult Decode(DecisionInput input, string reply) => DecisionProtocol.Parse(input,Encoding.UTF8.GetBytes(reply));
        var predicate = new DecisionInput(DecisionStage.Check,"页面是否明确显示任务完成？",[Jpeg],"查看进度");
        const string answer = """{"model":"decision-model","answers":{"check":{"type":"noul","noul":0.94}}}""";
        using (var body=JsonDocument.Parse(DecisionProtocol.Encode(predicate)))
        {
            var single=body.RootElement.GetProperty("questions").EnumerateObject().Single();
            check(single.Name=="check" && single.Value.GetProperty("instructions").GetString()==predicate.Step &&
                body.RootElement.GetProperty("images").GetArrayLength()==1,"one visual question with exactly one frame");
        }
        try { Decode(predicate,"""{"error":{"code":"insufficient_quota"}}"""); check(false,"unexpected service success"); }
        catch (InvalidDataException ex) { check(ex.Data[nameof(FailureKind)] is FailureKind.BillingOrLimit,"a quota error in an HTTP success still stops comparison"); }
        var checkedAnswer=Decode(predicate,answer);
        check(checkedAnswer.Check==.94 && !checkedAnswer.Verified && !checkedAnswer.SupportsPreview(false) &&
            checkedAnswer.Target==null,"a short check has no authority to advance an action");
        foreach (var badCheck in new[]{Before,After,Target,answer.Replace("0.94","2"),answer.Replace("0.94","true")})
        {
            try { Decode(predicate,badCheck); check(false,"accepted malformed predicate"); }
            catch (InvalidDataException) { check(true,"reject wrong type, count or value in predicate"); }
        }
        check(Decode(Pre, Before) is { Tokens:125 } before && before.SupportsPreview(false) &&
            !before.SupportsPreview(true), "a typed result cannot promote incomplete speech");
        check(Decode(speech, spokenReply).SupportsPreview(true) &&
            !Decode(speech,spokenReply.Replace("0.99","0.50")).SupportsPreview(true), "background speech requires review");
        check(Decode(Post, After).Verified && !Decode(Post, After.Replace("0.99","0.51")).Verified, "uncertain results are not success");
        check(Decode(Post, After.Replace("0.01","0.9")) is { NeedsNewPlan:true, Verified:false }, "stale beats success");
        check(Decode(Pick, Target).Target == 1 && Decode(Pick, Target.Replace("0.93", "0.50")).Target == null,
            "confident choice only among local candidates");
        check(!Decode(Pre, Before.Replace("0.92","3.5")).SupportsPreview(false), "risk removes automatic eligibility");
        foreach (var (input,reply) in new[] {
            (Pick, Target.Replace("\"choice\":\"c2\"", "\"choice\":\"c3\"")), (Pick, Target.Replace("0.91","0.11")),
            (Pre, Before.Replace("0.92","5")), (Pre, Before.Replace("0.92","1e9999")),
            (Pre, Before.Replace("0.81","-0.1")), (Pre, Before.Replace("0.025","null")),
            (Pre, Before.Replace("noul","predicate")), (Pre, Before.Replace("0.025","0.01,\"noul\":1")),
            (Post, Before), (Pre, After), (speech, Before), (Pre, Before.Replace("decision-model","other")),
            (Post, After.Replace("0.99","2")), (Post, After.Replace("\"answers\":{","\"answers\":{\"extra\":{},")) })
        {
            bool invalid = false;
            try { Decode(input,reply); } catch (InvalidDataException) { invalid=true; }
            check(invalid,"reject untrusted or unmatched decision");
        }

        var ok = new MockHandler(async (req, ct) =>
        {
            check(req.Method == HttpMethod.Post && req.RequestUri?.AbsoluteUri == BaseUrl + "/systemone" &&
                req.Headers.Authorization?.Scheme == "Bearer", "dedicated HTTPS System One endpoint");
            using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            var root = body.RootElement;
            check(root.GetProperty("model").GetString() == "decision-model" &&
                root.GetProperty("images")[0].GetProperty("data_base64").GetBytesFromBase64().SequenceEqual(Jpeg) &&
                !root.ToString().Contains("mock-secret"), "raw JPEG in request with key only in header");
            var questions = root.GetProperty("questions");
            if (questions.TryGetProperty("addressed_to_agent",out _))
            {
                check(questions.EnumerateObject().Count()==4, "speech and risk share one request");
                return await Reply(spokenReply);
            }
            if (questions.TryGetProperty("target", out var target))
            {
                check(target.GetProperty("criteria").TryGetProperty("none",out _), "explicit abstention");
                return await Reply(Target);
            }
            if (questions.TryGetProperty("step_done",out _))
            {
                check(root.GetProperty("images").GetArrayLength()==2, "before and after frames");
                return await Reply(After);
            }
            return await Reply(Before);
        });
        using var good = new HttpClient(ok);
        var client = new BailianDecider(options,"mock-secret",good,TimeSpan.FromSeconds(3));
        foreach (var req in new[]{Pre,Post,Pick,speech,Pre,Pre,Pre,Pre})
            check(await client.DecideAsync(req,default) != null, "mock decision response accepted");
        check(await client.DecideAsync(Pre,default)==null && ok.Count == BailianDecider.Limit, "hard call budget");
        bool rejected=false;
        try { _ = new BailianDecider(new DashScopeOptions(), "mock-secret",good, TimeSpan.FromSeconds(1)); }
        catch (ArgumentException) {rejected=true;}
        check(rejected, "no decision uploads to an unspecified workspace");
        foreach (var status in new[] { HttpStatusCode.BadGateway, HttpStatusCode.Redirect, HttpStatusCode.OK,
            HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests })
        {
            var handler = new MockHandler((_,_)=>Reply("do not echo", status));
            using var bad = new HttpClient(handler);
            var api = new BailianDecider(options,"mock-secret",bad,TimeSpan.FromSeconds(2));
            bool hard = false;
            try { check(await api.DecideAsync(Pre,default)==null,"decision service error stays unverified"); }
            catch (InvalidDataException e) { hard = ProviderErrors.Explain(e)!=null && !e.ToString().Contains("do not echo"); }
            check(hard == (status is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests) &&
                await api.DecideAsync(Post,default)==null && handler.Count==1,"do not retry a failed review");
        }
        foreach (var cancel in new[] {false,true})
        {
            using var interrupted = new CancellationTokenSource();
            using var slow = new HttpClient(new MockHandler(async (_,ct) => {
                await Task.Delay(Timeout.Infinite,ct);
                return await Reply(After);
            }));
            var api = new BailianDecider(options,"mock-secret",slow,TimeSpan.FromMilliseconds(cancel ? 3000 : 50));
            var task = api.DecideAsync(Post,interrupted.Token);
            check(await api.DecideAsync(Pre,default)==null, "one decision at a time");
            if (cancel) interrupted.Cancel();
            bool caught=false;
            try { check(await task == null, "timeout earns no approval"); }
            catch(OperationCanceledException) { caught = true; }
            check(caught==cancel, "caller cancellation preserved across a network wait");
        }
    }
}
