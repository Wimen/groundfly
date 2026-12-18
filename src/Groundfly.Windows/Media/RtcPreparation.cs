using System.Runtime.InteropServices;

namespace Groundfly.Windows;

// One never-used private runtime environment at most. No settings, connection, peer
// commands, permissions or device handles are passed into the reservation.
// Claim transfers ownership once. Nothing can return a used browser here.
internal sealed class RtcPreparation(int lifetimeMs = 18_000)
{
    readonly Lock gate = new();
    RtcHost? waiting;
    Timer? expiry;
    long until;
    bool stopped;
    Task cleanup = Task.CompletedTask;

    // WebView2 inherits the parent environment. Check for the presence
    // of credential overrides without reading their values.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetEnvironmentVariable(string name, nint buffer, uint size);

    internal Task<bool> Prepare(bool playback)
    {
        lock (gate)
        {
            if (stopped || !cleanup.IsCompleted || GetEnvironmentVariable("DASHSCOPE_API_KEY",0,0)!=0 ||
                GetEnvironmentVariable("MOSS_API_KEY",0,0)!=0) return Task.FromResult(false);
            if (waiting != null)
            {
                if (waiting.Matches(playback) && Environment.TickCount64 < until) return waiting.Prepared;
                Release();
                return Task.FromResult(false);
            }
            try
            {
                var host = waiting = RtcHost.StartLocal(playback);
                until = Environment.TickCount64 + lifetimeMs;
                expiry = new Timer(_ =>
                {
                    lock (gate) if (waiting == host) Release();
                }, null, lifetimeMs, Timeout.Infinite);
                return host.Prepared;
            }
            catch (Exception) { Release(); return Task.FromResult(false); }
        }
    }

    internal Task<RtcHost> TakeAsync(bool playback, CancellationToken ct)
    {
        lock (gate)
        {
            if (stopped) throw new OperationCanceledException();
            if (ct.IsCancellationRequested) { Release(); return Task.FromCanceled<RtcHost>(ct); }
            if (waiting is { } host && Environment.TickCount64 < until && host.Matches(playback))
            {
                Clear();
                return host.WaitReadyAsync(ct);
            }
            Release();
        }
        return RtcHost.CreateAsync(ct,playback);
    }

    void Clear()
    {
        waiting = null;
        expiry?.Dispose();
        expiry = null;
    }

    void Release()
    {
        if (waiting != null) cleanup = waiting.StopLocalAsync();
        Clear();
    }

    internal Task StopAsync(bool closing = false)
    {
        lock (gate)
        {
            stopped |= closing;
            Release();
            return cleanup;
        }
    }
}
