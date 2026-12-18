namespace Groundfly.Core;

// Validate the model's proposal against visible page evidence. This has no
// move generator, board scoring, line search or local victory test.
public sealed record BoardTurn(char Assistant,string Turn,string? Result,IntersectionGrid? Grid) : Collaboration.IEvidence
{
    bool Collaboration.IEvidence.ConfirmsHandoff(Collaboration.IEvidence previous,Collaboration.Decision step) =>
        previous is BoardTurn before && ConfirmsHandoff(before,step);

    // Only complete, recognized winner labels can agree. The browser may
    // expose a different spelling from the one printed on its canvas.
    public static string? ResultLabel(string? label) => label?.Trim().TrimEnd('！','!','。').ToLowerInvariant() switch
    {
        "白棋胜利" or "白棋获胜" or "白方获胜" or "白方胜利" or "白棋胜" or "白方胜" or "white wins" => "白方获胜！",
        "黑棋胜利" or "黑棋获胜" or "黑方获胜" or "黑方胜利" or "黑棋胜" or "黑方胜" or "black wins" => "黑方获胜！",
        "平局" or "draw" => "平局！",
        _=>null
    };

    // A conditional handoff belongs to one specific proposal. Require a
    // legal move on the original board, the exact visual delta in the same
    // geometry and an ongoing opposite turn. A fast human reply, a reset or
    // a result banner must instead reach the model as a new observation.
    public bool ConfirmsHandoff(BoardTurn before,Collaboration.Decision move) =>
        before.Assistant==Assistant && Result==null && before.Result==null &&
        before.Grid!=null && Grid!=null && move.Action=="click" &&
        Turn==(Assistant=='W' ? "黑方回合" : "白方回合") &&
        BoardPoint.Parse(move.Value) is { Color:{ } side } cell && side==Assistant &&
        before.Conflict(move)==null && cell.Verified(before.Grid,Grid);

    public string? Conflict(Collaboration.Decision step)
    {
        if (step.Action=="blocked" || step.RequiresResume) return null;
        if (Result!=null)
        {
            if (step.Action=="finish" && ResultLabel(Result) is { } shown &&
                ResultLabel(step.Value)==shown) return null;
            return "网页已显示结果。请按最新结果原文结束对局。";
        }
        if (step.Action=="finish") return "网页仍在对局，没有胜负或平局提示。请按最新回合重新判断。";
        char active=Turn switch { "黑方回合"=>'B',"白方回合"=>'W',_=>'?' };
        if (Assistant is not ('B' or 'W') || active=='?' || Grid==null)
            return "无法核对本轮执子。";
        if (active!=Assistant)
            return step.Waiting ? null : "轮到用户，不能代替用户落子。";
        if (step.Action!="click" || BoardPoint.Parse(step.Value) is not { Color:{ } color } point ||
            color!=Assistant) return "请按照当前回合和自己的执子颜色重新判断。";
        if (!point.Empty(Grid)) return "提议的交叉点已有棋子，请核对最新棋面。";
        return point.Expected(Grid)==Assistant ? null : "棋子数与回合不符，请重新核对。";
    }
}
