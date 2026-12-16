using System.Text.Json;
using Groundfly.Core;

static class MossLedgerTests
{
    const string Tool = "propose_steps";
    const string Args = """{"steps":[{"action":"point","value":"会议主题"}]}""";
    const string Spaced = """{ "steps": [ { "value": "会议主题", "action": "point" } ] }""";
    const string SortedHash = "690acbfbcd09e8ead63a0052927ab53c11c6d061e3d3d57fd00df83917577594";
    const string SpacedHash = "7abd31194c44004f12d8a2c3f1a2405131b5327b15b0195f08594f3670013728";

    static JsonElement Proposal(string id, int revision = 0, string args = Args, string task = "T")
    {
        var p = JsonSerializer.SerializeToElement(new {
            type = "response.function_call_arguments.done", response_id = "r" + id, call_id = id,
            item_id = "i" + id, output_index = 0, name = Tool, arguments = args
        });
        if (revision == 0) return p;
        return With(With(With(p,"execution_mode","async_query"),"revision",revision),"task_id",task);
    }

    static JsonElement With(JsonElement obj, string key, object? value)
    {
        var fields = obj.EnumerateObject().ToDictionary(p => p.Name,p => (object?)p.Value);
        fields[key] = value;
        return JsonSerializer.SerializeToElement(fields);
    }

    static JsonElement Summary(JsonElement call, string? key = null, object? value = null)
    {
        var item = JsonSerializer.SerializeToElement(new {
            type = "function_call", status = "completed", name = Tool, call_id = call.GetProperty("call_id"),
            item_id = call.GetProperty("item_id"), output_index = 0, arguments = call.GetProperty("arguments")
        });
        if (key != null) item = With(item,key,value);
        return JsonSerializer.SerializeToElement(new {
            type = "response.done",
            response = new { id = call.GetProperty("response_id"), status = "completed", output = new[] { item } }
        });
    }

    static MossCall? Pair(MossCalls ledger, JsonElement proposal)
    {
        ledger.Announce(proposal);
        return ledger.Finish(Summary(proposal));
    }

    internal static void Run(Action<bool,string> check)
    {
        var sync = Proposal("A");
        var ledger = new MossCalls(Tool);
        ledger.Announce(sync);
        var first = ledger.Pending;
        ledger.Announce(sync);
        var paired = ledger.Finish(Summary(sync));
        check(first is { Id: "A", Revision: 0, TaskId: null, HashVerified: null } && first == paired &&
            DesktopPlan.DecodeForSession(paired!.Arguments,true)?.ReadOnly == true &&
            ledger.Finish(Summary(sync)) == null && Pair(ledger,sync) == null,
            "MOSS duplicate synchronous proposal and repeated summaries yield one guide");
        check(Pair(new(Tool),With(sync,"execution_mode","sync"))?.Mode == "sync",
            "MOSS IDs are scoped to the socket and explicit sync is valid");

        ledger = new(Tool);
        ledger.Announce(sync);
        ledger.Clear();
        check(ledger.Pending == null && Pair(ledger,With(sync,"response_id","new")) == null &&
            Pair(ledger,With(sync,"call_id","new")) == null && Pair(ledger,sync) == null,
            "MOSS clear retires both identifiers");
        ledger = new(Tool);
        ledger.Retire("A");
        check(Pair(ledger,sync) == null, "MOSS cancellation before announcement is final");
        ledger = new(Tool);
        check(ledger.Finish(Summary(sync)) == null && Pair(ledger,sync) == null,
            "MOSS a late announcement cannot revive a closed response");

        foreach (var (key,value) in new (string,object)[] {
            ("arguments",Spaced), ("call_id","B"), ("response_id","rB"), ("name","other"),
            ("item_id","iB"), ("output_index",1), ("execution_mode","async_effect")
        })
        {
            ledger = new(Tool);
            ledger.Announce(sync);
            ledger.Announce(With(sync,key,value));
            check(ledger.Pending == null && Pair(ledger,sync) == null, $"MOSS conflicting {key} cannot be replayed");
        }
        ledger = new(Tool);
        ledger.Announce(sync);
        ledger.Announce(Proposal("B"));
        check(Pair(ledger,sync) == null && Pair(ledger,Proposal("B")) == null,
            "MOSS overlapping unrelated proposals do not establish ownership");

        var a = Proposal("A",1);
        var b = Proposal("B",2,Spaced);
        ledger = new(Tool);
        ledger.Announce(a);
        ledger.Announce(b);
        var cancelA = JsonSerializer.SerializeToElement(new { call_id = "A", task_id = "T", revision = 1 });
        var cancelB = JsonSerializer.SerializeToElement(new { call_id = "B", task_id = "T", revision = 2 });
        check(ledger.Pending is { Id: "B", Mode: "async_query", Revision: 2 } now &&
            now.MatchesCancellation(cancelB) && !now.MatchesCancellation(cancelA) &&
            !now.MatchesCancellation(With(cancelB,"revision",1)) && !now.MatchesCancellation(With(cancelB,"task_id","U")),
            "MOSS remote cancellation must match call, task and version");
        ledger.Retire("A");
        ledger.Announce(a);
        check(ledger.Finish(Summary(a)) == null && ledger.Finish(Summary(b))?.Id == "B" && Pair(ledger,a) == null,
            "MOSS late A/v1 cancellation, duplicate and summary leave B/v2 intact");
        ledger = new(Tool);
        ledger.Announce(a);
        ledger.Clear();
        check(Pair(ledger,b)?.Revision == 2 && Pair(ledger,Proposal("late",1)) == null &&
            Pair(ledger,Proposal("C",3))?.Revision == 3, "MOSS local takeover retains the task revision ledger");

        ledger = new(Tool);
        ledger.Announce(a);
        ledger.Announce(Proposal("C",3));
        check(ledger.Pending == null && Pair(ledger,b) == null && Pair(ledger,Proposal("X",1,task:"U"))?.Id == "X",
            "MOSS revision gaps freeze the affected task without blocking unrelated tasks");
        check(Pair(new(Tool),b) == null, "MOSS async task cannot begin above version one");
        ledger = new(Tool);
        ledger.Announce(a);
        ledger.Announce(Proposal("conflict",1));
        check(ledger.Pending == null && Pair(ledger,a) == null, "MOSS two calls cannot own the same task revision");
        ledger = new(Tool);
        ledger.Announce(a);
        ledger.Announce(With(b,"execution_mode","async_effect"));
        check(ledger.Pending == null, "MOSS revision cannot silently switch a query into a write");

        foreach (var (key,value) in new (string,object?)[] {
            ("revision",0), ("revision","1"), ("task_id",null), ("execution_mode","invalid"),
            ("execution_mode","sync"), ("arguments_sha256",null), ("arguments_sha256","bad"),
            ("arguments_sha256",new string('0',64)), ("arguments","[]"), ("arguments","{"),
            ("arguments","{\"steps\":[],\"steps\":[]}")
        })
            check(Pair(new(Tool),With(a,key,value)) == null, $"MOSS invalid async {key} rejected");

        foreach (var hash in new[] { SpacedHash.ToUpperInvariant(), SortedHash })
        {
            var asyncCall = With(With(Proposal("A",1,Spaced),"execution_mode","async_effect"),"arguments_sha256",hash);
            check(Pair(new(Tool),asyncCall) is { HashVerified: true, Arguments: Spaced, Mode: "async_effect" },
                "MOSS verifies exact or compact sorted SHA-256 without rewriting arguments");
        }
        ledger = new(Tool);
        ledger.Announce(a);
        check(ledger.Finish(Summary(a,"arguments_sha256",SortedHash))?.HashVerified == true,
            "MOSS verifies a hash supplied only on the output item");
        foreach (var (key,value) in new (string,object)[] {
            ("arguments",Spaced), ("status","failed"), ("revision",2), ("task_id","U"), ("output_index",1),
            ("execution_mode","async_effect"), ("arguments_sha256",SpacedHash)
        })
        {
            ledger = new(Tool);
            ledger.Announce(a);
            check(ledger.Finish(Summary(a,key,value)) == null && Pair(ledger,a) == null,
                $"MOSS mismatched summary {key} cannot be corrected by replay");
        }

        var noIndex = JsonSerializer.SerializeToElement(new {
            response_id = "rA", call_id = "A", item_id = "iA", name = Tool, arguments = Args
        });
        ledger = new(Tool);
        ledger.Announce(noIndex);
        check(ledger.Finish(Summary(noIndex,"output_index","0")) == null,
            "MOSS malformed output index cannot masquerade as an absent field");
        ledger = new(Tool);
        ledger.Announce(a);
        ledger.Announce(With(Proposal("C",3),"arguments_sha256","bad"));
        check(ledger.Pending == null && Pair(ledger,b) == null, "MOSS malformed future task cannot authorize a late revision");
        check(Pair(new(Tool),Proposal("X",args:"""{"label":"\uD800"}""")) == null,
            "MOSS malformed argument string cannot reach plan decoding");
        var write = Pair(new(Tool),Proposal("X",args:"""{"steps":[{"action":"type","value":"Meeting"}]}"""));
        check(write != null && DesktopPlan.DecodeForSession(write.Arguments,true) == null,
            "MOSS a verified synchronous call still cannot type in a read-only session");
        ledger = new(Tool);
        check(Enumerable.Range(1,32).All(i => Pair(ledger,Proposal("r" + i,i))?.Revision == i) &&
            Pair(ledger,Proposal("r33",33)) == null, "MOSS enforces 32 revisions per task");
        ledger = new(Tool);
        check(Enumerable.Range(1,128).All(i => Pair(ledger,Proposal("c" + i,1,task:"t" + i)) != null) &&
            Pair(ledger,Proposal("overflow",1,task:"t129")) == null, "MOSS enforces 128 tasks per socket");

        ledger = new(Tool);
        ledger.Announce(sync);
        int accepted = 0;
        var summary = Summary(sync);
        Parallel.For(0,32,_ => { if (ledger.Finish(summary) != null) Interlocked.Increment(ref accepted); });
        check(accepted == 1, "MOSS concurrent summary delivery has one winner");
    }
}
