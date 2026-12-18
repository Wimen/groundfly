using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal sealed partial class BrowserResultFixture
{
    // Hold geometry constant while varying a disabled parent or a second
    // paint layer. The model decisions are scripted. The app, OS and browser
    // use their normal observation, overlay and interruption paths.
    enum Scene { Single, Disabled, Overlap }
    const string Drawing = """
        <!doctype html><meta charset="utf-8"><title>Drawing</title><link rel=icon href="data:,">
        <style>canvas { position:absolute; inset:0; margin:auto; background:#2174b6; }</style>
        <canvas role="img" aria-label="Drawing" width="240" height="240"></canvas>
        """;
    const string Overlay = """
        <canvas role="img" aria-label="Overlay" width="240" height="240"
                style="background:transparent;pointer-events:none"></canvas>
        """;

    internal static int CheckHandback()
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_) =>
        {
            try { await Handback(); app.Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    async Task<ImagePoint> ShowDrawing(DesktopTarget target,Scene scene)
    {
        await Send("Page.navigate",new {url=Report});
        await Serve(Report,scene switch
        {
            Scene.Overlap=>Drawing+Overlay,
            Scene.Disabled=>Drawing.Replace("<canvas","<button disabled><canvas")+"</button>",
            _=>Drawing
        });
        await Task.Delay(1000,ct);
        return await Task.Run(()=>
        {
            var view=CollaborationView.Read(target,1,false,true,ct);
            var scope=view.Frame!.Scope!.Value;
            ChromiumAccessibility.Prepare(target,scope,ct);
            var layout=view.Layout!;
            var root=AutomationElement.FromHandle(target.Handle);
            var images=root.FindAll(TreeScope.Descendants,new PropertyCondition(
                AutomationElement.ControlTypeProperty,ControlType.Image)).Cast<AutomationElement>()
                .Where(e=>!e.Current.IsOffscreen && e.Current.Name is "Drawing" or "Overlay")
                .Select(e=>e.Current.BoundingRectangle).ToArray();
            if (images.Length!=(scene==Scene.Overlap ? 2 : 1) || images.Distinct().Count()!=1 || layout.Count!=1)
                throw new InvalidOperationException($"Unexpected Edge drawing geometry, images={images.Length}");
            var bounds=images[0];
            var center=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
            var screen=layout.Bounds;
            var point=new ImagePoint((int)Math.Round((center.X-screen.Left)*1000/(screen.Width-1)),
                (int)Math.Round((center.Y-screen.Top)*1000/(screen.Height-1)));
            var binding=BrowserCanvas.At(scope,center,ct);
            if (CollaborationView.Project(scope,layout,1,point) is not { } area || !bounds.Contains(area) ||
                !ChromiumAccessibility.RendererFor(scope,out var renderer) || renderer==0 ||
                !CanvasNode.At(center,bounds,out var owner) || owner!=renderer ||
                (scene==Scene.Single ? binding?.Renderer!=renderer : binding!=null))
                throw new InvalidOperationException($"Unexpected Edge input decision for {scene}");
            return point;
        },ct);
    }

    static async Task Handback()
    {
        if (!DayRecorder.Allowed) throw new InvalidOperationException("Requires a disposable test desktop");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(48));
        var ct=limit.Token;
        await using var edge=new IsolatedEdge(observe:true);
        var target=await Launch(edge,ct);
        using var fixture=new BrowserResultFixture(ct);
        await fixture.Start(edge);
        await Task.Delay(600,ct);
        var single=await fixture.ShowDrawing(target,Scene.Single);
        Console.WriteLine("PASS / unobstructed Edge canvas recognized without input");
        var disabled=await fixture.ShowDrawing(target,Scene.Disabled);
        Console.WriteLine("PASS / actual disabled web control did not gain canvas authority");
        var point=await fixture.ShowDrawing(target,Scene.Overlap);
        if (single!=point || single!=disabled) throw new InvalidOperationException("Canvas moved");
        Console.WriteLine("PASS / aligned overlapping drawing layers at the same coordinate withheld");
        await DesktopFollowTests.HandBackVisualClick(target,point,async ()=>
        {
            await fixture.Send("Page.navigate",new {url=Report});
            await fixture.Serve(Report,Drawing.Replace("#2174b6","#228b44"));
            await Task.Delay(950,ct);
        },ct);
        await DesktopFollowTests.PageApproval(target,ct);
    }
}

internal static partial class DesktopFollowTests
{
    internal static async Task HandBackVisualClick(DesktopTarget target,ImagePoint point,
        Func<Task> change,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=stop.Token;
        var bar=new DesktopBar(target);
        var wire=new FakeWire("desktop");
        var voice=new TaskVoice((_,_,_)=>throw new InvalidOperationException());
        const string goal="Review the drawing";
        voice.Begin(goal);
        var control=voice.Control;
        using var media=new LiveMedia(wire,new LiveCapture(wire.Audio(),_=>throw new InvalidOperationException(),
            ()=>true,()=>{},_=>{}));
        control.TrackPlanner=new(goal,control,media,"invite",()=>true);
        var reader=new TaskScreenReader(new CloudProfile("",new DashScopeOptions(
            baseUrl:"https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1")));
        int claims=0,handoffs=0,proposals=0;
        bar.DispatchStarted+=_=>Interlocked.Increment(ref claims);
        bar.CollaborationHandoff+=step=>{ if (step.Command?.Point==point) handoffs++; };
        Task<Collaboration.Report>? run=null;
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(300,ct);
            await FocusTestBar(bar);
            if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Cannot exclude the task strip");
            var click=JsonSerializer.Serialize(new { steps=new[]{new {action="click",value="蓝色方块",x=point.X,y=point.Y}} });
            var tick=LastInputTick();
            run=bar.RunCollaborationAsync(goal,(turn,image,_,_)=>
            {
                using var bitmap=SkiaSharp.SKBitmap.Decode(image) ?? throw new InvalidOperationException("Missing task frame");
                var sample=bitmap.GetPixel(bitmap.Width/2,bitmap.Height/2);
                if (++proposals==1)
                {
                    if (sample.Blue-sample.Green<30) throw new InvalidOperationException("Expected blue foreground canvas");
                    return Task.FromResult(turn.Tools.Decode(click));
                }
                if (proposals!=2 || turn.Receipt!="HandedBack" || sample.Green-sample.Blue<40)
                    throw new InvalidOperationException("No fresh image after the user took over");
                return Task.FromResult(turn.Tools.Decode("""{"steps":[{"action":"finish","value":"画面已更新"}]}"""));
            },ct,control:control,observer:reader);
            while (!run.IsCompleted && (handoffs==0 || bar.ActiveTaskCue?.FirstPaint is not >0))
                await Task.Delay(25,ct);
            if (run.IsCompleted) throw new InvalidOperationException($"Missing visible handback, reason={(await run).Reason}");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!control.CanResume || !bar.TaskResume.IsEnabled || !bar.TaskDetail.Text.Contains("继续") ||
                bar.ActiveTaskCue is not { Preview:true,IsHitTestVisible:false } cue || cue.ScreenBounds.IsEmpty ||
                !cue.Text.Contains("蓝色方块") || GetForegroundWindow()!=target.Handle || claims!=0)
                throw new InvalidOperationException("The marked handback was missing, interactive or issued an input");
            await change();
            if (proposals!=1 || !control.Paused || claims!=0 || LastInputTick()!=tick)
                throw new InvalidOperationException("A page repaint resumed a held action");
            voice.SpeechStarted(null);
            if (voice.Apply("""{"action":"resume"}""","spoken-resume")!="resumed" ||
                await run is not {Reason:Collaboration.Stop.Finished,Actions:0} || handoffs!=1 || proposals!=2 ||
                claims!=0 || LastInputTick()!=tick || GetForegroundWindow()!=target.Handle || wire.Sent.Count!=0)
                throw new InvalidOperationException("The handback replayed an old click or lost the new document");
            Console.WriteLine("PASS / WPF marked the requested point, waited through a repaint and re-read on resume without input");
        }
        finally
        {
            stop.Cancel();
            if (bar.IsVisible) bar.Close();
            if (run!=null) try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
