namespace Groundfly.Core;

// Only pre-authorized operations use these delays. A duration of zero for
// guidance is never permission to perform the action being pointed out.
public static class PreviewTiming
{
    public const int Fast = 430, Normal = 850, Slow = 1500;
    public const int Transition = 650;

    public static int For(DesktopAction action, int preference = Normal)
    {
        if (action is DesktopAction.Point or DesktopAction.Annotation or DesktopAction.ScreenNote or DesktopAction.Explain)
            return 0;
        if (preference is Fast or Slow) return preference;
        // Changing the foreground is reversible. Keep a longer interruption
        // window before changing content, typing a key, or clicking a target.
        return action is DesktopAction.OpenApp or DesktopAction.Switch ? Transition : Normal;
    }
}
