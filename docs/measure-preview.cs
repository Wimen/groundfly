#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../src/Groundfly.Core/SpeechOnset.cs
// Run from the repository root with .NET 10. Only the checked-in PCM fixtures
// are read. The simulation uses sample counts, no live audio, UI or provider.
using System.Buffers.Binary;
using Groundfly.Core;

const int rate = 16000, ms = rate / 1000, packet = 40;
var clips = Directory.GetFiles("tests/Groundfly.Windows.Tests", "*.wav")
    .Concat(Directory.GetFiles("tests/Groundfly.Windows.Tests/LaunchAudio", "*.wav"))
    .Order(StringComparer.Ordinal).ToDictionary(path => Path.GetFileNameWithoutExtension(path), Read);
if (clips.Count < 22) throw new InvalidDataException("Expected at least 22 test recordings.");
var first = clips["initial-title"];
int firstDuration = (first.Length + 10 * ms - 1) / (10 * ms) * 10;
// Supply an integer after -- to replay a different noise sequence.
int seed = args.Length == 0 ? 20261216 : int.Parse(args.Single(), System.Globalization.CultureInfo.InvariantCulture);
var random = new Random(seed);
var noise = Enumerable.Range(0, 7 * rate)
    .Select(_ => (random.NextDouble() * 2 - 1) * Math.Sqrt(3) * Math.Pow(10, -36 / 20d)).ToArray();

Console.WriteLine("background,gain_db,second_voice_ms,replays,before_430,before_650,before_850,before_1500");
foreach (var (bed, gain) in new[] { ("quiet", 0), ("quiet", -12), ("quiet", -24), ("noise", 0), ("noise", -12), ("noise", -24) })
{
    var scale = Math.Pow(10, gain / 20d);
    int Detect(int phase, int delay, short[] second, int active)
    {
        // Slide the whole conversation across a 40 ms capture block. The
        // previous request ends at a 10 ms boundary followed by 1.6 s of room.
        int initial = 1000 + phase, preview = initial + firstDuration + 1600;
        int next = (preview + delay) * ms - active;
        var detector = new SpeechOnset();
        var data = new byte[2 * packet * ms];
        for (int t = 0; t < preview + 1500; t += packet)
        {
            for (int k = 0; k < data.Length / 2; k++)
            {
                int i = t * ms + k;
                int a = i - initial * ms, b = i - next;
                double sample = (uint)a < first.Length ? first[a] : (uint)b < second.Length ? second[b] : 0;
                double mixed = sample * scale + (bed == "quiet" ? 0 : noise[i] * 32768);
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(2 * k),
                    (short)Math.Clamp(Math.Round(mixed), short.MinValue, short.MaxValue));
            }
            int received = t + packet - preview;
            if (!detector.Push(data) || received <= 0) continue;
            if (received <= delay || second.Length == 0)
                throw new InvalidDataException("Background or leading silence triggered a stop.");
            return received;
        }
        return int.MaxValue;
    }
    int[] phases = [0, 10, 20, 30];
    foreach (var phase in phases) Detect(phase, 0, [], 0);
    foreach (int delay in new[] { 150, 250, 350, 550 })
    {
        var arrivals = (from clip in clips.Values from phase in phases
                        select Detect(phase, delay, clip, FirstActive(clip))).ToArray();
        // A block arriving on the boundary has no spare time for cancellation.
        Console.WriteLine(string.Join(',', bed, gain, delay, arrivals.Length,
            arrivals.Count(t => t < 430), arrivals.Count(t => t < 650),
            arrivals.Count(t => t < 850), arrivals.Count(t => t < 1500)));
    }
}

static short[] Read(string path)
{
    var wav = File.ReadAllBytes(path);
    if (!wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(36, 4).SequenceEqual("data"u8) ||
        BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(20)) != 1 ||
        BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22)) != 1 ||
        BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)) != rate ||
        BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(34)) != 16 ||
        BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)) != wav.Length - 44)
        throw new InvalidDataException("Expected mono PCM16 at 16 kHz.");
    var samples = new short[(wav.Length - 44) / 2];
    for (int i = 0; i < samples.Length; i++)
        samples[i] = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + i * 2));
    return samples;
}

static int FirstActive(short[] clip)
{
    for (int i = 0; i + 10 * ms <= clip.Length; i += 10 * ms)
    {
        double squares = 0;
        foreach (short s in clip.AsSpan(i, 10 * ms)) squares += s * (double)s;
        if (Math.Sqrt(squares / (10 * ms)) / 32768 > .006) return i;
    }
    throw new InvalidDataException("Silent fixture.");
}
