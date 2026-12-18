using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

internal static partial class BrowserSearch
{
    internal const int PageLimit=12;
    internal enum PageKind { Link,Option }

    // Only the role, short label, optional group and selected state are
    // observation data. Full addresses and UIA references stay on the worker.
    internal sealed class Entry(PageKind kind,string label,string? parent,bool selected,Rect bounds,string proof)
    {
        readonly string identity=proof;
        internal PageKind Kind { get; }=kind;
        internal string Label { get; }=label;
        internal string? Parent { get; }=parent;
        internal bool Selected { get; }=selected;
        internal Rect Bounds { get; }=bounds;
        bool SameIdentity(Entry other) => identity==other.identity && Kind==other.Kind &&
            Parent==other.Parent && Label==other.Label;
        internal bool SameChoice(Entry other) => SameIdentity(other) && Selected==other.Selected;
        internal bool SameItem(Entry other) => SameIdentity(other) && Bounds==other.Bounds;
        internal bool Matches(Entry other) => SameChoice(other) && Bounds==other.Bounds;
    }

    // A confirmation can itself change LastInputInfo. Comparison only
    // permits a host to bind an entirely new observation after confirmation.
    // Dispatch requires the current input tick and the new row by reference.
    internal sealed class Catalog(string stamp,string domain,string title,ControlScope scope,uint? tick,
        Rect viewport,ScrollPosition? position,Entry[] rows)
    {
        readonly long sampled=Environment.TickCount64;
        readonly Entry[] entries=[..rows];
        readonly ControlScope owner=scope;
        readonly string caption=title;
        int consumed;
        internal string Stamp { get; }=stamp;
        internal string Domain { get; }=domain;
        internal Rect Bounds { get; }=viewport;
        internal ScrollPosition? Scroll { get; }=position;
        internal Entry[] Rows => [..entries];
        internal bool Fresh => Environment.TickCount64-sampled<=30000;
        internal bool Current(ControlScope surface,uint? input) =>
            Fresh && owner==surface && tick!=null && tick==input;
        internal bool Take(Entry row) => Fresh && !row.Selected && entries.Contains(row) &&
            Interlocked.CompareExchange(ref consumed,1,0)==0;
        internal bool SameTitle(string digest) => caption==digest;
        internal bool SameChoices(Catalog other) => Stamp==other.Stamp && Domain==other.Domain &&
            caption==other.caption && entries.Length==other.entries.Length &&
            entries.Select((r,i)=>r.SameChoice(other.entries[i])).All(same=>same);
        internal bool Matches(Catalog other) => SameChoices(other) && owner==other.owner && Bounds==other.Bounds &&
            ScrollPosition.Aligned(Scroll,other.Scroll) &&
            entries.Select((r,i)=>r.Bounds==other.entries[i].Bounds).All(same=>same);
    }

    // A path or label can disqualify a candidate, never grant an action.
    // Even a native anchor may have an undisclosed download or script
    // handler. A separate user confirmation is mandatory for each link.
    static readonly string[] SkipPageTerms=[
        "download","upload","attachment","install","export","delete","remove","erase","logout","signout",
        "login","signin","signup","register","account","auth","session","subscribe",
        "payment","checkout","billing","purchase","buy","order","cart","transfer","donate","send",
        "submit","confirm","approve","redeem","reset","revoke","redirect","tracking","advert","sponsor",
        "disable","activate","cancel","invite","accept","allow","consent","execute","destroy",
        "下载","上传","导出","安装","删除","移除","退出","登录","注册","注销","账户","账号","支付","付款",
        "购买","下单","转账","发送","提交","确认","同意","授权","重置","广告","赞助"
    ];

    internal static bool PageLabel(string? text)
    {
        if (text==null || text!=text.Trim() || !DesktopCommand.Literal(text,80)) return false;
        var value=text.Normalize(NormalizationForm.FormKC);
        if (value.IndexOfAny(['/', '\\', '@', '<', '>', '=', '{', '}', '?', '#'])>=0 ||
            value.Contains("www.",StringComparison.OrdinalIgnoreCase) || value.Count(char.IsDigit)>4) return false;
        // Short numeric choices are common on native selectors.
        if (DraftHint.Sensitive(string.Concat(value.Where(c=>!char.IsDigit(c))))) return false;
        var compact=string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return compact.Length!=0 && !SkipPageTerms.Any(w=>compact.Contains(w,StringComparison.Ordinal));
    }

    static bool PlainPage(Uri address)
    {
        if (!PublicPage(address) || address.OriginalString!=address.AbsoluteUri ||
            address.IdnHost.EndsWith('.') || address.IdnHost.Contains("xn--",StringComparison.OrdinalIgnoreCase) ||
            address.Query.Length!=0 || address.Fragment.Length!=0 || address.AbsolutePath.Length>128 ||
            address.AbsolutePath.Contains("//",StringComparison.Ordinal)) return false;
        var segments=address.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
        return segments.Length<=5 && segments.All(s=>s.Length<=40 && char.IsAsciiLetter(s[0]) &&
            s.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && PageLabel(s) &&
            s.ToLowerInvariant() is not ("ad" or "ads" or "api" or "pay" or "go" or "out" or "click" or "file" or "files"));
    }

    internal static bool PageDestination(Uri source,Uri destination) => PlainPage(source) &&
        PlainPage(destination) && source.IdnHost==destination.IdnHost &&
        source.AbsolutePath.TrimEnd('/')!=destination.AbsolutePath.TrimEnd('/');

    static bool PageCurrent(Browser browser,AutomationElement tab,AutomationElement doc,string stamp)
    {
        browser.Check();
        if (!browser.Selected(tab) || !tab.Current.IsEnabled || tab.Current.IsOffscreen ||
            browser.Page() is not { } current || !Automation.Compare(doc,current) ||
            !current.Current.IsEnabled || current.Current.IsPassword || current.Current.IsOffscreen ||
            string.IsNullOrWhiteSpace(current.Current.Name) || Interruption(current)!=null ||
            PageUrl(current) is not { } page || !PlainPage(page) || PageStamp(tab,current,page)!=stamp)
            return false;
        browser.Check();
        return true;
    }

    // Reject an embedded document or another interactive ancestor before
    // inspecting the element's name, destination or available choices.
    static bool PageChild(Browser browser,AutomationElement doc,AutomationElement node,CancellationToken ct)
    {
        var walker=TreeWalker.RawViewWalker;
        for (int depth=0;depth<24 && node!=null;depth++,node=walker.GetParent(node))
        {
            ct.ThrowIfCancellationRequested();
            var info=node.Current;
            if (info.ProcessId!=browser.Scope.Pid || !info.IsEnabled || info.IsPassword || info.IsOffscreen ||
                node.GetCurrentPropertyValue(AutomationElement.IsDialogProperty,true) is true) return false;
            var role=info.ControlType;
            if (role==ControlType.Document) return depth>0 && Automation.Compare(node,doc);
            if (depth==0) continue;
            if ((role!=ControlType.Pane && role!=ControlType.Group && role!=ControlType.Text &&
                role!=ControlType.Custom) || info.IsKeyboardFocusable ||
                node.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty,true) is true)
                return false;
        }
        return false;
    }

    static string Caption(AutomationElement tab,AutomationElement doc) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tab.Current.Name+'\0'+doc.Current.Name)));

    sealed record PageLink(Entry Row,AutomationElement Node,Uri Destination,InvokePattern Invoke);

    static PageLink? ReadLink(Browser browser,AutomationElement tab,AutomationElement doc,Uri page,
        AutomationElement link,CancellationToken ct)
    {
        if (link.Current.ControlType!=ControlType.Hyperlink || !PageChild(browser,doc,link,ct) ||
            PageUrl(link) is not { } destination || !PageDestination(page,destination) ||
            link.GetCurrentPropertyValue(AutomationElement.IsExpandCollapsePatternAvailableProperty,true) is true ||
            link.GetCurrentPropertyValue(AutomationElement.IsTogglePatternAvailableProperty,true) is true ||
            !link.TryGetCurrentPattern(InvokePattern.Pattern,out var action) || action is not InvokePattern invoke)
            return null;
        var label=link.Current.Name.Trim();
        if (!PageLabel(label) || !Visible(link,doc) || !HtmlTag(browser.Scope,link,"a")) return null;
        var bounds=link.Current.BoundingRectangle;
        if (!browser.Scope.Client.Contains(bounds)) return null;
        var row=new Entry(PageKind.Link,label,null,false,bounds,Fingerprint(tab,doc,page,link,destination));
        return new(row,link,destination,invoke);
    }

    // A catalog exists only under a receipt for an exact, stable landing.
    // The query-bearing search document has its own stricter heading reader.
    internal static Catalog? ReadCatalog(DesktopTarget target,CancellationToken ct,string expectedStamp)
    {
        try
        {
            var browser=new Browser(target,ct);
            if (browser.Tab() is not { } tab || browser.Page() is not { } doc ||
                PageUrl(doc) is not { } page || PageStamp(tab,doc,page)!=expectedStamp) return null;
            return ReadCatalog(browser,tab,doc,page,ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or
            ElementNotEnabledException or COMException or NotSupportedException or ArgumentException) { return null; }
    }

    static Catalog? ReadCatalog(Browser browser,AutomationElement tab,AutomationElement doc,Uri page,
        CancellationToken ct) => ReadCatalog(browser,tab,doc,page,ct,out _);

    static Catalog? ReadCatalog(Browser browser,AutomationElement tab,AutomationElement doc,Uri page,
        CancellationToken ct,out List<PageLink> links)
    {
        links=[];
        var stamp=PageStamp(tab,doc,page);
        if (!PageCurrent(browser,tab,doc,stamp)) return null;
        var title=Caption(tab,doc);
        var bounds=doc.Current.BoundingRectangle;
        var position=Position(doc);
        var options=ReadOptions(browser,doc,ct);
        if (options==null || options.Length>PageLimit) return null;
        var anchors=doc.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        if (anchors.Count>64) return null;
        foreach (AutomationElement node in anchors)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadLink(browser,tab,doc,page,node,ct) is { } link) links.Add(link);
        }
        var unique=links.GroupBy(l=>l.Row.Label.Normalize(NormalizationForm.FormKC),StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1).Select(g=>g.Single().Row)
            .OrderBy(e=>e.Bounds.Top).ThenBy(e=>e.Bounds.Left).Take(PageLimit-options.Length);
        Entry[] rows=[..options,..unique];
        if (!PageCurrent(browser,tab,doc,stamp) || title!=Caption(tab,doc) || doc.Current.BoundingRectangle!=bounds ||
            !ScrollPosition.Aligned(position,Position(doc))) return null;
        browser.Check();
        return new(stamp,page.IdnHost,title,browser.Scope,browser.Tick,bounds,position,rows);
    }

    internal static Applied OpenLink(DesktopTarget target,Catalog expected,Entry choice,
        DesktopDispatch.Ticket ticket,InputPermit permit,bool confirmed)
    {
        if (!confirmed || choice.Kind!=PageKind.Link || !expected.Rows.Contains(choice))
            throw new DesktopDispatch.InputChanged();
        var token=ticket.Token;
        var browser=new Browser(target,token);
        if (!expected.Current(browser.Scope,browser.Tick) || browser.Tab() is not { } tab ||
            browser.Page() is not { } doc || PageUrl(doc) is not { } page ||
            PageStamp(tab,doc,page)!=expected.Stamp ||
            ReadCatalog(browser,tab,doc,page,token,out var links) is not { } live || !expected.Matches(live) ||
            links.SingleOrDefault(link=>choice.Matches(link.Row)) is not { } match)
            throw new DesktopDispatch.InputChanged();
#if GROUNDFLY_FIXTURES
        if (FixtureAllowsDestination?.Invoke(match.Destination)==false) throw new DesktopDispatch.InputChanged();
#endif
        if (!expected.Take(choice)) throw new DesktopDispatch.InputChanged();
        browser.Claim(ticket,permit);
        // A preview callback can run across the claim. Repeat the exact
        // foreground, title, element and destination checks on this worker.
        if (ReadCatalog(browser,tab,doc,page,token,out var checkedLinks) is not { } current ||
            !expected.Matches(current) || checkedLinks.SingleOrDefault(link=>choice.Matches(link.Row)) is not { } fresh ||
            !Automation.Compare(match.Node,fresh.Node) || !Exact(match.Destination,fresh.Destination) ||
            !Visible(fresh.Node,doc) || fresh.Node.Current.BoundingRectangle!=choice.Bounds ||
            fresh.Node.Current.Name.Trim()!=choice.Label || !expected.SameTitle(Caption(tab,doc)) ||
            !browser.Selected(tab) || PageUrl(doc)?.AbsoluteUri!=page.AbsoluteUri ||
            PageUrl(fresh.Node)?.AbsoluteUri!=fresh.Destination.AbsoluteUri || !expected.Current(browser.Scope,browser.Tick))
            return new(Outcome.Stale,"页面已变化，未点击链接。");
        browser.Write(fresh.Invoke.Invoke,last:true);
        return ReadLanding(browser,tab,doc,page,fresh.Destination,search:false);
    }
}
