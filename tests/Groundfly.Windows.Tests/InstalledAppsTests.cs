using System.IO;
using Groundfly.Windows;

// No real activation. Native launch and foreground readback run separately on
// an isolated desktop. These checks never log the user's installed programs.
static class InstalledAppsTests
{
    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException($"Installed app check failed ({label})");
    }

    internal static void Run()
    {
        var ct = CancellationToken.None;
        var canceled = new CancellationToken(true);
        try { InstalledApps.Resolve("记事本",canceled); throw new InvalidOperationException("Canceled lookup"); }
        catch (OperationCanceledException) { }

        void SystemAlias(string path, string label, params string[] aliases)
        {
            if (!File.Exists(path)) return;
            foreach (string name in aliases)
            {
                var exact = InstalledApps.Resolve(name,ct);
                Check(exact is { CanPreview:true } && exact.Name == label && exact.IsCurrent(ct) &&
                    !exact.Matches(0) && !exact.ToString()!.Contains('\\'), "system application identity");
                try { exact!.IsCurrent(canceled); throw new InvalidOperationException("Canceled recheck"); }
                catch (OperationCanceledException) { }
            }
        }

        SystemAlias(Path.Combine(Environment.SystemDirectory,"notepad.exe"),"记事本","记事本","微软记事本","Notepad");
        SystemAlias(Path.Combine(Environment.SystemDirectory,"mspaint.exe"),"画图","画图","Paint");
        SystemAlias(Path.Combine(Environment.SystemDirectory,"calc.exe"),"计算器","计算器","Calculator");
        SystemAlias(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
            "文件资源管理器","资源管理器","文件资源管理器","File Explorer");

        foreach (string name in new[] { @"C:\Windows\notepad.exe","calc.exe","notepad --help","ms-settings:sound",
            "https://example.org","pwsh","Windows Terminal","PowerShell 7","命令提示符","终端","cmd","WScript","bash","记事本\n" })
            Check(InstalledApps.Resolve(name,ct) == null, "no caller-supplied execution");

        const string app = "Groundfly Fixture";
        var package = new InstalledApps.Entry(app,"Synthetic.Fixture_123456789abcd!Demo",null,null);
        var choice = InstalledApps.FindUnique("GROUNDFLY FIXTURE",[package]);
        Check(choice is { Name:app, CanPreview:false } && !choice.Matches(0) && choice.ToString() == app,
            "an exact display name still requires manual approval");
        Check(InstalledApps.FindUnique("Groundfly",[package]) == null &&
            InstalledApps.FindUnique(app,[package, package with { Name = app.ToLowerInvariant() }]) == null &&
            InstalledApps.FindUnique(app,[package with { Arguments = "/run" }]) == null,
            "no partial match, tie break or arguments");
        foreach (var id in new[] { "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "shell:AppsFolder\\fixture",
            package.Id + " --args", "Synthetic.Fixture_123456789abcd!App/URL", "bad id" })
            Check(InstalledApps.FindUnique(app,[package with { Id = id }]) == null, "invalid package identity");
        foreach (var target in new[] { @"\\server\share\sample.exe", "calc.exe", @"C:\Users\Public\shortcut.lnk",
            Path.Combine(Environment.SystemDirectory,"notepad.exe"), Path.Combine(Path.GetTempPath(),"Fixture.exe") })
            Check(InstalledApps.FindUnique(app,[new(app,null,target,null)]) == null, "untrusted target");

        if (DayRecorder.Allowed)
        {
            Check(InstalledApps.Resolve("Groundfly Catalog Probe No Such App",ct) == null,
                "no fallback for a missing Start entry");
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            {
                var path = Path.Combine(Environment.GetFolderPath(folder),@"Microsoft\Edge\Application\msedge.exe");
                if (!File.Exists(path)) continue;
                var clean = new InstalledApps.Entry(app,null,path,null);
                Check(InstalledApps.FindUnique(app,[clean]) is { CanPreview:false } &&
                    InstalledApps.FindUnique(app,[clean with { Arguments = "--private" }]) == null &&
                    InstalledApps.FindUnique(app,[clean,clean]) == null, "trusted program still needs an exact unambiguous approval");
                break;
            }
        }

        Console.WriteLine("PASS / Windows app aliases, exact Start names, ambiguous entries, terminal and argument refusal");
    }
}
