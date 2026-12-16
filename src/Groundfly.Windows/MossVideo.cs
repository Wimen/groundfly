using System.Buffers.Binary;
using System.IO;
using SkiaSharp;

namespace Groundfly.Windows;

internal static class MossVideo
{
    internal static byte[] Encode(byte[] jpeg, int maxLongSide, int maxFrameBytes)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLongSide);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);

        // Bound WindowFrame JPEGs before allocating a native pixel buffer.
        if (jpeg.Length > 194560 || jpeg is not [0xff, 0xd8, .., 0xff, 0xd9])
            throw new InvalidDataException("Invalid screen JPEG.");
        using var data = SKData.CreateCopy(jpeg);
        using var codec = SKCodec.Create(data);
        if (codec?.EncodedFormat != SKEncodedImageFormat.Jpeg ||
            codec.Info.Width is < 1 or > 1280 || codec.Info.Height is < 1 or > 1280)
            throw new InvalidDataException("Invalid screen JPEG dimensions.");
        using var source = new SKBitmap(codec.Info.Width, codec.Info.Height, isOpaque: true);
        if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Incomplete screen JPEG.");

        int longest = Math.Max(source.Width, source.Height);
        int side = Math.Min(longest, Math.Min(maxLongSide, 960));
        int minimum = Math.Min(side, 128);
        ReadOnlySpan<int> qualities = [80, 58, 40, 26];
        for (int i = 0; i < qualities.Length; i++)
        {
            if (i == qualities.Length - 1) side = minimum;
            int Scale(int value) => Math.Max(1, (value * side + longest / 2) / longest);
            using var resized = side == longest ? null :
                source.Resize(new SKSizeI(Scale(source.Width), Scale(source.Height)), new SKSamplingOptions(SKFilterMode.Linear))
                ?? throw new InvalidDataException("Screen resize failed.");
            var frame = resized ?? source;
            using var pixels = frame.PeekPixels();
            var options = new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, qualities[i]);
            using var webp = SKWebpEncoder.Encode(pixels, options)
                ?? throw new InvalidDataException("VP8 encoding failed.");
            var vp8 = Keyframe(webp.AsSpan(), frame.Width, frame.Height);
            if (vp8.Length <= maxFrameBytes) return vp8.ToArray();

            // Estimate the next pixel area from the measured overshoot.
            double ratio = Math.Sqrt((double)maxFrameBytes / vp8.Length);
            side = Math.Max(minimum, (int)(side * ratio));
        }
        throw new InvalidDataException("VP8 frame exceeds the negotiated budget.");
    }

    // Opaque pixels without metadata produce simple lossy WebP (RFC 9649 §2.5).
    // Only the VP8 chunk payload goes on the wire, excluding any RIFF padding.
    static ReadOnlySpan<byte> Keyframe(ReadOnlySpan<byte> webp, int width, int height)
    {
        if (webp.Length < 30 || !webp.StartsWith("RIFF"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(webp[4..]) != webp.Length - 8 ||
            !webp[8..].StartsWith("WEBPVP8 "u8))
            throw new InvalidDataException("Expected a simple lossy WebP frame.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(webp[16..]);
        if (length < 11 || length != webp.Length - 20 - (length & 1))
            throw new InvalidDataException("Invalid VP8 payload length.");
        var vp8 = webp.Slice(20, length);
        if ((vp8[0] & 0x11) != 0x10 || vp8[3..] is not [0x9d, 0x01, 0x2a, ..] ||
            BinaryPrimitives.ReadUInt16LittleEndian(vp8[6..]) != width ||
            BinaryPrimitives.ReadUInt16LittleEndian(vp8[8..]) != height)
            throw new InvalidDataException("Expected a visible VP8 keyframe.");
        return vp8;
    }
}
