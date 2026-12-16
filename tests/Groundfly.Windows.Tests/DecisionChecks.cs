using System.Diagnostics;
using System.IO;
using Groundfly.Core;
using Groundfly.Windows;

// Exercised against an isolated WinForms process and a separate WPF window.
// A test may only auto-approve the named Preview control in that fixture.
sealed class TestReview(Func<DecisionInput,CancellationToken,Task<DecisionResult?>> ask) : IDecider
{
    public int Calls { get; private set; }
    public Task<DecisionResult?> DecideAsync(DecisionInput input,CancellationToken ct)
    {
        Calls++;
        return ask(input,ct);
    }

    static TestReview Respond(DecisionResult? response) => new((_,_) => Task.FromResult(response));

    internal static async Task Guards(DesktopBar bar)
    {
        using var end = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = end.Token;
        var prompt = new DesktopPlan([new DesktopCommand(DesktopAction.Point,"Duplicate")]);
        var choose = Respond(new(Target:1, Confidence:.95));
        if (await bar.ExecutePlanAsync(prompt,false,ct,review:new(choose,"Point to the right-hand Duplicate button")) !=
            Outcome.Pointed || !bar.Highlighted || bar.Ready || choose.Calls != 1)
            throw new InvalidOperationException("Ambiguous read-only selection");
        var click = new DesktopPlan([new DesktopCommand(DesktopAction.Click,"Duplicate")]);
        if (await bar.ExecutePlanAsync(click,true,ct,review:new(choose,"Click Duplicate")) != Outcome.Rejected ||
            bar.Ready || bar.Highlighted || choose.Calls != 1) throw new InvalidOperationException("Ambiguous action");
        var plan = new DesktopPlan([new DesktopCommand(DesktopAction.Check,"Gridlines")]);
        if (await bar.ExecutePlanAsync(plan,true,ct,review:new(Respond(new(Replan:.98)),null)) != Outcome.Stale ||
            bar.Highlighted || bar.Ready) throw new InvalidOperationException("Old plan survived");
        foreach (var answer in new DecisionResult?[] {new(Risk:3.1, Confidence:.95, Replan:.01),null})
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var task = bar.ExecutePlanAsync(plan,true,stop.Token,review:new(Respond(answer),null));
            while (!task.IsCompleted && !bar.Ready) await Task.Delay(20,ct);
            if (!bar.Ready) throw new InvalidOperationException("Missing manual fallback");
            stop.Cancel();
            if (await task != Outcome.Stopped || bar.Ready) throw new InvalidOperationException("Late approval");
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<DecisionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new TestReview((_,_) => { entered.TrySetResult(); return late.Task; });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = bar.ExecutePlanAsync(plan,true,cancel.Token,review:new(slow,null));
        await entered.Task.WaitAsync(ct);
        cancel.Cancel();
        if (await pending.WaitAsync(ct)!= Outcome.Stopped) throw new InvalidOperationException("Late cancellation");
        late.SetResult(new(Risk:.1,Confidence:.99,Replan:0));
        await Task.Delay(100,ct);
        if (bar.Ready || bar.Highlighted) throw new InvalidOperationException("Late decision reused");
        Console.WriteLine("PASS / no action from ambiguous choices, stale plans, uncertain risk or late approvals");
    }
}

sealed class FixtureDecider(bool live, Action<string> trace) : IDecider
{
    readonly BailianDecider? cloud = live ? new(DashScopeOptions.FromEnvironment(),
        Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY") ?? "") : null;
    internal int Count { get; private set; }
    internal int Tokens { get; private set; }
    public async Task<DecisionResult?> DecideAsync(DecisionInput input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Count >= 4 || input.Frames.Length != (input.Stage == DecisionStage.After ? 2 : 1))
            throw new InvalidDataException("Unexpected fixture request");
        Count++;
        trace($"decision {Count} {input.Stage} started");
        long start = Stopwatch.GetTimestamp();
        DecisionResult? answer;
        try
        {
            answer = cloud == null ? input.Stage == DecisionStage.Before ?
                new(Risk:.4, Confidence:.91, Replan:.02, Addressed:.99, Complete:.99) :
                new(Done:.98,Replan:.03) : await cloud.DecideAsync(input,ct);
        }
        catch (InvalidDataException e) when (e.Data[nameof(FailureKind)] is FailureKind kind)
        {
            trace($"decision service rejected: {kind}");
            throw;
        }
        if (answer == null) throw new InvalidDataException("Decision unavailable");
        Tokens += answer.Tokens;
        trace($"decision {Count} {input.Stage} {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms, " +
            $"tokens {answer.Tokens}, stale {answer.Replan:F2}, risk {answer.Risk:F2}, verified {answer.Done:F2}");
        return answer;
    }

    internal async Task VerifyPreview(DesktopBar bar, CancellationToken token)
    {
        var plan = new DesktopPlan([new DesktopCommand(DesktopAction.Click,"预览")]);
        var task = bar.ExecutePlanAsync(plan,false,token,review:new(this,"点击预览，检查右侧的会议主题是否更新为项目复盘，并显示议程。"));
        while (!task.IsCompleted && !bar.Ready) await Task.Delay(25,token);
        if (!bar.Ready || bar.CurrentCommand != plan.Steps[0]) throw new InvalidDataException("No matching preview");
        await bar.ConfirmAsync();
        var outcome = await task;
        trace($"preview receipt {outcome}, decisions {Count}, decision input tokens {Tokens}");
        if (outcome != Outcome.Done || Count != 4) throw new InvalidDataException("No verified outcome");
    }
}
