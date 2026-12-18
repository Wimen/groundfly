using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Groundfly.Core;
using Groundfly.Windows;

static class ProfileStoreTests
{
    const string DashScope = "sk-offline-dashscope-only";
    const string Moss = "sk-offline-moss-only";
    const string Dedicated = "https://llm-example.ap-southeast-1.maas.aliyuncs.com/compatible-mode/v1";
    static ReadOnlySpan<byte> Purpose => "Groundfly.Windows/profile/v1"u8;

    static void Check(bool condition, string step)
    {
        if (!condition) throw new InvalidOperationException($"Offline profile storage failed at {step}");
    }

    static void CheckPace()
    {
        using var isolated = ProfileStore.UseTemporaryDirectoryForTests();
        Check(PacePreference.Load() == PreviewTiming.Normal && !Directory.EnumerateFiles(isolated.Folder).Any(),
            "Normal pace by default without creating a file");
        foreach (int pace in new[] { PreviewTiming.Slow, PreviewTiming.Fast })
        {
            Check(PacePreference.Save(pace) && PacePreference.Load() == pace && !ProfileStore.IsSaved && !VoiceGrant.Exists,
                "pace restored without an API key or a voice grant");
            var path = Directory.GetFiles(isolated.Folder).Single();
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!PacePreference.Save(PreviewTiming.Normal) && PacePreference.Load() == PreviewTiming.Normal,
                    "locked pace settings use Normal without changing the file");
            Check(!PacePreference.Save(1) && PacePreference.Load() == pace, "unknown pace ignored");
            File.WriteAllBytes(path, [2]);
            Check(PacePreference.Load() == PreviewTiming.Normal, "damaged settings cannot enable fast pace");
        }
        Check(PacePreference.Save(PreviewTiming.Normal) && !Directory.EnumerateFiles(isolated.Folder).Any(),
            "selecting Normal removes the pace override");
    }

    internal static void Run()
    {
        CheckPace();
        using var isolated = ProfileStore.UseTemporaryDirectoryForTests();
        var options = new DashScopeOptions("sg", DashScopeWire.EarlierModel, Dedicated);
        var qwen = new CloudProfile(DashScope, options, mossKey: Moss);
        var moss = new CloudProfile(Moss, options, true, DashScope);

        Check(!ProfileStore.IsSaved && ProfileStore.Load() == null && ProfileStore.Forget() &&
            !Directory.EnumerateFileSystemEntries(isolated.Folder).Any(), "empty by default");
        var rtc = new DashScopeOptions(baseUrl:"https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1");
        foreach (bool playback in new[] { false,true })
        {
            var model = new CloudProfile(DashScope, rtc, playback:playback);
            Check(ProfileStore.Save(model) && ProfileStore.Load() is { } stored &&
                new ConnectionDefaults(stored,_=>null).Resolve(out _) is { } restored &&
                restored.UseRtc && restored.Playback==playback && restored.RealtimeEndpoint==rtc.RtcEndpoint &&
                restored.RealtimeEndpoint.Scheme=="https" && ProfileStore.Forget(),
                "RTC media settings require the exact host and explicit speaker opt-in");
        }
        Check(!new CloudProfile(DashScope,options,playback:true).Playback && !moss.UseRtc &&
            !new CloudProfile(DashScope,new DashScopeOptions()).UseRtc,"legacy profiles do not enable desktop voice");
        Check(ProfileStore.Save(qwen) && ProfileStore.IsSaved, "explicit save");
        var path = Directory.GetFiles(isolated.Folder).Single();
        var original = File.ReadAllBytes(path);
        foreach (var value in new[] { DashScope, Moss, Dedicated })
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
                Check(original.AsSpan().IndexOf(encoding.GetBytes(value)) < 0, "no plaintext");
        var loaded = ProfileStore.Load();
        Check(loaded is { IsMoss: false, Key: DashScope, MossKey: Moss, DecisionKey: DashScope } &&
            loaded.Options is { Region: "sg", Model: DashScopeWire.EarlierModel, BaseUrl: Dedicated } &&
            loaded.RealtimeEndpoint == options.Endpoint, "Qwen settings restored");

        using (var other = ProfileStore.UseTemporaryDirectoryForTests())
        {
            Check(!ProfileStore.IsSaved && ProfileStore.Load() == null, "isolated store");
            Check(ProfileStore.Save(new CloudProfile(Moss, options, true)) &&
                ProfileStore.Load() is { Key: Moss, DashScopeKey: null, DecisionKey: null }, "MOSS alone");
            Check(ProfileStore.Save(new CloudProfile(DashScope, new DashScopeOptions())) &&
                ProfileStore.Load() is { Key: DashScope, MossKey: null, DecisionKey: null }, "Qwen alone");
        }

        Check(!ProfileStore.Save(new CloudProfile(DashScope, options, true, DashScope)) &&
            !ProfileStore.Save(new CloudProfile("masked***", options, true)) &&
            !ProfileStore.Save(new CloudProfile(DashScope, options, mossKey: "invalid key")) &&
            !ProfileStore.Save(new CloudProfile(Moss, options, true, "wrong-issuer")), "reject invalid pairs");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(ProfileStore.Load() == null && !ProfileStore.Save(moss) && !ProfileStore.Forget(),
                "locked file fails closed");
        }
        Check(File.ReadAllBytes(path).SequenceEqual(original) && Directory.GetFiles(isolated.Folder).Length == 1,
            "failed replacement retains old profile and cleans staging file");
        Check(ProfileStore.Save(moss) &&
            ProfileStore.Load() is { IsMoss: true, Key: Moss, DecisionKey: DashScope, RealtimeEndpoint: var endpoint } &&
            endpoint == MossWire.Endpoint, "separate realtime and decision credentials");

        var damaged = original.ToArray();
        damaged[^1] ^= 1;
        foreach (byte[] bytes in new byte[][] { [], original[..^1], [.. original, 0], damaged, new byte[65536] })
        {
            File.WriteAllBytes(path, bytes);
            Check(ProfileStore.IsSaved && ProfileStore.Load() == null, "damaged data");
        }
        CheckSchema(path, original);
        Check(ProfileStore.Forget() && ProfileStore.Forget() && !ProfileStore.IsSaved &&
            ProfileStore.Load() == null && !Directory.EnumerateFileSystemEntries(isolated.Folder).Any(),
            "forget damaged profile");
        Directory.CreateDirectory(path);
        Check(!ProfileStore.Save(qwen) && !ProfileStore.Forget() && ProfileStore.Load() == null &&
            Directory.Exists(path) && Directory.GetFiles(isolated.Folder).Length == 0, "unexpected directory");
        Directory.Delete(path);
        Check(ProfileStore.Save(qwen) && ProfileStore.Forget() && ProfileStore.Load() == null, "forget valid profile");
        Console.WriteLine("PASS / isolated Windows profile encryption, provider separation, failed writes and removal");
    }

    // Exercise schema validation even when Windows can decrypt the file.
    static void CheckSchema(string path, byte[] original)
    {
        var data = ProtectedData.Unprotect(original.AsSpan(sizeof(int)), DataProtectionScope.CurrentUser, Purpose);
        var profile = JsonNode.Parse(data)!.AsObject();
        CryptographicOperations.ZeroMemory(data);
        foreach (var (name, value) in new (string, string?)[]
        {
            ("DashScopeKey", null), ("MossKey", DashScope), ("Region", "cn"), ("Model", "unexpected"),
            ("BaseUrl", "https://example.invalid"), ("ShareConsent", "yes")
        })
        {
            var changed = profile.DeepClone();
            changed[name] = value;
            byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(changed.ToJsonString()),
                DataProtectionScope.CurrentUser, Purpose);
            byte[] bytes = new byte[sizeof(int) + encrypted.Length];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, encrypted.Length);
            encrypted.CopyTo(bytes, sizeof(int));
            File.WriteAllBytes(path, bytes);
            Check(ProfileStore.Load() == null, "invalid protected settings");
        }
    }
}
