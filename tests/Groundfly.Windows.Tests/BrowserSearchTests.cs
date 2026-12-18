using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Point=System.Windows.Point;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Hosted test only. No provider, credentials, site selection or board
// gestures. Scroll only the verified foreground search result document.
internal sealed class BrowserSearchTests(IsolatedEdge edge, DesktopTarget target, CancellationToken ct)
{
    static readonly string[] Queries=["双人五子棋","五子棋网站"];
    internal const string Ply="https://gomoku.plyyard.com/zh/board/";
    internal const string Pili="https://cn.piliapp.com/game/gomoku/";
    internal const string Puzzle="https://puzzlepave.com/zh/gomoku";
    static readonly Condition Shown=new PropertyCondition(AutomationElement.IsOffscreenProperty,false);
    static readonly TreeWalker Walker=TreeWalker.RawViewWalker;
    static readonly Regex Gate=new(@"[Cc]aptcha|[Vv]erify you are (?:a )?human|[Vv]erify (?:that )?you.re (?:a )?human|[Uu]nusual traffic|只有一步|验证你是人|人机验证|输入验证码|不是机器人|[Oo]ne last step|[Jj]ust a moment|[Aa]ccess [Dd]enied",RegexOptions.CultureInvariant);
    static string Report => Environment.GetEnvironmentVariable("SEARCH_REPORT") ?? throw new InvalidOperationException();
    static void Log(string text)=>File.AppendAllText(Report,"OBS "+text+"\n",new UTF8Encoding(false));
    readonly DesktopDispatch dispatch=new();
    readonly TaskIntervention control=new();
    bool Current => edge.Owns(target.Handle) && GetForegroundWindow()==target.Handle && InputSurface.Available(target.Handle);
    void Guard()
    {
        ct.ThrowIfCancellationRequested();
        if (!Current) throw new InvalidOperationException();
    }
    static bool Recoverable(Exception e)=>e is ElementNotAvailableException or COMException or InvalidOperationException or
        CollaborationView.Moving or TimeoutException or ArgumentException or NotSupportedException;
    static Uri? Url(AutomationElement item) =>
        item.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string {Length:<=8192} text &&
        Uri.TryCreate(text,UriKind.Absolute,out var address) ? address : null;
    static AutomationElement[] Visible(AutomationElement element, ControlType role) =>
        element.FindAll(TreeScope.Descendants,new AndCondition(Shown,
            new PropertyCondition(AutomationElement.ControlTypeProperty,role))).Cast<AutomationElement>().ToArray();
    static bool Top(AutomationElement root,AutomationElement item)
    {
        for(int depth=0;depth<40;depth++)
        {
            var parent=Walker.GetParent(item);
            if(parent==null || parent.Current.ControlType==ControlType.Document)return false;
            if(Automation.Compare(parent,root))return true;
            item=parent;
        }
        return false;
    }
    AutomationElement? Document()
    {
        Guard();
        var root=AutomationElement.FromHandle(target.Handle);
        var docs=Visible(root,ControlType.Document).Where(d=>d.Current.ProcessId==target.Pid &&
            !d.Current.IsPassword && d.Current.IsEnabled && d.Current.BoundingRectangle is {Width:>=220,Height:>=220} &&
            Top(root,d)).ToArray();
        return docs.Length==1 ? docs[0] : null;
    }
    AutomationElement? Tab()
    {
        Guard();
        var root=AutomationElement.FromHandle(target.Handle);
        var tabs=Visible(root,ControlType.TabItem).Where(t=>t.Current.ProcessId==target.Pid && t.Current.IsEnabled &&
            t.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) is true && Top(root,t)).ToArray();
        return tabs.Length==1 ? tabs[0] : null;
    }
    static string Focus(AutomationElement document)
    {
        var focus=AutomationElement.FocusedElement;
        if(focus==null || focus.Current.ProcessId!=document.Current.ProcessId || focus.Current.IsPassword)return "other";
        string kind=focus.Current.ControlType.ProgrammaticName[12..];
        for (int i=0;i<32&&focus!=null;i++,focus=Walker.GetParent(focus))
            if(Automation.Compare(document,focus))return "doc."+kind;
        return "browser."+kind;
    }
    static bool Blocked(AutomationElement document) =>
        Gate.IsMatch(document.Current.Name) || Visible(document,ControlType.Text).Take(70)
            .Any(t=>!t.Current.IsPassword && Gate.IsMatch(t.Current.Name));
    void Rows(string phase,string query)
    {
        try
        {
            Guard();
            var rows=BrowserSearch.Results(target,ct,query);
            string flags="";
            if(Document() is { } doc)
            {
                foreach(var link in Visible(doc,ControlType.Hyperlink))
                {
                    if(!link.Current.IsPassword && rows.Any(r=>r.Title==link.Current.Name.Trim() && r.Bounds==link.Current.BoundingRectangle))
                    {
                        var addr=Url(link)?.AbsoluteUri;
                        if(addr is Ply or Pili or Puzzle or "https://wuziqi.xuecan.net/" or "https://theworldatplay.com/zh-CN/gomoku")
                            flags+=" "+addr;
                    }
                }
            }
            Log($"{phase} titles={rows.Length} exact={flags}");
        }
        catch(Exception e) when(Recoverable(e)) {Log($"{phase} read={e.GetType().Name}");}
    }
    async Task<bool> Scroll(string key,string query)
    {
        Guard();
        var tick=LastInputTick();
        var scope=ControlScope.Read(target);
        var doc=Document();
        var tab=Tab();
        if(tick==null || tab==null || doc==null || Url(doc) is not { } page || !BrowserSearch.SearchPage(page,query))
        {
            Log($"{key} no_verified_document");
            return false;
        }
        if(Blocked(doc))throw new OperationCanceledException();
        var frame=doc.Current.BoundingRectangle;
        string basic="unavailable";
        try
        {
            var general=target.Locate(new(DesktopAction.Scroll,"down"),ct);
            basic=general.Method.ToString()+"/"+general.CanRunWithConsent+"/"+(general.Bounds==frame);
        }
        catch (Exception e) when(Recoverable(e)) {basic=e.GetType().Name;}
        var list=AutomationElement.FromHandle(target.Handle).FindAll(TreeScope.Subtree,
            new AndCondition(Shown,new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty,true)));
        bool available=doc.TryGetCurrentPattern(ScrollPattern.Pattern,out var pattern);
        Log($"{key} available={available} visible_patterns={list.Count} generic={basic} focus={Focus(doc)}");
        if(pattern is not ScrollPattern scroll)return false;
        var prior=scroll.Current;
        var pct=prior.VerticalScrollPercent;
        var size=prior.VerticalViewSize;
        Log($"{key} vertical={prior.VerticallyScrollable} start_pct={pct:F2} start_size={size:F2}");
        if(!prior.VerticallyScrollable || pct is not (>=0 and <100) || size is not (>0 and <100))return false;
        bool Same() => Current && tick==LastInputTick() && scope==ControlScope.Read(target)
            && Tab() is { } now && Automation.Compare(tab,now) && Document() is { } active &&
            Automation.Compare(doc,active) && frame==active.Current.BoundingRectangle && page==Url(active) &&
            tick==LastInputTick() && Current;
        if(!Same() || scroll.Current.VerticalScrollPercent!=pct || scroll.Current.VerticalViewSize!=size)
        {
            Log($"{key} preflight_changed");
            return false;
        }
        Guard();
        scroll.Scroll(ScrollAmount.NoAmount,ScrollAmount.LargeIncrement);
        var timer=Stopwatch.StartNew();
        long first=-1;
        for(int i=0;i<7;i++)
        {
            await Task.Delay(i==0?45:125,ct);
            if(scroll.Current.VerticalScrollPercent>pct && first<0)first=timer.ElapsedMilliseconds;
        }
        var after=scroll.Current;
        bool same=Same();
        bool progress=same && after.VerticallyScrollable && after.VerticalScrollPercent>pct && after.VerticalScrollPercent<=100;
        Log($"{key} compare_same={same} first_move_ms={first} end_pct={after.VerticalScrollPercent:F2} end_size={after.VerticalViewSize:F2} size_exact={size==after.VerticalViewSize} advanced={progress}");
        return progress;
    }
    async Task RunOne(string query)
    {
        Guard();
        int n=Array.IndexOf(Queries,query)+1;
        string key="q"+n;
        if(!TaskSearch.Valid(query) || !BrowserSearch.IsReady(target,ct))throw new InvalidOperationException();
        bool used=false;
        BrowserSearch.FixtureAllowsSearch=words=>Current && words==query && !used && (used=true);
        BrowserSearch.FixtureAllowsDestination=_=>false;
        var permit=new BrowserSearch.InputPermit(control,control.Revision,dispatch,dispatch.ScreenRevision);
        var response=await dispatch.RunAsync(t=>BrowserSearch.Search(target,query,t,permit),ct,
             expectedRevision:permit.ObservedScreen);
        Log($"{key} submit={response.Outcome} frame={target.Frame.Width}x{target.Frame.Height}");
        if(response.Outcome!=Outcome.Done)return;
        await Task.Delay(2500,ct);
        if(Document() is not { } doc || Blocked(doc)) throw new OperationCanceledException();
        Rows(key+"_initial",query);
        if(await Scroll(key+"_first",query))
        {
            Rows(key+"_below",query);
            if(await Scroll(key+"_second",query)) Rows(key+"_more",query);
        }
    }
    async Task Board(string address)
    {
        var scope=ControlScope.Read(target);
        ChromiumAccessibility.Prepare(target,scope,ct);
        AutomationElement? doc=null;
        for(int i=0;i<22;i++)
        {
            Guard();
            try
            {
                if(Document() is { } page && Url(page)?.AbsoluteUri==address && !string.IsNullOrWhiteSpace(page.Current.Name))
                {
                    doc=page;
                    break;
                }
            }
            catch(Exception e) when(Recoverable(e)) { }
            await Task.Delay(400,ct);
        }
        await Task.Delay(2500,ct);
        if(doc==null || Document() is not { } fresh || Url(fresh)?.AbsoluteUri!=address)
        {
            Log("board no_exact_match");
            return;
        }
        if(Blocked(fresh)) {Log("board blocked_stop");return;}
        bool correct=fresh.Current.Name.Contains("五子棋")||fresh.Current.Name.Contains("Gomoku",StringComparison.OrdinalIgnoreCase);
        Log($"board exact={address} expected_title={correct} viewport={fresh.Current.BoundingRectangle.Width}x{fresh.Current.BoundingRectangle.Height}");
        if(!correct)return;
        for(int sample=1;sample<=2;sample++)
        {
            Guard();
            if(Document() is not { } loaded || Url(loaded)?.AbsoluteUri!=address || Blocked(loaded))return;
            var children=loaded.FindAll(TreeScope.Descendants,Shown).Cast<AutomationElement>().Take(850).ToArray();
            var squares=children.Where(c=>c.Current.ProcessId==target.Pid && !c.Current.IsPassword && c.Current.IsEnabled &&
                 c.Current.BoundingRectangle is {Width:>=145,Height:>=145} b && Math.Abs(b.Width-b.Height)<32).ToArray();
            int images=0,tags=0,canvases=0,bound=0;
            var layout=DesktopScreen.Current() ?? throw new InvalidOperationException();
            var desktop=layout.Bounds;
            foreach(var e in squares.Take(15))
            {
                var r=e.Current.BoundingRectangle;
                var at=new Point(r.Left+r.Width/2,r.Top+r.Height/2);
                var hit=AutomationElement.FromPoint(at);
                bool self=hit!=null && Automation.Compare(e,hit);
                bool fits=BrowserCanvas.Fits(scope,r,at) && loaded.Current.BoundingRectangle.Contains(r);
                bool image=e.Current.ControlType==ControlType.Image;
                if(image)images++;
                bool tag=self && CanvasNode.At(at,r);
                if(tag)tags++;
                var surface=BrowserCanvas.At(scope,at,ct);
                bool matches=surface!=null && surface.Surface==r;
                if(matches)canvases++;
                bool bind=false;
                if(matches)
                {
                    int x=(int)Math.Round(1000*(at.X-desktop.Left)/(desktop.Width-1));
                    int y=(int)Math.Round(1000*(at.Y-desktop.Top)/(desktop.Height-1));
                    var view=CollaborationView.Read(target,1,false,true,ct);
                    var preview=VisualClick.Bind(view,new(DesktopAction.Click,"test",Point:new ImagePoint(x,y)),ct);
                    bind=preview!=null && preview.Surface==r;
                    if(bind)bound++;
                }
                Log($"board sample={sample} role={e.Current.ControlType.ProgrammaticName[12..]} size={r.Width}x{r.Height} fits={fits} self={self} hit={hit?.Current.ControlType.ProgrammaticName[12..]} ia2_canvas={tag} surface={matches} bind_only={bind}");
            }
            bool black=children.Where(c=>c.Current.ControlType==ControlType.Text && !c.Current.IsPassword)
                .Any(c=>c.Current.Name is "轮到黑棋" or "轮到黑方" or "Black to play");
            Log($"board sample={sample} visible_squares={squares.Length} image={images} ia2={tags} identified={canvases} preview={bound} black_to_play={black} no_input=True");
            await Task.Delay(900,ct);
        }
    }
    internal static async Task<int> Run()
    {
        if(!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/test/browser-task")return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(190));
        var ct=stop.Token;
        try
        {
            await using var edge=new IsolatedEdge();
            var browser=await BrowserResultFixture.Launch(edge,ct);
            var test=new BrowserSearchTests(edge,browser,ct);
            var bounds=DesktopScreen.Current()?.Bounds;
            Log($"desktop={bounds?.Width}x{bounds?.Height}");
            foreach(var query in Queries)
            {
                try { await test.RunOne(query); }
                catch(Exception e) when(Recoverable(e)) { Log($"scroll stopped={e.GetType().Name}"); }
                if(!test.Current)break;
                await Task.Delay(800,ct);
            }
        }
        catch(Exception e) { Log($"search stopped={e.GetType().Name}"); }
        finally
        {
            BrowserSearch.FixtureAllowsSearch=null;
            BrowserSearch.FixtureAllowsDestination=null;
        }
        foreach(var address in new[]{Ply,Pili,Puzzle})
        {
            if(ct.IsCancellationRequested)return 1;
            Log($"inspect {address}");
            try
            {
                await using var edge=new IsolatedEdge(publicBoard:address);
                var browser=await BrowserResultFixture.Launch(edge,ct);
                await new BrowserSearchTests(edge,browser,ct).Board(address);
            }
            catch(Exception e){Log($"board stopped={e.GetType().Name}");}
        }
        Log("completed no_board_input");
        return 0;
    }
}
