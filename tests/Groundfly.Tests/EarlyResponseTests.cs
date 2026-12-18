using Groundfly.Core;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    static async Task EarlyResponse(Action<bool,string> check)
    {
        foreach (string next in new[]{"wait","act","hold","finish","normal"})
        {
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var control=new TaskIntervention();
            int reads=0,clicks=0,shown=0;
            var calls=new List<string>();
            var report=await RunAsync("轮流在白板上标注",_=>
            {
                ++reads;
                return Task.FromResult(new View(Image(reads==3 && next!="normal" ? 2 : reads),"same")
                {
                    ParticipantAfterDispatch=reads>1 && next!="normal" ? 1 : null,
                    StillCurrent=_=>Task.FromResult(true),
                    ReadChangedView=(_,_,_,_)=>throw new Exception("Transport alone reads the video")
                });
            }, (turn,_,_)=>
            {
                calls.Add(turn.Receipt);
                if (turn.OutcomeOnly!=(reads==2 && next=="normal" || reads==4 && next=="act"))
                    throw new Exception("Only an unreturned visual dispatch can skip target geometry");
                string tool=reads switch
                {
                    1=>Visual,
                    2 when next=="hold"=>Step("await_user","等你确认"),
                    2=>Wait,
                    3 when next=="act"=>Visual.Replace("738","512"),
                    3 when next=="wait"=>Wait,
                    _=>Finish
                };
                if (turn.Reconsidering && (!turn.Text.Contains("参与者已经操作") || turn.ParticipantActed))
                    throw new Exception("Evidence reused or missing the reason for the single recheck");
                return Task.FromResult(turn.Tools.Decode(tool));
            },(_,_)=>{ clicks++;return Task.FromResult(Outcome.Dispatched); },
                step=>{if (step.Waiting) shown++;},budget.Token,control,signal=>
                {
                    if (next=="hold" && signal.Stage==Phase.Waiting && !control.Resume(control.Revision))
                        throw new Exception("Expected explicit voice hold");
                });
            check(report.Reason==Stop.Finished && clicks==(next=="act" ? 2 : 1) &&
                calls.Count(s=>s=="Rejected")== (next is "normal" or "hold" ? 0 : 1) &&
                shown==report.Waits && shown==(next is "wait" or "hold" or "normal" ? 1 : 0),
                "a conflicting pre-handoff wait is reviewed once without replacing the model decision: "+next);
        }
    }
}
