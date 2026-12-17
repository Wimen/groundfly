using System.Security.Cryptography;
using System.Text;

namespace Groundfly.Windows;

// The only persisted value is the previously selected action mode. The key,
// service and screen layout bind decryption, but are not stored in this file.
// Read on demand so a revoke in settings also affects another running copy.
internal sealed record VoiceGrant(Permission Mode)
{
    static readonly ProfileStore.ProtectedFile Store = new("desktop-voice.dat");
    internal static bool Exists => Store.Exists;
    internal static bool Revoke() => Store.Delete();

    static byte[] Purpose(CloudProfile profile, DesktopScreen.Layout layout)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("Groundfly.Windows/desktop-voice/v1\0"u8);
        hash.AppendData(Encoding.UTF8.GetBytes(profile.RealtimeEndpoint.AbsoluteUri));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(layout.VoiceScope));
        hash.AppendData([0]);
        var credential = Encoding.UTF8.GetBytes(profile.Key);
        try { hash.AppendData(credential); }
        finally { CryptographicOperations.ZeroMemory(credential); }
        return hash.GetHashAndReset();
    }

    internal static VoiceGrant? Read(CloudProfile profile, DesktopScreen.Layout layout)
    {
        if (!Exists) return null;
        return Store.Read<VoiceGrant>(Purpose(profile, layout), data => data switch
        {
            [1] => new(Permission.Ask),
            [2] => new(Permission.Guide),
            [3] when !profile.IsMoss => new(Permission.Preview),
            _ => null
        });
    }

    internal static bool Remember(CloudProfile profile, DesktopScreen.Layout layout, Permission mode)
    {
        byte code = mode switch
        {
            Permission.Ask => 1,
            Permission.Guide => 2,
            Permission.Preview when !profile.IsMoss => 3,
            _ => 0
        };
        return code != 0 && Store.Write(Purpose(profile, layout), [code]);
    }
}
