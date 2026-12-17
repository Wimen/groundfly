using Groundfly.Core;

static class InstantCommandTests
{
    internal static void Run(Action<bool,string> check)
    {
        static InstantIntent? Parse(string? s) => InstantCommand.Parse(s);
        check(new[]{"向下翻","往下翻一页","请帮我向下翻。","麻烦你往下滚动一页，谢谢！"}
            .All(text=>Parse(text)==new InstantIntent(new(DesktopAction.Scroll,"down"))),
            "A complete page request is a single local scroll candidate");
        check(Parse("帮我往上翻一页！")==new InstantIntent(new(DesktopAction.Scroll,"up")),
            "Spoken page direction is preserved");
        check(Parse("再往下一点")==new InstantIntent(new(DesktopAction.Scroll,"down"),RepeatScroll:true) &&
            Parse("请再向上翻一页")==new InstantIntent(new(DesktopAction.Scroll,"up"),RepeatScroll:true),
            "A repeated scroll explicitly needs matching verified history");
        check(Parse("在本页查找")==new InstantIntent(new(DesktopAction.Key,"ctrl+f"),RequiresBrowser:true),
            "Page search remains gated on browser identity");

        check(Parse("切到记事本") == new InstantIntent(new(DesktopAction.Switch,"记事本")) &&
            Parse("帮我切回浏览器。") == new InstantIntent(new(DesktopAction.Switch,"浏览器")) &&
            Parse("switch to Microsoft Edge") == new InstantIntent(new(DesktopAction.Switch,"Microsoft Edge")),
            "An explicit request may select an already-open app");
        check(Parse("切到 notepad.exe") is { Requested.Action:DesktopAction.Switch } &&
            Parse("切到 周报.docx - Word") is { Requested.Value: "周报.docx - Word" } &&
            DesktopPlan.Decode("""{"steps":[{"action":"switch","value":"notepad.exe"}]}""") is not null &&
            Parse("切到 demo.exe -arg") == null && Parse("切到 example.com") == null,
            "Window captions with document names and process names stay local");
        check(new[] { "切换到记事本然后输入内容", "切到上一个再点保存", "切换到 C:\\demo.exe", "别切到记事本",
            "切到窗口，算了", "切换到浏览器并打开网页", "切到并启动记事本" }.All(t => Parse(t) == null),
            "No local switch for a path, compound request or correction");
        check(Parse("指一下G7，旁边写上候选位置") is { Requested: { Value: "G7", Note: "候选位置", Shape: MarkerShape.Arrow } } &&
            Parse("指一下H8，旁边写上改到正中央") is { Requested: { Value: "H8", Note: "改到正中央" } } &&
            Parse("指一下弹窗里的第二个保存，旁边写上先保存草稿") is { Ordinal:2, PopupOnly:true, Requested.Note:"先保存草稿" },
            "The browser and inline dialog walkthroughs retain the annotation text");
        const string one = """{"steps":[{"action":"switch","value":"记事本"}]}""";
        check(DesktopPlan.Decode(one) is { Steps:[{ Action:DesktopAction.Switch }] } &&
            DesktopPlan.DecodeForSession(one,true) == null &&
            DesktopPlan.Decode("""{"steps":[{"action":"switch","value":"记事本"},{"action":"type","value":"x"}]}""") == null &&
            DesktopPlan.Decode("""{"steps":[{"action":"switch","value":"记事本","x":0,"y":0}]}""") == null,
            "A switch is a standalone operation with no coordinates or guide permission");

        static InstantIntent Mark(string label,MarkerShape shape,int? ordinal=null,bool popup=false,string? note=null)
            => new(new(DesktopAction.Point,label,Shape:shape,Note:note),Ordinal:ordinal,PopupOnly:popup);
        check(Parse("圈出第二个保存")==Mark("保存",MarkerShape.Circle,2) &&
            Parse("圈出弹窗里的第二个保存")==Mark("保存",MarkerShape.Circle,2,true),
            "A duplicate label keeps its one-based ordinal and optional in-window popup scope");
        check(Parse("请在弹窗里框出第 2 个 Save As。")==Mark("Save As",MarkerShape.Box,2,true),
            "A spoken popup request keeps the exact visible English name");
        check(Parse("指一下第二个保存，旁边写上先保存草稿")==Mark("保存",MarkerShape.Arrow,2,note:"先保存草稿"),
            "A nearby note stays attached to the second named arrow");
        check(Parse("给预览画个箭头，标注先核对")==Mark("预览",MarkerShape.Arrow,note:"先核对") &&
            Parse("麻烦帮我给预览画一个箭头标注先核对。")==Mark("预览",MarkerShape.Arrow,note:"先核对"),
            "Spoken arrows preserve notes with or without a transcript comma");
        check(Parse("用箭头指向弹窗里的第一个预览，注明：请先核对")==
            Mark("预览",MarkerShape.Arrow,1,true,"请先核对") &&
            Parse("请把预览圈起来")==Mark("预览",MarkerShape.Circle) &&
            Parse("请用箭头标一下预览，在旁边加个注释先核对。")==Mark("预览",MarkerShape.Arrow,note:"先核对"),
            "Arrow and circle requests keep shape separate from label");
        foreach (var (spoken,n) in new[]{("九",9),("十",10),("十一",11),("二十",20),("三十二",32),("99",99)})
            check(Parse($"圈出第{spoken}个保存")==Mark("保存",MarkerShape.Circle,n),
                $"Ordinal {n} resolves consistently for spoken and numeric input");
        check(Parse("换成上面那个")==new InstantIntent(new(DesktopAction.Point,""),Adjacent:AdjacentPoint.Above) &&
            Parse("请换成下面那个。")==new InstantIntent(new(DesktopAction.Point,""),Adjacent:AdjacentPoint.Below),
            "A follow-up is an unresolved read-only reference to a prior mark");

        static bool Miss(params string?[] cases) => cases.All(s=>Parse(s)==null);
        check(Miss("向下翻……不，先别动","向下翻不对往上翻","向下翻，改成往上，算了","输入‘向下翻’",
            "输入向下翻","“向下翻”","向下翻？","在本页查找项目进度并复制","在本页查找然后输入内容"),
            "Quotes, mixed actions, questions and successive corrections never match the local shortcut");
        check(Miss("点击第二个保存","勾选第二个保存","取消勾选第二个保存","换成上面那个并点击",
            "指一下第二个保存然后点击","圈出保存，等等，先别动","圈出预览再点击保存","圈出保存并复制","圈出保存后按回车",
            "给预览画个箭头，标注先核对并点击确认","圈出‘输入保存’","请指出保存和提交"),
            "An instruction embedded in an annotation cannot become a write or a partial local match");
        check(Miss("圈出第0个保存","圈出第零个保存","圈出第01个保存","圈出第100个保存","圈出第二个",
            "圈出第二个第一个保存","圈出第二十零个保存","圈出弹窗里的","在弹窗里圈出弹窗里的保存","指一下上面那个"),
            "Invalid scope and ordinal cannot collapse to a shorter named lookup");
        check(Miss("指一下保存，旁边写上","框出保存，标注密码","圈出预览，标注 1 2 3 4 5 6",
            "给预览画个箭头，标注API_KEY","指出预览，旁边写上身份证号码","圈出预览，标注验证码",
            "圈出保存，标注邮箱","圈出保存，标注sk-synthetic","圈出保存，标注‘私密’","圈出预览，标注"+new string('字',37)),
            "Long, empty, quoted and potentially sensitive annotations stay outside local display");
        check(Miss(null,"","  ","往下一点","向下翻\n","圈出预\u202E览","圈出保存\t标注先核对",
            "请往下翻"+new string(' ',256),"圈出"+new string('字',65)),
            "Unbounded, incomplete or control-bearing utterances do not enter local planning");
    }
}
