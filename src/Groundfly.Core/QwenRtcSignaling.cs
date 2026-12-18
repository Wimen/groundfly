using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Groundfly.Core;

// Only the native process exchanges credentials. A renderer supplies an SDP
// offer, never a URI, header or access token. No redirects, cookies or retries.
internal static class QwenRtcSignaling
{
    const int SdpLimit = 128 * 1024;
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = SdpLimit };

    internal static Uri Endpoint(DashScopeOptions options)
    {
        if (!options.SupportsRtc) throw new NotSupportedException("RTC endpoint unavailable");
        return new Uri($"https://{options.Endpoint.Host}/api/v1/webrtc/realtime?model={options.Model}");
    }

    internal static async Task<string> ExchangeAsync(DashScopeOptions options, string key, string offer,
        CancellationToken ct, HttpClient? client = null)
    {
        if (!DashScopeOptions.UsableKey(key)) throw new ArgumentException("Invalid credential");
        Check(offer,offer:true);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(options));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(offer));
        request.Content.Headers.ContentType = new("application/sdp");
        using var answer = await (client ?? Client).SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);
        if (answer.StatusCode != HttpStatusCode.OK)
            throw ProviderErrors.Reject(answer.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => FailureKind.Permission,
                HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests => FailureKind.BillingOrLimit,
                HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType => FailureKind.Parameters,
                _ => FailureKind.Service
            });
        string sdp = await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        Check(sdp);
        return sdp;
    }

    // Negotiation must not silently degrade to a microphone-only session.
    // A BUNDLE-only media section may use port zero in a local offer.
    internal static void Check(string sdp,bool offer=false)
    {
        if (sdp.Length is 0 or > SdpLimit || !sdp.StartsWith("v=0\r\n", StringComparison.Ordinal) &&
            !sdp.StartsWith("v=0\n", StringComparison.Ordinal) || sdp.Contains('\0'))
            throw new InvalidDataException("Invalid RTC session description");
        var missing = new HashSet<string>(StringComparer.Ordinal) { "audio", "video", "application" };
        foreach (var section in sdp.Split("\nm=", StringSplitOptions.None).Skip(1))
        {
            var parts = section.Split('\n',2)[0].Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && int.TryParse(parts[1], out var port) &&
                (port is > 0 and <= 65535 || offer && port == 0 && section.Split('\n').Any(s => s.TrimEnd() == "a=bundle-only")))
                missing.Remove(parts[0]);
        }
        if (missing.Count != 0) throw new InvalidDataException("Missing RTC media section");
    }
}
