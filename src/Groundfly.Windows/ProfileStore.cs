using System.Buffers.Binary;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Groundfly.Core;

namespace Groundfly.Windows;

// Called only for an explicit "remember" choice. Persist the connection
// settings together, never sharing consent or importing environment defaults.
internal static class ProfileStore
{
    const int MaxBytes = 32 * 1024;
    static ReadOnlySpan<byte> Purpose => "Groundfly.Windows/profile/v1"u8;
    static readonly Lock Gate = new();
    static string? testDirectory;

    sealed class Settings
    {
        public required bool IsMoss { get; init; }
        public required string? DashScopeKey { get; init; }
        public required string? MossKey { get; init; }
        public required string Region { get; init; }
        public required string Model { get; init; }
        public required string? BaseUrl { get; init; }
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

    // A damaged file is still eligible for explicit removal.
    internal static bool IsSaved => Access(File.Exists, false);

    internal static CloudProfile? Load() => Access<CloudProfile?>(path =>
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= sizeof(int) or > MaxBytes) return null;
        Span<byte> header = stackalloc byte[sizeof(int)];
        file.ReadExactly(header);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size != file.Length - header.Length) return null;
        byte[] encrypted = new byte[size];
        file.ReadExactly(encrypted);
        byte[] clear = ProtectedData.Unprotect(encrypted, DataProtectionScope.CurrentUser, Purpose);
        try
        {
            var value = JsonSerializer.Deserialize<Settings>(clear, Strict);
            if (value == null || !ValidKeys(value.IsMoss, value.DashScopeKey, value.MossKey)) return null;
            var options = new DashScopeOptions(value.Region, value.Model, value.BaseUrl);
            if (options.Region != value.Region || options.Model != value.Model || options.BaseUrl != value.BaseUrl)
                return null;
            return value.IsMoss
                ? new CloudProfile(value.MossKey!, options, true, value.DashScopeKey)
                : new CloudProfile(value.DashScopeKey!, options, mossKey: value.MossKey);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }, null);

    internal static bool Save(CloudProfile profile) => Access(path =>
    {
        if (profile?.Options == null || !ValidKeys(profile.IsMoss, profile.DashScopeKey, profile.MossKey)) return false;
        var clear = JsonSerializer.SerializeToUtf8Bytes(new Settings
        {
            IsMoss = profile.IsMoss, DashScopeKey = profile.DashScopeKey, MossKey = profile.MossKey,
            Region = profile.Options.Region, Model = profile.Options.Model, BaseUrl = profile.Options.BaseUrl
        }, Strict);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, DataProtectionScope.CurrentUser, Purpose); }
        finally { CryptographicOperations.ZeroMemory(clear); }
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

    internal static bool Forget() => Access(path =>
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { /* No profile directory yet. */ }
        return true;
    }, false);

    static T Access<T>(Func<string, T> operation, T failure)
    {
        lock (Gate)
        {
            try
            {
                var directory = testDirectory;
                if (directory == null)
                {
                    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!Path.IsPathFullyQualified(local) || local.StartsWith(@"\\")) return failure;
                    directory = Path.Combine(local, "Groundfly");
                }
                string path = Path.Combine(directory, "profile.dat");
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

    // Tests can only point the store at a new, disposable directory.
    internal static TemporaryDirectory UseTemporaryDirectoryForTests() => new();

    internal sealed class TemporaryDirectory : IDisposable
    {
        internal string Folder { get; } = Directory.CreateTempSubdirectory("Groundfly-profile-").FullName;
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
}
