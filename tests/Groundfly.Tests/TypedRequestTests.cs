using System.Text.Json;
using Groundfly.Core;

static class TypedRequestTests
{
    const string Invite = """{"steps":[{"action":"collaborate","value":"request"}]}""";
    const string Goal = "等我输入一串数字，等我清空后倒序填回来";
    static readonly byte[] Jpeg = [255,216,255,217];

    internal static async Task Run(Action<bool,string> check)
    {
        foreach (var text in new[] { Goal, "打开记事本，" + Goal + "。", "请帮我打开记事本。下一段由我写，你负责润色。",
            "Open Notepad, then wait for me to type and correct my text.",
            "Open Notepad. Wait for my draft. Then fill in the summary.",
            "I'll draft the title. You can finish the document when I am done." })
        {
            string? sent=null, instructions=null;
            var wire=new PlanWire(Invite) { Observe = packet =>
            {
                if (packet.TryGetProperty("item",out var item)) sent=item.GetProperty("content")[0].GetProperty("text").GetString();
                if (packet.TryGetProperty("session",out var config)) instructions=config.GetProperty("instructions").GetString();
            }};
            var plan=await new QwenTurn(wire).PlanTextAsync(text,Jpeg,default,allowCollaboration:true);
            check(wire.Actions.Contains("collaborate") && sent==text &&
                instructions?.Contains(Invite)==true && !instructions.Contains("陪我下一盘") &&
                plan?.Steps.Single()==new DesktopCommand(DesktopAction.Collaborate,text),
                $"only the submitted text becomes the sustained task goal: {text}");
            check(wire.Sent.Count(t=>t=="input_image_buffer.append")==1 &&
                wire.Sent.Count(t=>t=="input_audio_buffer.append")==1 && wire.Sent.Count(t=>t=="response.create")==1,
                "routing needs only the approved first image, digital silence and one user turn");
        }

        foreach (var (allow,guide,text) in new[] { (false,false,Goal), (true,true,Goal), (true,false,new string('x',257)) })
        {
            var wire=new PlanWire(Invite);
            check(await new QwenTurn(wire).PlanTextAsync(text,Jpeg,default,guide,allow)==null &&
                !wire.Actions.Contains("collaborate"), "an ungranted task is neither advertised nor accepted");
        }
        foreach (var reply in new[] { Invite.Replace("request","invented task"),
            """{"steps":[{"action":"collaborate","value":"request","x":1,"y":1}]}""",
            """{"steps":[{"action":"collaborate","value":"request","target":"notes"}]}""",
            """{"steps":[{"action":"open_app","value":"记事本"},{"action":"collaborate","value":"request"}]}""",
            """{"steps":[{"action":"collaborate","value":"request"},{"action":"collaborate","value":"request"}]}""" })
            check(await new QwenTurn(new PlanWire(reply)).PlanTextAsync(Goal,Jpeg,default,allowCollaboration:true)==null,
                "the model may select a task but may not rewrite, extend or duplicate it");
        check((await new QwenTurn(new PlanWire(Invite.Replace("request",Goal)))
            .PlanTextAsync(Goal,Jpeg,default,allowCollaboration:true))?.Steps.Single().Value==Goal,
            "an exact echo cannot change the requested goal");
        check(PlanTests.ExpectedForm(await new QwenTurn(new PlanWire())
            .PlanTextAsync("Fill in the form",Jpeg,default,allowCollaboration:true)),
            "ordinary actions still return a one-shot plan");
        foreach (var stop in new[] { "input_audio_buffer.append","input_audio_buffer.commit","conversation.item.create","response.create" })
        {
            var wire=new PlanWire(Invite);
            bool stopped=false;
            try
            {
                await new QwenTurn(wire).PlanTextAsync(Goal,Jpeg,default,allowCollaboration:true,
                    check:()=>{ if (wire.Sent.Contains(stop)) throw new OperationCanceledException(); });
            }
            catch (OperationCanceledException) { stopped=true; }
            check(stopped && wire.Sent.Last()==stop, $"stale source after {stop} blocks the next send or task transfer");
        }
        foreach (var text in new[] { @"打开 C:\Users\Notes.txt", "打开终端", "打开浏览器，访问 https://example.com",
            "打开记事本，运行PowerShell", "打开记事本，--foo", "open firefox --private-window", "open cmd, wait for me",
            "打开浏览器，", "打开浏览器，改成", "open notepad, then pwsh",
            "打开记事本，输入 123 && calc", "请帮我打开记事本，调用脚本" })
        {
            var wire=new PlanWire(Invite);
            check(InstantCommand.UnsupportedLaunch(text) &&
                await new QwenTurn(wire).PlanTextAsync(text,Jpeg,default,allowCollaboration:true)==null && wire.Sent.Count==0,
                $"unsafe or incomplete launch arguments stay local: {text}");
        }
        check(InstantCommand.Parse("打开记事本")?.Requested.Action==DesktopAction.OpenApp &&
            !InstantCommand.UnsupportedLaunch("打开记事本") && !InstantCommand.UnsupportedLaunch("打开记事本，" + Goal),
            "a complete app command stays local and a safe multi-clause request can reach the model");
    }
}
