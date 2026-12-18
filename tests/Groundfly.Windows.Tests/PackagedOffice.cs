using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class FloatingTests
{
    [DllImport("user32.dll",EntryPoint="GetWindowTextW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int OfficeCaption(nint hwnd, StringBuilder value, int length);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    // Test-only user gestures select the title (or focus A1) and save the
    // disposable file. Only Groundfly can issue Ctrl+B.
    static void SelectOrSave(DesktopTarget window, string id, bool spreadsheet, bool save)
    {
        var title = new StringBuilder(512);
        ushort key = save ? (ushort)0x53 : spreadsheet ? (ushort)0x24 : (ushort)0x41;
        if (!DayRecorder.Allowed || !window.Visible || !InputSurface.Available(window.Handle) ||
            OfficeCaption(window.Handle,title,title.Capacity)==0 || !title.ToString().Contains(id,StringComparison.Ordinal) ||
            new[] { 0x10,0x11,0x12,0x5B,0x5C,(int)key }.Any(k=>GetAsyncKeyState(k)<0) ||
            GetForegroundWindow()!=window.Handle)
            throw new InvalidOperationException("Lost the isolated LibreOffice document");
        var ctrl = new KeyboardInput { Type=1, Code=0x11 };
        var stroke = new KeyboardInput { Type=1, Code=key, Flags=key==0x24 ? 1u : 0u };
        var release = ctrl with { Flags=2 };
        var up = stroke with { Flags=stroke.Flags | 2 };
        var size = Marshal.SizeOf<KeyboardInput>();
        uint count = SendKeys(4,[ctrl,stroke,up,release],size);
        if (count==4) return;
        if (count==2) SendKeys(1,[up],size);
        if (count is 1 or 2 or 3) SendKeys(1,[release],size);
        throw new InvalidOperationException("Incomplete LibreOffice test gesture");
    }

    static async Task<DesktopTarget> WaitForDocument(string program,string id,DateTime started)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(50))
        {
            nint hwnd = 0;
            EnumWindows((h,_) =>
            {
                if (!IsWindowVisible(h)) return true;
                var caption = new StringBuilder(512);
                if (OfficeCaption(h,caption,caption.Capacity)==0 ||
                    !caption.ToString().Contains(id,StringComparison.Ordinal)) return true;
                hwnd = h;
                return false;
            },0);
            if (hwnd!=0 && InputSurface.Available(hwnd))
            {
                var app = new DesktopTarget(hwnd);
                using var owner = Process.GetProcessById(app.Pid);
                if (owner.StartTime.ToUniversalTime() < started ||
                    !string.Equals(owner.MainModule?.FileName,Path.Combine(program,"soffice.bin"),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unexpected owner for the disposable LibreOffice document");
                return app;
            }
            await Task.Delay(150);
        }
        throw new TimeoutException("Expected an unobstructed Writer or Calc document in a fresh profile");
    }

    static async Task OfficeTrial(int dock,string program,bool spreadsheet)
    {
        var folder = Directory.CreateTempSubdirectory("GroundflyOffice-");
        var document = new OfficeDocument(folder.FullName,spreadsheet);
        var appName = spreadsheet ? "Calc" : "Writer";
        var id = Path.GetFileNameWithoutExtension(document.FileName);
        try
        {
            document.Create();
            if (!document.Matches(false) || document.Matches(true))
                throw new InvalidDataException("The test document must start unformatted");
            var profile = folder.CreateSubdirectory("profile");
            var user = profile.CreateSubdirectory("user");
            File.WriteAllText(Path.Combine(user.FullName,"registrymodifications.xcu"),"""
                <oor:items xmlns:oor="http://openoffice.org/2001/registry">
                  <item oor:path="/org.openoffice.Office.Common/Misc">
                    <prop oor:name="ShowTipOfTheDay" oor:op="fuse"><value>false</value></prop>
                  </item>
                </oor:items>
                """);
            var command = new ProcessStartInfo(Path.Combine(program,"soffice.exe"))
                { UseShellExecute=false, WorkingDirectory=folder.FullName };
            command.Environment.Clear();
            foreach (var name in new[] { "SystemRoot","SystemDrive","WINDIR","USERPROFILE","APPDATA","LOCALAPPDATA",
                "TEMP","TMP","ALLUSERSPROFILE","ProgramData","ProgramFiles","PATH" })
                if (Environment.GetEnvironmentVariable(name) is { } value) command.Environment[name]=value;
            command.ArgumentList.Add("-env:UserInstallation=" + new Uri(profile.FullName).AbsoluteUri);
            foreach (var arg in new[] { "--nologo", "--norestore", "--nofirststartwizard", document.FileName })
                command.ArgumentList.Add(arg);
            var started = DateTime.UtcNow;
            using var office = Process.Start(command) ?? throw new InvalidOperationException("LibreOffice did not start");
            try
            {
                var window = await WaitForDocument(program,id,started);
                await Front(window.Handle);
                SelectOrSave(window,id,spreadsheet,save:false);
                await Task.Delay(300);
                await ConfirmTypedKey(dock,window.Handle,"ctrl+b");
                await Front(window.Handle);
                if (!document.Matches(false))
                    throw new InvalidDataException("Fixture changed before the test user's save");
                SelectOrSave(window,id,spreadsheet,save:true);
                var saved = Stopwatch.StartNew();
                while (true)
                {
                    if (saved.ElapsedMilliseconds>12000)
                        throw new TimeoutException($"No verified {appName} formatting in the saved file");
                    await Task.Delay(150);
                    // Wait out the save-and-replace window. Never resend Ctrl+B or Ctrl+S.
                    try { if (document.Matches(true)) break; }
                    catch (Exception ex) when (ex is IOException or XmlException or InvalidDataException) { }
                }
                if (GetForegroundWindow()!=window.Handle || !InputSurface.Available(window.Handle))
                    throw new InvalidOperationException("Unexpected dialog or focus change during save");
                Console.WriteLine(spreadsheet
                    ? "PASS / Calc, typed fixture Ctrl+B, A1 bold, adjacent B1 plain, both values preserved in ODS"
                    : "PASS / Writer, typed fixture Ctrl+B, exact title bold and unchanged in ODT");
            }
            finally
            {
                if (!office.HasExited) office.Kill(entireProcessTree:true);
                await office.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            }
        }
        finally { folder.Delete(recursive:true); }
    }

    internal static async Task<int> FixtureOffice()
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || Env("GITHUB_ACTIONS")!="true" ||
            Env("GITHUB_REPOSITORY")!="Wimen/groundfly" || !string.IsNullOrEmpty(Env("GROUNDFLY_PROVIDER")) ||
            !File.Exists(TypedFixture) || MeetingFilm.Requested) return 2;
        string program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LibreOffice","program");
        if (!File.Exists(Path.Combine(program,"soffice.exe")) && Env("RUNNER_TEMP") is { } temporary)
        {
            string root = Path.Combine(temporary,"GroundflyOffice");
            if (Directory.Exists(root))
            {
                var scan = new EnumerationOptions { RecurseSubdirectories=true, MaxRecursionDepth=6,
                    AttributesToSkip=FileAttributes.ReparsePoint };
                program = Directory.EnumerateFiles(root,"soffice.exe",scan).Select(Path.GetDirectoryName)
                    .SingleOrDefault(p=>p!=null && File.Exists(Path.Combine(p,"soffice.bin"))) ?? program;
            }
        }
        if (!File.Exists(Path.Combine(program,"soffice.exe")) || !File.Exists(Path.Combine(program,"soffice.bin")))
            throw new FileNotFoundException("LibreOffice is required for --fixture-office");
        using var home = Start(TypedFixture,[],out var dock);
        try
        {
            if (!dock) throw new InvalidOperationException("Expected the typed fixture");
            await RequireTypedDock(home.Id);
            await OfficeTrial(home.Id,program,spreadsheet:false);
            await OfficeTrial(home.Id,program,spreadsheet:true);
            return 0;
        }
        finally { if (!home.HasExited) home.Kill(); }
    }
}
