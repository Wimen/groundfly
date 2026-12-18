using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

internal sealed partial class DesktopTarget
{
    // Inspect identity and editor metadata only. No value reads, focus
    // changes, command lookup or writes are part of a speculative preview.
    internal bool CanShowDraft(string? label,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Background || !Visible || !InputSurface.Available(Handle)) return false;
        var scope = ControlScope.Read(this);
        var root = AutomationElement.FromHandle(Handle);
        var editors = root.FindAll(TreeScope.Descendants,new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document)));
        if (editors.Count > 32) return false;
        bool found = false;
        foreach (AutomationElement item in editors)
        {
            ct.ThrowIfCancellationRequested();
            var info = item.Current;
            if (info.ProcessId != Pid || info.IsOffscreen || !info.IsEnabled) continue;
            // Check masks before even reading an accessible label. Ask
            // only for capability flags, never the Value or Text patterns.
            if (info.IsPassword || info.NativeWindowHandle != 0 &&
                !ClassicEdit.Supported(this,info.NativeWindowHandle)) return false;
            if (label != null && !Named(info,label)) continue;
            if (found || info.BoundingRectangle.IsEmpty || !scope.Frame.Contains(info.BoundingRectangle) ||
                DraftHint.Sensitive(info.Name) || ResultGate.Search(info.Name)) return false;
            if (info.NativeWindowHandle == 0 &&
                (item.GetCurrentPropertyValue(AutomationElement.IsValuePatternAvailableProperty) is not true ||
                 item.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty,true) is not false)) return false;
            found = true;
        }
        return found && scope == ControlScope.Read(this);
    }
}

public partial class DesktopBar
{
    // Use the existing one-line status slot so neither the caption nor
    // the stop button moves. A newer status always wins over restoration.
    sealed class DraftDisplay(DesktopTarget app,WindowTaskStamp stamp,string? label,uint tick,
        string status,DraftHint latest,CancellationTokenSource stop)
    {
        internal readonly DesktopTarget App = app;
        internal readonly WindowTaskStamp Stamp = stamp;
        internal readonly string? Label = label;
        internal readonly uint Tick = tick;
        internal readonly string Status = status;
        internal readonly CancellationTokenSource Stop = stop;
        internal DraftHint Latest = latest;
        internal string? Rendered;
    }

    DraftDisplay? draftDisplay;
    internal bool ShowingDraft => draftDisplay?.Rendered is { } text && LiveState.Text == text;

    void RetireDraft()
    {
        if (draftDisplay is not { } old) return;
        draftDisplay = null;
        old.Stop.Cancel();
        if (old.Rendered != null && LiveState.Text == old.Rendered) LiveState.Text = old.Status;
    }

    bool DraftAllowed => phase == VoicePhase.Thinking && !voiceInTask && LivePanel.IsVisible &&
        !target.Background && !dispatch.Busy && !submitting && pending is not { ReadOnly:false } && OwnsFocus();

    void UpdateDraftHint(DraftHint? hint,CancellationToken ct)
    {
        if (hint == null || ct.IsCancellationRequested || !DraftAllowed ||
            hint.Kind != DraftKind.Input && lastWrite == null || Native.LastInputTick() is not uint tick)
        {
            RetireDraft();
            return;
        }
        var label = hint.Kind == DraftKind.Input ? hint.Target : lastWrite?.Label;
        if (draftDisplay is { } card && card.App == target && card.Label == label)
        {
            card.Latest = hint;
            return;
        }
        RetireDraft();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(3));
        draftDisplay = new(target,TaskStamp(),label,tick,LiveState.Text,hint,stop);
        _ = PresentDraftAsync(draftDisplay);
    }

    async Task PresentDraftAsync(DraftDisplay card)
    {
        using var stop = card.Stop;
        var token = stop.Token;
        bool Current() => !token.IsCancellationRequested && draftDisplay == card && DraftAllowed &&
            target == card.App && TaskStamp() == card.Stamp && Native.LastInputTick() == card.Tick &&
            LiveState.Text == (card.Rendered ?? card.Status);
        try
        {
            // Fast complete calls need no intermediate flash or extra lookup.
            await Task.Delay(45,token);
            if (!Current()) return;
            using var watch = new ControlWatch(card.App);
            var before = watch.Version;
            if (!await Task.Run(()=>card.App.CanShowDraft(card.Label,token),token)
                .WaitAsync(TimeSpan.FromMilliseconds(550),token)) return;
            while (Current() && before == watch.Version)
            {
                var hint = card.Latest;
                var label = hint.Kind switch
                {
                    DraftKind.Append => "拟追加", DraftKind.NewLine => "拟另起一行",
                    DraftKind.Revision => "拟改为", _ => "拟输入"
                };
                string detail = hint.Excerpt ?? (hint.Characters == 0 ? "" : $"{hint.Characters} 字");
                string display = (detail.Length == 0 ? label : $"{label} · {detail}") +
                    (hint.Stage == DraftStage.Ready ? "" : "…");
                if (display != card.Rendered) LiveState.Text = card.Rendered = display;
                await Task.Delay(60,token);
            }
        }
        catch (Exception) { /* Losing a preview cannot cancel or restart an action. */ }
        finally { if (draftDisplay == card) RetireDraft(); }
    }
}
