using System.IO;
using System.Text.Json;
using Groundfly.Core;
using Groundfly.Windows;

// A real ReadOnly WebView2 mapping, but no offer or network exchange. The
// production script must release the synthetic surface and refuse early video.
static class RtcPixelsTests
{
    internal static async Task Run(CancellationToken ct)
    {
        await using QwenRtcConnection.IRawPeer peer = await RtcHost.CreateAsync(ct);
        using var ready = JsonDocument.Parse(await peer.ReceiveAsync(ct));
        if (ready.RootElement.GetProperty("type").GetString() != "ready") throw new InvalidDataException();
        byte[] pixel = [0,0,0,255];
        try
        {
            await peer.SendPixelsAsync(1,pixel,1,1,0,new CancellationToken(true));
            throw new InvalidOperationException();
        }
        catch (OperationCanceledException) { }
        async Task Reject(int id, int width, int height, long stamp, ReadOnlyMemory<byte> source)
        {
            try { await peer.SendPixelsAsync(id,source,width,height,stamp,ct); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException();
        }
        await Reject(0,1,1,0,pixel);
        await Reject(1,0,1,0,ReadOnlyMemory<byte>.Empty);
        await Reject(1,1,1,0,pixel.AsMemory(0,3));
        await Reject(1,int.MaxValue,int.MaxValue,0,pixel);
        await Reject(1,2049,1,0,new byte[2049*4]);
        await Reject(1,1,2049,0,new byte[2049*4]);
        await Reject(1,2048,1025,0,new byte[2048*1025*4]);
        await Reject(1,1,1,-1,pixel);
        await Reject(1,1,1,9_007_199_254_740_992,pixel);
        await Task.Run(() => peer.SendPixelsAsync(1,pixel,1,1,0,ct),ct);
        using var response = JsonDocument.Parse(await peer.ReceiveAsync(ct));
        if (response.RootElement.GetProperty("type").GetString() != "failed" ||
            response.RootElement.GetProperty("reason").GetString() != "media_before_ready")
            throw new InvalidDataException();
    }
}
