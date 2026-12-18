using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// The caller authorizes a public search, including its exact words, before
// dispatch. Only Chromium's own address bar receives text. Groundfly never
// constructs a provider URL, issues a shell command or changes the clipboard.
internal static partial class BrowserSearch
{
    internal static bool ValidQuery(string? text) => TaskSearch.Valid(text);
#if GROUNDFLY_FIXTURES
    // A test harness can narrow what its isolated browser may visit. It
    // cannot supply a different query, destination, or access grant.
    internal static Func<string,bool>? FixtureAllowsSearch { get; set; }
    internal static Func<Uri,bool>? FixtureAllowsDestination { get; set; }
#endif

    internal static bool SearchPage(Uri page, string query)
    {
        if (!ValidQuery(query) || !PublicPage(page)) return false;
        foreach (var pair in page.Query.TrimStart('?').Split('&'))
        {
            int equals = pair.IndexOf('=');
            if (equals <= 0) continue;
            var term = Uri.UnescapeDataString(pair[(equals+1)..].Replace('+',' '));
            if (term.Equals(query,StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // Accept only absolute browser-observed HTTPS documents. Never navigate
    // to a string supplied by the caller, a model or an accessibility label.
    static bool PublicPage(Uri page)
    {
        if (!page.IsAbsoluteUri || page.Scheme != Uri.UriSchemeHttps || !page.IsDefaultPort ||
            page.HostNameType != UriHostNameType.Dns || page.UserInfo.Length != 0 || page.IsLoopback)
            return false;
        var host = page.IdnHost.TrimEnd('.');
        return host.Contains('.') && !host.EndsWith(".local",StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".internal",StringComparison.OrdinalIgnoreCase);
    }

    static Uri? PageUrl(AutomationElement element) =>
        element.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string { Length: <= 8192 } value &&
        Uri.TryCreate(value,UriKind.Absolute,out var url) && PublicPage(url) ? url : null;

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, WindowNavigation.Input[] inputs, int size);

    // A native browser tab, toolbar or outermost document cannot descend
    // from a web document. An ARIA tab list/combobox must never substitute.
    static bool NativeChild(AutomationElement root, AutomationElement item)
    {
        for (int depth=0; depth<32; depth++)
        {
            var next = TreeWalker.RawViewWalker.GetParent(item);
            if (next == null || next.Current.ControlType == ControlType.Document) return false;
            if (Automation.Compare(root,next)) return true;
            item = next;
        }
        return false;
    }

    // Ctrl+T and Ctrl+K advance LastInputInfo, so the original preview
    // tick cannot guard later writes. Keep the task generation and the
    // one screen revision owned by this claim independent of that tick.
    internal readonly record struct InputPermit(TaskIntervention Control,long Revision,
        DesktopDispatch Dispatch,long ObservedScreen)
    {
        internal void Check(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Dispatch.ScreenRevision!=unchecked(ObservedScreen+1) || !Control.Current(Revision))
                throw new DesktopDispatch.InputChanged();
        }

        // Cross-process focus checks can outlive a spoken intervention.
        // A completed native input can be reviewed, never replayed.
        internal void Issue(CancellationToken ct,Action validate,Action send)
        {
            Check(ct);
            validate();
            Check(ct);
            send();
        }
    }

    sealed class Browser
    {
        readonly DesktopTarget target;
        readonly CancellationToken ct;
        readonly AutomationElement root;
        InputPermit? pending;
        internal ControlScope Scope { get; }
        internal uint? Tick { get; private set; } = LastInputTick();

        internal Browser(DesktopTarget target, CancellationToken ct)
        {
            this.target = target;
            this.ct = ct;
            if (!Environment.Is64BitProcess || !BrowserWindow.IsBrowser(target,chromiumOnly:true))
                throw new InvalidOperationException("请先切到 Edge 或 Chrome。");
            Scope = ControlScope.Read(target);
            Check();
            ChromiumAccessibility.Prepare(target,Scope,ct);
            root = AutomationElement.FromHandle(Scope.Handle);
            if (root.Current.ProcessId != Scope.Pid || root.Current.IsPassword) throw new InvalidOperationException();
            Check();
        }

        internal void Check()
        {
            ct.ThrowIfCancellationRequested();
            pending?.Check(ct);
            if (Scope != ControlScope.Read(target) || !InputSurface.Available(target.Handle) ||
                GetForegroundWindow() != target.Handle || Tick == null || LastInputTick() != Tick ||
                new[] { 1,2,4,5,6,13,0x10,0x11,0x12,0x4b,0x54,0x5b,0x5c }.Any(k => GetAsyncKeyState(k)<0))
                throw new DesktopDispatch.InputChanged();
        }

        internal void Claim(DesktopDispatch.Ticket ticket,InputPermit permit)
        {
            Check();
            ticket.Claim();
            pending=permit;
            permit.Check(ct);
        }

        internal void Write(Action send,bool last=false)
        {
            if (pending is not { } permit) throw new InvalidOperationException();
            permit.Issue(ct,Check,send);
            // After the final input only its readback remains. A later
            // intervention cannot turn it into permission for another write.
            if (last) pending=null;
        }

        // Poll only UIA state. A delay never authorizes a gesture or a retry.
        internal bool Until(int milliseconds, Func<bool> ready)
        {
            long end = Environment.TickCount64 + milliseconds;
            do
            {
                if (ct.WaitHandle.WaitOne(90)) ct.ThrowIfCancellationRequested();
                Check();
                try
                {
                    if (ready()) { Check(); return true; }
                }
                catch (ElementNotAvailableException) { /* A document can be replaced mid-read. */ }
            } while (Environment.TickCount64 < end);
            return false;
        }

        AutomationElement? Unique(ControlType type, Condition filter, Func<AutomationElement,bool> accept)
        {
            var found = root.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,type),filter));
            if (found.Count > 64) return null;
            AutomationElement? match = null;
            List<AutomationElement>? documents=null;
            foreach (AutomationElement item in found)
            {
                ct.ThrowIfCancellationRequested();
                if (item.Current.ProcessId != Scope.Pid || !NativeChild(root,item) || !accept(item)) continue;
                if (match==null) match=item;
                else if (type==ControlType.Document) (documents??=[match]).Add(item);
                else return null;
            }
            return documents==null ? match : BrowserViewport.Document(Scope,root,documents,ct);
        }

        static readonly Condition Visible = new PropertyCondition(AutomationElement.IsOffscreenProperty,false);
        internal AutomationElement? Page() => Unique(ControlType.Document,Visible,
            d => d.Current.BoundingRectangle is { Width: >= 220, Height: >= 220 });
        internal AutomationElement? Tab() => Unique(ControlType.TabItem,
            new PropertyCondition(SelectionItemPattern.IsSelectedProperty,true),_ => true);

        internal bool Selected(AutomationElement tab) =>
            Tab() is { } active && Automation.Compare(tab,active);

        internal bool Preserved(AutomationElement original) =>
            original.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) is false &&
            NativeChild(root,original);

        internal AutomationElement? Address() => Unique(ControlType.Edit,Visible,e =>
            e.Current.IsEnabled && !e.Current.IsPassword && !e.Current.BoundingRectangle.IsEmpty &&
            (e.Current.AutomationId is "view_omnibox_textfield" or "addressEditBox" or "view_omnibox" ||
             e.Current.Name is "地址和搜索栏" or "地址栏和搜索栏" or "地址和搜索列" or "地址和搜索框" or
                 "Address and search bar" or "Search or enter web address"));

        // Chromium can expose an empty UIA tree briefly, or a first-run
        // wizard indefinitely. Never use a shortcut to find out which it is.
        internal AutomationElement? ReadyTab()
        {
            AutomationElement? original = null;
            bool Ready()
            {
                try
                {
                    if (Tab() is not { } active) return false;
                    if (original != null && !Automation.Compare(original,active))
                        throw new DesktopDispatch.InputChanged();
                    original = active;
                    return active.Current.IsEnabled && !active.Current.IsOffscreen &&
                        Address() is { } edit && edit.Current.IsKeyboardFocusable &&
                        edit.TryGetCurrentPattern(ValuePattern.Pattern,out var pattern) &&
                        pattern is ValuePattern value && !value.Current.IsReadOnly && Selected(active);
                }
                catch (Exception e) when (e is ElementNotAvailableException or COMException)
                { return false; }
            }
            bool ready = Ready() || Until(1150,Ready);
            Check();
            return ready ? original : null;
        }

        internal bool Fresh(AutomationElement original, AutomationElement active, AutomationElement field)
        {
            if (Automation.Compare(original,active) || !Preserved(original) || !Selected(active) ||
                !field.Current.HasKeyboardFocus || field.GetCurrentPropertyValue(ValuePattern.ValueProperty,true)
                    is not string text || Page() is not { } doc) return false;
            var url = doc.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
            return (text == "" || NativeStart(text)) && (NativeStart(url) || text == "" &&
                Uri.TryCreate(url,UriKind.Absolute,out var first) && PublicPage(first) && first.Host == "ntp.msn.com" &&
                first.AbsolutePath.TrimEnd('/') is "/edge/ntp" or "/edge/ntp/index.html");
        }

        static bool NativeStart(string? address) => address is
            "edge://newtab/" or "edge://newtab" or "edge://new-tab-page/" or
            "chrome://newtab/" or "chrome://newtab" or "chrome://new-tab-page/";

        // Only fixed Ctrl+T, Ctrl+K and Enter can be sent. If Windows
        // accepts only a prefix, release just the keys that prefix left down.
        internal enum Shortcut : ushort { NewTab=0x54, Search=0x4b, Submit=13 }
        internal void Gesture(Shortcut shortcut)
        {
            bool modified = shortcut != Shortcut.Submit;
            var ctrl = new WindowNavigation.Input { Type=1, Code=0x11 };
            var key = new WindowNavigation.Input { Type=1, Code=(ushort)shortcut };
            var up = key with { Flags=2 };
            var release = ctrl with { Flags=2 };
            WindowNavigation.Input[] strokes = modified ? [ctrl,key,up,release] : [key,up];
            int size = Marshal.SizeOf<WindowNavigation.Input>();
            uint sent=0;
            Write(()=>sent=SendInput((uint)strokes.Length,strokes,size),last:shortcut==Shortcut.Submit);
            if (sent != strokes.Length)
            {
                if (sent == (modified ? 2 : 1)) SendInput(1,[up],size);
                if (modified && sent is > 0 and < 4) SendInput(1,[release],size);
                throw new InvalidOperationException("浏览器未完整接收按键，已停止。");
            }
            Tick = LastInputTick();
        }
    }

    // Advisory, read-only preflight on a worker. The dispatch worker
    // independently rechecks the native toolbar and the foreground owner.
    internal static bool IsReady(DesktopTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return new Browser(target,ct).ReadyTab() != null; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException or
            ElementNotAvailableException or ElementNotEnabledException or TimeoutException or COMException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    internal static Applied Search(DesktopTarget target, string query, DesktopDispatch.Ticket ticket,InputPermit permit)
    {
        if (!ValidQuery(query)) throw new ArgumentException("请输入简短的搜索词。",nameof(query));
#if GROUNDFLY_FIXTURES
        if (FixtureAllowsSearch?.Invoke(query)==false) throw new InvalidOperationException();
#endif
        var browser = new Browser(target,ticket.Token);
        if (browser.ReadyTab() is not { } original)
            throw new InvalidOperationException("未找到浏览器的地址栏或活动标签页。");
        browser.Claim(ticket,permit);
        browser.Gesture(Browser.Shortcut.NewTab);
        if (!browser.Until(14000,() => browser.Tab() is { } active && browser.Address() is { } edit &&
                browser.Fresh(original,active,edit)) ||
            browser.Tab() is not { } tab || browser.Address() is not { } field ||
            !field.TryGetCurrentPattern(ValuePattern.Pattern,out var p) || p is not ValuePattern value ||
            value.Current.IsReadOnly || !browser.Fresh(original,tab,field))
            return new(Outcome.Unverified,"无法确认新标签页，未输入搜索词。");

        // Request the browser's native search mode, with no punctuation in
        // the query itself. Never accept an address or an autocompletion.
        browser.Gesture(Browser.Shortcut.Search);
        if (!browser.Until(1500,() => browser.Preserved(original) && browser.Selected(tab) &&
                field.Current.HasKeyboardFocus && value.Current.Value.Trim() is "" or "?") ||
            browser.Address() is not { } search || !Automation.Compare(search,field))
            return new(Outcome.Unverified,"无法确认浏览器搜索框，未输入搜索词。");
        browser.Write(()=>value.SetValue(query));
        if (!browser.Until(1400,() => value.Current.Value == query && field.Current.HasKeyboardFocus) ||
            !browser.Preserved(original) || !browser.Selected(tab) || browser.Address() is not { } address ||
            !Automation.Compare(field,address) || !field.Current.HasKeyboardFocus || value.Current.Value != query)
            return new(Outcome.Unverified,"搜索词未能核对，已保留新标签页。");

        browser.Gesture(Browser.Shortcut.Submit);
        string? observed=null;
        if (!browser.Until(9000,() =>
        {
            if (!browser.Preserved(original) || !browser.Selected(tab) ||
                browser.Page() is not { } doc || PageUrl(doc) is not { } url || !SearchPage(url,query))
                return false;
            observed=PageStamp(tab,doc,url);
            return browser.Selected(tab) && PageUrl(doc)?.AbsoluteUri==url.AbsoluteUri;
        }))
            return new(Outcome.Unverified,"搜索已提交，尚未核对网页。请查看浏览器。") { GestureTick=browser.Tick };
        return new(Outcome.Done,"已在新标签页中搜索。") { GestureTick=browser.Tick, SearchStamp=observed };
    }
}
