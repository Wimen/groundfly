using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Temporary Windows UIA experiment. Only public searches and PageDown on
// verified result pages. No site visits, CDP access, sign-in or consent.
internal sealed class BrowserSearchTests(IsolatedEdge edge, DesktopTarget target, CancellationToken ct)
{
    static readonly string[] Queries=["五子棋","双人五子棋","五子棋网站","双人五子棋网站","五子棋 双人 同屏 在线玩"];
    static readonly Condition Shown=new PropertyCondition(AutomationElement.IsOffscreenProperty,false);
    static readonly TreeWalker Walker=TreeWalker.RawViewWalker;
    static readonly Regex Gate=new(@"[Cc]aptcha|[Vv]erify you are (?:a )?human|[Vv]erify (?:that )?you.re (?:a )?human|[Uu]nusual traffic|只有一步|验证你是人|人机验证|输入验证码|不是机器人|[Oo]ne last step|[Jj]ust a moment",RegexOptions.CultureInvariant);
    static string Report => Environment.GetEnvironmentVariable("SEARCH_REPORT") ?? throw new InvalidOperationException();
    static void Log(string text)=>File.AppendAllText(Report,"OBS "+text+"\n",new UTF8Encoding(false));
    readonly DesktopDispatch dispatch=new();
    readonly TaskIntervention control=new();
    readonly Stopwatch since=Stopwatch.StartNew();
    string query="";
    string label="";
    bool Current => edge.Owns(target.Handle) && GetForegroundWindow()==target.Handle && InputSurface.Available(target.Handle);
    void Guard()
    {
        ct.ThrowIfCancellationRequested();
        if (!Current) throw new InvalidOperationException();
    }
    static bool Recoverable(Exception e)=>e is ElementNotAvailableException or COMException or InvalidOperationException or
        CollaborationView.Moving or TimeoutException or ArgumentException or NotSupportedException;
    static string PathOnly(Uri page)
    {
        var host=page.IdnHost;
        if(page.Scheme!="https" || !page.IsDefaultPort || page.HostNameType!=UriHostNameType.Dns || page.IsLoopback ||
           !host.Contains('.') || host.Length>75 || page.UserInfo.Length!=0 ||
           !Regex.IsMatch(host,@"^[A-Za-z0-9.-]+$") || Regex.IsMatch(host,@"[A-Za-z0-9]{28,}")) return "-";
        var text=host;
        foreach (var segment in page.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries).Take(4))
        {
            if(!Regex.IsMatch(segment,@"^[A-Za-z][A-Za-z0-9-]{0,18}(?:\.html?)?$") ||
                Regex.IsMatch(segment,@"(?i)token|auth|session|sign|tracking|password|secret|key"))break;
            text+="/"+segment;
        }
        return text==host ? host+"/" : text;
    }
    static string Title(string title)
    {
        if(Regex.IsMatch(title,@"(?i)https?|www\.|[?@=%#&]|token|password|secret|[a-z0-9_-]{26,}")) return "[omitted]";
        return string.Concat(title.Where(c=>char.IsLetterOrDigit(c)||" -—_，、。·()（）".Contains(c)).Take(88));
    }
    static Uri? Url(AutomationElement item) =>
        item.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string {Length:<=8192} text &&
        Uri.TryCreate(text,UriKind.Absolute,out var address) ? address : null;
    static AutomationElement[] Visible(AutomationElement element, ControlType role) =>
        element.FindAll(TreeScope.Descendants,new AndCondition(Shown,
            new PropertyCondition(AutomationElement.ControlTypeProperty,role))).Cast<AutomationElement>().ToArray();
    AutomationElement? Document()
    {
        Guard();
        var docs=Visible(AutomationElement.FromHandle(target.Handle),ControlType.Document).Where(d=>
             d.Current.ProcessId==target.Pid && d.Current.BoundingRectangle is {Width:>=220,Height:>=220}).ToArray();
        return docs.Length==1 ? docs[0] : null;
    }
    static bool Blocked(AutomationElement document) =>
        Gate.IsMatch(document.Current.Name) || Visible(document,ControlType.Text).Take(80)
            .Any(t=>!t.Current.IsPassword && Gate.IsMatch(t.Current.Name));
    static bool Heading(AutomationElement e)=>e.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty,true)
        is AutomationHeadingLevel.Level2 or AutomationHeadingLevel.Level3;
    static bool HeadingLink(AutomationElement doc,AutomationElement link)
    {
        bool heading=Heading(link)||Walker.GetFirstChild(link) is { } child && Heading(child);
        var p=link;
        for(int depth=0;depth<24;depth++)
        {
            p=Walker.GetParent(p);
            if (p==null) return false;
            if (p.Current.ControlType==ControlType.Document) return heading&&Automation.Compare(p,doc);
            if (depth<2) heading|=Heading(p);
            if (depth>=1 && !heading) return false;
        }
        return false;
    }
    static bool Hit(AutomationElement link)
    {
        if (!link.TryGetClickablePoint(out var point) || !link.Current.BoundingRectangle.Contains(point)) return false;
        var hit=AutomationElement.FromPoint(point);
        for(int i=0;i<6 && hit!=null;i++,hit=Walker.GetParent(hit))
            if(Automation.Compare(hit,link)) return true;
        return false;
    }
    bool Inspect(string stage,BrowserSearch.Result[] rows)
    {
        string key=$"{label} {stage}";
        var document=Document();
        if (document!=null && Blocked(document))
        {
            Log($"{key} challenge_stop");
            throw new OperationCanceledException();
        }
        if (document==null || Url(document) is not { } page || !BrowserSearch.SearchPage(page,query))
        {
            Log($"{key} search_document=unverified");
            return false;
        }
        var area=document.Current.BoundingRectangle;
        var links=Visible(document,ControlType.Hyperlink);
        int headings=0,inside=0,hits=0,https=0,valid=0,invokes=0,other=0,bad=0,printed=0,matched=0;
        foreach(var link in links.Take(100))
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if(link.Current.IsPassword || link.Current.ProcessId!=target.Pid)continue;
                var box=link.Current.BoundingRectangle;
                if(!HeadingLink(document,link))
                {
                    if(area.Contains(box) && link.Current.IsEnabled && link.Current.Name.Contains("五子棋"))
                    {
                        other++;
                        if(other<=8 && Hit(link) && Url(link) is { } external && external.Host!=page.Host &&
                            PathOnly(external)!="-" && link.TryGetCurrentPattern(InvokePattern.Pattern,out _))
                            Log($"{key} nonheading_link title={Title(link.Current.Name)} public={PathOnly(external)}");
                    }
                    continue;
                }
                headings++;
                if (!link.Current.IsEnabled || box is not {Width:>=8,Height:>=8} || !area.Contains(box))continue;
                inside++;
                if(!Hit(link))continue;
                hits++;
                if(Url(link) is not { } dest || dest==page || PathOnly(dest)=="-") continue;
                https++;
                bool invoke=link.TryGetCurrentPattern(InvokePattern.Pattern,out _);
                if(invoke) invokes++;
                var title=link.Current.Name.Trim();
                if(title.Length is >=2 and <=160 && !title.Any(c=>char.IsControl(c)||
                    char.GetUnicodeCategory(c)==UnicodeCategory.Format)) valid++;
                bool read=rows.Any(row=>row.Title==title && row.Bounds==box);
                if(read)matched++;
                if(printed++<10) Log($"{key} accepted={read} invoke={invoke} title={Title(title)} public={PathOnly(dest)}");
            }
            catch(Exception e) when(Recoverable(e)) {bad++;}
        }
        Guard();
        Log($"{key} ms={since.ElapsedMilliseconds} page={PathOnly(page)} view={area.Width}x{area.Height} links={links.Length} h23={headings} inview={inside} hit={hits} public={https} invoke={invokes} valid={valid} product={rows.Length} matched={matched} nonheading_keyword={other} stale={bad}");
        return true;
    }
    BrowserSearch.Result[] Rows(string phase)
    {
        Guard();
        var timer=Stopwatch.StartNew();
        try
        {
            var rows=BrowserSearch.Results(target,ct,query);
            Log($"{label} {phase} ms={since.ElapsedMilliseconds} count={rows.Length} read_ms={timer.ElapsedMilliseconds}");
            return rows;
        }
        catch(Exception e) when(Recoverable(e))
        {
            Log($"{label} {phase} transient={e.GetType().Name}");
            return [];
        }
    }
    async Task<bool> Observe(int screen)
    {
        string phase="p"+screen;
        since.Restart();
        await Task.Delay(screen==0 ? 200 : 500,ct);
        var first=Rows(phase+"_early");
        TaskBrowser? task=null;
        CollaborationView? original=null;
        try
        {
            original=CollaborationView.Read(target,1,false,true,ct);
            if (original.Frame?.Scope is { } scope)
            {
                task=new(query);
                task.Complete(new(DesktopAction.WebSearch,query),scope);
                var timer=Stopwatch.StartNew();
                await task.ReadAsync(original,ct);
                Log($"{label} {phase} task_has={task.HasResults} task_ms={timer.ElapsedMilliseconds}");
            }
        }
        catch(Exception e) when(Recoverable(e)) {Log($"{label} {phase} read={e.GetType().Name}");}
        int wait=(int)Math.Max(500,(screen==0?3000:1800)-since.ElapsedMilliseconds);
        await Task.Delay(wait,ct);
        var stable=Rows(phase+"_settled");
        bool same=stable.Length==first.Length && stable.Zip(first,(a,b)=>a.Matches(b)).All(b=>b);
        if(task!=null && original!=null)
        {
            try
            {
                var recent=CollaborationView.Read(target,1,false,true,ct);
                bool sameRows=await task.SameResults(original,recent,ct);
                Log($"{label} {phase} pixels_same={original.Equivalent(recent)} rows_same={same} task_same={sameRows}");
            } catch(Exception e) when(Recoverable(e)) {Log($"{label} {phase} compare={e.GetType().Name}");}
        }
        try {return Inspect(phase,stable);}
        catch(Exception e) when(Recoverable(e))
        {
            Log($"{label} {phase} inspect={e.GetType().Name}");
            await Task.Delay(500,ct);
            return Inspect(phase+"_retry",Rows(phase+"_retry"));
        }
    }
    async Task<bool> PageDown()
    {
        Guard();
        var doc=Document();
        if(doc==null||Url(doc) is not { } page || !BrowserSearch.SearchPage(page,query)) return false;
        if(Blocked(doc)) throw new OperationCanceledException();
        var frame=target.Frame;
        var scope=ControlScope.Read(target);
        var match=new DesktopMatch(new(DesktopAction.Scroll,"down"),frame,scope.Client,[],Mechanism.Navigate){Scope=scope};
        var input=LastInputTick();
        if(input==null)return false;
        var sent=await dispatch.RunAsync(ticket=>
        {
            Guard();
            if(ControlScope.Read(target)!=scope || Document() is not { } active || Url(active)!=page)
                throw new InvalidOperationException();
            return WindowNavigation.Navigate(target,match,target.Handle,ticket);
        },ct,previewInput:new(input.Value,LastInputTick));
        return sent.CanReview;
    }
    async Task RunOne(int index)
    {
        Guard();
        query=Queries[index];
        label="q"+(index+1);
        since.Restart();
        if(!TaskSearch.Valid(query)||!BrowserSearch.IsReady(target,ct))throw new InvalidOperationException();
        bool used=false;
        BrowserSearch.FixtureAllowsSearch=words=>Current && words==query && !used && (used=true);
        BrowserSearch.FixtureAllowsDestination=_=>false;
        var permit=new BrowserSearch.InputPermit(control,control.Revision,dispatch,dispatch.ScreenRevision);
        var response=await dispatch.RunAsync(t=>BrowserSearch.Search(target,query,t,permit),ct,
             expectedRevision:permit.ObservedScreen);
        Log($"{label} submit={response.Outcome} time_ms={since.ElapsedMilliseconds} frame={target.Frame.Width}x{target.Frame.Height}");
        for(int page=0;page<=2;page++)
        {
            if(!await Observe(page)||page==2)break;
            if(!await PageDown())
            {
                Log($"{label} unable_to_scroll");
                break;
            }
        }
    }
    internal static async Task<int> Run()
    {
        if(!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Wimen/groundfly" ||
           Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/test/browser-task")return 2;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(230));
        var ct=stop.Token;
        try
        {
            await using var edge=new IsolatedEdge();
            var browser=await BrowserResultFixture.Launch(edge,ct);
            var test=new BrowserSearchTests(edge,browser,ct);
            var bounds=DesktopScreen.Current()?.Bounds;
            Log($"desktop={bounds?.Width}x{bounds?.Height}");
            int done=0;
            for(int i=0;i<Queries.Length;i++)
            {
                try { await test.RunOne(i);done++; }
                catch(Exception e) when(Recoverable(e))
                {
                    Log($"q{i+1} stopped={e.GetType().Name}");
                    if(!test.Current)break;
                }
                if(i+1<Queries.Length)await Task.Delay(1200,ct);
            }
            Log($"completed={done} no_site_selected");
            return done>0 ? 0 : 1;
        }
        catch(Exception e) { Log($"stopped={e.GetType().Name}"); return 1; }
        finally
        {
            BrowserSearch.FixtureAllowsSearch=null;
            BrowserSearch.FixtureAllowsDestination=null;
        }
    }
}
