using Groundfly.Core;
using Groundfly.Windows;
using System.Diagnostics;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

internal static class BrowserSearchTests
{
    const string Query="五子棋 双人 同屏 在线玩";
    internal static async Task<int> Run()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly") return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct=stop.Token;
        await using var edge=new IsolatedEdge();
        var browser=await BrowserResultFixture.Launch(edge,ct);
        var current=browser.Handle;
        var dispatch=new DesktopDispatch();
        var clock=Stopwatch.StartNew();
        var result=await dispatch.RunAsync(ticket=>BrowserSearch.Search(browser,Query,ticket),ct);
        Console.WriteLine($"SEARCH submitted={result.Outcome} status={result.Message} elapsed_ms={clock.ElapsedMilliseconds}");
        await Task.Delay(2800,ct);
        if (!edge.Owns(current)||GetForegroundWindow()!=current) return 7;
        clock.Restart();
        var candidates=await Task.Run(()=>BrowserSearch.Results(browser,ct,Query),ct);
        Console.WriteLine($"SEARCH candidates={candidates.Length} keyword={candidates.Count(c=>c.Title.Contains("五子棋"))} elapsed_ms={clock.ElapsedMilliseconds}");
        if (result.Outcome!=Outcome.Done || candidates.Length==0) return 8;
        // Temporary public trial limited to pages already inspected in an
        // isolated browser. The application only receives an observed result.
        // Do not inject a destination or substitute a different unreviewed site.
        var root=AutomationElement.FromHandle(current);
        var links=root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink));
        string[] reviewed=["https://theworldatplay.com/zh-CN/gomoku","https://gomoku.plyyard.com/zh/board/",
            "https://wuziqi.xuecan.net/","https://gomoku.plyyard.com/board/"];
        var choices=new List<(int Rank,BrowserSearch.Result Result)>();
        foreach (var candidate in candidates)
        {
            var shown=links.Cast<AutomationElement>().Where(e=>!e.Current.IsOffscreen &&
                e.Current.BoundingRectangle==candidate.Bounds && e.Current.Name.Trim()==candidate.Title).ToArray();
            if (shown.Length!=1 || shown[0].GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is not string url ||
                !Uri.TryCreate(url,UriKind.Absolute,out var page)) continue;
            string title=string.Concat(candidate.Title.Where(c=>c==' ' || char.IsLetterOrDigit(c)).Take(72));
            if (Uri.CheckHostName(page.Host)==UriHostNameType.Dns && page.Host.Length<64)
                Console.WriteLine($"SEARCH public title={title} domain={page.Host}");
            int rank=Array.IndexOf(reviewed,url);
            if (rank>=0) choices.Add((rank,candidate));
        }
        if (choices.Count==0)
        {
            Console.WriteLine("SEARCH no unique reviewed organic page this time; skipped public click");
            return 0;
        }
        var chosen=choices.OrderBy(c=>c.Rank).First();
        var allowed=reviewed[chosen.Rank];
        clock.Restart();
        int claims=0;
        var opened=await dispatch.RunAsync(ticket=>BrowserSearch.Open(browser,chosen.Result,ticket),ct,
            onClaim:()=>claims++);
        Console.WriteLine($"SEARCH selected={new Uri(allowed).Host} opened={opened.Outcome} claims={claims} elapsed_ms={clock.ElapsedMilliseconds}");
        await Task.Delay(700,ct);
        var docs=root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
        bool confirmed=docs.Cast<AutomationElement>().Any(d=>!d.Current.IsOffscreen &&
            d.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string url && url==allowed &&
            (d.Current.Name.Contains("五子棋") || d.Current.Name.Contains("Gomoku")));
        if (confirmed)
        {
            foreach (var kind in new[]{ControlType.RadioButton,ControlType.Button,ControlType.Image,ControlType.Group})
            {
                var currentRows=root.FindAll(TreeScope.Descendants,new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty,kind),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
                var names=currentRows.Cast<AutomationElement>().Where(e=>!e.Current.IsPassword)
                    .Select(e=>e.Current.Name).ToArray();
                Console.WriteLine($"SEARCH UIA {kind.ProgrammaticName} total={names.Length} empty={names.Count(v=>v.Contains("空位"))} local={names.Count(v=>v.Contains("双人"))} board={names.Count(v=>v.Contains("棋盘")||v.Contains("Gomoku board"))}");
            }
        }
        Console.WriteLine($"SEARCH independent content match={confirmed} foreground={edge.Owns(GetForegroundWindow())}");
        if (!confirmed || claims!=1 || opened.Outcome!=Outcome.Done || !edge.Owns(GetForegroundWindow())) return 9;
        Console.WriteLine("PASS / verified an actual organic result with native UIA, one click, same browser");
        return 0;
    }
}
