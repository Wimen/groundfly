using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// Only for a game invitation on a user-opened board. The browser owns
// navigation and mode selection. Only a *selected*, visible local two-player
// option can enable this path. Page prose cannot grant mouse input.
internal static class ExistingBoard
{
    internal static bool Local(string? value) => value?.Trim().ToLowerInvariant() is
        "双人对弈" or "双人对战" or "双人模式" or "本地双人" or "本机双人" or "双人游戏" or
        "雙人對弈" or "雙人對戰" or "雙人模式" or "local multiplayer" or "two players" or
        "2 players" or "local two players" or "pass and play";

    static bool Selected(AutomationElement doc,CancellationToken ct)
    {
        var choices=doc.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ComboBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.RadioButton))));
        if (choices.Count is 0 or >32) return false;
        int found=0;
        foreach (AutomationElement choice in choices)
        {
            ct.ThrowIfCancellationRequested();
            var bounds=choice.Current.BoundingRectangle;
            if (bounds.IsEmpty || !doc.Current.BoundingRectangle.Contains(bounds)) continue;
            if (choice.Current.ControlType==ControlType.RadioButton)
            {
                if (Local(choice.Current.Name) && choice.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var item)
                    && ((SelectionItemPattern)item).Current.IsSelected) found++;
            }
            else if (Local(choice.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) as string) ||
                choice.TryGetCurrentPattern(SelectionPattern.Pattern,out var selected) &&
                ((SelectionPattern)selected).Current.GetSelection() is [var option] && Local(option.Current.Name))
                found++;
        }
        return found==1;
    }

    internal static string? Result(string? label) => label?.Trim().TrimEnd('！','!','。').ToLowerInvariant() switch
    {
        "白棋胜利" or "白棋获胜" or "白方获胜" or "白棋胜" or "白方胜" or "white wins" => "白方获胜！",
        "黑棋胜利" or "黑棋获胜" or "黑方获胜" or "黑棋胜" or "黑方胜" or "black wins" => "黑方获胜！",
        "平局" or "draw" => "平局！",
        _=>null
    };

    static string? VisibleResult(AutomationElement doc,CancellationToken ct)
    {
        var cache=new CacheRequest { TreeScope=TreeScope.Element, AutomationElementMode=AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        var area=doc.Current.BoundingRectangle;
        string? result=null;
        using (cache.Activate())
        {
            var labels=doc.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.IsOffscreenProperty,false),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text)));
            if (labels.Count>256) throw new BoardException("页面内容过多，请只显示对局。");
            foreach (AutomationElement label in labels)
            {
                ct.ThrowIfCancellationRequested();
                if (Result(label.Cached.Name) is not { } side || label.Cached.BoundingRectangle.IsEmpty ||
                    !area.Contains(label.Cached.BoundingRectangle)) continue;
                if (result!=null && result!=side) throw new BoardException("页面有多条对局结果。");
                result=side;
            }
        }
        return result;
    }

    internal static (BrowserControls.Settings Page,BoardPage? Board) Observe(DesktopTarget target,
        CancellationToken ct,bool bound,WindowFrame? observed=null)
    {
        var (scope,id,viewport,doc)=BoardPage.DocumentFor(target,ct,existing:true);
        if (!Selected(doc,ct)) throw new BoardException("请先选择本机双人模式。");
        // A result can cover the grid. Accept it only after observing this
        // exact document with an intact board earlier in the same game.
        var result=VisibleResult(doc,ct);
        if (result!=null && !bound) throw new BoardException("请开始新对局后再邀请我。");
        BoardPage? board=null;
        string turn="";
        if (result==null)
        {
            board=BoardPage.FromPixels(target,scope,id,viewport,doc,ct,observed) with { Existing=true };
            var cells=board.Grid.Cells;
            // Detect rejects impossible counts. This is a consistency check,
            // never an instruction to wait or a recommendation of a move.
            turn=cells.Count(c=>c=='B')==cells.Count(c=>c=='W') ? "黑方回合" : "白方回合";
        }
        if (scope!=ControlScope.Read(target) || doc.Current.BoundingRectangle!=viewport ||
            !doc.Current.IsEnabled || doc.Current.IsOffscreen) throw new BoardException("棋盘所在页面已变化。");
        var page=new BrowserControls.Settings("本机双人","15×15",false,turn,result,id,viewport,scope) { Existing=true };
        return (page,board);
    }
}
