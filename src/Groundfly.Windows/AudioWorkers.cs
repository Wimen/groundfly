namespace Groundfly.Windows;

// WaveInEvent holds a pool worker while the microphone is open. Slow UIA,
// capture or codec calls should not have to finish before a 40 ms audio
// continuation can run. This is a demand-driven minimum for this process,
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
