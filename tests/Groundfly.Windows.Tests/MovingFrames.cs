using System.Diagnostics;
using System.IO;
using Groundfly.Core;
using SkiaSharp;

// Test-only inspection of successful screen sends. A frame may already be
// in flight when WinForms swaps the rows. Classify its decoded picture, not
// the clock or the number of local captures. No image or label is logged.
sealed class MovingFrames(EventWaitHandle signal, StreamReader input, Stopwatch clock,
    (double X, double Y) oldRow, (double X, double Y) newRow)
{
    internal int Before { get; private set; }
    internal int After { get; private set; }
    internal long FirstMovedAt { get; private set; }
    internal string? NewLabel { get; private set; }

    internal async Task Swap(CancellationToken ct)
    {
        signal.Set();
        var label = await input.ReadLineAsync(ct);
        if (label is not { Length: 9 } || !label.StartsWith("NOTE ", StringComparison.Ordinal) ||
            !label[5..].All(char.IsAsciiDigit))
            throw new PracticeFailure("invalid moving fixture response");
        NewLabel = label;
    }

    void Picture(SKBitmap image)
    {
        bool Blue((double X, double Y) point)
        {
            var color = image.GetPixel((int)(point.X * image.Width), (int)(point.Y * image.Height));
            return color.Blue > 145 && color.Blue > color.Green + 50 && color.Blue > color.Red + 80;
        }
        bool old = Blue(oldRow), moved = Blue(newRow);
        if (old == moved || old && After > 0) throw new PracticeFailure("ambiguous or stale transmitted picture");
        if (old) Before++;
        else if (++After == 1) FirstMovedAt = clock.ElapsedMilliseconds;
    }

    internal void JpegSent(byte[] jpeg)
    {
        using var bitmap = SKBitmap.Decode(jpeg) ?? throw new InvalidDataException("Undecodable JPEG");
        Picture(bitmap);
    }

    // Preserve the binary MOSS transport and forward the original packets
    // untouched. Only the 0x06 screen channel contains a tagged VP8 frame.
    internal IMossWire Monitor(IMossWire wire) => new ScreenWire(wire, this);

    sealed class ScreenWire(IMossWire wire, MovingFrames frames) : IMossWire
    {
        public Task SendAsync(string json, CancellationToken ct) => wire.SendAsync(json, ct);
        public Task<string> ReceiveAsync(CancellationToken ct) => wire.ReceiveAsync(ct);

        public async Task SendBinaryAsync(byte[] bytes, CancellationToken ct)
        {
            await wire.SendBinaryAsync(bytes, ct);
            if (bytes[0] != 0x06) return;
            using var bitmap = MossVideoTests.DecodeFrame(bytes.AsSpan(10));
            frames.Picture(bitmap);
        }
    }
}
