namespace Groundfly.Core;

// The only possible early action is pointing. Partial speech can change or
// be negated. It cannot produce an executable desktop command or coordinates.
public static class SpeechCue
{
    // A complete utterance may veto a pending action. Never interpret the
    // name of a button, dictated text or a partial caption as a stop.
    internal static bool Withdraw(string? final)
    {
        if (!DesktopCommand.Literal(final, 32)) return false;
        var line = final!.Trim().TrimEnd('。','！','!','.').TrimEnd().ToLowerInvariant();
        if (line.StartsWith('请')) line = line[1..].TrimStart();
        return line is "停" or "停下" or "停一下" or "先停一下" or "停止" or "停止操作" or
            "暂停" or "先暂停" or "等一下" or "先等一下" or "取消" or "取消操作" or
            "stop" or "please stop" or "cancel" or "pause" or "hold on";
    }

    // Some recognizers finalize a clause just after a Mandarin correction
    // marker. Veto the incomplete command. Never join text across turns or
    // interpret a dictated word, control label or provisional caption as a veto.
    internal static bool IncompleteCorrection(string? final)
    {
        if (!DesktopCommand.Literal(final,256)) return false;
        var line = final!.Trim().TrimEnd('。','！','!','.', '，',',','…').TrimEnd();
        int split = line.LastIndexOfAny(['，',',','。','！','!','、']);
        if (split <= 0 || line[(split+1)..].Trim() is not ("改成" or "改为" or "换成" or "换为")) return false;
        var command = line[..split].Trim();
        var first = command.Split(['，',',','。','！','!','、'],2)[0].Trim();
        var action = InstantCommand.Parse(first)?.Requested ?? DesktopCommand.Parse(first);
        return action?.Action is DesktopAction.Click or DesktopAction.Check or DesktopAction.Uncheck or
            DesktopAction.Switch or DesktopAction.OpenApp or DesktopAction.Scroll or DesktopAction.Key;
    }

    static string Compact(string text) => string.Concat(text.Where(c =>
        !char.IsWhiteSpace(c) && "“”「」『』‘’'\"".IndexOf(c) < 0));

    // Exact visible labels only. A pause between a field and its verb is
    // common in dictated Mandarin. Match an earlier noun phrase even when
    // the verb has not arrived yet, but never point at a dictated value.
    static string? Visible(string clause, IReadOnlyList<string>? labels)
    {
        if (labels is not { Count: > 0 }) return null;
        var text = Compact(clause);
        foreach (var prefix in new[] { "请", "帮我", "麻烦", "先", "把", "将", "在", "给", "点击", "勾选", "打开", "找到", "请点", "这里的" })
            if (text.StartsWith(prefix,StringComparison.Ordinal)) text = text[prefix.Length..];
        if (text.StartsWith("输入",StringComparison.Ordinal) || text.StartsWith("填写",StringComparison.Ordinal)) return null;
        var matches = labels.Where(s => DesktopCommand.Literal(s,64)).Select(s => (name:s, key:Compact(s)))
            .Where(s => s.key.Length >= 2 && text.StartsWith(s.key,StringComparison.OrdinalIgnoreCase) &&
                (text.Length == s.key.Length || "，。？！、,.:：!?里的中处框栏填输改移挪项选设文位按点打勾然并再是为写录请要".Contains(text[s.key.Length])))
            .OrderByDescending(s => s.key.Length).ToArray();
        if (matches.Length == 0 || matches.Length > 1 && matches[0].key.Length == matches[1].key.Length)
            return null;
        return matches[0].name;
    }

    public static DesktopCommand? Point(string text, IReadOnlyList<string>? visibleNames = null)
    {
        if (!DesktopCommand.Literal(text, 256)) return null;
        var clause = text.Trim();
        var compact = Compact(clause);
        if (new[] { "不要", "不用", "别", "算了", "不对", "取消", "等等", "停止", "先停", "先不", "不是", "撤销", "打住" }
            .Any(compact.Contains)) return null;
        if (Visible(clause,visibleNames) is { } known) return new(DesktopAction.Point,known);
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
        // A visible label can itself contain a verb (e.g. "Move to
        // tomorrow"). Prefer an explicit command over splitting its name.
        if (DesktopCommand.Parse(clause) is { Action: DesktopAction.Point or
            DesktopAction.Click or DesktopAction.Check } named)
        {
            shape = named.Shape;
            label = named.Value;
        }
        else if (clause.StartsWith("输入", StringComparison.Ordinal) ||
            clause.StartsWith("填写", StringComparison.Ordinal)) return null;
        else
        {
            foreach (var verb in new[] { "输入", "填写", "填入", "改成", "改为", "移到", "挪到", "改到" })
            {
                var index = clause.IndexOf(verb, StringComparison.Ordinal);
                if (index <= 0) continue;
                label = clause[..index].TrimEnd(' ', '里', '中');
                break;
            }
        }
        if (label == null) return null;
        label = label.Trim(' ', '“', '”', '「', '」', '"');
        return label.Length is > 0 and <= 64 ? new(DesktopAction.Point, label, Shape: shape) : null;
    }
}
