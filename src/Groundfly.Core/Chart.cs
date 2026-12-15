using System.Text.RegularExpressions;

namespace Groundfly.Core;

public enum Target { Line, Bar, Right, Bottom, Blue, Orange }
public enum Mode { Point, Apply }
public sealed record Goal(Mode Mode, IReadOnlyList<Target> Targets, MonthEdit? Edit = null);
public sealed record Chart(Target Kind = Target.Line, Target Legend = Target.Bottom, Target Color = Target.Blue)
{
    public MonthlySeries Series { get; init; } = MonthlySeries.Sample;
    public Chart With(MonthEdit edit) => this with { Series = Series.With(edit) };
    public Chart With(Target target) => target switch
    {
        Target.Line or Target.Bar => this with { Kind = target },
        Target.Bottom or Target.Right => this with { Legend = target },
        Target.Blue or Target.Orange => this with { Color = target },
        _ => throw new ArgumentOutOfRangeException(nameof(target))
    };
}

public static class Commands
{
    public static string Label(this Target t) => t switch
    {
        Target.Bar => "柱状图", Target.Line => "折线图",
        Target.Bottom => "底部", Target.Right => "右侧",
        Target.Blue => "蓝色", Target.Orange => "橙色",
        _ => throw new ArgumentOutOfRangeException(nameof(t))
    };

    // A small, closed vocabulary. Unknown words, negation and conflicting values fail closed.
    static readonly Dictionary<string, Target> Words = new()
    {
        ["柱状图"] = Target.Bar, ["柱形图"] = Target.Bar, ["折线图"] = Target.Line,
        ["右侧"] = Target.Right, ["右边"] = Target.Right, ["右面"] = Target.Right,
        ["底部"] = Target.Bottom, ["下方"] = Target.Bottom, ["下面"] = Target.Bottom,
        ["蓝色"] = Target.Blue, ["橙色"] = Target.Orange
    };
    static readonly Regex Tokens = new(string.Join("|", Words.Keys), RegexOptions.CultureInvariant);
    static readonly Regex Filler = new(@"等等|等一下|还是|保持|保留|不变|请|帮我|把|将|这个|图表|图例|颜色|改成|改为|换成|换为|切换到|设为|设置为|放在|放到|移到|挪到|放|到|在|一下|并且|并|再|然后|同时|和|吧|了|呢|的|[\s、,，。.!！?？]", RegexOptions.CultureInvariant);
    static readonly Regex Point = new("在哪里|在哪|哪里|指出|指一下|指给我看|圈出|标出|找到|找一下");

    public static Goal? Parse(string text)
    {
        if (text.Length > 120) return null;
        if (MonthEdit.Parse(text.Trim()) is { } data) return data;
        if (text.Trim().TrimEnd('？', '?', '。') is "在哪里改图表类型" or "图表类型在哪里" or "怎么改图表类型")
            return new(Mode.Point, [Target.Line, Target.Bar]);
        text = Regex.Replace(text, "(折线图|柱状图|柱形图)(?=改成|换成|改为|换为)", "图表");
        var matches = Tokens.Matches(text);
        var rest = Tokens.Replace(text, "");
        var mode = Point.IsMatch(rest) || text.Contains('？') || text.Contains('?') ? Mode.Point : Mode.Apply;
        if (Filler.Replace(Point.Replace(rest, ""), "").Length != 0) return null;
        var targets = matches.Select(m => Words[m.Value]).Distinct().ToArray();
        if (targets.Length == 0 || targets.GroupBy(t => (int)t / 2).Any(g => g.Count() > 1))
            return null;
        return new(mode, targets);
    }
}
