using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// Bind a page separately from the host browser. A tab, frame, zoom, monitor or
// board change invalidates the previous observation, even in the same HWND.
internal sealed record BoardPage(ControlScope Scope, string DocumentId, Rect Viewport, IntersectionGrid Grid)
{
    // Only the collaboration observer can bind a board that was already
    // open. Single commands and navigation retain the original site allowlist.
    internal bool Existing { get; init; }
    const string Site = "playgomokuonline.com";
    internal const string PlayUrl = "https://" + Site + "/zh-hans/play/";
    internal static bool ApprovedLocation(string? location, bool omnibox, bool simplified=false)
    {
        if (string.IsNullOrWhiteSpace(location) || location.Length > 100 || location.Any(char.IsWhiteSpace)) return false;
        if (omnibox && location.StartsWith(Site+"/",StringComparison.OrdinalIgnoreCase)) location = "https://" + location;
        if (!Uri.TryCreate(location,UriKind.Absolute,out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            uri.Host != Site || location.Contains('\\') || location.Contains('%') || location.Contains("..")) return false;
        if (simplified) return uri.AbsolutePath is "/zh-hans/play/" or "/zh-hans/play";
        return uri.AbsolutePath.TrimEnd('/') is "/zh-hans/play" or "/zh-hant/play" or "/play";
    }

    internal static bool AddressField(AutomationElement window, AutomationElement field)
    {
        var info = field.Current;
        if (info.ControlType != ControlType.Edit || info.IsPassword || info.IsOffscreen || !info.IsEnabled ||
            info.BoundingRectangle.IsEmpty || info.ProcessId != window.Current.ProcessId) return false;
        if (info.AutomationId is not ("view_omnibox_textfield" or "addressEditBox" or "view_omnibox") &&
            info.Name is not ("地址和搜索栏" or "地址栏和搜索栏" or "地址和搜索列" or "地址和搜索框" or
                "Address and search bar" or "Search or enter web address")) return false;
        var walker = TreeWalker.RawViewWalker;
        var parent = field;
        for (int depth=0;depth<24;depth++)
        {
            parent = walker.GetParent(parent);
            if (parent == null || parent.Current.ControlType == ControlType.Document) return false;
            if (Automation.Compare(parent,window)) return true;
        }
        return false;
    }

    static string? AddressIdentity(AutomationElement window, AutomationElement document, Rect viewport,
        CancellationToken ct, bool simplified, bool existing)
    {
        static string? Value(AutomationElement element)
        {
            try { return element.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string; }
            catch (Exception ex) when (ex is InvalidOperationException or COMException) { return null; }
        }
        string? Check(string? address, bool omnibox)
        {
            if (!existing) return ApprovedLocation(address,omnibox,simplified) ? "" : null;
            // Bind a user-opened page without sending its address to the
            // model or retaining any query parameters in the observation.
            if (address is not { Length:>0 and <=4096 } || address.Contains('\\') ||
                address.Any(char.IsWhiteSpace)) return null;
            if (omnibox && !address.Contains("://",StringComparison.Ordinal)) address="https://"+address;
            if (!Uri.TryCreate(address,UriKind.Absolute,out var url) || url.Scheme!="https" ||
                url.UserInfo!="" || url.Host==Site || !url.IsDefaultPort) return null;
            return "."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(url.AbsoluteUri)));
        }
        // Only a document URL or the browser's own address control can establish
        // origin. A matching page title, link, text field or tab name cannot.
        var url = Value(document);
        if (!string.IsNullOrEmpty(url)) return Check(url,false);
        var fields = window.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        if (fields.Count > 64) return null;
        foreach (AutomationElement field in fields)
        {
            ct.ThrowIfCancellationRequested();
            var info = field.Current;
            if (!info.HasKeyboardFocus && info.BoundingRectangle.Bottom <= viewport.Top + 1 && AddressField(window,field))
                return Check(Value(field),true);
        }
        return null;
    }

    internal static (ControlScope Scope, string Id, Rect Viewport, AutomationElement Document) DocumentFor(
        DesktopTarget target, CancellationToken ct, bool simplified=false, bool existing=false)
    {
        ct.ThrowIfCancellationRequested();
        var scope = ControlScope.Read(target);
        if (!BrowserWindow.IsBrowser(target,true) || !InputSurface.Available(target.Handle))
            throw new BoardException("请在 Edge 或 Chrome 中打开五子棋网页。");
        ChromiumAccessibility.Prepare(target,scope,ct);
        var root = AutomationElement.FromHandle(target.Handle);
        if (root.Current.ProcessId != target.Pid) throw new BoardException("浏览器已变化，请重新指示。");
        var documents = root.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        var visible = documents.Cast<AutomationElement>().Where(e =>
        {
            var bounds = e.Current.BoundingRectangle;
            return !bounds.IsEmpty && bounds.Width >= 220 && bounds.Height >= 220 && scope.Client.IntersectsWith(bounds);
        }).Take(2).ToArray();
        if (visible.Length != 1)
            throw new BoardException("请在浏览器中只显示一个完整的棋盘页面。");
        var document = visible[0];
        var viewport = document.Current.BoundingRectangle;
        if (AddressIdentity(root,document,viewport,ct,simplified,existing) is not { } address)
            throw new BoardException(existing ? "请在原来的网页上完整显示棋盘。" :
                "无法核对棋盘网址，请打开 playgomokuonline.com 的对局页面。");
        var id = string.Join(',',document.GetRuntimeId());
        if (id.Length == 0) throw new BoardException("无法核对当前标签页。");
        ct.ThrowIfCancellationRequested();
        return (scope,id+address,viewport,document);
    }

    internal static BoardPage Read(DesktopTarget target, CancellationToken ct, bool match = false,
        WindowFrame? observed=null)
    {
        var (scope,id,viewport,document) = DocumentFor(target,ct);
        if (match)
        {
            var current = BrowserControls.ReadOptions(document,ct);
            if (current.Mode != "与朋友对战" || current.Size != "15×15" || current.Renju)
                throw new BoardException("请使用 15×15 的「与朋友对战」棋盘，关闭禁手规则。");
        }
        var page=FromPixels(target,scope,id,viewport,document,ct,observed);
        if (match) _ = VisibleTurn(document);
        return page;
    }

    internal static BoardPage FromPixels(DesktopTarget target,ControlScope scope,string id,Rect viewport,
        AutomationElement document,CancellationToken ct,WindowFrame? observed)
    {
        var pixels = observed==null ? ReadGrid(target,scope,ct) :
            observed.Matches(scope) && observed.Grid!=null ? observed.Grid :
            throw new BoardException("请完整显示一张 15×15 木色棋盘。");
        var area = new Rect(scope.Client.Left + pixels.Left,scope.Client.Top + pixels.Top,
            pixels.Right - pixels.Left,pixels.Bottom - pixels.Top);
        if (!viewport.Contains(area) || !document.Current.IsEnabled ||
            document.Current.IsOffscreen || document.Current.BoundingRectangle != viewport)
            throw new BoardException("请将完整棋盘滚动到浏览器可见区域。");
        return new(scope,id,viewport,pixels);
    }

    static AutomationElement? Visible(AutomationElement doc, string label) =>
        doc.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty,label),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));

    // Read the site's own prompt. Counting colored stones cannot tell us
    // whether a turn is in progress, finished or interrupted by a dialog.
    internal static string VisibleTurn(AutomationElement doc)
    {
        bool black = Visible(doc,"黑方回合") != null;
        bool white = Visible(doc,"白方回合") != null;
        if (black == white) throw new BoardException("没能核对当前回合，请显示完整棋盘和回合提示。");
        return black ? "黑方回合" : "白方回合";
    }

    internal static string? VisibleResult(AutomationElement doc)
    {
        var button = Visible(doc,"再玩一局");
        if (button == null) return null;
        // The winner is repeated in the sidebar. Only accept a result above
        // the replay control in the centered modal, never the sidebar alone.
        var bounds = button.Current.BoundingRectangle;
        var viewport = doc.Current.BoundingRectangle;
        double center = viewport.Left + viewport.Width / 2;
        if (bounds.IsEmpty || !viewport.Contains(bounds) || center < bounds.Left || center > bounds.Right)
            throw new BoardException("未能核对棋局结果窗口。");
        foreach (string label in new[] { "黑方获胜！","白方获胜！","平局！","平局" })
        {
            var matches = doc.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty,label));
            foreach (AutomationElement text in matches)
            {
                var rect = text.Current.BoundingRectangle;
                if (!text.Current.IsOffscreen && !rect.IsEmpty && viewport.Contains(rect) &&
                    rect.Left <= center && rect.Right >= center && rect.Top < bounds.Top &&
                    bounds.Top - rect.Bottom <= bounds.Height * 2) return label;
            }
        }
        throw new BoardException("网页已显示结束窗口，暂时无法核对结果。");
    }

    // A verified modal ends the game even after a resignation. Claim the
    // exact last cell only if the website's log agrees with the old board.
    internal (char Winner,BoardPoint? Move)? Result(DesktopTarget target, CancellationToken ct, bool history=true)
    {
        var (scope,id,viewport,doc) = DocumentFor(target,ct);
        if (scope!=Scope || id!=DocumentId || viewport!=Viewport)
            throw new BoardException("已离开原来的棋盘，对局结束。");
        char side = VisibleResult(doc) switch { "黑方获胜！" => 'B', "白方获胜！" => 'W', _ => '.' };
        if (side=='.') return null;
        if (!history) return (side,null);
        ct.ThrowIfCancellationRequested();
        var cache=new CacheRequest { TreeScope=TreeScope.Element, AutomationElementMode=AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        using (cache.Activate())
        {
            var fields=doc.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
            if (fields.Count>1200) return (side,null);
            var text=string.Join(" ",fields.Cast<AutomationElement>().Select(e=>e.Cached.Name));
            return (side,BoardHistory.ClosingMove(Grid,text,side));
        }
    }


    internal static IntersectionGrid ReadGrid(DesktopTarget target, ControlScope scope, CancellationToken ct)
    {
        var grid = WindowFrame.ReadPixels(target, (data,w,h) =>
            w != scope.Client.Width || h != scope.Client.Height ? null : IntersectionGrid.Detect(data,w,h,w*4,ct));
        if (grid == null || scope != ControlScope.Read(target))
            throw new BoardException("请完整显示一张 15×15 木色棋盘。");
        return grid;
    }

    internal Point Position(BoardPoint cell)
    {
        var (x,y) = Grid.Center(cell.Column,cell.Row);
        return new(Scope.Client.Left+x,Scope.Client.Top+y);
    }

    // Stones are invisible to UI Automation. The verified grid already
    // describes their bounds so no second browser tree walk is needed.
    internal Rect[] Stones()
    {
        var occupied = new List<Rect>();
        double radius = (Grid.Right - Grid.Left) / 28d;
        for (int i=0; i<Grid.Cells.Length; i++)
        {
            if (Grid.Cells[i] == '.') continue;
            var center = Position(new BoardPoint(i%15, i/15));
            occupied.Add(new Rect(center.X-radius,center.Y-radius,2*radius,2*radius));
        }
        return occupied.ToArray();
    }

    internal DesktopMatch Locate(BoardPoint cell, DesktopCommand command)
    {
        var mark = command.Action == DesktopAction.Point;
        if (!mark && (command.Action != DesktopAction.Click || !cell.Empty(Grid)))
            throw new BoardException($"{cell.Cell} 已有棋子，请换一个空位。");
        if (!mark && cell.Expected(Grid) == null)
        {
            var next = new BoardPoint(cell.Column,cell.Row).Expected(Grid);
            if (next != null)
                throw new BoardException(next == 'B' ? "现在轮到黑方，未落子。" : "现在轮到白方，未落子。");
            throw new BoardException("暂时无法核对双方的手数。");
        }
        var center = Position(cell);
        var radius = Math.Clamp((Grid.Right - Grid.Left) / 14d * .24, 4, 16);
        var bounds = new Rect(center.X-radius,center.Y-radius,2*radius,2*radius);
        return new(command with { Value = cell.Label, Point = null, Shape = mark ? command.Shape : MarkerShape.Circle },
            Scope.Frame,bounds,[],mark ? Mechanism.Highlight : Mechanism.BoardMove) { Scope=Scope, Board=this };
    }
}

internal sealed class BoardException(string message) : InvalidOperationException(message);
