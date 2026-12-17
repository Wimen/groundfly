// Used exclusively by installer/test.ps1 on a disposable Windows desktop.
// GitHub's runner account may be elevated. Run the entire probe, including
// the installer, app and uninstaller, with the same profile at medium integrity.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

public static class GroundflyInstallerProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct Sid { public IntPtr Value; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort Show, ReservedBytes;
        public IntPtr ReservedData, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child { public IntPtr Process, Thread; public int Pid, Tid; }
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    const int IntegrityLevel = 25;
    const string Medium = "S-1-16-8192";
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(IntPtr token, int type, IntPtr data, int size, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool SetTokenInformation(IntPtr token, int type, ref Sid data, int size);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CreateRestrictedToken(IntPtr token, int flags, int disabled, ref Sid sid,
        int deleted, IntPtr privileges, int restricted, IntPtr restrictingSids, out IntPtr result);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessAsUser(IntPtr token, string app, StringBuilder command,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags,
        IntPtr environment, string cwd, ref Startup startup, out Child child);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr process, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPhysicalPoint(Point point);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetPhysicalCursorPos(int x, int y);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int id);

    // The app started by the wizard is not a PowerShell child. Process.Handle
    // requests full access, which a restricted user can lack. Hold only a
    // query-and-wait handle across the click, including very fast exits.
    public sealed class AppMonitor : IDisposable
    {
        IntPtr handle;
        public AppMonitor(int id)
        {
            const uint Synchronize = 0x100000, QueryLimitedInformation = 0x1000;
            handle = OpenProcess(Synchronize | QueryLimitedInformation, false, id);
            if (handle == IntPtr.Zero) throw new Win32Exception();
        }
        public int WaitForExit()
        {
            uint wait=WaitForSingleObject(handle, 8000);
            if (wait == 0x102) throw new TimeoutException("The installed app remained alive after Exit.");
            if (wait != 0) throw new Win32Exception();
            int code;
            if (!GetExitCodeProcess(handle, out code)) throw new Win32Exception();
            return code;
        }
        public void Dispose()
        {
            if (handle != IntPtr.Zero) CloseHandle(handle);
            handle = IntPtr.Zero;
        }
    }

    public static string FileSha256(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    public static string HoverWing(int owner, int x, int y)
    {
        // UI Automation always returns physical coordinates, even from
        // a DPI-unaware Windows PowerShell host.
        int pid;
        if (GetWindowThreadProcessId(WindowFromPhysicalPoint(new Point { X = x, Y = y }), out pid) == 0)
            return "no hit";
        if (pid != owner) return "not our window";
        if (!SetPhysicalCursorPos(x, y)) return "pointer error " + Marshal.GetLastWin32Error();
        return "hovered";
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    // Read-only diagnostic on the current Settings window. Do not inspect
    // unrelated windows, request a write handle or change desktop permissions.
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr owner, int access, out IntPtr token);

    public static string AccessLevel(int pid)
    {
        IntPtr info=Marshal.AllocHGlobal(256), process=OpenProcess(0x1000,false,pid), token=IntPtr.Zero;
        try
        {
            int n;
            if(process==IntPtr.Zero || !OpenProcessToken(process, 8, out token) ||
                !GetTokenInformation(token,IntegrityLevel,info,256,out n)) return "unavailable";
            string level = new SecurityIdentifier(Marshal.ReadIntPtr(info)).Value;
            return level == Medium ? "medium" : level == "S-1-16-12288" ? "high" :
                level == "S-1-16-4096" ? "low" : "other";
        }
        finally
        {
            if(token!=IntPtr.Zero) CloseHandle(token);
            if(process!=IntPtr.Zero) CloseHandle(process);
            Marshal.FreeHGlobal(info);
        }
    }

    public static bool InFront(int owner)
    {
        int pid;
        return GetWindowThreadProcessId(GetForegroundWindow(),out pid)!=0 && pid==owner;
    }

    public static IntPtr SettingsFront()
    {
        int pid;
        IntPtr hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out pid);
        try {
            using(var process=Process.GetProcessById(pid))
                if(process.ProcessName == "ApplicationFrameHost" || process.ProcessName == "SystemSettings") return hwnd;
        }
        catch(ArgumentException) {}
        catch(InvalidOperationException) {}
        catch(Win32Exception) {}
        return IntPtr.Zero;
    }

    public static bool IsStandardUser()
    {
        using (var user = WindowsIdentity.GetCurrent())
        {
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return false;
            IntPtr data = Marshal.AllocHGlobal(256);
            try
            {
                int size;
                if (!GetTokenInformation(user.Token, IntegrityLevel, data, 256, out size))
                    throw new Win32Exception();
                return new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value == Medium;
            }
            finally { Marshal.FreeHGlobal(data); }
        }
    }

    // Retain the exact handle returned at creation, including for a very
    // short-lived child. A PID lookup cannot recover a managed exit code.
    static int Finish(IntPtr process)
    {
        const uint Timeout = 0x102;
        uint wait = WaitForSingleObject(process, 180000);
        if (wait == Timeout)
        {
            if (!TerminateProcess(process, 1)) throw new Win32Exception();
            WaitForSingleObject(process, 5000);
            throw new TimeoutException("Installer probe timed out.");
        }
        if (wait != 0) throw new Win32Exception();
        int code;
        if (!GetExitCodeProcess(process, out code)) throw new Win32Exception();
        return code;
    }

    // Use Windows PowerShell for its inbox .NET Framework UI Automation assemblies.
    public static int Run(string script, Guid id)
    {
        string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        string args = "-NoProfile -NonInteractive -MTA -File \"" + script + "\" -ProbeId " + id.ToString("N");
        if (IsStandardUser())
        {
            using (var child = Process.Start(new ProcessStartInfo(shell, args) { UseShellExecute = false }))
                return Finish(child.Handle);
        }
        using (var user = WindowsIdentity.GetCurrent(TokenAccessLevels.MaximumAllowed))
        {
            // Disable the Administrators SID and all privileges except traversal.
            var admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var medium = new SecurityIdentifier(Medium);
            var buffer = new byte[Math.Max(admin.BinaryLength, medium.BinaryLength)];
            var bytes = Marshal.AllocHGlobal(buffer.Length);
            IntPtr token = IntPtr.Zero;
            try
            {
                admin.GetBinaryForm(buffer, 0);
                Marshal.Copy(buffer, 0, bytes, admin.BinaryLength);
                var sid = new Sid { Value = bytes };
                if (!CreateRestrictedToken(user.Token, 1, 1, ref sid, 0, IntPtr.Zero, 0, IntPtr.Zero, out token))
                    throw new Win32Exception();
                medium.GetBinaryForm(buffer, 0);
                Marshal.Copy(buffer, 0, bytes, medium.BinaryLength);
                sid.Attributes = 0x20; // SE_GROUP_INTEGRITY
                if (!SetTokenInformation(token, IntegrityLevel, ref sid, Marshal.SizeOf(sid) + medium.BinaryLength))
                    throw new Win32Exception();
                Child child;
                var start = new Startup { Size = Marshal.SizeOf(typeof(Startup)) };
                var command = new StringBuilder("\"" + shell + "\" " + args);
                if (!CreateProcessAsUser(token, shell, command, IntPtr.Zero, IntPtr.Zero, false, 0,
                    IntPtr.Zero, Path.GetDirectoryName(script), ref start, out child)) throw new Win32Exception();
                CloseHandle(child.Thread);
                try { return Finish(child.Process); }
                finally { CloseHandle(child.Process); }
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
                Marshal.FreeHGlobal(bytes);
            }
        }
    }
}
