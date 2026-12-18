using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Supply offline HTML responses solely to the test-owned Edge process.
// No production path connects to DevTools. The synthetic .test pages receive
// no requests from the network, script, cookies, credentials, or model input.
internal sealed partial class BrowserResultFixture(CancellationToken ct) : IDisposable
{
    const string Search = "https://reader.test/search?q=weekly+report";
    const string Report = "https://reader.test/report";
    const string Html = """
        <!doctype html><meta charset="utf-8"><title>Weekly report results</title>
        <link rel="icon" href="data:,">
        <h1>Results</h1><a href="/navigation">Navigation</a>
        <h2><a href="/report">Public weather report</a></h2>
        <a href="/news"><h3>Public weather news</h3></a>
        <h2><a href="/copy">Duplicate</a></h2><h2><a href="/other">Duplicate</a></h2>
        <h2><a href="about:blank">Local link</a></h2>
        <h2 hidden><a href="/hidden">Hidden heading</a></h2>
        <input aria-label="Address and search bar">
        <div role="tab" aria-selected="true">Page tab</div>
        """;

    readonly ClientWebSocket socket = new();
    int id;
    public void Dispose() => socket.Dispose();

    async Task<int> Send(string method, object data)
    {
        int next=++id;
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new { id=next,method,@params=data });
        await socket.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Text,true,ct);
        return next;
    }

    async Task<JsonElement> Read(Func<JsonElement,bool> need)
    {
        var storage = new byte[32768];
        while (true)
        {
            int used=0;
            while (true)
            {
                if (used>=storage.Length) throw new InvalidOperationException("Unexpected test event size");
                var part=await socket.ReceiveAsync(new ArraySegment<byte>(storage,used,storage.Length-used),ct);
                if (part.MessageType!=WebSocketMessageType.Text) throw new InvalidOperationException("Unexpected test event");
                used+=part.Count;
                if (part.EndOfMessage) break;
            }
            using var parsed=JsonDocument.Parse(new ReadOnlyMemory<byte>(storage,0,used));
            var packet=parsed.RootElement;
            if (packet.TryGetProperty("error",out _)) throw new InvalidOperationException("Offline browser event failed");
            if (need(packet)) return packet.Clone();
        }
    }

    async Task Start(IsolatedEdge edge)
    {
        int port=await edge.ObserverPortAsync(ct);
        using var client=new HttpClient(new SocketsHttpHandler { UseProxy=false,AllowAutoRedirect=false });
        using var list=JsonDocument.Parse(await client.GetStringAsync($"http://127.0.0.1:{port}/json/list",ct));
        var tab=list.RootElement.EnumerateArray().Single(t=>t.GetProperty("type").GetString()=="page" &&
            t.GetProperty("url").GetString()=="about:blank");
        var endpoint=new Uri(tab.GetProperty("webSocketDebuggerUrl").GetString()!);
        if (endpoint.Scheme!="ws" || endpoint.Host!="127.0.0.1" || endpoint.Port!=port ||
            !endpoint.AbsolutePath.StartsWith("/devtools/page/",StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected local test endpoint");
        socket.Options.Proxy=null;
        await socket.ConnectAsync(endpoint,ct);
        int ack=await Send("Fetch.enable",new { patterns=new[]{new { urlPattern="https://reader.test/*" }} });
        await Read(e=>e.TryGetProperty("id",out var i) && i.GetInt32()==ack);
        await Send("Page.navigate",new { url=Search });
        await Serve(Search,Html);
    }

    async Task Serve(string expected, string html)
    {
        var paused=await Read(e=>e.TryGetProperty("method",out var key) && key.GetString()=="Fetch.requestPaused");
        var envelope=paused.GetProperty("params");
        if (envelope.GetProperty("request").GetProperty("url").GetString()!=expected)
            throw new InvalidOperationException("Wrong browser request");
        int ack=await Send("Fetch.fulfillRequest",new {
            requestId=envelope.GetProperty("requestId").GetString(),responseCode=200,
            responseHeaders=new[] {new {name="Content-Type",value="text/html; charset=UTF-8"}},
            body=Convert.ToBase64String(Encoding.UTF8.GetBytes(html))
        });
        await Read(e=>e.TryGetProperty("id",out var i) && i.GetInt32()==ack);
    }

    static void Queries()
    {
        if (BrowserSearch.Exact(new("https://reader.test/#/results"),new("https://reader.test/#/unrelated")) ||
            !BrowserSearch.Exact(new("https://reader.test/#/results"),new("https://reader.test/#/results")))
            throw new InvalidOperationException("Destination verification must include the application route");
        foreach (string query in new[]{"景点 天气","Native browser test","Road trip 2027","程序设计"})
            if (!BrowserSearch.ValidQuery(query)) throw new InvalidOperationException("Search words rejected");
        foreach (string query in new[]{"","x","42","localhost:8080","https://example.org/search", "example.org",
            "file:///c:/path","edge://settings","browser.exe","C:\\test","？网址","a\nb","a\tb","a  b","%20",
            "cmd","PowerShell GetHelp","pwsh","query→here","新闻。com","news;exit","notes|more","姓名@email",
            "name#fragment","名前！","outside\u202Ename", " space","space ",new string('x',73)})
            if (BrowserSearch.ValidQuery(query)) throw new InvalidOperationException("Invalid search accepted");
        foreach (string address in new[]{"https://reader.test/?q=weekly+report",
            "https://reader.test/find?start=4&term=weekly%20report&more=yes"})
            if (!BrowserSearch.SearchPage(new(address),"weekly report"))
                throw new InvalidOperationException("Query not verified");
        foreach (string address in new[]{"http://reader.test/?q=weekly+report","https://127.0.0.1/?q=weekly+report",
            "https://server.local/?q=weekly+report","https://account@reader.test/?q=weekly+report",
            "https://reader.test/?q=another+weekly+report","https://reader.test/#q=weekly+report",
            "https://site.localhost/?q=weekly+report","https://reader.test/?q=%3F+weekly+report"})
            if (BrowserSearch.SearchPage(new(address),"weekly report"))
                throw new InvalidOperationException("Invalid search proof accepted");
        Console.WriteLine("PASS / public query validation and full query-value readback");
    }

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

    internal static async Task Run()
    {
        Queries();
        if (!DayRecorder.Allowed) throw new InvalidOperationException("Requires a disposable test desktop");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct=stop.Token;
        await using var edge=new IsolatedEdge(observe:true);
        var target=await Launch(edge,ct);
        try
        {
            BrowserSearch.IsReady(target,new CancellationToken(true));
            throw new InvalidOperationException("Cancelled preflight was not stopped");
        }
        catch (OperationCanceledException) { }
        if (!await Task.Run(()=>BrowserSearch.IsReady(target,ct),ct))
            throw new InvalidOperationException("Missing Edge toolbar on blank page");
        using var fixture=new BrowserResultFixture(ct);
        Console.WriteLine("FIXTURE starting offline responses");
        await fixture.Start(edge);
        await Task.Delay(1100,ct);
        if (!await Task.Run(()=>BrowserSearch.IsReady(target,ct),ct))
            throw new InvalidOperationException("Page controls obscured the native Edge toolbar");
        Console.WriteLine("PASS / native toolbar preflight, page lookalikes and cancellation");
        Console.WriteLine("FIXTURE reading headings");
        var rows=await Task.Run(()=>BrowserSearch.Results(target,ct,"weekly report"),ct);
        Console.WriteLine($"FIXTURE titles={rows.Length} direct={rows.Count(r=>r.Title=="Public weather report")} nested={rows.Count(r=>r.Title=="Public weather news")}");
        if (rows.Length!=2 || !rows.Select(r=>r.Title).SequenceEqual(["Public weather report","Public weather news"]) ||
            BrowserSearch.Results(target,ct,"other terms").Length!=0)
            throw new InvalidOperationException("Unexpected headings or search context");

        var lookup=new TaskBrowser("weekly report");
        var view=CollaborationView.Read(target,1,false,true,ct);
        var original=BrowserSearch.ReadPage(target,ct,"weekly report") ?? throw new InvalidOperationException();
        var searchScope=view.Frame!.Scope!.Value;
        var resized=new TaskBrowser("weekly report");
        var previousDpi=searchScope with {Dpi=searchScope.Dpi+24};
        resized.Complete(new(DesktopAction.WebSearch,"weekly report"),previousDpi,original.Stamp);
        await resized.ReadAsync(view,ct);
        if (resized.BoundPage) throw new InvalidOperationException("A changed surface leaked through before handback");
        resized.Resume(null);
        await resized.ReadAsync(view,ct);
        if (resized.Titles is not { Length:2 } || !resized.BoundPage ||
            resized.Find(new(DesktopAction.OpenResult,"r1"),previousDpi,view.Tick)!=null)
            throw new InvalidOperationException("An explicit handback failed to bind only the fresh geometry");
        lookup.Complete(new(DesktopAction.WebSearch,"weekly report"),searchScope,original.Stamp);
        await lookup.ReadAsync(view,ct);
        if (lookup.Titles is not ["Public weather report","Public weather news"] ||
            lookup.Facts.Contains("Public weather",StringComparison.Ordinal) || lookup.Evidence.Length>160)
            throw new InvalidOperationException("Titles must be ordered data, separate from result guidance");
        var current=CollaborationView.Read(target,1,false,true,ct);
        if (!await lookup.SameResults(view,current,ct) ||
            await lookup.SameResults(view,current with {Tick=current.Tick+1},ct) ||
            await lookup.SameResults(view,current with {Stamp=new(2,current.Stamp.Title)},ct))
            throw new InvalidOperationException("Search result history must remain in the same browser observation");
        lookup.Resume(null);
        if (lookup.Titles!=null) throw new InvalidOperationException("Stale search titles survived handback");
        if (await lookup.SameResults(view,current,ct)) throw new InvalidOperationException("Old IDs survived handback");
        lookup.Resume("open the second one");
        var second=new DesktopCommand(DesktopAction.OpenResult,"r2");
        if (lookup.Find(second,searchScope,current.Tick)!=null) throw new InvalidOperationException("Retained result ID");
        await lookup.ReadAsync(current,ct);
        if (lookup.Reordered() || lookup.Find(second,searchScope,current.Tick)?.Title!="Public weather news" ||
            lookup.Allows("weekly report"))
            throw new InvalidOperationException("Voice correction lost the page or granted an old search");
        BrowserSearch.ResultPage SameDocument(BrowserSearch.Result[] visible) =>
            new(original.Stamp,searchScope,current.Tick,original.Bounds,original.Scroll,visible);
        var item=rows[0];
        var otherLink=new BrowserSearch.Result(item.Title,item.Domain,item.Bounds,searchScope,current.Tick,"other");
        if (!original.SameChoices(SameDocument(rows)) || original.SameChoices(SameDocument([rows[1],rows[0]])) ||
            original.SameChoices(SameDocument([otherLink,rows[1]])) || original.SameChoices(SameDocument([rows[1]])))
            throw new InvalidOperationException("A new result, order or destination reused the old selection");
        Console.WriteLine("PASS / stable result identity and invalidation on input, revision or handback");

        var dispatch=new DesktopDispatch();
        var control=new TaskIntervention();
        BrowserSearch.InputPermit Permit() => new(control,control.Revision,dispatch,dispatch.ScreenRevision);
        int claims=0;
        async Task Reject(DesktopDispatch.PreviewInput? input)
        {
            try
            {
                var guard=Permit();
                await dispatch.RunAsync(t=>BrowserSearch.Open(target,rows[0],t,guard),ct,
                    onClaim:()=>claims++,previewInput:input);
            }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Invalid browser choice was dispatched");
        }
        await Reject(new(1,()=>2));
        Console.WriteLine("FIXTURE stale preview rejected");
        // A spoken intervention does not affect LastInputInfo. Invalidate
        // the permission at the actual claim. A stale invoke would navigate
        // the test page and consume the fixture's single pending response.
        var initialTick=LastInputTick();
        foreach (bool search in new[] { true,false })
        {
            var before=Permit();
            var stopped=await dispatch.RunAsync(t=>search ?
                BrowserSearch.Search(target,"weekly report",t,before) :
                BrowserSearch.Open(target,rows[0],t,before),ct,
                onClaim:()=>control.PauseForSpeech(),expectedRevision:before.ObservedScreen);
            if (stopped.Outcome!=Outcome.Unverified || !control.Paused || !control.Resume(control.Revision) ||
                !edge.Owns(GetForegroundWindow()) || LastInputTick()!=initialTick ||
                !BrowserSearch.Results(target,ct,"weekly report").Any(r=>r.Matches(rows[0])))
                throw new InvalidOperationException("A spoken pause allowed browser input after the claim");
        }
        Console.WriteLine("PASS / speech veto at claim preserved the same search tab, result and input tick");
        var allowed=Permit();
        var action=dispatch.RunAsync(t=>BrowserSearch.Open(target,rows[0],t,allowed),ct,onClaim:()=>claims++);
        var landing=fixture.Serve(Report,"<!doctype html><title>Public weather report</title><link rel=icon href='data:,'><h1>Weather</h1>");
        if (await Task.WhenAny(action,landing)==action && (await action).Outcome!=Outcome.Done)
            throw new InvalidOperationException("No verified document change");
        await landing;
        Console.WriteLine("FIXTURE selected document requested");
        var result=await action;
        Console.WriteLine($"FIXTURE opened={result.Outcome} claims={claims}");
        await Reject(null);
        if (result.Outcome!=Outcome.Done || claims!=1 || !edge.Owns(GetForegroundWindow()))
            throw new InvalidOperationException("Browser navigation was not verified");
        Console.WriteLine("PASS / native Edge UIA search headings, verified click, stale preview and stale result refused");

        // A full-height result card can hide every selectable heading. It
        // is still the same verified top-level document, not a blank check
        // to send PageDown to whichever control happens to have focus.
        await fixture.Send("Page.navigate",new { url=Search });
        await fixture.Serve(Search,"""
            <!doctype html><meta charset="utf-8"><title>Long search results</title>
            <link rel="icon" href="data:,">
            <div style="height:105vh">Summary</div>
            <h2><a href="/report">Public weather report</a></h2>
            <div style="height:135vh"></div>
            """);
        await Task.Delay(650,ct);
        var page=await Task.Run(()=>BrowserSearch.ReadPage(target,ct,"weekly report"),ct);
        if (page is not { Rows.Length:0,Scroll.CanAdvance:true })
            throw new InvalidOperationException($"Empty search viewport was not measurable, rows={page?.Rows.Length} offset={page?.Scroll?.Offset}");
        var empty=new TaskBrowser("weekly report");
        empty.Complete(new(DesktopAction.WebSearch,"weekly report"),searchScope,page.Stamp);
        await empty.ReadAsync(CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct),ct);
        if (empty.Titles is not [] || empty.HasResults || empty.Next==null)
            throw new InvalidOperationException("A verified empty viewport must be distinct from an unbound page");
        empty.Resume("open the first one");
        await empty.ReadAsync(CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct),ct);
        if (empty.Reordered() || empty.Titles is not [])
            throw new InvalidOperationException("The first re-read should still be empty");
        if (!BrowserSearch.Inspect(target,ct,"weekly report",original.Stamp).Left ||
            BrowserSearch.Inspect(target,ct,"weekly report",page.Stamp).Left)
            throw new InvalidOperationException("Reloading identical search words must retire the original document");
        await lookup.ReadAsync(CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct),ct);
        if (!lookup.ReadingResults || lookup.BoundPage)
            throw new InvalidOperationException("A different document silently acquired the previous search");
        lookup.Resume(null);
        await lookup.ReadAsync(CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct),ct);
        if (lookup.ReadingResults || lookup.BoundPage)
            throw new InvalidOperationException("Explicit handback failed to retire a changed document");
        resized.Resume("open the first one");
        await resized.ReadAsync(CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct),ct);
        if (resized.ReadingResults || resized.BoundPage || !resized.Reordered() || resized.Reordered() ||
            resized.Allows("open"))
            throw new InvalidOperationException("A spoken choice crossed into a replacement document");
        Console.WriteLine("PASS / corrected selection re-read and different document with the same query rejected");
        var paused=Permit();
        var vetoed=await dispatch.RunAsync(t=>BrowserSearch.NextPage(target,page,t,paused),ct,
            onClaim:()=>control.PauseForSpeech(),expectedRevision:paused.ObservedScreen);
        if (vetoed.Outcome!=Outcome.Unverified || !control.Paused || !control.Resume(control.Revision) ||
            BrowserSearch.ReadPage(target,ct,"weekly report") is not { } stable || !page.Matches(stable))
            throw new InvalidOperationException("A paused scroll changed the viewport");
        var advance=Permit();
        var scrolled=await dispatch.RunAsync(t=>BrowserSearch.NextPage(target,stable,t,advance),ct,
            expectedRevision:advance.ObservedScreen);
        var next=await Task.Run(()=>BrowserSearch.ReadPage(target,ct,"weekly report"),ct);
        Console.WriteLine($"FIXTURE scroll={scrolled.Outcome} offset={next?.Scroll?.Offset:F3} headings={next?.Rows.Length}");
        if (scrolled.Outcome!=Outcome.Done || next is not { Rows:[{Title:"Public weather report"}] } ||
            stable.Matches(next) || next.Rows[0].Matches(rows[0]))
            throw new InvalidOperationException("A new viewport must have independent result identities");
        var repeat=Permit();
        try
        {
            await dispatch.RunAsync(t=>BrowserSearch.NextPage(target,stable,t,repeat),ct,
                onClaim:()=>claims++,expectedRevision:repeat.ObservedScreen);
            throw new Exception("The previous scroll position was replayed");
        }
        catch (DesktopDispatch.InputChanged) { }
        if (claims!=1) throw new InvalidOperationException("Stale scroll acquired input");
        Console.WriteLine("PASS / empty search viewport, speech veto, verified document scroll and stale position refusal");

        // The first read after speech matched. Now simulate a resample
        // after a layout change retired the original proposal.
        var shown=CollaborationView.Read(target,dispatch.ScreenRevision,false,true,ct);
        await empty.ReadAsync(shown,ct);
        if (!empty.Reordered() || empty.Titles is not ["Public weather report"])
            throw new InvalidOperationException("New headings inherited an ordinal from an empty viewport");
        var gatePermit=Permit();
        var navigate=dispatch.RunAsync(t=>BrowserSearch.Open(target,next.Rows[0],t,gatePermit),ct,
            onClaim:()=>claims++,expectedRevision:gatePermit.ObservedScreen);
        var gate=fixture.Serve(Report,"""
            <!doctype html><title>Public weather report</title><link rel=icon href="data:,">
            <h1>Verify you are human</h1>
            """);
        if (await Task.WhenAny(navigate,gate)==navigate && (await navigate).Outcome!=Outcome.Unverified)
            throw new InvalidOperationException("Premature navigation receipt");
        await gate;
        var held=await navigate;
        if (claims!=2 || held is not { Outcome:Outcome.Unverified,CanReview:true,Message:BrowserSearch.Verification } ||
            held.GestureTick!=LastInputTick())
            throw new InvalidOperationException("A matching HTTPS address with a verification page was accepted");
        empty.HandBack(searchScope);
        empty.Resume(null);
        var returned=DesktopTarget.ForDesktop(target.Handle);
        var waiting=CollaborationView.Read(returned,dispatch.ScreenRevision,false,true,ct);
        if (empty.Titles!=null || empty.ReadingResults || !empty.NeedsLandingCheck(waiting.Frame?.Scope) ||
            !empty.NeedsLandingCheck(searchScope with { Dpi=144 }) ||
            empty.NeedsLandingCheck(searchScope with { ProcessStart=searchScope.ProcessStart+1 }) ||
            await empty.CheckLandingAsync(waiting,ct)!=BrowserSearch.Verification ||
            await empty.CheckLandingAsync(waiting with {Tick=null},ct)!=BrowserSearch.Pending)
            throw new InvalidOperationException("Resuming before verification cleared a pending handback");
        await fixture.Send("Page.navigate",new { url=Report });
        await fixture.Serve(Report,"""
            <!doctype html><title>Public weather report</title><link rel=icon href="data:,">
            <h1>Weather</h1><p>Security check</p>
            """);
        await Task.Delay(650,ct);
        var ready=CollaborationView.Read(DesktopTarget.ForDesktop(target.Handle),dispatch.ScreenRevision,false,true,ct);
        if (await empty.CheckLandingAsync(ready,ct)!=null || !empty.NeedsLandingCheck(ready.Frame?.Scope))
            throw new InvalidOperationException("Normal document content was treated as a verification screen");
        empty.AcceptLanding(ready.Frame!.Scope!.Value);
        if (empty.NeedsLandingCheck(searchScope) || claims!=2 || ready.Tick!=waiting.Tick)
            throw new InvalidOperationException("Verification handback replayed a gesture");
        Console.WriteLine("PASS / exact URL with verification heading held, early handback refused, fresh page checked without input");
        await fixture.Send("Page.navigate",new { url=Search });
        await fixture.Serve(Search,Html.Replace("<h1>Results</h1>","<h1>Security check</h1>"));
        await Task.Delay(650,ct);
        var blocked=await Task.Run(()=>BrowserSearch.Inspect(target,ct,"weekly report",null),ct);
        if (blocked is not {Found:null,Interruption:BrowserSearch.Verification} ||
            BrowserSearch.Results(target,ct,"weekly report").Length!=0 || claims!=2)
            throw new InvalidOperationException("A verification screen offered a heading for input");
        Console.WriteLine("PASS / search interstitial exposed no result IDs or scroll authority");
    }
}
