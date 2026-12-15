using Groundfly.Core;
using System.Text.Json;

static class PlanTests
{
    internal const string Good = """{"steps":[{"action":"type","value":"Groundfly","target":"New note"},{"action":"click","value":"Gridlines","x":120,"y":215}]}""";
    public static async Task Run(Action<bool,string> check)
    {
        var p = DesktopPlan.Decode(Good);
        check(p is { Steps.Count: 2 } && p.Steps[0].Target == "New note" && p.Steps[1].Point == new ImagePoint(120,215),
            "ordered desktop plan with label and normalized point");
        check(DesktopCommand.Parse("向下滚动") == new DesktopCommand(DesktopAction.Scroll, "down"), "local scroll");
        check(DesktopCommand.Parse("key CTRL+F") == new DesktopCommand(DesktopAction.Key,"ctrl+f"), "local find");
        foreach (var bad in new[] { "{}", "[]", """{"steps":[]}""", """{"steps":[{"action":"key","value":"win+r"}]}""",
            """{"steps":[{"action":"click","value":"ok","x":0}]}""", """{"steps":[{"action":"point","value":"File","x":1001,"y":10}]}""",
            """{"steps":[{"action":"type","value":"x","value":"y"}]}""", """{"steps":[{"action":"type","value":"a\nb"}]}""",
            """{"steps":[{"action":"scroll","value":"right"}]}""", """{"steps":[{"action":"key","value":"enter"}]}""",
            """{"steps":[{"action":"type","value":"x","x":123,"y":456}]}""", """{"steps":[{"action":"click","value":"x","extra":true}]}""",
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
            ("请帮我圈出预览。", "预览"), ("会议主题输入项目复盘", "会议主题"), ("勾选显示议程", "显示议程") })
            check(SpeechCue.Point(text) is { Action: DesktopAction.Point, Point: null } cue && cue.Value == expected,
                "partial speech can only name a read-only control");
        foreach (var text in new[] { "点击预览，不要", "输入正文", "按键 tab", "不要勾选", "等等", "点击\n发送", "点击预览，算了" })
            check(SpeechCue.Point(text) == null, "no speculative hint on ambiguous, negated or unnamed speech");
        var fake = new PlanWire();
        var result = await new QwenTurn(fake).PlanTextAsync("Hello", [255,216,255,217], CancellationToken.None);
        check(result?.Steps.Count == 2 && fake.Sent.SequenceEqual(["session.update","input_audio_buffer.append",
            "input_image_buffer.append", "input_audio_buffer.commit", "conversation.item.create", "response.create"]),
            "manual text sends a silent lead, JPEG and typed message without a microphone");
    }
}

sealed class PlanWire(string args = PlanTests.Good) : IRealtimeWire
{
    internal readonly List<string> Sent = [];
    int stage;
    public Task SendAsync(string json, CancellationToken token)
    {
        using var packet = JsonDocument.Parse(json);
        var e = packet.RootElement;
        var type = e.GetProperty("type").GetString()!;
        Sent.Add(type);
        switch (type)
        {
            case "session.update":
                var config = e.GetProperty("session");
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
