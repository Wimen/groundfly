using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Evidence for a fresh observation only. Two local, persistent pixel changes
// do not prove what the app did, or distinguish an identical opaque hover.
// The caller must have a complete, reviewable dispatch receipt first.
internal static class VisualChange
{
    internal static bool Observed(CollaborationView before,CollaborationView first,CollaborationView second,
        Rect surface,Rect area,uint gestureTick,out Rect changed)
    {
        changed=Rect.Empty;
        var target=before.Target;
        if (target.Background || !target.Desktop || before.Tick is not { } prior || prior==gestureTick ||
            first.Tick!=gestureTick || second.Tick!=gestureTick || first.Target!=target || second.Target!=target ||
            first.Stamp!=second.Stamp || before.Stamp.Title is not int title || first.Stamp.Title!=title ||
            // DesktopDispatch advances once on claim and once on completion.
            first.Stamp.Revision!=before.Stamp.Revision+2 ||
            before.Layout is not { } layout || !layout.SameAs(first.Layout) || !layout.SameAs(second.Layout) ||
            before.Frame is not { Scope:{ } scope } a || first.Frame is not { } b || second.Frame is not { } c ||
            ReferenceEquals(b,c) || ReferenceEquals(b.Preview,c.Preview) || !a.SameSource(b) || !a.SameSource(c))
            return false;

        bool Current() => GetForegroundWindow()==target.Handle && LastInputTick()==gestureTick &&
            c.IsClientCurrent(target) && WindowCatalog.TitleStamp(target)==title &&
            layout.SameAs(DesktopScreen.Current()) && InputSurface.Available(target.Handle) &&
            WindowNavigation.GetCursorPos(out var cursor) && Math.Abs(cursor.X-area.Left-area.Width/2)<=2 &&
            Math.Abs(cursor.Y-area.Top-area.Height/2)<=2 &&
            GetForegroundWindow()==target.Handle && LastInputTick()==gestureTick;

        if (!Current() || !Changed(a.Preview,b.Preview,c.Preview,scope.Client,surface,area,out var region) ||
            !Current()) return false;
        changed=region;
        return true;
    }

    // PrintWindow excludes the OS pointer. Work in the same downscaled
    // client previews as the collaboration observer, never the video mosaic.
    internal static bool Changed(BitmapSource before,BitmapSource first,BitmapSource second,
        Rect client,Rect surface,Rect area) => Changed(before,first,second,client,surface,area,out _);

    internal static bool Changed(BitmapSource before,BitmapSource first,BitmapSource second,
        Rect client,Rect surface,Rect area,out Rect changed) =>
        Compare(before,first,second,client,surface,area,out changed);

    // A scoped capture event carries no user coordinates. Look for one
    // dominant stable patch. Its bounds may only veto a proposed click,
    // not generate one. Never include these bounds in an observation.
    internal static bool LocalChange(BitmapSource before,BitmapSource first,BitmapSource second,
        Rect client,Rect surface) => LocalChange(before,first,second,client,surface,out _);

    internal static bool LocalChange(BitmapSource before,BitmapSource first,BitmapSource second,
        Rect client,Rect surface,out Rect changed) =>
        Compare(before,first,second,client,surface,null,out changed);

    static bool Compare(BitmapSource before,BitmapSource first,BitmapSource second,
        Rect client,Rect surface,Rect? expected,out Rect changed)
    {
        changed=Rect.Empty;
        int w=before.PixelWidth,h=before.PixelHeight;
        if (w is <1 or >1280 || h is <1 or >900 || first.PixelWidth!=w || first.PixelHeight!=h ||
            second.PixelWidth!=w || second.PixelHeight!=h || client.IsEmpty || !client.Contains(surface) ||
            surface.Width<128 || surface.Height<128) return false;
        var area=expected??surface;
        var center=new Point(area.Left+area.Width/2,area.Top+area.Height/2);
        if (area.IsEmpty || area.Width<=0 || area.Height<=0 || !client.Contains(area) ||
            !surface.Contains(new Rect(center.X-3,center.Y-3,6,6))) return false;

        double sx=w/client.Width,sy=h/client.Height;
        int left=(int)Math.Ceiling((surface.Left-client.Left)*sx),top=(int)Math.Ceiling((surface.Top-client.Top)*sy);
        int width=(int)Math.Floor((surface.Right-client.Left)*sx)-left;
        int height=(int)Math.Floor((surface.Bottom-client.Top)*sy)-top;
        if (left<0 || top<0 || width<24 || height<24 || left+width>w || top+height>h) return false;
        var crop=new Int32Rect(left,top,width,height);
        int x=(int)Math.Floor((center.X-client.Left+0.5)*sx)-left;
        int y=(int)Math.Floor((center.Y-client.Top+0.5)*sy)-top;
        int radius=Math.Clamp((int)Math.Ceiling(30*Math.Min(sx,sy)),10,30);
        int stride=4*width;
        var buffers=ArrayPool<byte>.Shared;
        byte[] pixels=buffers.Rent(3*stride*height);
        try
        {
            void Read(BitmapSource image,int offset) =>
                new FormatConvertedBitmap(image,PixelFormats.Bgr32,null,0).CopyPixels(crop,pixels,stride,offset);
            Read(before,0);
            Read(first,height*stride);
            Read(second,2*height*stride);
            if (expected==null && !Center(pixels,width,height,out x,out y)) return false;
            if (!Persistent(pixels,width,height,x,y,radius,expected==null,out var region)) return false;
            // A local region is derived from screen pixels alone. It cannot
            // identify the user's input coordinates or authorize a gesture.
            if (!region.IsEmpty)
            {
                changed=new Rect(client.Left+(left+x-radius+region.X)/sx,
                    client.Top+(top+y-radius+region.Y)/sy,region.Width/sx,region.Height/sy);
                changed.Intersect(surface);
            }
            return true;
        }
        finally { buffers.Return(pixels,clearArray:true); }
    }

    // Median positions tolerate small remote effects such as the previous
    // selection losing its highlight. This is only used for a participant.
    static bool Center(byte[] pixels,int width,int height,out int x,out int y)
    {
        x=y=0;
        Span<int> columns=stackalloc int[width],rows=stackalloc int[height];
        columns.Clear();
        rows.Clear();
        int changed=0,plane=4*width*height;
        for (int row=0,i=0;row<height;row++)
        for (int col=0;col<width;col++,i+=4)
        {
            if (Math.Abs(pixels[i]-pixels[i+plane])<92 && Math.Abs(pixels[i+1]-pixels[i+plane+1])<92 &&
                Math.Abs(pixels[i+2]-pixels[i+plane+2])<92) continue;
            columns[col]++;
            rows[row]++;
            changed++;
        }
        if (changed<36 || changed>width*height/5) return false;
        int middle=(changed+1)/2;
        while ((middle-=columns[x])>0) x++;
        middle=(changed+1)/2;
        while ((middle-=rows[y])>0) y++;
        return x>=3 && y>=3 && x<width-3 && y<height-3;
    }

    static bool Persistent(byte[] pixels,int width,int height,int x,int y,int radius,bool inferred,out Rect region)
    {
        region=Rect.Empty;
        int plane=width*height*4,side=radius*2+1;
        Span<byte> mask=stackalloc byte[side*side];
        mask.Clear();
        int strong=0,local=0,unstable=0,total=0;
        int Delta(int a,int b) => Math.Max(Math.Abs(pixels[a]-pixels[b]),
            Math.Max(Math.Abs(pixels[a+1]-pixels[b+1]),Math.Abs(pixels[a+2]-pixels[b+2])));
        for (int row=0,i=0;row<height;row++)
        for (int col=0;col<width;col++,i+=4)
        {
            int first=Delta(i,i+plane),second=Delta(i,i+plane*2);
            if (Math.Max(first,second)<48) continue; // Compression noise and faint cues.
            total++;
            int dx=col-x,dy=row-y;
            if (Math.Abs(dx)>radius || Math.Abs(dy)>radius) continue;
            local++;
            if (Delta(i+plane,i+plane*2)>32) { unstable++; continue; }
            if (Math.Min(first,second)<92) continue;
            mask[(dy+radius)*side+dx+radius]=1;
            strong++;
        }
        // A new page, a repaint across the canvas or an animated highlight
        // cannot vouch for a change at this point. Permit minor remote edits.
        if (strong<36 || unstable*5>local || total>width*height/5 || total>local*4+64 ||
            inferred && total>local+local/2+24) return false;

        // Require a solid patch close to the proposed point. A thin caret,
        // focus ring, transient glow or a distant update is insufficient.
        int reach=Math.Max(4,radius/3);
        for (int cy=radius-reach;cy<=radius+reach;cy++)
        for (int cx=radius-reach;cx<=radius+reach;cx++)
        {
            int filled=0;
            for (int dy=-2;dy<=2;dy++)
            for (int dx=-2;dx<=2;dx++) filled+=mask[(cy+dy)*side+cx+dx];
            if (filled<22) continue;
            region=Component(mask,side,cx,cy);
            return true;
        }
        return false;
    }

    // A click may change a compact area offset from the pointer. Remember
    // only that connected patch, not a remote repaint, pixel data or a
    // suggested alternative location. This can only veto a later click.
    static Rect Component(Span<byte> mask,int side,int cx,int cy)
    {
        int seed=cy*side+cx;
        if (mask[seed]==0)
        {
            // The 5x5 proof permits three missing pixels. Find one of
            // its solid inner neighbors even if the center was missing.
            for (int y=cy-1;y<=cy+1 && mask[seed]==0;y++)
            for (int x=cx-1;x<=cx+1;x++)
                if (mask[y*side+x]!=0) { seed=y*side+x; break; }
        }
        Span<int> stack=stackalloc int[side*side];
        int n=0,left=side,top=side,right=-1,bottom=-1;
        stack[n++]=seed;
        mask[seed]=0;
        while (n!=0)
        {
            int i=stack[--n],x=i%side,y=i/side;
            left=Math.Min(left,x); right=Math.Max(right,x);
            top=Math.Min(top,y); bottom=Math.Max(bottom,y);
            for (int row=Math.Max(0,y-1);row<=Math.Min(side-1,y+1);row++)
            for (int col=Math.Max(0,x-1);col<=Math.Min(side-1,x+1);col++)
            {
                int k=row*side+col;
                if (mask[k]==0) continue;
                mask[k]=0;
                stack[n++]=k;
            }
        }
        return new Rect(left,top,right-left+1,bottom-top+1);
    }
}
