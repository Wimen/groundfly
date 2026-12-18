using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

internal static partial class BrowserSearch
{
    // Only Title is intended for a model. Treat it as untrusted page content.
    // The result object stays local. In particular a URL from a model cannot
    // stand in for either the captured link or the current browser document.
    internal sealed class Result(string title, string domain, Rect bounds, ControlScope scope, uint? tick, string proof)
    {
        readonly long seenAt = Environment.TickCount64;
        readonly string identity = proof;
        internal string Title { get; } = title;
        internal string Domain { get; } = domain;
        internal Rect Bounds { get; } = bounds;
        internal bool Current(ControlScope current, uint? input) =>
            current == scope && input == tick && Environment.TickCount64 - seenAt <= 30000;
        internal bool Matches(Result other) => SameLink(other) && Bounds == other.Bounds;
        internal bool SameLink(Result other) => Title == other.Title && identity == other.identity;
    }

    // UIA elements are used on the calling worker only. No COM reference or
    // full address survives a read or crosses apartments with the result.
    sealed record Candidate(Result Result, AutomationElement Element, Uri Destination);

    static string Identity(AutomationElement element)
    {
        var id = element.GetRuntimeId();
        if (id.Length == 0) throw new InvalidOperationException();
        return string.Join('.',id);
    }

    static string Fingerprint(AutomationElement tab, AutomationElement document, Uri page,
        AutomationElement link, Uri destination)
    {
        var value = string.Join('\n',Identity(tab),Identity(document),page.AbsoluteUri,
            Identity(link),destination.AbsoluteUri);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    static bool Heading(AutomationElement item) =>
        item.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty,true) is
            AutomationHeadingLevel.Level2 or AutomationHeadingLevel.Level3;

    // Search engines use either <h2><a> or <a><h3>. Exclude embedded frames,
    // menus, footer URLs and a result card's secondary or site-name links.
    static bool HeadingLink(AutomationElement document, AutomationElement link)
    {
        var walker = TreeWalker.RawViewWalker;
        bool heading = Heading(link) || walker.GetFirstChild(link) is { } child && Heading(child);
        var item = link;
        for (int depth=0; depth<24; depth++)
        {
            item = walker.GetParent(item);
            if (item == null) return false;
            if (item.Current.ControlType == ControlType.Document)
                return heading && Automation.Compare(document,item);
            if (depth < 2) heading |= Heading(item);
            if (depth >= 1 && !heading) return false;
        }
        return false;
    }

    static bool Visible(AutomationElement link, AutomationElement document)
    {
        if (link.Current.IsOffscreen || !link.Current.IsEnabled || link.Current.IsPassword ||
            link.Current.BoundingRectangle is not { Width: >= 8, Height: >= 8 } box ||
            !document.Current.BoundingRectangle.Contains(box)) return false;
        if (!link.TryGetClickablePoint(out var point) || !box.Contains(point)) return false;
        var hit = AutomationElement.FromPoint(point);
        for (int depth=0; depth<6 && hit != null; depth++)
        {
            if (Automation.Compare(hit,link)) return true;
            hit = TreeWalker.RawViewWalker.GetParent(hit);
        }
        return false;
    }

    static Candidate[]? Read(Browser browser, AutomationElement tab, AutomationElement document,
        Uri page, CancellationToken ct)
    {
        var links = document.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        if (links.Count > 96) return null;
        var rows = new List<Candidate>();
        foreach (AutomationElement link in links)
        {
            ct.ThrowIfCancellationRequested();
            if (link.Current.ProcessId != browser.Scope.Pid || !HeadingLink(document,link) ||
                !Visible(link,document) || PageUrl(link) is not { } destination ||
                !link.TryGetCurrentPattern(InvokePattern.Pattern,out _) || page == destination) continue;
            var title = link.Current.Name.Trim();
            if (title.Length<2 || !DesktopCommand.Literal(title,160)) continue;
            var proof = Fingerprint(tab,document,page,link,destination);
            rows.Add(new(new(title,destination.IdnHost,link.Current.BoundingRectangle,browser.Scope,browser.Tick,proof),
                link,destination));
        }
        browser.Check();
        if (!browser.Selected(tab) || browser.Page() is not { } active || !Automation.Compare(active,document) ||
            PageUrl(active)?.AbsoluteUri != page.AbsoluteUri) return null;
        return rows.GroupBy(c => c.Result.Title,StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count()==1).Select(group=>group.Single())
            .OrderBy(c=>c.Result.Bounds.Top).ThenBy(c=>c.Result.Bounds.Left).Take(10).ToArray();
    }

    internal static Result[] Results(DesktopTarget target, CancellationToken ct, string? expectedQuery = null) =>
        ReadPage(target,ct,expectedQuery)?.Rows ?? [];

    internal static ResultPage? ReadPage(DesktopTarget target, CancellationToken ct, string? expectedQuery) =>
        Inspect(target,ct,expectedQuery,null).Found;

    // A readable, different document is distinct from an inaccessible or
    // still-changing one. A transient UIA failure must not grant a handoff.
    internal readonly record struct Inspection(ResultPage? Found,bool Left=false,string? Interruption=null);
    internal static Inspection Inspect(DesktopTarget target,CancellationToken ct,string? expectedQuery,string? expectedStamp)
    {
        var browser = new Browser(target,ct);
        try
        {
            if (browser.Tab() is not { } tab || browser.Page() is not { } doc || PageUrl(doc) is not { } page)
                return default;
            if (Interruption(doc) is { } reason) return new(null,Interruption:reason);
            var stamp=PageStamp(tab,doc,page);
            if (expectedStamp!=null && stamp!=expectedStamp)
            {
                bool moved=browser.Selected(tab) && browser.Page() is { } active && Automation.Compare(doc,active) &&
                    PageUrl(active)?.AbsoluteUri==page.AbsoluteUri;
                browser.Check();
                return new(null,moved);
            }
            if (page.Query.Length==0 || expectedQuery!=null && !SearchPage(page,expectedQuery)) return default;
            var position=Position(doc);
            if (Read(browser,tab,doc,page,ct) is not { } links) return default;
            var after=Position(doc);
            if (!ScrollPosition.Aligned(position,after)) return default;
            browser.Check();
            return new(new(stamp,browser.Scope,browser.Tick,doc.Current.BoundingRectangle,after,
                links.Select(c=>c.Result).ToArray()));
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { return default; }
    }

    internal static Applied Open(DesktopTarget target, Result choice, DesktopDispatch.Ticket ticket,InputPermit permit)
    {
        var browser = new Browser(target,ticket.Token);
        const string changed = "页面或搜索结果已变化，请重新查看。";
        if (!choice.Current(browser.Scope,browser.Tick) || browser.Tab() is not { } tab ||
            browser.Page() is not { } doc || PageUrl(doc) is not { } page || Interruption(doc)!=null)
            throw new InvalidOperationException(changed);
        var match = Read(browser,tab,doc,page,ticket.Token)?.SingleOrDefault(c => choice.Matches(c.Result));
        if (match == null || !match.Element.TryGetCurrentPattern(InvokePattern.Pattern,out var pattern) ||
            pattern is not InvokePattern click || !choice.Current(browser.Scope,browser.Tick))
            throw new InvalidOperationException(changed);
#if GROUNDFLY_FIXTURES
        if (FixtureAllowsDestination?.Invoke(match.Destination)==false) throw new InvalidOperationException();
#endif
        browser.Claim(ticket,permit);
        // A preview observer may have yielded while claiming the ticket.
        // Recheck the exact element and its target, never another item with
        // the same title, immediately before invoking the provider.
        if (!browser.Selected(tab) || PageUrl(doc)?.AbsoluteUri != page.AbsoluteUri || Interruption(doc)!=null ||
            !Visible(match.Element,doc) || match.Element.Current.BoundingRectangle != choice.Bounds ||
            match.Element.Current.Name.Trim() != choice.Title ||
            PageUrl(match.Element)?.AbsoluteUri != match.Destination.AbsoluteUri)
            return new(Outcome.Unverified,"页面已变化，未点击搜索结果。");
        browser.Write(click.Invoke,last:true);
        return ReadLanding(browser,tab,doc,page,match.Destination,search:true);
    }

    static Applied ReadLanding(Browser browser,AutomationElement tab,AutomationElement doc,Uri page,
        Uri destination,bool search)
    {
        // A result may open a new tab or navigate in place. A redirect to
        // another URL is not proof that the requested content was reached.
        var observation=new LandingObservation();
        string? handback=null;
        string? landed=null;
        bool previous=false;
        if (browser.Until(10000,() =>
        {
            // A missing UIA document between samples breaks continuity.
            if (!previous) observation.Reset();
            previous=false;
            landed=null;
            if (browser.Tab() is not { } selected ||
                (!Automation.Compare(tab,selected) && !browser.Preserved(tab)) ||
                browser.Page() is not { } current || Automation.Compare(doc,current) ||
                PageUrl(current) is not { } next || next.AbsoluteUri==page.AbsoluteUri) return false;
            string title=current.Current.Name;
            if (string.IsNullOrWhiteSpace(title)) return false;
            var stamp=PageStamp(selected,current,next);
            if (!browser.Selected(selected) || PageUrl(current)?.AbsoluteUri!=next.AbsoluteUri) return false;
            var state=observation.See(stamp,title,Exact(next,destination),Environment.TickCount64);
            previous=true;
            if (Exact(next,destination)) landed=stamp;
            if (state==LandingObservation.State.Waiting) return false;
            previous=false;
            handback=Interruption(current) ?? (state==LandingObservation.State.Ask ? Moving : null);
            return browser.Selected(selected) && browser.Page() is { } active && Automation.Compare(current,active) &&
                (handback!=null || active.Current.Name==title) && PageUrl(active)?.AbsoluteUri==next.AbsoluteUri;
        }))
        {
            if (handback!=null)
                return new(Outcome.Unverified,handback) { GestureTick=browser.Tick,CanReview=true };
            if (landed!=null)
                return new(Outcome.Done,search ? "已打开所选搜索结果。" : "已打开所选链接。")
                    { GestureTick=browser.Tick,LandingStamp=landed };
            return new(Outcome.Unverified,"网页已跳转，请确认当前页面") { GestureTick=browser.Tick,CanReview=true };
        }
        return new(Outcome.Unverified,"已点击链接，尚未核对打开的页面。") { GestureTick=browser.Tick };
    }

    // URI.Equals drops the fragment, even when it is the application route.
    internal static bool Exact(Uri current,Uri expected) => current.AbsoluteUri==expected.AbsoluteUri;
}
