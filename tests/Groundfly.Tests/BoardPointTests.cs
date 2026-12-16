using System.Text.Json;
using Groundfly.Core;

internal static class BoardPointTests
{
    internal static void Run(Action<bool,string> check)
    {
        var center = new BoardPoint(7,7);
        check(BoardPoint.Parse("棋盘 H8") == center && BoardPoint.Parse("h 8") == center &&
            BoardPoint.Parse("O15")?.Index == 224 && BoardPoint.Parse("A1")?.Index == 0,
            "15 by 15 board notation runs from A1 to O15, with H8 in the center");
        check(new[]{"P8","A0","H08","H 16","H8\n","H-8","H8,I8","棋谱 H8", "保存 H8","500,500"}
            .All(s => BoardPoint.Parse(s) == null), "Unknown or compound board targets are rejected");
        check(new[]{"落子 H8", "请帮我下在 h8。", "在棋盘上落子到H 8", "走 H8"}
            .All(x => BoardPoint.Local(x) == new DesktopCommand(DesktopAction.Click, "棋盘 H8")),
            "Local move requests identify a named intersection, never pixel coordinates");
        check(new[]{"H8","落子H8 不对", "不要落子H8","输入落子H8","落子H8再下I9","落子I9?","走O16","指一下H8"}
            .All(x => BoardPoint.Local(x) == null),"A question or correction cannot be taken as a complete board move");
        foreach (var (place, cell) in new[]
        {
            ("左上角", "A1"), ("上边中点", "H1"), ("右上角", "O1"),
            ("左边的中点", "A8"), ("正中央", "H8"), ("右侧正中间", "O8"),
            ("左下角", "A15"), ("下边缘中点", "H15"), ("右下角", "O15")
        })
        {
            var mark = InstantCommand.Parse($"请用箭头标出棋盘的{place}，旁边写上候选位置");
            check(mark?.Requested == new DesktopCommand(DesktopAction.Point, $"棋盘 {cell}", Shape: MarkerShape.Arrow, Note: "候选位置") &&
                BoardPoint.Local($"在棋盘{place}落子") == new DesktopCommand(DesktopAction.Click, $"棋盘 {cell}") &&
                BoardPoint.Local($"落子到棋盘{place}") == new DesktopCommand(DesktopAction.Click, $"棋盘 {cell}"),
                $"The same board landmark resolves to {cell} for arrows and explicit moves");
        }
        check(InstantCommand.Parse("指一下棋盘正中央，旁边写上改到这里")?.Requested is
            { Action: DesktopAction.Point, Value: "棋盘 H8", Shape: MarkerShape.Arrow, Note: "改到这里" },
            "a note may say here after naming a board intersection");
        check(InstantCommand.Parse("指一下这里，旁边写上候选位置") == null &&
            InstantCommand.Parse("指一下棋盘正中央，旁边写上这里并点击确定") == null &&
            InstantCommand.Parse("指一下棋盘正中央，旁边写上这里是密码") == null,
            "ambiguous targets, additional actions and sensitive notes remain rejected");
        check(new[] { "中心点", "正中", "中央", "正中心", "正中间", "中间的交叉点" }.All(where =>
                InstantCommand.Parse($"用箭头标注五子棋盘{where}")?.Requested is
                    { Action: DesktopAction.Point, Value: "棋盘 H8", Shape: MarkerShape.Arrow }) &&
            InstantCommand.Parse("请在棋盘右下角画一个圈")?.Requested is
                { Action: DesktopAction.Point, Value: "棋盘 O15", Shape: MarkerShape.Circle } &&
            InstantCommand.Parse("框出棋盘上边的中点")?.Requested is
                { Action: DesktopAction.Point, Value: "棋盘 H1", Shape: MarkerShape.Box } &&
            InstantCommand.Parse("在棋盘中央画个箭头")?.Requested is
                { Action: DesktopAction.Point, Value: "棋盘 H8", Shape: MarkerShape.Arrow },
            "Board guidance is read-only and preserves the requested shape");
        check(new[] { "棋盘左上", "棋盘右下方", "棋盘左上角附近", "棋盘左边", "棋盘中", "棋盘中心偏左",
                "棋盘中央上方一格", "棋盘中间或右下角", "棋盘中间然后落子", "棋盘中间，算了" }
            .All(where => InstantCommand.Parse("指一下" + where) == null &&
                BoardPoint.Local("在" + where + "落子") == null && BoardPoint.Parse(where) == null),
            "A region, relative offset or extra clause cannot select an intersection");
        check(new[] { "正中央", "右下角", "画面左上角", "窗口中间", "页面中心", "图片上边中点" }
            .All(where => BoardPoint.Local("在" + where + "落子") == null &&
                BoardPoint.Parse(InstantCommand.Parse("圈出" + where)?.Requested.Value) == null),
            "A generic label or screen position is not a board address");
        check(new[] { "棋盘正中央", "指一下棋盘右上角", "圈出棋盘右下角", "点击棋盘正中央", "在正中央落子",
                "棋盘左边落子", "别在棋盘左上角落子", "在棋盘左上角落子吗", "落子到棋盘左上角？",
                "在棋盘中央落两颗黑子", "在棋盘中央落一颗红子", "在棋盘正中央落一颗黑白子",
                "落子到棋盘左上角再落子到棋盘右下角", "落子到棋盘左下角，不对", "落子到棋盘中央\n",
                "落子到棋盘中\u202e央", "输入在棋盘右上角落子", "把棋盘中央的黑子挪到棋盘右上角" }
            .All(words => BoardPoint.Local(words) == null),
            "Only an explicit, single, affirmative board move is actionable");
        check(BoardPoint.Parse("棋盘正中央") == null && BoardPoint.Parse("H8 黑子") == null &&
            BoardPoint.Parse("棋盘 A1 红子") == null && BoardPoint.Parse("棋盘 H8 黑子 白子") == null &&
            InstantCommand.Parse("圈出第二个棋盘左上角") == null && InstantCommand.Parse("指一下弹窗里的棋盘中央") == null,
            "Natural-language anchors cannot widen click parsing or inherit a popup or ordinal");

        var blank = new IntersectionGrid(15,12,16,432,436,new string('.',225));
        var next = blank with { Cells = blank.Cells.Insert(112,"B").Remove(113,1) };
        var white = new BoardPoint(8,7);
        var second = next with { Cells = next.Cells.Insert(113,"W").Remove(114,1) };
        check(center.Expected(blank) == 'B' && center.Verified(blank,next) && white.Verified(next,second),
            "A single new stone of the expected color verifies an actual change");
        check(!center.Empty(next) && center.Expected(next)==null && !center.Verified(blank,blank) &&
            !center.Verified(blank,second) && !center.Verified(blank,next with { Right=431 }) &&
            !center.Verified(blank,next with { Cells=next.Cells.Replace('B','W') }) &&
            new BoardPoint(15,0).Expected(blank) == null, "Wrong color, stale geometry, duplicate and unrelated moves fail readback");

        static BoardPoint? Move(string words) => BoardPoint.Parse(BoardPoint.Local(words)?.Value);
        var black = Move("在五子棋盘右下角落一颗黑子");
        var light = Move("麻烦帮我在棋盘右下角下一枚白色棋子。");
        check(black is { Cell: "O15", Color: 'B', MoveLabel: "O15 黑子" } b && BoardPoint.Parse(b.Label) == b &&
            light is { Cell: "O15", Color: 'W', MoveLabel: "O15 白子" } w && BoardPoint.Parse(w.Label) == w &&
            Move("落一枚黑子到棋盘右下角") == black && Move("下白子在棋盘右下角") == light,
            "A requested color survives preview normalization and dispatch parsing");
        var blackCorner = blank with { Cells = blank.Cells[..^1] + "B" };
        var whiteCorner = next with { Cells = next.Cells[..^1] + "W" };
        check(black?.Expected(blank) == 'B' && black?.Verified(blank, blackCorner) == true &&
            light?.Expected(next) == 'W' && light?.Verified(next, whiteCorner) == true &&
            light?.Expected(blank) == null && black?.Expected(next) == null &&
            light?.Verified(blank, blackCorner) == false && black?.Verified(next, whiteCorner) == false &&
            black?.Expected(blackCorner) == null && black?.Expected(blank with { Size = 13 }) == null,
            "A mismatched turn, occupied point or wrong size cannot satisfy a colored move");

        static string Instructions(bool guide) => JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true, guideOnly: guide))
            .GetProperty("instructions").GetString()!;
        var rule = Instructions(false).Split('\n').Single(s => s.Contains("15×15"));
        check(Instructions(true).Contains(rule) && rule.Contains("A 至 O") && rule.Contains("1 至 15") &&
            rule.Contains("arrow") && !Enumerable.Range(0, 225).Any(i => rule.Contains(new BoardPoint(i%15, i/15).Cell)),
            "Guide and action prompts use the same grid axes without giving away a particular move");
        const string arrow = """{"steps":[{"action":"point","shape":"arrow","value":"棋盘 E13"}]}""";
        const string play = """{"steps":[{"action":"click","value":"棋盘 E13 白子"}]}""";
        check(DesktopPlan.DecodeForSession(arrow,true) is { IsGuide: true, Steps: [{ Shape: MarkerShape.Arrow, Point: null }] } &&
            DesktopPlan.DecodeForSession(play,true) == null &&
            BoardPoint.Parse(DesktopPlan.DecodeForSession(play,false)?.Steps[0].Value) is { Cell: "E13", Color: 'W' },
            "Board tools need no pixel pair and guide-only mode cannot place a stone");
    }
}
