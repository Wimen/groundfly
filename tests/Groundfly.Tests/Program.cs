using Groundfly.Core;

if (args is ["--rtc-loopback"])
{
    try { await RtcLoopback.Run(); }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Native RTC probe failed ({error.GetType().Name})");
        Environment.ExitCode = 1;
    }
    return;
}

int count = 0;
void Check(bool result, string name)
{
    if (!result) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {++count}: {name}");
}

var board = new Board();
var loop = new ControlLoop(board, () => Task.CompletedTask);
var goal = Commands.Parse("把折线图改成柱状图，图例放右边，颜色改成橙色")!;
Check(goal is { Mode: Mode.Apply } && goal.Targets.SequenceEqual([Target.Bar, Target.Right, Target.Orange]), "Chinese compound goal");
var ticket = loop.Interrupt();
Check(await loop.RunAsync(ticket, goal!) == Outcome.Done && board.Clicks == 3 && board.State == new Chart(Target.Bar, Target.Right, Target.Orange), "three verified actions");
Check(await loop.RunAsync(ticket, goal!) == Outcome.Duplicate, "duplicate receipt ignored");
Check(await loop.RunAsync(loop.Interrupt(), goal!) == Outcome.Done && board.Clicks == 3, "skip existing state");
Check(await loop.RunAsync(loop.Interrupt(), Commands.Parse("指出柱状图在哪里")!) == Outcome.Pointed && board.Clicks == 3, "point without executing");
foreach (var text in new[] { "", "不要改成橙色", "删除文件", "蓝色和橙色", "图例放右边，然后提交订单" })
    Check(Commands.Parse(text) == null, "reject ambiguous or unknown text: " + text);

var one = Commands.Parse("改成橙色")!;
async Task<Outcome> Race(Action<Board, ControlLoop> between)
{
    var b = new Board();
    var pause = new TaskCompletionSource();
    var ctl = new ControlLoop(b, () => pause.Task);
    var request = ctl.RunAsync(ctl.Interrupt(), one);
    between(b, ctl);
    pause.SetResult();
    var result = await request;
    if (b.Clicks != 0 || b.Marked != null) throw new Exception("unexpected side effects");
    return result;
}
Check(await Race((_, c) => c.Interrupt()) == Outcome.Stopped, "stop during preview");
Check(await Race((b, _) => b.IsActive = false) == Outcome.LostFocus, "focus lost");
Check(await Race((b, _) => b.State = new Chart(Target.Bar)) == Outcome.Stale, "chart changed");
Check(await Race((b, _) => b.Enabled = false) == Outcome.Stale, "missing button");
var broken = new Board { IgnoreClick = true };
var verify = new ControlLoop(broken, () => Task.CompletedTask);
Check(await verify.RunAsync(verify.Interrupt(), goal!) == Outcome.Unverified && broken.Clicks == 1, "stop on unverified change");
for (int i = 0; i < 100; i++)
{
    var b = new Board();
    var pause = new TaskCompletionSource();
    var ctl = new ControlLoop(b, () => pause.Task);
    var old = ctl.RunAsync(ctl.Interrupt(), goal!);
    var fresh = ctl.RunAsync(ctl.Interrupt(), one);
    pause.SetResult();
    if (await old != Outcome.Stopped || await fresh != Outcome.Done || b.Clicks != 1 ||
        b.State != new Chart(Color: Target.Orange)) throw new Exception("cancel race");
}
Check(true, "100 superseded requests cannot affect the next command");
Check(DesktopCommand.Parse("指出 文件") == new DesktopCommand(DesktopAction.Point, "文件"), "point at a named desktop control");
Check(DesktopCommand.Parse("点击  预览") == new DesktopCommand(DesktopAction.Click, "预览"), "click uses a literal name");
Check(DesktopCommand.Parse("TYPE hello  world") == new DesktopCommand(DesktopAction.Fill, "hello  world"), "fill preserves internal spaces");
foreach (var invalid in new[] { "", "点击", "打开文件", "type a\nb", "click x\t", new string('字', 260) })
    Check(DesktopCommand.Parse(invalid) == null, "reject unsupported desktop syntax");
var demo = new Board();
var guide = new ControlLoop(demo, () => Task.CompletedTask);
async Task<Outcome> Ask(string phrase) => await guide.RunAsync(guide.Interrupt(), Commands.Parse(phrase)!);
Check(await Ask("在哪里改图表类型？") == Outcome.Pointed && demo.Clicks == 0,
    "guide to both mutually exclusive chart controls without changing the chart");
Check(await Ask("改成柱状图，图例放到底部") == Outcome.Done && demo.State == new Chart(Target.Bar) && demo.Clicks == 1,
    "convert to bars while leaving the bottom legend alone");
Check(await Ask("保留柱状图，图例移到右边") == Outcome.Done && demo.State == new Chart(Target.Bar, Target.Right) && demo.Clicks == 2,
    "second chart instruction only moves the legend");
Check(await guide.RunAsync(guide.Interrupt(), new Goal(Mode.Apply, [Target.Line, Target.Bar])) == Outcome.Rejected &&
    await guide.RunAsync(guide.Interrupt(), new Goal(Mode.Point, [Target.Bar, Target.Bar])) == Outcome.Rejected &&
    demo.Clicks == 2, "never apply conflicting edits or point at duplicate targets");
InstantCommandTests.Run(Check);
BrowserCommandTests.Run(Check);
await CollaborationTests.Run(Check);
await RtcConnectionTests.Run(Check);
await ConnectionCheckTests.Run(Check);
await ImageObserverTests.Run(Check);
await ConversationTests.TaskVoiceChecks(Check);
await ConversationTests.SpokenPlanRetryChecks(Check);
await ConversationTests.TrackTaskChecks(Check);
await MonthlyTests.Run(Check);
WorkbookTests.Run(Check);
ExcelObjectTests.Run(Check);
SpeechOnsetTests.Run(Check);
await VoiceTests.Run(Check);
TextDraftTests.Run(Check);
await PlanTests.Run(Check);
await TypedRequestTests.Run(Check);
await WindowTaskTests.Run(Check);
await MossUsageTests.Run(Check);
await MossTests.Run(Check);
await MossLiveTests.Run(Check);
await DecisionTests.Run(Check);
await ConversationTests.Run(Check);
await FrameTimingTests.Run(Check);
await MediaFailureTests.Run(Check);
AccessibilityWarmupTests.Run(Check);
DisplayMapTests.Run(Check);
await ScreenTimelineTests.Run(Check);
await LiveIntentTests.Run(Check);
MarkChangeTests.Run(Check);
Console.WriteLine($"{count} checks passed");

sealed class Board : IChartSurface
{
    public bool IsActive { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool IgnoreClick { get; set; }
    public Chart State { get; set; } = new();
    public int Clicks { get; private set; }
    public Target? Marked { get; private set; }
    public Chart Read() => State;
    public void Preview(Target target) => Marked = target;
    public MonthEdit? MarkedMonth { get; private set; }
    public void Preview(MonthEdit month) => MarkedMonth = month;
    public void ClearPreview() { Marked = null; MarkedMonth = null; }
    public bool TryEdit(MonthEdit month)
    {
        if (!Enabled || month != MarkedMonth) return false;
        Clicks++;
        if (!IgnoreClick) State = State.With(month);
        return true;
    }
    public bool TryClick(Target target)
    {
        if (!Enabled || Marked != target) return false;
        Clicks++;
        if (!IgnoreClick) State = State.With(target);
        return true;
    }
}
