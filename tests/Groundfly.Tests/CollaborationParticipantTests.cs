using System.Text.Json;
using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    static async Task ParticipantTiming(Action<bool,string> check)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        foreach (string at in new[] { "immediate","before receipt","after receipt","after wait","rearmed wait","stale proof",
            "input only","no monitor","no observer","old dispatch","future dispatch","pause","replay","wait replay" })
        {
            var control=new TaskIntervention();
            int reads=0,inputs=0,notices=0;
            var receipts=new List<string>();
            bool retry=at is "before receipt" or "after receipt" or "after wait" or "rearmed wait" or "stale proof" or "wait replay";
            bool allow=at is "immediate" or "before receipt" or "after receipt" or "after wait" or "rearmed wait" or "replay";
            var report=await RunAsync("我们轮流标记图形",_=>
            {
                int read=++reads;
                bool stale=read==2 && at is "before receipt" or "after receipt" or "stale proof";
                int? proof=read==1 || read==2 && retry && at!="stale proof" ? null : at switch
                {
                    "input only"=>null,
                    "old dispatch" or "wait replay"=>0,
                    "future dispatch"=>2,
                    "stale proof" when read!=2=>null,
                    _=>1
                };
                return Task.FromResult(new View(Image(read),"surface")
                {
                    ParticipantInput=at is "input only" or "wait replay",
                    ParticipantAfterDispatch=proof,
                    Conflict=_=>null,
                    ReadChangedView=read>1 && at=="no observer" ? null :
                        (_,_,_,_)=>throw new Exception("Only the RTC planner conducts a read"),
                    StillCurrent=read>1 && at=="no monitor" ? null : _=>Task.FromResult(!stale)
                });
            },async (turn,_,ct)=>
            {
                receipts.Add(turn.Receipt);
                using var data=JsonDocument.Parse(turn.Text);
                var facts=data.RootElement.GetProperty("facts").GetString()!;
                if (facts.Contains("参与者操作")) notices++;
                if (turn.ParticipantActed != facts.Contains("本帧已包含两次变化") ||
                    turn.ParticipantActed != facts.Contains("参与者操作"))
                    throw new Exception("The visual observer and the planner disagree about input order");
                if (turn.Text.Contains("ParticipantAfterDispatch",StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Host evidence escaped into the wire payload");
                if (reads==1) return turn.Tools.Decode(Visual);
                if (reads==2 && at=="before receipt")
                {
                    try { await Task.Delay(Timeout.Infinite,turn.Moved).WaitAsync(ct); }
                    catch (OperationCanceledException) when (turn.Moved.IsCancellationRequested)
                    {
                        throw new MovedBeforeReceipt();
                    }
                }
                if (reads==2 && at is "after wait" or "rearmed wait" or "wait replay") return turn.Tools.Decode(Wait);
                bool click=reads<=(retry || at=="replay" ? 3 : 2);
                return turn.Tools.Decode(click ? Visual.Replace("738",reads==2 ? "701" : "610") : Finish);
            },(_,_)=>{inputs++;return Task.FromResult(Outcome.Dispatched);},_=>{},stop.Token,control,stage=>
            {
                if (at is "pause" or "rearmed wait" && stage.Stage==Phase.Dispatched && inputs==1 && !control.Resume(control.Pause()))
                    throw new Exception("Failed to resume after dispatch");
            });
            string? expected=at switch
            {
                "before receipt"=>"Dispatched",
                "after receipt" or "stale proof"=>"Stale",
                "after wait" or "rearmed wait" or "wait replay"=>"Changed",
                _=>null
            };
            check(report.Reason==Stop.Finished && report.Actions==0 && inputs==(allow ? 2 : 1) &&
                report.Waits==(at is "after wait" or "rearmed wait" or "wait replay" ? 1 : 0) &&
                receipts.Contains("Rejected")==(!allow || at=="replay") && (expected==null || receipts[2]==expected) &&
                notices==(allow || at=="stale proof" ? 1 : 0),
                "one fresh participant observation belongs to exactly one outstanding dispatch: "+at);
        }
        await LateCanvasProof(check,stop.Token);
    }

    // An older response can still be draining when the release is matched
    // to two local captures. The next visible pixels may already include it.
    static async Task LateCanvasProof(Action<bool,string> check,CancellationToken ct)
    {
        foreach (string mode in new[]{"late proof","retired wait","wait again","tick only","old dispatch"})
        {
            int reads=0,inputs=0;
            List<int> observed=[];
            var report=await RunAsync("轮流标记",_=>
            {
                int read=++reads;
                bool haveProof=read>=3 || mode=="retired wait" && read==2;
                return Task.FromResult(new View(Image(read is >=2 and <=4 ? 2 : read),"same")
                {
                    ParticipantInput=mode=="tick only" && read is 3 or 4,
                    ParticipantAfterDispatch=!haveProof || mode=="tick only" ? null : mode=="old dispatch" ? 0 : 1,
                    StillCurrent=_=>Task.FromResult(mode!="retired wait" || read!=2),
                    ReadChangedView=(_,_,_,_)=>throw new Exception("Only the RTC planner conducts a read")
                });
            },(turn,_,_)=>
            {
                if (turn.ParticipantActed) observed.Add(reads);
                return Task.FromResult(turn.Tools.Decode(reads switch
                {
                    1 => Visual,
                    2 => Wait,
                    3 when mode=="wait again" => Wait,
                    3 => Visual.Replace("738","610"),
                    _ => Finish
                }));
            },(_,_)=>{inputs++;return Task.FromResult(Outcome.Dispatched);},_=>{},ct,new TaskIntervention());
            int[] expected=mode switch
            {
                "retired wait"=>[2,3],
                "late proof" or "wait again"=>[3],
                _=>[]
            };
            check(report.Reason==Stop.Finished && report.Actions==0 && observed.SequenceEqual(expected) &&
                inputs==(mode is "late proof" or "retired wait" ? 2 : 1) &&
                reads==(inputs==2 ? 4 : 5) && report.Waits==(mode=="retired wait" ? 0 : mode=="wait again" ? 2 : 1),
                "same pixels can deliver an outstanding, newly confirmed participant change exactly once: "+mode);
        }
    }
}
