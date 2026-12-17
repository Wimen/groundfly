using System.Text.RegularExpressions;

namespace Groundfly.Core;

public enum MarkColor { Default, Blue, Red, Green, Amber }

// This vocabulary changes only the assistant's last read-only drawing.
// It never carries coordinates, document text or an application gesture.
public readonly partial record struct MarkStyle(MarkColor Color = MarkColor.Default, int SizeStep = 0)
{
    internal static bool Valid(string change) =>
        change is "larger" or "smaller" or "red" or "blue" or "green" or "amber" or "reset" or "clear" ||
        AnnotationScene.Position(change) != null;

    public MarkStyle? Change(string change) => change switch
    {
        "larger" => this with { SizeStep = Math.Min(2, SizeStep + 1) },
        "smaller" => this with { SizeStep = Math.Max(-1, SizeStep - 1) },
        "red" => this with { Color = MarkColor.Red },
        "blue" => this with { Color = MarkColor.Blue },
        "green" => this with { Color = MarkColor.Green },
        "amber" => this with { Color = MarkColor.Amber },
        "reset" => new MarkStyle(),
        "clear" => null,
        _ => throw new ArgumentException("Unknown annotation change", nameof(change))
    };

    static string Polite(string text)
    {
        var phrase = text.Trim();
        if (phrase.StartsWith("please ", StringComparison.OrdinalIgnoreCase)) return phrase[7..].TrimStart();
        return phrase.StartsWith('请') ? phrase[1..].TrimStart() : phrase;
    }

    static string Body(string raw)
    {
        var body = raw.Trim();
        if (body.Length > 1 && (body[0],body[^1]) is ('“','”') or ('「','」') or ('"','"'))
            body = body[1..^1].Trim();
        return body;
    }

    [GeneratedRegex(@"^(?:screen note(?:\s+|$)|屏幕便签[：:\s]*|在(?:屏幕|桌面)上显示[：:\s]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotePrefix();

    // Incomplete note requests must stay local, just like an unfinished guide.
    public static bool NoteRequest(string text) => NotePrefix().IsMatch(Polite(text));

    public static DesktopCommand? Note(string? text)
    {
        if (!DesktopCommand.Literal(text, 110)) return null;
        var phrase = Polite(text!);
        var prefix = NotePrefix().Match(phrase);
        if (!prefix.Success) return null;
        var body = Body(phrase[prefix.Length..]);
        if (body.EndsWith('。') && body.Length >= 3 && body[^2] is '」' or '”' or '"')
            body = Body(body[..^1]);
        return DesktopCommand.Literal(body,80) ? new(DesktopAction.ScreenNote,body) : null;
    }

    [GeneratedRegex(@"^(?:把|将)?第([1-5一二三四五])(?:个|处|条)?(?:标注|标记|箭头|便签)?\s*")]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^mark\s+(?:([1-5])\s+)?([a-z_]+)(?:\s+(.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex English();

    // Match complete phrases only. An instruction about an app or document
    // must not be swallowed because it happens to contain a color or “clear”.
    public static DesktopCommand? Parse(string? text)
    {
        if (!DesktopCommand.Literal(text, 110)) return null;
        var phrase = Polite(text!);
        var english = English().Match(phrase);
        if (english.Success)
        {
            var action = english.Groups[2].Value.ToLowerInvariant();
            var parsed = new DesktopCommand(DesktopAction.Annotation,action)
            {
                MarkNumber = english.Groups[1].Success ? english.Groups[1].Value[0] - '0' : null,
                Replacement = english.Groups[3].Success ? Body(english.Groups[3].Value) : null
            };
            return parsed.ValidDrawing ? parsed : null;
        }

        if (phrase.Length != 0 && phrase[^1] is '。' or '！' or '!' or '.') phrase = phrase[..^1].TrimEnd();
        var number = Numbered().Match(phrase);
        int? index = null;
        if (number.Success)
        {
            index = "12345一二三四五".IndexOf(number.Groups[1].Value[0]) % 5 + 1;
            phrase = phrase[number.Length..];
        }
        var noun = false;
        foreach (var label in new[] { "把刚才的标注", "把这个标注", "把标注", "把箭头", "把便签", "把它", "这个标注", "标注", "箭头", "便签" })
        {
            if (!phrase.StartsWith(label, StringComparison.Ordinal)) continue;
            phrase = phrase[label.Length..].TrimStart();
            noun = true;
            break;
        }
        foreach (var prefix in new[] { "把文字改成", "文字改成", "文字改为", "的文字改成", "改成", "改为" })
        {
            if (!phrase.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var raw = phrase[prefix.Length..].Trim();
            var replacement = Body(raw);
            if ((raw.Length != replacement.Length || (noun || index != null) && prefix.Contains("文字")) &&
                DesktopCommand.Literal(replacement,80))
                return new DesktopCommand(DesktopAction.Annotation,"text") { MarkNumber=index, Replacement=replacement };
            break;
        }
        if (phrase.StartsWith('再')) phrase = phrase[1..];
        var change = phrase.ToLowerInvariant() switch
        {
            "make it bigger" or "make it larger" or "bigger" or "larger" or "放大" or "放大一点" or "放大点" or "大一点" or "大点" or "放大一些" => "larger",
            "make it smaller" or "smaller" or "缩小" or "缩小一点" or "缩小点" or "小一点" or "小点" or "缩小一些" => "smaller",
            "make it red" or "make it blue" or "make it green" or "make it amber" => phrase[8..].ToLowerInvariant(),
            "clear annotation" or "clear annotations" or "clear marks" or "clear the mark" => "clear",
            "清掉" or "清掉标注" or "清除标注" or "清除标记" or "去掉标注" or "清空标注" or "取消标注" => "clear",
            "清除" or "去掉" when noun || index != null => "clear",
            "恢复默认标注" or "重置标注" or "恢复原样" => "reset",
            _ => ChineseChange(phrase)
        };
        return change == null ? null : new DesktopCommand(DesktopAction.Annotation,change) { MarkNumber=index };
    }

    static string? ChineseChange(string phrase)
    {
        if (phrase.StartsWith("改成", StringComparison.Ordinal) || phrase.StartsWith("换成", StringComparison.Ordinal) ||
            phrase.StartsWith("改为", StringComparison.Ordinal) || phrase.StartsWith("变成", StringComparison.Ordinal))
            return phrase[2..] switch { "红色" => "red", "蓝色" => "blue", "绿色" => "green", "橙色" or "黄色" => "amber", _ => null };
        if (phrase.StartsWith("移到", StringComparison.Ordinal) || phrase.StartsWith("放到", StringComparison.Ordinal) ||
            phrase.StartsWith("挪到", StringComparison.Ordinal))
            return phrase[2..] switch
            {
                "上面" or "上方" or "顶部" => "top", "下面" or "下方" or "底部" => "bottom",
                "左边" or "左侧" => "left", "右边" or "右侧" => "right",
                "左上角" => "top_left", "右上角" => "top_right", "左下角" => "bottom_left",
                "右下角" => "bottom_right", "中间" or "正中间" or "中央" => "center",
                _ => null
            };
        return null;
    }
}
