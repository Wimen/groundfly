using Groundfly.Core;
using Groundfly.Windows;
using System.Diagnostics;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

internal static class BrowserSearchTests
{
    const string Query="双人五子棋网页版";
    internal static async Task<DesktopTarget> Launch(IsolatedEdge edge,CancellationToken ct)
    {
        var app=BrowserLaunch.Resolve("edge",ct) ?? throw new InvalidOperationException();
        app.Open();
        nint current;
        do
        {
            await Task.Delay(100,ct);
            current=GetForegroundWindow();
        } while (!edge.Owns(current) || !app.Matches(current));
        var browser=DesktopTarget.ForDesktop(current);
        await Task.Delay(1400,ct);
        return browser;
    }
    internal static async Task<int> Run()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly") return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct=stop.Token;
        await using var edge=new IsolatedEdge();
        var browser=await Launch(edge,ct);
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
        // Temporary public trial. A human already reviewed this root. Only
        // allow an incidental live organic result for that destination, never
        // pass the URL as input, force it into results or choose another site.
        var root=AutomationElement.FromHandle(current);
        var links=root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink));
        const string allowed="https://wuziqi.xuecan.net/";
        var reviewed=links.Cast<AutomationElement>().Where(e=>!e.Current.IsOffscreen &&
            e.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string url && url==allowed).ToArray();
        var choices=candidates.Where(c=>reviewed.Any(e=>e.Current.BoundingRectangle==c.Bounds &&
            e.Current.Name.Trim()==c.Title)).ToArray();
        if (choices.Length!=1)
        {
            Console.WriteLine("SEARCH no unique reviewed organic page this time; skipped public click");
            return 0;
        }
        clock.Restart();
        int claims=0;
        var opened=await dispatch.RunAsync(ticket=>BrowserSearch.Open(browser,choices.Single(),ticket),ct,
            onClaim:()=>claims++);
        Console.WriteLine($"SEARCH opened={opened.Outcome} claims={claims} elapsed_ms={clock.ElapsedMilliseconds}");
        await Task.Delay(700,ct);
        var docs=root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
        bool confirmed=docs.Cast<AutomationElement>().Any(d=>!d.Current.IsOffscreen &&
            d.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string url && url==allowed &&
            d.Current.Name.Contains("五子棋"));
        Console.WriteLine($"SEARCH independent content match={confirmed} foreground={edge.Owns(GetForegroundWindow())}");
        if (!confirmed || claims!=1 || opened.Outcome!=Outcome.Done || !edge.Owns(GetForegroundWindow())) return 9;
        Console.WriteLine("PASS / verified an actual organic result with native UIA, one click, same browser");
        return 0;
    }
}
