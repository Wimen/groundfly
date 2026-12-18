using Groundfly.Core;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Windows;

// The local comparison always uses the same client window. A track planner
// sees the authorized desktop video, whose projection can span multiple panels.
internal sealed record CollaborationView(DesktopTarget Target, WindowFrame? Frame, WindowTaskStamp Stamp,
    uint? Tick, string Facts, DesktopScreen.Layout? Layout)
{
    public static CollaborationView Read(DesktopTarget target, long revision, bool restricted,
        bool desktopVideo, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var before = Native.LastInputTick();
        var stamp = new WindowTaskStamp(revision, WindowCatalog.TitleStamp(target));
        var layout = desktopVideo && target.Desktop ? DesktopScreen.Current() ?? throw new Moving() : null;
        var frame = target.Background ? restricted ? null : DesktopScreen.Capture() : WindowFrame.Capture(target);
        ct.ThrowIfCancellationRequested();
        if (WindowCatalog.TitleStamp(target) != stamp.Title ||
            layout != null && !layout.SameAs(DesktopScreen.Current())) throw new Moving();
        if (before != Native.LastInputTick()) throw new Moving(pointer:true);
        var facts = target.Background ? "Windows 桌面，当前没有应用窗口。" :
            layout == null ? "当前应用的客户区画面。" : "当前应用在前台，位置按完整视频画面标注。";
        return new(target,frame,stamp,before,facts,layout);
    }

    // Recreate the projection used for this observation. A thumbnail, a
    // gutter or a different window cannot supply a foreground location.
    internal static Rect? Project(ControlScope scope, DesktopScreen.Layout? layout, long revision, ImagePoint point)
    {
        if (point.X is < 0 or > 1000 || point.Y is < 0 or > 1000 ||
            scope.Desktop != (layout != null) || scope.Client.IsEmpty || scope.Frame.IsEmpty) return null;
        Rect area;
        if (layout is { Count: > 1 })
        {
            // Mirror LiveDisplays.Prepare. A foreground window without a
            // physical monitor cannot use cursor-based focus as proof.
            var screens = layout.Panels;
            var bounds = scope.Frame;
            var window = new DisplayMap.Box((int)bounds.X,(int)bounds.Y,(int)bounds.Width,(int)bounds.Height);
            var active = DisplayMap.Focus(screens,window,null);
            if (active.Overlap(window) == 0) return null;
            var map = new DisplayMap(screens,active,revision);
            if (!map.TryLocate(point,out var tile,out var pixel) || tile.Screen != active) return null;
            area = new Rect(pixel.X-17,pixel.Y-17,34,34);
            if (!new Rect(active.X,active.Y,active.Width,active.Height).Contains(area)) return null;
        }
        else
        {
            var source = layout?.Bounds ?? scope.Client;
            var x = source.Left + Math.Round((source.Width - 1) * point.X / 1000d);
            var y = source.Top + Math.Round((source.Height - 1) * point.Y / 1000d);
            area = new Rect(x-17,y-17,34,34);
            if (!source.Contains(area)) return null;
        }
        return scope.Client.Contains(area) && scope.Frame.Contains(area) ? area : null;
    }

    // A model-supplied pixel can only become a cue. Keep it out of native
    // control lookup, even if its description happens to match a button.
    internal DesktopMatch? Guide(DesktopCommand command)
    {
        if (command is not { Action:DesktopAction.Click, Point:{ } point } || Target.Background ||
            Frame?.Scope is not { } scope || !Frame.IsClientCurrent(Target) ||
            Native.GetForegroundWindow() != Target.Handle || !InputSurface.Available(Target.Handle) ||
            Layout != null && !Layout.SameAs(DesktopScreen.Current()) ||
            Project(scope,Layout,Stamp.Revision,point) is not { } area) return null;
        return new(command,scope.Frame,area,[],Mechanism.Highlight) { Scope=scope, TaskStamp=Stamp };
    }

    internal sealed class Moving(bool pointer=false) : Exception
    {
        internal bool InputChanged { get; }=pointer;
    }

    // Ignore a blinking caret only on an otherwise unchanged source.
    internal bool Equivalent(CollaborationView other)
    {
        if (Target != other.Target || Facts != other.Facts || Stamp != other.Stamp ||
            (Layout == null ? other.Layout != null : !Layout.SameAs(other.Layout))) return false;
        if (Frame==null || other.Frame==null) return Frame==other.Frame;
        if (!Frame.SameSource(other.Frame)) return false;
        if (Frame.Jpeg.AsSpan().SequenceEqual(other.Frame.Jpeg)) return true;
        if (Frame.Scope==null) return false;
        return OnlyCaret(Frame.Preview,other.Frame.Preview);
    }

    internal static bool OnlyCaret(BitmapSource a, BitmapSource b) =>
        TryDifference(a,b,4,66,out _);

    // The same threshold that wakes a wait must identify the changed area.
    // A caret check keeps its early exit, even on a dense desktop.
    internal static bool TryDifference(BitmapSource a,BitmapSource b,int maxWidth,int maxHeight,out Int32Rect area)
    {
        area=Int32Rect.Empty;
        if (a.PixelWidth!=b.PixelWidth || a.PixelHeight!=b.PixelHeight) return false;
        int width=a.PixelWidth, height=a.PixelHeight;
        var bytes=System.Buffers.ArrayPool<byte>.Shared;
        int length=checked(width*height*4);
        byte[] left=bytes.Rent(length), right=bytes.Rent(length);
        try
        {
            static void Read(BitmapSource image,byte[] pixels) =>
                new FormatConvertedBitmap(image,PixelFormats.Bgr32,null,0).CopyPixels(pixels,image.PixelWidth*4,0);
            Read(a,left);
            Read(b,right);
            int x0=width,x1=-1,y0=height,y1=-1;
            for (int i=0;i<length;i+=4)
            {
                // JPEG quantization can smear a one-pixel caret across an 8x8 block.
                if (Math.Abs(left[i]-right[i])<48 && Math.Abs(left[i+1]-right[i+1])<48 &&
                    Math.Abs(left[i+2]-right[i+2])<48) continue;
                int x=i/4%width,y=i/4/width;
                x0=Math.Min(x0,x); x1=Math.Max(x1,x); y0=Math.Min(y0,y); y1=y;
                if (x1-x0>=maxWidth || y1-y0>=maxHeight) return false;
            }
            if (x1>=0) area=new(x0,y0,x1-x0+1,y1-y0+1);
            return true;
        }
        finally { bytes.Return(left,clearArray:true); bytes.Return(right,clearArray:true); }
    }
}
