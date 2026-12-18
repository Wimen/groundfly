using System.Windows;
using Groundfly.Windows;

// Synthetic pixel fingerprints. No browser, screen or service.
internal static class WebMotionTests
{
    internal static void Run()
    {
        var motion=new WebMotion();
        var frame=new Rect(-1200,100,900,560);
        var scope=new ControlScope(99,3,57,true,frame,frame,144);
        var slot=new WebMotion.Slot(scope,new WindowTaskStamp(1,2),35,"doc","focus",frame,new Rect(-1110,222,82,21));
        long now=0;
        void Test(string name,ulong from,ulong to,bool expected=false,WebMotion.Slot? alternate=null)
        {
            if (motion.Remember(new(alternate??slot,from,to),now+=250)!=expected)
                throw new InvalidOperationException($"Passive refresh: {name}");
        }
        Test("same",1,1);
        Test("first",1,2);
        Test("repeat sample",1,2);
        Test("reverse",2,1);
        Test("blink",1,2);
        Test("new value",2,3,true);
        Test("frozen source",1,3,true);
        Test("further update",1,4,true);
        now+=5100;
        Test("stale",4,5);
        Test("new evidence",5,6,true);
        motion.Reset();
        Test("reset",6,7);
        foreach (var other in new[] {
            slot with { Tick=36 },slot with { Focus="edit" },slot with { Document="another" },
            slot with { Stamp=new WindowTaskStamp(1,5) },slot with { Stamp=new WindowTaskStamp(2,2) },
            slot with { Scope=scope with { ProcessStart=58 } },slot with { Scope=scope with { Dpi=96 } },
            slot with { Viewport=new Rect(0,0,800,600) },slot with { Label=new Rect(-800,222,82,21) } })
        {
            Test("learn current",7,8,true);
            Test("new identity",8,9,alternate:other);
            Test("return to original",6,7);
        }
        Console.WriteLine("PASS / repeated passive changes, blink, expiry and document, focus, input and geometry boundaries");
    }
}
