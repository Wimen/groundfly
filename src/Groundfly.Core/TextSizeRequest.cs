using System.Globalization;
using System.Text.RegularExpressions;

namespace Groundfly.Core;

// A document font, page zoom, pointer size and display scaling are distinct
// settings. Only an explicit system text request opens this Windows page.
public static partial class TextSizeRequest
{
    const string Subject=@"(?:windows(?:的)?(?:系统)?|系统)(?:的)?(?:文字|字体|字号|文本)(?:大小)?";
    const string Direction=@"(?<direction>调大|放大|加大|增大|变大|调小|缩小|减小|变小)";
    const string Amount=@"(?:一?点(?:儿)?|一些|一档|一级)?";
    const string Percent=@"(?<percent>1[0-5][0-9])[%％]?";
    const string Target=@"(?:设置为|设置成|设为|设成|改成|改为|调整到|调到|调至|调回|恢复到|放大到|缩小到)";
    [GeneratedRegex(@"\A(?:请你?|麻烦你?)?(?:帮我|给我)?(?:" +
        @"(?:把|将)?" + Subject + @"(?:给我)?(?:" + Direction + Amount + "|" + Target + Percent +
        @"|(?<reset>恢复默认(?:大小)?|恢复到默认(?:大小)?|调回默认(?:大小)?))|" +
        Direction + Amount + Subject + @"|设置" + Subject + @"为" + Percent + @")[。！!]?\z",RegexOptions.CultureInvariant)]
    private static partial Regex Request();

    [GeneratedRegex(@"\Aset windows text size to " + Percent + @"\z",RegexOptions.CultureInvariant)]
    private static partial Regex SetEnglish();

    public static string? Normalize(string? value)
    {
        if (value is "larger" or "smaller") return value;
        if (value==null) return null;
        var number=value.EndsWith('%') || value.EndsWith('％') ? value[..^1] : value;
        return number.Length==3 && int.TryParse(number,NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
            n is >=100 and <=150 ? number : null;
    }

    public static DesktopCommand? Parse(string? text)
    {
        if (!DesktopCommand.Literal(text,64)) return null;
        var s=text!.Trim().ToLowerInvariant();
        if (s is "increase windows text size" or "decrease windows text size")
            return new(DesktopAction.TextSize,s[0]=='i' ? "larger" : "smaller");
        var m=Request().Match(s.Replace(" ",""));
        if (!m.Success) m=SetEnglish().Match(s);
        if (!m.Success) return null;
        var value=m.Groups["direction"].Value switch
        {
            "调大" or "放大" or "加大" or "增大" or "变大" => "larger",
            "调小" or "缩小" or "减小" or "变小" => "smaller",
            _ => m.Groups["reset"].Success ? "100" : Normalize(m.Groups["percent"].Value)
        };
        return value==null ? null : new(DesktopAction.TextSize,value);
    }
}
