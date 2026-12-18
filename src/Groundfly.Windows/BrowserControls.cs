using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Browser-owned address controls and page-owned form controls are separate
// trust boundaries. No URL, key sequence or script is supplied by the model.
internal static class BrowserControls
{
    internal sealed record Settings(string Mode, string Size, bool Renju, string Turn, string? Result,
        string DocumentId, Rect Viewport, ControlScope Scope)
    {
        internal bool Existing { get; init; }
        internal string Description => Existing ?
            $"眼前就是用户已打开的本机双人棋盘，15×15，{Result ?? Turn}。留在此页面直接对弈，无需设置。" :
            $"游戏模式「{Mode}」，棋盘大小 {Size}，禁手规则{(Renju ? "开启" : "关闭")}，{Result ?? Turn}。";
    }

    internal sealed record Options(string Mode, string Size, bool Renju,
        AutomationElement ModeField, AutomationElement SizeField, AutomationElement RuleField);

    static readonly string[] modes = ["对战AI","与朋友对战"];
    static readonly string[] sizes = Enumerable.Range(9,11).Select(n => $"{n}×{n}").ToArray();

    static string? Selection(AutomationElement combo)
    {
        if (combo.GetCachedPropertyValue(ValuePattern.ValueProperty,true) is string value &&
            (modes.Contains(value) || sizes.Contains(value))) return value;
        if (combo.TryGetCurrentPattern(SelectionPattern.Pattern, out var p) &&
            ((SelectionPattern)p).Current.GetSelection() is [var selected]) return selected.Current.Name;
        return null;
    }

    // The page also contains a language selector and explanatory text with
    // both mode names. Observe selected form values only.
    internal static Options ReadOptions(AutomationElement doc, CancellationToken ct)
    {
        AutomationElement? mode = null, size = null, rule = null;
        string? selectedMode = null, selectedSize = null;
        bool? renju = null;
        var cache = new CacheRequest { TreeScope=TreeScope.Element };
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(ValuePattern.ValueProperty);
        cache.Add(TogglePattern.ToggleStateProperty);
        AutomationElementCollection fields;
        using (cache.Activate())
            fields = doc.FindAll(TreeScope.Descendants, new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ComboBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox)));
        foreach (AutomationElement field in fields)
        {
            ct.ThrowIfCancellationRequested();
            if (field.Cached.IsOffscreen || field.Cached.BoundingRectangle.IsEmpty) continue;
            if (field.Cached.ControlType == ControlType.CheckBox)
            {
                if (!field.Cached.Name.Contains("禁手",StringComparison.Ordinal)) continue;
                if (rule != null) throw new BoardException("无法确定当前的禁手规则。");
                rule = field;
                renju = field.GetCachedPropertyValue(TogglePattern.ToggleStateProperty,true) switch
                {
                    ToggleState.On => true, ToggleState.Off => false, _ => null
                };
                continue;
            }
            string? value = Selection(field);
            if (value != null && modes.Contains(value))
            {
                if (mode != null) throw new BoardException("无法确定当前的游戏模式。");
                mode = field;
                selectedMode = value;
            }
            if (value != null && sizes.Contains(value))
            {
                if (size != null) throw new BoardException("无法确定当前的棋盘大小。");
                size = field;
                selectedSize = value;
            }
        }
        if (mode == null || selectedMode == null) throw new BoardException("没有看到游戏模式选项。");
        if (size == null || selectedSize == null) throw new BoardException("没有看到棋盘大小选项。");
        if (rule == null || renju == null) throw new BoardException("没有看到禁手规则选项。");
        return new(selectedMode,selectedSize,renju.Value,mode,size,rule);
    }

    static (Settings State, Options Fields, AutomationElement Document) Read(DesktopTarget target, CancellationToken ct)
    {
        var (scope,id,viewport,doc) = BoardPage.DocumentFor(target,ct,true);
        var fields = ReadOptions(doc,ct);
        var result = BoardPage.VisibleResult(doc);
        string turn = result == null ? BoardPage.VisibleTurn(doc) : "";
        if (!doc.Current.IsEnabled || doc.Current.IsOffscreen || doc.Current.BoundingRectangle != viewport ||
            scope != ControlScope.Read(target)) throw new BoardException("网页已改变，请重新查看。");
        return (new(fields.Mode,fields.Size,fields.Renju,turn,result,id,viewport,scope),fields,doc);
    }

    internal static Settings Observe(DesktopTarget target, CancellationToken ct) => Read(target,ct).State;

    [DllImport("user32.dll")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, WindowNavigation.Input[] inputs, int size);

    static void Guard(DesktopTarget target, uint? tick, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Environment.Is64BitProcess || !BrowserWindow.IsBrowser(target,true) ||
            !InputSurface.Available(target.Handle) || GetForegroundWindow()!=target.Handle ||
            tick==null || LastInputTick()!=tick ||
            new[] { 1,2,4,5,6,0x10,0x11,0x12,0x5b,0x5c }.Any(k=>GetAsyncKeyState(k)<0))
            throw new BoardException("你已接管或切换窗口，已停止操作浏览器。");
    }

    static void Pause(int ms, CancellationToken ct)
    {
        if (ct.WaitHandle.WaitOne(ms)) ct.ThrowIfCancellationRequested();
    }

    static void Key(DesktopTarget target, ref uint? tick, ushort key, CancellationToken ct)
    {
        if (key is not (0x0D or 0x23 or 0x26 or 0x28 or 0x54) || GetAsyncKeyState(key)<0)
            throw new BoardException("按键被占用，已停止操作。");
        bool newTab = key==0x54; // T is only ever sent as part of Ctrl+T.
        var control = new WindowNavigation.Input { Type=1, Code=0x11 };
        var release = control with { Flags=2 };
        var down = new WindowNavigation.Input { Type=1, Code=key, Flags=key is 0x23 or 0x26 or 0x28 ? 1u : 0u };
        var up = down with { Flags = down.Flags | 2 };
        WindowNavigation.Input[] sequence = newTab ? [control,down,up,release] : [down,up];
        int size = Marshal.SizeOf<WindowNavigation.Input>();
        Guard(target,tick,ct);
        uint sent = SendInput((uint)sequence.Length,sequence,size);
        if (sent!=sequence.Length)
        {
            if (sent==(newTab ? 2 : 1)) SendInput(1,[up],size);
            if (newTab && sent is >0 and <4) SendInput(1,[release],size);
            throw new BoardException("没有完整发送按键，请查看浏览器。");
        }
        tick = LastInputTick();
    }

    static AutomationElement? Address(AutomationElement root)
    {
        var fields = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
        if (fields.Count>64) return null;
        var matches = fields.Cast<AutomationElement>().Where(f=>BoardPage.AddressField(root,f)).Take(2).ToArray();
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

    static bool BlankTab(AutomationElement root, ValuePattern address, bool opened=false)
    {
        var value=address.Current.Value;
        if (!opened && value=="about:blank") return true;
        // A cleared address bar is not evidence that a page is empty. Check
        // the main document URL independently and reject extension overrides.
        if (value!="" && !NativeNewTabUrl(value)) return false;
        var docs = root.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        var pages = docs.Cast<AutomationElement>().Where(d=>BrowserOwned(root,d) &&
            d.Current.BoundingRectangle.Height>=220 && d.Current.BoundingRectangle.Width>=220).Take(2).ToArray();
        if (pages.Length!=1) return false;
        var url=pages[0].GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string;
        return NativeNewTabUrl(url) || (!opened && url=="about:blank") ||
            (opened && value=="" && EdgeStartPage(url));
    }

    static (AutomationElement Address, ValuePattern Value) OpenTab(DesktopTarget target, AutomationElement root,
        ref uint? tick, CancellationToken ct)
    {
        var original=SelectedTab(root) ?? throw new BoardException("无法确认浏览器当前标签页。");
        Key(target,ref tick,0x54,ct);
        long deadline=Environment.TickCount64+5000;
        while (Environment.TickCount64<deadline)
        {
            Pause(80,ct);
            Guard(target,tick,ct);
            if (original.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) is not false ||
                SelectedTab(root) is not { } active || Automation.Compare(original,active)) continue;
            try
            {
                if (Address(root) is not { } field || !field.TryGetCurrentPattern(ValuePattern.Pattern,out var p) ||
                    p is not ValuePattern value || value.Current.IsReadOnly || !BlankTab(root,value,true)) continue;
                Pause(150,ct);
                Guard(target,tick,ct);
                if (SelectedTab(root) is { } current && Automation.Compare(active,current) &&
                    BrowserOwned(root,original) && BlankTab(root,value,true)) return (field,value);
            }
            catch (ElementNotAvailableException) { /* The native new-tab view is still loading. */ }
        }
        throw new BoardException("无法确认原生新标签页，已保留原页面并停止导航。");
    }

    static void Focus(AutomationElement field, CancellationToken ct)
    {
        field.SetFocus();
        for (int i=0; i<20; i++)
        {
            if (field.Current.HasKeyboardFocus) return;
            Pause(25,ct);
        }
        throw new BoardException("无法确认浏览器输入焦点。");
    }

#if GROUNDFLY_FIXTURES
    // The hosted desktop test can stop before navigation and verify Ctrl+T
    // independently, using the same native path as the shipping executable.
    internal static Applied NewTab(DesktopTarget target, DesktopDispatch.Ticket ticket) => Navigate(target,ticket,true);
#endif
    internal static Applied Visit(DesktopTarget target, DesktopDispatch.Ticket ticket) => Navigate(target,ticket,false);

    static Applied Navigate(DesktopTarget target, DesktopDispatch.Ticket ticket, bool tabOnly)
    {
        var ct = ticket.Token;
        var tick = LastInputTick();
        Guard(target,tick,ct);
        if (ChromiumAccessibility.Prepare(target,ControlScope.Read(target),ct)) Guard(target,tick,ct);
        var root = AutomationElement.FromHandle(target.Handle);
        AutomationElement? address = null;
        for (int i=0; i<25 && address==null; i++)
        {
            address = Address(root);
            if (address==null) Pause(80,ct);
        }
        if (address == null || !address.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern value || value.Current.IsReadOnly)
            throw new BoardException("未找到浏览器地址栏，已停止导航。");
        bool needsTab = tabOnly || !BlankTab(root,value);
        Guard(target,tick,ct);
        ticket.Claim();
        try
        {
            if (!IsZoomed(target.Handle))
            {
                ShowWindowAsync(target.Handle,3);
                for (int i=0; i<20 && !IsZoomed(target.Handle); i++) Pause(30,ct);
            }
            Guard(target,tick,ct);
            if (needsTab)
            {
                (address,value) = OpenTab(target,root,ref tick,ct);
                Guard(target,tick,ct);
                if (tabOnly) return new(Outcome.Done,"已在同一窗口打开新标签页。") { GestureTick=tick };
            }
            Focus(address,ct);
            if (!BoardPage.AddressField(root,address) || !BlankTab(root,value,needsTab))
                throw new BoardException("标签页已改变，已停止导航。");
            Guard(target,tick,ct);
            value.SetValue(BoardPage.PlayUrl);
            for (int i=0; i<16 && value.Current.Value!=BoardPage.PlayUrl; i++) Pause(30,ct);
            if (!BoardPage.AddressField(root,address) || !address.Current.HasKeyboardFocus ||
                value.Current.Value != BoardPage.PlayUrl) throw new BoardException("无法确认网址，没有按下回车。");
            Key(target,ref tick,0x0D,ct);
            return AwaitPage(target,tick,ct);
        }
        catch (BoardException ex) { return new(Outcome.Unverified,ex.Message); }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or InvalidOperationException)
        {
            return new(Outcome.Unverified,"未能核对浏览器地址栏或页面，请查看当前标签页。");
        }
    }

    static Applied AwaitPage(DesktopTarget target, uint? tick, CancellationToken ct)
    {
        long deadline = Environment.TickCount64 + 14000;
        string reason = "没有看到棋盘，请查看浏览器。";
        while (Environment.TickCount64 < deadline)
        {
            Pause(140,ct);
            Guard(target,tick,ct);
            Settings state;
            Options fields;
            AutomationElement doc;
            try
            {
                (state,fields,doc) = Read(target,ct);
                Pause(120,ct);
                if (Observe(target,ct)!=state) continue;
            }
            catch (BoardException ex) { reason=ex.Message; continue; }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException)
            {
                // Edge replaces the blank document during navigation.
                continue;
            }
            // Only lookup is retried. Never issue a second navigation or
            // scroll sequence if input, the tab or the page changes.
            if (state.Result!=null) throw new BoardException("该页已结束对局。");
            Guard(target,tick,ct);
            CenterBoard(target,ref tick,state,fields.ModeField,doc,ct);
            if (Observe(target,ct)!=state) throw new BoardException("棋盘页面已改变。");
            Guard(target,tick,ct);
            return new(Outcome.Done,"已打开在线五子棋。") { GestureTick=tick };
        }
        return new(Outcome.Unverified,reason);
    }

    // Small desktops can clip the last rows. Align the page once using the
    // adjacent control's measured size, then verify the real pixel grid.
    static void CenterBoard(DesktopTarget target, ref uint? tick, Settings state, AutomationElement mode,
        AutomationElement doc, CancellationToken ct)
    {
        var bounds = mode.Current.BoundingRectangle;
        // At 100% the center is 163 CSS pixels below the top of a 35px
        // selector. Scale that offset with the control for zoom and DPI.
        double delta = bounds.Top + (163d/35) * bounds.Height - state.Viewport.Top - state.Viewport.Height / 2;
        if (delta < bounds.Height || state.Viewport.Height >= bounds.Height * 20) return;
        if (doc.TryGetCurrentPattern(ScrollPattern.Pattern,out var p) && p is ScrollPattern scroll &&
            scroll.Current.VerticallyScrollable && scroll.Current.VerticalViewSize is >0 and <100)
        {
            var metrics = scroll.Current;
            double span = state.Viewport.Height * (100 / metrics.VerticalViewSize - 1);
            double percent = Math.Clamp(metrics.VerticalScrollPercent + delta * 100 / span,0,100);
            Guard(target,tick,ct);
            scroll.SetScrollPercent(ScrollPattern.NoScroll,percent);
        }
        else
        {
            Guard(target,tick,ct);
            Focus(doc,ct);
            for (int i=0; i<4 && mode.Current.BoundingRectangle.Top > bounds.Top-delta+bounds.Height/2; i++)
            {
                if (!doc.Current.HasKeyboardFocus || Observe(target,ct)!=state)
                    throw new BoardException("浏览器焦点已改变，已停止滚动。");
                Key(target,ref tick,0x28,ct);
                Pause(130,ct);
            }
        }
        Pause(180,ct);
    }

    // Prefer the order exposed by the UIA list. Chromium may omit the
    // collapsed options, in which case use the approved page's labels. An
    // unexpected list or intermediate value invalidates further keystrokes.
    static void SelectLabel(DesktopTarget target, ref uint? tick, Settings before, AutomationElement field,
        string option, CancellationToken ct)
    {
        bool mode = modes.Contains(option);
        string[] labels = mode ? modes : sizes;
        var items = field.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem));
        if (items.Count>1)
        {
            if (items.Count!=labels.Length) throw new BoardException("可选项目已变化。");
            var visible = items.Cast<AutomationElement>().Select(e=>e.Current.Name).ToArray();
            if (!visible.ToHashSet().SetEquals(labels)) throw new BoardException("可选项目已变化。");
            labels = visible;
        }
        Guard(target,tick,ct);
        Focus(field,ct);
        int index = Array.IndexOf(labels,mode ? before.Mode : before.Size);
        int destination = Array.IndexOf(labels,option);
        if (index<0 || destination<0) throw new BoardException("找不到目标选项。");
        while (index!=destination)
        {
            var expected = mode ? before with { Mode=labels[index] } : before with { Size=labels[index] };
            if (Observe(target,ct)!=expected || !field.Current.HasKeyboardFocus)
                throw new BoardException("棋盘选项已改变。");
            if (destination==labels.Length-1)
            {
                Key(target,ref tick,0x23,ct);
                return;
            }
            Key(target,ref tick,destination>index ? (ushort)0x28 : (ushort)0x26,ct);
            index+=Math.Sign(destination-index);
            if (index!=destination) Pause(75,ct);
        }
    }

    internal static Applied Select(DesktopTarget target, string option, DesktopDispatch.Ticket ticket)
    {
        var ct = ticket.Token;
        var tick = LastInputTick();
        Guard(target,tick,ct);
        var (before,fields,_) = Read(target,ct);
        if (before.Result!=null) throw new BoardException("本局已结束，不会重开。");
        var (field,expected) = option switch
        {
            "与朋友对战" => (fields.ModeField,before with { Mode=option }),
            "15×15" => (fields.SizeField,before with { Size=option }),
            "关闭禁手规则" => (fields.RuleField,before with { Renju=false }),
            _ => throw new BoardException("不支持这个棋盘选项。")
        };
        if (!field.Current.IsEnabled || !before.Viewport.Contains(field.Current.BoundingRectangle) ||
            Observe(target,ct)!=before) throw new BoardException("网页已改变，没有调整设置。");
        Guard(target,tick,ct);
        ticket.Claim();
        try
        {
            if (expected!=before)
            {
                if (option=="关闭禁手规则")
                {
                    if (!field.TryGetCurrentPattern(TogglePattern.Pattern,out var p) ||
                        p is not TogglePattern toggle || toggle.Current.ToggleState!=ToggleState.On)
                        throw new BoardException("未能核对禁手规则。");
                    Guard(target,tick,ct);
                    toggle.Toggle();
                }
                else
                {
                    SelectLabel(target,ref tick,before,field,option,ct);
                }
            }
            for (int i=0; i<12; i++)
            {
                Pause(i==0 ? 120 : 75,ct);
                Guard(target,tick,ct);
                var current = Observe(target,ct);
                if (current==before && before!=expected) continue;
                if (current!=expected) throw new BoardException("棋盘设置与预期不一致，已停止操作。");
                if (current is { Mode:"与朋友对战", Size:"15×15", Renju:false })
                {
                    var page = BoardPage.Read(target,ct,true);
                    if (page.Scope!=current.Scope || page.DocumentId!=current.DocumentId || page.Viewport!=current.Viewport)
                        throw new BoardException("已离开原来的棋盘。");
                }
                Guard(target,tick,ct);
                return new(Outcome.Done,$"已核对「{option}」。") { GestureTick=tick };
            }
            return new(Outcome.Unverified,"未能核对棋盘设置，请查看网页。");
        }
        catch (BoardException ex) { return new(Outcome.Unverified,ex.Message); }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or InvalidOperationException)
        {
            return new(Outcome.Unverified,"网页控件已改变，请核对棋盘设置。");
        }
    }
}
