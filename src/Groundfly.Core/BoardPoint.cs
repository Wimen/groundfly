using System.Text.RegularExpressions;

namespace Groundfly.Core;

// Board notation is a semantic request. It cannot name a screen pixel.
// The host independently checks the page, visible grid and exact move.
public readonly partial record struct BoardPoint(int Column, int Row)
{
    public string Cell => $"{(char)('A'+Column)}{Row+1}";
    public string Label => $"棋盘 {Cell}";

    public static BoardPoint? Parse(string? text)
    {
        if (text == null || text.Length is < 2 or > 14) return null;
        var match = Address().Match(text);
        if (!match.Success) return null;
        return new(char.ToUpperInvariant(match.Groups[1].Value[0])-'A',
            int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)-1);
    }

    public static DesktopCommand? Local(string? line)
    {
        if (!DesktopCommand.Literal(line,48)) return null;
        var action = Move().Match(line!.Trim());
        if (!action.Success || Parse(action.Groups[1].Value) is not { } point) return null;
        return new(DesktopAction.Click, point.Label);
    }

    public int Index => 15*Row+Column;

    public bool Empty(IntersectionGrid grid) => grid.Size == 15 && grid.Cells.Length == 225 &&
        (uint)Column < 15 && (uint)Row < 15 && grid.Cells[Index] == '.';

    public char? Expected(IntersectionGrid grid)
    {
        if (!Empty(grid)) return null;
        int black = 0, white = 0;
        foreach (char value in grid.Cells)
        {
            if (value == 'B') black++;
            else if (value == 'W') white++;
            else if (value != '.') return null;
        }
        return black == white ? 'B' : black == white+1 ? 'W' : null;
    }

    public bool Verified(IntersectionGrid before, IntersectionGrid after)
    {
        if (Expected(before) is not { } color || before with { Cells = after.Cells } != after ||
            after.Cells.Length != before.Cells.Length || after.Cells[Index] != color) return false;
        for (int i=0; i<before.Cells.Length; i++)
            if (i != Index && before.Cells[i] != after.Cells[i]) return false;
        return true;
    }

    [GeneratedRegex(@"\A(?:(?:五子棋|棋盘) *)?([a-oA-O]) *(1[0-5]|[1-9])\z")]
    private static partial Regex Address();
    [GeneratedRegex(@"\A(?:请你?|麻烦你?)? *(?:帮我)? *(?:在棋盘上?|五子棋)? *(?:落子(?:在|到)?|下(?:一[子颗])?(?:在|到)|走) *((?:棋盘 *)?[a-oA-O] *(?:1[0-5]|[1-9]))[。！!]?\z")]
    private static partial Regex Move();
}
