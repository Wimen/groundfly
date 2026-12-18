using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Groundfly.Windows;

internal static partial class BrowserSearch
{
    internal const string Verification="网页需要验证，请先在浏览器中完成";
    internal const string Unavailable="网页未能打开，请检查或换个页面";
    internal const string Pending="还没看清页面，请稍后继续";
    internal const string Moving="页面仍在变化，请稍后继续";

    // A clock in a page title can keep changing after navigation. A
    // stable document alone can only yield a handback, never success.
    internal sealed class LandingObservation
    {
        string? page,title;
        long arrived,changed;
        internal enum State { Waiting, Stable, Ask }
        internal void Reset() => page=null;
        internal State See(string stamp,string caption,bool exact,long now)
        {
            if (page!=stamp) arrived=changed=now;
            if (title!=caption) changed=now;
            page=stamp;
            title=caption;
            if (now-changed>=(exact ? 900 : 1700)) return State.Stable;
            return now-arrived>=3000 ? State.Ask : State.Waiting;
        }
    }

    // A navigation receipt proves an address, not usable content. Only
    // classify prominent page states. Never collect the document body,
    // form contents or instructions for completing a challenge.
    internal static string? Interruption(string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length>256) return null;
        string value=title.Trim().TrimEnd('.', '…', '!', '！').TrimEnd().ToLowerInvariant();
        return value switch
        {
            "just a moment" or "one more step" or "请稍候" or "请稍等" or
            "人机验证" or "安全验证" or "安全检查" or "真人验证" or "浏览器验证" or
            "security check" or "security verification" or "human verification" or
            "captcha" or "verify you are human" or "verify that you are human" or
            "checking your browser" or "verifying you are human" => Verification,
            "403 forbidden" or "access denied" or "request blocked" or
            "this site can’t be reached" or "this site can't be reached" or
            "hmm… can't reach this page" or "your connection is not private" or
            "404 not found" or "page not found" or "service unavailable" or
            "拒绝访问" or "访问受限" or "无法访问此网站" or "无法访问此页面" or
            "找不到该页面" or "连接不是专用连接" => Unavailable,
            _=>null
        };
    }

    static string? Interruption(AutomationElement doc)
    {
        if (Interruption(doc.Current.Name) is { } reason) return reason;
        var head=doc.FindFirst(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.HeadingLevelProperty,AutomationHeadingLevel.Level1),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        return head!=null && !head.Current.IsPassword ? Interruption(head.Current.Name) : null;
    }

    // A user saying "continue" does not prove that the interstitial went
    // away. Re-check the live outer document without reusing a result ID.
    internal static string? CheckLanding(DesktopTarget target,ControlScope scope,uint? input,CancellationToken ct)
    {
        try
        {
            var browser=new Browser(target,ct);
            if (browser.Scope!=scope || browser.Tick!=input || browser.Tab() is not { } tab ||
                browser.Page() is not { } doc || PageUrl(doc) is not { } url ||
                string.IsNullOrWhiteSpace(doc.Current.Name)) return Pending;
            var reason=Interruption(doc);
            if (!browser.Selected(tab) || browser.Page() is not { } active || !Automation.Compare(doc,active) ||
                PageUrl(active)?.AbsoluteUri!=url.AbsoluteUri) return Pending;
            browser.Check();
            return reason;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException)
        {
            return Pending;
        }
    }
}
