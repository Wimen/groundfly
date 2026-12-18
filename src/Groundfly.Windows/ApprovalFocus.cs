namespace Groundfly.Windows;

public partial class DesktopBar
{
    sealed class ApprovalInterrupted(string reason) : OperationCanceledException(reason);

    // Activating another input queue can return before Windows has given it
    // the foreground. Request the transfer once, only from our own strip.
    internal sealed class ApprovalFocus(nint strip,nint destination,uint approval)
    {
        bool requested;

        internal bool Ready(nint foreground,uint? tick,bool available,Func<nint,bool> activate)
        {
            if (!available || strip==0 || destination==0 || strip==destination)
                throw new ApprovalInterrupted("window-changed");
            if (tick!=approval) throw new ApprovalInterrupted("new-input");
            if (foreground==destination) return true;
            if (foreground!=strip && !(requested && foreground==0)) throw new ApprovalInterrupted("focus-lost");
            if (!requested)
            {
                requested=true;
                if (!activate(destination)) throw new ApprovalInterrupted("focus-denied");
            }
            return false;
        }
    }
}
