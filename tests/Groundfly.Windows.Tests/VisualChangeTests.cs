using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;

// In-memory client captures. No desktop access and no inference service.
internal static class VisualChangeTests
{
    internal static void Run()
    {
        const int w=216,h=188;
        const int fill=0xBDCADA,edit=0x083799;
        BitmapSource Sample(Func<int,int,int>? draw=null)
        {
            int[] pixels=new int[w*h];
            for (int y=0,i=0;y<h;y++)
            for (int x=0;x<w;x++,i++) pixels[i]=draw?.Invoke(x-108,y-94)??fill;
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4);
            image.Freeze();
            return image;
        }
        BitmapSource Block(int x=0,int color=edit) =>
            Sample((a,b)=>Math.Abs(a-x)<9 && Math.Abs(b)<7 ? color : fill);

        foreach (double scale in new[] {1d,1.5,3})
        {
            Rect client=new(-1024,300,w*scale,h*scale);
            Rect surface=new(client.X+24*scale,client.Y+16*scale,168*scale,156*scale);
            Rect area=new(client.X+108*scale-17,client.Y+94*scale-17,34,34);
            var before=Sample();
            void Test(string name,BitmapSource a,BitmapSource b,bool expected=false)
            {
                if (VisualChange.Changed(before,a,b,client,surface,area)!=expected)
                    throw new InvalidOperationException($"Visual change: {name} at {scale}x");
            }
            Test("stable local edit",Block(),Block(),true);
            Test("low JPEG variation",Block(),Block(color:0x0C3690),true);
            Test("no edit",Sample(),Sample());
            Test("transient",Block(),Sample());
            Test("appears late",Sample(),Block());
            Test("different changes",Block(),Block(color:0xA50009));
            Test("far away",Block(52),Block(52));
            Test("faint hover",Block(color:0x9EB4C8),Block(color:0x9EB4C8));
            BitmapSource Thin()=>Sample((x,y)=>Math.Abs(x)<2 && Math.Abs(y)<27 ? edit : fill);
            Test("caret",Thin(),Thin());
            BitmapSource Border()=>Sample((x,y)=>Math.Max(Math.Abs(x),Math.Abs(y)) is 7 or 8 ? edit : fill);
            Test("hollow hover",Border(),Border());
            BitmapSource Tiny()=>Sample((x,y)=>Math.Abs(x)<=2 && Math.Abs(y)<=2 ? edit : fill);
            Test("small pointer",Tiny(),Tiny());
            BitmapSource Page()=>Sample((_,_)=>edit);
            Test("redraw",Page(),Page());
            BitmapSource Separate()=>Sample((x,y)=>Math.Abs(x)<9 && Math.Abs(y)<7 || x>88 ? edit : fill);
            Test("outside canvas changes ignored",Separate(),Separate(),true);
            if (VisualChange.Changed(before,Block(),Block(),client,surface,new Rect(-2000,20,34,34)))
                throw new InvalidOperationException("Accepted an off-client point");
        }
        Console.WriteLine("PASS / stable canvas change, three scales, negative origin, transient, caret, hover and redraw");
    }
}
