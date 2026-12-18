using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using NAudio;

static class MicrophoneAccessTests
{
    internal static async Task Run(MainWindow owner)
    {
        const string root = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        const string device = "HKEY_LOCAL_MACHINE" + root;
        const string desktop = "HKEY_CURRENT_USER" + root + @"\NonPackaged";
        var values = new Dictionary<string,string> { [device] = "Deny", [desktop] = "Allow" };
        static int DoNotCount() => throw new InvalidOperationException("Checked devices despite denied access");
        void Expect(MicrophoneIssue expected, MicrophoneIssue actual)
        {
            if (expected != actual) throw new InvalidOperationException($"Expected {expected}, got {actual}");
        }
        Expect(MicrophoneIssue.Denied, MicrophoneAccess.Check(key => values[key], DoNotCount));
        values[device] = "Allow";
        values[desktop] = "deny";
        Expect(MicrophoneIssue.Denied, MicrophoneAccess.Check(key => values[key], DoNotCount));
        Expect(MicrophoneIssue.Denied, MicrophoneAccess.Check(key => key == device
            ? throw new UnauthorizedAccessException() : values[key], DoNotCount));
        values[desktop] = "Allow";
        Expect(MicrophoneIssue.None, MicrophoneAccess.Check(key => values[key], () => 1));
        Expect(MicrophoneIssue.Missing, MicrophoneAccess.Check(key => values[key], () => 0));
        Expect(MicrophoneIssue.None, MicrophoneAccess.Check(_ => null, () => 1));
        Expect(MicrophoneIssue.None, MicrophoneAccess.Check(_ => throw new UnauthorizedAccessException(), () => 1));
        Expect(MicrophoneIssue.None, MicrophoneAccess.Check(_ => "Prompt", () => throw new DllNotFoundException()));
        Expect(MicrophoneIssue.Missing, MicrophoneAccess.OpenFailure(new MmException(MmResult.BadDeviceId,"waveInOpen")));
        Expect(MicrophoneIssue.Busy, MicrophoneAccess.OpenFailure(new MmException(MmResult.AlreadyAllocated,"waveInOpen")));
        Expect(MicrophoneIssue.Denied, MicrophoneAccess.OpenFailure(new UnauthorizedAccessException()));
        Expect(MicrophoneIssue.Unavailable, MicrophoneAccess.OpenFailure(new MmException(MmResult.NotEnabled,"waveInOpen")));
        Expect(MicrophoneIssue.Unavailable, MicrophoneAccess.OpenFailure(new MmException(MmResult.UnspecifiedError,"waveInOpen")));
        Expect(MicrophoneIssue.Unavailable, MicrophoneAccess.OpenFailure(new InvalidOperationException()));
        Expect(MicrophoneIssue.Unavailable, MicrophoneAccess.Failure(new MicrophoneStalledException()));
        Expect(MicrophoneIssue.None, MicrophoneAccess.Failure(new UnauthorizedAccessException()));
        Expect(MicrophoneIssue.None, MicrophoneAccess.Failure(ProviderErrors.Reject(FailureKind.Permission)));
        Expect(MicrophoneIssue.None, MicrophoneAccess.Failure(new OperationCanceledException()));

        var pages=new List<string>();
        var runtime=new MicrophoneHelp(page=>
        {
            pages.Add(page);
            if (pages.Count==1) throw new Win32Exception(1155);
        }) { Owner=owner };
        try
        {
            runtime.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (pages.Count!=0 || !runtime.IsVisible || runtime.Open.IsDefault || !runtime.Dismiss.IsCancel ||
                runtime.PrivacyLine.IsVisible || !runtime.Advice.Text.Contains("WebView2"))
                throw new InvalidOperationException("Missing runtime prompt must wait for the user");
            runtime.Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (pages.Count!=1 || !runtime.Fallback.IsVisible || !runtime.Fallback.Text.Contains("WebView2"))
                throw new InvalidOperationException("Missing runtime fallback");
            runtime.Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (runtime.IsVisible || pages.Count!=2 ||
                pages.Any(page=>page!="https://developer.microsoft.com/microsoft-edge/webview2/"))
                throw new InvalidOperationException("Unexpected runtime page or automatic resume");
        }
        finally { if (runtime.IsVisible) runtime.Close(); }

        foreach (var (issue, privacyLink) in new[] { (MicrophoneIssue.Denied, false), (MicrophoneIssue.Missing, false),
            (MicrophoneIssue.Busy, false), (MicrophoneIssue.Unavailable, false), (MicrophoneIssue.Unavailable, true) })
        {
            Expect(issue, MicrophoneAccess.Failure(new MicrophoneStalledException(issue)));
            var calls = new List<string>();
            void Launch(string uri)
            {
                calls.Add(uri);
                if (issue == MicrophoneIssue.Unavailable && calls.Count == 1) throw new Win32Exception(1155);
            }
            var help = new MicrophoneHelp(issue, Launch) { Owner = owner };
            void RequestSettings()
            {
                if (privacyLink) help.Privacy.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
                else help.Open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var inspect = help.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    if (!privacyLink) await DesktopTests.SaveWindow(help,"microphone-" + issue.ToString().ToLowerInvariant());
                    if (calls.Count != 0 || help.Open.IsDefault || !help.Dismiss.IsCancel ||
                        !help.Open.IsVisible || !help.Location.IsVisible || help.Fallback.IsVisible ||
                        help.PrivacyLine.IsVisible != (issue == MicrophoneIssue.Unavailable) ||
                        help.Body.ScrollableHeight > 1 || help.Body.ScrollableWidth > 1)
                        throw new InvalidOperationException("Unexpected microphone guidance or automatic launch");
                    if (issue == MicrophoneIssue.Denied && (!help.Advice.Text.Contains("桌面应用") ||
                        !help.Advice.Text.Contains("管理员") || !help.Location.Text.Contains("隐私")))
                        throw new InvalidOperationException("Missing desktop app consent guidance");
                    if (issue == MicrophoneIssue.Busy)
                    {
                        help.Close();
                        if (calls.Count != 0) throw new InvalidOperationException("Dismissal opened system settings");
                        return;
                    }
                    RequestSettings();
                    bool privacy = issue == MicrophoneIssue.Denied || privacyLink;
                    var expected = privacy ? "ms-settings:privacy-microphone" : "ms-settings:sound";
                    if (calls.Single() != expected || help.IsVisible != (issue == MicrophoneIssue.Unavailable))
                        throw new InvalidOperationException("Incorrect microphone settings destination");
                    if (help.IsVisible)
                    {
                        await DesktopTests.SaveWindow(help, privacyLink ? "microphone-fallback-privacy" : "microphone-fallback");
                        if (!help.Fallback.IsVisible || !help.Fallback.Text.Contains("Win + I") ||
                            !help.Fallback.Text.Contains(privacy ? "隐私" : "声音"))
                            throw new InvalidOperationException("Missing manual fallback");
                        RequestSettings();
                        if (help.IsVisible || calls.Count != 2 || calls[1] != expected)
                            throw new InvalidOperationException("Incorrect retry destination");
                    }
                }
                finally { if (help.IsVisible) help.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var result = help.ShowDialog();
            await inspect.Task.Unwrap();
            if (result == true) throw new InvalidOperationException("Guidance may not grant sharing");
        }
        Console.WriteLine("PASS / microphone privacy, missing and busy inputs, explicit settings link and fallback");
    }
}
