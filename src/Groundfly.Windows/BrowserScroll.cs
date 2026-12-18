using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

internal static partial class BrowserSearch
{
    // Two empty link arrays do not establish the identity of a document.
    // A search page can contain a moving card before the first heading.
    // Bind the selected tab, document, query, viewport and scroll position.
    internal sealed class ResultPage(string stamp, ControlScope scope, uint? tick, Rect viewport,
        ScrollPosition? position, Result[] rows)
    {
        readonly long sampled=Environment.TickCount64;
        readonly string identity=stamp;
        internal string Stamp => identity;
        internal Rect Bounds { get; }=viewport;
        internal Result[] Rows { get; }=rows;
        internal ScrollPosition? Scroll { get; }=position;
        internal bool Current(ControlScope surface,uint? input) =>
            surface==scope && tick!=null && tick==input && Environment.TickCount64-sampled<=30000 &&
            Rows.All(r=>r.Current(surface,input));

        internal bool SameChoices(ResultPage other) => identity==other.identity && Rows.Length==other.Rows.Length &&
            Rows.Select((r,i)=>r.SameLink(other.Rows[i])).All(same=>same);
        internal bool Matches(ResultPage other) => SameChoices(other) && Bounds==other.Bounds &&
            ScrollPosition.Aligned(Scroll,other.Scroll) && Rows.Select((r,i)=>r.Bounds==other.Rows[i].Bounds).All(same=>same);
        internal bool Owns(string page,Rect bounds) => identity==page && Bounds==bounds;
    }

    internal readonly record struct ScrollPosition(double Percent,double Size)
    {
        // UIA measures position relative to the scrollable range. Translate
        // to view heights so a lazy load below the fold is not a scroll.
        internal double Offset => Percent*(100-Size)/(100*Size);
        internal bool CanAdvance => Percent<100;
        internal bool AdvancedFrom(ScrollPosition start) =>
            Offset-start.Offset >= 0.10 || !CanAdvance && Offset-start.Offset > 0.005;
        internal static bool Aligned(ScrollPosition? a,ScrollPosition? b) =>
            a is { } start && b is { } end ? Math.Abs(start.Offset-end.Offset)<0.005 : a==b;
    }

    static string PageStamp(AutomationElement tab,AutomationElement doc,Uri page) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\n',Identity(tab),Identity(doc),page.AbsoluteUri))));

    static ScrollPosition? Position(AutomationElement doc)
    {
        if (!doc.TryGetCurrentPattern(ScrollPattern.Pattern,out var p) || p is not ScrollPattern scroll)
            return null;
        var view=scroll.Current;
        if (!view.VerticallyScrollable) return null;
        double percent=view.VerticalScrollPercent, size=view.VerticalViewSize;
        return percent is >=0 and <=100 && size is >0 and <100 ? new(percent,size) : null;
    }

    // Only one page downward, only on an explicit planner decision. Never
    // send a navigation key to a focused edit, advertisement or nested pane.
    internal static Applied NextPage(DesktopTarget target,ResultPage expected,DesktopDispatch.Ticket ticket,
        InputPermit permit)
    {
        var browser=new Browser(target,ticket.Token);
        if (!expected.Current(browser.Scope,browser.Tick) ||
            expected.Scroll is not { CanAdvance:true } start ||
            browser.Tab() is not { } tab || browser.Page() is not { } doc ||
            !doc.TryGetCurrentPattern(ScrollPattern.Pattern,out var p) || p is not ScrollPattern pattern)
            throw new InvalidOperationException("请在当前搜索页向下翻一页。");

        bool SameDocument() => browser.Selected(tab) &&
            browser.Page() is { } current && Automation.Compare(current,doc) && PageUrl(current) is { } page &&
            expected.Owns(PageStamp(tab,current,page),current.Current.BoundingRectangle);
        bool Ready() => SameDocument() && Interruption(doc)==null && Position(doc) is { CanAdvance:true } now &&
            ScrollPosition.Aligned(start,now) &&
            expected.Current(browser.Scope,browser.Tick);
        if (!Ready()) throw new DesktopDispatch.InputChanged();
        browser.Claim(ticket,permit);
        if (Inspect(target,ticket.Token,null,expected.Stamp).Found is not { } live ||
            !live.Current(browser.Scope,browser.Tick) || !expected.Matches(live) || !Ready())
            return new(Outcome.Stale,"搜索页已变化，未翻页。");
        browser.Write(()=>pattern.Scroll(ScrollAmount.NoAmount,ScrollAmount.LargeIncrement),last:true);

        ScrollPosition? previous=null;
        if (browser.Until(2300,() =>
        {
            if (!SameDocument() || Position(doc) is not { } now || !now.AdvancedFrom(start))
            {
                previous=null;
                return false;
            }
            bool settled=ScrollPosition.Aligned(previous,now);
            previous=now;
            return settled;
        })) return new(Outcome.Done,"已向下翻页。") { VerifiedScrollPercent=previous!.Value.Percent };
        return new(Outcome.Unverified,"请确认是否已经翻页。");
    }
}
