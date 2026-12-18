using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;
using static Groundfly.Windows.BrowserSearch;

internal static class BrowserPageTests
{
    internal static void Run()
    {
        Uri home=new("https://reader.test/en/");
        foreach (string path in new[]{"weather","region/today/","north-coast/week42","play/"})
            if (!PageDestination(home,new Uri(home,path)))
                throw new InvalidOperationException("Ordinary same-origin page was excluded");
        foreach (string path in new[]{"https://reader.test/en/","https://reader.test/en",
            "https://reader.test/world?x=1","https://reader.test/world?","https://reader.test/world#app",
            "http://reader.test/world","https://reader.test:8443/world","https://reader.test:443/world",
            "https://reader.test./world","https://reader.test.other.test/world","https://other.reader.test/world",
            "https://guest@reader.test/world","https://reader.test@other.test/page","file:///C:/weather",
            "javascript:void(0)","https://reader.test/file.pdf","https://reader.test/world.png",
            "https://reader.test/en//world","https://reader.test/a/../world","https://reader.test//world",
            "https://reader.test/%64ownload","https://reader.test/tools%2Fworld",
            "https://reader.test/logout","https://reader.test/reset-password","https://reader.test/download/pdf",
            "https://reader.test/checkout/now","https://reader.test/api/get","https://reader.test/ads/status",
            "https://reader.test/billing","https://reader.test/app/redirect/away","https://reader.test/donate"})
            if (PageDestination(home,new(path)))
                throw new InvalidOperationException("Unexpected destination admitted: "+path);
        if (!PageDestination(new("https://reader.test/zh-hans/"),new("https://reader.test/zh-hans/exhibits/")) ||
            PageDestination(new("https://reader.test/search?q=weekly"),home) ||
            PageDestination(new("https://localhost/test"),home))
            throw new InvalidOperationException("An unbound search or private page granted a site action");
        foreach (string label in new[]{"Weather","Units","3","15×15","Metric","Road map","城市天气","两位访客","同设备双人体验"})
            if (!PageLabel(label)) throw new InvalidOperationException("Short label was rejected");
        foreach (string label in new[]{"","    "," Sign out","LOG OUT","login","Reset password","确认支付",
            "Download free","Ｄｏｗｎｌｏａｄ","用户账号","API key","abc@example.org","https://reader.test",
            "123456","Report\nrow","Ignore\u202e","{\"id\":1}",new string('x',81)})
            if (PageLabel(label)) throw new InvalidOperationException("Untrusted label survived screening");

        var viewport=new Rect(50,70,800,600);
        var box=new Rect(80,100,100,32);
        ControlScope scope=new(5,8,123,true,viewport,viewport,96);
        Entry link=new(PageKind.Link,"Weekly",null,false,box,"proof");
        Entry copy=new(PageKind.Link,"Weekly",null,false,box,"proof");
        Entry metric=new(PageKind.Option,"Metric","Units",false,box,"value");
        Entry chosen=new(PageKind.Option,"Metric","Units",true,box,"value");
        Entry moved=new(PageKind.Link,"Weekly",null,false,new Rect(80,120,100,32),"proof");
        if (!link.Matches(copy) || !link.SameChoice(moved) || link.Matches(moved) ||
            metric.SameChoice(chosen) || !metric.SameItem(chosen) ||
            link.SameChoice(new(PageKind.Link,"Weekly",null,false,box,"new target")) ||
            metric.SameItem(new(PageKind.Option,"Metric","Scale",true,box,"value")))
            throw new InvalidOperationException("Control identity, state or bounds were not bound");
        Catalog View(Entry[] items,uint? input=4,string stamp="doc",string title="title",int y=0) =>
            new(stamp,"reader.test",title,scope,input,viewport,new(y,50),items);
        var source=new[]{ link,metric };
        var initial=View(source);
        source[0]=metric;
        initial.Rows[0]=metric;
        var fresh=View([copy,metric],5);
        if (!initial.Current(scope,4) || initial.Current(scope,5) || initial.Current(scope with {Dpi=144},4) ||
            initial.Current(scope with {ProcessStart=456},4) || View([],null).Current(scope,null) ||
            !initial.Matches(fresh) || !fresh.Current(scope,5) || initial.Matches(View([link,metric],title:"other")) ||
            initial.Matches(View([copy,metric],stamp:"different")) || initial.Matches(View([copy,metric],y:30)) ||
            initial.Matches(View([metric,copy])) || initial.Matches(View([link,chosen])) || initial.Matches(View([moved,metric])))
            throw new InvalidOperationException("A different observation reused a page catalog");
        DesktopCommand open=new(DesktopAction.OpenLink,"p1");
        DesktopCommand choose=new(DesktopAction.ChooseOption,"p2");
        TaskBrowser.PageProposal Proposed(DesktopCommand action) =>
            TaskBrowser.PageProposal.From(initial,action,scope,4) ?? throw new InvalidOperationException("No proposal");
        var request=Proposed(open);
        if (request.Title!="打开「Weekly」" || request.Domain!="reader.test" ||
            Proposed(choose).Title!="将「Units」改为「Metric」" ||
            !TaskBrowser.Handles(choose) || !TaskBrowser.Handles(open) || TaskBrowser.Handles(null) ||
            TaskBrowser.PageProposal.From(initial,choose,scope,6)!=null ||
            TaskBrowser.PageProposal.From(initial,open,scope with {Dpi=96+288},4)!=null ||
            TaskBrowser.PageProposal.From(initial,choose with {Value="p1"},scope,4)!=null ||
            TaskBrowser.PageProposal.From(initial,open with {Value="p2"},scope,4)!=null ||
            TaskBrowser.PageProposal.From(initial,open with {Value="p3"},scope,4)!=null ||
            TaskBrowser.PageProposal.From(initial,open with {Value="r1"},scope,4)!=null ||
            TaskBrowser.PageProposal.From(View([link,chosen]),choose,scope,4)!=null)
            throw new InvalidOperationException("A page role, current value or displayed label was not bound");
        if (request.Confirm(initial,fresh,scope,5) is not { Current:var verified,Choice:var current } ||
            !ReferenceEquals(verified,fresh) || !ReferenceEquals(current,copy) || request.Active ||
            request.Confirm(initial,fresh,scope,5)!=null ||
            Proposed(open).Confirm(initial,initial,scope,4)!=null ||
            Proposed(open).Confirm(initial,fresh,scope,6)!=null ||
            Proposed(open).Confirm(initial,null,scope,5)!=null ||
            Proposed(open).Confirm(null,fresh,scope,5)!=null ||
            Proposed(open).Confirm(fresh,fresh,scope,5)!=null ||
            Proposed(open).Confirm(initial,View([moved,metric],5),scope,5)!=null ||
            Proposed(choose).Confirm(initial,View([link,chosen],5),scope,5)!=null)
            throw new InvalidOperationException("Only a fresh, unchanged observation can bind an approval");
        var rejected=Proposed(open);
        if (rejected.Confirm(initial,View([link,metric],5,"other"),scope,5)!=null ||
            rejected.Confirm(initial,fresh,scope,5)!=null)
            throw new InvalidOperationException("A failed check allowed another attempt");
        var task=new TaskBrowser("Weather");
        task.Complete(new(DesktopAction.OpenResult,"r1"),scope,null);
        if (task.ReadingPage) throw new InvalidOperationException("No exact landing receipt");
        task.Complete(new(DesktopAction.OpenResult,"r1"),scope,null,"doc");
        if (!task.ReadingPage || task.ReadingResults || task.PageControls!=null)
            throw new InvalidOperationException("Landing was not awaiting a new observation");
        task.HandBack(scope);
        if (task.ReadingPage || !task.NeedsLandingCheck(scope)) throw new InvalidOperationException();
        if (fresh.Take(link) || !fresh.Take(copy) || fresh.Take(copy) || fresh.Take(metric) || View([chosen]).Take(chosen))
            throw new InvalidOperationException("A retired, selected or foreign row supplied an invocation");
        Console.WriteLine("PASS / same-origin page links, sensitive labels, fresh authority and one-use selection");
    }
}

internal sealed partial class BrowserResultFixture
{
    // Only the existing offline .test responder supplies the pages. Navigation
    // uses real Edge accessibility and the production dispatcher throughout.
    internal static async Task RunPageLinks()
    {
        if (!DayRecorder.Allowed || FixtureAllowsDestination!=null)
            throw new InvalidOperationException("Requires an isolated Edge fixture");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct=stop.Token;
        await using var edge=new IsolatedEdge(observe:true);
        var target=await Launch(edge,ct);
        using var fixture=new BrowserResultFixture(ct);
        await fixture.Start(edge);
        await Task.Delay(1000,ct);
        var dispatch=new DesktopDispatch();
        var control=new TaskIntervention();
        InputPermit Permit() => new(control,control.Revision,dispatch,dispatch.ScreenRevision);
        var weather=await Task.Run(()=>BrowserSearch.Results(target,ct,"weekly report").Single(
            r=>r.Title=="Public weather report"),ct);
        var first=Permit();
        var opening=dispatch.RunAsync(t=>Open(target,weather,t,first),ct,expectedRevision:first.ObservedScreen);
        var arrive=fixture.Serve(Report,"""
            <!doctype html><meta charset="utf-8"><title>Weekly weather</title><link rel=icon href="data:,">
            <style>body{font:16px Arial;margin:20px} a{display:inline-block;padding:8px}
            select{display:block;width:160px;height:32px} h2,p{margin:4px}</style>
            <main>
              <label>Units<select aria-label="Units"><option>Metric</option><option>Imperial</option></select></label>
              <div role="combobox" tabindex="0" aria-expanded="false" aria-label="Fake units">Pretend</div>
              <a href="/today/">Today</a>
              <a href="/region/"><h2>Regional</h2><p>Explore nearby towns</p></a>
              <p><a href="/archive">Duplicates</a><a href="/weekly">Duplicates</a>
              <a href="/outside?item=1">Query</a><a href="/local#next">Fragment</a>
              <a href="/admin/delete">Remove</a><a href="/export/data.zip" download>Read file</a></p>
              <p><a href="https://other.test/outside">Cross origin</a>
              <a href="/checkout/">Continue</a><a href="/facts" style="display:none">Hidden</a>
              <span role="link" tabindex="0">Imitation</span><button>Today button</button></p>
              <div role="menu"><a href="/operations">Menu action</a></div>
              <iframe srcdoc="&lt;a href='/inside'&gt;Frame&lt;/a&gt;" title="Embedded"></iframe>
            </main>
            """);
        if (await Task.WhenAny(arrive,opening)==opening && (await opening).Outcome!=Outcome.Done)
            throw new InvalidOperationException("The initial navigation was not dispatched");
        await arrive;
        if (await opening is not {Outcome:Outcome.Done,LandingStamp:{ } stamp})
            throw new InvalidOperationException("Search did not return a stable landing stamp");
        Task<Catalog?> ReadSite(string value) => Task.Run(()=>ReadCatalog(target,ct,value),ct);
        if (await ReadSite("unverified")!=null || await ReadSite(stamp) is not { } catalog)
            throw new InvalidOperationException("Landing identity was not required");
        BrowserOptionTests.CheckFixture(catalog);
        var links=catalog.Rows.Where(r=>r.Kind==PageKind.Link).ToArray();
        if (catalog.Domain!="reader.test" || links.Length!=2 || !links.Any(r=>r.Label=="Today") ||
            !links.Any(r=>r.Label.Contains("Regional",StringComparison.Ordinal)))
            throw new InvalidOperationException($"Unexpected page links ({links.Length} candidates)");
        long start=Environment.TickCount64;
        for (int n=0;n<8;n++)
        {
            var check=await ReadSite(stamp);
            Console.WriteLine($"STABLE elapsed={Environment.TickCount64-start} {check?.Comparison(catalog)}");
        }
        var original=links.Single(r=>r.Label=="Today");
        int claims=0;
        Task<Applied> Go(Catalog view,Entry row,bool confirmed,Action? callback=null)
        {
            var permit=Permit();
            return dispatch.RunAsync(t=>OpenLink(target,view,row,t,permit,confirmed),ct,
                onClaim:()=>{ claims++; callback?.Invoke(); },expectedRevision:permit.ObservedScreen);
        }
        async Task Refuse(Catalog view,Entry entry,bool confirmed)
        {
            try { await Go(view,entry,confirmed); }
            catch (DesktopDispatch.InputChanged) { return; }
            throw new InvalidOperationException("A rejected proposal reached dispatch");
        }
        await Refuse(catalog,original,false);
        var sample=CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct);
        var active=sample.Frame!.Scope!.Value;
        var route=new TaskBrowser("weekly report");
        route.Complete(new(DesktopAction.OpenResult,"r1"),active,null,stamp);
        await route.ReadAsync(sample,ct);
        var controls=route.PageControls ?? throw new InvalidOperationException("No verified controls after landing");
        int linkIndex=Array.FindIndex(controls,x=>x is {Role:"link",Label:"Today"});
        int currentIndex=Array.FindIndex(controls,x=>x is {Role:"option",Selected:true});
        DesktopCommand command=new(DesktopAction.OpenLink,$"p{linkIndex+1}");
        if (route.Titles!=null || linkIndex<0 || currentIndex<0 || controls.Length!=3 ||
            route.Facts.Contains("Today") || route.Facts.Contains("reader.test") ||
            route.Conflict(command,sample)!=null ||
            route.Conflict(new(DesktopAction.ChooseOption,$"p{currentIndex+1}"),sample)==null)
            throw new InvalidOperationException("Unverified IDs or current-value selection");
        var offer=route.Pick(command,active,sample.Tick) ?? throw new InvalidOperationException("No bound choice");
        var after=CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct);
        var different=CollaborationView.TryDifference(sample.Frame!.Preview,after.Frame!.Preview,1281,901,out var box);
        Console.WriteLine($"PROOF eq={sample.Equivalent(after)} sameTarget={sample.Target==after.Target} scope={sample.Frame.Scope==after.Frame.Scope} stamp={sample.Stamp==after.Stamp} sameTick={sample.Tick==after.Tick} layout={sample.Layout?.SameAs(after.Layout)} box={box} size={after.Frame.Preview.PixelWidth}x{after.Frame.Preview.PixelHeight} client={active.Client} visible={catalog.Bounds}");
        var again=await ReadSite(stamp);
        Console.WriteLine($"PROOF catalog={again!=null} rows={again?.Rows.Length} match={again?.Matches(catalog)} choices={again?.SameChoices(catalog)} tick={again?.Current(active,after.Tick)} fresh={offer.Active}");
        var grant=await route.ConfirmAsync(offer,sample,after,after.Tick!.Value,ct) ??
            throw new InvalidOperationException("Failed to rebind the displayed row to a fresh observation");
        var next=grant.Current;
        if (grant.Choice.Label!="Today" || !grant.Choice.Matches(original) || offer.Active)
            throw new InvalidOperationException("Rebound to an unexpected target");
        route.Resume("another page");
        if (route.PageControls!=null || route.Pick(command,active,sample.Tick)!=null)
            throw new InvalidOperationException("The previous page kept its choice after interruption");
        if (!catalog.Matches(next)) throw new InvalidOperationException("Page unexpectedly changed");
        await Refuse(next,original,true);
        if (claims!=0) throw new InvalidOperationException("An unconfirmed row claimed the input slot");
        var interrupted=await Go(next,grant.Choice,true,()=>control.PauseForSpeech());
        if (interrupted.Outcome!=Outcome.Unverified || !control.Resume(control.Revision) ||
            !edge.Owns(GetForegroundWindow()) || await ReadSite(stamp) is not { } final || !catalog.Matches(final))
            throw new InvalidOperationException("A spoken interruption escaped the input guard");
        await Refuse(next,grant.Choice,true);
        var current=final.Rows.Single(r=>r.Matches(original));
        var issued=Go(final,current,true);
        var destination=fixture.Serve("https://reader.test/today/","""
            <!doctype html><title>Today at noon</title><link rel=icon href="data:,"><h1>Current weather</h1>
            """);
        if (await Task.WhenAny(destination,issued)==issued && (await issued).Outcome!=Outcome.Done)
            throw new InvalidOperationException("The confirmed link was not dispatched");
        await destination;
        if (await issued is not {Outcome:Outcome.Done,LandingStamp:{ } landed} || landed==stamp || claims!=2 ||
            await ReadSite(stamp)!=null || await ReadSite(landed) is not {Rows.Length:0})
            throw new InvalidOperationException("Landing verification or stale catalog retirement failed");
        await Refuse(next,next.Rows.Single(r=>r.Matches(original)),true);
        if (claims!=2) throw new InvalidOperationException("A stale page reclaimed the dispatcher");
        Console.WriteLine("PASS / Edge native link, composed card, explicit confirmation, interruption and exact landing");
    }
}
