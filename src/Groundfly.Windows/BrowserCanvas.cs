using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// A foreground tab and an actual HTML canvas have independent identities.
// No CSS selector, title, accessible label or model-supplied object name is
// accepted as the element type. Never launch a browser or enable debugging.
internal sealed record BrowserCanvas(string Document,string Element,Rect Viewport,Rect Surface,nint Renderer)
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);

    // Edge can keep a disabled, detached renderer in the UIA parent chain
    // after navigation. Only the immediate host of an enabled document can
    // be stale. Never excuse a disabled web node, owner or actual renderer.
    static bool RetiredHost(AutomationElement.AutomationElementInformation parent,
        ControlScope scope,Rect viewport,Point at,nint renderer)
    {
        nint old=parent.NativeWindowHandle;
        return parent.ControlType==ControlType.Pane && old!=0 && old!=renderer &&
            parent.ClassName=="Chrome_RenderWidgetHostHWND" && parent.BoundingRectangle==viewport &&
            ChromiumAccessibility.RetiredRenderer(scope,old) &&
            GetWindowRect(renderer,out var box) && box.Right>box.Left && box.Bottom>box.Top && box.Rect==viewport &&
            WindowFromPoint(new(){X=(int)at.X,Y=(int)at.Y})==renderer;
    }

    static bool Current(ControlScope scope,nint renderer) =>
        renderer!=0 && GetForegroundWindow()==scope.Handle &&
        ChromiumAccessibility.RendererFor(scope,out var active) && active==renderer &&
        InputSurface.Available(renderer);

    static string? Id(AutomationElement element) =>
        element.GetRuntimeId() is { Length: >0 and <=64 } id ? string.Join(',',id) : null;

    // A document can retain its runtime ID during same-tab navigation. Keep
    // a local digest only. Browser settings and other internal pages do not
    // authorize a web canvas action.
    static string? WebDocument(AutomationElement element)
    {
        if (Id(element) is not { } id ||
            element.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is not string { Length:>0 and <=8192 } url ||
            !Uri.TryCreate(url,UriKind.Absolute,out var address) || address.Scheme is not ("https" or "http"))
            return null;
        return id+":"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
    }

    // Some providers expose the full element rectangle even if a document
    // has clipped or covered one side. Verify the same hit identity near
    // every corner. Insets tolerate a small rounded border.
    static bool Edges(Rect surface,string element,CancellationToken ct)
    {
        double inset=Math.Clamp(Math.Min(surface.Width,surface.Height)*0.05,8,16);
        foreach (double x in new[] { surface.Left+inset,surface.Right-inset })
        foreach (double y in new[] { surface.Top+inset,surface.Bottom-inset })
        {
            ct.ThrowIfCancellationRequested();
            var hit=AutomationElement.FromPoint(new Point(x,y));
            if (hit==null || Id(hit)!=element) return false;
        }
        return true;
    }

    // Chromium can answer a synchronous hit test from its cached tree even
    // when a sibling is painted above the target. Check the peers along the
    // path to the document as well, without reading labels, text or values.
    static bool ClearPeers(AutomationElement branch,Rect surface,ref int remaining,CancellationToken ct)
    {
        var cache=new CacheRequest { TreeScope=TreeScope.Element };
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        var walker=TreeWalker.RawViewWalker;
        foreach (bool forward in new[] { true,false })
        {
            var node=branch;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                node=forward ? walker.GetNextSibling(node,cache) : walker.GetPreviousSibling(node,cache);
                if (node==null) break;
                if (--remaining<0) return false;
                var info=node.Cached;
                if (info.IsOffscreen) continue;
                var overlap=Rect.Intersect(surface,info.BoundingRectangle);
                if (!overlap.IsEmpty && overlap.Width>0 && overlap.Height>0) return false;
            }
        }
        return true;
    }

    internal static BrowserCanvas? At(ControlScope scope,Point at,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (GetForegroundWindow()!=scope.Handle) return null;
        var hit=AutomationElement.FromPoint(at);
        if (hit==null || Id(hit) is not { } element) return null;
        var info=hit.Current;
        var surface=info.BoundingRectangle;
        var role=info.ControlType;
        if (info.ProcessId!=scope.Pid || info.IsOffscreen || info.IsPassword || !info.IsEnabled ||
            role!=ControlType.Image ||
            !Fits(scope,surface,at) || !CanvasNode.At(at,surface,out var renderer) ||
            !Current(scope,renderer)) return null;

        // A widget or a link wrapping a graphic is not a free drawing area.
        // The first document must own the entire surface, and itself descend
        // from this exact top-level browser. Do not accept iframe crossings.
        var walker=TreeWalker.RawViewWalker;
        var root=AutomationElement.FromHandle(scope.Handle);
        int remaining=192;
        string? document=null;
        var viewport=Rect.Empty;
        bool aboveDocument=false;
        for (int depth=0;depth<48;depth++)
        {
            ct.ThrowIfCancellationRequested();
            if (document==null && !ClearPeers(hit,surface,ref remaining,ct)) return null;
            hit=walker.GetParent(hit);
            if (hit==null) return null;
            if (Automation.Compare(hit,root))
                return document!=null && Current(scope,renderer) ?
                    new(document,element,viewport,surface,renderer) : null;
            var parent=hit.Current;
            if (parent.ProcessId!=scope.Pid || parent.IsOffscreen || parent.IsPassword ||
                !parent.IsEnabled && (!aboveDocument || !RetiredHost(parent,scope,viewport,at,renderer))) return null;
            var type=parent.ControlType;
            aboveDocument=type==ControlType.Document;
            if (type==ControlType.Document)
            {
                if (document!=null || WebDocument(hit) is not { } id) return null;
                document=id;
                viewport=parent.BoundingRectangle;
                if (!viewport.Contains(surface) || !Edges(surface,element,ct)) return null;
            }
            else if (type==ControlType.ToolBar || type==ControlType.Menu || type==ControlType.MenuBar ||
                type==ControlType.Button || type==ControlType.Hyperlink || type==ControlType.Edit ||
                type==ControlType.ComboBox || type==ControlType.CheckBox || type==ControlType.RadioButton ||
                type==ControlType.TabItem || type==ControlType.TitleBar || type==ControlType.Window) return null;
        }
        return null;
    }

    internal static bool Fits(ControlScope scope,Rect surface,Point at) =>
        scope.Desktop && !surface.IsEmpty && surface.Width>=128 && surface.Height>=128 &&
        scope.Client.Contains(surface) && scope.Frame.Contains(surface) &&
        surface.Contains(new Rect(at.X-3,at.Y-3,6,6));
}

// UI Automation presents canvas and img as the same control type. Ask the
// browser's accessibility provider for the tag of the single hit element.
// IAccessible2 is an MSAA extension exposed by Chromium. A missing
// provider leaves the user in control. No page JS, automation port or DOM walk.
internal static class CanvasNode
{
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromPoint(WindowNavigation.Point point,
        [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible? accessible,
        [MarshalAs(UnmanagedType.Struct)] out object? child);

    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(in Guid service,in Guid iid,[MarshalAs(UnmanagedType.Interface)] out IAccessible2_2? node);
    }

    // Inherited slots in the IAccessible2_2 IDL, after IUnknown. These
    // private declarations preserve the native order. Request the element
    // type and its owning renderer, never text or other page attributes.
    [ComImport,Guid("6C9430E9-299D-4E6F-BD01-A82A1E88D3FF"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAccessible2_2
    {
        // IDispatch (4)
        void GetTypeInfoCount(); void GetTypeInfo(); void GetIDsOfNames(); void Invoke();
        // IAccessible (21)
        void Parent(); void ChildCount(); void Child(); void Name(); void Value(); void Description();
        void Role(); void State(); void Help(); void HelpTopic(); void KeyboardShortcut(); void Focus();
        void Selection(); void DefaultAction(); void Select(); void Location(); void Navigate(); void HitTest();
        void DoDefaultAction(); void PutName(); void PutValue();
        // IAccessible2 (18)
        void RelationCount(); void Relation(); void Relations(); void ExtendedRoleId(); void ScrollTo();
        void ScrollToPoint(); void GroupPosition(); void States(); void ExtendedRole(); void LocalizedExtendedRole();
        void ExtendedStateCount(); void ExtendedStates(); void LocalizedExtendedStates(); void UniqueId();
        [PreserveSig] int WindowHandle(out nint handle);
        void IndexInParent(); void Locale(); void Attributes();
        // IAccessible2_2::get_attribute
        [PreserveSig] int Attribute([MarshalAs(UnmanagedType.BStr)] string key,
            [MarshalAs(UnmanagedType.Struct)] out object? value);
    }

    internal static bool At(Point at,Rect expected,out nint renderer) => AtTag(at,expected,"canvas",out renderer);

    internal static bool AtTag(Point at,Rect expected,string expectedTag,out nint renderer)
    {
        renderer=0;
        var point=new WindowNavigation.Point { X=(int)at.X,Y=(int)at.Y };
        if (AccessibleObjectFromPoint(point,out var accessible,out var child)!=0 || child is not 0 ||
            accessible is not IServiceProvider services) return false;
        // An anchor may wrap a heading, image or plain text. Never cross a
        // widget, document, focusable child or another link on the hit path.
        if (expectedTag=="a")
        {
            const int Group=0x14, Link=0x1E, Graphic=0x28, StaticText=0x29, Focusable=0x100000;
            for (int depth=0;accessible.get_accRole(child) is not Link;depth++)
            {
                if (depth>=4 || accessible.get_accRole(child) is not (Group or Graphic or StaticText) ||
                    accessible.get_accState(child) is not int state || (state & Focusable)!=0 ||
                    accessible.accParent is not Accessibility.IAccessible parent ||
                    parent is not IServiceProvider provider) return false;
                accessible=parent;
                services=provider;
            }
        }
        if (expectedTag=="select" && accessible.get_accRole(child) is not 0x2E /* ROLE_SYSTEM_COMBOBOX */)
            return false;
        accessible.accLocation(out int left,out int top,out int width,out int height,child);
        if (width<=0 || height<=0 || new Rect(left,top,width,height)!=expected) return false;
        var iid=typeof(IAccessible2_2).GUID;
        if (services.QueryService(typeof(Accessibility.IAccessible).GUID,iid,out var node)!=0 ||
            node==null || node.Attribute("tag",out var tag)!=0 || tag is not string name ||
            !string.Equals(name,expectedTag,StringComparison.OrdinalIgnoreCase) ||
            node.WindowHandle(out renderer)!=0 || renderer==0) return false;
        if (expectedTag!="a") return true;
        // Absent metadata cannot rule out a download or a script. Only
        // disqualify here; the user must still confirm each navigation.
        bool AbsentOr(string key,string allowed)
        {
            int hr=node.Attribute(key,out var value);
            return hr==1 || hr==0 && value is string text &&
                (text.Length==0 || text.Equals(allowed,StringComparison.OrdinalIgnoreCase));
        }
        return node.Attribute("download",out _)==1 && node.Attribute("haspopup",out _)==1 &&
            AbsentOr("link-target","_self") && AbsentOr("xml-roles","link");
    }
}
