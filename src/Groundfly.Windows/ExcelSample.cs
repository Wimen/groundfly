using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Groundfly.Core;

namespace Groundfly.Windows;

// Only an explicit click on "联动 Excel" can create this adapter. It never
// discovers running Excel instances, opens a user path, or evaluates formulas.
internal interface IExcelSample : IDisposable
{
    Task UpdateAsync(Chart previous, Chart current, CancellationToken token);
}

internal sealed class ExcelSample : IExcelSample
{
    sealed record Update(Chart Before, Chart After, CancellationToken Token, TaskCompletionSource Completed);
    readonly BlockingCollection<Update> queue = new(1);
    readonly CancellationTokenSource stop = new();
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int disposed;

    internal static bool Installed => Type.GetTypeFromProgID("Excel.Application") != null;

    public static async Task<IExcelSample> OpenAsync(Chart initial, CancellationToken token)
    {
        var session = new ExcelSample();
        var thread = new Thread(() => session.Run(initial)) { Name = "Groundfly sample workbook", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await session.ready.Task.WaitAsync(token);
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    public Task UpdateAsync(Chart previous, Chart current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryAdd(new(previous, current, token, done))) throw new InvalidOperationException();
        return done.Task.WaitAsync(token);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
        {
            stop.Cancel();
            queue.CompleteAdding();
        }
    }

    // All Office calls and COM releases stay on one background STA. The UI
    // stays responsive to Esc, focus changes and spoken corrections.
    void Run(Chart initial)
    {
        var held = new Stack<object>();
        dynamic Keep(object value) { held.Push(value); return value; }
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            Type program = Type.GetTypeFromProgID("Excel.Application", true)!;
            dynamic app = Keep(Activator.CreateInstance(program)!);
            dynamic books = Keep((object)app.Workbooks);
            // Reject an existing, visible or nonempty application before adding anything.
            if ((bool)app.Visible || (int)books.Count != 0) throw new InvalidOperationException();
            stop.Token.ThrowIfCancellationRequested();
            var folder = Directory.CreateTempSubdirectory("Groundfly-");
            string path = Path.Combine(folder.FullName, "Groundfly.xlsx");
            dynamic book;
            try
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    ChartWorkbook.Write(file, initial);
                stop.Token.ThrowIfCancellationRequested();
                // Excel makes a new unsaved copy of this macro-free template.
                book = Keep((object)books.Add(path));
                app.Visible = true;
            }
            finally
            {
                try { File.Delete(path); folder.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            dynamic sheets = Keep((object)book.Worksheets);
            dynamic sheet = Keep((object)sheets[1]);
            dynamic objects = Keep((object)sheet.ChartObjects());
            dynamic container = Keep((object)objects.Item(1));
            dynamic plot = Keep((object)container.Chart);
            var target = new ExcelChartTarget((object)books, (object)book, (object)sheet, (object)plot);
            target.Verify(initial);
            ready.TrySetResult();
            foreach (var change in queue.GetConsumingEnumerable())
            {
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(change.Token, stop.Token);
                    target.Update(change.Before, change.After, linked.Token);
                    change.Completed.TrySetResult();
                }
                catch (Exception error)
                {
                    change.Completed.TrySetException(error);
                    break; // Never replay failed or partially committed edits.
                }
            }
        }
        catch (Exception error) { ready.TrySetException(error); }
        finally
        {
            queue.CompleteAdding();
            while (queue.TryTake(out var pending)) pending.Completed.TrySetCanceled();
            // Never save, discard changes or quit a visible application.
            foreach (var item in held)
                if (Marshal.IsComObject(item))
                {
                    try { Marshal.ReleaseComObject(item); }
                    catch (InvalidComObjectException) { }
                }
        }
    }
}
