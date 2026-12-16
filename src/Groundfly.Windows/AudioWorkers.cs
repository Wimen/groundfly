namespace Groundfly.Windows;

// The WinMM callback has a dedicated thread. Slow UIA, capture or codec
// calls should not have to finish before a 40 ms sample can be processed
// or sent. This is a demand-driven minimum for this process,
// not a CPU reservation or a change to the number of I/O threads.
internal static class AudioWorkers
{
    internal const int Minimum = 6;

    internal static void Prepare()
    {
        ThreadPool.GetMinThreads(out var workers,out var io);
        if (workers >= Minimum) return;
        ThreadPool.GetMaxThreads(out var limit,out _);
        if (limit >= Minimum) ThreadPool.SetMinThreads(Minimum,io);
    }
}
