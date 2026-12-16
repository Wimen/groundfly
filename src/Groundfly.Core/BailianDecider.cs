using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Groundfly.Core;

// A share-scoped client. Cookies, cross-host redirects, ambient credentials
// and automatic retries have no place on a screenshot upload.
public sealed class BailianDecider : IDecider
{
    public const int Limit = 8;
    static readonly HttpClient Shared = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { MaxResponseContentBufferSize = 65536 };
    readonly string key;
    readonly Uri endpoint;
    readonly HttpClient http;
    readonly TimeSpan timeout;
    int count, busy, stopped;

    public BailianDecider(DashScopeOptions options, string key)
        : this(options, key, Shared, TimeSpan.FromSeconds(3)) { }

    internal BailianDecider(DashScopeOptions options, string key, HttpClient client, TimeSpan timeout)
    {
        if (!DashScopeOptions.UsableKey(key) || !options.Dedicated)
            throw new ArgumentException("Decision review requires a key and a dedicated Base URL");
        this.key = key;
        this.timeout = timeout;
        http = client;
        endpoint = new Uri($"https://{options.Endpoint.Host}/compatible-mode/v1/systemone");
    }

    public int Requests => Volatile.Read(ref count);

    public async Task<DecisionResult?> DecideAsync(DecisionInput input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return null;
        try
        {
            if (stopped != 0 || count >= Limit) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ByteArrayContent(DecisionProtocol.Encode(input))
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            deadline.Token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref count);
            using var response = await http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            var body = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                stopped = 1;
                var cause = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => FailureKind.Permission,
                    HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests => FailureKind.BillingOrLimit,
                    _ => FailureKind.Service
                };
                // Service errors sometimes use 400/403 with a quota code.
                if (ProviderErrors.Classify(JsonSerializer.SerializeToElement(new { error = System.Text.Encoding.UTF8.GetString(body) }))
                    == FailureKind.BillingOrLimit) cause = FailureKind.BillingOrLimit;
                if (cause is FailureKind.BillingOrLimit or FailureKind.Permission) throw ProviderErrors.Reject(cause);
                return null;
            }
            var result = DecisionProtocol.Parse(input, body);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception e) when (ProviderErrors.Explain(e) == null &&
            e is HttpRequestException or IOException or OperationCanceledException or JsonException or
                InvalidOperationException or InvalidDataException or FormatException)
        {
            ct.ThrowIfCancellationRequested();
            // No replay, including on subsequent steps. The UI must fall back
            // to explicit review or an unverified result.
            stopped = 1;
            return null;
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}
