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
        if (candidates.Length==0)
        {
            var unbound=await Task.Run(()=>BrowserSearch.Results(browser,ct),ct);
            Console.WriteLine($"SEARCH headings before query verification={unbound.Length}");
        }
        var root=AutomationElement.FromHandle(current);
        AutomationElement[] Get(ControlType kind) => root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,kind)).Cast<AutomationElement>().ToArray();
        foreach (var d in Get(ControlType.Document).Take(5)) {
            var v=d.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
            if (Uri.TryCreate(v,UriKind.Absolute,out var uri))
            {
                foreach (var part in uri.Query.Split('&'))
                {
                    var term=Uri.UnescapeDataString(part[(part.IndexOf('=')+1)..].Replace('+',' '));
                    if (term.Contains(Query))
                        Console.WriteLine($"SEARCH term exact={term==Query} prefixed={term=="? "+Query} compact={term=="?"+Query} extra={term.Length-Query.Length}");
                }
                Console.WriteLine($"SEARCH page protocol={uri.Scheme} bing={uri.Host.EndsWith(".bing.com")} path={uri.AbsolutePath=="/search"} query={Uri.UnescapeDataString(uri.Query).Contains(Query)} visible={!d.Current.IsOffscreen}");
            }
            else Console.WriteLine("SEARCH no document URL");
        }
        var links=Get(ControlType.Hyperlink);
        Console.WriteLine($"SEARCH links={links.Length} visible={links.Count(l=>!l.Current.IsOffscreen)}");
        foreach(var element in links.Where(e=>!e.Current.IsOffscreen && e.Current.Name.Contains("五子棋")).Take(10))
        {
            bool invoke=element.TryGetCurrentPattern(InvokePattern.Pattern,out _);
            var href=element.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
            var ancestor=element;
            var levels=new List<string>();
            for (int i=0;i<5 && ancestor!=null; i++) {
                var heading=ancestor.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty,true);
                levels.Add(ancestor.Current.ControlType.ProgrammaticName[12..]+"="+(heading.ToString()));
                ancestor=TreeWalker.RawViewWalker.GetParent(ancestor);
            }
            var hit=element.TryGetClickablePoint(out var pt);
            bool contains=Get(ControlType.Document).Any(d=>d.Current.BoundingRectangle.Contains(element.Current.BoundingRectangle));
            string host=Uri.TryCreate(href,UriKind.Absolute,out var link)?link.Host:"none";
            if (contains && Uri.CheckHostName(host)==UriHostNameType.Dns && host.Length<64)
                Console.WriteLine($"SEARCH public result host={host}");
            Console.WriteLine($"SEARCH probe parentPID={element.Current.ProcessId==browser.Pid} clickable={hit} contains={contains} bing={host.EndsWith(".bing.com")}");
            Console.WriteLine($"SEARCH link name={element.Current.Name.Length} keyword={element.Current.Name.Contains("五子棋")} invoke={invoke} https={href?.StartsWith("https:")} chain={string.Join('/',levels)}");
        }
        return result.Outcome==Outcome.Done && candidates.Length>0 ? 0 : 8;
    }
}
