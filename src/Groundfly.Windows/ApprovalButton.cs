using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Groundfly.Windows;

// Each enable creates a new approval, including when the same step is
// previewed again. A release or queued Invoke cannot migrate to the next one.
public sealed class ApprovalButton : Button
{
    object? current, pressed;
    int armedAt;

    public ApprovalButton()
    {
        IsEnabledChanged += (_,_) =>
        {
            pressed = null;
            armedAt = Environment.TickCount;
            Volatile.Write(ref current, IsEnabled ? new object() : null);
        };
        Unloaded += (_,_) => pressed = null;
    }

    internal void BeginPress(int timestamp)
    {
        pressed = IsEnabled && unchecked(timestamp - armedAt) >= 0 ? current : null;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        BeginPress(e.Timestamp);
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            if (e.IsRepeat) { e.Handled = true; return; }
            BeginPress(e.Timestamp);
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClick() => Release();

    internal void Release()
    {
        var claim = pressed;
        pressed = null;
        Complete(claim);
    }

    void Complete(object? claim)
    {
        if (claim != null && claim == current && IsEnabled && IsVisible)
            base.OnClick();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(ApprovalButton owner) : ButtonAutomationPeer(owner), IInvokeProvider
    {
        public override object? GetPattern(PatternInterface pattern) =>
            pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);

        void IInvokeProvider.Invoke()
        {
            var claim = Volatile.Read(ref owner.current);
            if (claim == null) throw new System.Windows.Automation.ElementNotEnabledException();
            owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => owner.Complete(claim));
        }
    }
}
