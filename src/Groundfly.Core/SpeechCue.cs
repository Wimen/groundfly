namespace Groundfly.Core;

// The only possible early action is pointing. Partial speech can change or
// be negated. It cannot produce an executable desktop command or coordinates.
public static class SpeechCue
{
    public static DesktopCommand? Point(string text)
    {
        if (!DesktopCommand.Literal(text, 256)) return null;
        var clause = text.Trim();
        if (new[] { "不要", "不用", "别", "算了", "不对", "取消", "等等", "停止", "先停" }
            .Any(clause.Contains)) return null;
        var split = clause.IndexOfAny(['，', '。', '、', '！', '？', ',', '.', '!', '?']);
        if (split > 0) clause = clause[..split];
        foreach (var word in new[] { "然后", "并且", "再把", "接着" })
        {
            var index = clause.IndexOf(word, StringComparison.Ordinal);
            if (index > 0) clause = clause[..index];
        }
        foreach (var word in new[] { "请", "帮我", "先", "把", "将", "在" })
            if (clause.StartsWith(word, StringComparison.Ordinal)) clause = clause[word.Length..].Trim();
        var shape = MarkerShape.Box;
        string? label = null;
        foreach (var verb in new[] { "输入", "填写", "填入", "改成", "改为", "移到", "挪到", "改到" })
        {
            var index = clause.IndexOf(verb, StringComparison.Ordinal);
            if (index <= 0) continue;
            label = clause[..index].TrimEnd(' ', '里', '中');
            break;
        }
        if (label == null && DesktopCommand.Parse(clause) is { Action: DesktopAction.Point or
            DesktopAction.Click or DesktopAction.Check } named)
        {
            shape = named.Shape;
            label = named.Value;
        }
        if (label == null) return null;
        label = label.Trim(' ', '“', '”', '「', '」', '"');
        return label.Length is > 0 and <= 64 ? new(DesktopAction.Point, label, Shape: shape) : null;
    }
}
