using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

internal static partial class BrowserSearch
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);

    // Some Chromium versions route the native hit to the top-level owner.
    // UIA, IA2 and the independently resolved live renderer must still agree.
    internal static bool PageHit(nint owner,nint renderer,nint active,nint hit) =>
        owner!=0 && renderer!=0 && owner!=renderer && renderer==active && (hit==renderer || hit==owner);

    // ARIA can present another widget as a link or a combo. Require the
    // native element at the same point, with the same bounds and renderer.
    static bool HtmlTag(ControlScope scope,AutomationElement node,string expected)
    {
        var rect=node.Current.BoundingRectangle;
        if (expected is not ("a" or "select") || !scope.Desktop || rect.IsEmpty ||
            !scope.Client.Contains(rect) || !scope.Frame.Contains(rect) ||
            GetForegroundWindow()!=scope.Handle || !node.TryGetClickablePoint(out var at) || !rect.Contains(at) ||
            !CanvasNode.AtTag(at,rect,expected,out var renderer) ||
            !ChromiumAccessibility.RendererFor(scope,out var active) ||
            !PageHit(scope.Handle,renderer,active,WindowFromPoint(new(){X=(int)at.X,Y=(int)at.Y})) ||
            !InputSurface.Available(renderer) || !GetWindowRect(renderer,out var box) ||
            box.Right<=box.Left || box.Bottom<=box.Top || !box.Rect.Contains(rect))
            return false;
        var hit=AutomationElement.FromPoint(at);
        for (int depth=0;depth<=4 && hit!=null;depth++)
        {
            var info=hit.Current;
            if (info.ProcessId!=scope.Pid || info.IsPassword || info.IsOffscreen || !info.IsEnabled) return false;
            if (Automation.Compare(hit,node)) return info.BoundingRectangle==rect && GetForegroundWindow()==scope.Handle;
            if (expected!="a" || info.IsKeyboardFocusable ||
                info.ControlType!=ControlType.Group && info.ControlType!=ControlType.Image && info.ControlType!=ControlType.Text ||
                hit.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty,true) is true) return false;
            hit=TreeWalker.RawViewWalker.GetParent(hit);
        }
        return false;
    }

    // Only a complete, single-selection group may yield a selectable row.
    // Partial lists, duplicate names and missing position metadata fail closed.
    internal static bool CompleteOptions(Entry[] rows,string current)
    {
        if (rows.Length is <2 or >PageLimit || !PageLabel(current) || !PageLabel(rows[0].Parent) ||
            rows.Any(r=>r.Kind!=PageKind.Option || r.Parent!=rows[0].Parent || !PageLabel(r.Label)) ||
            rows.Count(r=>r.Selected)!=1 || !rows.Any(r=>r.Selected && r.Label==current)) return false;
        return rows.Select(r=>r.Label.Normalize(NormalizationForm.FormKC))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count()==rows.Length;
    }

    internal static bool SelectionChanged(Entry[] before,Entry selected,Entry[] after)
    {
        if (selected.Selected || !before.Contains(selected) || before.Length!=after.Length ||
            before.FirstOrDefault(r=>r.Selected) is not { } previous || !CompleteOptions(before,previous.Label) ||
            !CompleteOptions(after,selected.Label)) return false;
        return before.Select((r,i)=>r.SameItem(after[i]) && after[i].Selected==ReferenceEquals(r,selected)).All(v=>v);
    }

    // No UIA pattern or element is retained in the catalog or sent to the model.
    sealed record OptionItem(Entry Row,AutomationElement Node,SelectionItemPattern Action);
    sealed record OptionGroup(Entry Current,AutomationElement Box,OptionItem[] Items)
    {
        internal Entry[] Rows => Items.Length==0 ? [Current] : Items.Select(i=>i.Row).ToArray();
    }

    static string OptionProof(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',parts))));

    static OptionItem[] OptionsInList(Browser browser,AutomationElement doc,AutomationElement box,
        string parent,string value,string proof,CancellationToken ct)
    {
        var walker=TreeWalker.RawViewWalker;
        var list=walker.GetFirstChild(box);
        if (list==null || list.Current.ControlType!=ControlType.List || list.Current.ProcessId!=browser.Scope.Pid ||
            list.Current.IsOffscreen || list.Current.IsPassword || !list.Current.IsEnabled ||
            walker.GetNextSibling(list)!=null || !Automation.Compare(walker.GetParent(list),box) ||
            !list.TryGetCurrentPattern(SelectionPattern.Pattern,out var p) || p is not SelectionPattern selection ||
            selection.Current.CanSelectMultiple || selection.Current.GetSelection() is not [var chosen]) return [];
        var items=new List<OptionItem>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        if (list.GetCurrentPropertyValue(AutomationElement.IsItemContainerPatternAvailableProperty,true) is true)
            return [];
        int size=0;
        for (var item=walker.GetFirstChild(list);item!=null;item=walker.GetNextSibling(item))
        {
            ct.ThrowIfCancellationRequested();
            var info=item.Current;
            if (items.Count>=PageLimit || info.ProcessId!=browser.Scope.Pid || info.ControlType!=ControlType.ListItem ||
                info.IsPassword || info.IsOffscreen || !info.IsEnabled || !browser.Scope.Client.Contains(info.BoundingRectangle) ||
                !Visible(item,doc) || !Automation.Compare(walker.GetParent(item),list) ||
                item.GetCurrentPropertyValue(AutomationElement.IsVirtualizedItemPatternAvailableProperty,true) is true ||
                item.GetCurrentPropertyValue(AutomationElement.PositionInSetProperty,true) is not int position ||
                item.GetCurrentPropertyValue(AutomationElement.SizeOfSetProperty,true) is not int count ||
                position!=items.Count+1 || count is <2 or >PageLimit || size!=0 && size!=count ||
                !item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var action) ||
                action is not SelectionItemPattern select || select.Current.SelectionContainer is not { } owner ||
                !Automation.Compare(owner,list) || !seen.Add(Identity(item))) return [];
            size=count;
            bool selected=select.Current.IsSelected;
            if (selected!=Automation.Compare(item,chosen)) return [];
            var row=new Entry(PageKind.Option,info.Name,parent,selected,info.BoundingRectangle,
                OptionProof(proof,Identity(list),Identity(item)));
            items.Add(new(row,item,select));
        }
        return size==items.Count && CompleteOptions(items.Select(i=>i.Row).ToArray(),value) ? [..items] : [];
    }

    static OptionGroup? ReadSelect(Browser browser,AutomationElement doc,AutomationElement box,CancellationToken ct)
    {
        if (box.Current.ControlType!=ControlType.ComboBox || !PageChild(browser,doc,box,ct) ||
            !box.Current.IsKeyboardFocusable || box.Current.IsRequiredForForm ||
            !Visible(box,doc) || !HtmlTag(browser.Scope,box,"select") ||
            !box.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out var p) ||
            p is not ExpandCollapsePattern expand || expand.Current.ExpandCollapseState is not
                (ExpandCollapseState.Collapsed or ExpandCollapseState.Expanded)) return null;
        var name=box.Current.Name;
        if (name.Length!=0 && !PageLabel(name) ||
            box.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is not string value || !PageLabel(value))
            return null;
        var bounds=box.Current.BoundingRectangle;
        var proof=OptionProof(Identity(doc),Identity(box),name,bounds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var current=new Entry(PageKind.Option,value,name.Length==0 ? "下拉框" : name,true,bounds,proof);
        // Chromium normally exposes only the current value when collapsed.
        // Never open a popup, guess hidden choices or turn a value into a click.
        OptionItem[] items=name.Length==0 || expand.Current.ExpandCollapseState!=ExpandCollapseState.Expanded
            ? [] : OptionsInList(browser,doc,box,name,value,proof,ct);
        if (box.Current.BoundingRectangle!=bounds || box.Current.Name!=name ||
            box.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is not string now || now!=value) return null;
        return new(current,box,items);
    }

    static Entry[]? ReadOptions(Browser browser,AutomationElement doc,CancellationToken ct) =>
        ReadOptions(browser,doc,ct,out _);

    static Entry[]? ReadOptions(Browser browser,AutomationElement doc,CancellationToken ct,out List<OptionGroup> groups)
    {
        groups=[];
        var controls=doc.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ComboBox),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        if (controls.Count>PageLimit) return null;
        foreach (AutomationElement box in controls)
        {
            browser.Check();
            if (ReadSelect(browser,doc,box,ct) is { } group) groups.Add(group);
        }
        return groups.GroupBy(g=>g.Current.Parent!.Normalize(NormalizationForm.FormKC),StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1).Select(g=>g.Single()).OrderBy(g=>g.Current.Bounds.Top)
            .ThenBy(g=>g.Current.Bounds.Left).SelectMany(g=>g.Rows).ToArray();
    }

    static bool FocusIn(OptionGroup group)
    {
        var focus=AutomationElement.FocusedElement;
        return focus!=null && !focus.Current.IsPassword && focus.Current.IsEnabled && focus.Current.HasKeyboardFocus &&
            (Automation.Compare(group.Box,focus) || group.Items.Any(i=>Automation.Compare(i.Node,focus)));
    }

    internal static Applied ChooseOption(DesktopTarget target,Catalog expected,Entry choice,
        DesktopDispatch.Ticket ticket,InputPermit permit,bool confirmed)
    {
        if (!confirmed || choice.Kind!=PageKind.Option || choice.Selected || !expected.Rows.Contains(choice))
            throw new DesktopDispatch.InputChanged();
        var token=ticket.Token;
        var browser=new Browser(target,token);
        if (!expected.Current(browser.Scope,browser.Tick) || browser.Tab() is not { } tab ||
            browser.Page() is not { } doc || PageUrl(doc) is not { } page ||
            PageStamp(tab,doc,page)!=expected.Stamp ||
            ReadCatalog(browser,tab,doc,page,token) is not { } catalog || !expected.Matches(catalog) ||
            !expected.Take(choice)) throw new DesktopDispatch.InputChanged();

        bool Current() => PageCurrent(browser,tab,doc,expected.Stamp) && expected.SameTitle(Caption(tab,doc)) &&
            expected.Bounds==doc.Current.BoundingRectangle && ScrollPosition.Aligned(expected.Scroll,Position(doc)) &&
            expected.Current(browser.Scope,browser.Tick);
        browser.Claim(ticket,permit);
        var options=expected.Rows.Where(r=>r.Kind==PageKind.Option).ToArray();
        if (!Current() || ReadOptions(browser,doc,token,out var groups) is not { } rows ||
            rows.Length!=options.Length || !options.Select((r,i)=>r.Matches(rows[i])).All(ok=>ok) ||
            groups.SingleOrDefault(g=>g.Current.Parent==choice.Parent) is not { } group ||
            group.Items.SingleOrDefault(i=>choice.Matches(i.Row)) is not { } item ||
            !Current() || !FocusIn(group) || !Visible(item.Node,doc) || item.Action.Current.IsSelected)
            return new(Outcome.Stale,"选项已变化，未执行选择。");

        // No Expand, Invoke, Enter, value assignment or click. A web page
        // can react to a change, hence one explicit confirmation per choice.
        browser.Write(()=>
        {
            // The last UIA call can outlive the user's confirmation. Never
            // issue input on a retired tick or a cancelled dispatch ticket.
            if (!expected.Current(browser.Scope,LastInputTick()) || !ticket.InputCurrent ||
                GetForegroundWindow()!=browser.Scope.Handle) throw new DesktopDispatch.InputChanged();
            permit.Check(token);
            item.Action.Select();
        },last:true);
        var before=options.Where(r=>r.Parent==choice.Parent).ToArray();
        bool Verified()
        {
            permit.Check(token);
            if (!Current() || !FocusIn(group) ||
                ReadSelect(browser,doc,group.Box,token) is not { } after ||
                !SelectionChanged(before,choice,after.Rows) || !Current() || !FocusIn(after)) return false;
            permit.Check(token);
            browser.Check();
            return true;
        }
        if (!token.WaitHandle.WaitOne(100) && Verified() && !token.WaitHandle.WaitOne(160) && Verified())
            return new(Outcome.Done,"已选中并核对。") { GestureTick=browser.Tick,LandingStamp=expected.Stamp };
        return new(Outcome.Unverified,"未能核对选项，请查看当前页面。") { GestureTick=browser.Tick };
    }
}
