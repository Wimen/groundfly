using Groundfly.Core;

namespace Groundfly.Windows;

// Keep the two credentials separate for the lifetime of this process. Only Key
// goes to the selected realtime service. DecisionKey is always a DashScope key.
internal sealed class CloudProfile(string key, DashScopeOptions options, bool isMoss = false,
    string? dashScopeKey = null, string? mossKey = null, bool playback = false)
{
    internal bool IsMoss { get; } = isMoss;
    internal bool Playback { get; } = playback && !isMoss && options.SupportsRtc;
    internal bool UseRtc => !IsMoss && Options.SupportsRtc;
    internal string Key { get; } = key;
    internal string? DashScopeKey { get; } = isMoss ? dashScopeKey : key;
    internal string? MossKey { get; } = isMoss ? key : mossKey;
    internal DashScopeOptions Options { get; } = options;
    internal bool ConflictingKeys => SameKey(DashScopeKey, MossKey);
    internal string? DecisionKey => Options.Dedicated && !ConflictingKeys && ValidDashScopeKey(DashScopeKey) ? DashScopeKey : null;

    internal Uri RealtimeEndpoint => IsMoss ? MossWire.Endpoint : Options.RtcEndpoint ?? Options.Endpoint;
    internal string ModelName => IsMoss ? "MOSS-Live 1.1" : Options.Model == DashScopeWire.EarlierModel
        ? "Qwen3.5-Omni Flash Realtime" : "Qwen3.8-Omni Flash Realtime";
    internal string RegionName => Options.Region == "cn" ? "北京" : "新加坡";
    internal string Recipient => IsMoss ? $"{ModelName}（{MossWire.Endpoint.Host}）" : $"阿里云百炼（{RegionName}，{ModelName}）";

    internal const string KeyConflict = "百炼和 MOSS 不能共用密钥。请分别填写各自的 API Key。";
    internal static bool SameKey(string? left, string? right) => left != null && left == right;
    internal static bool ValidDashScopeKey(string? value) =>
        value is { Length: >= 10 } && value.StartsWith("sk-", StringComparison.Ordinal) && DashScopeOptions.UsableKey(value);

    internal static CloudProfile? Override { get; set; }
    internal static bool SelectedIsMoss => Override?.IsMoss ?? Defaults().IsMoss == true;
    internal static ConnectionDefaults Defaults() => new(Override, Environment.GetEnvironmentVariable);

    // Keep experimental profiles usable by the comparison harness. A legacy
    // profile, environment override or review key cannot enable a desktop call.
    internal static CloudProfile? ForDesktop()
    {
        var profile = Current(out _);
        return profile is { UseRtc: true } ? profile : null;
    }

    internal static CloudProfile? Current(out string problem)
    {
        problem = "";
        return Override is { ConflictingKeys: false } profile ? profile : Defaults().Resolve(out problem);
    }
}

// A setup dialog also needs the valid parts of an incomplete configuration.
// Never fill a missing credential from the other service or mutate the environment.
internal sealed class ConnectionDefaults
{
    internal bool? IsMoss { get; }
    internal string? DashScopeKey { get; }
    internal string? MossKey { get; }
    internal bool Playback { get; }
    internal DashScopeOptions? Options { get; }
    internal bool ConflictingKeys { get; }

    internal ConnectionDefaults(CloudProfile? profile, Func<string, string?> read)
    {
        if (profile != null)
        {
            IsMoss = profile.IsMoss;
            DashScopeKey = profile.DashScopeKey;
            MossKey = profile.MossKey;
            Options = profile.Options;
            Playback = profile.Playback;
        }
        else
        {
            var dashScope = read("DASHSCOPE_API_KEY");
            var moss = read("MOSS_API_KEY");
            DashScopeKey = CloudProfile.ValidDashScopeKey(dashScope) ? dashScope : null;
            MossKey = DashScopeOptions.UsableKey(moss) ? moss : null;
            IsMoss = read("GROUNDFLY_PROVIDER")?.Trim().ToLowerInvariant() switch
            {
                "moss" => true,
                "qwen" => false,
                null or "" => DashScopeKey == null && MossKey != null,
                _ => null
            };
            try { Options = new DashScopeOptions(read("GROUNDFLY_REGION"), read("GROUNDFLY_MODEL"), read("DASHSCOPE_BASE_URL")); }
            catch (ArgumentException) { /* MOSS can still run without optional DashScope review. */ }
        }

        if (CloudProfile.SameKey(DashScopeKey, MossKey))
        {
            // The issuer is ambiguous. Ask for a fresh key instead of guessing.
            ConflictingKeys = true;
            DashScopeKey = MossKey = null;
        }
    }

    internal CloudProfile? Resolve(out string problem)
    {
        problem = "";
        if (ConflictingKeys) problem = CloudProfile.KeyConflict;
        else if (IsMoss == null) problem = "请先完成语音协作设置。";
        else if (IsMoss.Value)
        {
            if (MossKey != null) return new CloudProfile(MossKey, Options ?? new DashScopeOptions(), true, DashScopeKey);
            problem = "请在「模型设置」中填写完整的 MOSS API Key。";
        }
        else if (DashScopeKey == null) problem = "请在「模型设置」中填写完整的百炼 API Key。";
        else if (Options == null) problem = "请在设置中检查百炼 Base URL。";
        else return new CloudProfile(DashScopeKey, Options, mossKey: MossKey, playback: Playback);
        return null;
    }
}
