using System.Runtime.InteropServices;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// A WinForms checkbox can take foreground or replace its automation peer
// while processing Toggle(). Once the native call starts, retry observation
// only. A second toggle would reverse the user's change.
internal static class ToggleReceipt
{
    internal static Applied AfterClaim(DesktopMatch source, Action toggle, Func<ToggleState> read,
        Func<DesktopMatch> locate, Func<bool> sameWindow, CancellationToken ct)
    {
        var desired = source.Checked == ToggleState.Off ? ToggleState.On : ToggleState.Off;
        var done = new Applied(Outcome.Done, "已核对勾选状态");
        bool Current() => !ct.IsCancellationRequested && sameWindow();
        static bool ProviderError(Exception ex) =>
            ex is ElementNotAvailableException or COMException or InvalidOperationException;

        try
        {
            toggle();
            for (var i=0; i<3 && Current(); i++)
            {
                if (read() == desired && Current()) return done;
                if (ct.WaitHandle.WaitOne(35)) return Applied.Unknown;
            }
        }
        catch (Exception ex) when (ProviderError(ex))
        {
            // UIA may fail to return even though the target already toggled.
        }

        // Locate by the original command, requiring an unambiguous match in
        // the same process, control, client geometry and desktop scope.
        for (var i=0; i<3 && Current(); i++)
        {
            try
            {
                var fresh = locate();
                if (!Current() || fresh.Method != Mechanism.Toggle || !fresh.IsCheckbox ||
                    fresh.Scope == null || fresh.Scope != source.Scope || fresh.Frame != source.Frame ||
                    fresh.Bounds != source.Bounds || !fresh.Id.SequenceEqual(source.Id) ||
                    fresh.Command != source.Command) return Applied.Unknown;
                if (fresh.Checked == desired) return done;
            }
            catch (Exception ex) when (ProviderError(ex)) { return Applied.Unknown; }
            if (i<2 && ct.WaitHandle.WaitOne(70)) break;
        }
        return Applied.Unknown;
    }
}
