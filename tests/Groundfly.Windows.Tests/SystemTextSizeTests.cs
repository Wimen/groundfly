using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;

internal static class SystemTextSizeTests
{
    internal static void FocusTransfer()
    {
        const int strip=11, settings=22;
        int requests=0;
        bool Activate(nint destination) => destination==settings && ++requests==1;
        DesktopBar.ApprovalFocus Start() => new(strip,settings,42);
        var transfer=Start();
        if (!Start().Ready(settings,42,true,Activate) || requests!=0 ||
            transfer.Ready(strip,42,true,Activate) || transfer.Ready(0,42,true,Activate) ||
            transfer.Ready(strip,42,true,Activate) || !transfer.Ready(settings,42,true,Activate) || requests!=1)
            throw new InvalidOperationException("Expected exactly one asynchronous focus transfer");

        void Interrupt(nint owner, uint? tick, bool available, bool denied=false)
        {
            requests=0;
            var pending=Start();
            try
            {
                pending.Ready(strip,42,true,page=>Activate(page) && !denied);
                pending.Ready(owner,tick,available,Activate);
            }
            catch (OperationCanceledException) when (requests==1) { return; }
            throw new InvalidOperationException("A cancelled Settings transfer continued");
        }
        Interrupt(33,42,true);
        Interrupt(settings,43,true);
        Interrupt(settings,null,true);
        Interrupt(settings,42,false);
        Interrupt(settings,42,true,denied:true);
        Console.WriteLine("PASS / Settings focus settles once, input, hidden windows and foreign focus cancel");
    }

    static void Hosted()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") is not ("Windows validation" or "Groundfly model comparison"))
            throw new InvalidOperationException("Requires an isolated hosted Windows desktop");
    }

    static string Code(string? text) => string.IsNullOrEmpty(text) ? "-" :
        text.Length<=180 && text.All(c=>char.IsAsciiLetterOrDigit(c) || "_-.#:/".Contains(c)) ? text : "(other)";

    // Inspect only the verified Settings process. Never log the signed-in
    // account, titles, control names, screenshots or contents of text boxes.
    internal static async Task DiagnoseAsync()
    {
        Hosted();
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var ct=limit.Token;
        int? initial=SystemTextSize.SavedPercent();
        Console.WriteLine($"TEXT / build={Environment.OSVersion.Version} persisted={initial?.ToString() ?? "absent"}");
        var open=await new DesktopDispatch().RunAsync(SystemTextSize.Open,ct);
        if (open.Outcome!=Outcome.Done)
        {
            Console.WriteLine("UNSUPPORTED / no foreground Windows Settings process for text size");
            return;
        }
        await Task.Delay(1800,ct);
        await Task.Run(()=>
        {
            var target=DesktopTarget.ForDesktop(Native.GetForegroundWindow());
            int pid=SystemTextSize.SettingsProcess(target);
            if (pid==0) throw new InvalidOperationException("Settings lost focus");
            var window=AutomationElement.FromHandle(target.Handle);
            Console.WriteLine($"TEXT / host PID={target.Pid} settings PID={pid} class={Code(window.Current.ClassName)}");
            var fields=window.FindAll(TreeScope.Descendants,new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Slider),
                new PropertyCondition(AutomationElement.IsRangeValuePatternAvailableProperty,true)));
            int sliders=0;
            foreach (AutomationElement field in fields.Cast<AutomationElement>().Take(120))
            {
                ct.ThrowIfCancellationRequested();
                var info=field.Current;
                if (info.ProcessId!=pid && info.ProcessId!=target.Pid) continue;
                string line=$"TEXT / {info.ControlType.ProgrammaticName} id={Code(info.AutomationId)} " +
                    $"class={Code(info.ClassName)} pid={info.ProcessId} enabled={info.IsEnabled} offscreen={info.IsOffscreen} " +
                    $"bounds={info.BoundingRectangle} invoke={field.TryGetCurrentPattern(InvokePattern.Pattern,out _)}";
                if (field.TryGetCurrentPattern(RangeValuePattern.Pattern,out var pattern))
                {
                    var v=((RangeValuePattern)pattern).Current;
                    line+=$" range={v.Minimum}..{v.Maximum} value={v.Value} step={v.SmallChange} readonly={v.IsReadOnly}";
                }
                if (info.ControlType==ControlType.Slider) sliders++;
                var parent=field;
                for(int i=0;i<6;i++)
                {
                    parent=TreeWalker.RawViewWalker.GetParent(parent);
                    if (parent==null || Automation.Compare(parent,window)) break;
                    line+=$" > {Code(parent.Current.AutomationId)}({Code(parent.Current.ClassName)})";
                }
                Console.WriteLine(line);
            }
            Console.WriteLine($"TEXT / {sliders} sliders, {fields.Count} candidate controls");
            if (sliders==0) Console.WriteLine("UNSUPPORTED / Windows did not expose a text-size slider");
        },ct).WaitAsync(ct);
        if (initial!=SystemTextSize.SavedPercent()) throw new InvalidOperationException("Text size changed during read-only probe");
        Console.WriteLine("TEXT / observation only, no setting changed");
    }
    static Task<SystemTextSize.State> Read(CancellationToken ct) =>
        Task.Run(()=>SystemTextSize.Observe(ct),ct).WaitAsync(ct);

    static async Task<SystemTextSize.State> Open(CancellationToken ct)
    {
        var result=await new DesktopDispatch().RunAsync(SystemTextSize.Open,ct);
        if (result.Outcome!=Outcome.Done) throw new InvalidOperationException("Unavailable Windows Settings");
        return await Read(ct);
    }

    static string Status(SystemTextSize.State state) =>
        $"slider={state.Percent}% persisted={state.RegistryPercent?.ToString() ?? "absent"}";

    static async Task Change(SystemTextSize.Change plan, CancellationToken ct)
    {
        int claims=0;
        var dispatch=new DesktopDispatch();
        var result=await dispatch.RunAsync(t=>SystemTextSize.Apply(plan,t),ct,
            onClaim:()=>Interlocked.Increment(ref claims));
        Console.WriteLine($"TEXT / goal={plan.Percent}% claims={claims} outcome={result.Outcome} " +
            $"persisted={SystemTextSize.SavedPercent()?.ToString() ?? "absent"}");
        if (result.Outcome!=Outcome.Done || claims!=1)
        {
            Console.WriteLine($"TEXT / receipt={result.Message}");
            throw new InvalidOperationException("Windows did not confirm the text-size change");
        }
    }

    // Only move the verified preview slider on this disposable machine.
    // This never clicks Apply or writes a persisted value.
    internal static void PreviewOnly(SystemTextSize.State state, int percent, CancellationToken ct)
    {
        Hosted();
        if (percent is <100 or >150) throw new ArgumentOutOfRangeException(nameof(percent));
        var target=state.Target;
        var window=AutomationElement.FromHandle(target.Handle);
        var sliders=window.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Slider));
        var slider=sliders.Cast<AutomationElement>().Single(s=>string.Join(',',s.GetRuntimeId())==state.SliderId);
        var range=(RangeValuePattern)slider.GetCurrentPattern(RangeValuePattern.Pattern);
        if (state.SettingsPid!=SystemTextSize.SettingsProcess(target) || slider.Current.ProcessId!=state.SettingsPid ||
            Native.GetForegroundWindow()!=target.Handle || !InputSurface.Available(target.Handle) ||
            ControlScope.Read(target)!=state.Scope || range.Current.Value!=state.Percent ||
            SystemTextSize.SavedPercent()!=state.RegistryPercent) throw new InvalidOperationException("Lost verified preview");
        ct.ThrowIfCancellationRequested();
        range.SetValue(percent);
    }

    // Exclusively test-side. A user's installed copy never restores settings
    // automatically. Restore through the actual Settings controls, not HKCU.
    internal static async Task RestoreAsync(SystemTextSize.State original,CancellationToken ct)
    {
        Hosted();
        if (original.Percent is <100 or >150 || original.Percent!=(original.RegistryPercent??100))
            throw new InvalidOperationException("The initial scale is not restorable");
        var state=await Open(ct);
        Console.WriteLine("TEXT / before restore "+Status(state));
        if (state.Percent!=(state.RegistryPercent??100))
        {
            await Task.Run(()=>PreviewOnly(state,state.RegistryPercent??100,ct),ct).WaitAsync(ct);
            await Task.Delay(300,ct);
            state=await Read(ct);
        }
        if (state.Percent!=original.Percent)
            await Change(SystemTextSize.Plan(state,original.Percent),ct);
        var restored=await Read(ct);
        if (restored.Percent!=original.Percent || (restored.RegistryPercent??100)!=original.Percent)
            throw new InvalidOperationException("Windows text size was not restored");
        Console.WriteLine("TEXT / restored "+Status(restored));
    }

    internal static async Task RunAsync()
    {
        Hosted();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(48));
        var ct=timeout.Token;
        var original=await Open(ct);
        Console.WriteLine("TEXT / initial "+Status(original));
        var plan=SystemTextSize.Plan(original);
        if (plan.Percent!=original.Percent+10 || plan.Percent>150 ||
            SystemTextSize.Plan(original,plan.Percent)!=plan) throw new InvalidOperationException("Wrong target");
        foreach (int invalid in new[] { 99,151 })
        {
            try { _=SystemTextSize.Plan(original,invalid); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException("Out-of-range plan accepted");
        }
        try
        {
            using var cancel=new CancellationTokenSource();
            cancel.Cancel();
            try
            {
                await new DesktopDispatch().RunAsync(t=>SystemTextSize.Apply(plan,t),cancel.Token);
                throw new InvalidOperationException("Cancelled change was accepted");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }

            // Interrupt after resolving and claiming the actual Settings
            // controls, immediately before the first permitted UIA write.
            var dispatch=new DesktopDispatch();
            using var interrupt=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var stopped=await dispatch.RunAsync(t=>SystemTextSize.Apply(plan,t),interrupt.Token,
                onClaim:interrupt.Cancel);
            while (dispatch.Busy) await Task.Delay(20,ct);
            if (!interrupt.IsCancellationRequested || stopped.Outcome!=Outcome.Unverified)
                throw new InvalidOperationException("Failed to stop at the dispatch boundary");
            var still=await Read(ct);
            if (still.Percent!=original.Percent || still.RegistryPercent!=original.RegistryPercent)
                throw new InvalidOperationException("Preview changed a Windows setting");
            Console.WriteLine("TEXT / cancelled before dispatch and before native write, "+Status(still));
            await Change(plan,ct);
            var applied=await Read(ct);
            if (applied.Percent!=plan.Percent || applied.RegistryPercent!=plan.Percent)
                throw new InvalidOperationException("Text-size readback disagreed");
            Console.WriteLine("TEXT / changed "+Status(applied));
        }
        finally
        {
            using var recovery=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await RestoreAsync(original,recovery.Token);
        }
        Console.WriteLine("PASS / native Settings preview, cancellation, apply, independent readback and restore");
    }
}
