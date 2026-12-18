#if GROUNDFLY_FIXTURES
using System.Windows.Automation;
using System.Diagnostics;

namespace Groundfly.Windows;

// Compiled only on the disposable, credential-free diagnostic branch.
// No result from this class is ever eligible for input.
internal static partial class BrowserSearch
{
    internal static string? PageProof(DesktopTarget target,string url,CancellationToken ct)
    {
        var browser=new Browser(target,ct);
        if(browser.Tab() is not { } tab || browser.Page() is not { } doc ||
            PageUrl(doc) is not { } page || page.AbsoluteUri!=url || string.IsNullOrWhiteSpace(doc.Current.Name))
            return null;
        if(Interruption(doc)!=null) return "interrupted";
        long start=Environment.TickCount64;
        var original=ReadCatalog(target,ct,PageStamp(tab,doc,page));
        long read=Environment.TickCount64-start;
        if(original==null) return "no-catalog";
        var results=original.Rows;
        var options=results.Where(r=>r.Kind==PageKind.Option).ToArray();
        var anchors=doc.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false))).Cast<AutomationElement>().ToArray();
        // Some links point to the slashless path. Inspect the label
        // and path independently, without relaxing the production check.
        var allLinks=anchors.Where(r=>PageUrl(r)?.AbsolutePath.TrimEnd('/')=="/zh-hans/play").ToArray();
        string[] labels=["开始游戏","立即开始","与朋友对战"];
        var anyPossible=results.Count(r=>r.Kind==PageKind.Link &&
            labels.Any(label=>r.Label.Contains(label)));
        int listedPaths=results.Count(row=>row.Kind==PageKind.Link &&
            allLinks.Any(node=>node.Current.Name.Trim()==row.Label));
        var boxes=doc.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,
            ControlType.ComboBox)).Cast<AutomationElement>().ToArray();
        int visible=boxes.Count(b=>!b.Current.IsOffscreen);
        var focus=allLinks.Where(r=>
            r.Current.Name.Contains("与朋友对战")).ToArray();
        int n=focus.Length;
        bool title=n==1 && PageLabel(focus[0].Current.Name.Trim());
        bool child=n==1 && PageChild(browser,doc,focus[0],ct);
        bool html=n==1 && HtmlTag(browser.Scope,focus[0],"a");
        bool inside=n==1 && Visible(focus[0],doc);
        bool listed=results.Any(r=>r.Kind==PageKind.Link && r.Label.Contains("与朋友对战"));
        var fresh=ReadCatalog(target,ct,PageStamp(tab,doc,page));
        browser.Check();
        return $"readMs={read} total={results.Length} anchors={anchors.Length} direct={allLinks.Length} pathListed={listedPaths} labelListed={anyPossible} selects={boxes.Length} visible={visible} candidates={n} label={title} child={child} hit={html} inside={inside} listed={listed} options={options.Length} available={options.Count(r=>!r.Selected)} current={options.Count(r=>r.Selected)} stable={fresh!=null && original.Matches(fresh)}";
    }
}
#endif
