using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal sealed partial class BrowserResultFixture
{
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);
    [DllImport("oleacc.dll")] static extern int WindowFromAccessibleObject(
        [MarshalAs(UnmanagedType.Interface)] Accessibility.IAccessible accessible,out nint hwnd);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromPoint(WindowNavigation.Point point,
        [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible? accessible,
        [MarshalAs(UnmanagedType.Struct)] out object? child);
    static string Describe(ControlScope scope,nint h,nint renderer,nint point)
    {
        var owned=GetWindowThreadProcessId(h,out var pid)!=0 && pid==scope.Pid;
        var ok=GetWindowRect(h,out var r);
        return $"id={h} root={GetAncestor(h,2)==scope.Handle} owner={owned} nativeHit={h==point} "+
            $"renderer={h==renderer} visible={IsWindowVisible(h)} enabled={InputSurface.Available(h)} "+
            $"bounds={ok},{r.Left},{r.Top},{r.Right},{r.Bottom}";
    }
    // The two pages differ by one paint layer. Both use a real Edge renderer
    // on a hosted desktop. Only the decoded model decisions are scripted.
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

    async Task<ImagePoint> ShowDrawing(DesktopTarget target,bool stacked)
    {
        await Send("Page.navigate",new {url=Report});
        await Serve(Report,stacked ? Drawing+Overlay : Drawing);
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
            if (images.Length!=(stacked ? 2 : 1) || images.Distinct().Count()!=1 || layout.Count!=1)
                throw new InvalidOperationException($"Unexpected Edge drawing geometry, images={images.Length}");
            var bounds=images[0];
            var center=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
            var screen=layout.Bounds;
            var point=new ImagePoint((int)Math.Round((center.X-screen.Left)*1000/(screen.Width-1)),
                (int)Math.Round((center.Y-screen.Top)*1000/(screen.Height-1)));
            var projected=CollaborationView.Project(scope,layout,1,point);
            var tag=CanvasNode.At(center,bounds);
            var canvas=BrowserCanvas.At(scope,center,ct);
            var rendererKnown=ChromiumAccessibility.RendererFor(scope,out var renderer);
            var nativePoint=WindowFromPoint(new(){X=(int)center.X,Y=(int)center.Y});
            if(AccessibleObjectFromPoint(new(){X=(int)center.X,Y=(int)center.Y},out var accessible,out var child)==0 &&
                accessible!=null && child is 0)
            {
                for(int n=0;n<6 && accessible!=null;n++)
                {
                    var ok=WindowFromAccessibleObject(accessible,out var own)==0;
                    nint ia=CanvasNode.Owner(accessible);
                    Console.WriteLine($"FIXTURE IA2 owner level={n} same={ia==renderer} root={ia==scope.Handle} valid={ia!=0}");
                    Console.WriteLine($"FIXTURE MSAA level={n} hwnd={ok} "+Describe(scope,own,renderer,nativePoint));
                    accessible=accessible.accParent as Accessibility.IAccessible;
                }
            }
            Console.WriteLine("FIXTURE renderer "+Describe(scope,renderer,renderer,nativePoint));
            Console.WriteLine("FIXTURE hit "+Describe(scope,nativePoint,renderer,nativePoint));
            Console.WriteLine($"FIXTURE rendererKnown={rendererKnown} found={renderer!=0} usable={InputSurface.Available(renderer)} "+
                $"current={GetForegroundWindow()==target.Handle} owner={InputSurface.Available(target.Handle)}");
            bool good=projected is { } area && bounds.Contains(area) && tag;
            if(good && renderer!=0)
            {
                var w=TreeWalker.RawViewWalker;
                var renderRoot=AutomationElement.FromHandle(renderer);
                var condition=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document);
                var found=renderRoot.FindAll(TreeScope.Descendants,condition).Cast<AutomationElement>().ToArray();
                var desktop=AutomationElement.FromHandle(scope.Handle);
                var docs=desktop.FindAll(TreeScope.Descendants,condition).Cast<AutomationElement>().ToArray();
                var hit=AutomationElement.FromPoint(center);
                for(int i=0;hit!=null && hit.Current.ControlType!=ControlType.Document && i<18;i++)hit=w.GetParent(hit);
                Console.WriteLine($"FIXTURE accessible-renderer enabled={renderRoot.Current.IsEnabled} doc={found.Length} root-docs={docs.Length} "+
                    $"same={renderRoot.Current.NativeWindowHandle==renderer} ready={canvas!=null}");
                foreach(var doc in found.Concat(docs).Take(4))
                {
                    var parent=w.GetParent(doc);
                    var owner=parent.Current.NativeWindowHandle;
                    var url=doc.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string link && link==Report;
                    var same=hit!=null && Automation.Compare(doc,hit);
                    var isChild=Automation.Compare(parent,renderRoot);
                    var sameGraphic=doc.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,
                        ControlType.Image)).Cast<AutomationElement>().Any(el=>Automation.Compare(el,AutomationElement.FromPoint(center)));
                    Console.WriteLine($"FIXTURE found-doc same={same} url={url} child={isChild} owner={owner==renderer} graphic={sameGraphic} "+
                        $"enabled={doc.Current.IsEnabled} parentEnabled={parent.Current.IsEnabled}");
                }
            }
            if (!good || (canvas!=null)==stacked)
            {
                Console.WriteLine($"FIXTURE stacked={stacked} tag={tag} point={point} area={projected} center={center} " +
                    $"fits={BrowserCanvas.Fits(scope,bounds,center)} bounds={bounds} ready={canvas!=null}");
                var walker=TreeWalker.RawViewWalker;
                var at=AutomationElement.FromPoint(center);
                for(int i=0;i<12 && at!=null && !Automation.Compare(at,root);i++,at=walker.GetParent(at))
                {
                    var p=at.Current;
                    if(p.NativeWindowHandle!=0)
                        Console.WriteLine($"FIXTURE ancestor-native={i} "+Describe(scope,p.NativeWindowHandle,renderer,nativePoint));
                    var siblings=new[]{walker.GetPreviousSibling(at),walker.GetNextSibling(at)};
                    Console.WriteLine($"FIXTURE ancestor={i} type={p.ControlType.ProgrammaticName} process={p.ProcessId==scope.Pid} " +
                        $"native={p.NativeWindowHandle!=0} renderer={renderer!=0 && p.NativeWindowHandle==renderer} class={p.ClassName} " +
                        $"visible={!p.IsOffscreen} enabled={p.IsEnabled} bounds={p.BoundingRectangle} " +
                        $"previous={siblings[0]?.Current.ControlType.ProgrammaticName} next={siblings[1]?.Current.ControlType.ProgrammaticName}");
                }
                if(!stacked)
                {
                    for(int n=0;n<5 && canvas==null;n++)
                    {
                        if(ct.WaitHandle.WaitOne(700))ct.ThrowIfCancellationRequested();
                        canvas=BrowserCanvas.At(scope,center,ct);
                        Console.WriteLine($"FIXTURE extra-sample={n} ready={canvas!=null} renderer-available={InputSurface.Available(renderer)}");
                    }
                }
                if(!good || canvas!=null && stacked)
                    throw new InvalidOperationException($"Unexpected browser binding for stacked={stacked}");
            }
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
        var single=await fixture.ShowDrawing(target,false);
        Console.WriteLine("OBS / single Edge canvas inspected");
        var point=await fixture.ShowDrawing(target,true);
        if (single!=point) throw new InvalidOperationException("Canvas moved");
        Console.WriteLine("PASS / aligned overlapping drawing layers at the same coordinate withheld");
        await DesktopFollowTests.HandBackVisualClick(target,point,async ()=>
        {
            await fixture.Send("Page.navigate",new {url=Report});
            await fixture.Serve(Report,Drawing.Replace("#2174b6","#228b44"));
            await Task.Delay(950,ct);
        },ct);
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
            byte[]? first=null;
            var click=JsonSerializer.Serialize(new { steps=new[]{new {action="click",value="蓝色方块",x=point.X,y=point.Y}} });
            var tick=LastInputTick();
            run=bar.RunCollaborationAsync(goal,(turn,image,_,_)=>
            {
                if (++proposals==1)
                {
                    first=image.ToArray();
                    return Task.FromResult(turn.Tools.Decode(click));
                }
                if (proposals!=2 || turn.Receipt!="HandedBack" || first==null || first.AsSpan().SequenceEqual(image))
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
