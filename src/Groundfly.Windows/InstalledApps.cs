using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32.SafeHandles;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Resolve only an application explicitly named by the user. Never give a model
// executable paths, shortcut arguments, shell commands or the installed-app list.
internal static partial class InstalledApps
{
#if GROUNDFLY_FIXTURES
    // A hosted test can clean up its own child without guessing from a
    // caption or a list of processes. This is not evidence of foreground.
    internal static event Action<int>? Started;
#endif

    const string Notepad = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App";
    const string Paint = "Microsoft.Paint_8wekyb3d8bbwe!App";
    const string Calculator = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
    static readonly string[] ProgramRoots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        .Select(path => Environment.GetFolderPath(path)).Where(path => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\"))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    sealed record Launch(string Name, string? FileName, string? AppId, bool CanPreview) : IAppLaunch
    {
        public override string ToString() => Name;
        public bool IsCurrent(CancellationToken ct) => Equals(Resolve(Name,ct));

        public void Open()
        {
            if (FileName == null) { ActivatePackage(AppId!); return; }
            var info = new ProcessStartInfo(FileName)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(FileName)!
            };
            foreach (var key in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
                info.Environment.Remove(key);
            using var process = Process.Start(info) ?? throw new InvalidOperationException();
#if GROUNDFLY_FIXTURES
            try { Started?.Invoke(process.Id); }
            catch (Exception) { /* An observer must not interrupt readback. */ }
#endif
        }

        // Do not use a caption as identity. A packaged calculator may be
        // hosted by ApplicationFrameHost, with the app in a child HWND.
        public bool Matches(nint hwnd)
        {
            if (hwnd == 0 || GetWindowThreadProcessId(hwnd,out int pid) == 0 || pid == Environment.ProcessId) return false;
            var cls = new StringBuilder(256);
            if (GetClassName(hwnd,cls,cls.Capacity) == 0) return false;
            var kind = cls.ToString();
            if (AppId != null)
            {
                nint view = kind == "ApplicationFrameWindow"
                    ? FindWindowEx(hwnd,0,"Windows.UI.Core.CoreWindow",null) : hwnd;
                if (view != 0 && GetWindowThreadProcessId(view,out int application) != 0 &&
                    ImageMatches(application,null,AppId) && GetWindowThreadProcessId(view,out int current) != 0 &&
                    current == application && GetWindowThreadProcessId(hwnd,out int host) != 0 && host == pid) return true;
            }
            if (FileName == null) return false;
            if (CanPreview && !(Name switch
            {
                "记事本" => kind == "Notepad",
                "文件资源管理器" => kind is "CabinetWClass" or "ExploreWClass",
                "计算器" => kind == "CalcFrame",
                "画图" => kind == "MSPaintApp",
                "Word" => kind == "OpusApp",
                "Excel" => kind == "XLMAIN",
                "PowerPoint" => kind == "PPTFrameClass",
                _ => false
            })) return false;
            return ImageMatches(pid,FileName,null) &&
                GetWindowThreadProcessId(hwnd,out int owner) != 0 && owner == pid;
        }
    }

    internal static IAppLaunch? Resolve(string request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SimpleName(request)) return null;
        try
        {
            var result = Lookup(request,ct);
            ct.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception error) when (error is COMException or InvalidComObjectException or RuntimeBinderException
            or UnauthorizedAccessException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    // Use identical product names for opening and switching. Recognizing
    // an alias is a pure lookup and never enumerates Start menu entries.
    internal static string? Product(string request) => request.ToLowerInvariant() switch
    {
        "记事本" or "微软记事本" or "windows 记事本" or "notepad" or "windows notepad" or "microsoft notepad" => "记事本",
        "计算器" or "微软计算器" or "calculator" or "calc" or "windows calculator" => "计算器",
        "画图" or "微软画图" or "paint" or "mspaint" or "microsoft paint" => "画图",
        "资源管理器" or "文件资源管理器" or "文件管理器" or "file explorer" or "explorer" or "windows explorer" => "文件资源管理器",
        "word" or "winword" or "microsoft word" or "微软word" => "Word",
        "excel" or "microsoft excel" or "微软excel" => "Excel",
        "powerpoint" or "power point" or "ppt" or "microsoft powerpoint" or "微软powerpoint" => "PowerPoint",
        _ => null
    };

    static IAppLaunch? Lookup(string request, CancellationToken ct) => Product(request) switch
    {
        "记事本" => SystemApp("记事本","notepad.exe",Notepad,ct),
        "计算器" => SystemApp("计算器","calc.exe",Calculator,ct),
        "画图" => SystemApp("画图","mspaint.exe",Paint,ct),
        "文件资源管理器" => SystemApp("文件资源管理器","explorer.exe",null,ct),
        "Word" => Office("Word","WINWORD.EXE",ct),
        "Excel" => Office("Excel","EXCEL.EXE",ct),
        "PowerPoint" => Office("PowerPoint","POWERPNT.EXE",ct),
        _ => FromStart(request,ct)
    };

    static Launch? SystemApp(string label, string exe, string? id, CancellationToken ct)
    {
        var root = id == null ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : Environment.SystemDirectory;
        var path = Path.Combine(root,exe);
        if (Path.IsPathFullyQualified(root) && File.Exists(path)) return new(label,path,id,true);
        return id != null && Registered(label,id,ct).Any() ? new(label,null,id,true) : null;
    }

    static IAppLaunch? Office(string label, string exe, CancellationToken ct)
    {
        foreach (var root in ProgramRoots)
        foreach (var version in new[] { @"root\Office16", "Office16", "Office15", "Office14" })
        {
            string path = Path.Combine(root,"Microsoft Office",version,exe);
            if (File.Exists(path)) return new Launch(label,path,null,true);
        }
        return FromStart(label,ct);
    }

    static IAppLaunch? FromStart(string label, CancellationToken ct)
    {
        var registered = Registered(label,null,ct).Take(2).ToArray();
        if (registered.Length > 1) return null;
        if (registered is [var entry] && (entry.Id != null || !string.IsNullOrWhiteSpace(entry.Arguments) ||
            entry.Target != null && Path.IsPathFullyQualified(entry.Target)))
            return FindUnique(label,registered);
        // An unpackaged app can expose just an opaque desktop ID. Inspect
        // only an identically named Start shortcut, never its command line.
        return FindUnique(label,StartShortcuts(label,ct));
    }

    // Only exact local display names can select another installed application.
    // The selected entry is resolved again before dispatch, even after approval.
    internal readonly record struct Entry(string Name, string? Id, string? Target, string? Arguments)
    {
        public override string ToString() => Name;
    }

    internal static IAppLaunch? FindUnique(string request, IEnumerable<Entry> entries)
    {
        if (!SimpleName(request)) return null;
        Entry? match = null;
        foreach (var entry in entries)
        {
            if (!string.Equals(request,entry.Name,StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = entry;
        }
        if (match is not { } item || !string.IsNullOrWhiteSpace(item.Arguments)) return null;
        if (item.Id is { Length: <= 160 } id && PackageId().IsMatch(id))
            return Restricted().IsMatch(id) ? null : new Launch(item.Name,null,id,false);
        if (item.Target is not { } target || !TrustedProgram(target)) return null;
        return new Launch(item.Name,target,null,false);
    }

    static bool SimpleName(string value) => value is { Length: > 0 and <= 64 } &&
        !value.EndsWith(' ') && !value.Contains(" -") && Label().IsMatch(value) && !Restricted().IsMatch(value);

    [GeneratedRegex(@"\A[\u3400-\u9fffA-Za-z0-9][\u3400-\u9fffA-Za-z0-9 _-]*\z")]
    private static partial Regex Label();

    [GeneratedRegex(@"\A[A-Za-z0-9.-]{3,50}_[A-Za-z0-9]{13}![A-Za-z][A-Za-z0-9.-]{0,63}\z")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"命令|脚本|终端|注册表|卸载|安装程序|terminal|powershell|cmd|pwsh|wscript|cscript|regedit|bash|wsl|mshta|rundll|conhost|python|shellhost|uninstall|setup|installshield|(?:^|[. _-])(wt|sh|node|reg|msiexec)(?:$|[. _-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Restricted();

    static bool TrustedProgram(string path)
    {
        if (path.Length is < 7 or > 1024 || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(2).Contains(':') || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
            Restricted().IsMatch(path) || Restricted().IsMatch(Path.GetFileName(path)) ||
            !ProgramRoots.Any(r => path.StartsWith(r + "\\",StringComparison.OrdinalIgnoreCase)))
            return false;
        try
        {
            if (path != Path.GetFullPath(path) || !File.Exists(path)) return false;
            for (FileSystemInfo? item = new FileInfo(path); item != null;
                item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return false; }
    }

    static void Release(object? item)
    {
        if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
    }

    static IEnumerable<Entry> StartShortcuts(string label, CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 8, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        foreach (var location in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
        {
            string root = Environment.GetFolderPath(location);
            if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\") || !Directory.Exists(root) ||
                File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var path in Directory.EnumerateFiles(root,"*.lnk",options))
            {
                ct.ThrowIfCancellationRequested();
                if (!string.Equals(Path.GetFileNameWithoutExtension(path),label,StringComparison.OrdinalIgnoreCase)) continue;
                object? shell = null, folder = null, item = null;
                try
                {
                    if (Type.GetTypeFromProgID("Shell.Application") is not { } type) yield break;
                    shell = Activator.CreateInstance(type);
                    if (shell == null) yield break;
                    folder = ((dynamic)shell).NameSpace(Path.GetDirectoryName(path));
                    if (folder == null) yield break;
                    item = ((dynamic)folder).ParseName(Path.GetFileName(path));
                    if (item == null) yield break;
                    yield return new(label,null,((dynamic)item).ExtendedProperty("System.Link.TargetParsingPath") as string,
                        ((dynamic)item).ExtendedProperty("System.Link.Arguments") as string);
                }
                finally { Release(item); Release(folder); Release(shell); }
            }
        }
    }

    // Shell's AppsFolder exposes localized Start names for both packaged and
    // desktop software. Only query target details for the exact match. Never
    // run a shortcut, use its arguments, or enumerate on the UI thread.
    static IEnumerable<Entry> Registered(string label, string? package, CancellationToken ct)
    {
        object? shell = null, folder = null, items = null;
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) yield break;
            shell = Activator.CreateInstance(type);
            if (shell == null) yield break;
            folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
            if (folder == null) yield break;
            items = ((dynamic)folder).Items();
            if (items == null) yield break;
            int count = ((dynamic)items).Count;
            for (int index = 0; index < count; ++index)
            {
                ct.ThrowIfCancellationRequested();
                object? current = ((dynamic)items).Item(index);
                if (current == null) continue;
                try
                {
                    dynamic item = current;
                    string? name = item.Name;
                    if (package == null && !string.Equals(name,label,StringComparison.OrdinalIgnoreCase)) continue;
                    string? id = item.Path;
                    if (id == null || !PackageId().IsMatch(id))
                    {
                        var registered = item.ExtendedProperty("System.AppUserModel.ID") as string;
                        if (registered != null && PackageId().IsMatch(registered)) id = registered;
                    }
                    if (package != null && !string.Equals(package,id,StringComparison.OrdinalIgnoreCase)) continue;
                    if (id != null && PackageId().IsMatch(id)) yield return new(label,id,null,null);
                    else if (package == null)
                    {
                        string? target = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
                        string? args = item.ExtendedProperty("System.Link.Arguments") as string;
                        yield return new(label,null,string.IsNullOrEmpty(target) ? id : target,args);
                    }
                }
                finally { Release(current); }
            }
        }
        finally { Release(items); Release(folder); Release(shell); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h,StringBuilder name,int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent,nint after,string cls,string? name);
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle handle,uint flags,StringBuilder path,ref int size);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(SafeProcessHandle handle,ref int size,StringBuilder id);

    static bool ImageMatches(int pid,string? fileName,string? appId)
    {
        using var handle = OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle.IsInvalid) return false;
        var path = new StringBuilder(fileName != null ? 1024 : 161);
        int size = path.Capacity;
        return fileName != null
            ? QueryFullProcessImageName(handle,0,path,ref size) && string.Equals(path.ToString(),fileName,StringComparison.OrdinalIgnoreCase)
            : GetApplicationUserModelId(handle,ref size,path) == 0 && string.Equals(path.ToString(),appId,StringComparison.OrdinalIgnoreCase);
    }

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint pid);
    }

    static void ActivatePackage(string id)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"),true)!;
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type)!;
        try { manager.ActivateApplication(id,null,0,out _); }
        finally { Marshal.ReleaseComObject(manager); }
    }
}
