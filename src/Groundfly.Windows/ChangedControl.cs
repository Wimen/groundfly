using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace Groundfly.Windows;

// One optional, task-local UIA sample at the start of a visual wait. Never
// send a tree or interpret its labels as commands. An uncertain match leaves
// the observation to the already authorized video frame.
internal sealed class ChangedControl
{
    sealed record Sample(WeakReference<WindowFrame> Frame, LocalControl[] Rows, Dictionary<LocalControl,bool> Checks);
    Task<Sample?>? pending;
    int busy;

    // A stalled provider can outlive a timeout. Keep the slot occupied until
    // its worker actually exits, so a sequence of waits cannot grow a queue.
    async Task<T?> ProbeAsync<T>(Func<CancellationToken,T?> inspect,CancellationToken ct) where T : class
    {
        if (ct.IsCancellationRequested || Interlocked.CompareExchange(ref busy,1,0)!=0) return null;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(700);
        var token=budget.Token;
        var work=Task.Run(() =>
        {
            try { token.ThrowIfCancellationRequested(); return inspect(token); }
            catch (Exception ex) when (ex is OperationCanceledException or COMException or ElementNotAvailableException
                or ElementNotEnabledException or InvalidOperationException or Win32Exception or TimeoutException
                or UnauthorizedAccessException or NotSupportedException or ArgumentException) { Console.WriteLine("PROBE worker="+ex.GetType().Name);return null; }
            finally { Volatile.Write(ref busy,0); }
        });
        try { return await work.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    static bool Current(CollaborationView view) =>
        view.Tick is { } tick && tick==Native.LastInputTick() && !view.Target.Background &&
        Native.GetForegroundWindow()==view.Target.Handle && InputSurface.Available(view.Target.Handle) &&
        view.Frame?.IsClientCurrent(view.Target)==true && WindowCatalog.TitleStamp(view.Target)==view.Stamp.Title &&
        (view.Layout==null || view.Layout.SameAs(DesktopScreen.Current()));

    static Point Center(Rect rect) => new(rect.Left+rect.Width/2,rect.Top+rect.Height/2);

    // FromPoint must identify the same element the authorized raw tree
    // supplied. Do not walk up from an unrelated app, popup or hidden child.
    static bool Hit(ControlScope scope,LocalControl row,Point point,out bool? check)
    {
        check=null;
        if (Native.GetForegroundWindow()!=scope.Handle || !Native.WorkArea(point).Contains(row.Bounds)) return false;
        var hit=AutomationElement.FromPoint(point);
        if (hit==null || !row.Id.AsSpan().SequenceEqual(hit.GetRuntimeId())) return false;
        var info=hit.Current;
        if (info.ProcessId!=scope.Pid || info.ControlType!=row.Role || info.IsPassword ||
            info.IsOffscreen || !info.IsEnabled || info.BoundingRectangle!=row.Bounds ||
            info.Name?.Trim()!=row.Name) return false;
        if (row.Role==ControlType.Button) return true;
        if (row.Role!=ControlType.CheckBox || !hit.TryGetCurrentPattern(TogglePattern.Pattern,out var pattern) ||
            pattern is not TogglePattern toggle) return false;
        check=toggle.Current.ToggleState switch { ToggleState.On => true, ToggleState.Off => false, _ => null };
        return check.HasValue;
    }

    internal Task RememberAsync(CollaborationView view,CancellationToken ct)
    {
        var task=ProbeAsync<Sample>(token =>
        {
            if (view.Frame is not { Scope:{ } scope } frame || !Current(view)) return null;
            var table=ControlReader.Read(view.Target,true,token);
            if (table.Scope!=scope || !Current(view)) return null;
            var rows=table.ObservationRows(); Console.WriteLine($"PROBE baseline complete={table.Complete} rows={rows.Length}");
            if (rows.Length==0) return null;
            var checks=new Dictionary<LocalControl,bool>();
            foreach (var row in rows.Where(r => r.Role==ControlType.CheckBox).Take(12))
            {
                token.ThrowIfCancellationRequested();
                if (Hit(scope,row,Center(row.Bounds),out var state) && state.HasValue) checks[row]=state.Value;
            }
            return Current(view) ? new(new(frame),rows,checks) : null;
        },ct);
        Interlocked.Exchange(ref pending,task);
        return task;
    }

    internal static Rect Difference(WindowFrame before,WindowFrame after)
    {
        if (before.Scope is not { } scope || !before.SameSource(after)) return Rect.Empty;
        var client=scope.Client;
        double x=client.Width/after.Preview.PixelWidth,y=client.Height/after.Preview.PixelHeight;
        double dpi=scope.Dpi/96d;
        if (!CollaborationView.TryDifference(before.Preview,after.Preview,
            (int)(640*dpi/x),(int)(180*dpi/y),out var area) ||
            area.Width<=4 && area.Height<=66) return Rect.Empty;
        return new(client.Left+area.X*x,client.Top+area.Y*y,area.Width*x,area.Height*y);
    }

    internal static LocalControl? Unique(LocalControl[] rows,Rect change)
    {
        if (change.IsEmpty) return null;
        var hits=rows.Where(r => r.Bounds.IntersectsWith(change)).Take(2).ToArray();
        return hits is [var row] && row.Bounds.Contains(change) ? row : null;
    }

    internal static string? Detail(LocalControl old,bool? prior,LocalControl row,bool? current)
    {
        if (old.Parent!=row.Parent || old.Role!=row.Role || old.Bounds!=row.Bounds ||
            !old.Id.AsSpan().SequenceEqual(row.Id)) return null;
        if (row.Role==ControlType.Button) return old.Name!=row.Name ? $"按钮「{row.Name}」" : null;
        if (row.Role!=ControlType.CheckBox || prior==null || current==null || prior==current && old.Name==row.Name)
            return null;
        return $"复选框「{row.Name}」"+(current.Value ? "已勾选" : "未勾选");
    }

    internal async Task<string?> ReadAsync(CollaborationView? before,CollaborationView after,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var task=Interlocked.Exchange(ref pending,null); Console.WriteLine($"PROBE read status={task?.Status} valid={task?.IsCompletedSuccessfully==true && task.Result!=null}");
        if (task?.IsCompletedSuccessfully!=true || task.Result is not { } sample ||
            !sample.Frame.TryGetTarget(out var first) || before==null || !ReferenceEquals(first,before.Frame) ||
            before.Target!=after.Target || before.Stamp!=after.Stamp || after.Frame is not { Scope:{ } scope } frame ||
            (before.Layout==null ? after.Layout!=null : !before.Layout.SameAs(after.Layout))) return null;
        var result=await ProbeAsync<string>(token =>
        {
            Console.WriteLine($"PROBE current={Current(after)}"); if (!Current(after)) return null;
            var area=Difference(first,frame);
            Console.WriteLine($"PROBE overlap={Unique(sample.Rows,area)!=null}"); if (Unique(sample.Rows,area) is not { } old) return null;
            var table=ControlReader.Read(after.Target,true,token);
            Console.WriteLine($"PROBE fresh_hits={Unique(table.ObservationRows(),area)!=null}"); if (table.Scope!=scope || Unique(table.ObservationRows(),area) is not { } row ||
                !Hit(scope,row,Center(area),out var current) || !Current(after)) return null;
            Console.WriteLine($"PROBE matched={old.Id.SequenceEqual(row.Id)} bounds={old.Bounds==row.Bounds} name={old.Name!=row.Name}"); return Detail(old,sample.Checks.TryGetValue(old,out var state) ? state : null,row,current);
        },ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result;
    }
}
