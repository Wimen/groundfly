using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using Groundfly.Core;
using Microsoft.Win32;
using NAudio;
using NAudio.Wave;

namespace Groundfly.Windows;

internal static class MicrophoneAccess
{
    const string Consent = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    // These are best-effort, read-only hints. The device switch and desktop
    // switch apply to Win32. The per-user Store app switch is separate.
    // Never open a recording stream during preflight or cache the result.
    internal static MicrophoneIssue Check() =>
        Check(path => Registry.GetValue(path, "Value", null), () => WaveIn.DeviceCount);

    internal static MicrophoneIssue Check(Func<string, object?> read, Func<int> deviceCount)
    {
        bool Denied(string path)
        {
            try { return string.Equals(read(path) as string, "Deny", StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                // The caller may lack registry read access. That says nothing
                // about recording permission. Check the other switch as well.
                return false;
            }
        }
        if (Denied("HKEY_LOCAL_MACHINE" + Consent) || Denied("HKEY_CURRENT_USER" + Consent + @"\NonPackaged"))
            return MicrophoneIssue.Denied;
        try { return deviceCount() == 0 ? MicrophoneIssue.Missing : MicrophoneIssue.None; }
        catch (Exception ex) when (ex is MmException or ExternalException or TypeLoadException or
            TypeInitializationException or DllNotFoundException)
        {
            // WinMM will report an actual open failure during a permitted session.
            return MicrophoneIssue.None;
        }
    }

    // Only the native audio input path may classify a raw exception. Provider
    // access denials, timeouts and driver error text never reach the dialog.
    internal static MicrophoneIssue OpenFailure(Exception error) => error switch
    {
        UnauthorizedAccessException or SecurityException or Win32Exception { NativeErrorCode: 5 } or
            { HResult: unchecked((int)0x80070005) } => MicrophoneIssue.Denied,
        MmException { Result: MmResult.BadDeviceId or MmResult.NoDriver } => MicrophoneIssue.Missing,
        MmException { Result: MmResult.AlreadyAllocated or MmResult.HandleBusy } or
            { HResult: unchecked((int)0x8889000A) } => MicrophoneIssue.Busy,
        _ => MicrophoneIssue.Unavailable
    };

    internal static MicrophoneIssue Failure(Exception error) =>
        error is MicrophoneStalledException mic ? mic.Issue : MicrophoneIssue.None;

    internal static void Show(Window owner, MicrophoneIssue issue)
    {
        if (issue == MicrophoneIssue.None || !owner.IsVisible) return;
        new MicrophoneHelp(issue) { Owner = owner }.ShowDialog();
    }
}
