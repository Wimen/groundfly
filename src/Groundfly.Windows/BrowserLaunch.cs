using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Groundfly.Windows;

// Query the HTTPS association only as a preference among known installations.
// Never run a registry command line or pass a web address supplied by a model.
internal sealed class BrowserLaunch : IAppLaunch
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryString(uint flags, uint query, string association, string verb,
        StringBuilder result, ref uint length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);

    readonly string request, file;
    public string Name { get; }
    public bool CanPreview => true;
#if GROUNDFLY_FIXTURES
    // The hosted Windows test executable supplies a disposable Edge profile.
    // There is no command-line, environment or provider option for this hook.
    internal static Func<ProcessStartInfo,Process>? FixtureStart { get; set; }
#endif

    BrowserLaunch(string request, string name, string file)
    {
        this.request = request;
        Name = name;
        this.file = file;
    }

    static string? DefaultBrowser()
    {
        const uint IsProtocol = 0x1000, Executable = 2;
        var result = new StringBuilder(1024);
        uint length = (uint)result.Capacity;
        return AssocQueryString(IsProtocol, Executable, "https", "open", result, ref length) == 0
            ? result.ToString() : null;
    }

    static readonly (string Id, string Name, string Relative)[] known =
    [
        ("edge", "Edge", @"Microsoft\Edge\Application\msedge.exe"),
        ("chrome", "Chrome", @"Google\Chrome\Application\chrome.exe"),
        ("firefox", "Firefox", @"Mozilla Firefox\firefox.exe")
    ];

    internal static BrowserLaunch? Resolve(string request, CancellationToken ct)
    {
        var preferred = request == "default" ? DefaultBrowser() : null;
        BrowserLaunch? first = null;
        foreach (var (id, name, relative) in known)
        {
            if (request != "default" && id != request) continue;
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
            {
                ct.ThrowIfCancellationRequested();
                var root = Environment.GetFolderPath(folder);
                if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\")) continue;
                var path = Path.Combine(root,relative);
                if (!File.Exists(path)) continue;
                var product = FileVersionInfo.GetVersionInfo(path).ProductName;
                if ((id, product) is not (("edge", "Microsoft Edge") or ("chrome", "Google Chrome") or
                    ("firefox", "Firefox" or "Mozilla Firefox"))) continue;
                var candidate = new BrowserLaunch(request,name,path);
                if (request != "default" || string.Equals(preferred,path,StringComparison.OrdinalIgnoreCase))
                    return candidate;
                first ??= candidate;
            }
        }
        return first;
    }

    public bool IsCurrent(CancellationToken ct) =>
        string.Equals(file,Resolve(request,ct)?.file,StringComparison.OrdinalIgnoreCase);

    public bool Matches(nint hwnd)
    {
        var buffer = new StringBuilder(128);
        if (GetClassName(hwnd,buffer,buffer.Capacity) == 0 ||
            buffer.ToString() != (Name == "Firefox" ? "MozillaWindowClass" : "Chrome_WidgetWin_1") ||
            Native.GetWindowThreadProcessId(hwnd,out int pid) == 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return string.Equals(process.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase) &&
                !process.HasExited && Native.GetWindowThreadProcessId(hwnd,out int current) != 0 && current == pid;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    public void Open() => StartTracked();

    // A launcher may exit immediately after handing off to an existing
    // browser. Only the child we started is eligible for background recovery.
    internal (int Pid,long Start)? StartTracked()
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)!,
            ArgumentList = { "about:blank" }
        };
        foreach (var name in new[] { "DASHSCOPE_API_KEY", "MOSS_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            info.Environment.Remove(name);
#if GROUNDFLY_FIXTURES
        if (FixtureStart is { } start) return Identity(start(info)); // Owned by the fixture.
#endif
        using var child = Process.Start(info) ?? throw new InvalidOperationException();
        return Identity(child);

        static (int Pid,long Start)? Identity(Process process)
        {
            try { return process.HasExited ? null : (process.Id,process.StartTime.ToFileTimeUtc()); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                or NotSupportedException) { return null; }
        }
    }
}
