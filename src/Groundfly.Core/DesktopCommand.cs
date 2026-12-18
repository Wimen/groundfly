using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Groundfly.Core;

public enum DesktopAction
{
    Point, Click, Fill, Scroll, Key, Explain, Check, Uncheck, Switch,
    Append, NewLine, ReplaceLast, Annotation, ScreenNote, OpenApp, Collaborate, TextSize,
    WebSearch, OpenResult, OpenLink, ChooseOption
}
public enum MarkerShape { Box, Circle, Arrow }
public readonly record struct ImagePoint(int X, int Y);

public sealed record DesktopCommand(DesktopAction Action, string Value, string? Target = null, ImagePoint? Point = null,
    MarkerShape Shape = MarkerShape.Box, string? Note = null)
{
    public int? MarkNumber { get; init; }
    public string? Replacement { get; init; }
    public bool ValidDrawing => Target == null && Point == null && Shape == MarkerShape.Box && Note == null &&
        (Action == DesktopAction.ScreenNote && MarkNumber == null && Replacement == null && Literal(Value, 80) ||
         Action == DesktopAction.Annotation && MarkNumber is null or >= 1 and <= DesktopPlan.Limit &&
            (Value == "text" ? Literal(Replacement, 80) : Replacement == null && MarkStyle.Valid(Value)));
    public bool DrawsOnly => Action is DesktopAction.Annotation or DesktopAction.ScreenNote;
    public bool ChangesForeground => Action is DesktopAction.Switch or DesktopAction.OpenApp;
    public bool ContinuesText => Action is DesktopAction.Append or DesktopAction.NewLine or DesktopAction.ReplaceLast;
    public bool WritesText => Action == DesktopAction.Fill || ContinuesText;

    public string Label => Action switch
    {
        DesktopAction.TextSize => "调整 Windows 文字大小",
        DesktopAction.Collaborate => "持续协作 · " + Value,
        DesktopAction.Point => (Shape switch { MarkerShape.Circle => "圈出 ", MarkerShape.Arrow => "指向 ", _ => "指出 " }) + Value,
        DesktopAction.Click => "点击 " + Value,
        DesktopAction.Switch => "切换到 " + Value,
        DesktopAction.WebSearch => "搜索「" + Value + "」",
        DesktopAction.OpenResult => Target == null ? "打开搜索结果" : "打开「" + Target + "」",
        DesktopAction.OpenLink => Target == null ? "打开网页链接" : "打开「" + Target + "」",
        DesktopAction.ChooseOption => Target == null ? "选择网页选项" : "选择「" + Target + "」",
        DesktopAction.OpenApp => Value switch
        {
            "edge" => "打开 Edge", "chrome" => "打开 Chrome", "firefox" => "打开 Firefox",
            "default" => "打开浏览器", _ => "打开 " + Value
        },
        DesktopAction.Check => "勾选 " + Value,
        DesktopAction.Uncheck => "取消勾选 " + Value,
        DesktopAction.Fill => (Target == null ? "输入 " : $"在「{Target}」输入 ") + Value,
        DesktopAction.Append => "追加 " + Value,
        DesktopAction.NewLine => "另起一行 " + Value,
        DesktopAction.ReplaceLast => "上一句改成 " + Value,
        DesktopAction.Scroll => Value == "up" ? "向上滚动" : "向下滚动",
        DesktopAction.Key => "按键 " + Value,
        _ => Value
    };

    // Local syntax is literal. A key name must match this closed list exactly.
    public static bool AllowedKey(string value) =>
        value is "tab" or "shift+tab" or "pageup" or "pagedown" or "home" or "end"
            or "left" or "right" or "up" or "down" or "ctrl+f" or "ctrl+z" or "ctrl+b" or "ctrl+i";

    public static bool Literal(string? text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > limit) return false;
        // A supplementary format character occupies two UTF-16 code units.
        // Reject malformed pairs and inspect the actual Unicode scalar.
        var rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest,out var scalar,out int consumed) != OperationStatus.Done ||
                Rune.GetUnicodeCategory(scalar) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return false;
            rest = rest[consumed..];
        }
        return true;
    }

    public static DesktopCommand? Parse(string line)
    {
        if (!Literal(line, 256)) return null;
        var text = line.Trim();
        if (text is "向上滚动" or "上翻" or "scroll up") return new(DesktopAction.Scroll, "up");
        if (text is "向下滚动" or "下翻" or "scroll down") return new(DesktopAction.Scroll, "down");
        foreach (var (word, shape) in new[] { ("圈出", MarkerShape.Circle), ("指向", MarkerShape.Arrow),
            ("circle ", MarkerShape.Circle), ("arrow ", MarkerShape.Arrow) })
        {
            if (!text.StartsWith(word, StringComparison.OrdinalIgnoreCase)) continue;
            var label = text[word.Length..].Trim();
            return label.Length is > 0 and <= 80 ? new(DesktopAction.Point, label, Shape: shape) : null;
        }
        foreach (var (verb, action) in new[]
        {
            ("指出", DesktopAction.Point), ("点击", DesktopAction.Click), ("输入", DesktopAction.Fill),
            ("在末尾追加", DesktopAction.Append), ("追加", DesktopAction.Append),
            ("另起一行", DesktopAction.NewLine), ("换行输入", DesktopAction.NewLine),
            ("把刚才那句改成", DesktopAction.ReplaceLast),
            ("把上一句改成", DesktopAction.ReplaceLast), ("上一句改成", DesktopAction.ReplaceLast),
            ("append ", DesktopAction.Append), ("new line ", DesktopAction.NewLine), ("replace last ", DesktopAction.ReplaceLast),
            ("勾选", DesktopAction.Check), ("取消勾选", DesktopAction.Uncheck),
            ("check ", DesktopAction.Check), ("uncheck ", DesktopAction.Uncheck),
            ("point ", DesktopAction.Point), ("click ", DesktopAction.Click), ("type ", DesktopAction.Fill),
            ("按键 ", DesktopAction.Key), ("key ", DesktopAction.Key)
        })
        {
            if (!text.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) continue;
            var literal = text[verb.Length..].Trim();
            if (action == DesktopAction.Key)
                return AllowedKey(literal.ToLowerInvariant()) ? new(action, literal.ToLowerInvariant()) : null;
            if (literal.Length == 0 || (action is not (DesktopAction.Fill or DesktopAction.Append or DesktopAction.NewLine or DesktopAction.ReplaceLast) && literal.Length > 80)) return null;
            return new(action, literal);
        }
        return null;
    }
}

public sealed record DesktopPlan(IReadOnlyList<DesktopCommand> Steps)
{
    public const int Limit = 5;

    public bool ReadOnly => Steps.All(s => s.DrawsOnly || s.Action is DesktopAction.Point or DesktopAction.Explain);
    public bool IsGuide => ReadOnly && Steps.Any(s => s.Action == DesktopAction.Point);

    public static DesktopPlan? DecodeForSession(string json, bool guideOnly)
    {
        var plan = Decode(json);
        return guideOnly && plan?.ReadOnly != true ? null : plan;
    }

    public static bool GuideRequest(string text) => text.TrimStart().StartsWith("指引", StringComparison.Ordinal) ||
        text.TrimStart().StartsWith("guide ", StringComparison.OrdinalIgnoreCase);

    // A reserved local grammar. Invalid or incomplete guides stay local too.
    // Every clause is a target plus an optional short caption, never an action.
    public static DesktopPlan? ParseGuide(string line)
    {
        if (!DesktopCommand.Literal(line, 800) || !GuideRequest(line)) return null;
        var s = line.TrimStart();
        var items = s[(s.StartsWith("指引", StringComparison.Ordinal) ? 2 : 6)..].Split(['；', ';']);
        if (items.Length > Limit) return null;
        var points = new List<DesktopCommand>();
        foreach (var item in items)
        {
            var parts = item.Split(['：', ':'], 2, StringSplitOptions.TrimEntries);
            if (!DesktopCommand.Literal(parts[0], 88) ||
                (parts.Length == 2 && !DesktopCommand.Literal(parts[1], 36))) return null;
            var point = DesktopCommand.Parse(parts[0]) ?? DesktopCommand.Parse("指出 " + parts[0]);
            if (point?.Action != DesktopAction.Point ||
                points.Any(x => x.Value.Equals(point.Value, StringComparison.OrdinalIgnoreCase))) return null;
            points.Add(point with { Note = parts.ElementAtOrDefault(1) });
        }
        return new(points.ToArray());
    }

    public static DesktopPlan? Decode(string json)
    {
        if (json.Length > 4096) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array ||
                steps.GetArrayLength() is < 1 or > Limit) return null;
            var parsed = new List<DesktopCommand>();
            foreach (var step in steps.EnumerateArray())
            {
                if (DecodeStep(step) is not { } command) return null;
                parsed.Add(command);
            }
            // A foreground change consumes the action. Further steps require
            // an observation made after the new window has actually activated.
            // A continuation refers to the last verified text, never a
            // speculative step in the same plan or a different editor.
            if (parsed.Count > 1 && parsed.Any(c => c.ChangesForeground || c.DrawsOnly || c.ContinuesText ||
                c.Action is DesktopAction.Collaborate or DesktopAction.TextSize)) return null;
            return new DesktopPlan(parsed.ToArray());
        }
        catch (JsonException) { return null; }
    }

    internal static DesktopCommand? DecodeStep(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        string? action = null, value = null, target = null, note = null;
        int? x = null, y = null, mark = null;
        string? replacement = null;
        MarkerShape? shape = null;
        var seen = new HashSet<string>();
        foreach (var pair in obj.EnumerateObject())
        {
            if (!seen.Add(pair.Name)) return null;
            var element = pair.Value;
            if (pair.Name == "mark")
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int number) ||
                    number is < 1 or > Limit) return null;
                mark = number;
                continue;
            }
            if (pair.Name is "x" or "y")
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int coordinate) ||
                    coordinate is < 0 or > 1000) return null;
                if (pair.Name == "x") x = coordinate;
                else y = coordinate;
                continue;
            }
            if (element.ValueKind != JsonValueKind.String) return null;
            string? literal;
            try { literal = element.GetString(); }
            catch (InvalidOperationException) { return null; } // An unpaired JSON Unicode escape.
            switch (pair.Name)
            {
                case "action": action = literal; break;
                case "value": value = literal; break;
                case "shape" when literal is "box" or "arrow" or "circle":
                    shape = literal switch { "circle" => MarkerShape.Circle, "arrow" => MarkerShape.Arrow, _ => MarkerShape.Box };
                    break;
                case "note" when DesktopCommand.Literal(literal, 36): note = literal!.Trim(); break;
                case "target" when DesktopCommand.Literal(literal, 80): target = literal!.Trim(); break;
                case "text" when DesktopCommand.Literal(literal, 80): replacement = literal!.Trim(); break;
                default: return null;
            }
        }
        if ((x == null) != (y == null) || !DesktopCommand.Literal(value, 256)) return null;
        ImagePoint? point = x is int px && y is int py ? new ImagePoint(px, py) : null;
        var v = value!.Trim();
        if ((shape != null || note != null) && action != "point") return null;
        if (target != null && action != "type") return null;
        if ((replacement != null || mark != null) && action != "annotation") return null;
        // Some Omni replies attach a valid coordinate pair to every step.
        // Discard that metadata on named editors and checkboxes. It must never
        // select a write target, or substitute for a missing UI Automation label.
        if (point != null && action is not ("point" or "click" or "check" or "uncheck") &&
            !(action == "type" && target != null)) return null;
        return action switch
        {
            "text_size" when TextSizeRequest.Normalize(v) is { } size => new(DesktopAction.TextSize,size),
            "collaborate" => new(DesktopAction.Collaborate, v),
            "screen_note" when v.Length <= 80 => new(DesktopAction.ScreenNote, v),
            "annotation" when (v == "text" ? replacement != null : replacement == null && MarkStyle.Valid(v)) =>
                new(DesktopAction.Annotation, v) { MarkNumber = mark, Replacement = replacement },
            "point" when v.Length <= 80 => new(DesktopAction.Point, v, Point: point, Shape: shape ?? MarkerShape.Box, Note: note),
            "switch" when InstantCommand.WindowName(v) => new(DesktopAction.Switch, v),
            "open_app" when InstantCommand.ApplicationName(v) is { } app => new(DesktopAction.OpenApp, app),
            "click" when v.Length <= 80 => new(DesktopAction.Click, v, Point: point),
            "check" when v.Length <= 80 => new(DesktopAction.Check, v),
            "uncheck" when v.Length <= 80 => new(DesktopAction.Uncheck, v),
            "type" => new(DesktopAction.Fill, value, target),
            "append" => new(DesktopAction.Append, value),
            "new_line" => new(DesktopAction.NewLine, value),
            "replace_last" => new(DesktopAction.ReplaceLast, value),
            "scroll" when v is "up" or "down" => new(DesktopAction.Scroll, v),
            "key" when DesktopCommand.AllowedKey(v.ToLowerInvariant()) => new(DesktopAction.Key, v.ToLowerInvariant()),
            "explain" => new(DesktopAction.Explain, v),
            _ => null
        };
    }
}
