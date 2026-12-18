using System.IO;
using System.Text.Json;
using Groundfly.Windows;

// Run on Windows with the Evergreen runtime. This test needs no API key,
// acquires no devices and never sends the offer to a signaling endpoint.
static class RtcHostTests
{
    internal static async Task<int> Run()
    {
        var stage = "cancellation";
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
            var token = deadline.Token;
            var original = PeerDirectories().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var accounted = new HashSet<string>(original,StringComparer.OrdinalIgnoreCase);
            string[] NewFolders() => PeerDirectories().Where(accounted.Add).ToArray();
            var canceled = new CancellationToken(true);
            await Reject<OperationCanceledException>(RtcHost.CreateAsync(canceled));
            var cancelledCleanup = ObserveCleanup("pre-cancelled",NewFolders());
            stage = "single-use local preparation";
            var preparation = new RtcPreparation();
            var ready = preparation.Prepare(false);
            if (!ReferenceEquals(ready,preparation.Prepare(false)) || !await ready.WaitAsync(token))
                throw new InvalidOperationException();
            var host = await preparation.TakeAsync(false,token);
            await preparation.StopAsync(closing:true);
            if (!host.Matches(false) || await preparation.Prepare(false)) throw new InvalidOperationException();
            var sendOnly = NewFolders();
            Task<string> pending;
            await using (host)
            {
                await Reject<OperationCanceledException>(host.ReceiveAsync(canceled));
                await Reject<OperationCanceledException>(host.SendAsync("""{"type":"stop"}""",canceled));
                stage = "ready";
                await Expect(host,"ready",token);
                stage = "worker post and offer";
                await Offer(host,false,token);
                stage = "graceful stop";
                await host.SendAsync("""{"type":"stop"}""",token);
                await Expect(host,"stopped",token);
                pending = host.ReceiveAsync(token);
            }
            var sendCleanup = ObserveCleanup("send-only",sendOnly,host);
            stage = "pending read and duplicate disposal";
            await Reject<IOException>(pending);
            await host.DisposeAsync();
            await Reject<IOException>(host.SendAsync("""{"type":"start"}""",token));
            stage = "isolated playback startup";
            string[] duplex;
            var next = await RtcHost.CreateAsync(token,playback:true);
            await using (next)
            {
                duplex = NewFolders();
                await Expect(next,"ready",token);
                stage = "duplex audio and send-only video offer";
                await Offer(next,true,token);
                stage = "oversize rejection";
                var read = next.ReceiveAsync(token);
                await Reject<IOException>(next.SendAsync(new string(' ',2_097_153),token));
                await Reject<IOException>(read);
            }
            var duplexCleanup = ObserveCleanup("duplex-oversize",duplex,next);
            stage = "bounded shared pixels";
            await RtcPixelsTests.Run(token);
            stage = "private profile cleanup";
            // Disposal releases the UI before the browser has necessarily
            // exited. Enforce the same bounded cleanup window for each peer.
            var pixelCleanup = ObserveCleanup("shared-pixels",NewFolders());
            await Task.WhenAll(cancelledCleanup,sendCleanup,duplexCleanup,pixelCleanup);
            if (PeerDirectories().Any(path => !original.Contains(path))) throw new IOException();
            Console.WriteLine("PASS WebView2 peer: local send-only and duplex offers, stop, shared pixels, cancellation, limits and cleanup");
            return 0;
        }
        catch (Exception)
        {
            // No SDP, candidates, profile paths, or raw native errors in logs.
            Console.Error.WriteLine("FAIL WebView2 peer during " + stage);
            return 1;
        }
    }

    static IEnumerable<string> PeerDirectories() =>
        Directory.EnumerateDirectories(Path.GetTempPath(),"groundfly-peer-*");

    // Independent of the operation deadline. Any substitution or profile still
    // present three seconds after its own disposal fails the run.
    static async Task ObserveCleanup(string peer,string[] owned,RtcHost? host=null)
    {
        bool substituted = false;
        int Remaining() => owned.Count(path =>
        {
            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
                    substituted = true;
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        });
        int initial = Remaining();
        string? status = host?.CleanupStatus;
        await Task.Delay(1000).ConfigureAwait(false);
        int second = Remaining();
        await Task.Delay(2000).ConfigureAwait(false);
        int final = Remaining();
        Console.WriteLine($"WebView2 profile cleanup peer={peer} remaining at disposal={initial} +1s={second} +3s={final} substituted={substituted}");
        if (initial + second + final > 0 && host != null)
            Console.Error.WriteLine($"WebView2 cleanup peer={peer} at-disposal={status} final={host.CleanupStatus}");
        if (substituted || final != 0) throw new IOException();
    }

    static async Task Offer(RtcHost host,bool playback,CancellationToken token)
    {
        var start = playback ? """{"type":"start","playback":true}""" : """{"type":"start"}""";
        await Task.Run(() => host.SendAsync(start,token),token);
        var offer = await Expect(host,"offer",token);
        var sdp = offer.GetProperty("sdp").GetString() ?? "";
        var sections = sdp.Split("\r\nm=");
        if (sections.Length != 4 || !sdp.Contains("a=candidate:") ||
            !sections.Any(x => x.StartsWith("audio ") && x.Contains(playback ? "a=sendrecv" : "a=sendonly")) ||
            !sections.Any(x => x.StartsWith("video ") && x.Contains("a=sendonly")) ||
            !sections.Any(x => x.StartsWith("application "))) throw new InvalidDataException();
    }

    static async Task<JsonElement> Expect(RtcHost host,string type,CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await host.ReceiveAsync(ct));
        if (doc.RootElement.GetProperty("type").GetString() != type) throw new InvalidDataException();
        return doc.RootElement.Clone();
    }

    static async Task Reject<T>(Task work) where T : Exception
    {
        try { await work; }
        catch (T) { return; }
        throw new InvalidOperationException();
    }
}
