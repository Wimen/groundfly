using Groundfly.Core;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Windows;

// One observation bound to a window, not a cached screen coordinate. Page
// adapters can describe visible controls, but never propose the next action.
internal sealed record CollaborationView(DesktopTarget Target, WindowFrame? Frame, WindowTaskStamp Stamp,
    uint? Tick, string Facts, BrowserControls.Settings? Page, BoardPage? Board)
{
    public static CollaborationView Read(DesktopTarget target, long revision, bool requirePage,
        bool restricted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var before = Native.LastInputTick();
        var stamp = new WindowTaskStamp(revision, WindowCatalog.TitleStamp(target));
        if (target.Background)
            return new(target, restricted ? null : DesktopScreen.Capture(),stamp,before,"Windows 桌面，当前没有应用窗口。",null,null);

        BrowserControls.Settings? page = null;
        BoardPage? board = null;
        string facts = "当前应用的客户区画面。";
        if (BrowserWindow.IsBrowser(target,true))
        {
            try { page = BrowserControls.Observe(target,ct); }
            catch (BoardException) when (!requirePage) { }
            facts = "浏览器已在前台。";
            if (page != null)
            {
                facts += "已打开 playgomokuonline.com。" + page.Description;
                if (page is { Mode:"与朋友对战",Size:"15×15",Renju:false,Result:null })
                {
                    board = BoardPage.Read(target,ct,true);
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
        var frame = WindowFrame.Capture(target);
        if (page != null && (!frame.Matches(page.Scope) || page != BrowserControls.Observe(target,ct)))
            throw new BoardException("页面正在变化。");
        if (WindowCatalog.TitleStamp(target)!=stamp.Title || before!=Native.LastInputTick())
            throw new Moving();
        return new(target,frame,stamp,before,facts,page,board);
    }

    internal sealed class Moving : Exception;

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
