using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;

namespace Groundfly.Windows;

// A persistent layer for the conversation, independent of short-lived
// pointers and input previews. Geometry never travels back to the executor.
internal sealed class AnchoredNotes : MarkLayer
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
    readonly List<(long Id,Rect Bounds)> lines=[];
    readonly Rect frame,client;
    int width,height;
    byte[] gray=[];
    Rect[] obstacles=[];
    internal AnnotationScene Scene { get; private set; }
    internal IReadOnlyList<(long Id,Rect Bounds)> Lines => lines;

    internal AnchoredNotes(WindowFrame view,AnnotationScene scene) : base(default)
    {
        frame=view.Bounds;
        client=view.Scope!.Value.Client;
        Scene=scene;
        Update(view,scene);
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
    }

    internal void Update(WindowFrame view,AnnotationScene scene)
    {
        VerifyAccess();
        if (!scene.IsNote || scene.Items.Count==0 || view.Bounds!=frame || view.Scope?.Client!=client)
            throw new InvalidOperationException("The note surface changed");
        Scene=scene;
        var image=new FormatConvertedBitmap(view.Preview,PixelFormats.Gray8,null,0);
        width=image.PixelWidth;
        height=image.PixelHeight;
        gray=new byte[checked(width*height)];
        image.CopyPixels(gray,width,0);
        InvalidateVisual();
    }

    internal void AvoidTargets(Rect[] bounds)
    {
        if (obstacles.SequenceEqual(bounds)) return;
        obstacles=bounds;
        InvalidateVisual();
    }

    static Brush TextInk(MarkColor color, bool dark)
    {
        if (SystemParameters.HighContrast) return SystemColors.WindowTextBrush;
        if (!dark) return MarkInk.For(color,false).Caption;
        return color switch
        {
            MarkColor.Blue => Brushes.LightSkyBlue, MarkColor.Red => Brushes.LightPink,
            MarkColor.Green => Brushes.Aquamarine, MarkColor.Amber => Brushes.PaleGoldenrod,
            _ => Brushes.White
        };
    }

    protected override void OnRender(DrawingContext context)
    {
        var prior=lines.ToArray();
        lines.Clear();
        if (RenderSize.Width<1 || RenderSize.Height<1) return;
        Rect Local(Rect rect) => DesktopMarker.Local(rect,frame,RenderSize);
        var area=Local(client);
        var room=Rect.Inflate(Rect.Intersect(new Rect(RenderSize),area),-14,-12);
        if (room.IsEmpty || room.Width<82 || room.Height<36) return;
        var busy=obstacles.Where(b=>!b.IsEmpty).Select(b=>Rect.Inflate(Local(b),10,10)).ToList();
        if (!BarArea.IsEmpty) busy.Add(Rect.Inflate(Local(BarArea),8,8));
        var dpi=VisualTreeHelper.GetDpi(this);
        bool Blank(Rect box,out bool dark)
        {
            double x=width/area.Width,y=height/area.Height;
            var pixels=new Int32Rect((int)Math.Floor((box.X-area.X)*x),(int)Math.Floor((box.Y-area.Y)*y),
                (int)Math.Ceiling(box.Width*x),(int)Math.Ceiling(box.Height*y));
            return TaskCue.Blank(gray,width,pixels,out dark);
        }
        foreach (var item in Scene.Items)
        {
            double font=15*ScaleFor(item.Style);
            var title=new FormattedText(item.Text!,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Face,
                font,Brushes.Black,null,TextFormattingMode.Display,dpi.PixelsPerDip)
            {
                MaxTextWidth=Math.Min(15*font,room.Width-16), LineHeight=Math.Ceiling(font*1.48),
                Trimming=TextTrimming.None
            };
            var size=new Size(Math.Ceiling(title.Width)+16,Math.Ceiling(title.Height)+10);
            if (size.Width>room.Width || size.Height>room.Height) continue;
            IEnumerable<Rect> Slots()
            {
                if (item.Placement!=MarkPlacement.Auto)
                {
                    var direction=item.Placement.Direction();
                    yield return new Rect(room.X+(room.Width-size.Width)*(1+direction.X)/2,
                        room.Y+(room.Height-size.Height)*(1+direction.Y)/2,size.Width,size.Height);
                }
                else
                {
                    foreach (var old in prior.Where(line=>line.Id==item.Id)) yield return new Rect(old.Bounds.TopLeft,size);
                    if (lines.Count!=0)
                    {
                        var previous=lines[^1].Bounds;
                        yield return new Rect(previous.Left,previous.Bottom+2,size.Width,size.Height);
                    }
                }
                foreach (var box in TaskCue.Slots(room,Rect.Empty,size,Rect.Empty)) yield return box;
            }

            Rect fallback=Rect.Empty,chosen=Rect.Empty;
            bool dark=false;
            foreach (var box in Slots())
            {
                if (!room.Contains(box) || busy.Any(box.IntersectsWith)) continue;
                if (fallback.IsEmpty) fallback=box;
                if (Blank(box,out dark)) { chosen=box; break; }
                if (item.Placement!=MarkPlacement.Auto) break;
            }
            // Use paper only if no quiet margin fits or the user chose a
            // specific location. Never paint across a current action target.
            if (chosen.IsEmpty || SystemParameters.HighContrast)
            {
                if (fallback.IsEmpty) continue;
                chosen=fallback;
                dark=false;
                context.DrawRoundedRectangle(SystemParameters.HighContrast ? SystemColors.WindowBrush :
                    MarkInk.For(item.Style.Color,false).Paper,null,chosen,7,7);
            }
            title.SetForegroundBrush(TextInk(item.Style.Color,dark));
            context.DrawText(title,new Point(Math.Round((chosen.Left+8)*dpi.DpiScaleX)/dpi.DpiScaleX,
                Math.Round((chosen.Top+5)*dpi.DpiScaleY)/dpi.DpiScaleY));
            lines.Add((item.Id,chosen));
            busy.Add(Rect.Inflate(chosen,0,1));
        }
    }
}
