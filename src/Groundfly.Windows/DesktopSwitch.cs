using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    WindowChoice? switching;
    DesktopCommand? switchRequest;
    Action<DesktopMatch>? switchPreview;

    sealed record Destination(WindowChoice Window, string Label, string Detail)
    {
        public override string ToString() => Window.App;
    }

    void HideWindowChoices()
    {
        switchRequest = null;
        switchPreview = null;
        if (Choices == null) return;
        Choices.ItemsSource = null;
        Chooser.Visibility = Visibility.Collapsed;
    }

    bool Activating(nint hwnd) => switching is { } window && hwnd == window.Handle &&
        GetWindowThreadProcessId(hwnd,out var pid) != 0 && pid == window.Pid;

    // Titles are displayed only on this machine, in the excluded bar. They
    // never enter tool results or the list of words for speech recognition.
    async Task<bool> OfferSwitch(DesktopCommand command, CancellationToken ct, Action<DesktopMatch>? preview = null, bool direct = false)
    {
        if (!target.Desktop)
        {
            Hint.Text = "当前只共享了一个窗口。请从悬浮条发起应用切换。";
            return false;
        }
        if (dispatch.Busy) { Hint.Text = ProviderBusy; return false; }
        int generation = version;
        var selected = target;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(2600);
        var token = limit.Token;
        var choices = await Task.Run(() => WindowCatalog.Find(command.Value,token),token).WaitAsync(token);
        ct.ThrowIfCancellationRequested();
        if (generation != version || target != selected || !OwnsFocus()) throw new OperationCanceledException();
        if (choices.Length == 0)
        {
            Hint.Text = "没有找到匹配的已打开窗口。请先打开应用。";
            return false;
        }
        switchRequest = command;
        switchPreview = preview;
        if (choices.Length == 1) SelectDestination(choices[0],direct && ArmPreview(switchingWindow:true));
        else
        {
            ActionLabel.Text = "切到哪个窗口？";
            Hint.Text = "";
            Chooser.Visibility = Visibility.Visible;
            Choices.ItemsSource = choices.Select((w,i) => new Destination(w,w.Title,
                $"{i+1}   ·   {WindowCatalog.DisplayName(w.Handle,w.App)}" + (w.Minimized ? "   ·   已最小化" : ""))).ToArray();
            Position();
        }
        return true;
    }

    void ChooseWindow(object sender, SelectionChangedEventArgs args)
    {
        if (switchRequest != null && Choices.SelectedItem is Destination item)
            SelectDestination(item.Window);
    }

    void SelectDestination(WindowChoice choice, bool automatic = false)
    {
        if (switchRequest == null || !IsVisible || submitting || !OwnsFocus()) return;
        var command = switchRequest;
        var notify = switchPreview;
        HideWindowChoices();
        var area = target.Frame;
        var match = pending = new DesktopMatch(command,area,area,[],Mechanism.Switch)
        {
            Destination = choice,
            RequireUniqueDestination = automatic,
            Scope = automatic && foregroundInput != null ? ControlScope.Read(target) : null
        };
        if (utterance is { Stage:IntentStage.Ready } turn)
            match = pending = WithEvidence(match,turn,1);
        ActionLabel.Text = $"切换到 {WindowCatalog.DisplayName(choice.Handle,choice.App)}";
        Hint.Text = choice.Title;
        Position();
        Confirm.IsEnabled = !automatic;
        notify?.Invoke(match);
        if (!automatic) ConfirmationAvailable?.Invoke(match);
    }

    async Task<Outcome> RunSwitch(DesktopCommand request, CancellationToken ct,
        Action<DesktopMatch>? preview, Action<Applied>? applied, bool direct)
    {
        var gate = approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (!await OfferSwitch(request,ct,preview,direct)) return Outcome.Rejected;
            if (guard != null)
            {
                if (LivePanel.IsVisible) ShowPhase("即将切换");
                await Task.Delay(PreviewMs,ct);
            }
            else
            {
                if (LivePanel.IsVisible) ShowPhase("等你确认");
                await gate.Task.WaitAsync(ct);
            }
            if (approval!=gate || pending is not { Destination:not null } chosen)
                throw new OperationCanceledException();
            var result=await CommitAsync(chosen,ct);
            applied?.Invoke(result);
            if (IsVisible && approval == gate && !ct.IsCancellationRequested) Hint.Text = result.Message;
            return result.Outcome;
        }
        catch (OperationCanceledException)
        {
            if (approval==gate) InterruptPlan();
            return Outcome.Stopped;
        }
        catch (DesktopDispatch.InputChanged changed)
        {
            if (approval==gate) Withdraw(changed.Message);
            return Outcome.Stopped;
        }
        catch (Exception)
        {
            if (approval==gate) InterruptPlan();
            if (IsVisible && !ct.IsCancellationRequested) Hint.Text="窗口已变化，请重新指示。";
            return Outcome.Rejected;
        }
        finally { if (approval==gate) approval=null; }
    }

    async Task<Applied> ActivateWindow(DesktopMatch match, WindowChoice next, uint? retained,
        DesktopDispatch.PreviewInput? input, CancellationToken ct)
    {
        int generation = version;
        var foreground = new WindowInteropHelper(this).Handle;
        // The bar can own focus for either an automatic or a confirmed switch.
        // Only an explicit confirmation can disambiguate duplicate windows.
        var uniqueRequest = match.RequireUniqueDestination ? match.Command.Value : null;
        WindowCatalog.VoiceSource? source = null;
        if (retained is { } stamp)
        {
            if (!Following || target.Background || match.Scope is not { } scope || stamp != LastInputTick())
                throw new OperationCanceledException();
            foreground = target.Handle;
            source = new(target, scope, stamp);
        }
        if (GetForegroundWindow() != foreground || !target.Desktop || !DesktopScreen.CanInteract())
            throw new InvalidOperationException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(3000);
        switching = next;
        submitting = true;
        Confirm.IsEnabled = false;
        Hint.Text = "正在切换…";
        try
        {
            var receipt = await dispatch.RunAsync(ticket => WindowCatalog.Activate(next,foreground,ticket,uniqueRequest,source),
                limit.Token,dispatchSession,DispatchStarted is { } started ? () => started(match) : null,
                match.Evidence?.LocalRevision, input);
            // The focus change was issued. Any loss of identity now leaves an
            // unknown result, even if attaching the new source throws.
            RequireFreshReview = true;
            if (generation != version || limit.IsCancellationRequested) return Applied.Unknown;
            if (receipt.Outcome != Outcome.Done) return receipt;
            if (!Activating(GetForegroundWindow())) return Applied.Unknown;
            ForgetReference();
            try
            {
                var fresh = DesktopTarget.ForDesktop(next.Handle);
                if (fresh.Background || fresh.Pid != next.Pid || ControlScope.Read(fresh).ProcessStart != next.ProcessStart ||
                    !Activating(GetForegroundWindow()) || limit.IsCancellationRequested) return Applied.Unknown;
                AdoptForeground(fresh);
                RequireFreshReview = false;
                return receipt;
            }
            catch (Exception) { return Applied.Unknown; }
        }
        finally
        {
            switching = null;
            submitting = false;
            if (ReferenceEquals(pending,match)) Clear();
            // Leave keyboard focus in the chosen app. A live conversation
            // keeps its non-activating controls, text mode returns to the dock.
            if (IsVisible && !Following && !IsActive) Close();
        }
    }
}
