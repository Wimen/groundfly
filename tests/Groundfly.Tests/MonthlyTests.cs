using Groundfly.Core;

static class MonthlyTests
{
    public static async Task Run(Action<bool, string> check)
    {
        foreach (string text in new[] { "把3月改成280", "请把三月的新增用户改为 280 人。", "C7=280", "把 c7 设为 280" })
            check(Commands.Parse(text) is { Mode: Mode.Apply, Targets.Count: 0, Edit: { Month: 3, Count: 280, Cell: "C7" } },
                "parse one bounded sample value");
        foreach (string text in new[] { "C12=0", "7月改成120", "3月改为-5", "把3月改成10000", "3月改为1.5", "C7=1 2", "C7=0011",
            "C7=SUM(C5:C6)", "请不要把C8设为7", "三月改成250，四月改成150", "C5==123", "C5=45\nC6=64", "C7=2+3" })
            check(Commands.Parse(text) == null, "reject an ambiguous, invalid or out-of-scope monthly edit");
        var data = MonthlySeries.Sample;
        for (int i = 1; i <= 6; ++i)
        {
            var local = Commands.Parse($"C{i+4}={i*10}");
            check(local?.Edit == new MonthEdit(i, i*10) && data.With(local.Edit).Total == data.Total - data[i] + i*10 &&
                data.With(local.Edit)[i] == i*10, "month maps to exactly one of the six rows");
        }
        check(data.With(new(1, 0))[1] == 0 && data.With(new(6, 9999))[6] == 9999 && data.Total == 1262, "series boundaries and original sum");
        foreach (var bad in new[] { """{"mode":"apply","month":7,"count":123}""", """{"mode":"apply","count":22}""",
            """{"mode":"apply","month":2,"count":"=1+1"}""", """{"mode":"apply","month":2,"count":1.2}""",
            """{"mode":"point","month":3,"count":42}""", """{"mode":"apply","month":3}""",
            """{"mode":"apply","month":2,"count":45,"color":"blue"}""", """{"mode":"apply","month":2,"month":3,"count":8}""",
            """{"mode":"apply","month":2,"count":9,"count":8}""", """{"mode":"apply","month":1,"count":10000}""",
            """{"mode":"apply","month":0,"count":7}""", """{"mode":"apply","month":5,"count":-7}""" })
            check(QwenTurn.Decode(bad) == null, "reject invalid numerical proposal");
        var goal = QwenTurn.Decode("""{"mode":"apply","month":3,"count":280}""")!;
        var point = QwenTurn.Decode("""{"mode":"point","month":3}""")!;
        var board = new Board();
        var controller = new ControlLoop(board, () => Task.CompletedTask);
        Task<Outcome> Run(Goal g) => controller.RunAsync(controller.Interrupt(), g);
        check(await Run(point) == Outcome.Pointed && board.Clicks == 0 && board.MarkedMonth is null, "month hint leaves data untouched");
        check(await Run(goal) == Outcome.Done && board.State.Series.March == 280 && board.State.Series.Total == 1391 &&
            await Run(goal) == Outcome.Done && board.Clicks == 1, "numerical data change and repeated request");
        check(await Run(Commands.Parse("把三月改成260")!) == Outcome.Done &&
            await Run(Commands.Parse("图例移到右边")!) == Outcome.Done && board.State.Series.March == 260 &&
            board.State.Series.Total == 1371 && board.State.Legend == Target.Right, "follow-up formatting preserves the corrected data");
        foreach (var invalid in new[] { new Goal(Mode.Apply, [], new(5, null)), new Goal(Mode.Point, [], new(2, 300)),
            new Goal(Mode.Apply, [Target.Blue], new(4, 200)), new Goal(Mode.Apply, [], new(0, 0)) })
            check(await Run(invalid) == Outcome.Rejected && board.Clicks == 3, "block malformed plans outside the decoder too");
        foreach (var variant in new[] { "interrupt", "stale", "focus", "token", "ignore", "missing" })
        {
            var b = new Board();
            using var cancel = new CancellationTokenSource();
            var pause = new TaskCompletionSource();
            var ctl = new ControlLoop(b, () => pause.Task);
            var run = ctl.RunAsync(ctl.Interrupt(), goal, cancel.Token);
            if (b.MarkedMonth != goal.Edit) throw new Exception("month preview");
            Outcome expected = Outcome.Stopped;
            switch (variant)
            {
                case "interrupt": ctl.Interrupt(); break;
                case "stale": b.State = b.State.With(new MonthEdit(3, 188)); expected = Outcome.Stale; break;
                case "focus": b.IsActive = false; expected = Outcome.LostFocus; break;
                case "token": cancel.Cancel(); break;
                case "ignore": b.IgnoreClick = true; expected = Outcome.Unverified; break;
                case "missing": b.Enabled = false; expected = Outcome.Stale; break;
            }
            pause.SetResult();
            check(await run == expected && b.MarkedMonth == null && b.State.Series.March != 280, "monthly preview " + variant);
        }
    }
}
