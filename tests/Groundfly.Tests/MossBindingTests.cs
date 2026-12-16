using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Groundfly.Core;

static partial class MossLiveTests
{
    static void Ticket(Script wire,int number,object? run=null,int? task=null,int revision=1,string args=Point)
    {
        Dictionary<string,object?> data = new()
        {
            ["response_id"]="tool"+number, ["call_id"]="c"+number, ["name"]="propose_steps",
            ["arguments"]=args, ["task_id"]="task"+(task ?? number), ["revision"]=revision,
            ["execution_mode"]="async_effect", ["arguments_sha256"]=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(args)))
        };
        if (run != null) data.Add("run_id",run);
        wire.Emit("response.function_call_arguments.done",data);
    }

    static async Task BindingOrders(Action<bool,string> check)
    {
        // One old Fill and one new Point. Check what the planner was actually
        // handed, not just the outcome or the last receipt.
        foreach (var order in new[] { "interrupted", "completed", "before run", "before transcript", "new first",
                                      "remote interrupt", "local takeover", "bad identity", "old summary" })
        {
            using var session=new CancellationTokenSource(6000);
            var wire=new Script();
            List<DesktopAction> invoked=[];
            var worker=wire.Run(session.Token,(plan,_) =>
            {
                invoked.Add(plan.Steps.Single().Action);
                return Task.FromResult(Outcome.Pointed);
            });
            await wire.Ready();
            if (order is "before run" or "before transcript")
            {
                wire.Emit("input.speech.started",new {});
                if (order=="before run") wire.Emit("input.transcript.done",new {turn="u1",text="Title edit please"});
                await Until(()=>wire.Trace.Contains(order=="before run" ? "transcript ready" : "speech started"));
            }
            else
            {
                wire.User(1);
                await Until(()=>wire.Trace.Contains("user response bound"));
            }
            if (order is not ("completed" or "remote interrupt" or "local takeover"))
            {
                wire.Skips.Writer.TryWrite(true);
                await Until(()=>wire.Phases.Contains(VoicePhase.Interrupted));
            }
            if (order is "remote interrupt" or "interrupted" or "new first")
                wire.Emit("response.interrupted",new {run_id="run1"});
            if (order=="completed") wire.Emit("response.ended",new {run_id="run1",status="completed"});
            if (order=="old summary")
                wire.Emit("response.done",new {response=new {id="tool1",status="completed",
                    output=new[]{new {type="function_call",call_id="c1",name="propose_steps",arguments=Edit}}}});
            wire.User(2);
            if (order=="new first") wire.Tool(2,Point,ticketOnly:true);
            if (order=="bad identity") Ticket(wire,1,run:17,args:Edit);
            else wire.Tool(1,ticketOnly:true);
            if (order!="new first") wire.Tool(2,Point,ticketOnly:true);
            // Neither the terminal event nor observing an anonymous ticket
            // proves who owned it. Replays with a new outer ID also fail.
            Ticket(wire,1,run:"run2",args:Edit);
            Ticket(wire,4,run:"run1",args:Edit);
            Ticket(wire,3,run:"run2");
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            await End(session,worker);
            check(invoked.SequenceEqual([DesktopAction.Point]) && wire.Receipt.Count==1 &&
                wire.Receipt.Single().StartsWith("c3 ",StringComparison.Ordinal),
                $"MOSS {order} cannot lend a late anonymous or replayed call to another turn");
        }
        using (var session=new CancellationTokenSource(6000))
        {
            var wire=new Script();
            var worker=wire.Run(session.Token);
            await wire.Ready();
            wire.User(1);
            wire.Tool(1,ticketOnly:true);
            await Until(()=>wire.Trace.Contains("receipt confirmed"));
            wire.Emit("response.ended",new {run_id="run1",status="completed"});
            wire.Emit("response.function_call.cancel_requested",new {call_id="c3",task_id="task3",revision=1});
            wire.User(2);
            Ticket(wire,2,task:1,revision:2,args:Edit);
            wire.Tool(3,ticketOnly:true);
            Ticket(wire,4,run:JsonSerializer.SerializeToElement<object?>(null),args:Edit);
            wire.Tool(5,Point,ticketOnly:true);
            await Until(()=>wire.Trace.Count(t=>t=="receipt confirmed")==2);
            await End(session,worker);
            check(wire.Turns==2 && wire.Receipt.Last().StartsWith("c5 ",StringComparison.Ordinal),
                "MOSS blocks a retired task revision, early cancellation and malformed run, then accepts a new turn");
        }
    }
}
