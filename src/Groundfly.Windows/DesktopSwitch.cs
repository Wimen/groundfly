using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    WindowChoice? switching;
    WindowCatalog.Opening? opening;
    DesktopCommand? switchRequest;
    IAppLaunch? switchApp;
    Action<DesktopMatch>? switchPreview;

    sealed record Destination(WindowChoice Window, string Label, string Detail)
    {
        public override string ToString() => Window.App;
    }

    void HideWindowChoices()
    {
        switchRequest = null;
        switchApp = null;
        switchPreview = null;
        if (Choices == null) return;
        Choices.ItemsSource = null;
        Chooser.Visibility = Visibility.Collapsed;
    }

    bool Activating(nint hwnd) => switching is { } window
        ? hwnd == window.Handle && GetWindowThreadProcessId(hwnd,out var pid) != 0 && pid == window.Pid
        : opening?.Activating(hwnd) == true;

    internal static bool IndependentLaunch(DesktopMatch match) =>
        match is { Method:Mechanism.Switch, RequireUniqueDestination:true, Application.CanPreview:true } &&
        match.Command == new DesktopCommand(DesktopAction.OpenApp,match.Command.Value);

    internal static (WindowChoice[] Windows, IAppLaunch? App) ResolveSwitch(DesktopCommand command, CancellationToken ct)
    {
        if (command.Action == DesktopAction.Switch)
        {
            if (command!=new DesktopCommand(DesktopAction.Switch,command.Value)) return ([],null);
            // A packaged app can be hosted by a different process. Use its
            // verified identity for the lookup, but never return a launch
            // target unless an existing window matches. A switch cannot open.
            if (InstalledApps.Product(command.Value) is { } product)
            {
                var installed=InstalledApps.Resolve(product,ct);
                if (installed==null) return ([],null);
                var matches=WindowCatalog.Find(product,ct,installed);
                return (matches,matches.Length==0 ? null : installed);
            }
            // Search all open browsers first. The OS default need not be
            // open, and a choice between windows always belongs to the user.
            var windows=WindowCatalog.Find(command.Value,ct);
            if (windows is [var only] && InstantCommand.BrowserAlias(command.Value)!=null &&
                WindowCatalog.ResolveBrowser(only.App,ct) is { } browser && browser.Matches(only.Handle))
                return (windows,browser);
            return (windows,null);
        }
        if (command != new DesktopCommand(DesktopAction.OpenApp,command.Value)) return ([],null);
        IAppLaunch? app = command.Value switch
        {
            "default" or "edge" or "chrome" or "firefox" => BrowserLaunch.Resolve(command.Value,ct),
            _ => InstalledApps.Resolve(command.Value,ct)
        };
        return app == null ? ([],null) : (WindowCatalog.Find(command.Value,ct,app),app);
    }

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
        WindowChoice[] choices;
        IAppLaunch? application;
        try
        {
            (choices,application) = await Task.Run(() => ResolveSwitch(command,token),token).WaitAsync(token);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            if (generation != version || target != selected || !OwnsFocus()) throw;
            Hint.Text = "查找应用超时，请再试一次。";
            return false;
        }
        ct.ThrowIfCancellationRequested();
        if (generation != version || target != selected || !OwnsFocus()) throw new OperationCanceledException();
        if (choices.Length == 0 && application == null)
        {
            Hint.Text = command.Action == DesktopAction.OpenApp
                ? "没有找到可直接打开的应用。请核对开始菜单中的完整应用名。"
                : "没有找到已打开的窗口。试试「打开」加应用名。";
            return false;
        }
        switchRequest = command;
        switchApp = application;
        switchPreview = preview;
        if (choices.Length <= 1)
            SelectDestination(choices.SingleOrDefault(),direct && application?.CanPreview != false &&
                ArmPreview(switchingWindow:true,fromDesktop:application != null));
        else
        {
            ActionLabel.Text = "切到哪个窗口？";
            Hint.Text = "";
            Chooser.Visibility = Visibility.Visible;
            Choices.ItemsSource = choices.Select((w,i) => new Destination(w,w.Title.Length==0
                ? application?.Name ?? WindowCatalog.DisplayName(w.Handle,w.App) : w.Title,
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

    void SelectDestination(WindowChoice? choice, bool automatic = false)
    {
        if (switchRequest == null || !IsVisible || submitting || !OwnsFocus() || choice == null && switchApp == null) return;
        var command = switchRequest;
        var notify = switchPreview;
        var application = switchApp;
        HideWindowChoices();
        var area = target.Frame;
        var match = pending = new DesktopMatch(command,area,area,[],Mechanism.Switch)
        {
            Destination = choice,
            Application = application,
            RequireUniqueDestination = automatic,
            Scope = automatic && foregroundInput != null && !target.Background ? ControlScope.Read(target) : null
        };
        if (utterance is { Stage:IntentStage.Ready } turn)
            match = pending = WithEvidence(match,turn,1);
        ActionLabel.Text = choice == null ? $"打开 {application!.Name}" :
            $"切换到 {application?.Name ?? WindowCatalog.DisplayName(choice.Handle,choice.App)}";
        Hint.Text = choice is { Title.Length:>0 } ? choice.Title :
            choice!=null ? (automatic ? "即将切换" : "确认后切换窗口") : (automatic ? "即将打开" : "确认后打开应用");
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
                if (LivePanel.IsVisible) ShowPhase(pending?.Destination == null ? "即将打开" : "即将切换");
                await Task.Delay(PreviewTiming.For(request.Action, PreviewMs),ct);
            }
            else
            {
                if (LivePanel.IsVisible) ShowPhase("等你确认");
                await gate.Task.WaitAsync(ct);
            }
            if (approval!=gate || pending is not { Method:Mechanism.Switch } chosen)
                throw new OperationCanceledException();
            var result=await CommitAsync(chosen,ct);
            applied?.Invoke(result);
            if (IsVisible && approval == gate && !ct.IsCancellationRequested) Hint.Text = result.Message;
            return result.Outcome;
        }
        catch (OperationCanceledException)
        {
            if (approval==gate)
            {
                InterruptPlan();
                if (IsVisible && !ct.IsCancellationRequested)
                    Hint.Text = "未能确认应用状态，请检查前台窗口。";
            }
            return Outcome.Stopped;
        }
        catch (DesktopDispatch.InputChanged changed)
        {
            if (approval==gate) Withdraw(changed.Message);
            return Outcome.Stopped;
        }
        catch (Exception failure)
        {
            StepFailed?.Invoke(failure);
            if (approval==gate) InterruptPlan();
            if (IsVisible && !ct.IsCancellationRequested)
                Hint.Text = failure is StaleView ? "画面已变化，旧操作已撤下。请重新指示。" : "窗口已变化，请重新指示。";
            return Outcome.Rejected;
        }
        finally { if (approval==gate) approval=null; }
    }

    async Task<Applied> ActivateWindow(DesktopMatch match, uint? retained,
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
            foreground = GetForegroundWindow();
            if (!Following || !TargetIsFront(foreground) || stamp != LastInputTick() ||
                (target.Background ? match.Application == null : match.Scope == null))
                throw new OperationCanceledException();
            source = new(target,match.Scope,stamp);
        }
        if (GetForegroundWindow() != foreground || !target.Desktop || !DesktopScreen.CanInteract())
            throw new InvalidOperationException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var next = match.Destination;
        if (next==null && match.Command.Action!=DesktopAction.OpenApp) throw new InvalidOperationException();
        var launch = next == null ? new WindowCatalog.Opening(match.Application ?? throw new InvalidOperationException()) : null;
        limit.CancelAfter(launch?.TimeoutMs ?? 3000);
        switching = next;
        opening = launch;
        submitting = true;
        Confirm.IsEnabled = false;
        Hint.Text = launch == null ? "正在切换…" : $"正在打开 {match.Application!.Name}…";
        try
        {
            var receipt = await dispatch.RunAsync(ticket => launch != null ? launch.Run(foreground,ticket,source) :
                    WindowCatalog.Activate(match.Destination!,foreground,ticket,uniqueRequest,source,match.Application,
                        switchOnly:match.Command.Action==DesktopAction.Switch),
                limit.Token,dispatchSession,DispatchStarted is { } started ? () => started(match) : null,
                match.Evidence?.LocalRevision, input);
            // The focus change was issued. Any loss of identity now leaves an
            // unknown result, even if attaching the new source throws.
            RequireFreshReview = true;
            if (generation != version || limit.IsCancellationRequested) return Applied.Unknown;
            if (receipt.Outcome != Outcome.Done) return receipt;
            if (launch != null) next = switching = launch.Verified;
            if (next == null || !Activating(GetForegroundWindow())) return Applied.Unknown;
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
            opening = null;
            submitting = false;
            if (ReferenceEquals(pending,match)) Clear();
            // Leave keyboard focus in the chosen app. A live conversation
            // keeps its non-activating controls, text mode returns to the dock.
            if (IsVisible && !Following && !IsActive && !CollaborationOpen) Close();
        }
    }
}
