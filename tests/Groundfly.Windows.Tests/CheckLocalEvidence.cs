using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using Groundfly.Windows;

internal sealed partial class RtcAcceptance
{
    internal static int LocalChanged()
    {
        if(Env("DASHSCOPE_API_KEY")!=null || Env("DASHSCOPE_BASE_URL")!=null) return 2;
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try
            {
                ChangedControlTests.Run();
                using var child=StartFixture("control");
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var ct=stop.Token;
                var target=new DesktopTarget(nint.Parse(await child.StandardOutput.ReadLineAsync(ct) ?? "0"));
                Require(child.Id==target.Pid && !target.Desktop && target.Visible);
                var scope=ControlScope.Read(target);
                var bar=new DesktopBar(target,dispatch:new DesktopDispatch());
                bar.PrepareVoiceEntry();
                bar.Show();
                bar.Activate();
                var hwnd=new WindowInteropHelper(bar).Handle;
                await Task.Delay(350,ct);
                var doc=new Document(child,target,scope,hwnd);
                await doc.ValidateBlank(ct);
                doc.StartTask();
                Require(Native.SetForegroundWindow(target.Handle));
                await Task.Delay(400,ct);
                var probe=new ChangedControl();
                Task<CollaborationView> Read()=>Task.Run(()=>CollaborationView.Read(target,0,true,false,ct),ct);
                var before=await Read();
                await probe.RememberAsync(before,ct);
                await Task.Delay(1100,ct);
                Console.WriteLine($"PROBE visible={target.Visible} foreground={Native.GetForegroundWindow()==target.Handle} bar={bar.IsVisible} current={doc.Current()} alive={!child.HasExited}");
                await child.StandardInput.WriteLineAsync("publish");
                var code=await child.StandardOutput.ReadLineAsync(ct) ?? "";
                Require(code.Length==6);
                if (Native.GetForegroundWindow()!=target.Handle) Native.SetForegroundWindow(target.Handle);
                await Task.Delay(450,ct);
                var now=await Read();
                var detail=await probe.ReadAsync(before,now,ct);
                Console.WriteLine($"PROBE same_stamp={before.Stamp==now.Stamp} match={detail?.Contains(code)==true}");
                await Task.Run(()=>{
                    var tree=ControlReader.Read(target,true,ct);
                    var area=ChangedControl.Difference(before.Frame!,now.Frame!);
                    Console.WriteLine($"PROBE complete={tree.Complete} rows={tree.ObservationRows().Length} empty={area.IsEmpty}");
                    if(area.IsEmpty) return;
                    var hit=AutomationElement.FromPoint(new Point(area.Left+area.Width/2,area.Top+area.Height/2));
                    var row=ChangedControl.Unique(tree.ObservationRows(),area);
                    for(int i=0;i<=4 && hit!=null;i++)
                    {
                        Console.WriteLine($"PROBE parent={i} process={hit.Current.ProcessId==target.Pid} button={hit.Current.ControlType==ControlType.Button} text={hit.Current.ControlType==ControlType.Text} contains_label={hit.Current.Name?.Contains(code)==true} row={row!=null && hit.GetRuntimeId().SequenceEqual(row.Id)} inside={row!=null && row.Bounds.Contains(hit.Current.BoundingRectangle)}");
                        if(hit.Current.ProcessId!=target.Pid || hit.Current.ControlType==ControlType.Window)break;
                        hit=TreeWalker.RawViewWalker.GetParent(hit);
                    }
                });
                child.StandardInput.Close();
                await child.WaitForExitAsync(ct);
                if(bar.IsVisible) bar.Close();
                app.Shutdown(detail?.Contains(code)==true ? 0 : 1);
            } catch(Exception ex){Console.WriteLine("PROBE failed "+ex.GetType().Name+" "+ex.StackTrace);app.Shutdown(1);}
        };
        return app.Run();
    }
}
