using Groundfly.Core;

namespace Groundfly.Windows;

// Separate from the optional key and the voice grant. The only stored
// value is a speed choice. Unknown or unreadable choices get Normal.
internal sealed record PacePreference(int Milliseconds)
{
    static readonly ProfileStore.ProtectedFile Store = new("preview-pace.dat");
    static readonly byte[] Purpose = "Groundfly.Windows/preview-pace/v1"u8.ToArray();

    internal static int Load() => Store.Read<PacePreference>(Purpose, bytes => bytes switch
    {
        [1] => new(PreviewTiming.Slow),
        [2] => new(PreviewTiming.Fast),
        _ => null
    })?.Milliseconds ?? PreviewTiming.Normal;

    internal static bool Save(int milliseconds) => milliseconds switch
    {
        PreviewTiming.Slow => Store.Write(Purpose, [1]),
        PreviewTiming.Fast => Store.Write(Purpose, [2]),
        PreviewTiming.Normal => Store.Delete(),
        _ => false
    };
}
