using Groundfly.Core;

namespace Groundfly.Windows;

// One explicitly selected service owns the socket and its credential for the
// entire request. A failed connection never falls back to the other provider.
internal sealed class ProviderSession : IDisposable
{
    readonly CloudProfile profile;
    internal IRealtimeWire Wire { get; }

    internal ProviderSession(CloudProfile profile)
    {
        if (profile.ConflictingKeys) throw new InvalidOperationException("Provider credentials must be distinct");
        this.profile = profile;
        Wire = profile.IsMoss ? new MossWire() : new DashScopeWire();
    }

    internal Task ConnectAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Wire switch
        {
            MossWire moss when profile.MossKey is { } key => moss.ConnectAsync(key, ct),
            DashScopeWire qwen when profile.DashScopeKey is { } key => qwen.ConnectAsync(key, ct, profile.Options),
            _ => throw new InvalidOperationException("Missing provider credential")
        };
    }

    internal Task<DesktopPlan?> PlanTextAsync(string text, byte[] jpeg, CancellationToken ct, bool guideOnly = false,
        bool allowCollaboration = false, Action? check = null) =>
        Wire is IMossWire moss
            ? new MossTurn(moss).PlanTextAsync(text, jpeg, ct, guideOnly)
            : new QwenTurn(Wire).PlanTextAsync(text, jpeg, ct, guideOnly, allowCollaboration, check);

    internal QwenWindowSession StartWindowTask(CancellationToken ct) =>
        Wire is DashScopeWire ? new QwenWindowSession(Wire, ConnectAsync, ct)
            : throw new InvalidOperationException("Window tasks require Qwen");

    internal Task<DesktopPlan?> ListenPlanAsync(IAsyncEnumerable<byte[]> audio, byte[] jpeg, Action<string> status,
        CancellationToken ct, bool guideOnly = false) =>
        Wire is IMossWire moss
            ? new MossTurn(moss).ListenPlanAsync(audio, jpeg, status, MossVideo.Encode, ct, guideOnly)
            : new QwenTurn(Wire).ListenPlanAsync(audio, jpeg, status, ct, guideOnly);

    internal Task<Outcome?> ListenAsync(IAsyncEnumerable<byte[]> audio, byte[] jpeg, Action<string> status,
        Func<Goal, CancellationToken, Task<Outcome>> execute, CancellationToken ct) =>
        Wire is IMossWire moss
            ? new MossTurn(moss).ListenAsync(audio, jpeg, status, execute, MossVideo.Encode, ct)
            : new QwenTurn(Wire).ListenAsync(audio, jpeg, status, execute, ct);

    public void Dispose() => ((IDisposable)Wire).Dispose();
}
