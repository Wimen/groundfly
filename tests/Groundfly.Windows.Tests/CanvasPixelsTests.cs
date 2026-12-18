using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;

// Simulate a redraw while querying the same accessibility node. The test
// uses local Bgr32 pixels and a mock input sink, never the system pointer.
internal static class CanvasPixelsTests
{
    internal static async Task Run()
    {
        const int w=320,h=208;
        var client=new Rect(-1400,45,w,h);
        var surface=new Rect(client.Left+22.5,client.Top+17.25,182,153);
        var buffer=new byte[4*w*h+80];
        byte[]? Read() => VisualClick.Fingerprint(buffer,w,h,client,surface);
        var expected=Read() ?? throw new InvalidOperationException("Missing client evidence");
        if (expected.Length!=32 ||
            VisualClick.Fingerprint(buffer,w,h,client,new Rect(-1600,90,200,160))!=null ||
            VisualClick.Fingerprint(buffer,w-1,h,client,surface)!=null ||
            VisualClick.Fingerprint(new byte[4*w*h-1],w,h,client,surface)!=null)
            throw new InvalidOperationException("Unbound canvas pixels");

        async Task Verify(string label,byte[]? fresh,bool allow)
        {
            var dispatch=new DesktopDispatch();
            bool claimed=false,sent=false,retired=false;
            try
            {
                var receipt=await dispatch.RunAsync(ticket=>
                {
                    VisualClick.CheckPixels(expected,fresh);
                    return VisualPointer.Deliver(32000,23000,ticket,()=>true,_=>false,
                        batch=>{ sent=true; return (uint)batch.Length; });
                },CancellationToken.None,onClaim:()=>claimed=true);
                if (receipt.Outcome!=Outcome.Unverified || !receipt.CanReview)
                    throw new InvalidOperationException("Unexpected pointer receipt");
            }
            catch (DesktopDispatch.InputChanged) { retired=true; }
            if (retired==allow || claimed!=allow || sent!=allow || dispatch.Busy)
                throw new InvalidOperationException("Canvas preflight failed: "+label);
        }

        await Verify("unreadable",null,false);
        await Verify("same",Read(),true);
        // Include partially covered boundary pixels. Changes to any BGR
        // channel matter, even below the JPEG difference threshold.
        foreach (var (x,y) in new[] { (22,17),(204,170),(127,86) })
        {
            for (int channel=0;channel<3;channel++)
            {
                int offset=4*(y*w+x)+channel;
                buffer[offset]=1;
                await Verify("redrawn",Read(),false);
                buffer[offset]=0;
            }
        }
        foreach (var (x,y) in new[] { (21,17),(22,16),(205,170),(204,171) })
            buffer[4*(y*w+x)]=255;
        for (int i=3;i<buffer.Length;i+=4) buffer[i]=65;
        await Verify("outside animation and padding",Read(),true);
        Console.WriteLine("PASS / same canvas pixels required after lookup, changed surface never claimed or sent");
    }
}
