using System.Diagnostics;
using System.IO;
using Groundfly.Windows;

// Only the GitHub-hosted acceptance sessions own this browser. Do not
// attach to, record, close or change the settings of a user's existing Edge.
internal sealed class IsolatedEdge : IAsyncDisposable
{
    readonly DirectoryInfo folder;
    readonly bool observe;
    readonly string? publicBoard;
    Process? browser;

    internal IsolatedEdge(bool observe=false,string? publicBoard=null)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") is not ("Windows validation" or "Groundfly model comparison") ||
            BrowserLaunch.FixtureStart != null || WindowCatalog.Find("Edge",CancellationToken.None).Length != 0)
            throw new InvalidOperationException("The test requires an isolated Windows desktop without an Edge window");
        if(publicBoard!=null && (observe || publicBoard is not (BrowserSearchTests.Ply or BrowserSearchTests.Pili or BrowserSearchTests.Puzzle)))
            throw new InvalidOperationException();
        this.publicBoard=publicBoard;
        this.observe = observe;
        folder = Directory.CreateTempSubdirectory("Groundfly-Edge-");
        BrowserLaunch.FixtureStart = Start;
    }

    void Start(ProcessStartInfo info)
    {
        if (browser != null || info.UseShellExecute || !Path.IsPathFullyQualified(info.FileName) ||
            !Path.GetFileName(info.FileName).Equals("msedge.exe",StringComparison.OrdinalIgnoreCase) ||
            info.WorkingDirectory != Path.GetDirectoryName(info.FileName) || !info.ArgumentList.SequenceEqual(["about:blank"]) ||
            info.Environment.ContainsKey("DASHSCOPE_API_KEY") || info.Environment.ContainsKey("MOSS_API_KEY"))
            throw new InvalidOperationException("Unexpected browser process request");
        if(publicBoard!=null)info.ArgumentList[0]=publicBoard;
        info.ArgumentList.Insert(0,"--user-data-dir=" + folder.FullName);
        info.ArgumentList.Insert(0,"--no-first-run");
        info.ArgumentList.Insert(0,"--no-default-browser-check");
        info.ArgumentList.Insert(0,"--disable-background-networking");
        info.ArgumentList.Insert(0,"--disable-sync");
        if(Environment.GetEnvironmentVariable("SEARCH_PROFILE")=="1")
        {
            // Exclude Edge's fresh-profile settings wizard. No preloaded
            // content, debugging port, remote driver or search shortcut.
            info.ArgumentList.Insert(0,"--start-maximized");
            info.ArgumentList.Insert(0,"--lang=zh-CN");
            info.ArgumentList.Insert(0,"--disable-features=msEdgeTranslate,Translate");
        }
        if (observe)
        {
            // Only this disposable profile can publish a localhost observation
            // port. Production browser launches never enable remote debugging.
            foreach (var flag in new[] { "--start-maximized", "--lang=zh-CN", "--force-renderer-accessibility",
                "--disable-features=msEdgeTranslate,Translate", "--remote-debugging-address=127.0.0.1",
                "--remote-debugging-port=0" })
                info.ArgumentList.Insert(0,flag);
        }
        browser = Process.Start(info) ?? throw new InvalidOperationException("Could not start isolated Edge");
    }

    internal async Task<int> ObserverPortAsync(CancellationToken ct)
    {
        if (!observe || browser == null) throw new InvalidOperationException("No isolated observer");
        string file = Path.Combine(folder.FullName,"DevToolsActivePort");
        for (int i=0; i<100 && !browser.HasExited; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var lines = await File.ReadAllLinesAsync(file, ct);
                if (lines is [var first, var path] && int.TryParse(first, out int port) && port is > 1023 and <= 65535 &&
                    path.StartsWith("/devtools/browser/",StringComparison.Ordinal) && !browser.HasExited)
                    return port;
            }
            catch (IOException) { /* Edge may still be writing its port file. */ }
            await Task.Delay(100,ct);
        }
        throw new InvalidOperationException("Isolated Edge did not publish a browser port");
    }

    internal bool Started => browser != null;
    internal bool Owns(nint handle) => browser is { HasExited:false } running &&
        Native.GetWindowThreadProcessId(handle,out int pid) != 0 && pid == running.Id;

    public async ValueTask DisposeAsync()
    {
        BrowserLaunch.FixtureStart = null;
        using (browser)
        {
            if (browser is { HasExited:false })
            {
                browser.Kill(entireProcessTree:true);
                await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        for (int i = 0; i < 8; i++)
        {
            try { folder.Delete(recursive:true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }
}
