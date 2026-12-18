using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Supplemental evidence for a foreground native edit. The transmitted desktop
// and its strict timeline are untouched. A caller must bind the same surface
// on both sides of the capture and still verify the actual edit at dispatch.
internal sealed record EditorSurface(ControlScope Scope, int Title, nint Focus, Rect Editor,
    uint Thread, uint Input, nint Monitor, Rect Bounds, Rect Work, nint Shell, int ShellPid, nint Tray)
{
    [StructLayout(LayoutKind.Sequential)]
    struct Gui
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Box CaretBounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AppBar
    {
        public uint Size;
        public nint Window;
        public uint Callback, Edge;
        public Box Bounds;
        public nint Data;
    }

    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window,uint flags);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref Gui info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern nint FindWindowEx(nint parent,nint after,string name,string? title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetClassName(nint window,StringBuilder name,int capacity);
    [DllImport("shell32.dll")] static extern nuint SHAppBarMessage(uint message,ref AppBar data);

    // The reserved area must be exactly the visible shell taskbar. A second
    // appbar, a partial edge, an auto-hidden tray or an unknown layout opts out.
    internal static bool FullEdge(Rect screen,Rect work,Rect tray,uint edge)
    {
        if (work.IsEmpty || work.Width<=0 || work.Height<=0 || !screen.Contains(work) ||
            tray.IsEmpty || tray.Width<=0 || tray.Height<=0) return false;
        return edge switch
        {
            0 => work.Top==screen.Top && work.Bottom==screen.Bottom && work.Right==screen.Right &&
                 tray==new Rect(screen.TopLeft,work.BottomLeft),
            1 => work.Left==screen.Left && work.Right==screen.Right && work.Bottom==screen.Bottom &&
                 tray==new Rect(screen.TopLeft,work.TopRight),
            2 => work.Top==screen.Top && work.Bottom==screen.Bottom && work.Left==screen.Left &&
                 tray==new Rect(work.TopRight,screen.BottomRight),
            3 => work.Left==screen.Left && work.Right==screen.Right && work.Top==screen.Top &&
                 tray==new Rect(work.BottomLeft,screen.BottomRight),
            _ => false
        };
    }

    internal static bool Trace { get; set; }
    static byte[]? prior;
    static EditorSurface? priorBinding;
    internal static BitmapSource Changes(BitmapSource image, EditorSurface? binding)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        var pixels=new byte[w*h*3];
        new FormatConvertedBitmap(image, PixelFormats.Bgr24,null,0).CopyPixels(pixels, w*3,0);
        int x0=w, x1=0, y0=h, y1=0, total=0;
        var blocks=new HashSet<int>();
        if(prior is { } old && old.Length==pixels.Length)
            for (int j=0;j<pixels.Length;j+=3)
            {
                if(old[j]==pixels[j] && old[j+1]==pixels[j+1] && old[j+2]==pixels[j+2]) continue;
                int x=j/3%w,y=j/3/w;
                blocks.Add(y/32*100+x/32);
                x0=Math.Min(x0,x); x1=Math.Max(x1,x); y0=Math.Min(y0,y); y1=y;
                total++;
            }
        Console.WriteLine($"Probe captured width={w} height={h} editor={binding?.Editor} same={binding==priorBinding} changed={total} bounds={x0},{y0}-{x1},{y1} tiles={string.Join(',',blocks.Take(12))}");
        prior=pixels;
        priorBinding=binding;
        return image;
    }

    internal static EditorSurface? TryBind(DesktopTarget target, DesktopScreen.Layout layout)
    {
        const uint Root=2, GetState=4, GetTaskbarPos=5, AutoHide=1;
        const int Child=0x40000000, Multiline=4, Password=0x20, ReadOnly=0x800;
        const string TrayClass="Shell_TrayWnd";
        try
        {
            if (layout.Count!=1 || !target.Desktop || target.Background || GetForegroundWindow()!=target.Handle ||
                LastInputTick() is not uint tick || !target.Visible) { if(Trace) Console.WriteLine("Probe bind miss 0"); return default; }
            var gui=new Gui { Size=(uint)Marshal.SizeOf<Gui>() };
            if (!GetGUIThreadInfo(0,ref gui) || gui.Active!=target.Handle || gui.Focus==0 ||
                gui.Capture!=0 || gui.MenuOwner!=0 || gui.MoveSize!=0 || (gui.Flags & ~1u)!=0 ||
                gui.Caret!=0 && gui.Caret!=gui.Focus || GetAncestor(gui.Focus,Root)!=target.Handle ||
                (GetStyle(gui.Focus,-16) & (Child|Multiline|Password|ReadOnly))!=(Child|Multiline)) { if(Trace) Console.WriteLine("Probe bind miss 1"); return default; }
            // Avoid sending any editor messages on the capture worker. The
            // executor separately checks Unicode, plain-text mode and caret.
            var name=new StringBuilder(128);
            if (GetClassName(gui.Focus,name,name.Capacity)==0 ||
                name.ToString().ToUpperInvariant() is not ("EDIT" or "RICHEDITD2DPT" or "RICHEDIT50W")) { if(Trace) Console.WriteLine("Probe bind miss 2"); return default; }
            var thread=GetWindowThreadProcessId(gui.Focus,out var owner);
            if (thread==0 || owner!=target.Pid || !InputSurface.Available(gui.Focus) ||
                !GetWindowRect(gui.Focus,out var edit) || !layout.SameAs(DesktopScreen.Current())) { if(Trace) Console.WriteLine("Probe bind miss 3"); return default; }

            var shell=GetShellWindow();
            var tray=FindWindowEx(0,0,TrayClass,null);
            if (shell==0 || tray==0 || GetAncestor(tray,Root)!=tray ||
                FindWindowEx(0,tray,TrayClass,null)!=0 || GetWindowThreadProcessId(shell,out var pid)==0 ||
                pid==target.Pid || pid<=0 || GetWindowThreadProcessId(tray,out var trayPid)==0 ||
                trayPid!=pid || !InputSurface.Available(tray) || !GetWindowRect(tray,out var box)) { if(Trace) Console.WriteLine("Probe bind miss 4"); return default; }
            var bar=new AppBar { Size=(uint)Marshal.SizeOf<AppBar>(), Window=tray };
            var monitor=MonitorFromWindow(target.Handle,0);
            var work=WorkArea(target.Handle);
            if (monitor==0 || MonitorFromWindow(tray,0)!=monitor ||
                (SHAppBarMessage(GetState,ref bar) & AutoHide)!=0 || SHAppBarMessage(GetTaskbarPos,ref bar)==0 ||
                bar.Bounds.Rect!=box.Rect || !FullEdge(layout.Bounds,work,box.Rect,bar.Edge) ||
                !WindowNavigation.GetCursorPos(out var cursor) || box.Rect.Contains(cursor.X,cursor.Y)) { if(Trace) Console.WriteLine("Probe bind miss 5"); return default; }

            var scope=ControlScope.Read(target);
            if (!work.Contains(scope.Client) || !work.Contains(edit.Rect) || !scope.Frame.Contains(edit.Rect) ||
                !scope.Client.IntersectsWith(edit.Rect) ||
                edit.Right<=edit.Left || edit.Bottom<=edit.Top || WindowCatalog.TitleStamp(target) is not int title ||
                GetForegroundWindow()!=target.Handle || LastInputTick()!=tick) { if(Trace) Console.WriteLine("Probe bind miss 6"); return default; }
            return new(scope,title,gui.Focus,edit.Rect,thread,tick,monitor,layout.Bounds,work,shell,pid,tray);
        }
        catch (Exception) { { if(Trace) Console.WriteLine("Probe bind miss 7"); return default; } } // Optional evidence must never interrupt the desktop stream.
    }

    internal byte[]? Fingerprint(BitmapSource full)
    {
        try
        {
            if (full.PixelWidth!=Bounds.Width || full.PixelHeight!=Bounds.Height || !Bounds.Contains(Work)) return null;
            int x=(int)(Work.X-Bounds.X), y=(int)(Work.Y-Bounds.Y), width=(int)Work.Width, height=(int)Work.Height;
            if (width<=0 || height<=0) return null;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            ReadOnlySpan<long> identity=[
                Scope.Handle,Scope.Pid,Scope.ProcessStart,Scope.Dpi,Scope.Desktop?1:0,Title,Focus,Thread,Input,
                Monitor,Shell,ShellPid,Tray,(long)Bounds.X,(long)Bounds.Y,full.PixelWidth,full.PixelHeight,
                x,y,width,height,
                (long)Scope.Frame.X,(long)Scope.Frame.Y,(long)Scope.Frame.Width,(long)Scope.Frame.Height,
                (long)Scope.Client.X,(long)Scope.Client.Y,(long)Scope.Client.Width,(long)Scope.Client.Height,
                (long)Editor.X,(long)Editor.Y,(long)Editor.Width,(long)Editor.Height
            ];
            hash.AppendData(MemoryMarshal.AsBytes(identity));
            // Hash native opaque pixels before scaling or compression. DIB
            // padding and the unused fourth byte are not visible evidence.
            var source=full.Format==PixelFormats.Bgr24 ? full : new FormatConvertedBitmap(full,PixelFormats.Bgr24,null,0);
            int stride=checked(width*3);
            int rows=Math.Min(height,Math.Max(1,262144/stride));
            var buffer=ArrayPool<byte>.Shared.Rent(checked(stride*rows));
            try
            {
                for (int i=0;i<height;i+=rows)
                {
                    int count=Math.Min(rows,height-i);
                    source.CopyPixels(new Int32Rect(x,y+i,width,count),buffer,stride,0);
                    hash.AppendData(buffer,0,count*stride);
                }
                return hash.GetHashAndReset();
            }
            finally { ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
        }
        catch (Exception) { return null; }
    }
}
