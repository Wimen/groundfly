using Groundfly.Core;

namespace Groundfly.Windows;

// Desktop voice uses one RTC connection. A failed handshake must never
// replay a key, media or an action over a different transport.
internal static class DesktopMedia
{
    internal static async Task<QwenRtcConnection> ConnectAsync(CloudProfile profile,CancellationToken ct,bool conversation,
        RtcPreparation? preparation=null)
    {
        if (!profile.UseRtc || profile.ConflictingKeys || profile.DashScopeKey is not { } key)
            throw new InvalidOperationException("Missing realtime profile");
        bool playback=conversation && profile.Playback;
        var peer=conversation && preparation != null
            ? await preparation.TakeAsync(playback,ct)
            : await RtcHost.CreateAsync(ct,playback);
        return await QwenRtcConnection.OpenAsync(peer,profile.Options,key,ct,playback);
    }
}
