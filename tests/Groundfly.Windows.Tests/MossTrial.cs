using System.Diagnostics;
using Groundfly.Core;

// A manually requested comparison gets one bounded MOSS connection. No
// credentials, transcripts, screen bytes or raw service errors enter the log.
sealed class MossTrial(Action<string> log) : IDisposable
{
    readonly CancellationTokenSource hard = new();
    readonly CancellationTokenSource soft = new();
    readonly Stopwatch elapsed = new();
    CancellationTokenRegistration kill;
    internal MossWire Socket { get; } = new();
    internal CancellationToken Token => soft.Token;

    internal async Task Open()
    {
        var key = Environment.GetEnvironmentVariable("MOSS_API_KEY");
        if (elapsed.IsRunning || !DashScopeOptions.UsableKey(key))
            throw new InvalidOperationException("MOSS configuration unavailable");
        elapsed.Start();
        hard.CancelAfter(TimeSpan.FromSeconds(18));
        kill = hard.Token.Register(Socket.Dispose);
        soft.CancelAfter(TimeSpan.FromSeconds(16.5));
        log("MOSS opening socket");
        await Socket.ConnectAsync(key!,Token);
        log("MOSS transport connected");
    }

    internal static string Category(Exception e) =>
        e.Data[nameof(FailureKind)] is FailureKind kind ? kind.ToString() :
        e is OperationCanceledException ? "Timeout" : e.GetType().Name;

    public void Dispose()
    {
        Socket.Dispose();
        elapsed.Stop();
        kill.Dispose();
        soft.Dispose();
        hard.Dispose();
        log($"MOSS socket duration {elapsed.ElapsedMilliseconds} ms, audio bytes received {Socket.AudioReceived}");
    }
}
