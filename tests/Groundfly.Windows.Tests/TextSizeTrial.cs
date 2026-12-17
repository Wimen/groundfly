using Groundfly.Core;
using Groundfly.Windows;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

static partial class Program
{
    static int TextSizeTrial(bool live)
    {
        if (!NotepadJob(live) || MeetingFilm.Requested) return 2;
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_) =>
        {
            try
            {
                Clock.Restart();
                if (DayRecorder.Allowed && !live) await CheckTextSize(false,true);
                await CheckTextSize(live,false);
                app.Shutdown(0);
            }
            catch(Exception ex)
            {
                Console.Error.WriteLine($"FAIL / text size trial, stage {phase}, " +
                    (ex is PracticeFailure ? ex.Message : MossTrial.Category(ex)));
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task CheckTextSize(bool live,bool cancel)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var ct=limit.Token;
        int initial=SystemTextSize.SavedPercent()??100;
        if (initial!=100) throw new PracticeFailure("expected the default text scale");
        var bar=new DesktopBar(DesktopTarget.ForDesktop(0));
        SystemTextSize.State? before=null;
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(260,ct);
            if (!bar.IsActive) throw new PracticeFailure("no active command input");
            bar.StepFailed+=ex=>Mark($"text size stopped in {ex.TargetSite?.Name}, {ex.GetType().Name}");
            Task exercise;
            if (live)
            {
                var command=await SpokenTextSize(bar,ct);
                if (command!=new DesktopCommand(DesktopAction.TextSize,"larger"))
                    throw new PracticeFailure("model did not ask for one larger step");
                Mark("Qwen selected a single text_size increase");
                exercise=bar.ChangeTextSizeAsync(command);
            }
            else
            {
                Mark("typed command from the desktop");
                bar.Command.Text="帮我把 Windows 系统文字调大一点。";
                exercise=bar.PreviewAsync(direct:true);
            }
            while (!exercise.IsCompleted && !bar.TaskApply.IsEnabled) await Task.Delay(30,ct);
            if (exercise.IsCompleted) await exercise;
            await Task.Delay(380,ct);
            var preview=bar.SettingPreview;
            if (preview?.Percent!=110 || preview.Before.Percent!=initial ||
                bar.CurrentTarget!=preview.Before.Target || !bar.Highlighted || !bar.TaskApply.IsVisible ||
                !bar.TaskApply.IsEnabled || !bar.CollaborationOpen || !bar.TaskDetail.Text.Contains("110%") ||
                (SystemTextSize.SavedPercent()??100)!=initial)
                throw new PracticeFailure("incorrect or missing review in the real bar");
            before=preview.Before;
            Mark("visible text size preview 100 to 110, no persisted change");
            if (cancel)
            {
                FloatingTests.SettingsEscape(bar.CurrentTarget);
                await exercise.WaitAsync(TimeSpan.FromSeconds(4),ct);
                await Task.Delay(350,ct);
                if (bar.IsVisible || (SystemTextSize.SavedPercent()??100)!=initial ||
                    (await Task.Run(()=>SystemTextSize.Observe(ct),ct)).Percent!=initial)
                    throw new PracticeFailure("Escape did not leave the original setting intact");
                Mark("PASS / Escape closed the real preview, slider and persisted value unchanged");
                return;
            }
            var peer=UIElementAutomationPeer.CreatePeerForElement(bar.TaskApply);
            if (peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
                throw new PracticeFailure("inaccessible approval button");
            Mark("simulated user invokes Apply once");
            invoke.Invoke();
            await exercise.WaitAsync(ct);
            var actual=await Task.Run(()=>SystemTextSize.Observe(ct),ct);
            if (bar.TaskApply.IsEnabled || actual.Percent!=110 || SystemTextSize.SavedPercent()!=110 ||
                !bar.TaskTitle.Text.Contains("110%") || !bar.TaskRestore.IsEnabled || bar.Highlighted)
                throw new PracticeFailure("missing verified result");
            Mark("actual Windows Settings slider and persisted system value both read 110");
            if (!live && DayRecorder.Allowed)
            {
                // A user starts a different change in Settings before touching
                // the old Groundfly Restore button. Leave both values alone.
                await Task.Run(()=>SystemTextSizeTests.PreviewOnly(actual,125,ct),ct);
                await Task.Delay(450,ct);
                var undo=UIElementAutomationPeer.CreatePeerForElement(bar.TaskRestore);
                if (undo?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider restore)
                    throw new PracticeFailure("missing restore action");
                restore.Invoke();
                for (int i=0;i<75 && bar.TaskTitle.Text!="设置已变化";i++) await Task.Delay(80,ct);
                var manual=await Task.Run(()=>SystemTextSize.Observe(ct),ct);
                if (bar.TaskTitle.Text!="设置已变化" || bar.TaskRestore.IsEnabled || manual.Percent!=125 ||
                    manual.RegistryPercent!=110 || SystemTextSize.SavedPercent()!=110)
                    throw new PracticeFailure("stale restore did not protect the user's pending slider value");
                Mark("PASS / stale Restore preserved manual preview 125 and persisted value 110");
            }
        }
        finally
        {
            if (bar.IsVisible) bar.Close();
            if (before!=null && !cancel)
            {
                using var restore=new CancellationTokenSource(TimeSpan.FromSeconds(45));
                await SystemTextSizeTests.RestoreAsync(before,restore.Token);
            }
        }
        Mark($"PASS / {(live ? "synthetic speech to Qwen" : "typed input")} to Windows text size with one approval and restore");
    }

    static async Task<DesktopCommand> SpokenTextSize(DesktopBar bar,CancellationToken ct)
    {
        var pcm=LoadFixture("text-size.wav","297CF63D40AB6F4972C967C9C023C34EC24B6AB352EBF9A0F8DA4C532372E431");
        var layout=await Task.Run(DesktopScreen.Capture,ct);
        var image=SyntheticSurface(false);
        using var client=new DashScopeWire();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(24));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        using var hardStop=limit.Token.Register(client.Dispose);
        var wire=new SessionWire(client,Mark);
        await ConnectForTest(client,limit.Token);
        DesktopCommand? requested=null;
        Mark("one synthetic Mandarin request over a neutral image, no Settings pixels");
        try
        {
            await bar.RunDesktopSessionAsync(wire,Replay(pcm,null),layout,true,stop.Token,
                scopedSource:_=>Task.FromResult(image),handoff:step=>{ requested=step; stop.Cancel(); });
        }
        catch (OperationCanceledException) when (requested!=null && !limit.IsCancellationRequested) { }
        limit.Token.ThrowIfCancellationRequested();
        if (requested==null || wire.SpeechStarts!=1 || wire.Images==0 || !wire.LastWasTool)
            throw new PracticeFailure("no text size proposal");
        return requested;
    }
}
