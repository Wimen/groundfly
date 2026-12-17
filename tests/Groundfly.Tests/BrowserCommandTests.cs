using System.Text.Json;
using Groundfly.Core;

static class BrowserCommandTests
{
    internal static void Run(Action<bool,string> check)
    {
        foreach (var (choice, phrases) in new (string,string[])[]
        {
            ("default", ["打开浏览器","帮我打开浏览器。","从桌面打开浏览器","请在桌面上打开默认浏览器",
                "打开桌面上的浏览器","帮我把桌面上的浏览器打开","开个浏览器吧","open my browser",
                "open the web browser","please launch the default browser from the desktop"]),
            ("edge", ["打开 Edge","启动微软浏览器","Open Microsoft Edge","从桌面帮我打开 Edge 浏览器","打开微软 Edge 浏览器",
                "打开微软 Edge浏览器","Open the Microsoft Edge browser"]),
            ("chrome", ["打开 Chrome","请帮我打开谷歌浏览器","launch chrome","请打开一个 Chrome 浏览器","帮我把 Chrome 打开"]),
            ("firefox", ["打开火狐浏览器","open Firefox"]),
            ("记事本", ["打开记事本","请帮我从桌面启动记事本"]),
            ("计算器", ["打开计算器"]),
            ("Visual Studio Code", ["open Visual Studio Code"])
        })
        {
            var wanted = new DesktopCommand(DesktopAction.OpenApp,choice);
            check(phrases.All(x => InstantCommand.Parse(x)?.Requested == wanted),
                $"Local requests for {choice} specify a single application");
            var json = JsonSerializer.Serialize(new { steps=new[] { new { action="open_app", value=choice } } });
            check(DesktopPlan.DecodeForSession(json,false)?.Steps.Single() == wanted &&
                DesktopPlan.DecodeForSession(json,true) == null, $"Only a full action session can propose opening {choice}");
        }
        check(InstantCommand.Parse("切到浏览器")?.Requested.Action == DesktopAction.Switch &&
            new[] { "别打开浏览器","打开浏览器吗","把浏览器打开吗","把浏览器打开再输入","打开浏览器，改成","打开浏览器再输入网址","打开终端","打开 chrome.exe",
                "open browser https://example.com","open firefox --private","open C:\\Browser\\chrome.exe" }
                .All(s => InstantCommand.Parse(s) == null), "A switch, question, correction, argument or arbitrary path cannot launch a browser");
        check(SpeechCue.IncompleteCorrection("打开浏览器，改成") && SpeechCue.Point("打开浏览器") == null,
            "Partial or corrected speech cannot issue a browser action");
        check(new[] { @"请打开 C:\Private\report.pdf","打开浏览器访问网页","open edge https://example.com",
            "从桌面打开浏览器，然后输入","open chrome --private","打开终端" }
            .All(s => InstantCommand.AppRequest(s) && InstantCommand.Parse(s)==null) &&
            !InstantCommand.AppRequest("输入 打开浏览器") && !InstantCommand.AppRequest("怎么打开浏览器"),
            "An unsupported launch stays local without hijacking typing or questions");
        const string single = """{"steps":[{"action":"open_app","value":"浏览器"}]}""";
        check(DesktopPlan.Decode(single) is { Steps: [{ Action:DesktopAction.OpenApp, Value:"default" }] } &&
            new[] { "cmd","PowerShell","终端","cmd.exe","chrome.exe","C:\\Edge","edge --new-window","browser https://example.com" }
                .All(s => DesktopPlan.Decode(single.Replace("浏览器",s)) == null) &&
            new[] { ""","target":"Edge" """, ""","x":2,"y":3 """, ""","value":"edge" """,
                """},{"action":"type","value":"text" """ }.All(s => DesktopPlan.Decode(single.Replace("}]}",s+"}]}")) == null),
            "An app proposal cannot name an executable, terminal, URL or next action");
        foreach (bool guide in new[] { false,true })
        foreach (bool moss in new[] { false,true })
        {
            var config = JsonSerializer.SerializeToElement(moss
                ? MossTurn.Setup(false,guide,true) : QwenTurn.PlanConfig(true,guideOnly:guide));
            if (moss) config = config.GetProperty("session");
            var spec = config.GetProperty("tools")[0];
            if (!moss) spec = spec.GetProperty("function");
            check(spec.GetProperty("parameters").GetRawText().Contains("\"open_app\"") == !guide &&
                config.GetProperty("instructions").GetString()!.Contains("open_app") == !guide,
                $"{(moss?"MOSS":"Qwen")} exposes the app action only with application control (guide={guide})");
        }
    }
}
