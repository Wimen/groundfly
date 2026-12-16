using System.Buffers.Binary;
using System.IO;
using Groundfly.Windows;
using SkiaSharp;

static class MossVideoTests
{
    public static void Run()
    {
        var jpeg = TestImage(1200, 800);
        var frame = MossVideo.Encode(jpeg, 1920, 150000);
        CheckFrame(frame, 960, 640);
        CheckFrame(MossVideo.Encode(TestImage(400, 800), 640, 30000), 320, 640);
        CheckFrame(MossVideo.Encode(TestImage(211, 117), 960, 30000), 211, 117);

        int budget = frame.Length / 2;
        var smaller = MossVideo.Encode(jpeg, 960, budget);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(smaller.AsSpan(6));
        int height = BinaryPrimitives.ReadUInt16LittleEndian(smaller.AsSpan(8));
        if (smaller.Length > budget || width > 960 || Math.Abs(2 * width - 3 * height) > 1)
            throw new InvalidOperationException("VP8 budget or aspect ratio");
        CheckFrame(smaller, width, height);

        Reject<InvalidDataException>(() => MossVideo.Encode(jpeg, 960, 1));
        Reject<InvalidDataException>(() => MossVideo.Encode(jpeg[..^20], 960, 30000));
        Reject<InvalidDataException>(() => MossVideo.Encode([0xff, 0xd8, 0xff, 0xd9], 960, 30000));
        Reject<InvalidDataException>(() => MossVideo.Encode(TestImage(1281, 64), 960, 30000));
        Reject<ArgumentOutOfRangeException>(() => MossVideo.Encode(jpeg, 0, 30000));
        Reject<ArgumentOutOfRangeException>(() => MossVideo.Encode(jpeg, 960, 0));
        Console.WriteLine("PASS / offline MOSS VP8 screen keyframes, decoded colors, dimensions and byte limits");
    }

    static byte[] TestImage(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, isOpaque: true);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Red);
        using var paint = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(width / 2, 0, width, height, paint);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 76);
        return jpeg.ToArray();
    }

    internal static SKBitmap DecodeFrame(ReadOnlySpan<byte> vp8)
    {
        if (vp8 is not [_, _, _, 0x9d, 0x01, 0x2a, ..] || (vp8[0] & 0x11) != 0x10)
            throw new InvalidOperationException("Expected a raw, visible VP8 keyframe");

        // Rebuild a fresh WebP container only for the test decoder.
        var webp = new byte[20 + vp8.Length + (vp8.Length & 1)];
        "RIFF"u8.CopyTo(webp);
        BinaryPrimitives.WriteInt32LittleEndian(webp.AsSpan(4), webp.Length - 8);
        "WEBPVP8 "u8.CopyTo(webp.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(webp.AsSpan(16), vp8.Length);
        vp8.CopyTo(webp.AsSpan(20));
        return SKBitmap.Decode(webp) ?? throw new InvalidDataException("Undecodable VP8 frame");
    }

    static void CheckFrame(byte[] vp8, int width, int height)
    {
        using var decoded = DecodeFrame(vp8);
        if (decoded.Width != width || decoded.Height != height ||
            decoded.GetPixel(width / 4, height / 2) is not { Red: > 200, Blue: < 50 } ||
            decoded.GetPixel(3 * width / 4, height / 2) is not { Blue: > 200, Red: < 50 })
            throw new InvalidOperationException("Decoded VP8 dimensions or colors");
    }

    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
