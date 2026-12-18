using Groundfly.Core;

namespace Groundfly.Windows;

// Desktop voice uses one RTC connection. A failed handshake must never
// replay a key, media or an action over a different transport.
internal static class DesktopMedia
{
    internal static async Task<QwenRtcConnection> ConnectAsync(CloudProfile profile,CancellationToken ct,bool conversation)
    {
        if (!profile.UseRtc || profile.ConflictingKeys || profile.DashScopeKey is not { } key)
            throw new InvalidOperationException("Missing realtime profile");
        using var startup=CancellationTokenSource.CreateLinkedTokenSource(ct);
        startup.CancelAfter(TimeSpan.FromSeconds(10));
        bool playback=conversation && profile.Playback;
        RtcHost peer;
        try { peer=await RtcHost.CreateAsync(startup.Token,playback); }
        catch (OperationCanceledException) when (startup.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new MediaStartupException();
        }
        return await QwenRtcConnection.OpenAsync(peer,profile.Options,key,ct,playback);
    }
}
