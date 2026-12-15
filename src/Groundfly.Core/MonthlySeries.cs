using System.Globalization;
using System.Text.RegularExpressions;

namespace Groundfly.Core;

// A command can update one of the six sample counts. Neither addresses nor
// formulas from the model are ever accepted as Excel input.
public sealed record MonthlySeries
{
    public static readonly MonthlySeries Sample = new();
    public int January { get; private init; } = 118;
    public int February { get; private init; } = 193;
    public int March { get; private init; } = 151;
    public int April { get; private init; } = 226;
    public int May { get; private init; } = 252;
    public int June { get; private init; } = 322;
    private MonthlySeries() { }
    public int[] Values => [January, February, March, April, May, June];
    public int Total => January + February + March + April + May + June;
    public int this[int month] => month switch
    {
        1 => January, 2 => February, 3 => March, 4 => April, 5 => May, 6 => June,
        _ => throw new ArgumentOutOfRangeException(nameof(month))
    };

    public MonthlySeries With(MonthEdit edit)
    {
        if (!edit.Valid || edit.Count is not int count) throw new ArgumentException(nameof(edit));
        return edit.Month switch
        {
            1 => this with { January = count }, 2 => this with { February = count },
            3 => this with { March = count }, 4 => this with { April = count },
            5 => this with { May = count }, 6 => this with { June = count },
            _ => throw new ArgumentOutOfRangeException(nameof(edit))
        };
    }
}

public sealed record MonthEdit(int Month, int? Count)
{
    public bool Valid => Month is >= 1 and <= 6 && Count is null or >= 0 and <= 9999;
    public string Cell => Valid ? $"C{Month + 4}" : throw new InvalidOperationException();

    const string Field = @"(?:(?<month>[1-6一二三四五六])月(?:份)?(?:的)?(?:新增用户|人数|数值|数据)?|[Cc](?<row>10|[5-9]))";
    static readonly Regex Edit = new(@"\A(?:请)?(?:帮我)?(?:把|将)?" + Field +
        @"(?:改成|改为|设为|改到|调整为|=)(?<value>0|[1-9][0-9]{0,3})人?[。！!]?\z", RegexOptions.CultureInvariant);
    static readonly Regex Locate = new(@"\A(?:请)?(?:指出|圈出|标出|找到)" + Field + @"[。？?]?\z", RegexOptions.CultureInvariant);

    internal static Goal? Parse(string text)
    {
        // Disallow spaces inside numeric tokens, including pasted lists.
        if (Regex.IsMatch(text, @"[0-9]\s+[0-9]")) return null;
        text = text.Replace(" ", "").Replace("　", "");
        var match = Edit.Match(text);
        var editing = match.Success;
        if (!editing) match = Locate.Match(text);
        if (!match.Success) return null;
        var month = match.Groups["month"].Value;
        var index = month.Length == 0 ? int.Parse(match.Groups["row"].Value, CultureInfo.InvariantCulture) - 4 :
            month[0] is >= '1' and <= '6' ? month[0] - '0' : "一二三四五六".IndexOf(month[0]) + 1;
        int? count = editing ? int.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture) : null;
        return new(editing ? Mode.Apply : Mode.Point, [], new(index, count));
    }
}
