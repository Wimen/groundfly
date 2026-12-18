using System.Text.RegularExpressions;

namespace Groundfly.Core;

// The console shows an HTTPS compatibility URL. Only a validated host is
// shared with the Realtime API. A pasted URL is never a general-purpose proxy.
public sealed partial class DashScopeOptions
{
    public string Region { get; }
    public string Model { get; }
    public string? BaseUrl { get; }
    public Uri Endpoint { get; }
    // The Qwen 3.8 WebRTC guide documents a workspace-bound Beijing host.
    public bool SupportsRtc => Dedicated && Region == "cn" && Model == DashScopeWire.DefaultModel;
    public Uri? RtcEndpoint => SupportsRtc ? QwenRtcSignaling.Endpoint(this) : null;
    public bool Dedicated => Endpoint.Host.EndsWith(".maas.aliyuncs.com", StringComparison.Ordinal);

    [GeneratedRegex(@"\Ahttps://(?<host>(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.(?:cn-beijing|ap-southeast-1)\.maas|dashscope(?:-intl)?)\.aliyuncs\.com)(?:/compatible-mode/v1)?/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedBase();

    public DashScopeOptions(string? region = null, string? model = null, string? baseUrl = null)
    {
        Model = model ?? DashScopeWire.DefaultModel;
        if (Model is not (DashScopeWire.DefaultModel or DashScopeWire.EarlierModel))
            throw new ArgumentException("Unsupported realtime model", nameof(model));
        if (region is not (null or "cn" or "sg"))
            throw new ArgumentException("Unsupported DashScope region", nameof(region));

        string host;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            Region = region ?? "cn";
            host = Region == "cn" ? "dashscope.aliyuncs.com" : "dashscope-intl.aliyuncs.com";
        }
        else
        {
            BaseUrl = baseUrl.Trim();
            var parsed = AllowedBase().Match(BaseUrl);
            if (!parsed.Success)
                throw new ArgumentException("Paste the HTTPS Base URL from the DashScope console", nameof(baseUrl));
            host = parsed.Groups["host"].Value;
            Region = host == "dashscope-intl.aliyuncs.com" ||
                host.EndsWith(".ap-southeast-1.maas.aliyuncs.com", StringComparison.Ordinal) ? "sg" : "cn";
            if (region != null && region != Region)
                throw new ArgumentException("Region does not match the selected Base URL", nameof(region));
        }
        Endpoint = new($"wss://{host}/api-ws/v1/realtime?model={Model}");
    }

    // Accept the values as copied from the Beijing console. Expand the
    // workspace identifier only in this dedicated field, never in a URL,
    // a key or an arbitrary host. The strict URL parser remains authoritative.
    [GeneratedRegex(@"\Allm-[a-z0-9](?:[a-z0-9-]{0,57}[a-z0-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex WorkspaceId();

    public static DashScopeOptions FromConsole(string input)
    {
        var value=input.Trim();
        const string suffix=".cn-beijing.maas.aliyuncs.com";
        if (WorkspaceId().IsMatch(value)) value+=suffix;
        if (!value.Contains('/') && value.EndsWith(suffix,StringComparison.Ordinal))
            value="https://"+value+"/compatible-mode/v1";
        var options=new DashScopeOptions(baseUrl:value);
        if (!options.SupportsRtc || options.Endpoint.Host.StartsWith("sk-",StringComparison.Ordinal))
            throw new ArgumentException("A Beijing workspace address is required",nameof(input));
        return options;
    }

    public static DashScopeOptions FromEnvironment() =>
        new(Environment.GetEnvironmentVariable("GROUNDFLY_REGION"),
            Environment.GetEnvironmentVariable("GROUNDFLY_MODEL"),
            Environment.GetEnvironmentVariable("DASHSCOPE_BASE_URL"));

    public static bool UsableKey(string? value) =>
        value is { Length: > 0 and < 1024 } && value.All(c => c is >= '!' and <= '~' and not '*');

    public override string ToString() => $"{Model} ({Region}, {(Dedicated ? "dedicated" : "public")})";
}
