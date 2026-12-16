using System.Diagnostics;
using Groundfly.Core;

// A manually requested comparison gets one bounded MOSS connection. No
// credentials, transcripts, screen bytes or raw service errors enter the log.
sealed class MossTrial(Action<string> log) : IDisposable
{
    static int opened;
    readonly CancellationTokenSource hard = new();
    readonly CancellationTokenSource soft = new();
    readonly Stopwatch elapsed = new();
    CancellationTokenRegistration kill;
    internal MossWire Socket { get; } = new();
    internal CancellationToken Token => soft.Token;

    internal async Task Open(bool correction = false, bool dual = false, bool repeat = false)
    {
        var key = Environment.GetEnvironmentVariable("MOSS_API_KEY");
        if (!DashScopeOptions.UsableKey(key)) throw ProviderErrors.Reject(FailureKind.Permission);
        if (Interlocked.Exchange(ref opened, 1) != 0) throw new InvalidOperationException("Only one MOSS trial per run");
        elapsed.Start();
        // Each correction adds a full model turn in the same connection.
        // Keep a separate hard stop even if session shutdown stalls.
        int limit = repeat ? 40 : correction ? 28 : dual ? 23 : 18;
        hard.CancelAfter(TimeSpan.FromSeconds(limit));
        kill = hard.Token.Register(Socket.Dispose);
        soft.CancelAfter(TimeSpan.FromSeconds(limit - 1.5));
        log($"MOSS opening socket, hard limit {limit} s");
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
