using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

// In-memory client captures. No desktop access and no inference service.
internal static class VisualChangeTests
{
    internal static void Run()
    {
        ParticipantGestures();
        var desktop=new Rect(0,0,1024,768);
        var layout=new DesktopScreen.Layout(desktop,(1,desktop));
        var scope=new ControlScope(1,2,3,true,desktop,new Rect(0,84,1024,660),96);
        var canvas=new BrowserCanvas("document","drawing",scope.Client,new Rect(160,120,500,400),7);
        if (canvas==(canvas with { Renderer=8 }))
            throw new InvalidOperationException("A replacement renderer retained the previous canvas binding");
        bool Hit(Point p,nint capture=1,nint hit=7) =>
            CanvasHandoff.Inside(scope,canvas.Surface,7,capture,hit,scope.Client,p);
        if (!Hit(new(222,245)) || !Hit(new(222,245),7,1) || Hit(new(840,245)) || Hit(new(200,35)) ||
            Hit(new(222,245),9,7) || Hit(new(222,245),1,8) || Hit(new(160,245)))
            throw new InvalidOperationException("Participant activity escaped the bound renderer or canvas");
        var history=new VisualHistory();
        history.Record(scope,9,layout,canvas,new(512,333));
        history.Record(scope,9,layout,canvas,new(310,412));
        if (history.Conflict(new(512,333))==null || history.Conflict(new(509,335))==null ||
            history.Conflict(new(512,362))!=null || !history.Facts().Contains("(310,412)") ||
            history.Facts().Contains("document") || history.Facts().Contains("drawing"))
            throw new InvalidOperationException("Pointer history lost its scope or exposed a native identifier");
        var offset=new VisualHistory();
        offset.Record(scope,9,layout,canvas,new(531,527),new Rect(540,395,21,22));
        if (offset.Conflict(new(546,527))==null || offset.Conflict(new(566,527))!=null ||
            offset.Conflict(new(546,486))!=null || offset.Facts().Contains("546"))
            throw new InvalidOperationException("A nearby proposal ignored the changed region or leaked its coordinates");
        var facts=offset.Facts();
        offset.Protect(canvas,new(473,389,21,21));
        offset.Protect(canvas with { Renderer=8 },new(409,392,19,19));
        var conflict=offset.Conflict(new(471,526));
        if (conflict==null || !conflict.Contains("(471,526)") || !DesktopCommand.Literal(conflict,160) ||
            conflict.Contains("473") || conflict.Contains("389") || offset.Conflict(new(410,526))!=null ||
            offset.Facts()!=facts)
            throw new InvalidOperationException("An unrelated surface vetoed a click or exposed protected locations");
        offset.Observe(scope,11,layout);
        if (offset.Conflict(new(546,527))!=null || offset.Conflict(new(471,526))!=null)
            throw new InvalidOperationException("A stale visual region survived a document change");
        history.Observe(scope,10,layout);
        if (history.Facts()!="" || history.Conflict(new(512,333))!=null)
            throw new InvalidOperationException("Old pointer survived a tab change");
        history.Record(scope,10,layout,canvas,new(310,412));
        history.Record(scope,10,layout,canvas with { Element="other" },new(250,230));
        if (history.Conflict(new(310,412))!=null) throw new InvalidOperationException("Canvas identity changed");
        history.Observe(scope with { Pid=3 },10,layout);
        if (history.Facts()!="") throw new InvalidOperationException("Old pointer survived a process change");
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
                // There is no proposed coordinate for another participant.
                if (VisualChange.LocalChange(before,a,b,client,surface)!=(expected || name=="far away"))
                    throw new InvalidOperationException($"Participant change: {name} at {scale}x");
            }
            Test("stable local edit",Block(),Block(),true);
            // At all tested scales the pointer can miss the visual center.
            // A separate changed patch must not expand the excluded area.
            BitmapSource Pair()=>Sample((x,y)=>(Math.Abs(x-3)<9 && Math.Abs(y)<7) ||
                (Math.Abs(x+16)<3 && Math.Abs(y)<3) ? edit : fill);
            if (!VisualChange.Changed(before,Pair(),Pair(),client,surface,area,out var patch) ||
                !patch.Contains(client.X+118*scale,client.Y+94*scale) ||
                patch.Contains(client.X+92*scale,client.Y+94*scale) ||
                patch.Width>18*scale || patch.Height>14*scale ||
                VisualChange.Changed(before,Block(),before,client,surface,area,out var transient) ||
                !transient.IsEmpty)
                throw new InvalidOperationException($"Visual exclusion must follow only the persistent component at {scale}x");
            foreach (var (down,up) in new[]{(false,false),(false,true),(true,false)})
            {
                // A passive animation can produce the same solid patch.
                // A click in the margin or a drag across the edge cannot own it.
                var outside=new CanvasHandoff.Gesture(100);
                outside.Signal(true,1,120,down);
                outside.Signal(false,1,160,up);
                if (!VisualChange.LocalChange(before,Block(),Block(),client,surface) ||
                    outside.Paired || outside.Recent(160,200))
                    throw new InvalidOperationException("An off-canvas gesture claimed an animation");
            }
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
            BitmapSource Split()=>Sample((x,y)=>Math.Abs(Math.Abs(x)-45)<9 && Math.Abs(y)<7 ? edit : fill);
            Test("separate regions",Split(),Split());
            if (VisualChange.Changed(before,Block(),Block(),client,surface,new Rect(-2000,20,34,34)))
                throw new InvalidOperationException("Accepted an off-client point");
        }
        Console.WriteLine("PASS / stable canvas change, three scales, negative origin, transient, caret, hover and redraw");
    }

    static void ParticipantGestures()
    {
        void Expect(CanvasHandoff.Gesture signal,string label,uint? tick=502,uint now=901,bool expected=false)
        {
            if (signal.Recent(tick,now)!=expected)
                throw new InvalidOperationException("Canvas handoff: "+label);
        }
        if (CanvasHandoff.Gesture.EventMatches(500,501) || CanvasHandoff.Gesture.EventMatches(500,100) ||
            !CanvasHandoff.Gesture.EventMatches(500,490) || !CanvasHandoff.Gesture.EventMatches(1,uint.MaxValue) ||
            CanvasHandoff.Gesture.CanReuse(500,501,501) || CanvasHandoff.Gesture.CanReuse(500,500,501) ||
            CanvasHandoff.Gesture.CanReuse(500,500,null) || !CanvasHandoff.Gesture.CanReuse(500,500,500))
            throw new InvalidOperationException("Rebound a capture to a different input epoch");
        var gesture=new CanvasHandoff.Gesture(400);
        Expect(gesture,"motion or animation alone");
        gesture.Signal(false,1,502,true);
        Expect(gesture,"unpaired release");
        gesture.Signal(true,1,396,true);
        gesture.Signal(false,1,501,true);
        Expect(gesture,"pre-dispatch press");
        gesture.Signal(true,1,490,true);
        gesture.Signal(false,2,501,true);
        Expect(gesture,"sibling capture");
        gesture.Signal(true,1,490,true);
        Expect(gesture,"press without release");
        gesture.Signal(false,1,502,true);
        if (!gesture.Paired) throw new InvalidOperationException("Missing locally paired capture");
        int paired=gesture.Version;
        Expect(gesture,"missing input stamp",null);
        Expect(gesture,"own input stamp",400);
        Expect(gesture,"later unrelated motion",4500,4800);
        Expect(gesture,"paired capture",expected:true);
        Expect(gesture,"pointer parking after a confirmed release",506,expected:true);
        gesture.Signal(true,1,703,true);
        if (gesture.Paired || paired==gesture.Version)
            throw new InvalidOperationException("An in-flight capture survived newer input");
        Expect(gesture,"new press invalidates older release");
        gesture.Signal(false,1,4200,true);
        Expect(gesture,"long capture",4200,4300);
        var wrapped=new CanvasHandoff.Gesture(uint.MaxValue-150);
        wrapped.Signal(true,1,uint.MaxValue-75,true);
        wrapped.Signal(false,1,10,true);
        Expect(wrapped,"tick wrap",11,220,true);
    }
}
