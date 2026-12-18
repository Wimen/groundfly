using Groundfly.Core;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Windows;

// One observation bound to a window, not a cached screen coordinate. Page
// adapters can describe visible controls, but never propose the next action.
internal sealed record CollaborationView(DesktopTarget Target, WindowFrame? Frame, WindowTaskStamp Stamp,
    uint? Tick, string Facts, BrowserControls.Settings? Page, BoardPage? Board)
{
    public static CollaborationView Read(DesktopTarget target, long revision, bool requirePage,
        bool restricted, CancellationToken ct, bool offerExisting=false, bool boundExisting=false, bool inspectBoard=true)
    {
        ct.ThrowIfCancellationRequested();
        var before = Native.LastInputTick();
        var stamp = new WindowTaskStamp(revision, WindowCatalog.TitleStamp(target));
        if (target.Background)
            return new(target, restricted ? null : DesktopScreen.Capture(),stamp,before,"Windows 桌面，当前没有应用窗口。",null,null);

        BrowserControls.Settings? page = null;
        BoardPage? board = null;
        WindowFrame? capture=null;
        WindowFrame BoardFrame()=>capture??=WindowFrame.CaptureBoard(target,ct);
        string facts = "当前应用的客户区画面。";
        if (inspectBoard && BrowserWindow.IsBrowser(target,true))
        {
            if (boundExisting) (page,board)=ExistingBoard.Observe(target,ct,true,BoardFrame());
            else
            {
                try { page = BrowserControls.Observe(target,ct); }
                catch (BoardException) when (!requirePage)
                {
                    if (offerExisting)
                    {
                        try { (page,board)=ExistingBoard.Observe(target,ct,false,BoardFrame()); }
                        catch (BoardException) { } // No recognized local board in this browser.
                    }
                }
            }
            facts = "浏览器已在前台。";
            if (page != null)
            {
                facts += (page.Existing ? "" : "已打开 playgomokuonline.com。") + page.Description;
                if (page is { Mode:"与朋友对战",Size:"15×15",Renju:false,Result:null })
                    board = BoardPage.Read(target,ct,true,BoardFrame());
                if (board!=null)
                {
                    if (board.DocumentId != page.DocumentId || board.Viewport != page.Viewport ||
                        board.Scope != page.Scope) throw new BoardException("标签页发生变化，协作已暂停。");
                    string Stones(char color) => string.Join(' ',board.Grid.Cells
                        .Select((c,i) => (c,i)).Where(p => p.c == color)
                        .Select(p => new BoardPoint(p.i % board.Grid.Size,p.i / board.Grid.Size).Cell));
                    facts += $"对局仍在进行，没有胜负提示。已占用交叉点：黑 [{Stones('B')}]，白 [{Stones('W')}]。";
                }
            }
        }
        if (requirePage && page == null) throw new BoardException("已离开对局页面。");
        ct.ThrowIfCancellationRequested();
        var frame = capture ?? WindowFrame.Capture(target);
        if (page!=null)
        {
            if (!frame.Matches(page.Scope) || (page.Existing ?
                (page,board)!=ExistingBoard.Observe(target,ct,true,BoardFrame()) : page!=BrowserControls.Observe(target,ct)))
                throw new BoardException("页面正在变化。");
        }
        if (WindowCatalog.TitleStamp(target)!=stamp.Title) throw new Moving();
        if (before!=Native.LastInputTick()) throw new Moving(pointer:true);
        return new(target,frame,stamp,before,facts,page,board);
    }

    byte[]? crop;

    // Only a verified local game can be reduced to the board and its
    // coordinate rim. Setup and terminal screens retain the public viewport.
    // Reuse an unchanged observation without repeatedly re-encoding it.
    internal byte[] PlanningImage()
    {
        if (Page==null) return Frame!.Jpeg;
        if (crop!=null) return crop;
        var viewport=Page.Viewport;
        if (Board!=null)
        {
            if (Frame?.Grid!=Board.Grid || Board.Scope!=Page.Scope ||
                Board.DocumentId!=Page.DocumentId || Board.Viewport!=viewport) throw new Moving();
            var grid=new Rect(Board.Position(new(0,0)),Board.Position(new(14,14)));
            if (!viewport.Contains(grid)) throw new Moving();
            double rim=grid.Width/14*1.55;
            grid.Inflate(rim,rim);
            viewport.Intersect(grid);
        }
        return crop=Crop(Frame!,Page.Scope,viewport);
    }

    internal static byte[] Crop(WindowFrame frame,ControlScope scope,Rect viewport)
    {
        var view=Rect.Intersect(viewport,scope.Client);
        if (!frame.Matches(scope) || view.IsEmpty) throw new Moving();
        var image=frame.Preview;
        double x=image.PixelWidth/scope.Client.Width, y=image.PixelHeight/scope.Client.Height;
        int left=(int)Math.Ceiling((view.Left-scope.Client.Left)*x);
        int top=(int)Math.Ceiling((view.Top-scope.Client.Top)*y);
        int right=(int)Math.Floor((view.Right-scope.Client.Left)*x);
        int bottom=(int)Math.Floor((view.Bottom-scope.Client.Top)*y);
        if (right-left<160 || bottom-top<160) throw new BoardException("请放大棋盘所在窗口。");
        var region=new CroppedBitmap(image,new Int32Rect(left,top,right-left,bottom-top));
        foreach (int quality in new[]{84,68,50,35})
        {
            var encoder=new JpegBitmapEncoder { QualityLevel=quality };
            encoder.Frames.Add(BitmapFrame.Create(region));
            using var bytes=new MemoryStream();
            encoder.Save(bytes);
            if (bytes.Length<=194560) return bytes.ToArray();
        }
        throw new InvalidDataException("Board image too large");
    }

    internal sealed class Moving(bool pointer=false) : Exception
    {
        internal bool InputChanged { get; }=pointer;
    }

    // Suppress a caret blink or animated decoration while the planner waits.
    // Never promote a changed page, document or location to an input receipt.
    internal bool Equivalent(CollaborationView other)
    {
        if (Target != other.Target || Facts != other.Facts || Page != other.Page ||
            Board != other.Board || Stamp!=other.Stamp) return false;
        if (Frame==null || other.Frame==null) return Frame==other.Frame;
        if (!Frame.SameSource(other.Frame)) return false;
        if (Page!=null || Frame.Jpeg.AsSpan().SequenceEqual(other.Frame.Jpeg)) return true;
        if (Frame.Scope==null) return false;
        return OnlyCaret(Frame.Preview,other.Frame.Preview);
    }

    internal static bool OnlyCaret(BitmapSource a, BitmapSource b)
    {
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
            int x0=width,x1=-1,y0=height;
            for (int i=0;i<length;i+=4)
            {
                // JPEG quantization can smear a one-pixel caret across an 8x8 block.
                if (Math.Abs(left[i]-right[i])<48 && Math.Abs(left[i+1]-right[i+1])<48 &&
                    Math.Abs(left[i+2]-right[i+2])<48) continue;
                int x=i/4%width,y=i/4/width;
                x0=Math.Min(x0,x); x1=Math.Max(x1,x); y0=Math.Min(y0,y);
                if (x1-x0>3 || y-y0>65) return false;
            }
            return true;
        }
        finally { bytes.Return(left,clearArray:true); bytes.Return(right,clearArray:true); }
    }
}
