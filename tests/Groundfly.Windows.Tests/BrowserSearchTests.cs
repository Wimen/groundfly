using Groundfly.Core;
using Groundfly.Windows;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

internal static class BrowserSearchTests
{
    [DllImport("user32.dll")] static extern uint SendInput(uint n,WindowNavigation.Input[] strokes,int size);
    const string Query="双人五子棋网页版";
    internal static async Task<int> Run()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly") return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct=stop.Token;
        await using var edge=new IsolatedEdge();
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
        var dispatch=new DesktopDispatch();
        var result=await dispatch.RunAsync(ticket=>BrowserControls.NewTab(browser,ticket),ct);
        Console.WriteLine($"SEARCH opened={result.Outcome}");
        if (result.Outcome!=Outcome.Done) return 3;
        void Guard() {
            if (LastInputTick()!=result.GestureTick || !edge.Owns(current) || GetForegroundWindow()!=current ||
                !InputSurface.Available(current)) throw new InvalidOperationException("lost browser");
        }
        Guard();
        var root=AutomationElement.FromHandle(current);
        AutomationElement[] Get(ControlType kind) => root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,kind)).Cast<AutomationElement>().ToArray();
        var field=Get(ControlType.Edit).Single(f=>BrowserControls.AddressField(root,f));
        var pattern=(ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern);
        Console.WriteLine($"SEARCH starting focused={field.Current.HasKeyboardFocus} blank={pattern.Current.Value==""}");
        var text="? "+Query;
        Guard();
        if (!field.Current.HasKeyboardFocus) return 4;
        pattern.SetValue(text);
        await Task.Delay(330,ct);
        Guard();
        Console.WriteLine($"SEARCH value same={pattern.Current.Value==text} queryonly={pattern.Current.Value==Query} focus={field.Current.HasKeyboardFocus}");
        if (pattern.Current.Value!=text && pattern.Current.Value!=Query || !field.Current.HasKeyboardFocus) return 5;
        var enter=new WindowNavigation.Input{Type=1,Code=13};
        Guard();
        if (SendInput(2,[enter,enter with {Flags=2}],40)!=2) return 6;
        await Task.Delay(5000,ct);
        if (!edge.Owns(current)||GetForegroundWindow()!=current) return 7;
        foreach (var d in Get(ControlType.Document).Take(5)) {
            var v=d.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
            if (Uri.TryCreate(v,UriKind.Absolute,out var uri))
                Console.WriteLine($"SEARCH page protocol={uri.Scheme} bing={uri.Host.EndsWith(".bing.com")} path={uri.AbsolutePath=="/search"} query={Uri.UnescapeDataString(uri.Query).Contains(Query)} visible={!d.Current.IsOffscreen}");
            else Console.WriteLine("SEARCH no document URL");
        }
        var links=Get(ControlType.Hyperlink);
        Console.WriteLine($"SEARCH links={links.Length} visible={links.Count(l=>!l.Current.IsOffscreen)}");
        foreach(var element in links.Where(e=>!e.Current.IsOffscreen).Take(24))
        {
            bool invoke=element.TryGetCurrentPattern(InvokePattern.Pattern,out _);
            var href=element.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
            var ancestor=element;
            var levels=new List<string>();
            for (int i=0;i<5 && ancestor!=null; i++) {
                var heading=ancestor.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty,true);
                levels.Add(ancestor.Current.ControlType.ProgrammaticName[12..]+"="+(heading is int h?h.ToString():heading.GetType().Name));
                ancestor=TreeWalker.RawViewWalker.GetParent(ancestor);
            }
            Console.WriteLine($"SEARCH link name={element.Current.Name.Length} keyword={element.Current.Name.Contains("五子棋")} invoke={invoke} https={href?.StartsWith("https:")} chain={string.Join('/',levels)}");
        }
        return 0;
    }
}
