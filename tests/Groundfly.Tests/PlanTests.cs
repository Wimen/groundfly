using Groundfly.Core;
using System.Text.Json;

static class PlanTests
{
    internal const string Good = """{"steps":[{"action":"type","value":"Groundfly","target":"New note"},{"action":"click","value":"Gridlines","x":120,"y":215}]}""";
    internal const string ExplicitCheck = """{"steps":[{"action":"type","value":"Groundfly","target":"New note"},{"action":"check","value":"Gridlines"}]}""";

    // The recorded form has one named empty textbox and an unchecked
    // checkbox. Windows additionally verifies the control and its state.
    internal static bool ExpectedForm(DesktopPlan? plan) => plan?.Steps is
        [{ Action: DesktopAction.Fill, Target: "New note", Value: "Groundfly" },
         { Action: DesktopAction.Check or DesktopAction.Click, Value: "Gridlines" }];

    public static async Task Run(Action<bool,string> check)
    {
        var p = DesktopPlan.Decode(Good);
        check(p is { Steps.Count: 2 } && p.Steps[0].Target == "New note" && p.Steps[1].Point == new ImagePoint(120,215),
            "ordered desktop plan with label and normalized point");
        check(ExpectedForm(p) && ExpectedForm(DesktopPlan.Decode(ExplicitCheck)),
            "the two-step Windows form can request a named check or a click on the unchecked box");
        foreach (var bad in new[] { ExplicitCheck.Replace("New note","Private"),
            ExplicitCheck.Replace("Groundfly","Other"), ExplicitCheck.Replace("Gridlines","Preview"),
            ExplicitCheck.Replace("check","uncheck"), ExplicitCheck.Replace("check","point"),
            ExplicitCheck.Replace(",\"target\":\"New note\"","") })
            check(!ExpectedForm(DesktopPlan.Decode(bad)), "wrong form field, value or checkbox operation is rejected");
        var grounded = DesktopPlan.Decode("""{"steps":[{"action":"type","target":"Title","value":"Review","x":0,"y":999},{"action":"check","value":"Agenda","x":120,"y":340},{"action":"uncheck","value":"Extra","x":37,"y":41}]}""");
        check(grounded?.Steps.SequenceEqual([new(DesktopAction.Fill,"Review","Title"),
            new(DesktopAction.Check,"Agenda"),new(DesktopAction.Uncheck,"Extra")]) == true,
            "named form edits discard optional coordinate metadata before dispatch");
        check(DesktopCommand.Parse("向下滚动") == new DesktopCommand(DesktopAction.Scroll, "down"), "local scroll");
        check(DesktopCommand.Parse("key CTRL+F") == new DesktopCommand(DesktopAction.Key,"ctrl+f"), "local find");
        foreach (var bad in new[] { "{}", "[]", """{"steps":[]}""", """{"steps":[{"action":"key","value":"win+r"}]}""",
            """{"steps":[{"action":"click","value":"ok","x":0}]}""", """{"steps":[{"action":"point","value":"File","x":1001,"y":10}]}""",
            """{"steps":[{"action":"type","value":"x","value":"y"}]}""", """{"steps":[{"action":"type","value":"a\nb"}]}""",
            """{"steps":[{"action":"scroll","value":"right"}]}""", """{"steps":[{"action":"key","value":"enter"}]}""",
            """{"steps":[{"action":"type","value":"x","x":123,"y":456}]}""", """{"steps":[{"action":"click","value":"x","extra":true}]}""",
            """{"steps":[{"action":"type","target":"Title","value":"x","x":123}]}""",
            """{"steps":[{"action":"type","target":"  ","value":"x","x":123,"y":0}]}""",
            """{"steps":[{"action":"check","value":"Test","x":0,"y":1001}]}""",
            """{"steps":[{"action":"scroll","value":"up","x":1,"y":5}]}""",
            """{"steps":[{"action":"key","value":"tab","x":1,"y":5}]}""",
            JsonSerializer.Serialize(new {steps = Enumerable.Repeat(new { action="click", value="x" }, 6)}) })
            check(DesktopPlan.Decode(bad) == null, "reject invalid desktop plan");
        check(DesktopCommand.Parse("圈出 预览") == new DesktopCommand(DesktopAction.Point, "预览", Shape: MarkerShape.Circle),
            "circle is a read-only hint");
        check(DesktopPlan.Decode("""{"steps":[{"action":"point","value":"Card","shape":"arrow","x":132,"y":634}]}""")
            ?.Steps.Single().Shape == MarkerShape.Arrow, "draw an arrow at normalized image coordinates");
        check(DesktopPlan.Decode("""{"steps":[{"action":"click","value":"OK","shape":"circle"}]}""") == null,
            "drawing modifiers cannot change a click");
        check(DesktopCommand.Parse("勾选 重要")?.Action == DesktopAction.Check &&
            DesktopPlan.Decode("""{"steps":[{"action":"uncheck","value":"重要"}]}""")?.Steps[0].Action ==
            DesktopAction.Uncheck, "explicit checkbox state in both local and model plans");
        foreach (var (text, expected) in new[] { ("把创意评审移到明天", "创意评审"), ("请在会议主题里输入甲，然后点击", "会议主题"),
            ("请帮我圈出预览。", "预览"), ("会议主题输入项目复盘", "会议主题"), ("勾选显示议程", "显示议程"),
            ("勾选移到明天", "移到明天"), ("请圈出输入框", "输入框"), ("点击填写表单", "填写表单") })
            check(SpeechCue.Point(text) is { Action: DesktopAction.Point, Point: null } cue && cue.Value == expected,
                "partial speech can only name a read-only control");
        foreach (var text in new[] { "点击预览，不要", "输入正文", "输入会议主题改成复盘", "按键 tab", "不要勾选", "等等", "点击\n发送", "点击预览，算了" })
            check(SpeechCue.Point(text) == null, "no speculative hint on ambiguous, negated or unnamed speech");
        string[] controls = ["会议主题","显示议程","New note","确认","确认删除"];
        foreach (var (text,expected) in new[] { ("会议主题，", "会议主题"), ("请在 会议 主题 输入框里", "会议主题"),
            ("请帮我把「会议主题」","会议主题"), ("会议主题是录项目复盘。","会议主题"),
            ("会议主题为产品例会","会议主题"), ("会议主题写入","会议主题"), ("勾选 显示议程","显示议程"), ("请将 New note 填写","New note") })
            check(SpeechCue.Point(text, controls) == new DesktopCommand(DesktopAction.Point, expected),
                "match complete visible field labels in spaced and punctuated partial speech");
        foreach (var text in new[] { "会议主", "输入会议主题", "会议主题不是这个", "会议主题，等 等", "确认删除掉", "在会议主题，先不改" })
            check(SpeechCue.Point(text, controls) == null, "a dictated value, correction or short prefix cannot select a field");
        check(SpeechCue.Point("确认", ["确认","确认"]) == null, "ambiguous labels do not produce speculative hints");
        var guide = DesktopPlan.ParseGuide("指引 圈出 创意评审：确认时间；指向 移到明天：改期；采购清单");
        check(guide is { IsGuide: true, Steps.Count: 3 } && guide.Steps[0].Note == "确认时间" &&
            guide.Steps[1].Shape == MarkerShape.Arrow && guide.Steps[2].Note == null, "numbered local guide");
        check(DesktopPlan.ParseGuide("guide circle Title: start here; arrow Preview") is { IsGuide:true, Steps.Count: 2 },
            "English local guide");
        check(DesktopPlan.Decode("""{"steps":[{"action":"point","value":"预约","note":"先看时间"},{"action":"explain","value":"只读"}]}""")
            is { IsGuide:true } notes && notes.Steps[0].Note == "先看时间" && !p!.IsGuide, "read-only model guide");
        foreach (var bad in new[] { "指引", "指引 X；", "指引 X；x", "指引 X：", "指引 A;B;C;D;E;F", "指引 点击 预览",
            "指引 A；输入 B", "指引 X：" + new string('长', 37), "guide A: bad\nline" })
            check(DesktopPlan.GuideRequest(bad) && DesktopPlan.ParseGuide(bad) == null, "invalid guides stay offline");
        foreach (var bad in new[] { """{"steps":[{"action":"click","value":"OK","note":"approval"}]}""",
            """{"steps":[{"action":"point","value":"OK","note":"  "}]}""",
            """{"steps":[{"action":"point","value":"OK","note":"a","note":"b"}]}""" })
            check(DesktopPlan.Decode(bad) == null, "caption cannot authorize a change");
        foreach (var action in new[] {"click","type","check","uncheck","key","scroll"})
        {
            var value = action switch { "key" => "tab", "scroll" => "down", _ => "Item" };
            var mixed = JsonSerializer.Serialize(new { steps = new[] { new {action="point",value="Item"}, new {action,value} } });
            check(DesktopPlan.DecodeForSession(mixed,false) != null && DesktopPlan.DecodeForSession(mixed,true) == null,
                "guide permission refuses the complete plan if a later step can act");
        }
        var restricted = new PlanWire();
        check(await new QwenTurn(restricted).PlanTextAsync("Guide me",[255,216,255,217],CancellationToken.None,true) == null &&
            restricted.Actions.SequenceEqual(["point","explain"]), "request only guidance tools and recheck model reply");
        var allowed = new PlanWire("""{"steps":[{"action":"point","value":"Review"},{"action":"explain","value":"Start here"}]}""");
        check(await new QwenTurn(allowed).PlanTextAsync("Guide me",[255,216,255,217],CancellationToken.None,true)
            is { ReadOnly:true,IsGuide:true }, "keep multi-step guidance and a spoken-language explanation");
        var fake = new PlanWire();
        var result = await new QwenTurn(fake).PlanTextAsync("Hello", [255,216,255,217], CancellationToken.None);
        check(!restricted.HasEditorTarget && fake.HasEditorTarget,
            "guide schema excludes the target field reserved for editing");
        check(result?.Steps.Count == 2 && fake.Sent.SequenceEqual(["session.update","input_audio_buffer.append",
            "input_image_buffer.append", "input_audio_buffer.commit", "conversation.item.create", "response.create"]),
            "manual text sends a silent lead, JPEG and typed message without a microphone");
    }
}

sealed class PlanWire(string args = PlanTests.Good) : IRealtimeWire
{
    internal readonly List<string> Sent = [];
    internal string?[] Actions = [];
    internal bool HasEditorTarget;
    internal Action<JsonElement>? Observe { get; init; }
    int stage;
    public Task SendAsync(string json, CancellationToken token)
    {
        using var packet = JsonDocument.Parse(json);
        var e = packet.RootElement;
        Observe?.Invoke(e);
        var type = e.GetProperty("type").GetString()!;
        Sent.Add(type);
        switch (type)
        {
            case "session.update":
                var config = e.GetProperty("session");
                var fields = config.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters")
                    .GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties");
                HasEditorTarget = fields.TryGetProperty("target",out _);
                Actions = fields.GetProperty("action").GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ToArray();
                if (config.GetProperty("turn_detection").ValueKind != JsonValueKind.Null ||
                    config.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString() != "propose_steps")
                    throw new Exception("Unexpected manual session config");
                break;
            case "input_audio_buffer.append":
                if (e.GetProperty("audio").GetBytesFromBase64().Any(x => x != 0)) throw new Exception("Expected digital silence");
                break;
            case "conversation.item.create":
                if (e.GetProperty("item").GetProperty("content")[0].GetProperty("type").GetString() != "input_text")
                    throw new Exception("Expected a text instruction");
                break;
        }
        return Task.CompletedTask;
    }
    public Task<string> ReceiveAsync(CancellationToken ct)
    {
        var call = new { type = "function_call", name = "propose_steps", status = "completed", call_id = "pc", arguments = args };
        return Task.FromResult(++stage switch
        {
            1 => """{"type":"session.created"}""",
            2 => """{"type":"session.updated"}""",
            3 => """{"type":"input_audio_buffer.committed","item_id":"input"}""",
            4 => """{"type":"response.created","response":{"id":"resp"}}""",
            5 => JsonSerializer.Serialize(new { type="response.function_call_arguments.done",response_id="resp",name=call.name,call.call_id,call.arguments }),
            6 => JsonSerializer.Serialize(new { type="response.done",response=new {id="resp",status="completed",output=new[]{call}} }),
            _ => throw new InvalidOperationException()
        });
    }
}
