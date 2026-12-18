using System.Text.Json;
using System.Text.RegularExpressions;

namespace Groundfly.Core;

// This capability describes the supported surface and verifies syntax.
// All roles, next steps, points and termination are proposed by the model.
public static partial class Collaboration
{
    // Local routing only. The original wording, including role and opening
    // order, travels to the same planner as any other ongoing instruction.
    [GeneratedRegex(@"\A(?:请(?:你)?|麻烦你)?(?:(?:打开(?:浏览器|Edge|Chrome)[，,。]?(?:然后)?)|(?<here>就?(?:在|用)(?:这里|这儿|(?:当前|这[个张]?)(?:网页|页面|棋盘)上?))[，,。]?)?" +
        @"(?:你?陪我|和我|跟我|我们(?:一起)?|我想(?:和你|跟你)|咱们)?(?:一起)?(?:来|玩|下|对弈)(?:一?[盘局把])?五子棋(?:吧)?" +
        @"(?:[，,。]?(?:(?<black>你先(?:下|手)?|你(?:执|下)黑(?:棋|子)?|我(?:执|下)白(?:棋|子)?)|" +
        @"(?<white>我先(?:下|手)?|我(?:执|下)黑(?:棋|子)?|你(?:执|下)白(?:棋|子)?))){0,2}[。！!]?\z",RegexOptions.IgnoreCase)]
    private static partial Regex Invite();

    // Each clause names the assistant's implied side. Black moves first.
    // Conflicting clauses invalidate both the side and the current-page request.
    static Match? Invitation(string goal)
    {
        var match=Invite().Match(goal.Replace(" ","").Trim());
        if (!match.Success || match.Groups["black"].Success && match.Groups["white"].Success) return null;
        return match;
    }

    // Bind the requested side only for an actual game invitation. Opening
    // the site or annotating a position is not consent to play a whole game.
    public static bool CurrentBoard(string goal) =>
        goal.Trim().Equals("play gomoku here",StringComparison.OrdinalIgnoreCase) ||
        Invitation(goal)?.Groups["here"].Success==true;

    public static char? AssistantSide(string goal)
    {
        string s=goal.Trim().ToLowerInvariant();
        if (s is "play gomoku" or "play gomoku here" or "play gomoku as white") return 'W';
        if (s=="play gomoku as black") return 'B';
        if (Invitation(s) is not { } match) return null;
        return match.Groups["black"].Success ? 'B' : 'W';
    }

    public static string? Goal(string? text)
    {
        if (!DesktopCommand.Literal(text,256)) return null;
        var s=text!.Trim();
        foreach (var prefix in new[] {"持续协作 ", "持续协作：", "collaborate "})
            if (s.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                return s[prefix.Length..].Trim() is { Length: >0 } goal ? goal : null;
        return AssistantSide(s)!=null ? s : null;
    }

    internal const string BoardInstructions="""
        浏览器未打开时可用 open_app，value 为 edge。访问已支持的站点用 visit，value 为 playgomokuonline.com。改变网页下拉菜单用 select，value 为要选的选项文字。已是目标值的选项不要再选。五子棋请用与朋友对战，普通 15×15。如禁手规则开启，用 select 选择“关闭禁手规则”。坐标列 A 到 O，行 1 到 15。黑先白后，指定谁先手就按指定，默认用户先。按当前棋面自行选点，争取五连。只在轮到你时用 click，value 格式“棋盘 H8 白子”或“棋盘 H8 黑子”。这只是格式，落点由你根据局面决定，必须空着。轮到用户时用 wait，开局的 value 要简短说清双方执子和先手，例如“你先下黑，我执白。”。之后直接提示对方轮次。见到胜负弹窗时，finish 的 value 要写明哪一方获胜。
        网页仍显示黑方回合或白方回合，就还没有结束。不能把下一步可能赢当作已获胜，也不能把不同颜色的棋连在一起计数。请先观察双方的空位和连子，再自行选点。只有出现网页的胜负或平局结果，才可用 finish，value 填网页的结果原文。
        下棋时在每个 click 中加布尔字段 wait_after=true，表示如果落子核对成功且轮到用户，就等待对方出手。仅用于有颜色的棋盘落子。看到终局或对方已出手时不会等待。waited=true 表示已按你的要求等待过，按最新局面继续。
        """;

    public sealed partial record Decision
    {
        internal static bool IsBoardTarget(string value) => BoardPoint.Qualified(value) && BoardPoint.Parse(value)!=null;
        static Decision? BoardAction(JsonElement item,string action,string v)
        {
            bool named=item.TryGetProperty("target",out _);
            bool conditional=item.TryGetProperty("wait_after",out var wait);
            if (conditional || named && action=="click")
            {
                if (action!="click" || named && RealtimeResponse.Str(item,"target")!="棋盘" ||
                    conditional && wait.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
                if (named && !v.StartsWith("棋盘 ",StringComparison.Ordinal)) v="棋盘 "+v;
                return BoardPoint.Parse(v) is { Color:not null } cell
                    ? new(action,cell.Label,new(DesktopAction.Click,cell.Label)) { WaitAfter=conditional && wait.GetBoolean() }
                    : null;
            }
            if (action!="type" && named)
            {
                // A named menu is harmless only if the supported option
                // belongs to that exact menu. Never discard a conflicting
                // label or turn an arbitrary target into a board click.
                var label=RealtimeResponse.Str(item,"target");
                if (action=="select" && (label,v) is ("游戏模式","与朋友对战") or
                    ("棋盘大小","15×15") or ("禁手规则","关闭禁手规则"))
                    return new(action,v);
                return null;
            }
            if (action=="visit") return v=="playgomokuonline.com" ? new(action,v) : null;
            if (action=="select") return v is "与朋友对战" or "15×15" or "关闭禁手规则" ? new(action,v) : null;
            return null;
        }
    }
}
