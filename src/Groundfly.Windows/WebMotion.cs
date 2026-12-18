using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// One session, one small passive text run. No label, value or page content
// is queried. This can filter observation noise, never identify an input
// surface or serve as receipt of an action.
internal sealed class WebMotion
{
    internal sealed record Slot(ControlScope Scope,WindowTaskStamp Stamp,uint Tick,string Document,
        string Focus,Rect Viewport,Rect Label);
    internal sealed record Change(Slot Slot,ulong Before,ulong After);
    sealed record Match(Change? Change);

    readonly Lock gate=new();
    Change? previous;
    long generation, lastChange;
    bool learned;
    int probing;

    internal void Reset()
    {
        lock (gate)
        {
            generation++;
            previous=null;
            learned=false;
        }
    }

    // Seeing the same change repeatedly against a frozen planning image
    // isn't evidence of a live region, nor is flipping between two values.
    internal bool Remember(Change change,long now)
    {
        if (change.Before==change.After) return false;
        if (previous==null || previous.Slot!=change.Slot || now-lastChange>5000)
        {
            previous=change;
            lastChange=now;
            return learned=false;
        }
        if (previous.After==change.After) return learned;
        if (!learned && previous.Before==change.After) return false;
        previous=change;
        lastChange=now;
        return learned=true;
    }

    internal async Task<bool> SameAsync(CollaborationView before,CollaborationView next,
        CancellationToken ct,Rect? protectedArea=null)
    {
        ct.ThrowIfCancellationRequested();
        if (protectedArea!=null && (next.Tick==null || next.Tick!=before.Tick ||
            before.Frame?.Scope is not { } scope || next.Frame==null || !before.Frame.SameSource(next.Frame) ||
            !Contains(scope.Client,protectedArea.Value))) return false;
        bool same=before.Equivalent(next);
        if (same && (protectedArea==null || before.Frame!.Jpeg.AsSpan().SequenceEqual(next.Frame!.Jpeg))) return true;
        if (before.Target!=next.Target || before.Facts!=next.Facts || before.Stamp!=next.Stamp ||
            next.Stamp.Title==null || next.Target is not { Desktop:true,Background:false } ||
            next.Tick==null || before.Tick!=next.Tick || before.Layout?.SameAs(next.Layout)!=true ||
            next.Frame?.Scope is not { } client || before.Frame?.SameSource(next.Frame)!=true) return false;

        long epoch;
        lock (gate) epoch=generation;
        if (Interlocked.CompareExchange(ref probing,1,0)!=0) return false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(700);
        var token=timeout.Token;
        var probe=Task.Run<Match?>(() =>
        {
            try
            {
                return Read(before,next,client,protectedArea,same,token);
            }
            catch (Exception ex) when (ex is COMException or ElementNotAvailableException or ElementNotEnabledException or
                InvalidOperationException or ArgumentException or Win32Exception or UnauthorizedAccessException or
                TimeoutException or NotSupportedException or InvalidCastException) { return null; }
            finally { Volatile.Write(ref probing,0); }
        });
        try
        {
            var result=await probe.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (epoch!=generation || result==null) return false;
                return result.Change==null || Remember(result.Change,Environment.TickCount64);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    static bool Current(CollaborationView view) => GetForegroundWindow()==view.Target.Handle &&
        LastInputTick()==view.Tick && view.Frame!.IsClientCurrent(view.Target) &&
        WindowCatalog.TitleStamp(view.Target)==view.Stamp.Title &&
        view.Layout!.SameAs(DesktopScreen.Current()) && InputSurface.Available(view.Target.Handle);

    static bool Contains(Rect client,Rect area) => area.Width>0 && area.Height>0 && client.Contains(area);

    static Match? Read(CollaborationView before,CollaborationView next,ControlScope scope,Rect? area,
        bool same,CancellationToken ct)
    {
        var left=before.Frame!.Preview;
        var right=next.Frame!.Preview;
        if (left.PixelWidth!=right.PixelWidth || left.PixelHeight!=right.PixelHeight ||
            !Current(next) || !BrowserWindow.IsBrowser(next.Target,chromiumOnly:true)) return null;
        var client=scope.Client;
        double sx=client.Width/right.PixelWidth,sy=client.Height/right.PixelHeight,dpi=scope.Dpi/96d;
        if (area!=null && !Fingerprint(left,area.Value).AsSpan().SequenceEqual(Fingerprint(right,area.Value))) return null;
        if (same) return new Match(null);
        if (!CollaborationView.TryDifference(left,right,(int)Math.Ceiling(128*dpi/sx),
                (int)Math.Ceiling(44*dpi/sy),out var diff) || diff.IsEmpty) return null;
        var bounds=new Rect(client.Left+diff.X*sx,client.Top+diff.Y*sy,diff.Width*sx,diff.Height*sy);
        var at=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
        ChromiumAccessibility.Prepare(next.Target,scope,ct);
        var slot=Passive(next,scope,at,dpi,ct);
        if (slot==null || !Rect.Inflate(slot.Label,3*sx,3*sy).Contains(bounds) ||
            area!=null && slot.Label.IntersectsWith(area.Value) || !Current(next)) return null;
        return new(new Change(slot,Hash(left),Hash(right)));

        byte[] Fingerprint(BitmapSource image,Rect r)
        {
            int x=(int)Math.Floor((r.Left-client.Left)/sx),y=(int)Math.Floor((r.Top-client.Top)/sy);
            int w=(int)Math.Ceiling((r.Right-client.Left)/sx)-x,h=(int)Math.Ceiling((r.Bottom-client.Top)/sy)-y;
            int length=checked(w*h*3);
            var pool=System.Buffers.ArrayPool<byte>.Shared;
            var pixels=pool.Rent(length);
            try
            {
                var bgr=new FormatConvertedBitmap(image,PixelFormats.Bgr24,null,0);
                bgr.CopyPixels(new Int32Rect(x,y,w,h),pixels,w*3,0);
                return SHA256.HashData(pixels.AsSpan(0,length));
            }
            finally { pool.Return(pixels,clearArray:true); }
        }
        ulong Hash(BitmapSource image) => BitConverter.ToUInt64(Fingerprint(image,slot.Label));
    }

    static string? Id(AutomationElement? element) =>
        element?.GetRuntimeId() is { Length:>0 and <=64 } id ? string.Join(',',id) : null;

    static Slot? Passive(CollaborationView next,ControlScope scope,Point at,double dpi,CancellationToken ct)
    {
        var node=AutomationElement.FromPoint(at);
        if (node==null || node.Current.ControlType!=ControlType.Text) return null;
        var label=node.Current.BoundingRectangle;
        if (!Contains(scope.Client,label) || !label.Contains(at) || label.Width>136*dpi || label.Height>44*dpi ||
            Id(AutomationElement.FocusedElement) is not { } focus) return null;
        var root=AutomationElement.FromHandle(scope.Handle);
        Slot? result=null;
        for (int depth=0;depth<48 && node!=null;depth++,node=TreeWalker.RawViewWalker.GetParent(node))
        {
            ct.ThrowIfCancellationRequested();
            if (Automation.Compare(node,root)) return result;
            var info=node.Current;
            var role=info.ControlType;
            if (role==ControlType.Document)
            {
                if (result!=null || !info.BoundingRectangle.Contains(label) || info.ProcessId!=scope.Pid ||
                    info.IsOffscreen || Id(node) is not { } document) return null;
                result=new(scope,next.Stamp,next.Tick!.Value,document,focus,info.BoundingRectangle,label);
            }
            else if (result==null && (info.ProcessId!=scope.Pid || info.IsOffscreen || info.IsPassword ||
                info.IsKeyboardFocusable || info.HasKeyboardFocus ||
                role!=ControlType.Text && role!=ControlType.Group && role!=ControlType.Pane ||
                node.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is true ||
                node.GetCurrentPropertyValue(AutomationElement.IsValuePatternAvailableProperty) is true ||
                node.GetCurrentPropertyValue(AutomationElement.IsTogglePatternAvailableProperty) is true)) return null;
        }
        return null;
    }
}
