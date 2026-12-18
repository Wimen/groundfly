using Groundfly.Core;
using System.Text.Json;
using static Groundfly.Core.Collaboration;

static partial class CollaborationTests
{
    static async Task RedirectHandoff(Action<bool,string> check)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (bool pause in new[]{true,false})
        {
            var control=new TaskIntervention();
            int views=0, opens=0;
            var run=RunAsync("find a report",_=>Task.FromResult(new View(Image(++views),"surface")),
                (turn,_,_)=>
                {
                    if (turn.Number==1) return Task.FromResult(TaskTools.Live.Decode(Step("open_result","r1")));
                    using var state=JsonDocument.Parse(turn.Text);
                    var progress=state.RootElement.GetProperty("progress");
                    check(views==2 && turn.Receipt=="HandedBack" && progress.GetProperty("handed_back").GetInt32()==1 &&
                        progress.GetProperty("verified").GetArrayLength()==0,
                        "a confirmed handback requires new observation and never certifies a redirect");
                    return Task.FromResult(TaskTools.Live.Decode(Finish));
                },(step,_)=>
                {
                    if (++opens!=1 || step.Action!="open_result") throw new InvalidOperationException();
                    if (pause) control.Hold(control.Revision);
                    return Task.FromResult(Outcome.Pointed);
                },_=>{},stop.Token,control);
            if (pause)
            {
                await Task.Delay(60,stop.Token);
                check(control.Paused && !run.IsCompleted && views==1 && control.Resume(control.Revision),
                    "a redirect cannot continue before the user hands the new page back");
            }
            var report=await run.WaitAsync(stop.Token);
            check(report.Reason==(pause ? Stop.Finished : Stop.Unverified) && opens==1 && report.Actions==0,
                "a redirect never triggers an automatic retry or verified write");
        }
    }

    static void SearchScope(Action<bool,string> check)
    {
        var live=TaskTools.Live;
        var actions=StepSchema(JsonSerializer.SerializeToElement(live.Configuration))
            .GetProperty("items").GetProperty("properties").GetProperty("action").GetProperty("enum")
            .EnumerateArray().Select(token=>token.GetString()).ToArray();
        check(actions.Count(s=>s=="web_search")==1 && actions.Count(s=>s=="open_result")==1 &&
            actions.All(s=>s is not ("url" or "navigate" or "enter")),"only the live task has the two bounded search steps");
        foreach ((string name,string value,DesktopAction action) in new[]{
            ("web_search","公开 博物馆",DesktopAction.WebSearch),("open_result","r1",DesktopAction.OpenResult),
            ("web_search","Art 2026",DesktopAction.WebSearch),("open_result","r10",DesktopAction.OpenResult)})
        {
            var json=Step(name,value);
            check(live.Decode(json)?.Command==new DesktopCommand(action,value) && TaskTools.Desktop.Decode(json)==null &&
                DesktopPlan.Decode(json)==null && WindowTask.Step.Decode(json)==null,
                "a search grant never crosses to a direct command or window task: "+value);
            foreach (string extra in new[]{"\"x\":14,\"y\":19","\"target\":\"title\"","\"note\":\"go\"","\"value\":\"r1\""})
                check(live.Decode(json.Replace("}]",","+extra+"}]"))==null,"closed search step ignores no extra fields");
        }
        foreach (string id in new[]{"r0","r00","r11","1","R2","r01"," r2","r1 ","r１","r1: visit","r9/","https://example.org"})
            check(live.Decode(Step("open_result",id))==null,"invalid result id: "+id);
        foreach (string s in new[]{"1","22"," a","b ","go  go","localhost","example.org","a/b","javascript:alert(1)",
            "cmd echo","https://example.org","a\nb","a\u202eb",new string('a',73)})
            check(live.Decode(Step("web_search",s))==null,"invalid public search text: "+s);
        check(TaskSearch.FromRequest("帮我找公开的博物馆","公开 博物馆") &&
            TaskSearch.FromRequest("Look up Modern Art galleries","modern ART") &&
            !TaskSearch.FromRequest("search hotel","hotel hotel") &&
            !TaskSearch.FromRequest("search hotel","top hotel") &&
            !TaskSearch.FromRequest("search hotels abroad","abroad hotels") &&
            !TaskSearch.FromRequest("search hotel","hotel original") &&
            !TaskSearch.FromRequest("search one","look"),
            "a query consists of literal request words in their original order");
    }
}
