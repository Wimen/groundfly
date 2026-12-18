using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Disposable hosted runner only. Observe stock Edge, without any profile
// flags, entering UI text, requesting permissions or dismissing prompts.
internal static class StockEdge
{
    const string Query="五子棋网站";
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static void Mark(string text) => Console.WriteLine($"COLD +{Clock.ElapsedMilliseconds}ms {text}");

    static async Task Check(DesktopTarget target,CancellationToken ct)
    {
        int claims=0,gate=0;
        var dispatch=new DesktopDispatch();
        var sw=Stopwatch.StartNew();
        var ready=await Task.Run(()=>BrowserSearch.IsReady(target,ct),ct);
        Mark($"preflight ready={ready} duration={sw.ElapsedMilliseconds}");
        sw.Restart();
        BrowserSearch.FixtureAllowsSearch=query=>query==Query;
        try
        {
            // Deliberately veto the ticket at the exact pre-dispatch point.
            // No keystrokes or UIA SetValue/Invoke are ever authorized here.
            await dispatch.RunAsync(t=>BrowserSearch.Search(target,Query,t),ct,
                onClaim:()=>claims++,previewInput:new(1,()=>{gate++;return null;}));
            throw new Exception("Input veto was ignored");
        }
        catch(Exception e) when(e is InvalidOperationException or COMException or ElementNotAvailableException)
        {
            string message=e.Message.Contains("地址栏")?"address-or-tab":e is DesktopDispatch.InputChanged?"input":"other";
            Mark($"guard duration={sw.ElapsedMilliseconds} reached_claim={gate>0} claims={claims} reason={message} category={e.GetType().Name} source={e.TargetSite?.Name}");
        }
        if(claims!=0)throw new Exception("Unexpected input");
        if(ready!=(gate>0)) throw new Exception("Readiness and search guard disagreed");
        if(ready && AutomationElement.FromHandle(target.Handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit))==null)
            throw new Exception("Ready without an edit");
    }

    static void Inspect(DesktopTarget target)
    {
        var owner=GetForegroundWindow();
        Mark($"window same={owner==target.Handle} browser={BrowserWindow.IsBrowser(target,true)} input={InputSurface.Available(target.Handle,out var popup)} popup={popup} visible={target.Visible} frame={target.Frame.Width}x{target.Frame.Height}");
        var root=AutomationElement.FromHandle(target.Handle);
        var all=root.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>().Take(1000).ToArray();
        var shown=all.Where(e=>!e.Current.IsOffscreen && !e.Current.IsPassword).ToArray();
        var controls=shown.GroupBy(e=>e.Current.ControlType.ProgrammaticName).OrderBy(g=>g.Key);
        Mark($"UIA all={all.Length} visible={shown.Length} dialogs={shown.Count(e=>e.GetCurrentPropertyValue(AutomationElement.IsDialogProperty,true) is true)} types="+
            string.Join(',',controls.Select(c=>c.Key[12..]+"/"+c.Count())));
        int skip=0;
        foreach(var e in shown)
        {
            var info=e.Current;
            var type=info.ControlType;
            if(type==ControlType.Document)
            {
                var url=e.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
                string surface=url switch {
                    null=>"unknown", "about:blank"=>"blank", ""=>"empty", _ when BrowserControls.NativeNewTabUrl(url)=>"newtab",
                    _ when BrowserControls.EdgeStartPage(url)=>"first-party-start",
                    _ when url.Contains("welcome",StringComparison.OrdinalIgnoreCase) || url.Contains("first-run",StringComparison.OrdinalIgnoreCase)=>"welcome",
                    _ when url.StartsWith("edge://")=>"edge-internal", _=>"other"
                };
                string systemPage="-";
                if (Uri.TryCreate(url,UriKind.Absolute,out var internalPage) && internalPage.Scheme=="edge" &&
                    internalPage.Host.Length<=40 && internalPage.Host.All(c=>char.IsAsciiLetter(c)||c=='-'))
                    systemPage=internalPage.Host;
                Mark($"document category={surface} edge_page={systemPage} size={info.BoundingRectangle.Width}x{info.BoundingRectangle.Height}");
            }
            if(type==ControlType.Edit && skip++<8)
            {
                var name=info.Name;
                Mark($"edit native={BrowserControls.AddressField(root,e)} focused={info.HasKeyboardFocus} id={info.AutomationId is "view_omnibox_textfield" or "addressEditBox" or "view_omnibox"} address_label={name.Contains("address",StringComparison.OrdinalIgnoreCase)||name.Contains("地址")} enabled={info.IsEnabled}");
            }
            if(type==ControlType.TabItem)
                Mark($"tab selected={e.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) is true} enabled={info.IsEnabled}");
        }
        string[] words=["Accept","Get started","Start without","Welcome","Sign in","Sync","Skip","Not now","Agree","同意","欢迎","开始使用","登录",
            "Select","Choose","Search engine","Browser","Default","Bing","Google","DuckDuckGo","Work","Continue","Next","Settings","Theme","System","Personalize","Customize","Import","搜索引擎","选取","选择"];
        Mark("first-run-markers="+string.Join('|',words.Where(w=>shown.Any(e=>e.Current.Name.Contains(w,StringComparison.OrdinalIgnoreCase)))));
    }

    internal static async Task<int> Run()
    {
        if(!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/test/browser-task" ||
            BrowserLaunch.FixtureStart!=null || WindowCatalog.Find("Edge",CancellationToken.None).Length!=0) return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct=stop.Token;
        var app=BrowserLaunch.Resolve("default",ct) ?? throw new InvalidOperationException();
        if (app.Name!="Edge") throw new InvalidOperationException("Default browser is not Edge");
        Mark("stock Edge, about:blank only");
        app.Open();
        nint current;
        do
        {
            await Task.Delay(80,ct);
            current=GetForegroundWindow();
        } while (!app.Matches(current));
        var target=DesktopTarget.ForDesktop(current);
        Mark("Edge foreground");
        // Reproduce the user's interval between Edge foreground and the tool.
        await Task.Delay(10250,ct);
        await Check(target,ct);
        for(int i=0;i<2;i++)
        {
            try { Inspect(target); }
            catch(Exception e) when(e is COMException or ElementNotAvailableException or InvalidOperationException)
            { Mark($"UIA inspection unstable {e.GetType().Name}"); }
            if (i<1)
            {
                await Task.Delay(1200,ct);
                await Check(target,ct);
            }
        }
        Mark("PASS read-only, zero physical actions");
        return 0;
    }
}
