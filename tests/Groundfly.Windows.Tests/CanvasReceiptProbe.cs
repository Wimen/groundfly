using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Native input only on a temporary, network-isolated drawing surface in a
// disposable hosted Edge session. The public website probe remains read-only.
internal static class CanvasReceiptProbe
{
    const string Origin="https://groundfly-visual.invalid/";
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(nint hwnd,out uint value);

    static void Check(bool ok,string text)
    {
        if (!ok) throw new InvalidOperationException(text);
    }

    static bool Runner() => Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
        Environment.GetEnvironmentVariable("RUNNER_OS")=="Windows" &&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW")=="Windows validation" &&
        Environment.GetEnvironmentVariable("GROUNDFLY_OFFLINE_CANVAS")=="1";

    static bool Owned(DesktopTarget target,int pid,string mode)
    {
        if (GetForegroundWindow()!=target.Handle || target.Pid!=pid || !BrowserWindow.IsBrowser(target,true)) return false;
        var root=AutomationElement.FromHandle(target.Handle);
        var docs=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
        return docs.Count==1 && docs[0].GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string url &&
            url==Origin+mode && GetForegroundWindow()==target.Handle;
    }

    internal static int Run(int pid,string mode,bool foreign=false)
    {
        if (!Runner() || mode is not ("edit" or "hover")) return 2;
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_) =>
        {
            int result=1;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                using var source=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                if (foreign)
                {
                    var layer=ShowPanel(true);
                    Console.WriteLine("Foreign overlay ready");
                    await Task.Run(()=>Console.ReadLine(),source.Token).WaitAsync(source.Token);
                    layer.Close();
                }
                else await Exercise(pid,mode,source.Token);
                result=0;
            }
            catch (Exception ex) { Console.WriteLine($"Test failure {ex.GetType().Name}: {ex.Message} at {ex.TargetSite?.Name}"); }
            app.Shutdown(result);
        };
        return app.Run();
    }

    static Window ShowPanel(bool passThrough)
    {
        var window=new Window { WindowStyle=WindowStyle.None,AllowsTransparency=true,Topmost=true,
            ShowActivated=false,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,IsHitTestVisible=!passThrough,
            Width=60,Height=60,Background=Brushes.AliceBlue };
        var h=new WindowInteropHelper(window).EnsureHandle();
        SetStyle(h,-20,GetStyle(h,-20) | (passThrough ? 0x08000020 : 0x08000000));
        Check(DesktopScreen.Exclude(window),"test display affinity");
        window.Show();
        Check(SetWindowPos(h,-1,125,200,60,60,0x0010),"test placement");
        return window;
    }

    static async Task Exercise(int pid,string mode,CancellationToken ct)
    {
        var hwnd=GetForegroundWindow();
        Check(GetWindowThreadProcessId(hwnd,out int actual)!=0 && actual==pid,"isolated Edge unavailable");
        var target=DesktopTarget.ForDesktop(hwnd);
        var dispatch=new DesktopDispatch();
        var screen=DesktopScreen.Current();
        Check(screen is { Count:1 } && screen.Bounds==new Rect(0,0,1024,768) ||
            screen is { Count:1 } && screen.Bounds==new Rect(0,0,1024,720),"unexpected synthetic desktop");
        int x=296,y=330;
        var point=new ImagePoint((int)Math.Round(x*1000d/(screen!.Bounds.Width-1)),
            (int)Math.Round(y*1000d/(screen.Bounds.Height-1)));
        var command=new DesktopCommand(DesktopAction.Click,"test point",Point:point);
        Task<CollaborationView> Read() => Task.Run(()=>CollaborationView.Read(target,dispatch.ScreenRevision,true,true,ct),ct);
        var before=await Read();
        Task<VisualClick?> Bind() => Task.Run(()=>VisualClick.Bind(before,command,ct),ct);
        Check(await Task.Run(()=>Owned(target,pid,mode),ct),"not an isolated document");
        var normal=await Bind() ?? throw new InvalidOperationException("initial binding failed");
        Console.WriteLine($"Initial site-free binding={normal.Surface}, area={normal.Area}");
        Check(normal.Surface.Contains(new Rect(125,200,60,60)) && normal.Surface.Contains(new Rect(x-60,y-60,120,120)),
            "probe coordinates mismatch");
        var panel=ShowPanel(false);
        await Task.Delay(120,ct);
        Check(await Bind()==null,"interactive same-process panel was accepted");
        panel.Close();
        await Task.Delay(120,ct);
        var si=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardInput=true,ArgumentList={ "--canvas-foreign" } };
        using (var child=Process.Start(si)!)
        {
            try
            {
                string? ready=await child.StandardOutput.ReadLineAsync(ct);
                Check(ready=="Foreign overlay ready","foreign test fixture: "+ready);
                await Task.Delay(120,ct);
                Check(await Bind()==null,"foreign click-through overlay was accepted");
            }
            finally { await child.StandardInput.WriteLineAsync(""); await child.WaitForExitAsync(ct); }
        }
        Console.WriteLine("PASS / interactive own panel and foreign transparent layer both rejected");
        var bar=new DesktopBar(target);
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        typeof(DesktopBar).GetField("desktopFrame",flags)!.SetValue(bar,before.Frame);
        Window Draw(FrameworkElement layer)
        {
            var overlay=(Window)typeof(DesktopBar).GetMethod("OpenOverlay",flags)!.Invoke(bar,
                [before.Frame!.Bounds,layer,layer])!;
            var handle=new WindowInteropHelper(overlay).Handle;
            Console.WriteLine($"WPF {layer.GetType().Name} style={GetStyle(handle,-20):X} affinityOk={GetWindowDisplayAffinity(handle,out var affinity)} affinity={affinity:X}");
            return overlay;
        }
        var note=Draw(new AnchoredNotes(before.Frame!,AnnotationScene.Note("Click preview")));
        var marker=Draw(new DesktopMarker(MarkerShape.Box,before.Guide(command)!));
        await Task.Delay(150,ct);
        var preview=await Bind();
        Check(preview!=null,"failed through preview and note");
        marker.Close();
        await Task.Delay(100,ct);
        var binding=await Bind() ?? throw new InvalidOperationException("failed through note");
        Console.WriteLine("PASS / active WPF note and marker permitted");
        var fresh=await Read();
        Check(before.Equivalent(fresh) && before.Tick==fresh.Tick && await Task.Run(()=>Owned(target,pid,mode),ct),
            "surface before native dispatch changed");
        var evidence=new DesktopDispatch.PreviewInput(before.Tick!.Value,LastInputTick);
        var receipt=await dispatch.RunAsync(binding.Send,ct,expectedRevision:before.Stamp.Revision,previewInput:evidence);
        Console.WriteLine($"Receipt={receipt.Outcome} delivered={receipt.CanReview} changedTick={receipt.GestureTick!=before.Tick}");
        Check(receipt is { Outcome: Outcome.Unverified,CanReview:true,GestureTick:not null },"missing delivery");
        var tick=receipt.GestureTick!.Value;
        await Task.Delay(210,ct);
        var first=await Read();
        await Task.Delay(160,ct);
        var second=await Read();
        bool Seen(CollaborationView a,CollaborationView b,uint t) => VisualChange.Observed(before,a,b,binding.Surface,binding.Area,t);
        bool seen=Seen(first,second,tick);
        bool changed=VisualChange.Changed(before.Frame!.Preview,first.Frame!.Preview,second.Frame!.Preview,
            before.Frame.Scope!.Value.Client,binding.Surface,binding.Area);
        WindowNavigation.GetCursorPos(out var location);
        Console.WriteLine($"Actual {mode} stable={seen} local={changed} ticks={first.Tick==tick},{second.Tick==tick} " +
            $"revisions={before.Stamp.Revision},{first.Stamp.Revision},{second.Stamp.Revision} cursor={location.X},{location.Y}");
        Check(seen==(mode=="edit") && seen==changed,"unexpected physical result");
        Check(!Seen(first,second,unchecked(tick+1)) && !Seen(first,first,tick) &&
            !Seen(first,second with { Tick=unchecked(tick+1) },tick) &&
            !Seen(first,second with { Stamp=second.Stamp with { Title=null } },tick),"stale evidence accepted");
        note.Close();
        bar.Close();
        Console.WriteLine("PASS / native dispatch is distinct from a stable image change");
    }
}
