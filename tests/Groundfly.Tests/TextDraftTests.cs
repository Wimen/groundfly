using System.Text.Json;
using Groundfly.Core;

static class TextDraftTests
{
    public static void Run(Action<bool,string> check)
    {
        var first = TextDraft.Start("项目复盘");
        var add = DesktopCommand.Parse("另起一行 周五下午开会")!;
        var change = DesktopCommand.Parse("把上一句改成 周四上午开会")!;
        var more = DesktopCommand.Parse("追加 ，请准时参加。")!;
        check(add.Action == DesktopAction.NewLine && more.Action == DesktopAction.Append &&
            change.Action == DesktopAction.ReplaceLast && DesktopCommand.Parse("上一句改成 周四上午开会") == change,
            "Local text continuation commands preserve Chinese content and punctuation");
        check(DesktopCommand.Parse("换行输入周五下午开会") == add &&
            DesktopCommand.Parse("把刚才那句改成周四上午开会") == change &&
            DesktopCommand.Parse("在末尾追加，请准时参加。") == more,
            "Common short dictation variants use the same local text controls");
        var second = first.Continue(add, true, out var start)!;
        check(start == 4 && second.LastStart == 6 && second.Text == "项目复盘\r\n周五下午开会" &&
            first.Text == "项目复盘", "A new native line preserves the earlier title");
        var third = second.Continue(change, true, out start)!;
        check(start == 6 && third.Text == "项目复盘\r\n周四上午开会" &&
            third.LastStart == start, "Change just the last verified segment and retain CRLF");
        var fourth = third.Continue(more, true, out start)!;
        check(start == third.Text.Length && fourth.LastStart == start &&
            fourth.Text == "项目复盘\r\n周四上午开会，请准时参加。", "An append does not retype the prefix");
        check(fourth.Continue(change with { Value = "。" }, true, out start)?.Text == third.Text + "。" &&
            start == third.Text.Length, "A correction after an append touches just the new suffix");
        check(first.Continue(add, false, out _) == null &&
            first.Continue(more with { Target = "different" }, true, out _) == null &&
            first.Continue(change with { Value = "\r\n" }, true, out _) == null &&
            first.Continue(new(DesktopAction.Fill, "x"), true, out _) == null &&
            !first.ToString().Contains(first.Text), "Refuse unrelated commands, hidden newlines and editable target substitutions");
        var emoji = TextDraft.Start("📅");
        check(emoji.Continue(add, true, out start)?.LastStart == 4 && start == 2, "UTF-16 offsets keep surrogate pairs intact");
        var big = TextDraft.Start(new string('x', 256));
        for (int i = 0; i < 7; i++) big = big.Continue(more with { Value = new string('乙', 256) }, true, out _)!;
        check(big.Text.Length == TextDraft.Limit && big.Continue(add,true,out _) == null &&
            big.Continue(more,true,out _) == null && big.Continue(change,true,out _) != null,
            "Text continuation has a bounded in-memory history and allows shortening");
        Handoffs(check);
        var speech = JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true,localResult:true));
        var instructions = speech.GetProperty("instructions").GetString()!;
        var ordinary = JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true));
        check(speech.GetProperty("temperature").GetDouble()==0.1 && !speech.TryGetProperty("tool_choice",out _) &&
            !speech.TryGetProperty("top_p",out _) && instructions.Contains("turn_complete") &&
            !ordinary.GetProperty("instructions").GetString()!.Contains("turn_complete"),
            "desktop proposals use one sampling control and separate local and server summaries");
        check(new[] { "项目复盘", "周五下午开会", "周四上午开会", "请准时参加", "开局记录", "记事本" }
            .All(fixture => !instructions.Contains(fixture)),
            "no editor fixture text or expected application in the model instructions");
        foreach (var (name, expected) in new[] { ("append", more), ("new_line", add), ("replace_last", change) })
        {
            object step = new { action = name, value = expected.Value };
            static string Plan(params object[] steps) => JsonSerializer.Serialize(new { steps });
            var command = Plan(step);
            check(DesktopPlan.DecodeForSession(command,false)?.Steps.Single() == expected &&
                DesktopPlan.DecodeForSession(command,true) == null, name + " is a single writing step only");
            check(DesktopPlan.Decode(Plan(step,step)) == null &&
                DesktopPlan.Decode(Plan(new {action="type",value="new content"},step)) == null &&
                DesktopPlan.Decode(Plan(new {action=name,value="x",target="other"})) == null &&
                DesktopPlan.Decode(Plan(new {action=name,value="x",x=20,y=50})) == null,
                name + " cannot carry another target, coordinates or a second action");
            var config = JsonSerializer.Serialize(QwenTurn.PlanConfig(true));
            check(config.Contains($"\"{name}\"") && !JsonSerializer.Serialize(QwenTurn.PlanConfig(true,guideOnly:true)).Contains($"\"{name}\""),
                name + " is absent from read-only sessions");
        }
    }

    static void Handoffs(Action<bool,string> check)
    {
        var initial = TextDraft.Start("Draft 📅");
        var append = new DesktopCommand(DesktopAction.Append,"ok");
        var line = new DesktopCommand(DesktopAction.NewLine,"answer");
        var replace = new DesktopCommand(DesktopAction.ReplaceLast,"done");
        string shared = initial.Text + "\r\n\tprivate 备注 🚀  \r\n";
        var user = initial.WithUserAppend(shared)!;
        check(ReferenceEquals(initial,initial.WithUserAppend(initial.Text)) && initial.CanReplaceLast &&
            ReferenceEquals(user,user.WithUserAppend(shared)) && !user.CanReplaceLast &&
            user.Text == shared && user.LastStart == shared.Length &&
            user.Continue(replace,true,out _) == null, "a user suffix is protected across repeated observations");
        check(user.Continue(append,true,out int start)?.Text == shared+"ok" && start == shared.Length &&
            user.Continue(line,true,out start)?.Continue(replace,true,out start)?.Text == shared+"\r\ndone" &&
            start == shared.Length+2, "only the newly appended assistant segment can be revised after a handoff");
        var next = user.Continue(append,true,out _)!;
        var again = next.WithUserAppend(next.Text+"\r\nuser 2")!;
        check(!again.CanReplaceLast && again.Continue(replace,true,out _) == null &&
            again.WithUserAppend(next.Text) == null && again.WithUserAppend(again.Text.Replace("private","updated")) == null &&
            again.Continue(line,true,out _)?.Text == shared+"ok\r\nuser 2\r\nanswer",
            "every earlier segment remains protected after another user turn");
        foreach (var suffix in new[] {"\r","\n","\rX","\0","\u0085","\u2028","\u2029","\u202e","\ud800","\udfff"})
            check(initial.WithUserAppend(initial.Text+suffix)==null,"no malformed or invisible text in a shared draft");
        check(initial.WithUserAppend(null)==null && initial.WithUserAppend("")==null &&
            initial.WithUserAppend("draft 📅")==null && initial.WithUserAppend("Draft x📅")==null &&
            initial.WithUserAppend("prefix "+initial.Text)==null &&
            TextDraft.Start("é").WithUserAppend("e\u0301")==null,
            "a handoff never reconstructs changed, cleared or normalized text");
        var full = initial.WithUserAppend(initial.Text.PadRight(TextDraft.Limit,'a'))!;
        check(full.WithUserAppend(full.Text+"z")==null && full.Continue(append,true,out _)==null &&
            full.Continue(replace,true,out _)==null && full.Continue(line,true,out _)==null,
            "a full user document cannot be shortened to make room");
        var json = JsonSerializer.SerializeToElement(again);
        check(!again.ToString().Contains("private") && !json.TryGetProperty(nameof(TextDraft.Text),out _) &&
            !json.TryGetProperty(nameof(TextDraft.LastStart),out _) && !json.GetRawText().Contains("private"),
            "the local draft cannot expose text or offsets through ordinary serialization");
    }
}
