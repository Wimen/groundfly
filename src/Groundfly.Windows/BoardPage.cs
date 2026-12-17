using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// Bind a page separately from the host browser. A tab, frame, zoom, monitor or
// board change invalidates the previous observation, even in the same HWND.
internal sealed record BoardPage(ControlScope Scope, string DocumentId, Rect Viewport, IntersectionGrid Grid)
{
    const string Site = "playgomokuonline.com";
    internal static bool ApprovedLocation(string? location, bool omnibox)
    {
        if (string.IsNullOrWhiteSpace(location) || location.Length > 100 || location.Any(char.IsWhiteSpace)) return false;
        if (omnibox && location.StartsWith(Site+"/",StringComparison.OrdinalIgnoreCase)) location = "https://" + location;
        if (!Uri.TryCreate(location,UriKind.Absolute,out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            uri.Host != Site || location.Contains('\\') || location.Contains('%') || location.Contains("..")) return false;
        return uri.AbsolutePath.TrimEnd('/') is "/zh-hans/play" or "/zh-hant/play" or "/play";
    }

    static bool HasVerifiedAddress(AutomationElement window, AutomationElement document, Rect viewport, CancellationToken ct)
    {
        static string? Value(AutomationElement element)
        {
            try { return element.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string; }
            catch (Exception ex) when (ex is InvalidOperationException or COMException) { return null; }
        }
        // Only a document URL or the browser's own address control can establish
        // origin. A matching page title, link, text field or tab name cannot.
        var url = Value(document);
        if (!string.IsNullOrEmpty(url)) return ApprovedLocation(url,false);
        var fields = window.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        if (fields.Count > 64) return false;
        foreach (AutomationElement field in fields)
        {
            ct.ThrowIfCancellationRequested();
            var info = field.Current;
            if (info.IsPassword || info.IsOffscreen || !info.IsEnabled || info.HasKeyboardFocus ||
                info.BoundingRectangle.IsEmpty || info.BoundingRectangle.Bottom > viewport.Top + 1) continue;
            if (info.AutomationId is not ("view_omnibox_textfield" or "addressEditBox" or "view_omnibox") &&
                info.Name is not ("地址和搜索栏" or "地址栏和搜索栏" or "地址和搜索列" or "Address and search bar" or "Search or enter web address"))
                continue;
            var parent = field;
            var walker = TreeWalker.RawViewWalker;
            for (int depth=0;depth<24;depth++)
            {
                parent = walker.GetParent(parent);
                if (parent == null || parent.Current.ControlType == ControlType.Document) break;
                if (Automation.Compare(parent,window)) return ApprovedLocation(Value(field),true);
            }
        }
        return false;
    }

    static (ControlScope Scope, string Id, Rect Viewport, AutomationElement Document) DocumentFor(
        DesktopTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scope = ControlScope.Read(target);
        if (!BrowserWindow.IsBrowser(target,true) || !InputSurface.Available(target.Handle))
            throw new BoardException("请在 Edge 或 Chrome 中打开五子棋网页。");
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
        if (!HasVerifiedAddress(root,document,viewport,ct))
            throw new BoardException("无法核对棋盘网址，请打开 playgomokuonline.com 的对局页面。");
        var id = string.Join(',',document.GetRuntimeId());
        if (id.Length == 0) throw new BoardException("无法核对当前标签页。");
        ct.ThrowIfCancellationRequested();
        return (scope,id,viewport,document);
    }

    internal static BoardPage Read(DesktopTarget target, CancellationToken ct, bool match = false)
    {
        var (scope,id,viewport,document) = DocumentFor(target,ct);
        if (match) CheckLocalMode(document,ct);
        var pixels = ReadGrid(target,scope,ct);
        var area = new Rect(scope.Client.Left + pixels.Left,scope.Client.Top + pixels.Top,
            pixels.Right - pixels.Left,pixels.Bottom - pixels.Top);
        if (!viewport.Contains(area) || !document.Current.IsEnabled ||
            document.Current.IsOffscreen || document.Current.BoundingRectangle != viewport)
            throw new BoardException("请将完整棋盘滚动到浏览器可见区域。");
        if (match)
        {
            string turn = pixels.Cells.Count(c=>c=='B')==pixels.Cells.Count(c=>c=='W') ? "黑方回合" : "白方回合";
            if (!VisibleText(document,turn)) throw new BoardException("没能核对当前回合，请显示完整棋盘和回合提示。");
        }
        return new(scope,id,viewport,pixels);
    }

    static bool VisibleText(AutomationElement doc, string label) =>
        doc.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty,label),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false))) != null;

    // The ordinary one-stone adapter can guide several locales. Match play
    // additionally needs the selected local mode and an independent turn
    // label. Never infer these from text elsewhere on the page.
    static void CheckLocalMode(AutomationElement doc, CancellationToken ct)
    {
        bool local = false;
        foreach (AutomationElement combo in doc.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ComboBox)))
        {
            ct.ThrowIfCancellationRequested();
            if (combo.Current.IsOffscreen || !combo.Current.IsEnabled) continue;
            if (combo.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is "与朋友对战" ||
                combo.TryGetCurrentPattern(SelectionPattern.Pattern,out var p) &&
                ((SelectionPattern)p).Current.GetSelection() is [var selected] && selected.Current.Name=="与朋友对战")
                local = true;
        }
        if (!local) throw new BoardException("请在简体中文棋盘选「与朋友对战」，让设置和棋盘都可见。");
        bool standard=false;
        foreach (AutomationElement box in doc.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox)))
        {
            if (!box.Current.Name.Contains("禁手",StringComparison.Ordinal)) continue;
            if (box.GetCurrentPropertyValue(TogglePattern.ToggleStateProperty,true) is not ToggleState.Off)
                throw new BoardException("请关闭禁手规则，使用普通五子棋。");
            standard=true;
        }
        if (!standard) throw new BoardException("无法核对棋盘规则，请检查「禁手规则」选项。");
    }

    // A verified modal ends the game even after a resignation. Claim the
    // exact last cell only if the website's log agrees with the old board.
    internal (char Winner,BoardPoint? Move)? Result(DesktopTarget target, CancellationToken ct, bool history=true)
    {
        var (scope,id,viewport,doc) = DocumentFor(target,ct);
        if (scope!=Scope || id!=DocumentId || viewport!=Viewport)
            throw new BoardException("已离开原来的棋盘，对局结束。");
        if (!VisibleText(doc,"再玩一局")) return null;
        char side=VisibleText(doc,"黑方获胜！") ? 'B' : VisibleText(doc,"白方获胜！") ? 'W' : '.';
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
            return (side,GomokuMatch.ClosingMove(Grid,text,side));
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
