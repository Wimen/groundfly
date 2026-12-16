using System.Text.Json;
using Groundfly.Core;

static partial class MossLiveTests
{
    static async Task StudyContracts(Action<bool,string> check)
    {
        static JsonElement Config(MossStudy study) =>
            JsonSerializer.SerializeToElement(MossTurn.Setup(false,false,true,study)).GetProperty("session");
        static JsonElement Tool(JsonElement config) => config.GetProperty("tools")[0];
        static string Prompt(JsonElement config) => config.GetProperty("instructions").GetString()!;
        var baseline=Config(default);
        var concise=new MossStudy(Concise:true);
        var brief=Config(concise);
        var normal=Config(concise with { Normal=true });
        var sync=concise with { Sync=true };
        var paired=Config(sync);
        check(Prompt(brief).Length<Prompt(baseline).Length && Prompt(brief).Contains("省略 target") &&
            JsonElement.DeepEquals(Tool(brief),Tool(baseline)) &&
            JsonElement.DeepEquals(brief.GetProperty("scenario"),baseline.GetProperty("scenario")),
            "MOSS concise desktop trial preserves the action schema and turn setting");
        check(Prompt(normal)==Prompt(brief) && JsonElement.DeepEquals(Tool(normal),Tool(brief)) &&
            normal.GetProperty("scenario").GetProperty("preset").GetString()=="normal" &&
            normal.GetProperty("scenario").GetProperty("description").GetString()==
            brief.GetProperty("scenario").GetProperty("description").GetString(),
            "MOSS normal preset changes only the turn setting");
        check(Tool(paired).GetProperty("execution_mode").GetString()=="sync" &&
            !Tool(paired).GetProperty("read_only").GetBoolean() && Prompt(paired)==Prompt(brief) &&
            JsonElement.DeepEquals(Tool(paired).GetProperty("parameters"),Tool(brief).GetProperty("parameters")),
            "MOSS synchronous trial keeps the same action parameters and effect classification");

        foreach (var (chart,guide,live) in new[]{(true,false,true),(false,true,true),(false,false,false)})
        {
            bool rejected=false;
            try { MossTurn.Setup(chart,guide,live,sync); }
            catch (InvalidOperationException) { rejected=true; }
            check(rejected,$"MOSS studies excluded for chart={chart}, guide={guide}, live={live}");
        }

        static void Summary(Script wire,string args=Edit) =>
            wire.Emit("response.done",new {response=new {id="tool1",status="completed",output=new[]{
                new {type="function_call",status="completed",name="propose_steps",call_id="c1",arguments=args}}}});
        foreach (string order in new[]{"paired","conflict","cancel"})
        {
            using var session=new CancellationTokenSource(6000);
            var wire=new Script();
            var worker=wire.Run(session.Token,study:sync);
            await wire.Ready();
            wire.User(1);
            wire.Emit("response.function_call_arguments.done",
                new {response_id="tool1",call_id="c1",name="propose_steps",arguments=Edit});
            await Until(()=>wire.Trace.Contains("tool announcement accepted"));
            check(JsonElement.DeepEquals(wire.Configuration,paired) && wire.Turns==0 &&
                !wire.Phases.Contains(VoicePhase.Reviewing) && wire.Receipt.IsEmpty,
                $"MOSS sync {order} waits for a matching summary");
            if (order=="cancel")
            {
                wire.Skips.Writer.TryWrite(true);
                await Until(()=>wire.Phases.Contains(VoicePhase.Interrupted));
            }
            Summary(wire,order=="conflict" ? Point : Edit);
            await Until(()=>wire.Trace.Contains(order switch
            {
                "paired" => "receipt confirmed", "conflict" => "tool pair rejected", _ => "unbound tool summary"
            }));
            // Replay the full pair after an accepted, mismatched or cancelled summary.
            wire.Tool(1,single:true);
            await Until(()=>wire.Trace.Count(t=>t=="tool proposal received")==2);
            await End(session,worker);
            int expected=order=="paired" ? 1 : 0;
            check(wire.Turns==expected && wire.Receipt.Count==expected,
                $"MOSS sync {order} validates both events, respects F8 and blocks replay");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token,study:sync);
            await wire.Ready();
            wire.User(1);
            await Until(()=>wire.Trace.Contains("user response bound"));
            wire.Skips.Writer.TryWrite(true);
            await Until(()=>wire.Phases.Contains(VoicePhase.Interrupted));
            // An async ticket cannot settle the cancelled synchronous request.
            wire.Tool(1,ticketOnly:true);
            wire.User(2);
            wire.Tool(2,single:true);
            await Until(()=>wire.Trace.Contains("overlapping unbound proposal ignored"));
            await End(session,worker);
            check(wire.Turns==0 && wire.Receipt.IsEmpty,
                "MOSS sync keeps anonymous calls blocked after a stray async ticket and F8");
        }
        foreach (var study in new[]{sync,concise})
        {
            using var session=new CancellationTokenSource(6000);
            var wire=new Script();
            var worker=wire.Run(session.Token,study:study);
            await wire.Ready();
            wire.User(1);
            wire.Tool(1,single:!study.Sync,ticketOnly:study.Sync);
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            await End(session,worker);
            check(wire.Turns==0 && !wire.Phases.Contains(VoicePhase.Reviewing) &&
                wire.Receipt.Single().Contains("Rejected"),
                $"MOSS sync={study.Sync} refuses a tool from the other execution mode");
        }
    }
}
