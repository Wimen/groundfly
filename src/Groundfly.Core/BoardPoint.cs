using System.Text.RegularExpressions;

namespace Groundfly.Core;

// Board notation is a semantic request. It cannot name a screen pixel.
// The host independently checks the page, visible grid and exact move.
public readonly partial record struct BoardPoint(int Column, int Row)
{
    const int Size = IntersectionGrid.Lines;
    public char? Color { get; private init; }
    public string Cell => $"{(char)('A'+Column)}{Row+1}";
    // The host reparses this label immediately before dispatch. A requested
    // color must survive that round trip, not just the first preview.
    public string MoveLabel => Cell + (Color switch { 'B' => " 黑子", 'W' => " 白子", _ => "" });
    public string Label => $"棋盘 {MoveLabel}";
    static char? Stone(Match m) => m.Groups["color"].Value switch { "黑" => 'B', "白" => 'W', _ => null };

    public static BoardPoint? Parse(string? text)
    {
        if (text == null || text.Length is < 2 or > 14) return null;
        var match = Address().Match(text);
        if (!match.Success || Stone(match) != null && !text.StartsWith("棋盘 ", StringComparison.Ordinal)) return null;
        return new BoardPoint(char.ToUpperInvariant(match.Groups[1].Value[0])-'A',
            int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)-1) { Color = Stone(match) };
    }

    internal static bool Qualified(string text) => text.StartsWith("棋盘", StringComparison.Ordinal) ||
        text.StartsWith("五子棋盘", StringComparison.Ordinal);

    // A landmark is local language, never a generic button or a screen
    // location. Only a board-qualified, unambiguous intersection maps here.
    internal static BoardPoint? Landmark(string text)
    {
        if (!Anchor().IsMatch(text)) return null;
        int Axis(char low, char high) => text.Contains(low) ? 0 : text.Contains(high) ? Size - 1 : (Size - 1) / 2;
        return new(Axis('左', '右'), Axis('上', '下'));
    }

    public static DesktopCommand? Local(string? line)
    {
        if (!DesktopCommand.Literal(line,48)) return null;
        var phrase = line!.Trim();
        var action = Move().Match(phrase);
        if (action.Success && Parse(action.Groups[1].Value) is { } point)
            return new(DesktopAction.Click, point.Label);
        var move = NamedMove().Match(phrase);
        if (!move.Success || Landmark(move.Groups["place"].Value) is not { } cell) return null;
        return new(DesktopAction.Click, (cell with { Color = Stone(move) }).Label);
    }

    public int Index => Size*Row+Column;

    public bool Empty(IntersectionGrid grid) => grid.Size == Size && grid.Cells.Length == Size*Size &&
        (uint)Column < Size && (uint)Row < Size && grid.Cells[Index] == '.';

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
        char? next = black == white ? 'B' : black == white+1 ? 'W' : null;
        return Color == null || Color == next ? next : null;
    }

    public bool Verified(IntersectionGrid before, IntersectionGrid after)
    {
        if (Expected(before) is not { } color || before with { Cells = after.Cells } != after ||
            after.Cells.Length != before.Cells.Length || after.Cells[Index] != color) return false;
        for (int i=0; i<before.Cells.Length; i++)
            if (i != Index && before.Cells[i] != after.Cells[i]) return false;
        return true;
    }

    [GeneratedRegex(@"\A(?:(?:五子棋盘?|棋盘) *)?([a-oA-O]) *(1[0-5]|[1-9])(?: (?<color>[黑白])子)?\z")]
    private static partial Regex Address();
    [GeneratedRegex(@"\A(?:请你?|麻烦你?)? *(?:帮我)? *(?:在棋盘上?|五子棋)? *(?:落子(?:在|到)?|下(?:一[子颗])?(?:在|到)|走) *((?:棋盘 *)?[a-oA-O] *(?:1[0-5]|[1-9]))[。！!]?\z")]
    private static partial Regex Move();

    const string Middle = @"(?:正中|正?中(?:心点?|央|间|点))";
    const string Place = @"(?:五子)?棋盘 *的? *(?:[左右][上下]角|(?:[上下左右](?:边缘?|侧)的?)?" + Middle + @")(?:的?交叉?点)?";
    const string Play = @"(?:落|下)(?:一[颗枚]?)?(?:(?<color>[黑白])色?)?棋?子";
    [GeneratedRegex(@"\A" + Place + @"\z")]
    private static partial Regex Anchor();
    [GeneratedRegex(@"\A(?:请你?|麻烦你?)? *(?:帮我)? *(?:在 *(?<place>" + Place + @") *" + Play +
        "|" + Play + @"(?:在|到)? *(?<place>" + Place + @"))[。！!]?\z")]
    private static partial Regex NamedMove();
}
