using System.Buffers.Binary;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Groundfly.Core;

namespace Groundfly.Windows;

// Credentials and the optional desktop voice grant have distinct files and
// DPAPI purposes. Granting microphone access never saves an API key.
internal static class ProfileStore
{
    const int MaxBytes = 32 * 1024;
    static readonly ProtectedFile Profile = new("profile.dat");
    static readonly byte[] Purpose = "Groundfly.Windows/profile/v1"u8.ToArray();
    static readonly Lock Gate = new();
#if GROUNDFLY_FIXTURES
    static string? testDirectory;
#endif

    sealed class Settings
    {
        public required bool IsMoss { get; init; }
        public required string? DashScopeKey { get; init; }
        public required string? MossKey { get; init; }
        public required string Region { get; init; }
        public required string Model { get; init; }
        public required string? BaseUrl { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Playback { get; init; }
    }

    static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 2
    };

    static bool ValidKeys(bool isMoss, string? dashScope, string? moss) =>
        (isMoss ? moss : dashScope) != null && !CloudProfile.SameKey(dashScope, moss) &&
        (dashScope == null || CloudProfile.ValidDashScopeKey(dashScope)) &&
        (moss == null || DashScopeOptions.UsableKey(moss));

    internal static bool IsSaved => Profile.Exists;

    internal static CloudProfile? Load() => Profile.Read<CloudProfile>(Purpose, clear =>
    {
        var value = JsonSerializer.Deserialize<Settings>(clear, Strict);
        if (value == null || !ValidKeys(value.IsMoss, value.DashScopeKey, value.MossKey)) return null;
        var options = new DashScopeOptions(value.Region, value.Model, value.BaseUrl);
        if (options.Region != value.Region || options.Model != value.Model || options.BaseUrl != value.BaseUrl)
            return null;
        return value.IsMoss
            ? new CloudProfile(value.MossKey!, options, true, value.DashScopeKey)
            : new CloudProfile(value.DashScopeKey!, options, mossKey: value.MossKey, playback: value.Playback);
    });

    internal static bool Save(CloudProfile profile)
    {
        if (profile?.Options == null || !ValidKeys(profile.IsMoss, profile.DashScopeKey, profile.MossKey)) return false;
        var clear = JsonSerializer.SerializeToUtf8Bytes(new Settings
        {
            IsMoss = profile.IsMoss, DashScopeKey = profile.DashScopeKey, MossKey = profile.MossKey,
            Playback = profile.Playback,
            Region = profile.Options.Region, Model = profile.Options.Model, BaseUrl = profile.Options.BaseUrl
        }, Strict);
        try { return Profile.Write(Purpose, clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    internal static bool Forget() => VoiceGrant.Revoke() && Profile.Delete();

    internal sealed class ProtectedFile(string name)
    {
        internal bool Exists => Access(File.Exists, false);

        internal T? Read<T>(byte[] purpose, Func<byte[], T?> decode) where T : class => Access<T?>(path =>
        {
            using var file = File.OpenRead(path);
            if (file.Length is <= sizeof(int) or > MaxBytes) return null;
            Span<byte> header = stackalloc byte[sizeof(int)];
            file.ReadExactly(header);
            int size = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (size != file.Length - header.Length) return null;
            byte[] encrypted = new byte[size];
            file.ReadExactly(encrypted);
            byte[] clear = ProtectedData.Unprotect(encrypted, DataProtectionScope.CurrentUser, purpose);
            try { return decode(clear); }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }, null);

        internal bool Write(byte[] purpose, byte[] clear) => Access(path =>
        {
            byte[] encrypted = ProtectedData.Protect(clear, DataProtectionScope.CurrentUser, purpose);
            if (encrypted.Length is 0 or > MaxBytes - sizeof(int)) return false;

            // A failed write leaves the last good profile intact. The temporary
            // file lives on the same volume and only ever contains ciphertext.
            var directory = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = Path.Combine(directory.FullName, Path.GetRandomFileName());
            var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (file)
                {
                    Span<byte> header = stackalloc byte[sizeof(int)];
                    BinaryPrimitives.WriteInt32LittleEndian(header, encrypted.Length);
                    file.Write(header);
                    file.Write(encrypted);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        }, false);

        internal bool Delete() => Access(path =>
        {
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { /* No profile directory yet. */ }
            return true;
        }, false);

        T Access<T>(Func<string, T> operation, T failure)
        {
            lock (Gate)
            {
                try
                {
                    string directory;
#if GROUNDFLY_FIXTURES
                    if (testDirectory != null) directory = testDirectory;
                    else
#endif
                    {
                        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        if (!Path.IsPathFullyQualified(local) || local.StartsWith(@"\\")) return failure;
                        directory = Path.Combine(local, "Groundfly");
                    }
                    string path = Path.Combine(directory, name);
                    if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) ||
                        File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return failure;
                    return operation(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                    or ArgumentException or NotSupportedException or CryptographicException or JsonException)
                {
                    // Errors may contain paths or decoded data. Never log them.
                    return failure;
                }
            }
        }
    }

#if GROUNDFLY_FIXTURES
    const string TemporaryPrefix = "Groundfly-profile-";
    internal const string FixtureFolderVariable = "GROUNDFLY_TYPED_PROFILE";
    internal static string TemporaryFolder => testDirectory ??
        throw new InvalidOperationException("The test driver must own a temporary profile");

    // Only the typed test host opts in, before constructing its desktop UI.
    // A failed handoff must abort startup, never fall back to the user's profile.
    internal static bool AttachTypedFixture()
    {
        var name = Environment.GetEnvironmentVariable(FixtureFolderVariable);
        if (testDirectory != null || name == null || !name.StartsWith(TemporaryPrefix, StringComparison.Ordinal) ||
            name.Length <= TemporaryPrefix.Length || name.Length > 80 ||
            name.AsSpan(TemporaryPrefix.Length).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-") ||
            name.EndsWith('.')) return false;
        var path = Path.Combine(Path.GetTempPath(), name);
        if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
        testDirectory = path;
        return true;
    }

    internal static TemporaryDirectory UseTemporaryDirectoryForTests() => new();

    internal sealed class TemporaryDirectory : IDisposable
    {
        internal string Folder { get; } = Directory.CreateTempSubdirectory(TemporaryPrefix).FullName;
        readonly string? previous;

        internal TemporaryDirectory()
        {
            lock (Gate) { previous = testDirectory; testDirectory = Folder; }
        }

        public void Dispose()
        {
            lock (Gate)
            {
                if (testDirectory != Folder) return;
                testDirectory = previous;
                Directory.Delete(Folder, recursive: true);
            }
        }
    }
#endif
}
