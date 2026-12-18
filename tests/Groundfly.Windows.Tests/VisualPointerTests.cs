using Groundfly.Core;
using Groundfly.Windows;
using Input=Groundfly.Windows.VisualPointer.Input;

// Offline only. No test here calls SendInput or moves the system pointer.
internal static class VisualPointerTests
{
    static void Require(bool ok,string what)
    {
        if (!ok) throw new InvalidOperationException("Visual pointer: "+what);
    }

    internal static async Task Run()
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=stop.Token;
        var dispatch=new DesktopDispatch();
        foreach (int size in new[] { 64,1024,1366,1920,3840,5501,16384 })
        {
            const int left=-1920;
            for (int i=0;i<size;i++)
            {
                int actual=VisualPointer.Absolute(i+left,left,size);
                Require(actual is >=0 and <=65535 && actual*size/65536==i,"physical pixel round trip");
            }
        }
        foreach (var (point,start,width) in new[] { (-1921,-1920,3840),(1920,-1920,3840),
            (0,0,0),(0,0,16385),(int.MinValue,int.MaxValue,256) })
        {
            try { VisualPointer.Absolute(point,start,width); throw new InvalidOperationException("Invalid coordinate accepted"); }
            catch (ArgumentOutOfRangeException) { }
        }

        foreach (int count in new[] { -1,0,1,2,3,4 })
        {
            var batches=new List<Input[]>();
            var result=await dispatch.RunAsync(ticket=>VisualPointer.Deliver(0,65535,ticket,
                ()=>true,_=>false,batch=>
                {
                    batches.Add(batch);
                    if (batches.Count>1) return 1;
                    return count<0 ? throw new InvalidOperationException() : (uint)count;
                }),ct);
            Require(batches[0] is [{ Type:0,Flags:0xc001,X:0,Y:65535 },{ Type:0,Flags:2,X:0,Y:0 },
                { Type:0,Flags:4,X:0,Y:0 }],"one absolute move and a paired click");
            Require(count==2 ? batches.Count==2 && batches[1] is [{ Type:0,Flags:4 }] : batches.Count==1,
                "release only an accepted unmatched down");
            Require(result.Outcome==Outcome.Unverified && result.CanReview==(count==3),
                "complete delivery never counts as application success");
        }

        foreach (int key in new[] { 0,1,2,4,5,6,0x10,0x11,0x12,0x5b,0x5c })
        {
            bool rejected=false,claimed=false,sent=false;
            try
            {
                await dispatch.RunAsync(ticket=>VisualPointer.Deliver(0,0,ticket,
                    ()=>key!=0,k=>k==key,_=>{ sent=true; return 3; }),ct,onClaim:()=>claimed=true);
            }
            catch (DesktopDispatch.InputChanged) { rejected=true; }
            Require(rejected && !sent && !claimed && !dispatch.Busy,"stale hit, modifier or pressed mouse button");
        }

        foreach (bool takeover in new[] { false,true })
        {
            bool current=true,sent=false;
            var epoch=new DesktopDispatch.PreviewInput(37,()=>current ? 37u : 38u);
            var result=await dispatch.RunAsync(ticket=>VisualPointer.Deliver(100,200,ticket,
                ()=>takeover || current,_=>false,_=>{ sent=true; return 3; }),ct,
                onClaim:()=>current=false,previewInput:takeover ? epoch : null);
            Require(!sent && result is { Outcome:Outcome.Unverified,CanReview:false },
                "new input or a foreground change after the claim prevents delivery");
        }

        foreach (bool failRelease in new[] { false,true })
        {
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var batches=new List<Input[]>();
            var result=await dispatch.RunAsync(ticket=>VisualPointer.Deliver(0,0,ticket,()=>true,_=>false,
                batch=>
                {
                    batches.Add(batch);
                    if (batches.Count==1) { cancel.Cancel(); return 2; }
                    return failRelease ? throw new InvalidOperationException() : 1u;
                }),cancel.Token);
            while (dispatch.Busy) await Task.Delay(2,ct);
            Require(result is { Outcome:Outcome.Unverified,CanReview:false } && batches.Count==2 &&
                batches[1] is [{ Flags:4 }],"cleanup after cancellation is attempted once and never retries");
        }
        Console.WriteLine("PASS / visual pointer pixel mapping, foreground loss, cancellation and partial delivery");
    }
}
