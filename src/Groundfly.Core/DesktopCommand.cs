namespace Groundfly.Core;

public enum DesktopAction { Point, Click, Fill }

public sealed record DesktopCommand(DesktopAction Action, string Value)
{
    // A single literal target per command. No shell, hotkey or coordinate syntax.
    public static DesktopCommand? Parse(string line)
    {
        if (line.Length > 256 || line.Any(char.IsControl)) return null;
        var text = line.Trim();
        foreach (var (verb, action) in new[]
        {
            ("指出", DesktopAction.Point), ("点击", DesktopAction.Click), ("输入", DesktopAction.Fill),
            ("point ", DesktopAction.Point), ("click ", DesktopAction.Click), ("type ", DesktopAction.Fill)
        })
        {
            if (!text.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) continue;
            var literal = text[verb.Length..].Trim();
            if (literal.Length == 0 || (action != DesktopAction.Fill && literal.Length > 80)) return null;
            return new(action, literal);
        }
        return null;
    }
}
