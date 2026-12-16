using System.IO;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

// Test-only sink. Never let PNG encoding delay the next screen sample or
// block the WPF dispatcher. Keep every accepted timestamp, even on a hold.
internal sealed class RecordingFrames : IAsyncDisposable
{
    readonly Channel<(long Time, BitmapSource Bitmap)> queue = Channel.CreateBounded<(long, BitmapSource)>(
        new BoundedChannelOptions(10) { SingleReader = true, SingleWriter = true });
    readonly Task writer;
    int dropped;
    long last = -1;

    public RecordingFrames(string folder)
    {
        Directory.CreateDirectory(folder);
        writer = Task.Run(() => WriteFrames(folder));
    }

    public bool TryAdd(long timestamp, BitmapSource bitmap)
    {
        if (!bitmap.IsFrozen || timestamp < 0) throw new InvalidDataException("Invalid recording sample");
        if (timestamp <= last || !queue.Writer.TryWrite((timestamp, bitmap)))
        {
            dropped++;
            return false;
        }
        last = timestamp;
        return true;
    }

    async Task WriteFrames(string folder)
    {
        var times = new List<long>();
        using var buffer = new SKBitmap();
        // The desktop and the fully composited test scene are opaque.
        // Ignore GDI's unused fourth channel. A single PNG filter keeps
        // lossless encoding off the capture critical path on two-core hosts.
        var options = new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub, 1);
        await foreach (var (time, bitmap) in queue.Reader.ReadAllAsync())
        {
            var source = bitmap;
            if (source.Format != PixelFormats.Bgr32 && source.Format != PixelFormats.Bgra32 &&
                source.Format != PixelFormats.Pbgra32)
                source = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            if (buffer.Width != source.PixelWidth || buffer.Height != source.PixelHeight)
            {
                var info = new SKImageInfo(source.PixelWidth, source.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
                if (!buffer.TryAllocPixels(info)) throw new InvalidOperationException("Recording buffer unavailable");
            }
            source.CopyPixels(Int32Rect.Empty, buffer.GetPixels(), buffer.ByteCount, buffer.RowBytes);
            using var pixmap = buffer.PeekPixels();
            using var png = pixmap.Encode(options) ?? throw new InvalidDataException("Lossless recording failed");
            using var file = File.Create(Path.Combine(folder, $"{time:D6}.png"));
            png.SaveTo(file);
            times.Add(time);
        }
        if (times.Count < 2) return;
        var gaps = times.Zip(times.Skip(1), (a,b) => b-a).Order().ToArray();
        double rate = 1000d * gaps.Length / (times[^1] - times[0]);
        Console.WriteLine($"Recording {Path.GetFileName(folder)}: {times.Count} frames at {rate:F2} fps, " +
            $"P95 gap {gaps[(int)Math.Ceiling(gaps.Length * .95)-1]} ms, max {gaps[^1]} ms, dropped {dropped}");
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        await writer.ConfigureAwait(false);
    }
}
