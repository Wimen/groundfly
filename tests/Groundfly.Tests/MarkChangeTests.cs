using System.Text.Json;
using Groundfly.Core;

static class MarkChangeTests
{
    static void SceneEdits(Action<bool,string> check)
    {
        check(MarkStyle.Note("screen note 复核 🦋 𠀀")?.Value == "复核 🦋 𠀀" &&
            DesktopCommand.Parse("type 会议 🎤")?.Value == "会议 🎤", "valid non-BMP letters and emoji survive annotations and typing");
        foreach (string hidden in new[] { "\u202e", "\U000e0001", "\U000e0061", "\udb40", "\udc01" })
            check(MarkStyle.Note("screen note A"+hidden+"B") == null && DesktopCommand.Parse("type A"+hidden+"B")==null,
                "format controls and isolated surrogates cannot enter a label or an editor");
        check(DesktopPlan.Decode("""{"steps":[{"action":"screen_note","value":"A\uDB40"}]}""")==null &&
            DesktopPlan.Decode("""{"steps":[{"action":"annotation","value":"text","text":"A\uDB40\uDC01"}]}""")==null,
            "reject hidden or incomplete Unicode escapes from the live tool without ending the session");
        var initial = AnnotationScene.Guide(["A","B","C"]);
        var ids = initial.Items.Select(x=>x.Id).ToArray();
        var next = initial.Edit(MarkStyle.Parse("把第二个标注改成红色")!)!
            .Edit(MarkStyle.Parse("第二个放大一点")!)!
            .Edit(MarkStyle.Parse("第2个移到右边")!)!
            .Edit(MarkStyle.Parse("第二个改成「Review」")!)!;
        check(next.Items[0] == initial.Items[0] && next.Items[2] == initial.Items[2] &&
            next.Items[1] == new AnnotationItem(ids[1],2,"Review",new(MarkColor.Red,1),MarkPlacement.Right),
            "a numbered edit changes text, position, size and color without affecting adjacent controls");
        var pair = next.Edit(MarkStyle.Parse("mark 1 clear")!)!;
        check(pair.Items.SequenceEqual(next.Items.Skip(1)) && pair.Edit(MarkStyle.Parse("mark 1 larger")!) == null &&
            pair.Items[0].Number == 2, "clearing one guide never shifts the other numbers");
        var last = pair.Edit(MarkStyle.Parse("把第二个清掉")!)!;
        check(last.Items.Single().Id == ids[2] && last.Items.Single().Number == 3 &&
            last.Edit(MarkStyle.Parse("mark 1 red")!) == null &&
            last.Edit(MarkStyle.Parse("mark 3 text New Name")!)!.Items.Single().Text == "New Name",
            "one survivor is still addressed by its original number");
        check(initial.Edit(MarkStyle.Parse("mark text Unknown")!) == null &&
            initial.Edit(MarkStyle.Parse("mark 2 text " + new string('X',37))!) == null,
            "ambiguous or oversized caption updates never overwrite a group");
        check(initial.Edit(MarkStyle.Parse("mark clear")!)!.Items.Count==0 &&
            !AnnotationScene.Guide(["A","B","C"]).Items.Any(x=>ids.Contains(x.Id)),
            "a new group with identical labels never inherits an old mark ID");
        var note = AnnotationScene.Note("你好");
        var adjusted = note.Edit(MarkStyle.Parse("改成「Click Save」")!)!
            .Edit(MarkStyle.Parse("移到右上角")!)!.Edit(MarkStyle.Parse("放大一点")!)!;
        check(adjusted.Items.Single() == new AnnotationItem(note.Items[0].Id,0,"Click Save",new(SizeStep:1),MarkPlacement.TopRight),
            "note text is literal and its identity survives moving to a different corner");
        check(adjusted.Edit(MarkStyle.Parse("mark reset")!)!.Items.Single() ==
            note.Items.Single() with {Text="Click Save"}, "reset changes position and style, preserving the revised text");
        foreach (var side in new[] { "top","right","bottom","left","center","top_left","bottom_left","top_right","bottom_right" })
        {
            var request = MarkStyle.Parse("mark " + side);
            check(request != null && note.Edit(request)!.Items.Single().Placement == AnnotationScene.Position(side),
                "valid placement for a screen note " + side);
        }
        check(MarkStyle.Note("请在屏幕上显示「可以听见」。")?.Value == "可以听见" &&
            MarkStyle.NoteRequest("屏幕便签") && MarkStyle.NoteRequest("screen note ") &&
            !MarkStyle.NoteRequest("type screen note") && MarkStyle.Note("screen note ") == null,
            "an incomplete local note remains reserved without consuming a document command");
        foreach (string bad in new[] { "mark 0 red", "mark 6 red", "mark 1 click", "mark 3 text",
            "mark 1 red click", "第一个输入测试", "第二个改成红色并点击", "把文字改成红色", "改成“”" })
            check(MarkStyle.Parse(bad)==null,"reject unsupported note edit " + bad);

        DesktopPlan? Try(object step) => DesktopPlan.Decode(JsonSerializer.Serialize(new { steps=new[]{ step } }));
        check(Try(new {action="annotation",value="text",mark=3,text="Click"})?.Steps is
            [{ Action:DesktopAction.Annotation, MarkNumber:3, Replacement:"Click", ValidDrawing:true }],
            "the provider can replace a numbered label without addressing an app");
        foreach (object bad in new object[]
        {
            new {action="point",value="A",mark=2}, new {action="type",value="X",text="A"},
            new {action="screen_note",value="A",mark=1}, new {action="annotation",value="text"},
            new {action="annotation",value="text",text=" "}, new {action="annotation",value="text",text=new string('x',81)},
            new {action="annotation",value="red",text="B"}, new {action="annotation",value="red",mark=0},
            new {action="annotation",value="left",mark=6}, new {action="annotation",value="text",mark=1.5,text="X"},
            new {action="annotation",value="clear",mark="2"}
        })
            check(Try(bad)==null,"reject malformed, out-of-range or mixed annotation arguments");
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (var (phrase, result) in new[]
        {
            ("放大一点", "larger"), ("请把标注改成红色。", "red"), ("再缩小一点", "smaller"),
            ("清掉", "clear"), ("取消标注", "clear"), ("把箭头变成绿色", "green"),
            ("mark blue", "blue"), ("Make it red!", "red"), ("Please make it larger.", "larger"),
            ("mark reset", "reset"), ("clear marks", "clear")
        })
            check(MarkStyle.Parse(phrase) == new DesktopCommand(DesktopAction.Annotation, result),
                "complete annotation follow-up: " + phrase);

        foreach (var phrase in new[] { "点击清除", "改成红色然后提交", "把文字改成红色", "clear", "mark Save",
            "清空文档", "make it red then click", "mark blue\nclick Save", "缩小窗口", "不要清掉", "mark \u202eclear" })
            check(MarkStyle.Parse(phrase) == null, "never infer a drawing edit from unrelated words");

        var mark = new MarkStyle();
        var larger = mark.Change("larger")!.Value;
        var red = larger.Change("red")!.Value;
        check(red == new MarkStyle(MarkColor.Red, 1) && red.Change("clear") == null &&
            red.Change("reset") == mark, "restyle retains the previous scale until reset or removal");
        foreach (var up in new[] { true, false })
        {
            var scaled = red;
            for (int i = 0; i < 100; i++) scaled = scaled.Change(up ? "larger" : "smaller")!.Value;
            check(scaled.Color == MarkColor.Red && scaled.SizeStep == (up ? 2 : -1), "bounded note scale");
        }
        check(MarkStyle.Note("在屏幕上显示「听得见」") == new DesktopCommand(DesktopAction.ScreenNote, "听得见") &&
            MarkStyle.Note("screen note Click Save") == new DesktopCommand(DesktopAction.ScreenNote, "Click Save"),
            "the body of a screen note is literal");
        check(MarkStyle.Note("screen note ") == null && MarkStyle.Note("屏幕便签 " + new string('x',81)) == null &&
            MarkStyle.Note("screen note line\nline") == null && MarkStyle.Note("type Screen note") == null,
            "reject invalid notes and leave document commands alone");

        SceneEdits(check);
        foreach (var action in new[] { "annotation", "screen_note" })
        {
            var value = action == "annotation" ? "larger" : "click Save";
            var valid = new { action, value };
            var one = JsonSerializer.Serialize(new { steps = new[] { valid } });
            check(DesktopPlan.DecodeForSession(one,true) is { ReadOnly:true, IsGuide:false } plan &&
                plan.Steps.Single().ValidDrawing && !plan.Steps.Single().WritesText, "guide mode can update drawings");
            foreach (var extra in new[] { "point", "click", "type", "screen_note", "annotation", "explain" })
            {
                var mixed = JsonSerializer.Serialize(new {steps = new[] { valid, new {action=extra, value="blue"} }});
                check(DesktopPlan.Decode(mixed) == null, "a drawing is a standalone operation, separate from " + extra);
            }
            foreach (var malformed in new object[]
            {
                new { action, value, x=1, y=1 }, new { action, value, target="Document" },
                new { action, value, note="test" }, new { action, value, shape="box" },
                new { action, value=action=="annotation" ? "click" : new string('x',81) }
            })
                check(DesktopPlan.Decode(JsonSerializer.Serialize(new { steps = new[] { malformed } })) == null,
                    "annotation fields cannot describe a desktop gesture");
        }
        foreach (bool guide in new[] { true, false })
        {
            var voice = JsonSerializer.SerializeToElement(MossTurn.Setup(false,guide,false,spokenOnce:true))
                .GetProperty("session");
            var tool = voice.GetProperty("tools")[0];
            var text = JsonSerializer.SerializeToElement(MossTurn.Setup(false,guide,false)).GetProperty("session");
            var textTool = text.GetProperty("tools")[0];
            check(tool.GetProperty("parameters").GetRawText().Contains("\"annotation\"") &&
                tool.GetProperty("read_only").GetBoolean() == guide &&
                tool.GetProperty("execution_mode").GetString() == "sync" &&
                voice.GetProperty("scenario").ValueKind == JsonValueKind.Null,
                $"MOSS single-utterance voice offers synchronous drawing edits with guidance={guide}");
            check(!textTool.GetProperty("parameters").GetRawText().Contains("\"annotation\"") &&
                !textTool.GetProperty("parameters").GetRawText().Contains("\"screen_note\""),
                $"MOSS image-only requests do not reuse local drawing context with guidance={guide}");
        }
        foreach (bool guide in new[] { true, false })
        foreach (bool moss in new[] { true, false })
        {
            var setup = JsonSerializer.SerializeToElement(moss ? MossTurn.Setup(false, guide, true) :
                QwenTurn.PlanConfig(true, guideOnly:guide));
            if (moss) setup = setup.GetProperty("session");
            var spec = setup.GetProperty("tools")[0];
            if (!moss) spec = spec.GetProperty("function");
            var choices = spec.GetProperty("parameters").GetProperty("properties").GetProperty("steps")
                .GetProperty("items").GetProperty("properties").GetProperty("action").GetProperty("enum")
                .EnumerateArray().Select(v=>v.GetString()).ToArray();
            if (guide)
                check(choices.Order(StringComparer.Ordinal).SequenceEqual(["annotation","explain","point","screen_note"]),
                    $"{(moss?"MOSS":"Qwen")} voice guidance only exposes display operations");
            check(choices.Contains("screen_note") && choices.Contains("annotation") && choices.Contains("type") != guide &&
                setup.GetProperty("instructions").GetString()!.Contains("screen_note"),
                $"{(moss?"MOSS":"Qwen")} offers read-only drawings with guidance={guide}");
        }
    }
}
