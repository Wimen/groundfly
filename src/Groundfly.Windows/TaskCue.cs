using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;

namespace Groundfly.Windows;

// A short comment printed in unused space by the object the conversation
// concerns. Screen pixels are inspected locally and never used as input points.
internal sealed class TaskCue : MarkLayer
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush Dark = new SolidColorBrush(Color.FromRgb(24,32,45));
    static readonly Brush Light = new SolidColorBrush(Color.FromRgb(250,252,255));
    readonly WindowFrame frame;
    readonly Rect client, viewport, subject;
    readonly DesktopMatch? guide;
    readonly int width,height;
    readonly byte[] pixels;
    internal string Text { get; }
    internal bool Preview => guide!=null;
    internal Rect ScreenBounds { get; private set; } = Rect.Empty;
    internal long FirstPaint { get; private set; }
    internal event Action<TaskCue>? Painted;
    internal event Action<TaskCue>? PlacementChanged;

    internal TaskCue(string text,WindowFrame frame,Rect viewport,Rect subject,DesktopMatch? guide=null)
        : base(default)
    {
        this.frame=frame;
        this.viewport=viewport;
        this.subject=subject;
        this.guide=guide;
        Text=text;
        client=frame.Scope!.Value.Client;
        var bitmap=new FormatConvertedBitmap(frame.Preview,PixelFormats.Gray8,null,0);
        width=bitmap.PixelWidth;
        height=bitmap.PixelHeight;
        pixels=new byte[checked(width*height)];
        bitmap.CopyPixels(pixels,width,0);
        IsHitTestVisible=false;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
    }

    // Inspect the whole footprint, including quiet space around the text.
    // A busy screen falls back to the bar instead of covering existing text.
    internal static bool Blank(ReadOnlySpan<byte> gray,int stride,Int32Rect box,out bool dark)
    {
        dark=false;
        if (box.X<0 || box.Y<0 || box.Width<1 || box.Height<1 || stride<1 ||
            box.X+box.Width>stride || box.Y+box.Height>gray.Length/stride) return false;
        int min=255,max=0;
        for (int row=box.Y;row<box.Y+box.Height;row++)
        {
            var line=gray.Slice(row*stride+box.X,box.Width);
            foreach (byte x in line)
            {
                min=Math.Min(min,x);
                max=Math.Max(max,x);
                // Light panel dividers barely change the background tone
                // but are still obvious when a line of ink crosses them.
                if (max-min>9) return false;
            }
        }
        dark=max<=105;
        return dark || min>=165;
    }

    internal static IEnumerable<Rect> Slots(Rect available,Rect focus,Size size,Rect exclude)
    {
        if (available.IsEmpty || available.Width<size.Width || available.Height<size.Height) yield break;
        bool Allowed(Rect rect) => available.Contains(rect) &&
            (focus.IsEmpty || !focus.IntersectsWith(rect)) && (exclude.IsEmpty || !exclude.IntersectsWith(rect));
        // Prefer the right margin of the object. The horizontal offset stays
        // fixed when the sentence changes, so the next turn reads in place.
        if (!focus.IsEmpty)
        {
            foreach (bool right in new[]{true,false})
            {
                var x=right ? focus.Right+32 : focus.Left-32-size.Width;
                double start=Math.Max(available.Top,focus.Top+12);
                var end=Math.Min(available.Bottom-size.Height,focus.Bottom+24);
                for (var y=start;y<=end;y+=8)
                {
                    var box=new Rect(new Point(x,y),size);
                    if (Allowed(box)) yield return box;
                }
            }
        }
        foreach (var x in new[]{available.Right-size.Width,available.Left})
        {
            for (var y=available.Top;y<=available.Bottom-size.Height;y+=12)
            {
                var box=new Rect(new Point(x,y),size);
                if (Allowed(box)) yield return box;
            }
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        bool wasEmpty=ScreenBounds.IsEmpty;
        try { RenderCaption(context); }
        finally
        {
            if (wasEmpty!=ScreenBounds.IsEmpty) PlacementChanged?.Invoke(this);
        }
    }

    void RenderCaption(DrawingContext context)
    {
        ScreenBounds=Rect.Empty;
        if (RenderSize.Width<1 || RenderSize.Height<1) return;
        Rect Local(Rect rect) => DesktopMarker.Local(rect,frame.Bounds,RenderSize);
        var available=Rect.Intersect(Local(viewport),Local(client));
        if (available.IsEmpty || available.Width<32 || available.Height<40) return;
        var excluded=BarArea.IsEmpty ? Rect.Empty : Local(BarArea);
        var focus=subject.IsEmpty ? Rect.Empty : Local(subject);
        if (guide!=null)
        {
            var outline=DesktopMarker.Outline(Local(guide.Bounds),MarkerShape.Circle,available,1);
            DesktopMarker.Draw(context,outline,MarkerShape.Circle,Ink,1);
        }

        var dpi=VisualTreeHelper.GetDpi(this);
        var space=Rect.Inflate(available,-12,-12);
        var clientArea=Local(client);
        foreach (var lineWidth in new[]{206,160,120})
        {
            var text=new FormattedText(Text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Face,
                15,Dark,null,TextFormattingMode.Display,dpi.PixelsPerDip)
                { MaxTextWidth=lineWidth,LineHeight=23,Trimming=TextTrimming.None };
            if (text.Height>98) continue;
            var size=new Size(Math.Ceiling(text.Width)+20,Math.Ceiling(text.Height)+16);
            foreach (var box in Slots(space,focus,size,excluded))
            {
                double sx=width/clientArea.Width,sy=height/clientArea.Height;
                var imageBox=new Int32Rect((int)Math.Floor((box.X-clientArea.X)*sx),
                    (int)Math.Floor((box.Y-clientArea.Y)*sy),(int)Math.Ceiling(box.Width*sx),(int)Math.Ceiling(box.Height*sy));
                if (!Blank(pixels,width,imageBox,out bool dark)) continue;
                var origin=new Point(Math.Round((box.X+10)*dpi.DpiScaleX)/dpi.DpiScaleX,
                    Math.Round((box.Y+8)*dpi.DpiScaleY)/dpi.DpiScaleY);
                text.SetForegroundBrush(dark ? Light : Dark);
                context.DrawText(text,origin);
                double x=frame.Bounds.Width/RenderSize.Width,y=frame.Bounds.Height/RenderSize.Height;
                ScreenBounds=new Rect(frame.Bounds.X+box.X*x,frame.Bounds.Y+box.Y*y,box.Width*x,box.Height*y);
                if (FirstPaint==0)
                {
                    FirstPaint=Environment.TickCount64;
                    Painted?.Invoke(this);
                }
                return;
            }
        }
    }
}
