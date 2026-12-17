using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

internal static class WindowTaskChecks
{
    static void Require(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException("Window task check failed: " + scenario);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex.GetType().Name == "LocalMiss") { return; }
        throw new InvalidOperationException("Unsafe step accepted");
    }

    // These checks create only synthetic images and unshown WPF elements.
    // No shared desktop, microphone, global input or network is required.
    internal static void Run(Window owner)
    {
        var outer = new Rect(-950,10,870,630);
        var client = new Rect(-940,30,850,600);
        var scope = new ControlScope(42,21,999,true,outer,client,144);
        var pixels = BitmapSource.Create(34,24,96,96,PixelFormats.Gray8,null,new byte[34*24],34);
        var image = new WindowFrame([1,2,3], pixels,outer) { Scope=scope };
        var desktop = new WindowFrame([1,2,3], pixels,new Rect(0,0,1280,720))
            { Screen=new(new Rect(0,0,1280,720),(1,new Rect(0,0,1280,720))) };
        var edit = new DesktopMatch(new(DesktopAction.Fill,"hello","Name"),outer,new Rect(-720,150,200,40),
            [1,2],Mechanism.Fill) { Scope=scope };
        var click = edit with { Command=new(DesktopAction.Click,"Choice"),Id=[1,3],Method=Mechanism.Select };
        var stamp = new WindowTaskStamp(42,100);
        var guard = new DesktopBar.WindowStepGuard(image,[edit],stamp);
        Require(guard.Bind(click).TaskStamp == stamp, "capture revision and window identity survive lookup");
        guard.CheckApproval(image with { Jpeg=[1,2,3] });
        Reject(() => guard.CheckApproval(image with { Jpeg=[1,2,4] }));
        Reject(() => guard.CheckApproval(desktop));
        Reject(() => guard.Bind(click with { Id=[] }));
        Reject(() => guard.Bind(click with { Id=[1,2] }));
        Reject(() => guard.Bind(click with { Bounds=new Rect(-900,12,30,12) }));
        Reject(() => guard.Bind(click with { Method=Mechanism.Navigate }));
        Reject(() => guard.Bind(click with { Method=Mechanism.Switch,
            Command=new DesktopCommand(DesktopAction.OpenApp,"notepad") }));
        Reject(() => guard.Bind(click with { Method=Mechanism.BoardMove }));
        Reject(() => new DesktopBar.WindowStepGuard(image,[edit with { SearchInput=true }],stamp).Bind(click));
        Reject(() => new DesktopBar.WindowStepGuard(desktop,[],stamp).Bind(click));
        foreach (var stale in new[] { scope with { ProcessStart=1000 }, scope with { Dpi=96 },
            scope with { Handle=41 }, scope with { Client=outer }, scope with { Desktop=false } })
        {
            Reject(() => guard.CheckApproval(image with { Scope=stale }));
            Reject(() => guard.Bind(click with { Scope=stale }));
        }
        Console.WriteLine("PASS / task rejects stale windows, changed pixels, old rows, repeated controls and key fallbacks");

        ShareDialog Review(WindowFrame frame, bool moss, ShareMode mode = ShareMode.Steps) =>
            new(owner, frame, "Test", mode, true, moss);
        foreach (var invalid in new[] { (desktop,false), (image,true) })
        {
            bool refused = false;
            try { Review(invalid.Item1, invalid.Item2); }
            catch (InvalidOperationException) { refused = true; }
            Require(refused, "window task requires a Qwen client-only preview");
        }
        var dialog = Review(image,false);
        Require(!dialog.Approve.IsEnabled && !dialog.Approve.IsDefault && dialog.Approve.Content is "开始分步" &&
            dialog.ModeChoice == Permission.Ask && dialog.Mode.Visibility == Visibility.Collapsed &&
            dialog.More.Visibility == Visibility.Collapsed && !dialog.DecisionOptIn.IsEnabled &&
            dialog.LiveOptions.Visibility == Visibility.Collapsed && dialog.Snapshot.Source == pixels &&
            dialog.Scope.Text.Contains("麦克风关闭") && dialog.Summary.Text.Contains($"{WindowTask.MaxImages} 张") &&
            dialog.Summary.Text.Contains($"{WindowTask.Seconds} 秒") && dialog.Summary.Text.Contains("同一会话") &&
            dialog.Summary.Text.Contains("等待确认") && dialog.Recipients.Text.Contains("百炼") &&
            dialog.Explanation.Text.Contains($"{WindowTask.MaxSteps} 步"), "bounded manual window consent");
        dialog.Close();
        var single = Review(desktop,false,ShareMode.Text);
        Require(single.Approve.Content is "发送" && single.ScopeNote.Text.Contains("一张截图") &&
            single.Mode.Visibility == Visibility.Visible && single.More.Visibility == Visibility.Visible,
            "one-shot consent remains independent");
        single.Close();
        Console.WriteLine("PASS / Qwen task grant is distinct from desktop voice and ordinary single-image consent");

        var bar = new DesktopBar(DesktopTarget.ForDesktop(0));
        try
        {
            void Layout(int available)
            {
                bar.FitWidth(available);
                var view = bar.Backing;
                view.Measure(new Size(available,1000));
                view.Arrange(new Rect(view.DesiredSize));
                view.UpdateLayout();
            }
            Layout(500);
            Require(bar.Steps.Visibility == Visibility.Collapsed, "no task without text");
            bar.Command.Text = "test";
            Layout(500);
            Require(bar.Steps.Visibility == Visibility.Visible &&
                bar.Steps.TranslatePoint(new Point(bar.Steps.ActualWidth,0),bar.EntryAction).X <=
                bar.Voice.TranslatePoint(new Point(),bar.EntryAction).X, "separate task and send targets");
            Layout(340);
            Require(bar.Steps.Visibility == Visibility.Collapsed, "compact layout reserves Send");
            bar.Command.IsReadOnly = true;
            Layout(500);
            Require(bar.Steps.Visibility == Visibility.Collapsed, "cannot start another task during a share");
        }
        finally { bar.Close(); }
        Console.WriteLine("PASS / empty, wide, compact and sharing layouts");
    }
}
