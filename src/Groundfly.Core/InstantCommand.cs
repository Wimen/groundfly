using System.Text.RegularExpressions;

namespace Groundfly.Core;

public enum AdjacentPoint { Above, Below }

// A candidate for local lookup, never permission to dispatch. An adjacent
// request has no label until the host revalidates the previous read-only mark.
public sealed record InstantIntent(DesktopCommand Requested, bool RequiresBrowser = false,
    bool RepeatScroll = false, int? Ordinal = null, bool PopupOnly = false, AdjacentPoint? Adjacent = null);

// Parse a single complete request. Partial speech belongs to SpeechCue.
// A miss leaves the ordinary command and model paths unchanged.
public static partial class InstantCommand
{
    public static InstantIntent? Parse(string? text)
    {
        if (!DesktopCommand.Literal(text,128)) return null;
        var phrase = text!.Trim();
        if (phrase[^1] is '。' or '！' or '!' or '.') phrase = phrase[..^1].TrimEnd();
        if (phrase.EndsWith("，谢谢",StringComparison.Ordinal) || phrase.EndsWith(",谢谢",StringComparison.Ordinal))
            phrase = phrase[..^3].TrimEnd();
        phrase = Polite().Replace(phrase,"",1);
        if (phrase is "在本页查找" or "在本页查找一下" or "在当前页查找" or "在此页查找")
            return new(new(DesktopAction.Key,"ctrl+f"),RequiresBrowser:true);

        var open = OpenApp().Match(phrase);
        if (open.Success && ApplicationName(open.Groups["app"].Value.Trim()) is { } name)
            return new(new(DesktopAction.OpenApp, name));

        var activate = Activate().Match(phrase);
        if (activate.Success)
        {
            var app = activate.Groups[1].Value.Trim();
            return WindowName(app) ? new(new(DesktopAction.Switch, app)) : null;
        }

        var scroll = Scroll().Match(phrase);
        if (scroll.Success)
        {
            bool again = phrase[0] == '再';
            if (!again && scroll.Groups["little"].Success) return null;
            return new(new(DesktopAction.Scroll,scroll.Groups["direction"].Value == "上" ? "up" : "down"),
                RepeatScroll:again);
        }

        var adjacent = Adjacent().Match(phrase);
        if (adjacent.Success)
            return new(new(DesktopAction.Point,string.Empty),
                Adjacent:adjacent.Groups["direction"].Value == "上" ? AdjacentPoint.Above : AdjacentPoint.Below);

        // “标注” after a leading arrow describes its target, not a note.
        const string arrow = "用箭头标注";
        if (phrase.StartsWith(arrow, StringComparison.Ordinal) && BoardPoint.Qualified(phrase[arrow.Length..].TrimStart()))
            phrase = "指一下" + phrase[arrow.Length..];
        if (phrase.StartsWith('在') && BoardPoint.Qualified(phrase[1..]))
            phrase = "给" + phrase[1..];
        string? note = null;
        var caption = Caption().Match(phrase);
        if (caption.Success)
        {
            note = caption.Groups["note"].Value.Trim();
            if (!SafeLabel(note,36, note:true)) return null;
            phrase = phrase[..caption.Index].TrimEnd();
        }

        bool popup = StripPopup(ref phrase);
        var point = Point().Match(phrase);
        if (!point.Success) return null;
        var label = point.Groups["label"].Value.Trim();
        if (StripPopup(ref label))
        {
            if (popup) return null;
            popup = true;
        }
        int? ordinal = null;
        if (label.StartsWith('第'))
        {
            var end = label.IndexOf('个');
            if (end < 2 || Number(label[1..end].Trim()) is not int number) return null;
            ordinal = number;
            label = label[(end+1)..].TrimStart();
        }
        if (label.StartsWith('第') || !SafeLabel(label,64)) return null;
        if (BoardPoint.Qualified(label))
        {
            if (popup || ordinal != null || (BoardPoint.Landmark(label) ?? BoardPoint.Parse(label)) is not { } cell)
                return null;
            label = cell.Label;
        }
        var shape = point.Groups["arrow"].Success ? MarkerShape.Arrow :
            point.Groups["circle"].Success ? MarkerShape.Circle : MarkerShape.Box;
        return new(new(DesktopAction.Point,label,Shape:shape,Note:note),Ordinal:ordinal,PopupOnly:popup);
    }

    // Keep rejected launch arguments in the local command bar. A failed
    // lookup must not turn a path or an address into a cloud prompt.
    public static bool AppRequest(string text) => DesktopCommand.Literal(text,800) &&
        OpenApp().IsMatch(Polite().Replace(text.Trim(),"",1));

    // A complete, safe application name can be the first clause of a
    // longer request. Do not infer the task from any words in the remainder.
    // Reuse the launch grammar, retaining the local rejection of paths,
    // web addresses, command arguments and shells before sharing anything.
    public static bool UnsupportedLaunch(string text)
    {
        if (!AppRequest(text) || Parse(text)?.Requested.Action==DesktopAction.OpenApp) return false;
        if (!DesktopCommand.Literal(text,256) || SpeechCue.IncompleteCorrection(text)) return true;
        var phrase=Polite().Replace(text.Trim(),"",1).Replace(". ","。",StringComparison.Ordinal);
        int start=OpenApp().Match(phrase).Groups["app"].Index;
        int split=phrase.IndexOfAny(['，',',','。'],start);
        if (split<0 || Parse(phrase[..split])?.Requested.Action!=DesktopAction.OpenApp) return true;
        var rest=phrase[(split+1)..].Trim().TrimEnd('。','！','!','.');
        if (rest.Length==0 || !char.IsLetterOrDigit(rest[0]) || rest[^1] is '，' or ',' or '、' || rest.Any(c=>
            !char.IsLetterOrDigit(c) && c is not (' ' or '，' or ',' or '。' or '、' or '“' or '”' or '「' or '」')))
            return true;
        // Conjunctions are fine outside an app name. Avoid losing word
        // boundaries when a shell name touches Han text.
        static bool Unsafe(string clause) =>
            AppConflict().Matches(clause).Any(hit=>!hit.Groups["join"].Success);
        return Unsafe(rest) || Unsafe(new string(rest.Select(c=>char.IsAscii(c) ? c : ' ').ToArray()));
    }

    // Only an app label can reach the Windows catalog. Browser names also
    // have fixed aliases independent of the language of the Start menu.
    internal static string? ApplicationName(string app)
    {
        if (app.Length > 64 || app.Contains(" -") || AppConflict().IsMatch(app)) return null;
        // ASR may insert spaces around a Latin browser name or append
        // “浏览器”. Keep the exact Start-menu label for all other apps.
        var browser = app.ToLowerInvariant();
        if (browser.Length > 3 && browser.EndsWith("浏览器",StringComparison.Ordinal))
            browser = browser[..^3].TrimEnd();
        else if (browser.EndsWith(" browser",StringComparison.Ordinal))
            browser = browser[..^8].TrimEnd();
        return browser switch
        {
            "浏览器" or "默认" when app.EndsWith("浏览器",StringComparison.Ordinal) => "default",
            "browser" or "default" => "default",
            "web" or "default web" when app.EndsWith(" browser",StringComparison.OrdinalIgnoreCase) => "default",
            "微软" when app.EndsWith("浏览器",StringComparison.Ordinal) => "edge",
            "edge" or "msedge" or "microsoft edge" or "微软edge" or "微软 edge" => "edge",
            "谷歌" when app.EndsWith("浏览器",StringComparison.Ordinal) => "chrome",
            "chrome" or "google chrome" or "谷歌chrome" or "谷歌 chrome" => "chrome",
            "firefox" or "mozilla firefox" or "火狐" => "firefox",
            _ => SafeLabel(app,64) ? app : null
        };
    }

    [GeneratedRegex(@"打开|启动|切换|切到|网页|网址|访问|命令|脚本|终端|控制台|注册表|(?:可以)?[吗呢吧嘛]$|\b(?:(?<join>and|then)|cmd|terminal|powershell|pwsh|regedit|wscript|cscript|bash|wsl)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppConflict();

    [GeneratedRegex(@"\A(?:(?:(?:从|在)桌面(?:上)?[，,]? *(?:帮我|给我)? *)?(?:(?:(?:打开|启动)(?:一下|一?个)?|开(?:一下|一?个)) *(?:桌面上?的)?(?<app>.+?)|(?:把|将) *(?:桌面上?的)?(?<app>.+?) *(?:打开|启动))吧?|(?:please +)?(?:open|start|launch) +(?:(?:the|my|a) +)?(?<app>.+?)(?: +from +(?:the +)?desktop)?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenApp();

    internal static bool WindowName(string app)
    {
        // A filename may be part of an existing window caption. Accept one
        // ordinary extension. Paths, URLs and command lines cannot match.
        if (app.Length > 64 || app.Contains('.') && !WindowExtension().IsMatch(app)) return false;
        return SafeLabel(app.Replace('.',' '),64) &&
            !app.Contains("打开",StringComparison.Ordinal) && !app.Contains("启动",StringComparison.Ordinal) &&
            !app.Contains("切换",StringComparison.Ordinal) && !app.Contains("切到",StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\A[^.]+\.(?:exe|txt|md|pdf|docx?|xlsx?|pptx?|csv)(?: - [^.]+)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowExtension();

    [GeneratedRegex(@"\A(?:切换到|切到|切回到?|switch to ) *(.+)\z",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Activate();

    static bool StripPopup(ref string text)
    {
        var match = Popup().Match(text);
        if (!match.Success) return false;
        text = text[match.Length..].TrimStart();
        return true;
    }

    // Both spoken numbers and ASR digits are one based. Malformed ordinals
    // must never fall through to an unqualified control of the same name.
    static int? Number(string s)
    {
        if (s.Length is < 1 or > 3) return null;
        if (s.Length <= 2 && s[0] != '0' && s.All(char.IsAsciiDigit)) return int.Parse(s);
        static int Digit(char c) => "零一二三四五六七八九".IndexOf(c);
        if (s.Length == 1) return s[0] == '十' ? 10 : Digit(s[0]) > 0 ? Digit(s[0]) : null;
        if (s[0] == '十') return s.Length == 2 && Digit(s[1]) > 0 ? 10 + Digit(s[1]) : null;
        if (s[1] != '十' || Digit(s[0]) < 2 || s.Length == 3 && Digit(s[2]) <= 0) return null;
        return 10 * Digit(s[0]) + (s.Length == 3 ? Digit(s[2]) : 0);
    }

    static bool SafeLabel(string text,int limit,bool note=false)
    {
        if (text.Length > limit || !Label().IsMatch(text)) return false;
        // Screen notes are visible to bystanders. Reject likely secrets,
        // dictated codes and extra clauses, including spaced-out spellings.
        var compact = text.Replace(" ","").Replace("-","").Replace("_","").ToLowerInvariant();
        // A note can say “改到这里” once the user has named a target.
        // “这里” alone still cannot identify a control or a window.
        if (!note && (compact.Contains("这里") || compact.Contains("那个") || compact.Contains("这个"))) return false;
        return !text.StartsWith("sk-",StringComparison.OrdinalIgnoreCase) &&
            !Conflicting().IsMatch(compact) && !Sensitive().IsMatch(compact);
    }

    [GeneratedRegex(@"\A(?:(?:请你?|麻烦你?|劳驾)[，,]? *)?(?:帮我|帮忙|给我)? *")]
    private static partial Regex Polite();

    [GeneratedRegex(@"\A再?(?:[往向](?<direction>[上下])(?:翻(?:一页|1页|页|一下)?|滚动(?:一页|1页|一下)?|(?:翻|滚动)?(?<little>一点点?))|(?<direction>[上下])翻(?:一页|1页)?)\z")]
    private static partial Regex Scroll();

    [GeneratedRegex(@"\A(?:换成|换到|改成)(?<direction>[上下])(?:面|方)那一?个\z")]
    private static partial Regex Adjacent();

    [GeneratedRegex(@"\A在?(?:弹窗|弹出窗口|弹层|对话框)(?:[里中内]的?|的)")]
    private static partial Regex Popup();

    [GeneratedRegex(@"(?:[，,] *|并)?(?:在?旁边 *)?(?:写上|标注[为上]?|注明|加(?:上|个)?注释)[：:]? *(?<note>.*)\z")]
    private static partial Regex Caption();

    [GeneratedRegex(@"\A(?:(?:(?<circle>圈出|圈一下)|(?<arrow>指一下|指向|(?:用|画一?个?)箭头(?:指向|指出|标出|标一下|标记))|指出|框出|框一下|标出)(?<label>.+)|[给把](?<label>.+?)(?:(?<arrow>[画加]一?个?箭头)|(?<circle>圈起来|圈出来|画一?个?圈)|框起来|框出来|画一?个?框))\z")]
    private static partial Regex Point();

    [GeneratedRegex(@"\A[\u3400-\u9fffA-Za-z0-9][\u3400-\u9fffA-Za-z0-9 _-]*\z")]
    private static partial Regex Label();

    [GeneratedRegex("不|别|取消|算了|等等|停止|先停|打住|撤销|换成|改成|改为|还是|然后|再|接着|并|同时|或者|以及|和|" +
        "点击|点一下|按下|按键|按回车|勾选|输入|填入|写入|滚动|[往向][上下]翻|查找|圈出|指向|指一下|框出|箭头|写上|标注|注明|删除|复制|粘贴|" +
        "弹窗|弹层|对话框|第.{1,3}个")]
    private static partial Regex Conflicting();

    [GeneratedRegex("密码|密钥|私钥|口令|令牌|验证码|动态码|安全码|身份证|银行卡|信用卡|账号|帐号|账户|手机|电话|邮箱|住址|" +
        "password|passcode|secret|token|apikey|bearer|otp|cvv|pin码|[0-9零一二三四五六七八九〇]{4}|[a-z0-9]{20}")]
    private static partial Regex Sensitive();
}
