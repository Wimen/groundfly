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
    }
}
