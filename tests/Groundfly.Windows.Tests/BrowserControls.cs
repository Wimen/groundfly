using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Independent Edge fixture. This test can open only a native blank tab.
// The application does not receive a URL, key sequence or locator from it.
internal static class BrowserControls
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, WindowNavigation.Input[] inputs, int size);

    static void Guard(DesktopTarget target, uint? tick, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Environment.Is64BitProcess || !BrowserWindow.IsBrowser(target,true) ||
            !InputSurface.Available(target.Handle) || GetForegroundWindow()!=target.Handle ||
            tick==null || LastInputTick()!=tick ||
            new[] { 1,2,4,5,6,0x10,0x11,0x12,0x5b,0x5c }.Any(k=>GetAsyncKeyState(k)<0))
            throw new InvalidOperationException("你已接管或切换窗口，已停止操作浏览器。");
    }

    static void Pause(int ms, CancellationToken ct)
    {
        if (ct.WaitHandle.WaitOne(ms)) ct.ThrowIfCancellationRequested();
    }

    static void NewTabKey(DesktopTarget target, ref uint? tick, CancellationToken ct)
    {
        if (GetAsyncKeyState(0x54)<0) throw new InvalidOperationException("The T key is in use");
        var control = new WindowNavigation.Input { Type=1, Code=0x11 };
        var release = control with { Flags=2 };
        var down = new WindowNavigation.Input { Type=1, Code=0x54 };
        var up = down with { Flags=2 };
        WindowNavigation.Input[] sequence = [control,down,up,release];
        int size = Marshal.SizeOf<WindowNavigation.Input>();
        Guard(target,tick,ct);
        uint sent = SendInput((uint)sequence.Length,sequence,size);
        if (sent!=sequence.Length)
        {
            if (sent==2) SendInput(1,[up],size);
            if (sent>0) SendInput(1,[release],size);
            throw new InvalidOperationException("Ctrl+T was only partially dispatched");
        }
        tick = LastInputTick();
    }

    internal static bool AddressField(AutomationElement window, AutomationElement field)
    {
        var info = field.Current;
        if (info.ControlType != ControlType.Edit || info.IsPassword || info.IsOffscreen || !info.IsEnabled ||
            info.BoundingRectangle.IsEmpty || info.ProcessId != window.Current.ProcessId) return false;
        if (info.AutomationId is not ("view_omnibox_textfield" or "addressEditBox" or "view_omnibox") &&
            info.Name is not ("地址和搜索栏" or "地址栏和搜索栏" or "地址和搜索列" or "地址和搜索框" or
                "Address and search bar" or "Search or enter web address")) return false;
        return BrowserOwned(window,field);
    }

    static AutomationElement? Address(AutomationElement root)
    {
        var fields = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
        if (fields.Count>64) return null;
        var matches = fields.Cast<AutomationElement>().Where(f=>AddressField(root,f)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    static bool BrowserOwned(AutomationElement root, AutomationElement element)
    {
        // Do not accept an in-page ARIA tab strip or an embedded web frame.
        var walker=TreeWalker.RawViewWalker;
        for (int depth=0; depth<30; depth++)
        {
            element=walker.GetParent(element);
            if (element==null || element.Current.ControlType==ControlType.Document) return false;
            if (Automation.Compare(element,root)) return true;
        }
        return false;
    }

    static AutomationElement? SelectedTab(AutomationElement root)
    {
        var tabs = root.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem),
            new PropertyCondition(SelectionItemPattern.IsSelectedProperty,true)));
        var matches = tabs.Cast<AutomationElement>().Where(t => t.Current.ProcessId==root.Current.ProcessId &&
            BrowserOwned(root,t)).Take(2).ToArray();
        return matches.Length==1 ? matches[0] : null;
    }

    internal static bool NativeNewTabUrl(string? url) => url is
        "edge://newtab/" or "edge://newtab" or "edge://new-tab-page/" or
        "chrome://newtab/" or "chrome://newtab" or "chrome://new-tab-page/";

    // Recent Edge versions expose the first-party web origin of the new
    // tab through UIA. Accept that surface only after a verified Ctrl+T,
    // with an empty browser-owned address bar and the original tab intact.
    internal static bool EdgeStartPage(string? url) =>
        Uri.TryCreate(url,UriKind.Absolute,out var uri) && uri.Scheme=="https" &&
        uri.UserInfo=="" && uri.IsDefaultPort && uri.Host=="ntp.msn.com" &&
        uri.AbsolutePath.TrimEnd('/') is "/edge/ntp" or "/edge/ntp/index.html";

    static long start;
    static bool seenMissing, seenValid;

    static bool BlankTab(AutomationElement root, ValuePattern address)
    {
        var value=address.Current.Value;
        // A cleared address bar is not evidence that a page is empty. Check
        // the main document URL independently and reject extension overrides.
        if (value!="" && !NativeNewTabUrl(value)) return false;
        var docs = root.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        var pages = docs.Cast<AutomationElement>().Where(d=>BrowserOwned(root,d) &&
            d.Current.BoundingRectangle.Height>=220 && d.Current.BoundingRectangle.Width>=220).Take(2).ToArray();
        if (pages.Length!=1)
        {
            if (pages.Length==0 && !seenMissing)
            {
                seenMissing=true;
                Console.WriteLine($"TAB monitor: no document after {Environment.TickCount64-start} ms");
            }
            return false;
        }
        var url=pages[0].GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
        var valid=NativeNewTabUrl(url) || (value=="" && EdgeStartPage(url));
        if (valid && !seenValid)
        {
            seenValid=true;
            Console.WriteLine($"TAB monitor: first valid URL after {Environment.TickCount64-start} ms");
        }
        return valid;
    }

    static (AutomationElement Address, ValuePattern Value) OpenTab(DesktopTarget target, AutomationElement root,
        ref uint? tick, CancellationToken ct)
    {
        var original=SelectedTab(root) ?? throw new InvalidOperationException("无法确认浏览器当前标签页。");
        NewTabKey(target,ref tick,ct);
        start=Environment.TickCount64;
        long deadline=start+14000;
        bool slow=false;
        while (Environment.TickCount64<deadline)
        {
            if(!slow && Environment.TickCount64-start>=5000)
            {
                slow=true;
                Console.WriteLine($"TAB monitor: old deadline crossed, missing={seenMissing} valid={seenValid}");
            }
            Pause(80,ct);
            Guard(target,tick,ct);
            if (original.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) is not false ||
                SelectedTab(root) is not { } active || Automation.Compare(original,active)) continue;
            try
            {
                if (Address(root) is not { } field || !field.TryGetCurrentPattern(ValuePattern.Pattern,out var p) ||
                    p is not ValuePattern value || value.Current.IsReadOnly || !BlankTab(root,value)) continue;
                Pause(150,ct);
                Guard(target,tick,ct);
                if (SelectedTab(root) is { } current && Automation.Compare(active,current) &&
                    BrowserOwned(root,original) && BlankTab(root,value)) return (field,value);
            }
            catch (ElementNotAvailableException) { /* The native new-tab view is still loading. */ }
        }
        throw new InvalidOperationException("无法确认原生新标签页，已保留原页面并停止导航。");
    }

    internal static Applied NewTab(DesktopTarget target, DesktopDispatch.Ticket ticket)
    {
        var ct = ticket.Token;
        var tick = LastInputTick();
        Guard(target,tick,ct);
        if (ChromiumAccessibility.Prepare(target,ControlScope.Read(target),ct)) Guard(target,tick,ct);
        var root = AutomationElement.FromHandle(target.Handle);
        AutomationElement? address = null;
        for (int i=0; i<25 && address==null; i++)
        {
            address=Address(root);
            if (address==null) Pause(80,ct);
        }
        if (address == null || !address.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern value || value.Current.IsReadOnly)
            throw new InvalidOperationException("Browser address bar unavailable");
        Guard(target,tick,ct);
        ticket.Claim();
        try
        {
            OpenTab(target,root,ref tick,ct);
            Guard(target,tick,ct);
            Console.WriteLine($"TAB monitor: selected and verified after {Environment.TickCount64-start} ms");
            return new(Outcome.Done,"已在同一窗口打开新标签页。") { GestureTick=tick };
        }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or InvalidOperationException)
        {
            Console.WriteLine($"TAB monitor: incomplete readback, method={ex.TargetSite?.Name} code={ex.GetType().Name} elapsed={Environment.TickCount64-start} ms");
            return new(Outcome.Unverified,"未能核对浏览器的新标签页。");
        }
    }
}
